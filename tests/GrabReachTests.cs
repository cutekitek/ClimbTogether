using System.Collections.Generic;
using ClimbTogether.Networking;

namespace ClimbTogether.Tests
{
    public static class GrabReachTests
    {
        private static ReachHand H(bool free, bool pressed, bool usable = true) => new ReachHand { Free = free, Pressed = pressed, Usable = usable };
        private static GrabLinks L(byte peer, GrabHand h0, GrabHand h1) => new GrabLinks { Peer = peer, H0 = h0, H1 = h1 };

        [Test]
        public static void OnlyAFreePressedUsableHandReaches()
        {
            Assert.Equal((byte)0, GrabReach.Mask(H(true, false), H(true, false)));     // empty hands, no button: not grabbable
            Assert.Equal((byte)0, GrabReach.Mask(H(false, true), H(false, true)));     // button held but both hands hold something / an item
            Assert.Equal((byte)2, GrabReach.Mask(H(false, true), H(true, true)));      // hand 0 on the wall, hand 1 reaching
            Assert.Equal((byte)1, GrabReach.Mask(H(true, true), H(true, false)));
            Assert.Equal((byte)3, GrabReach.Mask(H(true, true), H(true, true)));
            Assert.Equal((byte)0, GrabReach.Mask(H(true, true, usable: false), H(true, true, usable: false)));   // locked / at a computer
        }

        [Test]
        public static void GrabNeedsAReachingSupporter()
        {
            var t = new ReachTable();
            var links = new List<GrabLinks> { L(0, GrabHand.World, GrabHand.None) };
            // never heard from: not grabbable
            Assert.True(!t.Reaching(0));
            Assert.Equal(GrabRefusal.NotReaching, GrabReach.Check(links, 1, 0, t.Reaching(0)));
            t.Set(0, 0, 0f);
            Assert.Equal(GrabRefusal.NotReaching, GrabReach.Check(links, 1, 0, t.Reaching(0)));
            t.Set(0, 2, 1f);
            Assert.Equal(GrabRefusal.None, GrabReach.Check(links, 1, 0, t.Reaching(0)));
            Assert.Equal(GrabRefusal.Self, GrabReach.Check(links, 0, 0, true));
            // 0 already hangs from 1: 1 grabbing 0 would close a loop, whatever 0's hands do
            links = new List<GrabLinks> { L(0, GrabHand.OnPlayer(1), GrabHand.None), L(1, GrabHand.World, GrabHand.None) };
            Assert.Equal(GrabRefusal.Loop, GrabReach.Check(links, 1, 0, true));
        }

        [Test]
        public static void HoldersDropAfterTheGrace()
        {
            var t = new ReachTable();
            t.Set(0, 1, 10f);
            Assert.True(!t.HoldersMustDrop(0, 10.5f));
            t.Set(0, 0, 11f);                                   // button released at t=11
            Assert.True(!t.HoldersMustDrop(0, 11.1f));          // jitter: within 0.15 s
            Assert.True(t.HoldersMustDrop(0, 11.15f + 1e-3f));
            t.Set(0, 2, 11.05f);                                // pressed again (other hand) inside the grace: stays
            Assert.True(!t.HoldersMustDrop(0, 12f));
            Assert.Near(0f, t.NotReachingFor(0, 12f), 1e-6f);
            // a peer never seen reaching: holders (e.g. a forced dev grab) drop at once
            t.Set(3, 0, 5f);
            Assert.True(t.HoldersMustDrop(3, 5f));
            Assert.True(float.IsPositiveInfinity(t.NotReachingFor(3, 5f)));
        }

        [Test]
        public static void HostAcceptsRacesWithinTheSlack()
        {
            var t = new ReachTable();
            t.Set(1, 1, 0f);
            t.Set(1, 0, 2f);                                     // the supporter let go at t=2
            Assert.True(t.AcceptsNewLink(1, 2.2f));              // the grabber saw it reaching a relay hop later
            Assert.True(!t.AcceptsNewLink(1, 2f + GrabReach.HostNewLinkSlack + 0.01f));
            Assert.True(GrabReach.HostDropAfter > GrabReach.DropGrace);   // the host backstop never beats the grabber's own drop
            Assert.True(!t.AcceptsNewLink(7, 0f));               // unknown peer
            t.Remove(1);
            Assert.True(!t.Known(1) && !t.Reaching(1));
        }

        [Test]
        public static void ChainsNeedASpareHandOnEverySupporter()
        {
            // 0 on the wall with one hand, reaching with the other; 1 holds 0 with one hand and reaches with the other;
            // 2 holds 1 with both hands; 3 wants to grab 2.
            var links = new List<GrabLinks>
            {
                L(0, GrabHand.World, GrabHand.None),
                L(1, GrabHand.OnPlayer(0), GrabHand.None),
                L(2, GrabHand.OnPlayer(1), GrabHand.OnPlayer(1)),
            };
            var t = new ReachTable();
            // masks as their owners sample them: a holding hand is never free
            t.Set(0, GrabReach.Mask(H(false, true), H(true, true)), 0f);
            t.Set(1, GrabReach.Mask(H(false, true), H(true, true)), 0f);
            t.Set(2, GrabReach.Mask(H(false, true), H(false, true)), 0f);
            Assert.True(t.Reaching(0) && GrabReach.SupporterHasSpareHand(links, 0));
            Assert.True(t.Reaching(1) && GrabReach.SupporterHasSpareHand(links, 1));
            Assert.True(!t.Reaching(2) && !GrabReach.SupporterHasSpareHand(links, 2));
            Assert.Equal(GrabRefusal.NotReaching, GrabReach.Check(links, 3, 2, t.Reaching(2)));
            Assert.Equal(GrabRefusal.None, GrabReach.Check(links, 3, 1, t.Reaching(1)));   // 1 still has its reaching hand
            // the chain carries its weight as before (1 carries itself, 2 and 3)
            links.Add(L(3, GrabHand.OnPlayer(1), GrabHand.None));
            Assert.Near(3f, ChainMath.Load(links, 1), 1e-5f);
        }
    }
}
