using System;
using System.Collections.Generic;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Remaining world devices (see also <see cref="WorldStates"/>, <see cref="Ropes"/>, <see cref="Traps"/>):
    /// <list type="bullet">
    /// <item><b>ENV_WarpFissure</b>: peek/open is monotonic world state (client reports, host records and broadcasts).
    /// Blinking through it (OnBlinkStart/End/Teleport) is the blinker's own experience; other peers only hear
    /// "fissure:use" and learn who used it.</item>
    /// <item><b>Computer apps</b>: App_Unlocker / App_FrequencyUnlocker play "unlock" on their computer's
    /// UT_EventController (doors, lifts). That event is replicated (host validates, re-runs, relays). Their flags go
    /// through FlagSync (World) and roach costs through the shared pool (Economy).</item>
    /// <item><b>App_ItemPrinter / ENV_ItemPrinter</b>: a client's print is executed by the host (items spawned there
    /// and replicated by runtime adoption); crafts left are host state.</item>
    /// <item><b>ENV_JumpPad</b>: launching is local physics of whoever touches it; a remote player's proxy must not
    /// be launched (the force would be forwarded to its owner, who already jumped locally).</item>
    /// </list>
    /// </summary>
    public static class Devices2
    {
        internal static readonly AccessTools.FieldRef<ENV_WarpFissure, ENV_WarpFissure.FissureState> FissureStateOf =
            AccessTools.FieldRefAccess<ENV_WarpFissure, ENV_WarpFissure.FissureState>("fissureState");
        internal static readonly AccessTools.FieldRef<App_Unlocker, bool> UnlockerUnlocked = AccessTools.FieldRefAccess<App_Unlocker, bool>("unlocked");
        internal static readonly AccessTools.FieldRef<App_Unlocker, OS_Window> UnlockerWindow = AccessTools.FieldRefAccess<App_Unlocker, OS_Window>("window");
        internal static readonly AccessTools.FieldRef<App_FrequencyUnlocker, OS_Window> FrequencyWindow = AccessTools.FieldRefAccess<App_FrequencyUnlocker, OS_Window>("window");
        internal static readonly AccessTools.FieldRef<OS_Window, OS_Manager> WindowOs = AccessTools.FieldRefAccess<OS_Window, OS_Manager>("os");

        private static readonly HashSet<string> AllowedComputerEvents = new HashSet<string> { "unlock" };
        /// <summary>App_FrequencyUnlocker instances whose unlock flag was already active (sent or pre-existing).</summary>
        private static readonly Dictionary<int, bool> _freqKnown = new Dictionary<int, bool>();

        public static int FissureReports, FissureUses, ComputerEvents, Prints, JumpPadSkips;

        public static void Init()
        {
            Net.On<FissureEvent>(OnFissure);
            Net.On<ComputerEvent>(OnComputer);
            Net.On<PrinterPrint>(OnPrint);
        }

        public static void Reset() => _freqKnown.Clear();

        // ======================= warp fissure =======================

        private static int Level(ENV_WarpFissure.FissureState s)
            => s == ENV_WarpFissure.FissureState.none ? 0 : s == ENV_WarpFissure.FissureState.peeked ? 1 : 2;

        /// <summary>Peek/Open postfix. <paramref name="before"/> = fissure level before the call.</summary>
        internal static void AfterFissureChange(ENV_WarpFissure f, int before, FissureEventKind kind)
        {
            if (!Net.Active || f == null) return;
            int now = Level(FissureStateOf(f));
            if (now <= before) return;
            if (Net.IsHost) { WorldStates.Record(f, WorldStateKind.Fissure, now); return; }
            if (Net.Suppressed || !StaticIds.TryGet(f.transform, out var id)) return;
            FissureReports++;
            Net.Send(new FissureEvent { Id = id, Kind = kind, Peer = Net.LocalPeer }, Target.Host);
        }

        internal static int FissureLevel(ENV_WarpFissure f) => f == null ? 0 : Level(FissureStateOf(f));

        /// <summary>Client: apply the host's fissure level (called inside WorldStates' apply scope).</summary>
        internal static bool ApplyFissure(ENV_WarpFissure f, int value)
        {
            if (f == null) return false;
            int cur = Level(FissureStateOf(f));
            if (value <= cur) return false;
            if (value >= 1 && cur == 0) f.PeekFissure();
            if (value >= 2) f.OpenFissure();
            return Level(FissureStateOf(f)) != cur;
        }

        /// <summary>OnBlinkTeleport postfix: the local player went through.</summary>
        internal static void AfterBlinkTeleport(ENV_WarpFissure f)
        {
            if (!Net.Active || Net.Suppressed || f == null || f.fissureOpen <= 0.1f || !StaticIds.TryGet(f.transform, out var id)) return;
            FissureUses++;
            Net.Send(new FissureEvent { Id = id, Kind = FissureEventKind.Used, Peer = Net.LocalPeer }, Net.IsHost ? Target.Others : Target.Host);
        }

        private static void OnFissure(FissureEvent m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var f = InteractScope.Resolve<ENV_WarpFissure>(m.Id);
            if (f == null) return;
            if (Net.IsHost)
            {
                if (!InteractScope.InRange(ctx.Sender, f.transform.position, 80f)) return;
                if (m.Kind == FissureEventKind.Used)
                {
                    FissureUsed(f, ctx.Sender);
                    Net.Send(new FissureEvent { Id = m.Id, Kind = FissureEventKind.Used, Peer = ctx.Sender }, Target.AllExcept(ctx.Sender));
                    return;
                }
                using (InteractScope.Apply())
                {
                    try { if (m.Kind == FissureEventKind.Peek) f.PeekFissure(); else f.OpenFissure(); }   // postfix records + broadcasts
                    catch (Exception e) { CtLog.Warn("[Fissure] apply: " + e.Message); }
                }
                return;
            }
            if (ctx.FromHost && m.Kind == FissureEventKind.Used) FissureUsed(f, m.Peer);
        }

        private static void FissureUsed(ENV_WarpFissure f, byte peer)
        {
            FissureUses++;
            CtLog.Info($"[Fissure] peer {peer} used warp fissure {f.name}");
            try { f.clipHandler?.PlaySound("fissure:use"); } catch { }
        }

        // ======================= computers =======================

        private static OS_Computer_Interface ComputerOf(OS_Window w)
        {
            if (w == null) return null;
            var os = WindowOs(w);
            return os != null ? os.worldInterface : null;
        }

        /// <summary>App_Unlocker.Unlock postfix.</summary>
        internal static void AfterUnlock(App_Unlocker app, bool wasUnlocked)
        {
            if (!Net.Active || Net.Suppressed || wasUnlocked || app == null || !UnlockerUnlocked(app)) return;
            SendComputerEvent(ComputerOf(UnlockerWindow(app)), "unlock");
        }

        internal static void FrequencyStarted(App_FrequencyUnlocker app)
        {
            if (app == null) return;
            _freqKnown[app.GetInstanceID()] = !string.IsNullOrEmpty(app.unlockTargetFlag) && CL_GameManager.HasActiveFlag(app.unlockTargetFlag);
        }

        /// <summary>App_FrequencyUnlocker.Update postfix: the scan coroutine set the unlock flag → its "unlock" event ran.</summary>
        internal static void FrequencyTick(App_FrequencyUnlocker app)
        {
            if (!Net.Active || app == null || string.IsNullOrEmpty(app.unlockTargetFlag)) return;
            int key = app.GetInstanceID();
            if (!_freqKnown.TryGetValue(key, out var known)) { FrequencyStarted(app); return; }
            if (known || !CL_GameManager.HasActiveFlag(app.unlockTargetFlag)) return;
            _freqKnown[key] = true;
            SendComputerEvent(ComputerOf(FrequencyWindow(app)), "unlock");
        }

        private static void SendComputerEvent(OS_Computer_Interface pc, string ev)
        {
            if (pc == null || !InteractScope.TryGetId(pc, out var id)) return;
            ComputerEvents++;
            Net.Send(new ComputerEvent { Id = id, EventName = ev }, Net.IsHost ? Target.Others : Target.Host);
        }

        private static void OnComputer(ComputerEvent m, MessageContext ctx)
        {
            if (ctx.IsLocal || m.EventName == null || !AllowedComputerEvents.Contains(m.EventName)) return;
            if (!Net.IsHost && !ctx.FromHost) return;
            var pc = InteractScope.Resolve<OS_Computer_Interface>(m.Id);
            if (pc == null) return;
            if (Net.IsHost && !InteractScope.InRange(ctx.Sender, pc.transform.position, 20f)) return;
            using (InteractScope.Apply())
            {
                try { pc.GetEventController()?.PlayEvent(m.EventName); }
                catch (Exception e) { CtLog.Warn("[Computer] event: " + e.Message); }
            }
            ComputerEvents++;
            if (Net.IsHost) Net.Send(m, Target.AllExcept(ctx.Sender));
        }

        // ======================= item printer =======================

        /// <summary>ENV_ItemPrinter.CreateItem prefix. True = run vanilla (host / single player).</summary>
        internal static bool BeforePrinterCreate(ENV_ItemPrinter p, GameObject itemObject)
        {
            if (!Net.IsClient) return true;
            if (InteractScope.ClientWorldEffectsBlocked || p == null || itemObject == null) return false;
            if (!InteractScope.TryGetId(p, out var id) || !FindItem(p, itemObject, out int r, out int i)) return false;
            Prints++;
            Net.Send(new PrinterPrint { Id = id, Recipe = r, Item = i }, Target.Host);
            return false;
        }

        private static bool FindItem(ENV_ItemPrinter p, GameObject go, out int recipe, out int item)
        {
            recipe = item = -1;
            if (p.itemPrinterRecipes == null) return false;
            for (int r = 0; r < p.itemPrinterRecipes.Count; r++)
            {
                var rec = p.itemPrinterRecipes[r];
                if (rec == null || rec.items == null) continue;
                for (int i = 0; i < rec.items.Count; i++)
                    if (rec.items[i] != null && rec.items[i].gameObject == go) { recipe = r; item = i; return true; }
            }
            return false;
        }

        /// <summary>ENV_ItemPrinter.CreateItem postfix (host): crafts left.</summary>
        internal static void AfterPrinterCreate(ENV_ItemPrinter p)
        {
            if (Net.IsHost && p != null) WorldStates.Record(p, WorldStateKind.PrinterCrafts, WorldStates.PrinterCrafts(p));
        }

        private static void OnPrint(PrinterPrint m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            var p = InteractScope.Resolve<ENV_ItemPrinter>(m.Id);
            if (p == null || p.itemPrinterRecipes == null || m.Recipe < 0 || m.Recipe >= p.itemPrinterRecipes.Count) return;
            var rec = p.itemPrinterRecipes[m.Recipe];
            if (rec == null || rec.items == null || m.Item < 0 || m.Item >= rec.items.Count || rec.items[m.Item] == null) return;
            if (!InteractScope.InRange(ctx.Sender, p.transform.position, 20f)) return;
            if (m.Item == 0)
            {
                if (WorldStates.PrinterCrafts(p) < 1 && p.maxCrafts > 0) { CtLog.Warn($"[Printer] peer {ctx.Sender}: no crafts left"); return; }
                WorldStates.PrinterCrafts(p)--;
            }
            Prints++;
            try { p.CreateItem(rec.items[m.Item].gameObject); }      // host spawn → runtime adoption replicates it
            catch (Exception e) { CtLog.Warn("[Printer] create: " + e.Message); }
        }

        // ======================= jump pad =======================

        /// <summary>ENV_JumpPad.Jump prefix. True = run vanilla.</summary>
        internal static bool BeforeJump(ENV_JumpPad pad, Transform t)
        {
            if (!Net.Active || t == null || t.GetComponentInParent<RemotePlayerProxy>() == null) return true;
            JumpPadSkips++;
            try { if (pad.jumpSound != null) AudioManager.PlaySound(pad.jumpSound, pad.transform.position, pad.jumpVolume); } catch { }
            return false;
        }

        public static string Describe() => $"fissure reports={FissureReports} uses={FissureUses}; computer events={ComputerEvents}; prints={Prints}; jumppad proxy skips={JumpPadSkips}";
    }
}
