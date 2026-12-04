using System;
using System.Linq;
using ClimbTogether.Networking;
using ClimbTogether.Networking.Session;

namespace ClimbTogether.Tests
{
    /// <summary>A crashed client relaunching must replace its stale connection instead of becoming "Name (2)".</summary>
    public static class ReconnectTests
    {
        [Test]
        public static void SilentConnectionOfTheSameNameIsReplacedOnRejoin()
        {
            using (var h = new SessionHarness())
            {
                var host = h.StartHost();
                var alice = h.JoinClient("Alice");
                var bob = h.JoinClient("Bob");
                byte oldId = alice.LocalPeer;
                h.Step(10);

                // Alice's game crashed: it stops talking, but the host has not timed it out yet (20 s).
                h.Step(60 * 3, only: new[] { host, bob });
                Assert.Equal(3, host.Peers.Count, "crashed client still listed");

                var again = h.Make("Alice");
                again.Join("host");
                var live = new[] { host, bob, again };
                Assert.True(RunOnly(h, live, () => again.State == SessionState.Connected, 10), "relaunched client joined: " + again.LastError);
                h.Step(10, only: live);

                Assert.Equal(3, host.Peers.Count, "stale connection replaced, not added");
                Assert.Equal("Alice", host.Peers.Single(p => p.Id == again.LocalPeer).Name, "no (2) suffix");
                Assert.Equal(oldId, again.LocalPeer, "the freed id is reused");
                Assert.True(h.Left.Any(l => l.s == bob && l.p.Name == "Alice"), "others were told the old connection left");
                Assert.True(bob.Peers.Any(p => p.Name == "Alice" && p.Id == again.LocalPeer), "bob sees the new Alice");
            }
        }

        [Test]
        public static void ActiveConnectionOfTheSameNameIsNotKicked()
        {
            using (var h = new SessionHarness())
            {
                var host = h.StartHost();
                var a1 = h.JoinClient("Alice");
                var a2 = h.JoinClient("Alice"); // a second, live player of the same name (Local transport)
                h.Step(10);
                Assert.Equal(SessionState.Connected, a1.State, "first Alice kept");
                Assert.Equal(3, host.Peers.Count);
                Assert.Equal("Alice (2)", host.Peers.Single(p => p.Id == a2.LocalPeer).Name);
            }
        }

        private static bool RunOnly(SessionHarness h, NetSession[] only, Func<bool> cond, double seconds)
        {
            for (int i = 0; i < seconds * 60; i++)
            {
                if (cond()) return true;
                h.Step(1, only: only);
            }
            return cond();
        }
    }
}
