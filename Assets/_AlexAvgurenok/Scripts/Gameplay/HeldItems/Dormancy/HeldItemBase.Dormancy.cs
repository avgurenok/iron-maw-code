using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Lifecycle mode of a world item, sent as one byte.
    /// Values are fixed and must never be reordered: NetworkVariable serializes the enum by number.
    /// </summary>
    public enum WorldItemActivity : byte
    {
        /// <summary>
        /// Asleep in the pose authored in the editor. The default, and the key optimization: ~1800 items start here
        /// with zero traffic and zero NetworkVariable writes, since the pose is already identical in the scene.
        /// </summary>
        AuthoredRest = 0,

        /// <summary>Fully networked: NT ticks, Rigidbody is dynamic, physics is live.</summary>
        Live = 1,

        /// <summary>
        /// Asleep in a pose sent over the network because the item was moved. The pose reuses
        /// TrainRelativeSync.TrainLocalPosition/Rotation (which hold the world pose in world mode).
        /// </summary>
        WorldRest = 2
    }

    /// <summary>
    /// World item dormancy. Untouched authored items need no sync at all, so they sleep immediately on every machine:
    /// AuthoredRest (default) sleeps with no RPC or NetworkVariable write; Live is fully on; WorldRest sleeps in a networked pose.
    /// Sleep disables: DormantNetworkTransform (real tick removal), NetworkRigidbody, TrainRelativeSync, HeldItemClipDetector,
    /// this component's LateUpdate (it stays callable via GetComponentInParent), makes the Rigidbody kinematic + frozen,
    /// and hands colliders to WorldItemActivationDirector by player distance. Colliders, NOT Rigidbody.detectCollisions:
    /// the latter removes the actor from scene queries and breaks highlight/pickup SphereCasts.
    /// Renderers stay on; frustum culling handles them.
    /// Only the server wakes items authored inside a TrainBoardingZone at start (~20 writes per scene load).
    /// RPC vs NetworkVariable delivery order is not guaranteed, so state is recomputed from both Activity and IsHeld
    /// on any change; waking is idempotent.
    /// </summary>
    public abstract partial class HeldItemBase : IProximityActivated, IWorldMarkable
    {
        [Header("Dormancy")]
        [Tooltip("Disable if the item must always be a fully live network object (story key, scripted item). " +
                 "Leave enabled for anything that just lies on the map.")]
        [SerializeField] private bool _canSleep = true;

        [Tooltip("Seconds the item must lie still after a throw before falling asleep again.")]
        [SerializeField, Min(0.1f)] private float _restSettleDelay = 1.5f;

        [Tooltip("Speed (m/s) below which the item counts as resting. Same meaning as TrainRelativeSync._settleSpeedThreshold.")]
        [SerializeField, Min(0.001f)] private float _restSpeedThreshold = 0.06f;

        [Tooltip("Don't sleep while the owner is closer than this (m); otherwise the item freezes " +
                 "right at the feet of the player who just put it down.")]
        [SerializeField, Min(0f)] private float _restOwnerClearance = 4f;

        [Tooltip("Per-item collider activation radius (m). 0 uses the director default (30 m).")]
        [SerializeField, Min(0f)] private float _colliderActivationRadius = 0f;

        /// <summary>The only network variable of this mechanism (one byte). The pose reuses TrainRelativeSync.</summary>
        public NetworkVariable<WorldItemActivity> Activity { get; } = new(
            WorldItemActivity.AuthoredRest,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner
        );

        /// <summary>Whether the item is asleep on THIS machine. Local mirror of the network state.</summary>
        public bool IsDormant { get; private set; }

        private DormantNetworkTransform _dormantNetworkTransform;
        private NetworkTransform _plainNetworkTransform;
        private NetworkRigidbody _networkRigidbody;
        private TrainRelativeSync _trainRelativeSync;
        private HeldItemClipDetector _clipDetector;

        /// <summary>
        /// Cached TrainRelativeSync for subclasses. Subclasses must not declare their own field for it:
        /// Unity fails with "The same field name is serialized multiple times" on any field name clash in the hierarchy, even private.
        /// </summary>
        protected TrainRelativeSync TrainSync => _trainRelativeSync;

        // Authored NetworkRigidbody.AutoUpdateKinematicState; taken away during sleep and restored on wake.
        private bool _autoKinematicStateAuthored = true;

        /// <summary>
        /// Prefab-authored collision detection mode, captured once at spawn before any of our logic touches it,
        /// so waking restores exactly the prefab's mode (e.g. ContinuousDynamic). NGO never changes it.
        /// </summary>
        private CollisionDetectionMode _authoredCollisionMode = CollisionDetectionMode.ContinuousDynamic;

        /// <summary>
        /// Mode to restore when the item becomes a free physics body. Public because there are two exits:
        /// HeldItemBase.Unequip and TrainRelativeSync.DetachFromTrain; both must restore the same value.
        /// </summary>
        public CollisionDetectionMode AuthoredCollisionMode => _authoredCollisionMode;

        // GetComponentsInChildren allocates per call; the item hierarchy never changes at runtime.
        private Collider[] _cachedColliders;
        private Renderer[] _cachedRenderers;

        private WorldItemActivationDirector _activationDirector;
        private bool _registeredWithDirector;

        // Cached in both Awake and OnNetworkSpawn: their order is not guaranteed and never-shown items only get Awake.
        private bool _dormancyComponentsCached;
        private WorldItemInterestService _interestService;

        // Owned by the director; colliders are on only when not held AND a player is near (see RefreshColliderState).
        private bool _proximityActive;

        private float _restTimer;
        private CancellationTokenSource _dormancyCts;

        [NoAutoStaticsCleanup]
        private static readonly Collider[] EmptyColliders = Array.Empty<Collider>();
        [NoAutoStaticsCleanup]
        private static readonly Renderer[] EmptyRenderers = Array.Empty<Renderer>();

        Vector3 IProximityActivated.ActivationPosition => transform.position;
        float IProximityActivated.ActivationRadius => _colliderActivationRadius;

        // A live item always participates physically; the director drops it from the index on its next pass.
        bool IProximityActivated.WantsProximityGating => IsDormant;

        void IProximityActivated.SetProximityActive(bool active)
        {
            _proximityActive = active;
            RefreshColliderState();
        }

        /// <summary>
        /// Whether to outline this item from afar. Off by default on purpose: marking everything would flag 1057 small
        /// twigs. A mark claims "worth going here"; enable via override in specific classes (see CoalBig/CoalSmall).
        /// </summary>
        protected virtual bool IsWorldMarkable => false;

        Vector3 IWorldMarkable.MarkPosition => transform.position;

        /// <summary>
        /// Only a sleeping item has a cacheable position. Awake items include those authored inside train cars
        /// (woken by <see cref="ServerEvaluateInitialPlacementAsync"/>) that ride along with the train.
        /// </summary>
        bool IWorldMarkable.HasStaticPosition => IsDormant;

        Renderer[] IWorldMarkable.MarkRenderers => _cachedRenderers ?? EmptyRenderers;

        // Held items are never marked. Woken items are unregistered in LeaveDirector; this guards the frames in between.
        bool IWorldMarkable.WantsMarking => IsWorldMarkable && !NoWorldMark.Value && !IsHeld.Value && !_pouchedLocally;

        /// <summary>
        /// With interest management, clients only get nearby items spawned; the rest exist in the scene but their
        /// NetworkObject never spawns, so OnNetworkSpawn never runs for them. Put the item into the inert state
        /// immediately, or the optimization would silently not apply on clients.
        /// </summary>
        private void Awake()
        {
            MoveToWorldItemLayer();
            CacheDormancyComponents();
            GoDormant();
        }

        /// <summary>Caches everything used repeatedly. Called from Awake and OnNetworkSpawn.</summary>
        private void CacheDormancyComponents()
        {
            if (_dormancyComponentsCached) return;
            _dormancyComponentsCached = true;

            _dormantNetworkTransform = GetComponent<DormantNetworkTransform>();
            _plainNetworkTransform = GetComponent<NetworkTransform>();
            _networkRigidbody = GetComponent<NetworkRigidbody>();
            if (_networkRigidbody != null) _autoKinematicStateAuthored = _networkRigidbody.AutoUpdateKinematicState;
            _trainRelativeSync = GetComponent<TrainRelativeSync>();
            _clipDetector = GetComponent<HeldItemClipDetector>();

            // Capture the authored mode now: GoDormant runs right after and overwrites it with Discrete.
            if (_rigidbody == null) _rigidbody = GetComponent<Rigidbody>();
            if (_rigidbody != null) _authoredCollisionMode = _rigidbody.collisionDetectionMode;

            _cachedColliders = GetComponentsInChildren<Collider>(includeInactive: true) ?? EmptyColliders;
            _cachedRenderers = GetComponentsInChildren<Renderer>(includeInactive: true) ?? EmptyRenderers;

            if (_dormantNetworkTransform == null && _canSleep)
            {
                // A plain NT keeps ticking even when disabled, so the ~3.5 ms saving won't happen.
                Debug.LogWarning(
                    $"[HeldItemBase] '{name}': prefab has a plain NetworkTransform instead of " +
                    $"{nameof(DormantNetworkTransform)}. The item will sleep but will NOT leave the NGO network tick. " +
                    "Run IRON MAW/Dev/Perf Migration/1. Held items: NetworkTransform -> DormantNetworkTransform.", this);
            }
        }

        /// <summary>Subscribes to network state. Only for actually spawned items.</summary>
        private void InitializeDormancy()
        {
            CacheDormancyComponents();

            _dormancyCts = new CancellationTokenSource();

            // A runtime-spawned item is instantiated on clients before NGO applies its pose, so Awake registered it at
            // the prefab position and the directors cache that cell forever (no colliders, no highlight near the real
            // spot). Drop the stale entry; ApplyNetworkActivity re-joins at the spawned pose.
            if (_registeredWithDirector || _registeredWithMarkDirector) LeaveDirector();

            Activity.OnValueChanged += OnActivityChanged;
            IsHeld.OnValueChanged += OnHeldChangedForDormancy;

            if (IsServer)
            {
                // Must come first: otherwise the host can't pick up anything a client touched before.
                EnsureServerIsObserver();

                // Only the server decides visibility. Self-register instead of the service scanning ~30k prefab instances at load.
                if (_runtimeRegistry.Value.TryGetFirst(out WorldItemInterestService interest))
                {
                    _interestService = interest;
                    _interestService.Register(this);
                }
            }
        }

        /// <summary>
        /// Adds the server itself to the item's observers. Interest management disables SpawnWithObservers, so NGO's
        /// SetupObservers adds nobody, not even the server, and ChangeOwnership then refuses to give the host an item a
        /// client once owned ("client cannot see NetworkObject"). NGO treats "server always observes" as an invariant
        /// but only enforces it on fresh connections; we restore it here. Free: SendSpawnCallForObject skips the server
        /// client, so the only effect is Observers.Add(0).
        /// </summary>
        private void EnsureServerIsObserver()
        {
            NetworkObject netObj = NetworkObject;
            if (netObj == null || !netObj.IsSpawned) return;

            // Idempotent: a dedicated server adds itself, and a repeat NetworkShow would only warn "already visible".
            ulong serverId = NetworkManager.ServerClientId;
            if (netObj.IsNetworkVisibleTo(serverId)) return;

            netObj.NetworkShow(serverId);
        }

        /// <summary>Called from OnNetworkDespawn.</summary>
        private void ShutdownDormancy()
        {
            Activity.OnValueChanged -= OnActivityChanged;
            IsHeld.OnValueChanged -= OnHeldChangedForDormancy;

            if (_interestService != null)
            {
                _interestService.Unregister(this);
                _interestService = null;
            }

            _dormancyCts?.Cancel();
            _dormancyCts?.Dispose();
            _dormancyCts = null;

            LeaveDirector();
        }

        /// <summary>
        /// Syncs local state to network state. Called at spawn and on any Activity/IsHeld change.
        /// Idempotent, so the two independent event sources can't fight each other.
        /// </summary>
        private void ApplyNetworkActivity(bool atSpawn)
        {
            bool shouldBeLive = !_canSleep
                             || Activity.Value == WorldItemActivity.Live
                             || IsHeld.Value
                             || IsLocallyRigged;

            if (shouldBeLive)
            {
                WakeUp();
                return;
            }

            if (Activity.Value == WorldItemActivity.AuthoredRest)
            {
                GoDormant();
                return;
            }

            // WorldRest: at spawn the whole payload arrives at once, so the pose is safe to read. At runtime NGO may
            // apply the pose a tick after the flag, so the snap is deferred a frame.
            if (atSpawn)
            {
                SnapToReplicatedRestPose();
                GoDormant();
            }
            else
            {
                SnapThenSleepAsync(_dormancyCts.Token).Forget();
            }
        }

        /// <summary>
        /// The item is physically attached to the player's rig on THIS machine (hand, pocket, or between slots).
        /// It must never sleep then, whatever the network says; local rig state is known immediately, network state lags.
        /// </summary>
        private bool IsLocallyRigged => _cameraRoot != null || _isPocketed || _transitionTarget != null;

        private void OnActivityChanged(WorldItemActivity _, WorldItemActivity __) => ApplyNetworkActivity(atSpawn: false);

        private void OnHeldChangedForDormancy(bool previous, bool current)
        {
            // Second guard against "item frozen mid-throw": a just-released item is Live by definition; a stale local
            // Activity copy can say otherwise (see WakeForInteraction). WorldRest is written later by CommitRestAndSleep.
            if (previous && !current && _canSleep && IsOwner && IsSpawned
                && Activity.Value != WorldItemActivity.Live)
            {
                Activity.Value = WorldItemActivity.Live;
            }

            ApplyNetworkActivity(atSpawn: false);
        }

        private async UniTaskVoid SnapThenSleepAsync(CancellationToken token)
        {
            await UniTask.NextFrame(token).SuppressCancellationThrow();
            if (token.IsCancellationRequested || this == null) return;

            // The item may have been grabbed again while we waited.
            if (Activity.Value != WorldItemActivity.WorldRest || IsHeld.Value) return;

            SnapToReplicatedRestPose();
            GoDormant();
        }

        private void SnapToReplicatedRestPose()
        {
            if (_trainRelativeSync == null) return;
            if (!_trainRelativeSync.TryGetReplicatedWorldRestPose(out Vector3 position, out Quaternion rotation)) return;

            transform.SetPositionAndRotation(position, rotation);
        }

        /// <summary>
        /// Full sleep. Idempotent. Does not touch the pose: the caller must place the item first, since nothing
        /// moves or corrects it afterwards.
        /// </summary>
        private void GoDormant()
        {
            // No early-out on IsDormant on purpose: the network path must finish what the Awake path couldn't
            // (director registration, NT sleep). Every step is idempotent.
            IsDormant = true;
            _restTimer = 0f;

            // NT first: it's the only thing that could chase the pose after we lock the Rigidbody.
            if (_dormantNetworkTransform != null) _dormantNetworkTransform.Sleep();
            else if (_plainNetworkTransform != null) _plainNetworkTransform.enabled = false;

            // NetworkRigidbody re-decides isKinematic from authority, including after session sync (via
            // NT.InternalInitialization), which un-kinematized sleeping items on the host and let them fall through the
            // floor. Disabling the component doesn't stop NGO hooks; taking away AutoUpdateKinematicState does.
            if (_networkRigidbody != null)
            {
                _networkRigidbody.AutoUpdateKinematicState = false;
                _networkRigidbody.enabled = false;
            }

            // Don't set detectCollisions = false: it removes the actor from scene queries, breaking highlight/pickup.
            if (_rigidbody == null) _rigidbody = GetComponent<Rigidbody>();
            if (_rigidbody != null)
            {
                if (!_rigidbody.isKinematic)
                {
                    _rigidbody.linearVelocity = Vector3.zero;
                    _rigidbody.angularVelocity = Vector3.zero;
                    _rigidbody.isKinematic = true;
                }
                _rigidbody.interpolation = RigidbodyInterpolation.None;
                _rigidbody.constraints = RigidbodyConstraints.FreezeAll;
                _rigidbody.detectCollisions = true;

                // Explicit Discrete rather than relying on PhysX skipping continuous detection for a static kinematic body.
                // Must come after isKinematic = true: Unity rejects Continuous modes on kinematic bodies.
                _rigidbody.collisionDetectionMode = CollisionDetectionMode.Discrete;
            }

            // Each disabled component is one fewer Unity message per frame on each of ~1800 items.
            if (_trainRelativeSync != null) _trainRelativeSync.SuspendForDormancy(true);
            if (_clipDetector != null) _clipDetector.enabled = false;
            enabled = false;

            // The director disables colliders now and re-enables them only when a player is near.
            JoinDirector();
            RefreshColliderState();
        }

        /// <summary>Returns to fully networked mode. Idempotent.</summary>
        private void WakeUp()
        {
            if (!IsDormant) return;

            IsDormant = false;
            _restTimer = 0f;

            LeaveDirector();

            // Re-join right away as a moving candidate (IsDormant is already false) so items in train cars stay highlightable.
            JoinMarkDirector();

            enabled = true;
            // HeldItemClipDetector stays off: it is enabled only while held/pocketed by the local player.
            if (_trainRelativeSync != null) _trainRelativeSync.SuspendForDormancy(false);

            if (_rigidbody == null) _rigidbody = GetComponent<Rigidbody>();
            if (_rigidbody != null)
            {
                _rigidbody.detectCollisions = true;
                _rigidbody.constraints = RigidbodyConstraints.None;

                // An awake unheld item must be dynamic: TrainRelativeSync's CheckSettle ignores kinematic bodies, so an item
                // woken on a car would hang in world space as the train leaves. Equip re-kinematizes in the same frame.
                if (!IsHeld.Value && _rigidbody.isKinematic)
                {
                    _rigidbody.isKinematic = false;

                    // Restore the prefab's mode, only after leaving kinematic (see _authoredCollisionMode).
                    _rigidbody.collisionDetectionMode = _authoredCollisionMode;
                }

                // If still held (kinematic), Discrete stays on purpose; Unequip restores the authored mode on throw.
            }

            if (_networkRigidbody != null)
            {
                _networkRigidbody.enabled = true;
                // Restore the authored value, not a hard true: some prefabs may disable it on purpose.
                _networkRigidbody.AutoUpdateKinematicState = _autoKinematicStateAuthored;
            }

            if (_dormantNetworkTransform != null) _dormantNetworkTransform.Wake();
            else if (_plainNetworkTransform != null) _plainNetworkTransform.enabled = true;

            RefreshColliderState();
        }

        /// <summary>
        /// Wake entry point for code that learns about an interaction before the network does (pickup RPC, equip).
        /// Only the owner writes Activity; others just wake locally.
        /// The new owner must call this too: the server's Activity = Live write before ChangeOwnership never reaches
        /// the new owner, because NetworkVariableDeltaMessage skips owner-write variables for the owning client and
        /// SynchronizeOwnerNetworkVariables already sees the new owner. Without it, the owner's stale AuthoredRest
        /// made the item freeze mid-air on throw. Equip/EquipToPocket/TransitionTo call this after
        /// SafeEquipPickedUpItem confirms IsOwner.
        /// </summary>
        public void WakeForInteraction()
        {
            // Activity is irrelevant for items that can't sleep; don't send a byte per pickup.
            if (_canSleep && IsOwner && IsSpawned && Activity.Value != WorldItemActivity.Live)
                Activity.Value = WorldItemActivity.Live;

            WakeUp();
        }

        /// <summary>
        /// The single place deciding collider state; several conditions apply at once, so "last writer wins" would be a bug.
        /// </summary>
        private void RefreshColliderState()
        {
            // Swallowed by the furnace or hidden in a pouch overrides everything.
            bool enabledNow = !_swallowedLocally && !_pouchedLocally && !IsHeld.Value && (!IsDormant || _proximityActive);

            Collider[] colliders = _cachedColliders ?? EmptyColliders;
            for (int i = 0; i < colliders.Length; i++)
            {
                Collider col = colliders[i];
                if (col != null) col.enabled = enabledNow;
            }
        }

        /// <summary>
        /// True from the frame the item is locally swallowed (furnace, altar well) until the server Despawn. One-way.
        /// Read by FurnaceInteractable/AltarWell (re-trigger guard) and RefreshColliderState.
        /// </summary>
        public bool IsSwallowedLocally => _swallowedLocally;

        private bool _swallowedLocally;

        /// <summary>
        /// Owner-only, called from FurnaceInteractable and AltarWell. Collapses the item locally the frame it is swallowed,
        /// without waiting for the server Despawn round-trip (otherwise it visibly bounces out and players throw twice).
        /// Renderers are hidden rather than deactivating the GameObject (inactive spawned objects cause NGO issues);
        /// colliders go through RefreshColliderState; the Rigidbody is stopped so other clients, who see our owner-authoritative
        /// simulation, see it stop where it vanished. There is deliberately no rollback: the only server check that
        /// can refuse (ownership) was just verified via IsOwner.
        /// </summary>
        public void Owner_Vanish()
        {
            if (_swallowedLocally) return;
            _swallowedLocally = true;

            Renderer[] renderers = _cachedRenderers ?? EmptyRenderers;
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer != null) renderer.enabled = false;
            }

            RefreshColliderState();

            if (_rigidbody == null) _rigidbody = GetComponent<Rigidbody>();
            if (_rigidbody != null && !_rigidbody.isKinematic)
            {
                _rigidbody.linearVelocity = Vector3.zero;
                _rigidbody.angularVelocity = Vector3.zero;
                _rigidbody.isKinematic = true;
            }
        }

        private void JoinDirector()
        {
            JoinMarkDirector();

            if (_registeredWithDirector) return;
            if (!TryResolveDirector()) return;

            _activationDirector.Register(this);
            _registeredWithDirector = true;
        }

        private void LeaveDirector()
        {
            LeaveMarkDirector();

            if (!_registeredWithDirector) return;
            _registeredWithDirector = false;

            if (_activationDirector != null) _activationDirector.Unregister(this);

            // A woken item must get its colliders back immediately; only IsHeld controls them now.
            _proximityActive = true;
        }

        // Mark director: decides which list the item is in (static with cached position, or moving with live position).
        // Never-markable items skip director resolution entirely, which filters most of the ~1800 items at load.

        private WorldMarkDirector _markDirector;
        private bool _registeredWithMarkDirector;
        private bool _markedAsStatic;

        /// <summary>
        /// Registers with the mark director, or re-registers when the tracking mode changed (mode is fixed at registration
        /// and items move between static and moving all session; otherwise the moving list would grow all run).
        /// </summary>
        private void JoinMarkDirector()
        {
            if (!IsWorldMarkable) return;

            bool wantsStatic = IsDormant;
            if (_registeredWithMarkDirector && _markedAsStatic == wantsStatic) return;

            if (_registeredWithMarkDirector) LeaveMarkDirector();

            if (_markDirector == null && ServiceLocator.TryResolve(out IRuntimeRegistry registry))
                registry.TryGetFirst(out _markDirector);

            // No director in the scene: marking just doesn't work, items stay pickable.
            if (_markDirector == null) return;

            _markDirector.Register(this);
            _registeredWithMarkDirector = true;
            _markedAsStatic = wantsStatic;
        }

        private void LeaveMarkDirector()
        {
            if (!_registeredWithMarkDirector) return;
            _registeredWithMarkDirector = false;

            if (_markDirector != null) _markDirector.Unregister(this);
        }

        private bool TryResolveDirector()
        {
            if (_activationDirector != null) return true;

            // TryResolve, not _runtimeRegistry.Value: this runs from Awake on clients before services exist,
            // and Resolve throws (1900 exceptions at scene load).
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry))
                registry.TryGetFirst(out _activationDirector);

            if (_activationDirector == null)
            {
                // Without a director colliders stay on: items are still pickable, only distance pooling is lost.
                _proximityActive = true;
            }

            return _activationDirector != null;
        }

        /// <summary>
        /// Called from the live item's LateUpdate: once it stops interesting physics, it stops interesting the network.
        /// Never sleeps while attached to the train, since its pose is relative to a moving car.
        /// </summary>
        private void TickRestDetection()
        {
            if (!_canSleep || IsDormant || !IsSpawned || !IsOwner) return;
            if (IsHeld.Value || _cameraRoot != null || _isPocketed || _transitionTarget != null) return;

            if (_trainRelativeSync != null && _trainRelativeSync.IsRelativeToTrain.Value) return;

            // FrozenItemState pins the item its own way; two systems fighting over one Rigidbody would break.
            if (_frozenItemState != null && _frozenItemState.IsFreezingOrFrozen) return;

            if (_rigidbody == null) _rigidbody = GetComponent<Rigidbody>();
            if (_rigidbody == null || _rigidbody.isKinematic) return;

            bool atRest = _rigidbody.linearVelocity.sqrMagnitude < _restSpeedThreshold * _restSpeedThreshold
                       && _rigidbody.angularVelocity.sqrMagnitude < _restSpeedThreshold * _restSpeedThreshold;

            if (!atRest || IsOwnerTooClose())
            {
                _restTimer = 0f;
                return;
            }

            _restTimer += Time.deltaTime;
            if (_restTimer < _restSettleDelay) return;

            CommitRestAndSleep();
        }

        private bool IsOwnerTooClose()
        {
            if (_restOwnerClearance <= 0f) return false;
            if (!_runtimeRegistry.Value.TryGetFirst(out InteractionPredictor predictor)) return false;
            if (predictor == null || predictor.CameraRoot == null) return false;

            return (predictor.CameraRoot.position - transform.position).sqrMagnitude
                   < _restOwnerClearance * _restOwnerClearance;
        }

        /// <summary>The owner commits the final pose once and switches to WorldRest: one write instead of a per-tick NT stream.</summary>
        private void CommitRestAndSleep()
        {
            _trainRelativeSync?.CommitWorldRestPose();
            Activity.Value = WorldItemActivity.WorldRest;

            // The owner doesn't wait for its own echo; others arrive here via OnActivityChanged.
            GoDormant();
        }

        /// <summary>
        /// Server-only. For items spawned by gameplay (meat from a body), not authored props: wakes immediately,
        /// attaches to the train if inside a car, and applies the initial impulse. Call right after Spawn.
        /// </summary>
        public void Server_ReleaseAsFreshSpawn(Vector3 linearVelocity, Vector3 angularVelocity)
        {
            if (!IsServer || !IsSpawned) return;

            WakeForInteraction();
            AttachToTrainUnderSelf();

            if (_rigidbody == null) _rigidbody = GetComponent<Rigidbody>();
            if (_rigidbody == null || _rigidbody.isKinematic) return;
            _rigidbody.linearVelocity = linearVelocity;
            _rigidbody.angularVelocity = angularVelocity;
        }

        /// <summary>
        /// Owner-only. An external system (harpoon reel) just put the item down here: live physics, no momentum,
        /// riding the car it landed in, if any. <paramref name="holdStill"/>: pinned at once instead (kinematic in the
        /// car's frame, or asleep in the world), for bodies that would topple (a frozen statue).
        /// </summary>
        public void Owner_PutDown(Vector3 position, bool holdStill = false)
        {
            if (!IsOwner || !IsSpawned) return;

            WakeForInteraction();
            if (_rigidbody == null) _rigidbody = GetComponent<Rigidbody>();
            transform.position = position;
            if (_rigidbody != null)
            {
                _rigidbody.position = position;
                _rigidbody.isKinematic = false;
                _rigidbody.linearVelocity = Vector3.zero;
                _rigidbody.angularVelocity = Vector3.zero;
            }
            Physics.SyncTransforms();
            AttachToTrainUnderSelf();
            if (!holdStill) return;

            if (_trainRelativeSync != null && _trainRelativeSync.IsRelativeToTrain.Value) _trainRelativeSync.Owner_SettleNow();
            else if (_canSleep) CommitRestAndSleep();
            else if (_rigidbody != null) _rigidbody.isKinematic = true;
        }

        /// <summary>
        /// Owner-only. Moves a free item far away at once (altar well returns it to the station) and drops it with no
        /// momentum. The network transform is teleported so observers do not interpolate across the whole shaft.
        /// </summary>
        public void Owner_Teleport(Vector3 position)
        {
            if (!IsOwner || !IsSpawned) return;

            Owner_PutDown(position);
            if (_dormantNetworkTransform != null) _dormantNetworkTransform.Teleport(position, transform.rotation, transform.localScale);
            else if (_plainNetworkTransform != null && _plainNetworkTransform.enabled) _plainNetworkTransform.Teleport(position, transform.rotation, transform.localScale);
        }

        private void AttachToTrainUnderSelf()
        {
            if (!_runtimeRegistry.Value.TryGetFirst(out TrainAnchorRegistry anchorRegistry) || anchorRegistry == null) return;
            TrainAuthority train = anchorRegistry.GetComponentInParent<TrainAuthority>();
            TrainCarAnchor anchor = train != null ? train.ResolveBestAnchorAt(transform.position) : null;
            if (anchor != null) _trainRelativeSync?.AttachToTrain(anchor);
        }

        /// <summary>
        /// Server-only. Items authored inside a TrainBoardingZone must start live, since they ride with the car.
        /// Waits a frame because TrainAuthority gathers its zones in Awake and TrainAnchorRegistry registers on spawn.
        /// </summary>
        private async UniTaskVoid ServerEvaluateInitialPlacementAsync(CancellationToken token)
        {
            await UniTask.NextFrame(token).SuppressCancellationThrow();
            if (token.IsCancellationRequested || this == null || !IsSpawned || !IsServer) return;
            if (Activity.Value != WorldItemActivity.AuthoredRest || IsHeld.Value) return;

            if (!_runtimeRegistry.Value.TryGetFirst(out TrainAnchorRegistry anchorRegistry)) return;
            if (anchorRegistry == null) return;

            TrainAuthority train = anchorRegistry.GetComponentInParent<TrainAuthority>();
            if (train == null) return;

            TrainCarAnchor anchor = train.ResolveBestAnchorAt(transform.position);
            if (anchor == null) return;

            WakeForInteraction();
            _trainRelativeSync?.AttachToTrain(anchor);
        }
    }
}
