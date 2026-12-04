using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// The host's record of one player's state for the whole run (rejoin after a crash, co-op save and continue).
    /// Keyed by a stable identity (<see cref="PlayerIdentity"/>), never by the peer number. Unity-free: the game state
    /// itself travels as the vanilla <c>ENT_Player.SaveData</c> JSON in <see cref="StateJson"/>.
    /// </summary>
    public sealed class PlayerRecord
    {
        public const int Version = 1;
        public string Key = "";
        public string Name = "";
        /// <summary>Host-assigned change counter (every accepted report increments it).</summary>
        public uint Seq;
        /// <summary>Run the record belongs to (host RunId; 0 = loaded from a co-op save).</summary>
        public uint RunId;
        public bool Alive = true;
        /// <summary>Level instance id (LevelSpace) of the position; 0 = unknown (e.g. after a continue: levels are new).</summary>
        public ushort Level;
        /// <summary>The level's prefab name (M_Level.name without "(Clone)"), kept for logs and continue.</summary>
        public string LevelName = "";
        public float X, Y, Z, Yaw, Pitch;
        public float Health = -1f, MaxHealth = -1f;
        /// <summary>Vanilla ENT_Player.SaveData as JsonUtility JSON (inventory, hands, pouches, pockets, perks, buffs, jumps).</summary>
        public string StateJson = "";
        /// <summary>Short human-readable summary for logs ("hand0=... | bag 4 | perks ...").</summary>
        public string Summary = "";

        public PlayerRecord Clone()
        {
            return (PlayerRecord)MemberwiseClone();
        }

        public void Write(BitWriter w)
        {
            w.WriteByte(Version);
            w.WriteString(Key, 96); w.WriteString(Name, 64);
            w.WriteVarUInt(Seq); w.WriteVarUInt(RunId);
            w.WriteBool(Alive); w.WriteUShort(Level); w.WriteString(LevelName, 128);
            w.WriteFloat(X); w.WriteFloat(Y); w.WriteFloat(Z); w.WriteFloat(Yaw); w.WriteFloat(Pitch);
            w.WriteFloat(Health); w.WriteFloat(MaxHealth);
            w.WriteBlob(RecordCodec.Pack(StateJson));
            w.WriteString(Summary, 512);
        }

        public static PlayerRecord Read(BitReader r)
        {
            var p = new PlayerRecord();
            int v = r.ReadByte();
            if (v != Version) { r.ReadBytes(int.MaxValue / 16); return null; }
            p.Key = r.ReadString(96); p.Name = r.ReadString(64);
            p.Seq = r.ReadVarUInt(); p.RunId = r.ReadVarUInt();
            p.Alive = r.ReadBool(); p.Level = r.ReadUShort(); p.LevelName = r.ReadString(128);
            p.X = r.ReadFloat(); p.Y = r.ReadFloat(); p.Z = r.ReadFloat(); p.Yaw = r.ReadFloat(); p.Pitch = r.ReadFloat();
            p.Health = r.ReadFloat(); p.MaxHealth = r.ReadFloat();
            p.StateJson = RecordCodec.Unpack(r.ReadBlob(RecordCodec.MaxPacked));
            p.Summary = r.ReadString(512);
            return r.Overflow ? null : p;
        }

        public override string ToString() =>
            $"{Name}[{Key}] seq {Seq} {(Alive ? "alive" : "dead")} level {Level} {LevelName} ({X:F1}, {Y:F1}, {Z:F1}) hp {Health:0.#}/{MaxHealth:0.#} {Summary}";
    }

    /// <summary>Stable player identity: the Steam id when there is one, else the player name (Local transport, tests).</summary>
    public static class PlayerIdentity
    {
        public static string KeyFor(ulong steamId, string name) =>
            steamId != 0 ? "s" + steamId.ToString(System.Globalization.CultureInfo.InvariantCulture) : "n" + (name ?? "").Trim();
    }

    /// <summary>gzip + UTF-8 for the state JSON (a bag of items is a few KB of JSON, well under 16 KB packed).</summary>
    public static class RecordCodec
    {
        public const int MaxPacked = 1024 * 1024;
        public const int MaxJson = 8 * 1024 * 1024;

        public static byte[] Pack(string s)
        {
            if (string.IsNullOrEmpty(s)) return Array.Empty<byte>();
            var raw = Encoding.UTF8.GetBytes(s);
            using (var ms = new MemoryStream())
            {
                using (var gz = new GZipStream(ms, CompressionLevel.Optimal, true)) gz.Write(raw, 0, raw.Length);
                return ms.ToArray();
            }
        }

        public static string Unpack(byte[] data)
        {
            if (data == null || data.Length == 0) return "";
            try
            {
                using (var ms = new MemoryStream(data))
                using (var gz = new GZipStream(ms, CompressionMode.Decompress))
                using (var outp = new MemoryStream())
                {
                    var buf = new byte[8192];
                    int n;
                    while ((n = gz.Read(buf, 0, buf.Length)) > 0)
                    {
                        outp.Write(buf, 0, n);
                        if (outp.Length > MaxJson) return "";
                    }
                    return Encoding.UTF8.GetString(outp.ToArray());
                }
            }
            catch { return ""; }
        }
    }

    /// <summary>
    /// Host-side book of player records for the run, with the merge rules:
    /// <list type="bullet">
    /// <item>A report from a peer is accepted only while that identity is not waiting for a restore: a rejoining
    /// player's fresh start (new-game loadout) must never overwrite what the host remembers.</item>
    /// <item>Reports are ordered by the peer's own counter; an older or repeated one is ignored.</item>
    /// <item>A report without state JSON keeps the stored JSON (position / health / alive only).</item>
    /// <item>While a player is dead only the alive flag changes: the record keeps the place of death.</item>
    /// </list>
    /// </summary>
    public sealed class PlayerRecordBook
    {
        private readonly Dictionary<string, PlayerRecord> _records = new Dictionary<string, PlayerRecord>();
        private readonly Dictionary<string, uint> _lastReport = new Dictionary<string, uint>();
        private readonly HashSet<string> _awaitingRestore = new HashSet<string>();

        public IEnumerable<PlayerRecord> All => _records.Values;
        public int Count => _records.Count;

        public void Clear() { _records.Clear(); _lastReport.Clear(); _awaitingRestore.Clear(); }

        public bool TryGet(string key, out PlayerRecord rec) => _records.TryGetValue(key ?? "", out rec);

        public void Put(PlayerRecord rec)
        {
            if (rec == null || string.IsNullOrEmpty(rec.Key)) return;
            _records[rec.Key] = rec;
        }

        public bool Remove(string key) { _lastReport.Remove(key ?? ""); _awaitingRestore.Remove(key ?? ""); return _records.Remove(key ?? ""); }

        public bool IsAwaitingRestore(string key) => _awaitingRestore.Contains(key ?? "");

        /// <summary>The identity (re)joined: freeze its record until it confirms the restore (or the fresh start).</summary>
        public void BeginRestore(string key) { if (!string.IsNullOrEmpty(key)) { _awaitingRestore.Add(key); _lastReport.Remove(key); } }

        public void EndRestore(string key) => _awaitingRestore.Remove(key ?? "");

        public enum Outcome { Accepted, Frozen, Stale, Invalid }

        /// <summary>Merge a report (the reporter's own counter is <paramref name="reportSeq"/>).</summary>
        public Outcome Accept(PlayerRecord report, uint reportSeq)
        {
            if (report == null || string.IsNullOrEmpty(report.Key)) return Outcome.Invalid;
            if (_awaitingRestore.Contains(report.Key)) return Outcome.Frozen;
            if (_lastReport.TryGetValue(report.Key, out uint last) && (int)(reportSeq - last) <= 0) return Outcome.Stale;
            _lastReport[report.Key] = reportSeq;
            _records.TryGetValue(report.Key, out var old);
            var rec = report.Clone();
            if (old != null)
            {
                rec.Seq = old.Seq + 1;
                if (string.IsNullOrEmpty(rec.StateJson)) { rec.StateJson = old.StateJson; if (string.IsNullOrEmpty(rec.Summary)) rec.Summary = old.Summary; }
                if (!rec.Alive && !old.Alive)
                {
                    // dead: keep the place of death (the body is parked under the spectated teammate meanwhile)
                    rec.Level = old.Level; rec.LevelName = old.LevelName; rec.X = old.X; rec.Y = old.Y; rec.Z = old.Z;
                    rec.Yaw = old.Yaw; rec.Pitch = old.Pitch;
                }
            }
            else rec.Seq = 1;
            _records[rec.Key] = rec;
            return Outcome.Accepted;
        }
    }

    /// <summary>
    /// The co-op save file (host only): the vanilla session save of the host's run (JsonUtility JSON of
    /// CL_SaveManager.SessionSave) plus every player's record. Stored apart from the single-player continue save.
    /// </summary>
    public sealed class CoopSaveData
    {
        public const uint Magic = 0x43545356; // "CTSV"
        public const int FormatVersion = 1;
        public string Gamemode = "";      // M_Gamemode asset name
        public string ModeName = "";      // vanilla file-name base (GetGamemodeName(false, true).ToLower())
        public bool Hardmode;
        public string SavedAtUtc = "";
        public string HostKey = "";
        public string Area = "";          // "Continue: <area>" text (vanilla saveName)
        public string SessionJson = "";   // CL_SaveManager.SessionSave
        public List<PlayerRecord> Players = new List<PlayerRecord>();
        /// <summary>The team's disk lives at the time of the save (vanilla keeps its disk states in the session save too).</summary>
        public DiskLives Disks = new DiskLives();

        public byte[] ToBytes()
        {
            var w = new BitWriter(4096);
            w.WriteUInt(Magic); w.WriteByte(FormatVersion);
            w.WriteString(Gamemode, 128); w.WriteString(ModeName, 128); w.WriteBool(Hardmode);
            w.WriteString(SavedAtUtc, 64); w.WriteString(HostKey, 96); w.WriteString(Area, 256);
            w.WriteBlob(RecordCodec.Pack(SessionJson));
            w.WriteVarUInt((uint)Math.Min(Players.Count, 64));
            for (int i = 0; i < Players.Count && i < 64; i++) Players[i].Write(w);
            Disks.Write(w);
            return w.ToArray();
        }

        public static CoopSaveData FromBytes(byte[] data)
        {
            if (data == null || data.Length < 5) return null;
            var r = new BitReader(data);
            if (r.ReadUInt() != Magic) return null;
            if (r.ReadByte() != FormatVersion) return null;
            var s = new CoopSaveData
            {
                Gamemode = r.ReadString(128), ModeName = r.ReadString(128), Hardmode = r.ReadBool(),
                SavedAtUtc = r.ReadString(64), HostKey = r.ReadString(96), Area = r.ReadString(256),
            };
            s.SessionJson = RecordCodec.Unpack(r.ReadBlob(RecordCodec.MaxPacked * 8));
            uint n = r.ReadVarUInt();
            if (n > 64) return null;
            for (uint i = 0; i < n && !r.Overflow; i++)
            {
                var p = PlayerRecord.Read(r);
                if (p != null) s.Players.Add(p);
            }
            s.Disks.Read(r);
            return r.Overflow ? null : s;
        }

        /// <summary>File name of the co-op save of a mode: never the vanilla "&lt;mode&gt;-save.session".</summary>
        public static string FileName(string modeName, bool hardmode) =>
            "coop-" + Sanitize(modeName) + (hardmode ? "-hardmode" : "") + ".ctsave";

        private static string Sanitize(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in (s ?? "").ToLowerInvariant()) sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            return sb.Length > 0 ? sb.ToString() : "run";
        }
    }

    /// <summary>
    /// The team's disk lives (vanilla App_SavePage "disk" save states: lives = amount, keyed by the computer id).
    /// Vanilla revives a dead player while the most recent disk state with amount &gt; 0 exists and removes one life;
    /// in co-op the same rule applies to the whole team when everybody is dead.
    /// </summary>
    public sealed class DiskLives
    {
        public sealed class Entry { public string Computer = ""; public int Amount; public ushort Level; public float X, Y, Z; public string LevelName = ""; public float GooRelative = -30f; }

        public readonly List<Entry> Entries = new List<Entry>();

        public int Total { get { int n = 0; foreach (var e in Entries) n += Math.Max(0, e.Amount); return n; } }

        /// <summary>App_SavePage.AddSave: create or add to the computer's state (it becomes the most recent).</summary>
        public void Add(string computer, int capacity, ushort level, string levelName, float x, float y, float z, float gooRelative = -30f)
        {
            int i = Entries.FindIndex(e => e.Computer == computer);
            Entry e;
            if (i >= 0) { e = Entries[i]; e.Amount = Math.Max(0, e.Amount + capacity); }
            else { e = new Entry { Computer = computer ?? "", Amount = Math.Max(0, capacity) }; Entries.Add(e); }
            e.Level = level; e.LevelName = levelName ?? ""; e.X = x; e.Y = y; e.Z = z; e.GooRelative = gooRelative;
        }

        /// <summary>Vanilla GetMostRecentSaveStateByType(disk, includeEmpty:false): the last entry with lives left.</summary>
        public Entry MostRecent()
        {
            for (int i = Entries.Count - 1; i >= 0; i--) if (Entries[i].Amount > 0) return Entries[i];
            return null;
        }

        /// <summary>Use one life of the most recent state (removed at 0, as vanilla does). Null: no lives.</summary>
        public Entry Consume()
        {
            var e = MostRecent();
            if (e == null) return null;
            e.Amount--;
            var copy = new Entry { Computer = e.Computer, Amount = e.Amount, Level = e.Level, LevelName = e.LevelName, X = e.X, Y = e.Y, Z = e.Z, GooRelative = e.GooRelative };
            if (e.Amount <= 0) Entries.Remove(e);
            return copy;
        }

        public void Write(BitWriter w)
        {
            w.WriteVarUInt((uint)Math.Min(Entries.Count, 64));
            for (int i = 0; i < Entries.Count && i < 64; i++)
            {
                var e = Entries[i];
                w.WriteString(e.Computer, 96); w.WriteVarInt(e.Amount); w.WriteUShort(e.Level); w.WriteString(e.LevelName, 128);
                w.WriteFloat(e.X); w.WriteFloat(e.Y); w.WriteFloat(e.Z); w.WriteFloat(e.GooRelative);
            }
        }

        public void Read(BitReader r)
        {
            Entries.Clear();
            uint n = r.ReadVarUInt();
            if (n > 64) return;
            for (uint i = 0; i < n && !r.Overflow; i++)
                Entries.Add(new Entry { Computer = r.ReadString(96), Amount = r.ReadVarInt(), Level = r.ReadUShort(), LevelName = r.ReadString(128), X = r.ReadFloat(), Y = r.ReadFloat(), Z = r.ReadFloat(), GooRelative = r.ReadFloat() });
        }
    }
}
