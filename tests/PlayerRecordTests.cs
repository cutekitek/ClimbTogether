using System;
using System.Text;
using ClimbTogether.Networking;

namespace ClimbTogether.Tests
{
    public static class PlayerRecordTests
    {
        private static PlayerRecord Rec(string key, bool alive = true, string json = "{\"inventory\":[1,2,3]}", float y = 10f) =>
            new PlayerRecord { Key = key, Name = key.Substring(1), Alive = alive, Level = 7, LevelName = "M1_Silos_SafeArea_01", X = 1f, Y = y, Z = -2f, Yaw = 90f, Health = 3f, MaxHealth = 5f, StateJson = json, Summary = "bag 3" };

        [Test]
        public static void IdentityPrefersTheSteamId()
        {
            Assert.Equal("s76561198000000001", PlayerIdentity.KeyFor(76561198000000001UL, "Alex"));
            Assert.Equal("nAlex", PlayerIdentity.KeyFor(0, "Alex"));
            Assert.Equal("nAlex", PlayerIdentity.KeyFor(0, " Alex "), "trimmed");
            Assert.Equal("n", PlayerIdentity.KeyFor(0, null));
        }

        [Test]
        public static void RecordRoundTripsWithItsStateJson()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < 400; i++) sb.Append("{\"prefabName\":\"Item_Piton\",\"data\":[\"ammo:" + i + "\"]},");
            var a = Rec("s42", json: sb.ToString());
            a.Seq = 9; a.RunId = 3; a.Pitch = -12.5f;
            var w = new BitWriter(64);
            a.Write(w);
            var bytes = w.ToArray();
            Assert.True(bytes.Length < sb.Length / 4, $"state JSON is compressed ({bytes.Length} B for {sb.Length} chars)");
            var b = PlayerRecord.Read(new BitReader(bytes));
            Assert.True(b != null, "read back");
            Assert.Equal(a.Key, b.Key); Assert.Equal(a.Name, b.Name); Assert.Equal(9u, b.Seq); Assert.Equal(3u, b.RunId);
            Assert.Equal(true, b.Alive); Assert.Equal((ushort)7, b.Level); Assert.Equal(a.LevelName, b.LevelName);
            Assert.Near(10f, b.Y, 1e-6f); Assert.Near(-12.5f, b.Pitch, 1e-6f); Assert.Near(3f, b.Health, 1e-6f);
            Assert.Equal(a.StateJson, b.StateJson); Assert.Equal("bag 3", b.Summary);
        }

        [Test]
        public static void CorruptOrForeignRecordsAreRejected()
        {
            var w = new BitWriter(16); w.WriteByte(99); w.WriteString("x");
            Assert.True(PlayerRecord.Read(new BitReader(w.ToArray())) == null, "unknown version");
            Assert.Equal("", RecordCodec.Unpack(new byte[] { 1, 2, 3, 4, 5 }), "bad gzip");
            Assert.Equal("", RecordCodec.Unpack(null));
            Assert.Equal(0, RecordCodec.Pack("").Length);
        }

        [Test]
        public static void RestoreFreezesTheRecordAgainstTheFreshLoadout()
        {
            var book = new PlayerRecordBook();
            Assert.Equal(PlayerRecordBook.Outcome.Accepted, book.Accept(Rec("nClient", json: "{\"items\":\"flashlight,flaregun\"}"), 1));
            // the client crashes and rejoins: its new game starts with the default kit and reports it
            book.BeginRestore("nClient");
            Assert.Equal(PlayerRecordBook.Outcome.Frozen, book.Accept(Rec("nClient", json: "{\"items\":\"hammer\"}"), 1));
            book.TryGet("nClient", out var kept);
            Assert.Equal("{\"items\":\"flashlight,flaregun\"}", kept.StateJson, "the host's record wins");
            book.EndRestore("nClient");
            // after the restore the counter starts over (new process): accepted again
            Assert.Equal(PlayerRecordBook.Outcome.Accepted, book.Accept(Rec("nClient", json: "{\"items\":\"flashlight,flaregun,piton\"}"), 1));
            book.TryGet("nClient", out var now);
            Assert.Equal("{\"items\":\"flashlight,flaregun,piton\"}", now.StateJson);
            Assert.Equal(2u, now.Seq);
        }

        [Test]
        public static void StaleReportsAndEmptyStateKeepTheStoredInventory()
        {
            var book = new PlayerRecordBook();
            book.Accept(Rec("s1", json: "{\"a\":1}", y: 5f), 10);
            Assert.Equal(PlayerRecordBook.Outcome.Stale, book.Accept(Rec("s1", json: "{\"a\":0}"), 9));
            Assert.Equal(PlayerRecordBook.Outcome.Stale, book.Accept(Rec("s1", json: "{\"a\":0}"), 10));
            Assert.Equal(PlayerRecordBook.Outcome.Accepted, book.Accept(Rec("s1", json: "", y: 8f), 11), "position-only report");
            book.TryGet("s1", out var r);
            Assert.Equal("{\"a\":1}", r.StateJson);
            Assert.Near(8f, r.Y, 1e-6f);
            Assert.Equal(PlayerRecordBook.Outcome.Invalid, book.Accept(new PlayerRecord(), 1));
        }

        [Test]
        public static void DeadPlayersKeepThePlaceOfDeath()
        {
            var book = new PlayerRecordBook();
            book.Accept(Rec("s1", alive: true, y: 50f), 1);
            book.Accept(Rec("s1", alive: false, y: 49f), 2); // the death report: position of death
            book.Accept(Rec("s1", alive: false, y: 120f), 3); // spectating: the body is parked elsewhere
            book.TryGet("s1", out var r);
            Assert.Equal(false, r.Alive);
            Assert.Near(49f, r.Y, 1e-6f);
            book.Accept(Rec("s1", alive: true, y: 130f), 4);
            book.TryGet("s1", out r);
            Assert.Near(130f, r.Y, 1e-6f);
        }

        [Test]
        public static void CoopSaveRoundTripsAndNeverUsesTheVanillaName()
        {
            var s = new CoopSaveData { Gamemode = "GM_Campaign", ModeName = "campaign", Hardmode = true, SavedAtUtc = "2026-12-04T10:00:00Z", HostKey = "nHost", Area = "Silos Safe Area", SessionJson = "{\"version\":2,\"roaches\":17}" };
            s.Players.Add(Rec("nHost")); s.Players.Add(Rec("nClient", alive: false));
            s.Disks.Add("PIPE", 2, 9, "Silo_To_Pipeworks", 1, 2, 3);
            var back = CoopSaveData.FromBytes(s.ToBytes());
            Assert.True(back != null, "read back");
            Assert.Equal("GM_Campaign", back.Gamemode); Assert.Equal(true, back.Hardmode); Assert.Equal("Silos Safe Area", back.Area);
            Assert.Equal(s.SessionJson, back.SessionJson);
            Assert.Equal(2, back.Players.Count); Assert.Equal(false, back.Players[1].Alive);
            Assert.Equal(2, back.Disks.Total); Assert.Equal("PIPE", back.Disks.Entries[0].Computer);
            Assert.True(CoopSaveData.FromBytes(new byte[] { 1, 2, 3, 4, 5, 6 }) == null, "not a co-op save");
            Assert.Equal("coop-campaign-hardmode.ctsave", CoopSaveData.FileName("campaign", true));
            Assert.Equal("coop-endless_core.ctsave", CoopSaveData.FileName("Endless Core", false));
            Assert.True(!CoopSaveData.FileName("campaign", false).EndsWith("-save.session"), "never the single-player file");
        }

        [Test]
        public static void DiskLivesFollowTheVanillaRule()
        {
            var d = new DiskLives();
            Assert.True(d.Consume() == null, "no lives: game over");
            d.Add("PIPE", 1, 9, "Silo_To_Pipeworks", 0, 1, 2);
            d.Add("PG2", 2, 15, "M1_Silos_SafeArea_01", 0, 1, 2);
            Assert.Equal(3, d.Total);
            var used = d.Consume();
            Assert.Equal("PG2", used.Computer, "the most recent state is used first");
            Assert.Equal(1, used.Amount);
            used = d.Consume();
            Assert.Equal("PG2", used.Computer); Assert.Equal(0, used.Amount);
            Assert.Equal(1, d.Entries.Count, "an empty state is removed");
            Assert.Equal("PIPE", d.Consume().Computer);
            Assert.True(d.Consume() == null);
            d.Add("A", 1, 1, "x", 0, 0, 0); d.Add("A", 2, 1, "x", 0, 0, 0);
            Assert.Equal(3, d.Total, "the same computer adds up");
            var w = new BitWriter(16); d.Write(w);
            var e = new DiskLives(); e.Read(new BitReader(w.ToArray()));
            Assert.Equal(3, e.Total); Assert.Equal("A", e.Entries[0].Computer);
        }
    }
}
