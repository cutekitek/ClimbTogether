using System.Collections.Generic;
using ClimbTogether.Networking;

namespace ClimbTogether.Tests
{
    public static class LobbyTests
    {
        [Test]
        public static void StateRoundTrip()
        {
            var s = new LobbyState
            {
                Epoch = 7, SettingsRev = 3, Screen = LobbyScreen.Setup, ModeAsset = "GM_Campaign", ModeName = "Campaign",
                Settings = new List<string> { "hardmode" },
                HostOnly = new List<string> { "Binding_NoShops", "Binding_Hunted" },
            };
            s.Members.Add(new LobbyMember { Peer = 0, Ready = true, InScreen = true, Mult = 1.5f });
            s.Members.Add(new LobbyMember { Peer = 2, Ready = false, InScreen = false, Mult = 0f });
            var w = new BitWriter();
            s.Write(w);
            var r = LobbyState.Read(new BitReader(w.ToArray()));
            Assert.Equal(7u, r.Epoch); Assert.Equal(3u, r.SettingsRev); Assert.Equal(LobbyScreen.Setup, r.Screen);
            Assert.Equal("GM_Campaign", r.ModeAsset); Assert.Equal("Campaign", r.ModeName);
            Assert.Equal(1, r.Settings.Count); Assert.Equal("Binding_Hunted", r.HostOnly[1]);
            Assert.Equal(2, r.Members.Count); Assert.Equal((byte)2, r.Members[1].Peer);
            Assert.True(r.Members[0].Ready && r.Members[0].InScreen && !r.Members[1].Ready);
            Assert.Near(1.5f, r.Members[0].Mult, 0.01f);
            Assert.Equal(s.WorldSignature(), r.WorldSignature());
        }

        [Test]
        public static void HostileStateIsBounded()
        {
            var w = new BitWriter();
            w.WriteVarUInt(1); w.WriteVarUInt(1); w.WriteByte(200); // unknown screen
            w.WriteString("m"); w.WriteString("n");
            w.WriteVarUInt(100000); // absurd list length
            var r = LobbyState.Read(new BitReader(w.ToArray()));
            Assert.Equal(LobbyScreen.None, r.Screen);
            Assert.Equal(0, r.Settings.Count);
            Assert.Equal(0, r.Members.Count);
        }

        [Test]
        public static void CountsExcludeHost()
        {
            var m = new List<LobbyMember>
            {
                new LobbyMember { Peer = 0, Ready = true },
                new LobbyMember { Peer = 1, Ready = true },
                new LobbyMember { Peer = 2, Ready = false },
            };
            LobbyRules.Count(m, 0, out int ready, out int clients);
            Assert.Equal(1, ready); Assert.Equal(2, clients);
        }

        [Test]
        public static void BudgetMatchesVanilla()
        {
            Assert.True(LobbyRules.BudgetOk(new[] { (false, 1) }, out _, out _), "one free trinket");
            Assert.True(!LobbyRules.BudgetOk(new[] { (false, 1), (false, 1) }, out int used, out int avail), "two trinkets need a binding");
            Assert.Equal(2, used); Assert.Equal(1, avail);
            Assert.True(LobbyRules.BudgetOk(new[] { (false, 1), (false, 1), (true, 1) }, out _, out _), "binding adds a pip");
        }

        [Test]
        public static void StartAnywayNeedsSecondPress()
        {
            var g = new StartAnyway { Window = 5f };
            Assert.True(g.Press(2, 2, 0f), "all ready starts");
            Assert.True(!g.Press(1, 2, 10f), "first press warns");
            Assert.True(g.Armed(12f));
            Assert.True(g.Press(1, 2, 12f), "second press starts anyway");
            Assert.True(!g.Armed(12.1f), "disarmed after start");
            Assert.True(!g.Press(0, 1, 20f));
            Assert.True(!g.Press(0, 1, 26f), "window expired: warns again");
        }
    }
}
