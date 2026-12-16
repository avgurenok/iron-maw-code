using System;
using System.Collections.Generic;
using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// A snow pile or a wrecked Carrier across the rails (spawned by StationDirector from the leg's plan). Contributors
    /// clear it by holding E on it, bare hands: the server sums the diggers (first 1.0, each extra +0.7) against the solo
    /// time and replicates one shared progress; the ring of every digger shows it. At 1 the server alone removes it:
    /// a pile shrinks top-down to a pancake and despawns, a wreck tips off to the right onto the lake and stays there.
    /// Loot (Remnants / coal) spawns on the land side, never on the rails; a wreck may also carry items in its hull,
    /// which are put down beside the track when it tips. Every peer animates removal from replicated state and server time.
    /// </summary>
    public class TrackBlockage : NetworkBehaviour, IInteractable, ISharedProgressHold, IInteractionPrompt, IWorldMarkable, IRuntimable
    {
        private enum BlockageState : byte { Blocking, Removing, Removed }

        /// <summary>Replicated look: which variant, its yaw over the track heading and a uniform scale jitter.</summary>
        private struct Looks : INetworkSerializable, IEquatable<Looks>
        {
            public byte Variant;
            public float Yaw;
            public float Scale;

            public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
            {
                serializer.SerializeValue(ref Variant);
                serializer.SerializeValue(ref Yaw);
                serializer.SerializeValue(ref Scale);
            }

            public bool Equals(Looks other) => Variant == other.Variant && Yaw.Equals(other.Yaw) && Scale.Equals(other.Scale);
        }

        [SerializeField, RequiredValue] private TrackBlockageSO _settings;
        [SerializeField] private TrackBlockageKind _kind;
        [Tooltip("Moves, scales and rolls on removal. Its children hold the variants.")]
        [SerializeField, RequiredValue] private Transform _visualRoot;
        [Tooltip("Pile: one child per mountain mesh, only the planned one is active. Wreck: the single hull.")]
        [SerializeField] private GameObject[] _variants = Array.Empty<GameObject>();
        [Tooltip("One 3D loop source per possible digger (moved onto that player every frame).")]
        [SerializeField] private AudioSource[] _digLoopSources = Array.Empty<AudioSource>();
        [SerializeField, RequiredValue] private AudioSource _clearedSource;

        [Header("Pile removal")]
        [Tooltip("The pile already sinks by this share of its height while being dug (feedback), before the collapse.")]
        [SerializeField, Range(0f, 0.5f)] private float _pileDigShrink = 0.2f;
        [SerializeField, Min(0.2f)] private float _pileCollapseSeconds = 2f;
        [Tooltip("Height share left at the end of the collapse (the pancake) before the pile despawns.")]
        [SerializeField, Range(0.005f, 0.2f)] private float _pancake = 0.03f;

        [Header("Wreck removal")]
        [SerializeField, Min(0.5f)] private float _wreckFallSeconds = 2.6f;
        [Tooltip("Lateral distance the hull travels to the right, m (searched outward until it lies on ice).")]
        [SerializeField] private Vector2 _wreckFallLateral = new(18f, 40f);
        [Tooltip("Roll toward the lake at the end, degrees.")]
        [SerializeField] private float _wreckRoll = 100f;
        [Tooltip("How far below the rails the ice is (CoastSettings.LakeDepth) plus how deep the hull sinks into it, m.")]
        [SerializeField] private float _wreckDrop = 2.9f;

        [Header("Highlight")]
        [SerializeField, Min(0f)] private float _markHeight = 3f;

        private readonly NetworkVariable<Looks> _looks = new(
            new Looks { Scale = 1f }, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<float> _progress = new(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<BlockageState> _state = new(
            BlockageState.Blocking, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<double> _removedAt = new(
            0d, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        // Wreck: local lateral offset of the final pose (right of the rails).
        private readonly NetworkVariable<float> _fallLateral = new(
            20f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private NetworkList<ulong> _diggers;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        // Every machine.
        private Renderer[] _renderers = Array.Empty<Renderer>();
        private float _shakeAmp;
        private Vector3 _shakeOffset;
        private Vector3 _shakeAngle;
        private float _shakeSeed;
        public Vector3 ShakeOffset => _shakeOffset;
        public float ShakeAmplitude => _shakeAmp;
        private Collider[] _colliders = Array.Empty<Collider>();
        private Vector3 _visualBaseScale = Vector3.one;
        private bool _clearedFxPlayed;
        private readonly PlayerComponentsContainer[] _loopPlayers = new PlayerComponentsContainer[4];

        // Local player's own part.
        private bool _localDigging;
        private float _nextKeepAlive;
        private const float KeepAliveInterval = 0.4f;

        // Server.
        private int _leg;
        private float _soloSeconds = 20f;
        private System.Random _rng;
        private Func<Vector3, bool> _isLand;
        private readonly Dictionary<ulong, double> _lastSeen = new();
        private readonly List<(HeldItemBase Item, Vector3 Spot)> _insideItems = new();
        private Looks _pendingLooks;
        private bool _hasPendingLooks;
        private bool _lootSpawned;
        private bool _despawnRequested;
        private float _frontReach = float.NaN;

        /// <summary>Server: fires once when the blockage stops blocking (cleared by digging or by a cheat).</summary>
        public event Action<TrackBlockage> ServerCleared;

        public TrackBlockageKind Kind => _kind;
        public bool IsBlocking => _state.Value == BlockageState.Blocking;
        public float Progress => _progress.Value;
        public int DiggerCount => _diggers != null ? _diggers.Count : 0;
        public int Leg => _leg;

        /// <summary>Server, tests and cheats: virtual diggers added to the real ones.</summary>
        public int Server_SimulatedDiggers { get; set; }

        /// <summary>Server: solo seconds this blockage takes.</summary>
        public float Server_SoloSeconds => _soloSeconds;

        /// <summary>Server: path offset of the center, cached by StationDirector.</summary>
        public float Server_PathOffset { get; set; } = float.NaN;

        /// <summary>Server: distance from the center back along the track to where the heap rises above the rails.</summary>
        public float Server_FrontReach
        {
            get
            {
                if (float.IsNaN(_frontReach)) _frontReach = MeasureFrontReach();
                return _frontReach;
            }
        }

        private void Awake()
        {
            _diggers = new NetworkList<ulong>();
            _shakeSeed = UnityEngine.Random.value * 50f;
        }

        // ── Server setup ──────────────────────────────────────────────────────

        /// <summary>
        /// Server, before Spawn: look, clearing time and the land test for loot and the wreck's landing.
        /// </summary>
        public void Server_Setup(int leg, TrackBlockagePlan plan, float soloSeconds, Func<Vector3, bool> isLand)
        {
            _leg = leg;
            _soloSeconds = Mathf.Max(1f, soloSeconds);
            _isLand = isLand;
            _rng = new System.Random(unchecked((int)plan.Seed));
            float yaw = _kind == TrackBlockageKind.Wreck ? plan.VisualYaw + (plan.Variant == 1 ? 180f : 0f) : plan.VisualYaw;
            float scale = _kind == TrackBlockageKind.SnowPile ? 0.9f + (float)_rng.NextDouble() * 0.2f : 1f;
            _pendingLooks = new Looks { Variant = plan.Variant, Yaw = yaw, Scale = scale };
            _hasPendingLooks = true;
            ApplyLooks(_pendingLooks);
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            // Writing the NetworkVariable before Spawn warns; the spawn payload carries this one.
            if (IsServer && _hasPendingLooks) _looks.Value = _pendingLooks;
            ApplyLooks();
            _looks.OnValueChanged += HandleLooksChanged;
            _registry.Value.Register(this);
            SetupAudio();
            if (!IsServer) return;
            if (_rng == null)
            {
                Debug.LogWarning($"[{nameof(TrackBlockage)}] Spawned without Server_Setup; default look and timing.", this);
                _rng = new System.Random();
            }
            ServerSpawnInsideLoot();
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _looks.OnValueChanged -= HandleLooksChanged;
            if (_registry.IsValueCreated) _registry.Value.Unregister(this);
            SetLocalDigging(false);
            foreach (AudioSource source in _digLoopSources)
                if (source != null) source.Stop();
            _lastSeen.Clear();
        }

        public override void OnDestroy()
        {
            _diggers?.Dispose();
            base.OnDestroy();
        }

        private void OnEnable() => WorldMarkDirector.Join(this);

        private void OnDisable() => WorldMarkDirector.Leave(this);

        private void HandleLooksChanged(Looks _, Looks __) => ApplyLooks();

        private void ApplyLooks() => ApplyLooks(_looks.Value);

        private void ApplyLooks(Looks looks)
        {
            int active = _kind == TrackBlockageKind.SnowPile ? Mathf.Clamp(looks.Variant, 0, Mathf.Max(0, _variants.Length - 1)) : 0;
            for (int i = 0; i < _variants.Length; i++)
                if (_variants[i] != null) _variants[i].SetActive(i == active);

            _visualRoot.localRotation = Quaternion.Euler(0f, looks.Yaw, 0f);
            _visualBaseScale = Vector3.one * (looks.Scale > 0f ? looks.Scale : 1f);
            _visualRoot.localScale = _visualBaseScale;
            GameObject shown = _variants.Length > 0 ? _variants[active] : _visualRoot.gameObject;
            _renderers = shown != null ? shown.GetComponentsInChildren<Renderer>(false) : Array.Empty<Renderer>();
            _colliders = shown != null ? shown.GetComponentsInChildren<Collider>(false) : Array.Empty<Collider>();
            _frontReach = float.NaN;
        }

        // ── Interaction (every machine, local player) ─────────────────────────

        public int Priority => 1;

        public bool CanInteract => IsSpawned && _state.Value == BlockageState.Blocking;

        public float HoldSeconds => CanInteract ? 3600f : 0f;

        public float SharedProgress01 => _progress.Value;

        string IInteractionPrompt.InteractionPrompt => CanInteract ? ControlHints.ClearTrack : null;

        Renderer[] IHighlightable.GetOutlineRenderers() => _renderers;

        Vector3 IWorldMarkable.MarkPosition => transform.position + Vector3.up * _markHeight;
        bool IWorldMarkable.HasStaticPosition => true;
        Renderer[] IWorldMarkable.MarkRenderers => _renderers;
        bool IWorldMarkable.WantsMarking => CanInteract;

        public void Interact() { } // a shared hold never completes locally

        public void HoldStarted()
        {
            SetLocalDigging(true);
            _nextKeepAlive = Time.unscaledTime + KeepAliveInterval;
            DigServerRpc(true);
        }

        public void HoldCanceled()
        {
            if (!_localDigging) return;
            SetLocalDigging(false);
            if (IsSpawned) DigServerRpc(false);
        }

        private void SetLocalDigging(bool digging)
        {
            if (_localDigging == digging) return;
            _localDigging = digging;
            NetworkManager net = NetworkManager.Singleton;
            NetworkObject playerObject = net != null && net.LocalClient != null ? net.LocalClient.PlayerObject : null;
            PlayerComponentsContainer player = playerObject != null ? PlayerComponentsContainer.Of(playerObject) : null;
            if (player == null) return;
            if (player.StunFeedback != null) player.StunFeedback.Digging = digging;
            PlayerAnimationSync sync = player.GetComponentInChildren<PlayerAnimationSync>(true);
            if (sync != null) sync.Owner_Digging = digging;
        }

        // ── Server: digging ───────────────────────────────────────────────────

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void DigServerRpc(bool digging, RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            if (!digging || _state.Value != BlockageState.Blocking || !CanReach(sender))
            {
                ServerDropDigger(sender);
                return;
            }
            _lastSeen[sender] = GameClock.ServerNow(NetworkManager);
            if (!_diggers.Contains(sender)) _diggers.Add(sender);
        }

        private void ServerDropDigger(ulong clientId)
        {
            _lastSeen.Remove(clientId);
            int index = _diggers.IndexOf(clientId);
            if (index >= 0) _diggers.RemoveAt(index);
        }

        private bool CanReach(ulong clientId)
        {
            if (!NetworkManager.ConnectedClients.TryGetValue(clientId, out NetworkClient client)) return false;
            NetworkObject playerObject = client.PlayerObject;
            if (playerObject == null || !playerObject.IsSpawned) return false;
            PlayerComponentsContainer player = PlayerComponentsContainer.Of(playerObject);
            if (player == null || (player.Health != null && player.Health.IsDead)) return false;
            if (player.Ghost != null && player.Ghost.IsGhost) return false;
            return SurfaceDistance(player.Root.position + Vector3.up * 1.5f) <= _settings.DigReach;
        }

        /// <summary>Distance from a point to the blockage surface (rays toward the center and straight down).</summary>
        private float SurfaceDistance(Vector3 eye)
        {
            float best = float.PositiveInfinity;
            foreach (Collider c in _colliders)
            {
                if (c == null || !c.enabled) continue;
                Bounds b = c.bounds;
                float far = b.extents.magnitude * 2f + 10f;
                Vector3 toCenter = b.center - eye;
                if (toCenter.sqrMagnitude > 0.0001f && c.Raycast(new Ray(eye, toCenter.normalized), out RaycastHit hit, far))
                    best = Mathf.Min(best, hit.distance);
                if (c.Raycast(new Ray(eye, Vector3.down), out hit, 4f)) best = Mathf.Min(best, hit.distance);
            }
            return best;
        }

        private void Update()
        {
            if (!IsSpawned) return;

            if (_localDigging && Time.unscaledTime >= _nextKeepAlive)
            {
                _nextKeepAlive = Time.unscaledTime + KeepAliveInterval;
                if (CanInteract) DigServerRpc(true);
            }

            if (IsServer) ServerTick(Time.deltaTime);
            AnimateVisual();
            UpdateDigLoops();
        }

        private void ServerTick(float dt)
        {
            if (_state.Value == BlockageState.Blocking)
            {
                double now = GameClock.ServerNow(NetworkManager);
                for (int i = _diggers.Count - 1; i >= 0; i--)
                {
                    ulong id = _diggers[i];
                    if (!_lastSeen.TryGetValue(id, out double seen) || now - seen > _settings.DigTimeout) ServerDropDigger(id);
                }

                int crew = _diggers.Count + Mathf.Max(0, Server_SimulatedDiggers);
                if (crew > 0)
                {
                    float progress = Mathf.Min(1f, _progress.Value + dt * _settings.CrewRate(crew) / _soloSeconds);
                    _progress.Value = progress;
                    if (progress >= 1f) ServerBeginRemoval();
                }
                return;
            }

            if (_state.Value == BlockageState.Removing && RemovalT() >= 1f)
            {
                if (_kind == TrackBlockageKind.SnowPile)
                {
                    if (!_lootSpawned) ServerSpawnClearedLoot();
                    if (!_despawnRequested)
                    {
                        _despawnRequested = true;
                        NetworkObject.Despawn(true);
                    }
                    return;
                }
                _state.Value = BlockageState.Removed;
            }
        }

        /// <summary>Server cheat / test: clear at once (same removal and loot as a finished dig).</summary>
        public void Server_ClearNow()
        {
            if (!IsServer || _state.Value != BlockageState.Blocking) return;
            _progress.Value = 1f;
            ServerBeginRemoval();
        }

        private void ServerBeginRemoval()
        {
            if (_state.Value != BlockageState.Blocking) return;
            _diggers.Clear();
            _lastSeen.Clear();
            if (_kind == TrackBlockageKind.Wreck)
            {
                _fallLateral.Value = FindLakeLateral();
                ServerReleaseInsideItems();
                ServerSpawnClearedLoot(); // the land side is free at once: the hull goes right
            }
            _removedAt.Value = GameClock.ServerNow(NetworkManager);
            _state.Value = BlockageState.Removing;
            try
            {
                ServerCleared?.Invoke(this);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex, this);
            }
        }

        /// <summary>Nearest lateral offset (right of the rails) whose whole hull footprint lies off the land.</summary>
        private float FindLakeLateral()
        {
            Vector3 right = transform.right, forward = transform.forward;
            for (float lateral = _wreckFallLateral.x; lateral <= _wreckFallLateral.y; lateral += 2f)
            {
                Vector3 center = transform.position + right * lateral;
                bool clear = true;
                for (int i = -2; i <= 2 && clear; i++)
                    for (int j = -1; j <= 1 && clear; j++)
                        if (_isLand != null && _isLand(center + forward * (i * 6f) + right * (j * 4f))) clear = false;
                if (clear) return lateral + 2f; // past the bank foot
            }
            Debug.LogWarning($"[{nameof(TrackBlockage)}] No ice within {_wreckFallLateral.y} m right of the wreck; it lands at the far end.", this);
            return _wreckFallLateral.y;
        }

        // ── Every machine: visuals and sound ──────────────────────────────────

        private float RemovalT()
        {
            if (_state.Value == BlockageState.Blocking) return 0f;
            if (_state.Value == BlockageState.Removed) return 1f;
            double elapsed = GameClock.ServerNow(NetworkManager) - _removedAt.Value;
            float duration = _kind == TrackBlockageKind.SnowPile ? _pileCollapseSeconds : _wreckFallSeconds;
            return Mathf.Clamp01((float)(elapsed / duration));
        }

        private void AnimateVisual()
        {
            float t = RemovalT();
            if (_state.Value != BlockageState.Blocking && !_clearedFxPlayed) PlayClearedFx();

            if (_kind == TrackBlockageKind.SnowPile)
            {
                // Pivot at the base: scaling Y sinks the heap top-down.
                float dug = 1f - _pileDigShrink * _progress.Value;
                float height = Mathf.Lerp(dug, _pancake, t * t);
                Vector3 s = _visualBaseScale;
                _visualRoot.localScale = new Vector3(s.x, s.y * height, s.z);
                ApplyShake(t, Vector3.zero, Quaternion.Euler(0f, _looks.Value.Yaw, 0f));
                return;
            }

            // Wreck: tips over, slides right, drops onto the ice and rolls onto its side.
            float lateral = _fallLateral.Value * t * t;
            float drop = _wreckDrop * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.3f, 1f, t));
            float roll = _wreckRoll * Mathf.SmoothStep(0f, 1f, t);
            ApplyShake(t, new Vector3(lateral, -drop, 0f),
                Quaternion.AngleAxis(-roll, Vector3.forward) * Quaternion.Euler(0f, _looks.Value.Yaw, 0f));
        }

        /// <summary>
        /// Every machine, from replicated state only (diggers, state, removedAt): base pose + tremble, recomputed each
        /// frame so nothing accumulates. Strong during the collapse/fall, fading out as it comes to rest.
        /// </summary>
        private void ApplyShake(float removalT, Vector3 basePos, Quaternion baseRot)
        {
            float target;
            if (_state.Value == BlockageState.Removed) target = 0f;
            else if (_state.Value == BlockageState.Removing)
                target = _settings.ShakeDeathMultiplier * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.75f, 1f, removalT)));
            else
            {
                int diggers = DiggerCount;
                target = diggers > 0 ? 1f + _settings.ShakePerExtraDigger * (diggers - 1) : 0f;
            }

            _shakeAmp = Mathf.MoveTowards(_shakeAmp, target, Time.deltaTime / _settings.ShakeEaseSeconds * Mathf.Max(1f, target));
            if (_shakeAmp <= 0.0001f)
            {
                _shakeOffset = Vector3.zero;
                _shakeAngle = Vector3.zero;
                _visualRoot.localPosition = basePos;
                _visualRoot.localRotation = baseRot;
                return;
            }

            bool wreck = _kind == TrackBlockageKind.Wreck;
            float pos = _settings.ShakePosition * (wreck ? _settings.ShakeWreckScale.x : 1f) * _shakeAmp;
            float rot = _settings.ShakeRotation * (wreck ? _settings.ShakeWreckScale.y : 1f) * _shakeAmp;
            float n = Time.time * _settings.ShakeFrequency;
            _shakeOffset = new Vector3(Noise(n, 1f), Noise(n, 2f) * 0.6f, Noise(n, 3f)) * pos;
            _shakeAngle = new Vector3(Noise(n, 4f), 0f, Noise(n, 5f)) * rot;
            _visualRoot.localPosition = basePos + _shakeOffset;
            _visualRoot.localRotation = baseRot * Quaternion.Euler(_shakeAngle);
        }

        private float Noise(float x, float lane) => (Mathf.PerlinNoise(x, lane * 17.3f + _shakeSeed) - 0.5f) * 2f;

        private void PlayClearedFx()
        {
            _clearedFxPlayed = true;
            // A late joiner long after the fact hears nothing.
            if (RemovalT() >= 1f) return;
            CameraShake.LocalAt(transform.position, 45f, CameraShake.Strength.Medium, 1.4f, smooth: true);
            if (_clearedSource == null || _settings == null) return;
            SfxCue cue = AudioTuningSO.Instance.Blockages.ClearedFor(_kind);
            if (!cue.IsSet) return;
            SFXType sound = cue.sfx;
            AudioClip clip = ServiceLocator.Resolve<IAudioReadService>().GetSFX(sound);
            if (clip == null)
            {
                Debug.LogWarning($"[{nameof(TrackBlockage)}] No clip mapped for {sound}.", this);
                return;
            }
            _clearedSource.transform.position = transform.position + Vector3.up * 2f;
            _clearedSource.PlayOneShot(clip, cue.tune.volume);
        }

        private void SetupAudio()
        {
            AudioClip loop = null;
            SfxCue digCue = AudioTuningSO.Instance.Blockages.DigLoopFor(_kind);
            SFXType sound = digCue.sfx;
            if (sound != SFXType.None)
            {
                loop = ServiceLocator.Resolve<IAudioReadService>().GetSFX(sound);
                if (loop == null) Debug.LogWarning($"[{nameof(TrackBlockage)}] No clip mapped for {sound}.", this);
            }
            foreach (AudioSource source in _digLoopSources)
            {
                if (source == null) continue;
                source.clip = loop;
                source.loop = true;
                source.playOnAwake = false;
                source.volume = digCue.tune.volume;
            }
            if (_clearedSource != null)
            {
                _clearedSource.loop = false;
                _clearedSource.playOnAwake = false;
            }
        }

        /// <summary>Loop source i follows digger i (the player body, found by client id on every machine).</summary>
        private void UpdateDigLoops()
        {
            for (int i = 0; i < _digLoopSources.Length; i++)
            {
                AudioSource source = _digLoopSources[i];
                if (source == null) continue;
                PlayerComponentsContainer player = i < _diggers.Count ? FindPlayer(_diggers[i], i) : null;
                if (player == null || source.clip == null)
                {
                    if (source.isPlaying) source.Stop();
                    continue;
                }
                source.transform.position = player.Root.position + Vector3.up * 1f;
                if (!source.isPlaying) source.Play();
            }
        }

        private PlayerComponentsContainer FindPlayer(ulong clientId, int slot)
        {
            PlayerComponentsContainer cached = slot < _loopPlayers.Length ? _loopPlayers[slot] : null;
            if (cached != null && cached.IsSpawned && cached.OwnerClientId == clientId) return cached;
            foreach (PlayerComponentsContainer p in _registry.Value.GetAll<PlayerComponentsContainer>())
            {
                if (p == null || !p.IsSpawned || p.OwnerClientId != clientId) continue;
                if (slot < _loopPlayers.Length) _loopPlayers[slot] = p;
                return p;
            }
            return null;
        }

        // ── Server: loot ──────────────────────────────────────────────────────

        private void ServerSpawnInsideLoot()
        {
            if (_kind != TrackBlockageKind.Wreck || _settings == null) return;
            if (_rng.NextDouble() >= _settings.WreckInsideChance) return;
            var spots = new List<LandmarkLootPoint>();
            foreach (LandmarkLootPoint point in GetComponentsInChildren<LandmarkLootPoint>(false))
                if (point.Inside) spots.Add(point);
            if (spots.Count == 0)
            {
                Debug.LogWarning($"[{nameof(TrackBlockage)}] Wreck has no inside loot points; rerun IRON MAW/Railroad/Rebuild Landmark Kit.", this);
                return;
            }
            Vector2Int range = _settings.WreckInsideCount;
            int count = Mathf.Min(spots.Count, _rng.Next(range.x, range.y + 1));
            for (int i = 0; i < count; i++)
            {
                int pick = _rng.Next(i, spots.Count);
                (spots[i], spots[pick]) = (spots[pick], spots[i]);
                HeldItemBase item = SpawnItem(spots[i].transform.position, rest: true);
                if (item != null) _insideItems.Add((item, item.transform.position));
            }
        }

        /// <summary>Untouched hull loot goes beside the track before the hull leaves (it must not stay on the rails).</summary>
        private void ServerReleaseInsideItems()
        {
            foreach ((HeldItemBase item, Vector3 spot) in _insideItems)
            {
                if (item == null || !item.IsSpawned || item.IsHeld.Value || !item.IsOwner) continue;
                if ((item.transform.position - spot).sqrMagnitude > 0.25f) continue;
                if (TryLootSpot(out Vector3 ground)) item.Owner_Teleport(ground + Vector3.up * 0.6f);
            }
            _insideItems.Clear();
        }

        private void ServerSpawnClearedLoot()
        {
            _lootSpawned = true;
            if (_settings == null) return;
            Vector2Int range = _settings.LootCount;
            int count = Mathf.Max(2, _rng.Next(range.x, range.y + 1));
            int spawned = 0;
            for (int i = 0; i < count; i++)
            {
                if (!TryLootSpot(out Vector3 ground)) ground = FallbackSpot();
                HeldItemBase item = SpawnItem(ground + Vector3.up * 0.6f, rest: false);
                if (item != null) spawned++;
            }
            Debug.Log($"[{nameof(TrackBlockage)}] {_kind} cleared on leg {_leg}: {spawned} items beside the track.", this);
        }

        private Vector3 FallbackSpot() => transform.position - transform.right * _settings.LootLateral.x + Vector3.up * 0.2f;

        /// <summary>Land-side ground spot beside or past the blockage: never within the rail corridor.</summary>
        private bool TryLootSpot(out Vector3 ground)
        {
            Vector2 lateral = _settings.LootLateral;
            float along = Mathf.Max(4f, Server_FrontReach);
            for (int attempt = 0; attempt < 16; attempt++)
            {
                float a = Mathf.Lerp(-along * 0.5f, along + 6f, (float)_rng.NextDouble());
                float l = Mathf.Lerp(lateral.x, lateral.y, (float)_rng.NextDouble());
                Vector3 probe = transform.position + transform.forward * a - transform.right * l + Vector3.up * 8f;
                if (!Physics.Raycast(probe, Vector3.down, out RaycastHit hit, 16f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) continue;
                if (hit.normal.y < 0.7f || IsOwnCollider(hit.collider)) continue;
                if (_isLand != null && !_isLand(hit.point)) continue;
                if (Physics.CheckSphere(hit.point + Vector3.up * 0.7f, 0.45f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) continue;
                ground = hit.point;
                return true;
            }
            ground = default;
            return false;
        }

        private bool IsOwnCollider(Collider c) => c != null && c.transform.IsChildOf(transform);

        private HeldItemBase SpawnItem(Vector3 position, bool rest)
        {
            bool coal = _rng.NextDouble() < _settings.CoalShare;
            HeldItemBase prefab = Pick(coal ? _settings.Coal : _settings.Remnants);
            if (prefab == null)
            {
                Debug.LogError($"[{nameof(TrackBlockage)}] {(coal ? "Coal" : "Remnant")} table of {_settings.name} has no prefab.", _settings);
                return null;
            }
            Quaternion rotation = Quaternion.Euler(0f, (float)_rng.NextDouble() * 360f, 0f) * prefab.transform.rotation;
            HeldItemBase item = Instantiate(prefab, position, rotation);
            if (rest) RestOnSpot(item, position);
            try
            {
                item.NetworkObject.Spawn(destroyWithScene: true);
            }
            catch (Exception ex)
            {
                Destroy(item.gameObject);
                Debug.LogError($"[{nameof(TrackBlockage)}] Spawn of {prefab.name} failed: {ex}", this);
                return null;
            }
            if (!rest)
            {
                var push = new Vector3((float)_rng.NextDouble() - 0.5f, 1.5f, (float)_rng.NextDouble() - 0.5f);
                item.Server_ReleaseAsFreshSpawn(push, UnityEngine.Random.insideUnitSphere * 2f);
            }
            return item;
        }

        private static void RestOnSpot(HeldItemBase item, Vector3 spot)
        {
            float bottom = float.MaxValue;
            foreach (Renderer r in item.GetComponentsInChildren<Renderer>(false))
                if (r.enabled && r is MeshRenderer or SkinnedMeshRenderer) bottom = Mathf.Min(bottom, r.bounds.min.y);
            if (bottom < float.MaxValue) item.transform.position += Vector3.up * (spot.y + 0.03f - bottom);
        }

        private HeldItemBase Pick(LandmarkLootEntry[] table)
        {
            if (table == null || table.Length == 0) return null;
            float total = 0f;
            foreach (LandmarkLootEntry e in table) total += e.Prefab != null ? e.Weight : 0f;
            float pick = (float)_rng.NextDouble() * total;
            foreach (LandmarkLootEntry e in table)
            {
                if (e.Prefab == null) continue;
                pick -= e.Weight;
                if (pick <= 0f) return e.Prefab;
            }
            return null;
        }

        /// <summary>
        /// Back along the track from the center, the first point where the heap stands above the rails (a train-wide
        /// strip, rays down onto the blockage's own colliders). Snow flanks below the rails don't count.
        /// </summary>
        private float MeasureFrontReach()
        {
            Physics.SyncTransforms();
            Vector3 forward = transform.forward, right = transform.right, up = Vector3.up;
            float railY = transform.position.y + 0.25f;
            float max = 2f;
            foreach (Collider c in _colliders)
                if (c != null) max = Mathf.Max(max, c.bounds.extents.magnitude);
            for (float d = max; d > 0f; d -= 0.5f)
                for (int s = -1; s <= 1; s++)
                {
                    Vector3 origin = transform.position - forward * d + right * (s * 1.7f) + up * 40f;
                    foreach (Collider c in _colliders)
                        if (c != null && c.Raycast(new Ray(origin, Vector3.down), out RaycastHit hit, 60f) && hit.point.y > railY)
                            return d;
                }
            return 2f;
        }

#if UNITY_EDITOR
        public void EditorSetup(TrackBlockageSO settings, TrackBlockageKind kind, Transform visualRoot, GameObject[] variants,
            AudioSource[] digLoops, AudioSource cleared)
        {
            _settings = settings;
            _kind = kind;
            _visualRoot = visualRoot;
            _variants = variants;
            _digLoopSources = digLoops;
            _clearedSource = cleared;
        }
#endif
    }
}
