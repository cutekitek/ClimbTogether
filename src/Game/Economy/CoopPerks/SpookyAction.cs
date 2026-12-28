using System;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Economy.CoopPerks
{
    public static class SpookyAction
    {
        public const float Range = 30f;
        public const float HoldTime = 0.3f;
        public const float Cooldown = 30f;
        public const float GripCost = 5f;
        public const float ArrivalRadius = 2f;
        public const float PickPadding = 24f;
        public const float HostRangeTolerance = 3f;
        public const string CrosshairId = "ct_spooky";

        internal enum Mode : byte { Go, Pull }

        private static PerkModule_HoldDrop_Teleport _vanilla;
        private static bool _vanillaSearched;
        private static float _fxTimer;
        internal static bool BlockVanilla;
        internal static readonly float[] DevHoldUntil = new float[2];
        internal static float DevCrouchUntil;
        public static int Gos, Pulls, Fails;

        internal static PerkModule_HoldDrop_Teleport Vanilla
        {
            get
            {
                if (_vanilla != null || _vanillaSearched) return _vanilla;
                if (!GameAssets.Ready) return null;
                _vanillaSearched = true;
                foreach (var p in GameAssets.All(db => db.perkAssets))
                {
                    if (p?.modules == null) continue;
                    foreach (var m in p.modules)
                        if (m is PerkModule_HoldDrop_Teleport t) { _vanilla = t; CtLog.Info($"[CoopPerks] Spooky Action borrows the hold marker, sounds and teleport effect of {p.id}"); return _vanilla; }
                }
                CtLog.Warn("[CoopPerks] Spooky Action: no vanilla hold-drop teleport perk found; it works without its effects");
                return null;
            }
        }

        internal static void PlayArrivalFx() => _fxTimer = 1f;

        internal static void PlaySound(AudioClip clip, Vector3 at, float volume = 1f)
        {
            if (clip == null) return;
            try { AudioManager.PlaySound(clip, at, volume); } catch (Exception e) { CtLog.Debug("[CoopPerks] spooky sound: " + e.Message); }
        }

        internal static void PlayFail(ENT_Player p)
        {
            Fails++;
            try { if (p?.clipHandler != null && p.clipHandler.HasSound("perk:loss")) p.clipHandler.PlaySound("perk:loss"); } catch { }
        }

        internal static void TickGlobal()
        {
            if (_fxTimer <= 0f) return;
            var v = Vanilla;
            if (v == null || v.teleportFX == null) { _fxTimer = 0f; return; }
            try { FXManager.fxZones.Enqueue(new FXManager.FXZoneStore { blend = _fxTimer, priority = 25, data = v.teleportFX }, 30); }
            catch (Exception e) { CtLog.Debug("[CoopPerks] spooky fx: " + e.Message); _fxTimer = 0f; }
            _fxTimer -= Time.deltaTime * Mathf.Max(0.1f, v.teleportFXDecay);
        }

        internal static void ResetGlobal()
        {
            SpookyOutline.HideAll();
            BlockVanilla = false;
            _fxTimer = 0f;
        }

        internal static void MoveLocal(ENT_Player me, Vector3 pivot, Vector3 face, bool keepGrip)
        {
            var grips = new float[me.hands.Length];
            for (int i = 0; i < grips.Length; i++) grips[i] = me.hands[i].gripStrength;
            ushort level = LevelSpace.ToLocal(face, out _);
            AdminMoves.SwitchBranchTo(level);
            var d = face - pivot; d.y = 0f;
            float yaw = d.sqrMagnitude < 0.01f ? me.transform.eulerAngles.y : Quaternion.LookRotation(d).eulerAngles.y;
            me.Teleport(pivot, Quaternion.Euler(0f, yaw, 0f), false);
            me.SetPlayerRotation(new Vector3(0f, yaw, 0f));
            me.ClearGrapple();
            if (keepGrip) for (int i = 0; i < grips.Length; i++) me.hands[i].gripStrength = grips[i];
            LocalPlayerSync.ForceResend();
        }

        internal static bool GrabBody(ENT_Player me, int hand, PlayerGrabBody body)
        {
            if (me == null || body == null || body.Hold == null || hand < 0) return false;
            try
            {
                var h = me.hands[hand];
                if (!h.IsFree()) return false;
                h.GrabHold(body.transform, body.transform.position + Vector3.down * 0.3f);
                return true;
            }
            catch (Exception e) { CtLog.Warn("[CoopPerks] spooky grab: " + e.Message); return false; }
        }

        internal static bool GrabHold(ENT_Player me, int hand, CL_Handhold hold)
        {
            if (me == null || hold == null || hand < 0) return false;
            try
            {
                var h = me.hands[hand];
                if (!h.IsFree()) return false;
                h.GrabHold(hold.transform, hold.transform.position + -hold.transform.forward * 0.15f);
                return true;
            }
            catch (Exception e) { CtLog.Warn("[CoopPerks] spooky handhold grab: " + e.Message); return false; }
        }

        private static readonly FieldInfo _vHoldTime = AccessTools.Field(typeof(PerkModule_HoldDrop_Teleport), "holdTime");
        private static readonly FieldInfo _vTarget = AccessTools.Field(typeof(PerkModule_HoldDrop_Teleport), "blinkTargetPosition");

        internal static void QuietVanilla(ENT_Player p)
        {
            if (p?.perks == null) return;
            foreach (var perk in p.perks)
            {
                if (perk?.modules == null) continue;
                foreach (var m in perk.modules)
                {
                    if (!(m is PerkModule_HoldDrop hd) || m is PerkModule_SpookyAction) continue;
                    try
                    {
                        if (hd is PerkModule_HoldDrop_Teleport)
                        {
                            if (_vHoldTime?.GetValue(hd) is float[] ht) for (int i = 0; i < ht.Length; i++) ht[i] = 0f;
                            _vTarget?.SetValue(hd, new Vector3(float.NaN, float.NaN, float.NaN));
                        }
                        else
                        {
                            var f = AccessTools.Field(hd.GetType(), "holdTime");
                            if (f?.GetValue(hd) is float[] ht) for (int i = 0; i < ht.Length; i++) ht[i] = 0f;
                        }
                    }
                    catch (Exception e) { CtLog.Debug("[CoopPerks] quiet vanilla hold: " + e.Message); }
                }
            }
        }

        public static string Describe() => $"spooky go={Gos} pull={Pulls} fail={Fails} blockVanilla={BlockVanilla} vanilla={(_vanilla != null ? "found" : _vanillaSearched ? "missing" : "?")} module={(PerkModule_SpookyAction.Local != null ? PerkModule_SpookyAction.Local.Debug() : "none")}";
    }

    [Serializable]
    public class PerkModule_SpookyAction : CoopPerkModule
    {
        private enum State { Idle, Aiming, Locked, Spent }

        private State _state;
        private int _hand = -1;
        private SpookyAction.Mode _mode;
        private float _held;
        private byte _candidate = NetConst.InvalidPeer;
        private byte _target = NetConst.InvalidPeer;
        private float _cooldown;
        private ParticleSystem _marker;
        private CL_Lamp _markerLamp;
        private UI_CrosshairController.Crosshair _crosshair;
        private bool _crosshairOn;
        private readonly List<SpookyTargets.Mate> _mates = new List<SpookyTargets.Mate>();
        private readonly HashSet<byte> _shown = new HashSet<byte>();
        private float[] _pullTaken;
        private byte _pullTarget = NetConst.InvalidPeer;
        private float _pullSentAt;

        internal static PerkModule_SpookyAction Local;

        public override void Initialize(Perk p, bool firstTime)
        {
            base.Initialize(p, firstTime);
            Local = this;
        }

        public override void Update()
        {
            base.Update();
            if (Owner == null || Player == null) return;
            Local = this;
            var p = Player;
            if (_cooldown > 0f)
            {
                _cooldown = Mathf.Max(0f, _cooldown - Time.deltaTime);
                Owner.SetBarValue(1f - _cooldown / SpookyAction.Cooldown);
                if (_cooldown <= 0f) SpookyAction.PlaySound(SpookyAction.Vanilla?.recoverySound, p.transform.position, 0.4f);
            }
            else Owner.SetBarValue(1f);
            if (_pullTarget != NetConst.InvalidPeer && Time.unscaledTime - _pullSentAt > 15f) _pullTarget = NetConst.InvalidPeer;

            int holding = HoldingHand(p);
            _lastUpdate = Time.unscaledTime;
            if (holding >= 0 && _state == State.Idle) _why = _cooldown > 0f ? "cooldown" : CanStart(p) ? "" : $"cannot start (enabled {CoopPerkConfig.Enabled}, out of play {Spectator.IsOutOfPlay(p)}, riding {SpookyTargets.Riding(Net.LocalPeer)})";
            else if (holding < 0 && _state == State.Idle && Time.unscaledTime < SpookyAction.DevHoldUntil[0]) _why = HoldWhy(p);
            switch (_state)
            {
                case State.Idle:
                    if (holding >= 0 && _cooldown <= 0f && CanStart(p)) Begin(p, holding);
                    break;
                case State.Aiming:
                    if (holding != _hand) { End(); break; }
                    _mode = ModeNow(p);
                    _held += Time.deltaTime;
                    SpookyTargets.Collect(p, _mates);
                    _candidate = SpookyTargets.Pick(p.cam != null ? p.cam : Camera.main, _mates);
                    if (_held >= SpookyAction.HoldTime)
                    {
                        if (_candidate != NetConst.InvalidPeer) Lock(p, _candidate);
                        else { PassToVanilla(); break; }
                    }
                    Draw(p);
                    break;
                case State.Locked:
                    if (holding != _hand) { Release(p); break; }
                    UpdateMode(p);
                    SpookyTargets.Collect(p, _mates);
                    if (!StillValid(p)) { Cancel(p, "target left range, died or changed level"); break; }
                    Draw(p);
                    break;
                case State.Spent:
                    if (holding != _hand) End();
                    break;
            }
        }

        private float _lastUpdate = -1f;
        private string _why = "";

        internal string Debug() => $"{_state} hand={_hand} held={_held:0.0} cd={_cooldown:0.0} candidate={_candidate} updated={(Time.unscaledTime - _lastUpdate):0.0}s ago why={_why}";

        private static int HoldingHand(ENT_Player p)
        {
            if (p.hands == null) return -1;
            bool blocked;
            try { blocked = OS_Manager.IsAnyComputerInUse() || p.IsMoveLocked(); } catch { blocked = true; }
            if (blocked) return -1;
            for (int i = 0; i < p.hands.Length; i++)
            {
                var h = p.hands[i];
                bool dev = i < SpookyAction.DevHoldUntil.Length && Time.unscaledTime < SpookyAction.DevHoldUntil[i];
                try { if (h.IsFree() && (dev || InputManager.GetButton(h.throwButton).Pressed)) return i; } catch { }
            }
            return -1;
        }

        private static string HoldWhy(ENT_Player p)
        {
            try
            {
                var h = p.hands != null && p.hands.Length > 0 ? p.hands[0] : null;
                return $"not holding (computer {OS_Manager.IsAnyComputerInUse()}, move locked {p.IsMoveLocked()}, hand0 free {(h != null && h.IsFree())})";
            }
            catch (Exception e) { return "not holding: " + e.Message; }
        }

        private static bool CanStart(ENT_Player p)
        {
            if (!CoopPerkConfig.Enabled || Spectator.IsOutOfPlay(p) || SpookyTargets.Riding(Net.LocalPeer)) return false;
            foreach (var np in PlayerRegistry.InRun) if (np != null && !np.IsLocal && np.Alive) return true;
            return false;
        }

        private void Begin(ENT_Player p, int hand)
        {
            _state = State.Aiming;
            _hand = hand;
            _held = 0f;
            _candidate = _target = NetConst.InvalidPeer;
            _mode = ModeNow(p);
            ShowCrosshair();
        }

        private static SpookyAction.Mode ModeNow(ENT_Player p)
        {
            bool crouch = false;
            try { crouch = Time.unscaledTime < SpookyAction.DevCrouchUntil || p.IsCrouching() || InputManager.GetButton("Crouch").Pressed; } catch { }
            return crouch ? SpookyAction.Mode.Pull : SpookyAction.Mode.Go;
        }

        private void UpdateMode(ENT_Player p)
        {
            var now = ModeNow(p);
            if (now == _mode) return;
            _mode = now;
            SpookyAction.PlaySound(SpookyAction.Vanilla?.holdStartSound, p.transform.position, 0.5f);
            CtLog.Info($"[CoopPerks] Spooky Action: switched to {(now == SpookyAction.Mode.Pull ? "pull" : "go")} before release");
        }

        private void Lock(ENT_Player p, byte target)
        {
            _target = target;
            _state = State.Locked;
            SpookyAction.BlockVanilla = true;
            SpookyAction.QuietVanilla(p);
            var v = SpookyAction.Vanilla;
            SpookyAction.PlaySound(v?.holdStartSound, p.transform.position);
            if (_marker == null && v?.blinkTargetEffectAsset != null)
            {
                try
                {
                    _marker = UnityEngine.Object.Instantiate(v.blinkTargetEffectAsset);
                    _markerLamp = _marker.GetComponentInChildren<CL_Lamp>();
                }
                catch (Exception e) { CtLog.Debug("[CoopPerks] spooky marker: " + e.Message); }
            }
            CtLog.Info($"[CoopPerks] Spooky Action: locked on {PlayerGrab.NameOf(target)} ({_mode})");
        }

        private void PassToVanilla()
        {
            _state = State.Spent;
            ClearVisuals();
        }

        private void Cancel(ENT_Player p, string why)
        {
            CtLog.Info($"[CoopPerks] Spooky Action cancelled: {why}");
            SpookyAction.PlayFail(p);
            _state = State.Spent;
            _target = NetConst.InvalidPeer;
            ClearVisuals();
        }

        private void End()
        {
            _state = State.Idle;
            _hand = -1;
            _held = 0f;
            _candidate = _target = NetConst.InvalidPeer;
            SpookyAction.BlockVanilla = false;
            ClearVisuals();
        }

        private bool TargetMate(out SpookyTargets.Mate mate)
        {
            foreach (var m in _mates) if (m.Peer == _target) { mate = m; return true; }
            mate = default;
            return false;
        }

        private bool StillValid(ENT_Player p)
        {
            if (Spectator.IsOutOfPlay(p) || !CoopPerkConfig.Enabled) return false;
            if (!TargetMate(out var m) || !m.InRange) return false;
            return !SpookyTargets.Riding(Net.LocalPeer) && !SpookyTargets.Riding(_target);
        }

        private void Release(ENT_Player p)
        {
            byte target = _target;
            var mode = _mode;
            int hand = _hand;
            SpookyTargets.Mate mate = default;
            bool ok = StillValid(p) && TargetMate(out mate);
            End();
            if (!ok) return;
            CtLog.Info($"[CoopPerks] Spooky Action released on {PlayerGrab.NameOf(target)}: {(mode == SpookyAction.Mode.Pull ? "pull them here" : "go to them")}");
            if (mode == SpookyAction.Mode.Go) Go(p, hand, mate);
            else Pull(p, hand, target);
        }

        private void Go(ENT_Player p, int hand, SpookyTargets.Mate mate)
        {
            var v = SpookyAction.Vanilla;
            bool hanging = mate.Remote != null && mate.Remote.HasState && mate.Remote.Current.Has(PoseFlags.Hanging);
            string how = null;
            if (hanging && PlayerReach.Table.Reaching(mate.Peer) && SpookyTargets.TryBelowBody(p, mate.Peer, out var below, out var body))
            {
                SpookyAction.MoveLocal(p, below, mate.Pos, true);
                Pay(p);
                if (SpookyAction.GrabBody(p, SpookyTargets.FreeHand(p, hand), body)) how = "grabbing their hand";
                else how = "below them";
            }
            else if (SpookyTargets.TryStand(p, mate.Pos, out var stand))
            {
                SpookyAction.MoveLocal(p, stand, mate.Pos, true);
                Pay(p);
                how = "standing next to them";
            }
            else if (SpookyTargets.TryHandhold(p, mate.Pos, out var hold, out var at))
            {
                SpookyAction.MoveLocal(p, at, hold.transform.position, true);
                Pay(p);
                SpookyAction.GrabHold(p, SpookyTargets.FreeHand(p, hand), hold);
                how = "on a handhold next to them";
            }
            if (how == null)
            {
                CtLog.Info($"[CoopPerks] Spooky Action: no room next to {PlayerGrab.NameOf(mate.Peer)}, nothing happens");
                SpookyAction.PlayFail(p);
                return;
            }
            SpookyAction.Gos++;
            _cooldown = SpookyAction.Cooldown;
            SpookyAction.PlayArrivalFx();
            SpookyAction.PlaySound(v?.holdReleaseSound, p.transform.position);
            CtLog.Info($"[CoopPerks] Spooky Action: went to {PlayerGrab.NameOf(mate.Peer)} ({how})");
        }

        private float[] Pay(ENT_Player p)
        {
            var before = new float[p.hands.Length];
            for (int i = 0; i < before.Length; i++) before[i] = p.hands[i].gripStrength;
            try { p.DamageGripStrength(SpookyAction.GripCost); } catch (Exception e) { CtLog.Debug("[CoopPerks] spooky grip cost: " + e.Message); }
            var taken = new float[before.Length];
            for (int i = 0; i < before.Length; i++) taken[i] = Mathf.Max(0f, before[i] - p.hands[i].gripStrength);
            return taken;
        }

        private void Pull(ENT_Player p, int hand, byte target)
        {
            _pullTaken = Pay(p);
            _pullTarget = target;
            _pullSentAt = Time.unscaledTime;
            _cooldown = SpookyAction.Cooldown;
            PlayerReach.HoldOpen(hand, 4f);
            SpookyAction.PlaySound(SpookyAction.Vanilla?.holdReleaseSound, p.transform.position);
            SpookyNet.RequestPull(target, (byte)Mathf.Clamp(hand, 0, 1));
            CtLog.Info($"[CoopPerks] Spooky Action: pulling {PlayerGrab.NameOf(target)}");
        }

        internal void OnPullResult(byte target, bool ok, string text)
        {
            if (target != _pullTarget) return;
            _pullTarget = NetConst.InvalidPeer;
            if (ok) { SpookyAction.Pulls++; return; }
            _cooldown = 0f;
            var p = Player;
            if (p != null && _pullTaken != null)
                for (int i = 0; i < _pullTaken.Length && i < p.hands.Length; i++)
                    if (_pullTaken[i] > 0f) p.hands[i].AddGripStrength(_pullTaken[i]);
            _pullTaken = null;
            SpookyAction.PlayFail(p);
            if (!string.IsNullOrEmpty(text)) CtLog.Info($"[CoopPerks] Spooky Action pull failed: {text}");
        }

        private void ShowCrosshair()
        {
            var v = SpookyAction.Vanilla;
            var ui = CL_UIManager.instance;
            if (v == null || ui == null || ui.crosshairController == null || v.crosshair.sprite == null) return;
            try
            {
                _crosshair = ui.crosshairController.AddCrosshair(SpookyAction.CrosshairId, v.crosshair.sprite, v.crosshair.size > 0f ? v.crosshair.size : 64f);
                _crosshairOn = true;
                if (_crosshair.crosshairImage != null) _crosshair.crosshairImage.color = new Color(1f, 1f, 1f, 0.35f);
            }
            catch (Exception e) { CtLog.Debug("[CoopPerks] spooky crosshair: " + e.Message); }
        }

        private void HideCrosshair()
        {
            if (!_crosshairOn) return;
            _crosshairOn = false;
            try { CL_UIManager.instance?.crosshairController?.RemoveCrosshair(SpookyAction.CrosshairId); } catch { }
        }

        private void Draw(ENT_Player p)
        {
            _shown.Clear();
            byte focus = _state == State.Locked ? _target : _candidate;
            float pulse = 0.75f + 0.25f * Mathf.Sin(Time.time * 9f);
            foreach (var m in _mates)
            {
                if (m.Remote?.Avatar == null) continue;
                Color c;
                if (!m.InRange) c = new Color(0.6f, 0.6f, 0.6f, 0.25f);
                else
                {
                    c = PeerPalette.Of(m.Peer);
                    c.a = m.Peer == focus ? pulse : 0.45f;
                }
                SpookyOutline.Show(m.Peer, m.Remote.Avatar, c);
                _shown.Add(m.Peer);
            }
            SpookyOutline.HideExcept(_shown);

            if (_crosshairOn && _crosshair.crosshairImage != null)
                _crosshair.crosshairImage.color = focus != NetConst.InvalidPeer ? PeerPalette.Of(focus) : new Color(1f, 1f, 1f, 0.35f);

            var v = SpookyAction.Vanilla;
            if (v?.holdBackgroundSprites != null && v.holdBackgroundSprites.Count > 0 && v.holdForegroundSprites != null && v.holdForegroundSprites.Count > 0 && _hand >= 0)
            {
                int a = Mathf.Clamp(Mathf.FloorToInt(Mathf.Clamp01(_held / SpookyAction.HoldTime) * v.holdBackgroundSprites.Count), 0, v.holdBackgroundSprites.Count - 1);
                try { p.hands[_hand].SetSprite(v.holdBackgroundSprites[a], v.holdForegroundSprites[Mathf.Min(a, v.holdForegroundSprites.Count - 1)]); } catch { }
            }

            if (_marker != null)
            {
                if (_state == State.Locked && TargetMate(out var t))
                {
                    _marker.transform.SetPositionAndRotation(t.Pos, Quaternion.identity);
                    if (!_marker.isPlaying) _marker.Play();
                    if (_markerLamp != null) _markerLamp.lampActive = true;
                }
                else StopMarker();
            }
        }

        private void StopMarker()
        {
            if (_marker == null) return;
            if (_marker.isPlaying) _marker.Stop();
            if (_markerLamp != null) _markerLamp.lampActive = false;
        }

        private void ClearVisuals()
        {
            SpookyOutline.HideAll();
            HideCrosshair();
            StopMarker();
        }

        public override void OnDestroy(Perk p)
        {
            End();
            if (_marker != null) UnityEngine.Object.Destroy(_marker.gameObject);
            _marker = null;
            if (Local == this) Local = null;
            base.OnDestroy(p);
        }

        public override string GetCounterString() => _cooldown > 0f ? Mathf.CeilToInt(_cooldown) + "s" : "";
    }

    [HarmonyPatch]
    internal static class Patch_PerkModule_HoldDrop_CanHold_Spooky
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            var seen = new HashSet<MethodBase>();
            foreach (var t in LoadableTypes.Of(typeof(PerkModule_HoldDrop).Assembly))
            {
                if (!typeof(PerkModule_HoldDrop).IsAssignableFrom(t)) continue;
                var m = t.GetMethod(nameof(PerkModule_HoldDrop.CanHold), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                if (m != null && seen.Add(m)) yield return m;
            }
        }

        private static void Postfix(PerkModule_HoldDrop __instance, ref bool __result)
        {
            if (__result && SpookyAction.BlockVanilla && Net.Active) __result = false;
        }
    }
}
