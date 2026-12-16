using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Avgurenok.Gameplay
{
    /// <summary>Who positions the corpse root. Sent over the network as a byte: only append new values.</summary>
    public enum OwlCorpseMode : byte
    {
        /// <summary>Falling and lying where it died (computed locally from the fall numbers).</summary>
        Fallen,
        /// <summary>The harpoon is reeling it: <see cref="OwlCorpseTransport.Position"/> in world space.</summary>
        Dragged,
        /// <summary>Set down by the harpoon: world pose, or local to the car named by the anchor.</summary>
        Resting,
    }

    /// <summary>One replicated value for the corpse root, so a mode switch and its pose always arrive together.</summary>
    public struct OwlCorpseTransport : INetworkSerializable, IEquatable<OwlCorpseTransport>
    {
        public OwlCorpseMode Mode;
        public byte AnchorId;
        public Vector3 Position;
        /// <summary>Resting only: world yaw, or car-local yaw on a car.</summary>
        public float Yaw;

        /// <summary>Off-car positions travel in the shared (unshifted) frame: read them back with <see cref="WorldPosition"/>.</summary>
        public static OwlCorpseTransport Drag(Vector3 worldPosition) =>
            new() { Mode = OwlCorpseMode.Dragged, AnchorId = TrainAnchorRegistry.NoAnchor, Position = WorldOrigin.ToShared(worldPosition) };

        /// <summary><paramref name="position"/>: world when <paramref name="anchorId"/> is NoAnchor, else car-local.</summary>
        public static OwlCorpseTransport Rest(byte anchorId, Vector3 position, float yaw) => new()
        {
            Mode = OwlCorpseMode.Resting, AnchorId = anchorId, Yaw = yaw,
            Position = anchorId == TrainAnchorRegistry.NoAnchor ? WorldOrigin.ToShared(position) : position,
        };

        /// <summary>This machine's world position of an off-car state.</summary>
        public Vector3 WorldPosition => WorldOrigin.FromShared(Position);

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Mode);
            serializer.SerializeValue(ref AnchorId);
            serializer.SerializeValue(ref Position);
            serializer.SerializeValue(ref Yaw);
        }

        public bool Equals(OwlCorpseTransport other) =>
            Mode == other.Mode && AnchorId == other.AnchorId && Position == other.Position && Mathf.Approximately(Yaw, other.Yaw);

        public override bool Equals(object obj) => obj is OwlCorpseTransport other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Mode, AnchorId, Position, Yaw);
    }

    /// <summary>
    /// The dead owl. Not an item: too big to carry, it can only be butchered — <see cref="_hitsToButcher"/> knife hits
    /// spill <see cref="_meatPieces"/> pieces of meat (close to a coal jackpot for the furnace).
    /// It spawns where the owl died and falls to the ground while the Death clip plays, tipping face down. The fall is
    /// computed on every machine from three replicated numbers (start height, ground, spawn time), so it costs no traffic
    /// and a late joiner sees it already lying. Culled once the train is far away and nobody is near.
    ///
    /// Harpoon: a harpoon that kills the owl re-sticks into this corpse, and once it has landed the operator can reel it
    /// home (RMB). The server moves it; everyone else follows one replicated <see cref="OwlCorpseTransport"/>, so the
    /// fall, the drag and the final rest never fight over the transform. A body set down on the train is parented to
    /// its car locally on every machine (like the launcher mount) and rides with it.
    /// </summary>
    [DefaultExecutionOrder(-50)] // before the launcher draws the harpoon on the body
    [RequireComponent(typeof(NetworkObject))]
    public class OwlCorpse : NetworkBehaviour, IKnifeTarget, IHarpoonTarget, IRuntimable
    {
        [SerializeField, RequiredValue] private Animator _animator;
        [Tooltip("Model child that tips over during the fall.")]
        [SerializeField, RequiredValue] private Transform _model;
        [Tooltip("Model local position when lying (set by the setup builder so the body rests on the ground).")]
        [SerializeField] private Vector3 _lyingOffset = new(0f, 1.2f, 0f);
        [Tooltip("Model pitch when lying (°): 90 = face down.")]
        [SerializeField] private float _lyingPitch = 90f;
        [SerializeField, Min(0.1f)] private float _deathClipSeconds = 1.958f;
        [SerializeField, Min(0.1f)] private float _gravity = 9.81f;

        [Header("Butchering")]
        [SerializeField, Min(1)] private int _hitsToButcher = 2;
        [SerializeField, Min(1)] private int _meatPieces = 5;
        [SerializeField, Min(0f)] private float _meatSpawnHeight = 0.8f;
        [SerializeField, Min(0f)] private float _meatSpread = 0.9f;
        [SerializeField] private Vector2Int _pools = new(4, 7);
        [SerializeField] private Vector2 _poolRadius = new(0.4f, 2.4f);
        [SerializeField, Min(0.1f)] private float _poolScale = 1.6f;
        [SerializeField, Min(0.1f)] private float _splatterAmount = 3f;

        [Header("Harpoon")]
        [Tooltip("Level floor the reel-in needs around the drop spot (m).")]
        [SerializeField, Min(0.1f)] private float _harpoonLyingRadius = 1.1f;
        [Tooltip("Observers follow the dragged body with this time constant (s).")]
        [SerializeField, Min(0.01f)] private float _dragSmoothing = 0.08f;
        [Tooltip("Surfaces whose car the body rides once set down on them.")]
        [SerializeField] private LayerMask _trainMask;

        [Header("Cull")]
        [SerializeField, Min(50f)] private float _cullTrainDistance = 450f;
        [SerializeField, Min(10f)] private float _cullPlayerRadius = 150f;

        // Landing sound: AudioTuning -> Owl.corpseLand.

        private readonly NetworkVariable<float> _fallFrom = new(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<float> _ground = new(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<double> _spawnTime = new(
            0d, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<byte> _hits = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<OwlCorpseTransport> _transport = new(
            default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Lazy<IAudioWriteService> _audio = new(() => ServiceLocator.Resolve<IAudioWriteService>());

        private float _fallSeconds;
        private bool _landed;
        private bool _clipDone;
        private float _nextCullCheck;
        private bool _dragSeen;
        private OwlCorpseTransport _appliedRest;
        private Transform _appliedAnchor;
        private bool _restApplied;

        public bool HasLanded => _landed;
        public int Hits => _hits.Value;

        /// <summary>Server-only. Spawns the corpse in place of <paramref name="owl"/> (which despawns itself).</summary>
        public static OwlCorpse Server_Spawn(NetworkObject prefab, OwlMonster owl, float groundY, Vector3 knockDirection)
        {
            if (prefab == null || owl == null) return null;
            Vector3 forward = owl.transform.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.01f) forward = knockDirection;
            if (forward.sqrMagnitude < 0.01f) forward = Vector3.forward;

            Vector3 at = owl.transform.position + knockDirection * 0.8f;
            NetworkObject instance = Instantiate(prefab, at, Quaternion.LookRotation(forward.normalized, Vector3.up));
            var corpse = instance.GetComponent<OwlCorpse>();
            corpse._fallFrom.Value = Mathf.Max(owl.transform.position.y, groundY);
            corpse._ground.Value = groundY;
            corpse._spawnTime.Value = GameClock.ServerNow(owl.NetworkManager);
            instance.Spawn(destroyWithScene: true);
            return corpse;
        }

        private void Awake()
        {
            if (_animator != null) _animator.enabled = false;
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            NetworkObject.AutoObjectParentSync = false; // parented locally under the car, see OwlCorpseTransport
            if (_trainMask.value == 0) _trainMask = LayerMask.GetMask("Train");
            _registry.Value.Register(this);
            _fallSeconds = Mathf.Sqrt(2f * Mathf.Max(0f, _fallFrom.Value - _ground.Value) / _gravity);

            if (_animator != null)
            {
                _animator.Play("Death", 0, 0f);
                _animator.Update(Mathf.Min(Elapsed(), _deathClipSeconds));
            }
            Pose(silentLanding: Elapsed() > _fallSeconds);
        }

        public override void OnNetworkDespawn()
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            base.OnNetworkDespawn();
        }

        private float Elapsed() => (float)(GameClock.ServerNow(NetworkManager) - _spawnTime.Value);

        private void LateUpdate()
        {
            if (!IsSpawned) return;
            if (!_clipDone && _animator != null)
            {
                _animator.Update(Time.deltaTime);
                _clipDone = Elapsed() >= _deathClipSeconds;
            }
            if (!_landed) Pose(silentLanding: false);

            OwlCorpseTransport state = _transport.Value;
            if (state.Mode == OwlCorpseMode.Dragged) FollowDrag(state);
            else if (state.Mode == OwlCorpseMode.Resting) ApplyRest(state);

            if (IsServer && state.Mode != OwlCorpseMode.Dragged && Time.time >= _nextCullCheck) Server_CullCheck();
        }

        private void Pose(bool silentLanding)
        {
            float t = Elapsed();
            float progress = _fallSeconds > 0.01f ? Mathf.Clamp01(t / _fallSeconds) : 1f;

            // Once the harpoon has taken the body, the transport owns the root.
            if (_transport.Value.Mode == OwlCorpseMode.Fallen)
            {
                float y = Mathf.Max(_ground.Value, _fallFrom.Value - 0.5f * _gravity * t * t);
                Vector3 position = transform.position;
                position.y = y;
                transform.position = position;
            }

            float tip = progress * progress * (3f - 2f * progress);
            _model.localRotation = Quaternion.Euler(_lyingPitch * tip, 0f, 0f);
            _model.localPosition = Vector3.Lerp(Vector3.zero, _lyingOffset, tip);

            if (progress < 1f || _landed) return;
            _landed = true;
            Physics.SyncTransforms();
            if (silentLanding) return;

            Vector3 center = transform.position + Vector3.up * _meatSpawnHeight;
            BloodDecals.TrySpawnPoolsAround(center, _pools, _poolRadius, _poolScale);
            SfxCue land = AudioTuningSO.Instance.Owl.corpseLand;
            if (land.IsSet) _audio.Value.PlaySFX(land.sfx, center, land.tune.volume, land.tune.Rolloff());
        }

        KnifeHitKind IKnifeTarget.KnifeHitKind => IsSpawned && _landed ? KnifeHitKind.Butcher : KnifeHitKind.None;

        /// <summary>Server-only. Each hit spills gore; the last one spills the meat and removes the body.</summary>
        void IKnifeTarget.Server_TakeKnifeHit(in KnifeStrike strike)
        {
            if (!IsServer || !IsSpawned || !_landed) return;

            _hits.Value = (byte)Mathf.Min(_hits.Value + 1, byte.MaxValue);
            Vector3 center = transform.position + Vector3.up * _meatSpawnHeight;
            bool done = _hits.Value >= _hitsToButcher;
            GoreRpc(center, done);
            if (!done) return;

            float startAngle = Random.value * 360f;
            for (int i = 0; i < _meatPieces; i++)
            {
                Vector3 outward = Quaternion.Euler(0f, startAngle + i * 360f / _meatPieces, 0f) * Vector3.forward;
                Meat.Server_Spawn(strike.MeatPrefab, center + outward * _meatSpread, outward);
            }
            NetworkObject.Despawn(destroy: true);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void GoreRpc(Vector3 at, bool final)
        {
            int bursts = final ? 4 : 2;
            for (int i = 0; i < bursts; i++)
                BloodDecals.TryEmitSplatter(at + Random.insideUnitSphere * 0.8f, _splatterAmount);
            BloodDecals.TrySpawnPoolsAround(at, _pools, _poolRadius, final ? _poolScale * 1.3f : _poolScale);
        }

        // --- Harpoon: reeled home by the server, followed by everyone else ---

        Transform IHarpoonTarget.HarpoonBody => transform;
        bool IHarpoonTarget.CanBeDragged => IsSpawned && _landed;
        bool IHarpoonTarget.IsHarpoonDriver => IsSpawned && IsServer;
        float IHarpoonTarget.HarpoonLyingRadius => _harpoonLyingRadius;

        void IHarpoonTarget.Harpoon_BeginDrag()
        {
            if (!IsServer || !IsSpawned) return;
            transform.SetParent(null, true);
            _restApplied = false;
            _transport.Value = OwlCorpseTransport.Drag(transform.position);
        }

        void IHarpoonTarget.Harpoon_DragTo(Vector3 rootPosition)
        {
            if (!IsServer || !IsSpawned) return;
            transform.position = rootPosition;
            _transport.Value = OwlCorpseTransport.Drag(rootPosition);
        }

        void IHarpoonTarget.Harpoon_EndDrag(Vector3 rootPosition)
        {
            if (!IsServer || !IsSpawned) return;
            Server_Rest(rootPosition);
        }

        void IHarpoonTarget.Harpoon_AbortDrag()
        {
            if (!IsServer || !IsSpawned || _transport.Value.Mode != OwlCorpseMode.Dragged) return;
            Server_Rest(transform.position);
        }

        /// <summary>Server-only. Sets the body down at <paramref name="floorPosition"/>; on a car it rides with it.</summary>
        private void Server_Rest(Vector3 floorPosition)
        {
            Physics.SyncTransforms(); // the train moved its colliders this frame
            float yaw = transform.eulerAngles.y;
            OwlCorpseTransport rest = OwlCorpseTransport.Rest(TrainAnchorRegistry.NoAnchor, floorPosition, yaw);

            if (_registry.Value.TryGetFirst(out TrainAuthority train)
                && Physics.Raycast(floorPosition + Vector3.up * 0.5f, Vector3.down, out RaycastHit hit, 2f, _trainMask, QueryTriggerInteraction.Ignore)
                && hit.collider.GetComponentInParent<TrainAuthority>() == train)
            {
                TrainCarAnchor anchor = train.ResolveBestAnchorAt(hit.point);
                if (anchor != null)
                {
                    Quaternion local = Quaternion.Inverse(anchor.transform.rotation) * transform.rotation;
                    rest = OwlCorpseTransport.Rest(anchor.AnchorId, anchor.transform.InverseTransformPoint(floorPosition), local.eulerAngles.y);
                }
            }
            _restApplied = false;
            _transport.Value = rest;
        }

        /// <summary>Observers: smooth toward the server's drag position (the server moves the body itself).</summary>
        private void FollowDrag(in OwlCorpseTransport state)
        {
            if (transform.parent != null) transform.SetParent(null, true);
            _restApplied = false;
            if (IsServer) return;

            if (!_dragSeen)
            {
                _dragSeen = true;
                transform.position = state.WorldPosition;
                return;
            }
            float k = 1f - Mathf.Exp(-Time.deltaTime / _dragSmoothing);
            transform.position = Vector3.Lerp(transform.position, state.WorldPosition, k);
        }

        /// <summary>Every machine: in the world, or under the car it was set down on (retried until the train exists).</summary>
        private void ApplyRest(in OwlCorpseTransport state)
        {
            _dragSeen = false;
            Quaternion yaw = Quaternion.Euler(0f, state.Yaw, 0f);
            if (state.AnchorId == TrainAnchorRegistry.NoAnchor)
            {
                if (_restApplied && _appliedRest.Equals(state) && transform.parent == null) return;
                transform.SetParent(null, true);
                transform.SetPositionAndRotation(state.WorldPosition, yaw);
            }
            else
            {
                Transform anchor = _registry.Value.TryGetFirst(out TrainAnchorRegistry anchors) && anchors != null ? anchors.Resolve(state.AnchorId) : null;
                if (anchor == null)
                {
                    _restApplied = false;
                    return;
                }
                if (_restApplied && _appliedRest.Equals(state) && _appliedAnchor == anchor && transform.parent == anchor) return;
                transform.SetParent(anchor, false);
                transform.SetLocalPositionAndRotation(state.Position, yaw);
                _appliedAnchor = anchor;
            }
            _appliedRest = state;
            _restApplied = true;
        }

        private void Server_CullCheck()
        {
            _nextCullCheck = Time.time + 2f;
            if (!_registry.Value.TryGetFirst(out TrainAuthority train)) return;
            if (Planar(train.transform.position, transform.position) < _cullTrainDistance) return;
            foreach (PlayerComponentsContainer player in _registry.Value.GetAll<PlayerComponentsContainer>())
                if (player != null && player.IsSpawned && Planar(player.Root.position, transform.position) < _cullPlayerRadius) return;
            NetworkObject.Despawn(destroy: true);
        }

        private static float Planar(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }
    }
}
