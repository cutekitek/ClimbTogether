using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    public sealed class RemoteAvatar
    {
        public GameObject Root { get; private set; }
        public Vector3 HeadPosition { get; private set; }
        public Vector3 Forward { get; private set; } = Vector3.forward;
        public bool Visible { get; private set; }
        public Vector3 Velocity { get; private set; }

        private readonly Transform _body, _head, _visor;
        private readonly Transform[] _hands = new Transform[2];
        private readonly Transform[] _arms = new Transform[2];
        private readonly Renderer[] _renderers;
        private readonly FadeMaterials _primFade;
        private readonly ProximityFade _fade = new ProximityFade();
        private readonly MaterialPropertyBlock _mpb = new MaterialPropertyBlock(), _visorMpb = new MaterialPropertyBlock();
        private readonly Color _color;
        private readonly Vector3[] _handSmoothed = new Vector3[2];
        private readonly Vector3[] _targets = new Vector3[2];
        private readonly bool[] _grip = new bool[2];
        private float _handOffset;
        private bool _handInit;
        private float _flashUntil;

        private readonly byte _peer;
        private readonly HeldItemVisual[] _held = new HeldItemVisual[HeldItems.Slots];
        private readonly float[] _useKickUntil = new float[2];

        private float _bodyHeight = 1.8f, _bodyRadius = 0.3f, _eyeHeight = 0.7f, _worldScale = 1f;
        private Vector3 _bodyCenter = Vector3.zero;

        private CharacterModel _model;
        private CharacterAsset _asset;
        private float _verticalSpeed;
        private Vector3 _lastWorld;
        private Vector3 _carried;
        private bool _hasLastWorld;
        private float _planarSpeed;
        private float _airTime;
        private const float AirGrace = 0.25f;
        private const float MoveDeadZone = 0.15f;
        private const float MinStride = 1.5f;
        private const float MaxPlanarSpeed = 25f;
        private const float HandReach = 0.55f;
        private string _characterId;
        private bool _renderersDirty = true;

        public string CharacterId => _characterId ?? "";

        public void CollectRenderers(System.Collections.Generic.List<Renderer> into)
        {
            into.Clear();
            if (Root == null || !Root.activeInHierarchy) return;
            foreach (var r in Root.GetComponentsInChildren<Renderer>(false))
                if (r != null && r.enabled && !(r is ParticleSystemRenderer) && !(r is LineRenderer) && !(r is TrailRenderer)) into.Add(r);
        }
        internal CharacterModel Model => _model;
        public bool HasModel => _model != null && _model.Root != null;

        public RemoteAvatar(byte peer, string name)
        {
            _peer = peer;
            _color = PeerPalette.Of(peer);
            Root = new GameObject("CT_RemoteAvatar_" + peer + "_" + name);

            var local = ENT_Player.playerObject;
            if (local != null && local.cCon != null)
            {
                _bodyHeight = Mathf.Max(1f, local.cCon.height);
                _bodyRadius = Mathf.Max(0.2f, local.cCon.radius);
                _bodyCenter = local.cCon.center;
                _worldScale = Mathf.Clamp(Mathf.Abs(local.transform.lossyScale.y), 0.1f, 10f);
                if (local.camTransform != null)
                    _eyeHeight = Mathf.Clamp(local.camTransform.position.y - local.transform.position.y, 0.2f, 2f);
            }

            _body = Prim(PrimitiveType.Capsule, "Body", Root.transform);
            _body.localScale = new Vector3(_bodyRadius * 2f, (_bodyHeight - 0.35f) * 0.5f, _bodyRadius * 2f);
            _body.localPosition = _bodyCenter + Vector3.down * 0.15f;

            _head = Prim(PrimitiveType.Sphere, "Head", Root.transform);
            _head.localScale = Vector3.one * 0.38f;
            _visor = Prim(PrimitiveType.Cube, "Visor", _head);
            _visor.localScale = new Vector3(0.75f, 0.25f, 0.3f);
            _visor.localPosition = new Vector3(0f, 0.08f, 0.38f);

            for (int i = 0; i < 2; i++)
            {
                _hands[i] = Prim(PrimitiveType.Sphere, i == 0 ? "HandL" : "HandR", Root.transform);
                _hands[i].localScale = Vector3.one * 0.16f;
                _arms[i] = Prim(PrimitiveType.Cylinder, i == 0 ? "ArmL" : "ArmR", Root.transform);
            }

            _renderers = Root.GetComponentsInChildren<Renderer>(true);
            _primFade = new FadeMaterials(_renderers);
            _visorMpb.SetColor("_Color", Color.black);
            _visorMpb.SetColor("_BaseColor", Color.black);
            ApplyColor(_color);
            SetVisible(false);
        }

        public void SetCharacter(string id)
        {
            id = id ?? "";
            if (id == _characterId || Root == null) return;
            _characterId = id;
            _model?.Destroy();
            _model = null;
            _asset = (id.Length > 0 ? CharacterLibrary.Get(id) : null) ?? CharacterLibrary.Get(CharacterLibrary.DefaultId);
            if (_asset != null)
                _model = CharacterModel.Create(_asset, Root.transform, (_bodyCenter + Vector3.down * (_bodyHeight * 0.5f)) * _worldScale, _bodyHeight * _worldScale);
            _renderersDirty = true;
        }

        private void TrackPlanarSpeed(Vector3 worldPos, float dt)
        {
            if (_hasLastWorld && dt > 1e-4f)
            {
                Vector3 d = worldPos - _lastWorld;
                float vy = d.y / dt;
                d.y = 0f;
                float v = d.magnitude / dt;
                if (v > MaxPlanarSpeed) v = _planarSpeed;
                if (Mathf.Abs(vy) > MaxPlanarSpeed * 2f) vy = _verticalSpeed;
                float k = 1f - Mathf.Exp(-dt * 10f);
                Vector3 raw = (worldPos - _lastWorld + _carried) / dt;
                if (raw.sqrMagnitude < MaxPlanarSpeed * MaxPlanarSpeed * 4f) Velocity = Vector3.Lerp(Velocity, raw, k);
                _planarSpeed = Mathf.Lerp(_planarSpeed, v, k);
                _verticalSpeed = Mathf.Lerp(_verticalSpeed, vy, k);
            }
            _lastWorld = worldPos;
            _carried = Vector3.zero;
            _hasLastWorld = true;
        }

        public void Carry(Vector3 by)
        {
            _lastWorld += by;
            _carried += by;
            for (int i = 0; i < 2; i++) _handSmoothed[i] += by;
        }

        public void Shift(Vector3 by)
        {
            if (Root == null) return;
            Carry(by);
            Root.transform.position += by;
            HeadPosition += by;
        }

        public void LateApply()
        {
            if (!Visible || !HasModel) return;
            _model.LateApply();
            for (int i = 0; i < 2; i++)
            {
                var v = _held[i];
                if (v == null || v.Root == null) continue;
                _model.ItemPose(i, out var pos, out var rot);
                v.Place(pos, rot, _heldLamp[i], _heldIntensity[i], _heldHide);
            }
        }

        private static Transform Prim(PrimitiveType type, string name, Transform parent)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            var col = go.GetComponent<Collider>();
            if (col != null) Object.Destroy(col);
            go.layer = 0;
            go.transform.SetParent(parent, false);
            var r = go.GetComponent<Renderer>();
            if (r != null)
            {
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On; r.receiveShadows = true;
                var m = SharedMaterial();
                if (m != null) r.sharedMaterial = m;
            }
            return go.transform;
        }

        private static Material _shared;
        private static bool _searched;

        private static Material SharedMaterial()
        {
            if (_searched) return _shared;
            _searched = true;
            foreach (var name in new[] { "Universal Render Pipeline/Unlit", "Unlit/Color", "Sprites/Default", "UI/Default" })
            {
                var sh = Shader.Find(name);
                if (sh == null || !sh.isSupported) continue;
                _shared = new Material(sh) { name = "ClimbTogether.Avatar" };
                CtLog.Info("[Players] avatar shader: " + name);
                return _shared;
            }
            CtLog.Warn("[Players] no unlit shader found for avatars; using the primitive default material");
            return null;
        }

        private void ApplyColor(Color c)
        {
            _mpb.Clear();
            _mpb.SetColor("_Color", c);
            _mpb.SetColor("_BaseColor", c);
            foreach (var r in _renderers)
            {
                if (r == null) continue;
                bool visor = r.transform == _visor;
                r.SetPropertyBlock(visor ? _visorMpb : _mpb);
            }
        }

        public Vector3 HandPoint(int i) => _handSmoothed[Mathf.Clamp(i, 0, 1)];

        public Vector3 HandWorld(int i) => HasModel && _model.HandPosition(i, out var p) ? p : HandPoint(i);

        public void Flash(float seconds = 0.25f) { _flashUntil = Time.time + seconds; }

        public void Reload(int hand, bool start) => _model?.Reload(hand, start);
        public void Swing(int hand, bool charged) => _model?.Swing(hand, charged);
        public void Fire(int hand) => _model?.Use(hand);

        public void UseKick(int hand)
        {
            if (hand < 0 || hand >= 2) return;
            _useKickUntil[hand] = Time.time + 0.18f;
        }

        public void SetVisible(bool v)
        {
            if (Root == null || Visible == v && Root.activeSelf == v) return;
            Visible = v;
            Root.SetActive(v);
            if (!v) _fade.Clear();
            if (!v) { _handInit = false; _hasLastWorld = false; _planarSpeed = 0f; _verticalSpeed = 0f; _airTime = 0f; _feetInit = false; _carried = Vector3.zero; Velocity = Vector3.zero; }
        }

        internal CharacterModel DetachModel()
        {
            var m = _model;
            _model = null;
            _characterId = null;
            _renderersDirty = true;
            return m != null && m.Root != null ? m : null;
        }

        public void Apply(Vector3 worldPos, float yaw, float pitch, bool crouch, Vector3 h0, bool g0, Vector3 h1, bool g1, float dt, HeldSlot[] held = null, PoseFlags flags = PoseFlags.Grounded, Vector2 move = default)
        {
            if (Root == null) return;
            var rot = Quaternion.Euler(0f, yaw, 0f);
            Root.transform.SetPositionAndRotation(worldPos, rot);
            Forward = rot * Vector3.forward;

            float crouchDrop = crouch ? _bodyHeight * 0.3f : 0f;
            bool prims = !HasModel;
            if (prims)
            {
                _body.localPosition = _bodyCenter + Vector3.down * (0.15f + crouchDrop * 0.5f);
                _body.localScale = new Vector3(_bodyRadius * 2f, (_bodyHeight - 0.35f - crouchDrop) * 0.5f, _bodyRadius * 2f);
            }

            _head.localPosition = new Vector3(0f, _eyeHeight - crouchDrop, 0f);
            _head.localRotation = Quaternion.Euler(pitch, 0f, 0f);
            HeadPosition = _head.position;

            Vector3 shoulderBase = worldPos + Vector3.up * (_eyeHeight - crouchDrop - 0.3f);
            Vector3 right = rot * Vector3.right;
            _targets[0] = h0; _targets[1] = h1;
            _grip[0] = g0; _grip[1] = g1;
            float offset = LevelSpace.WorldOffset().y;
            if (offset != _handOffset)
            {
                for (int i = 0; i < 2; i++) _handSmoothed[i].y += offset - _handOffset;
                _handOffset = offset;
            }
            for (int i = 0; i < 2; i++)
            {
                Vector3 shoulder = shoulderBase + right * (i == 0 ? -0.22f : 0.22f);
                Vector3 target = _targets[i];
                Vector3 d = target - shoulder;
                if (d.sqrMagnitude > 1.6f * 1.6f) target = shoulder + d.normalized * 1.6f;
                if (!_handInit) _handSmoothed[i] = target;
                _handSmoothed[i] = _grip[i] ? target : Vector3.Lerp(_handSmoothed[i], target, 1f - Mathf.Exp(-dt * 18f));
                if (!prims) continue;
                _hands[i].position = _handSmoothed[i];
                _hands[i].localScale = Vector3.one * (_grip[i] ? 0.13f : 0.16f);
                PlaceArm(_arms[i], shoulder, _handSmoothed[i]);
            }
            _handInit = true;
            TrackPlanarSpeed(worldPos, dt);
            bool swim = (flags & PoseFlags.Swim) != 0;
            _airTime = (flags & PoseFlags.Grounded) != 0 && !swim ? 0f : _airTime + dt;
            bool grounded = _airTime < AirGrace;
            bool walking = grounded && move.sqrMagnitude > MoveDeadZone * MoveDeadZone;
            if (HasModel) PlaceFeet(worldPos, (flags & PoseFlags.Grounded) != 0 && !swim, dt);
            if (HasModel)
            {
                var input = new CharacterInput
                {
                    Speed = walking ? Mathf.Max(_planarSpeed, MinStride * Mathf.Min(1f, move.magnitude)) : 0f,
                    PlanarSpeed = _planarSpeed,
                    VerticalSpeed = _verticalSpeed,
                    Pitch = pitch,
                    Yaw = yaw,
                    Move = move,
                    Grounded = grounded,
                    OnGround = (flags & PoseFlags.Grounded) != 0 && !swim,
                    Crouch = crouch,
                    Sprint = (flags & PoseFlags.Sprint) != 0,
                    Swim = swim,
                    Hanging = (flags & PoseFlags.Hanging) != 0,
                    Dead = (flags & PoseFlags.Dead) != 0,
                    GripPointL = _handSmoothed[0],
                    GripPointR = _handSmoothed[1],
                    GripL = _grip[0],
                    GripR = _grip[1],
                    ItemL = held != null && held.Length > 0 ? _asset.ItemId(held[0].Prefab) : 0,
                    ItemR = held != null && held.Length > 1 ? _asset.ItemId(held[1].Prefab) : 0,
                };
                _model.Pose(in input);
            }

            if (_flashUntil > 0f)
            {
                bool on = Time.time < _flashUntil;
                if (on) ApplyColor(Color.Lerp(_color, Color.red, 0.75f));
                else { _flashUntil = 0f; ApplyColor(_color); }
                _model?.SetTint(on ? Color.Lerp(Color.white, Color.red, 0.75f) : Color.white);
            }

            var cam = Camera.main;
            float distance = cam != null ? Vector3.Distance(cam.transform.position, worldPos + Vector3.up * 1.0f) : float.MaxValue;
            bool near = ProximityFade.Hides(distance);
            _fade.Update(distance);
            _primFade.SetLevel(_fade.Level);
            _model?.SetFade(_fade.Level);
            if (near != _hiddenNear || _renderersDirty)
            {
                _hiddenNear = near;
                _renderersDirty = false;
                bool model = HasModel;
                foreach (var r in _renderers) if (r != null) r.enabled = !near && !model;
                _model?.SetRenderersEnabled(!near);
            }

            UpdateHeld(held, Quaternion.Euler(Mathf.Clamp(pitch, -89f, 89f), yaw, 0f), near);
        }

        private bool _heldHide;
        private readonly bool[] _heldLamp = new bool[2];
        private readonly float[] _heldIntensity = new float[2];

        private void UpdateHeld(HeldSlot[] held, Quaternion aim, bool hideModels)
        {
            _heldHide = hideModels;
            bool enthusiast = Economy.Perks.HasPitonEnthusiast(_peer);
            for (int i = 0; i < _held.Length; i++)
            {
                var want = held != null && i < held.Length ? held[i] : default;
                string prefab = want.Prefab ?? "", skin = want.Skin ?? "";
                var v = _held[i];
                if (v != null && (v.Root == null || v.Prefab != prefab || v.Skin != skin || v.Enthusiast != enthusiast)) { v.Destroy(); v = _held[i] = null; }
                if (v == null && prefab.Length > 0)
                {
                    v = _held[i] = HeldItemVisual.Create(prefab, Root.transform, i < 2, i == 0, skin, enthusiast);
                    if (v == null) continue;
                }
                if (v == null) continue;
                v.SetFade(_fade.Level);
                Vector3 pos;
                if (i < 2 && HasModel)
                {
                    _heldLamp[i] = want.LampOn;
                    _heldIntensity[i] = want.Intensity;
                    continue;
                }
                if (i < 2)
                {
                    float kick = Time.time < _useKickUntil[i] ? 0.16f : 0f;
                    pos = _hands[i].position + aim * new Vector3(0f, -0.03f, 0.1f + kick);
                }
                else pos = _head.position + aim * new Vector3(0f, 0f, 0.25f);
                v.Place(pos, aim, want.LampOn, want.Intensity, hideModels);
            }
        }

        private float _feetOffset;
        private bool _feetInit;
        private static int _groundMask = -1;

        private void PlaceFeet(Vector3 worldPos, bool grounded, float dt)
        {
            var local = ENT_Player.playerObject;
            float target = (_bodyCenter.y - _bodyHeight * 0.5f) * _worldScale;
            if (grounded)
            {
                if (_groundMask == -1 && local != null) _groundMask = GroundMask(local.gameObject.layer);
                int mask = _groundMask == -1 ? ~0 : _groundMask;
                if (Physics.Raycast(new Vector3(worldPos.x, worldPos.y + target + 0.35f, worldPos.z), Vector3.down, out var hit, 0.7f, mask, QueryTriggerInteraction.Ignore))
                    target = hit.point.y - worldPos.y;
            }
            _feetOffset = _feetInit ? Mathf.Lerp(_feetOffset, target, 1f - Mathf.Exp(-dt * 20f)) : target;
            _feetInit = true;
            var t = _model.Root.transform;
            var lp = t.localPosition;
            lp.y = _feetOffset;
            t.localPosition = lp;
        }

        private static int GroundMask(int playerLayer)
        {
            int mask = 0;
            for (int l = 0; l < 32; l++)
                if (l != playerLayer && !Physics.GetIgnoreLayerCollision(playerLayer, l)) mask |= 1 << l;
            return mask;
        }

        private bool _hiddenNear;

        private static void PlaceArm(Transform arm, Vector3 a, Vector3 b)
        {
            Vector3 d = b - a;
            float len = d.magnitude;
            if (len < 0.01f) { arm.gameObject.SetActive(false); return; }
            if (!arm.gameObject.activeSelf) arm.gameObject.SetActive(true);
            arm.position = (a + b) * 0.5f;
            arm.rotation = Quaternion.FromToRotation(Vector3.up, d / len);
            arm.localScale = new Vector3(0.07f, len * 0.5f, 0.07f);
        }

        public Vector3 ViewHand(int i, Vector3 worldPos, in PoseState s, in HandPose h)
        {
            if (h.View.sqrMagnitude < 1e-6f) return IdleHand(i, worldPos, s.Yaw, s.Pitch);
            float crouchDrop = s.Has(PoseFlags.Crouch) ? _bodyHeight * 0.3f : 0f;
            Vector3 eye = worldPos + Vector3.up * (_eyeHeight - crouchDrop);
            var look = Quaternion.Euler(Mathf.Clamp(s.Pitch, -89f, 89f), s.Yaw, 0f);
            Vector3 p = eye + look * new Vector3(h.View.x, h.View.y, 1f).normalized * HandReach + Vector3.down * 0.18f;
            var bodyRot = Quaternion.Euler(0f, s.Yaw, 0f);
            Vector3 local = Quaternion.Inverse(bodyRot) * (p - worldPos);
            float minSide = _bodyRadius + 0.09f, side = i == 0 ? -1f : 1f;
            if (local.x * side < minSide && local.z < _bodyRadius + 0.2f) local.x = side * minSide;
            return worldPos + bodyRot * local;
        }

        public Vector3 IdleHand(int i, Vector3 worldPos, float yaw, float pitch)
        {
            var look = Quaternion.Euler(Mathf.Clamp(pitch, -60f, 60f) * 0.6f, yaw, 0f);
            return worldPos + Vector3.up * (_eyeHeight - 0.45f) + look * new Vector3(i == 0 ? -0.28f : 0.28f, 0f, 0.42f);
        }

        public void Destroy()
        {
            _model?.Destroy();
            _model = null;
            for (int i = 0; i < _held.Length; i++) { _held[i]?.Destroy(); _held[i] = null; }
            _fade.Destroy();
            _primFade.Destroy();
            if (Root != null) Object.Destroy(Root);
            Root = null;
        }
    }
}
