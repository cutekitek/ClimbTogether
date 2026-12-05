using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// Visual puppet of a remote player built from Unity primitives (the game has no third-person body):
    /// a capsule torso, a head that follows pitch, two hands placed at the replicated hold points (or idle in front of
    /// the body) and stretched cylinders as arms. Colliders are removed (the RemotePlayerProxy carries the only
    /// collider), everything is on the Default layer and uses the primitive's own default material (pipeline-agnostic)
    /// tinted through a MaterialPropertyBlock. No game scripts are attached.
    /// </summary>
    public sealed class RemoteAvatar
    {
        public static readonly Color[] PeerColors =
        {
            new Color(0.25f, 0.85f, 1f),   // host: cyan
            new Color(1f, 0.6f, 0.15f),    // orange
            new Color(0.45f, 1f, 0.35f),   // green
            new Color(1f, 0.35f, 0.85f),   // magenta
        };

        public GameObject Root { get; private set; }
        public Vector3 HeadPosition { get; private set; }
        public Vector3 Forward { get; private set; } = Vector3.forward;
        public bool Visible { get; private set; }

        private readonly Transform _body, _head, _visor;
        private readonly Transform[] _hands = new Transform[2];
        private readonly Transform[] _arms = new Transform[2];
        private readonly Renderer[] _renderers;
        private readonly MaterialPropertyBlock _mpb = new MaterialPropertyBlock();
        private readonly Color _color;
        private readonly Vector3[] _handSmoothed = new Vector3[2];
        private bool _handInit;
        private float _flashUntil;

        private readonly HeldItemVisual[] _held = new HeldItemVisual[HeldItems.Slots];
        private readonly float[] _useKickUntil = new float[2];
        private readonly Vector3[] _shoulder = new Vector3[2];
        private float _crouchDrop;

        /// <summary>The player's sprite hands (RemoteHand): their cosmetic, poses, held item view models and animations.</summary>
        internal RemoteHand[] Hands { get; }
        private RemoteHandStyle _style;
        private bool _heldModels = true;
        private bool _deadSeen;
        private readonly byte _peer;

        private float _bodyHeight = 1.8f, _bodyRadius = 0.3f, _eyeHeight = 0.7f;
        private Vector3 _bodyCenter = Vector3.zero;

        public RemoteAvatar(byte peer, string name)
        {
            _color = PeerColors[peer % PeerColors.Length];
            _peer = peer;
            Hands = new[] { new RemoteHand(peer, 0, _color), new RemoteHand(peer, 1, _color) };
            // Scene object: dies with the game scene; the module recreates it lazily in the next one.
            Root = new GameObject("CT_RemoteAvatar_" + peer + "_" + name);

            var local = ENT_Player.playerObject;
            if (local != null && local.cCon != null)
            {
                _bodyHeight = Mathf.Max(1f, local.cCon.height);
                _bodyRadius = Mathf.Max(0.2f, local.cCon.radius);
                _bodyCenter = local.cCon.center;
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
            ApplyColor(_color);
            _style = (RemoteHandStyle)(-1); // first Apply sets the primitive renderers for the configured style
            _heldModels = HandConfig.Primitives;
            SetVisible(false);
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

        /// <summary>
        /// The primitives' built-in default material renders solid black in this game's pipeline (seen in game), so
        /// use an unlit shader that is actually in the build, tinted per peer via _Color/_BaseColor.
        /// </summary>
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
                if (visor) { var v = new MaterialPropertyBlock(); v.SetColor("_Color", Color.black); v.SetColor("_BaseColor", Color.black); r.SetPropertyBlock(v); }
                else r.SetPropertyBlock(_mpb);
            }
        }

        public void Flash(float seconds = 0.25f) { _flashUntil = Time.time + seconds; }

        /// <summary>Remote item use (Items.RemoteItemUse): a short forward jab of the held item.</summary>
        public void UseKick(int hand) { if (hand >= 0 && hand < 2) _useKickUntil[hand] = Time.time + 0.18f; }

        public void SetVisible(bool v)
        {
            if (Root == null || Visible == v && Root.activeSelf == v) return;
            Visible = v;
            Root.SetActive(v);
            if (!v) _handInit = false;
            if (!v && Hands != null) foreach (var h in Hands) h.Hide();
        }

        /// <summary>Places the puppet. <paramref name="handWorld"/> are hand points (world) and whether they're gripping.</summary>
        public void Apply(Vector3 worldPos, float yaw, float pitch, bool crouch, Vector3 h0, bool g0, Vector3 h1, bool g1, float dt, HeldSlot[] held = null)
        {
            if (Root == null) return;
            var rot = Quaternion.Euler(0f, yaw, 0f);
            Root.transform.SetPositionAndRotation(worldPos, rot);
            Forward = rot * Vector3.forward;

            float crouchDrop = crouch ? _bodyHeight * 0.3f : 0f;
            _crouchDrop = crouchDrop;
            _body.localPosition = _bodyCenter + Vector3.down * (0.15f + crouchDrop * 0.5f);
            _body.localScale = new Vector3(_bodyRadius * 2f, (_bodyHeight - 0.35f - crouchDrop) * 0.5f, _bodyRadius * 2f);

            _head.localPosition = new Vector3(0f, _eyeHeight - crouchDrop, 0f);
            _head.localRotation = Quaternion.Euler(pitch, 0f, 0f);
            HeadPosition = _head.position;

            Vector3 shoulderBase = worldPos + Vector3.up * (_eyeHeight - crouchDrop - 0.3f);
            Vector3 right = rot * Vector3.right;
            Vector3[] targets = { h0, h1 };
            bool[] grip = { g0, g1 };
            for (int i = 0; i < 2; i++)
            {
                Vector3 shoulder = shoulderBase + right * (i == 0 ? -0.22f : 0.22f);
                _shoulder[i] = shoulder;
                Vector3 target = targets[i];
                // Keep hands within arm's reach of the shoulder (a puppet with 3 m arms looks broken).
                Vector3 d = target - shoulder;
                if (d.sqrMagnitude > 1.6f * 1.6f) target = shoulder + d.normalized * 1.6f;
                if (!_handInit) _handSmoothed[i] = target;
                // Gripping hands snap (they are anchored to a hold); free hands are smoothed.
                _handSmoothed[i] = grip[i] ? target : Vector3.Lerp(_handSmoothed[i], target, 1f - Mathf.Exp(-dt * 18f));
                _hands[i].position = _handSmoothed[i];
                _hands[i].localScale = Vector3.one * (grip[i] ? 0.13f : 0.16f);
                PlaceArm(_arms[i], shoulder, _handSmoothed[i]);
            }
            _handInit = true;

            if (_flashUntil > 0f)
            {
                if (Time.time < _flashUntil) ApplyColor(Color.Lerp(_color, Color.red, 0.75f));
                else { _flashUntil = 0f; ApplyColor(_color); }
            }

            // Players spawn on the same spot: an avatar standing inside the local camera would cover the screen
            // (seen in game: a teammate's hands filling the view). Hide it while it is that close.
            var cam = Camera.main;
            bool near = cam != null && (cam.transform.position - (worldPos + Vector3.up * 1.0f)).sqrMagnitude < 1.3f * 1.3f;
            var style = HandConfig.Current;
            if (near != _hiddenNear || style != _style)
            {
                _hiddenNear = near;
                _style = style;
                // RemoteHandStyle: the sprite hands replace the sphere hands / cylinder arms (Sprites) or overlay them (Both)
                bool prims = style != RemoteHandStyle.Sprites;
                foreach (var r in _renderers)
                {
                    if (r == null) continue;
                    bool handPart = r.transform == _hands[0] || r.transform == _hands[1] || r.transform == _arms[0] || r.transform == _arms[1];
                    r.enabled = !near && (prims || !handPart);
                }
            }
            if (_heldModels != HandConfig.Primitives)
            {
                // the 3D item copies are rebuilt with / without their model (a flashlight keeps its lamp either way)
                _heldModels = HandConfig.Primitives;
                for (int i = 0; i < _held.Length; i++) { _held[i]?.Destroy(); _held[i] = null; }
            }

            UpdateHeld(held, Quaternion.Euler(Mathf.Clamp(pitch, -89f, 89f), yaw, 0f), near);
        }

        /// <summary>Creates / replaces / places the visual copies of the held items (and the bag flashlight's lamp).</summary>
        private void UpdateHeld(HeldSlot[] held, Quaternion aim, bool hideModels)
        {
            for (int i = 0; i < _held.Length; i++)
            {
                var want = held != null && i < held.Length ? held[i] : default;
                string prefab = want.Prefab ?? "";
                var v = _held[i];
                if (v != null && (v.Root == null || v.Prefab != prefab)) { v.Destroy(); v = _held[i] = null; }
                if (v == null && prefab.Length > 0)
                {
                    // The body lamp (bag flashlight) has no model: only its light is shown, like vanilla.
                    v = _held[i] = HeldItemVisual.Create(prefab, Root.transform, i < 2 && _heldModels);
                    if (v == null) continue;
                }
                if (v == null) continue;
                Vector3 pos;
                if (i < 2)
                {
                    float kick = Time.time < _useKickUntil[i] ? 0.16f : 0f;
                    pos = _hands[i].position + aim * new Vector3(0f, -0.03f, 0.1f + kick);
                }
                else pos = _head.position + aim * new Vector3(0f, 0f, 0.25f);
                v.Place(pos, aim, want.LampOn, want.Intensity, hideModels);
            }
        }

        /// <summary>
        /// Static "corpse" pose for the local killcam: the puppet lies on its back at <paramref name="feet"/>
        /// (raycast to the floor below), arms at its sides. Nothing else drives it.
        /// </summary>
        public void PoseCorpse(Vector3 spot, float yaw, int ignoreLayer)
        {
            if (Root == null) return;
            SetVisible(true);
            Vector3 floor = spot;
            int mask = ~0;
            if (ignoreLayer >= 0) mask &= ~(1 << ignoreLayer);
            if (Physics.Raycast(spot + Vector3.up * 0.5f, Vector3.down, out var hit, 4f, mask, QueryTriggerInteraction.Ignore)) floor = hit.point;
            var rot = Quaternion.Euler(0f, yaw, 0f) * Quaternion.Euler(-90f, 0f, 0f);
            // The puppet's local up axis now runs along the floor; lift it by the body radius so it rests on the floor.
            Root.transform.SetPositionAndRotation(floor + Vector3.up * _bodyRadius - rot * (_bodyCenter + Vector3.up * (_eyeHeight * 0.5f)), rot);
            _body.localPosition = _bodyCenter + Vector3.down * 0.15f;
            _head.localPosition = new Vector3(0f, _eyeHeight, 0f);
            _head.localRotation = Quaternion.Euler(-25f, 0f, 20f);
            HeadPosition = _head.position;
            for (int i = 0; i < 2; i++)
            {
                Vector3 shoulder = Root.transform.TransformPoint(new Vector3(i == 0 ? -0.22f : 0.22f, _eyeHeight - 0.3f, 0f));
                Vector3 hand = Root.transform.TransformPoint(new Vector3(i == 0 ? -0.55f : 0.5f, _eyeHeight - 0.75f, i == 0 ? 0.1f : -0.05f));
                _hands[i].position = hand;
                _hands[i].localScale = Vector3.one * 0.16f;
                PlaceArm(_arms[i], shoulder, hand);
                if (HandConfig.Sprites)
                    Hands[i].PoseStatic(hand + Vector3.up * 0.03f, Quaternion.LookRotation(Vector3.down, Root.transform.up), HandLook.LocalSkin);
            }
            if (HandConfig.Current == RemoteHandStyle.Sprites)
                for (int i = 0; i < 2; i++) { _hands[i].gameObject.SetActive(false); _arms[i].gameObject.SetActive(false); }
            ApplyColor(Color.Lerp(_color, new Color(0.35f, 0.05f, 0.05f), 0.45f));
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
            arm.localScale = new Vector3(0.07f, len * 0.5f, 0.07f); // cylinder is 2 units tall
        }

        /// <summary>
        /// Free hand point (world): along the direction its owner sees the hand (or held item) on screen, at arm's length
        /// from the eyes. Falls back to <see cref="IdleHand"/> without a replicated direction.
        /// </summary>
        public Vector3 ViewHand(int i, Vector3 worldPos, in PoseState s, in HandPose h)
        {
            if (h.View.sqrMagnitude < 1e-6f) return IdleHand(i, worldPos, s.Yaw, s.Pitch);
            float crouchDrop = s.Has(PoseFlags.Crouch) ? _bodyHeight * 0.3f : 0f;
            Vector3 eye = worldPos + Vector3.up * (_eyeHeight - crouchDrop);
            var look = Quaternion.Euler(Mathf.Clamp(s.Pitch, -89f, 89f), s.Yaw, 0f);
            // first-person hands sit low on screen; a little lower still reads as "hands in front of the chest"
            Vector3 p = eye + look * new Vector3(h.View.x, h.View.y, 1f).normalized * HandConfig.HandReach + Vector3.down * 0.18f;
            // keep a free hand outside the body capsule's silhouette, or it vanishes behind the body seen from behind
            var bodyRot = Quaternion.Euler(0f, s.Yaw, 0f);
            Vector3 local = Quaternion.Inverse(bodyRot) * (p - worldPos);
            float minSide = _bodyRadius + 0.09f, side = i == 0 ? -1f : 1f;
            if (local.x * side < minSide && local.z < _bodyRadius + 0.2f) local.x = side * minSide;
            return worldPos + bodyRot * local;
        }

        /// <summary>Sprite hands of a visible player (after <see cref="Apply"/>, which placed the hand points).</summary>
        public void ApplyHands(RemotePlayer rp, in PoseState s)
        {
            _deadSeen = false;
            bool sprites = HandConfig.Sprites && !_hiddenNear;
            bool flash = _flashUntil > 0f && Time.time < _flashUntil;
            for (int i = 0; i < 2; i++)
            {
                var hp = i == 0 ? s.H0 : s.H1;
                if (PlayerReach.ShowOpen(rp.Peer, i, in hp, rp.Held[i].Prefab)) hp.Pose = 1;   // reaching: open hand (grabbable)
                Hands[i].Update(_handSmoothed[i], _shoulder[i], HeadPosition, in hp, rp.Held[i].Prefab, rp.Anim[i], rp.Skin, s.Tint, flash, sprites);
            }
        }

        /// <summary>The player is not drawn: on death the sprite hands drop for a moment, otherwise they are hidden.</summary>
        public void HandsHidden(bool dead, Vector3 vel, float dt)
        {
            if (dead && !_deadSeen)
                foreach (var h in Hands) h.StartFall(vel);
            _deadSeen = dead;
            foreach (var h in Hands) h.TickFall(dt);
        }

        /// <summary>Idle hand point (world) in front of the body when the hand holds nothing.</summary>
        public Vector3 IdleHand(int i, Vector3 worldPos, float yaw, float pitch)
        {
            var look = Quaternion.Euler(Mathf.Clamp(pitch, -60f, 60f) * 0.6f, yaw, 0f);
            return worldPos + Vector3.up * (_eyeHeight - 0.45f) + look * new Vector3(i == 0 ? -0.28f : 0.28f, 0f, 0.42f);
        }

        public void Destroy()
        {
            for (int i = 0; i < _held.Length; i++) { _held[i]?.Destroy(); _held[i] = null; }
            if (Hands != null) foreach (var h in Hands) h.Destroy();
            if (Root != null) Object.Destroy(Root);
            Root = null;
        }
    }
}
