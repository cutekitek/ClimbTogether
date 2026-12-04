using System.Collections.Generic;
using ClimbTogether.Networking;

namespace ClimbTogether.Tests
{
    public static class KeyBindTests
    {
        // UnityEngine.KeyCode values used below
        private const int T = 116, V = 118, B = 98, E = 101, Q = 113, Space = 32, Escape = 27, F7 = 288, F8 = 289, Mouse0 = 323, Mouse2 = 325;

        private static List<KeySlot> Defaults() => new List<KeySlot>
        {
            new KeySlot("menu", 0, F7), new KeySlot("chat", 0, T), new KeySlot("overlay", 0, F8), new KeySlot("ping", 0, V),
            new KeySlot("ptt", 0, B),
            new KeySlot("next", 0, Mouse0), new KeySlot("next", 1, E), new KeySlot("next", 2, 93),
            new KeySlot("prev", 0, 324), new KeySlot("prev", 1, Q), new KeySlot("prev", 2, 91),
            new KeySlot("skip", 0, Space),
        };

        private static bool Share(string a, string b) => (a == "skip" && (b == "next" || b == "prev"));

        [Test]
        public static void DefaultBindingsHaveNoConflicts()
        {
            Assert.Equal(0, KeyBindModel.Conflicts(Defaults(), Share).Count);
        }

        [Test]
        public static void SameKeyOnTwoActionsConflicts()
        {
            var s = Defaults();
            KeyBindModel.Assign(s, "ping", 0, T);
            var c = KeyBindModel.Conflicts(s, Share);
            Assert.Equal(1, c.Count);
            Assert.True((c[0].A.Action == "chat" && c[0].B.Action == "ping") || (c[0].A.Action == "ping" && c[0].B.Action == "chat"), c[0].ToString());
            Assert.Equal(1, KeyBindModel.ConflictingActions(s, "ping", T, Share).Count);
            Assert.Equal("chat", KeyBindModel.ConflictingActions(s, "ping", T, Share)[0]);
        }

        [Test]
        public static void SharedPairsAndUnboundSlotsDoNotConflict()
        {
            var s = Defaults();
            KeyBindModel.Assign(s, "skip", 0, E);      // skip and next may share (never active together)
            Assert.Equal(0, KeyBindModel.Conflicts(s, Share).Count);
            KeyBindModel.Assign(s, "prev", 1, E);      // next and prev may not
            Assert.Equal(1, KeyBindModel.Conflicts(s, Share).Count);
            KeyBindModel.Assign(s, "chat", 0, KeyBindModel.None);
            KeyBindModel.Assign(s, "ping", 0, KeyBindModel.None);
            Assert.Equal(1, KeyBindModel.Conflicts(s, Share).Count, "two unbound slots are not a conflict");
            Assert.Equal(0, KeyBindModel.ConflictingActions(s, "chat", KeyBindModel.None, Share).Count);
        }

        [Test]
        public static void AssignClearsDuplicateSlotOfSameAction()
        {
            var s = Defaults();
            var changed = KeyBindModel.Assign(s, "next", 0, E);   // E was already slot 1 of "next"
            Assert.Equal(2, changed.Count);
            Assert.Equal(E, s[5].Key);
            Assert.Equal(KeyBindModel.None, s[6].Key);
            Assert.Equal(0, KeyBindModel.Assign(s, "next", 0, E).Count, "same key again: nothing changes");
            Assert.Equal(0, KeyBindModel.Assign(s, "nosuch", 0, E).Count);
        }

        [Test]
        public static void CaptureCancelsOnEscapeAndRejectsForbidden()
        {
            var forbid = new HashSet<int> { Mouse0 };
            Assert.Equal(CaptureOutcome.Cancelled, KeyBindModel.Capture(Escape, Escape, forbid));
            Assert.Equal(CaptureOutcome.Rejected, KeyBindModel.Capture(Mouse0, Escape, forbid));
            Assert.Equal(CaptureOutcome.Rejected, KeyBindModel.Capture(KeyBindModel.None, Escape, forbid));
            Assert.Equal(CaptureOutcome.Assigned, KeyBindModel.Capture(Mouse2, Escape, forbid));
            Assert.Equal(CaptureOutcome.Assigned, KeyBindModel.Capture(Mouse0, Escape, null));
        }

        [Test]
        public static void IsDefaultComparesEverySlot()
        {
            Assert.True(KeyBindModel.IsDefault(new[] { Mouse0, E, 93 }, new[] { Mouse0, E, 93 }));
            Assert.True(!KeyBindModel.IsDefault(new[] { Mouse0, KeyBindModel.None, 93 }, new[] { Mouse0, E, 93 }));
            Assert.True(KeyBindModel.IsDefault(new[] { V }, new[] { V, KeyBindModel.None }));
        }
    }
}
