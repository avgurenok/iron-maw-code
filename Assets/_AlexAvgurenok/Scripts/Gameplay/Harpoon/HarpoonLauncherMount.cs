using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Where a mount is nailed: anchor-local pose on a car, shared (unshifted, <see cref="WorldOrigin.ToShared"/>)
    /// world pose elsewhere: read off-car poses through <see cref="WorldPosition"/>. Upright, yaw only.
    /// </summary>
    public struct MountPlacement : INetworkSerializable, IEquatable<MountPlacement>
    {
        public byte AnchorId;
        public Vector3 Position;
        public float Yaw;

        public bool IsOnTrain => AnchorId != TrainAnchorRegistry.NoAnchor;

        /// <summary>This machine's world position of an off-car placement.</summary>
        public Vector3 WorldPosition => WorldOrigin.FromShared(Position);

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref AnchorId);
            serializer.SerializeValue(ref Position);
            serializer.SerializeValue(ref Yaw);
        }

        public bool Equals(MountPlacement other) => AnchorId == other.AnchorId && Position == other.Position && Yaw == other.Yaw;
        public override bool Equals(object obj) => obj is MountPlacement other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(AnchorId, Position, Yaw);
    }

    /// <summary>
    /// Installed harpoon launcher: furniture nailed to a car (or the ground), operated by one player at a time.
    ///
    /// E tap: take the handle (server grants, the operator becomes the NetworkObject owner and writes the aim).
    /// E hold: dismantle back into a carried HarpoonLauncherItem (server checks the hold time it measured itself).
    ///
    /// The NetworkObject never parents through NGO (AutoObjectParentSync off): every machine parents it locally under
    /// the TrainCarAnchor named by the networked placement, so it rides the car with no transform traffic at all.
    /// Only the aim (yaw, pitch) is networked; observers smooth toward it. Launcher_Base never turns; YawPivot
    /// (rotating part, cannon, harpoon) turns around the column; PitchPivot (cannon, harpoon) tilts.
    /// The operator orbits the column behind the handle: StationOperatorController copies OperatorPose to the body.
    /// The harpoon itself (fire, flight, hit, reel, drag) lives in HarpoonLauncherMount.Shot.cs.
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    [DefaultExecutionOrder(70)] // after TrainPassenger(50) and StationOperatorController(60): a dragged body is placed last
    public partial class HarpoonLauncherMount : NetworkBehaviour, IDeployedMount, IInteractable, ITapOrHoldInteractable, IBlockableInteractable,
        IOperableStation, IInteractionPrompt
    {
        public const ulong NoOperator = ulong.MaxValue;

        [Header("Rig")]
        [SerializeField, RequiredValue] private Transform _yawPivot;
        [SerializeField, RequiredValue] private Transform _pitchPivot;
        [Tooltip("Operator camera. Child of PitchPivot: behind the breech, just above the sight rail.")]
        [SerializeField, RequiredValue] private Transform _viewAnchor;
        [SerializeField, RequiredValue] private Transform _leftGrip;
        [SerializeField, RequiredValue] private Transform _rightGrip;
        [Tooltip("Operator feet in YawPivot space at rest, projected onto the mount root's floor.")]
        [SerializeField] private Vector3 _operatorStandLocal = new(0f, 0f, -1.55f);
        [Tooltip("Where the stand spot has no room or floor (narrow roof, crates), the operator steps in toward the " +
                 "column down to this distance before the turn is refused, meters.")]
        [SerializeField, Min(0.3f)] private float _minOperatorRadius = 0.9f;
        [Tooltip("How fast the operator steps in or back out, m/s.")]
        [SerializeField, Min(0.1f)] private float _operatorStepSpeed = 2.5f;

        [Header("Aim")]
        [Tooltip("A/D turn speed, degrees/s. Slow and fixed: the crew feels the weight.")]
        [SerializeField, Range(5f, 180f)] private float _turnSpeed = 40f;
        [Tooltip("Turn acceleration, degrees/s².")]
        [SerializeField, Min(1f)] private float _turnAcceleration = 160f;
        [Tooltip("Lowest barrel elevation, degrees (negative is down).")]
        [SerializeField, Range(-70f, 0f)] private float _pitchMin = -40f;
        [Tooltip("Highest barrel elevation, degrees.")]
        [SerializeField, Range(0f, 80f)] private float _pitchMax = 40f;
        [Tooltip("Operator FOV change, degrees: a slight narrowing focuses the aim.")]
        [SerializeField, Range(-30f, 10f)] private float _viewFovDelta = -8f;
        [Tooltip("Observers: how fast the displayed aim catches the networked one (1/s).")]
        [SerializeField, Min(1f)] private float _remoteAimSharpness = 14f;

        [Header("Interaction")]
        [SerializeField, Min(0.2f)] private float _dismantleHoldSeconds = 1.6f;
        [Tooltip("Server: max distance from the mount root to the requesting player, meters.")]
        [SerializeField, Min(1f)] private float _maxUseDistance = 3.5f;
        [Tooltip("Server: the measured hold may fall short of the required one by this much (RPC jitter), seconds.")]
        [SerializeField, Range(0f, 1f)] private float _holdTimeTolerance = 0.3f;
        [Tooltip("Carried item spawned on dismantle.")]
        [SerializeField, RequiredValue] private NetworkObject _itemPrefab;

        [Header("Audio")]
        [SerializeField] private HarpoonMountAudio _audio = new();

        [Header("Outline")]
        [SerializeField] private Renderer[] _outlineRenderers = Array.Empty<Renderer>();

        private readonly NetworkVariable<MountPlacement> _placement = new(
            new MountPlacement { AnchorId = TrainAnchorRegistry.NoAnchor },
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<ulong> _operator = new(
            NoOperator, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // x = yaw around the column, y = elevation (positive up). Written by the operator, who owns the object.
        private readonly NetworkVariable<Vector2> _aim = new(
            Vector2.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        // Server time of the install: only a fresh mount plays the install sound (not a late joiner's copy).
        private readonly NetworkVariable<double> _installedAt = new(
            0d, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        // Server-only: when each client started holding E for a dismantle, in server time.
        private readonly Dictionary<ulong, double> _dismantleHoldStartedAt = new();

        private float _shownYaw;
        private float _shownPitch;
        private float _turnVelocity;
        private bool _locallyOperated;
        private bool _placementApplied;
        private float _nextOperatorCheckAt;
        private float _prevShownYaw;
        private float _operatorRadius = -1f;

        private const float OperatorRadiusStep = 0.1f;

        private const float OperatorCheckInterval = 0.5f;

        public ulong OperatorClientId => _operator.Value;
        public bool IsOperated => _operator.Value != NoOperator;

        // ─── Server API ──────────────────────────────────────────────────────

        private MountPlacement? _pendingPlacement;

        /// <summary>
        /// Server, before Spawn: where the mount stands. Written into the variable in OnNetworkSpawn (NGO warns about
        /// writes before spawn), which still lands in the spawn payload.
        /// </summary>
        public void Server_SetPlacement(MountPlacement placement) => _pendingPlacement = placement;

        // ─── Lifecycle ───────────────────────────────────────────────────────

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _shiftSubscription ??= WorldOrigin.Subscribe(this, OnWorldShifted);
            NetworkObject.AutoObjectParentSync = false;
            if (IsServer && _pendingPlacement.HasValue)
            {
                _placement.Value = _pendingPlacement.Value;
                _pendingPlacement = null;
                _installedAt.Value = GameClock.ServerNow(NetworkManager);
            }
            _placement.OnValueChanged += OnPlacementChanged;
            _operator.OnValueChanged += OnOperatorChanged;
            ApplyPlacement();
            _shownYaw = _prevShownYaw = _aim.Value.x;
            _shownPitch = _aim.Value.y;
            ApplyPivots();
            InitializeShot();
            OperableStations.Add(this);
            if (GameClock.ServerNow(NetworkManager) - _installedAt.Value < 1.5d) _audio.PlayInstalled(transform.position);
        }

        private void OnOperatorChanged(ulong previous, ulong current)
        {
            if (current != NoOperator) _audio.PlayGrab(_viewAnchor.position);
            else if (previous != NoOperator) _audio.PlayRelease(_viewAnchor.position);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _placement.OnValueChanged -= OnPlacementChanged;
            _operator.OnValueChanged -= OnOperatorChanged;
            ShutdownShot();
            OperableStations.Remove(this);
            _dismantleHoldStartedAt.Clear();
        }

        private void OnPlacementChanged(MountPlacement _, MountPlacement __) => ApplyPlacement();

        private void ApplyPlacement()
        {
            MountPlacement p = _placement.Value;
            Quaternion yaw = Quaternion.Euler(0f, p.Yaw, 0f);
            if (!p.IsOnTrain)
            {
                transform.SetParent(null, true);
                transform.SetPositionAndRotation(p.WorldPosition, yaw);
                _placementApplied = true;
                return;
            }

            Transform anchor = ResolveAnchor(p.AnchorId);
            if (anchor == null)
            {
                // Retried from Update: the train may spawn after this object on a late join.
                _placementApplied = false;
                return;
            }
            transform.SetParent(anchor, false);
            transform.SetLocalPositionAndRotation(p.Position, yaw);
            _placementApplied = true;
        }

        private Transform ResolveAnchor(byte anchorId) =>
            _registry.Value.TryGetFirst(out TrainAnchorRegistry anchors) && anchors != null ? anchors.Resolve(anchorId) : null;

        private void Update()
        {
            if (!IsSpawned) return;
            if (!_placementApplied) ApplyPlacement();
            if (IsServer) Server_ValidateOperator();

            if (!_locallyOperated)
            {
                Vector2 aim = _aim.Value;
                float t = 1f - Mathf.Exp(-_remoteAimSharpness * Time.deltaTime);
                _shownYaw = Mathf.LerpAngle(_shownYaw, aim.x, t);
                _shownPitch = Mathf.Lerp(_shownPitch, aim.y, t);
                ApplyPivots();
            }
            else if (IsOwner)
            {
                Vector2 aim = new(_shownYaw, _shownPitch);
                if ((aim - _aim.Value).sqrMagnitude > 0.0001f) _aim.Value = aim;
            }

            float dt = Mathf.Max(Time.deltaTime, 1e-5f);
            _audio.SetTurnRate(Mathf.Abs(Mathf.DeltaAngle(_prevShownYaw, _shownYaw)) / dt / _turnSpeed);
            _prevShownYaw = _shownYaw;

            TickShot();
        }

        private void ApplyPivots()
        {
            _yawPivot.localRotation = Quaternion.Euler(0f, _shownYaw, 0f);
            _pitchPivot.localRotation = Quaternion.Euler(-_shownPitch, 0f, 0f);
        }

        // ─── IInteractable / ITapOrHoldInteractable ──────────────────────────

        // Above loose items (0), below doors (5): a launcher stands among crates on the roof.
        public int Priority => 3;

        public bool CanInteract => IsSpawned && !IsOperated;

        Renderer[] IHighlightable.GetOutlineRenderers() => IsOperated ? Array.Empty<Renderer>() : _outlineRenderers;

        /// <summary>Greyed while the local hands hold something Big: neither action would go through.</summary>
        bool IBlockableInteractable.IsActionBlocked
        {
            get
            {
                if (!TryGetLocalOperator(out StationOperatorController controller)) return false;
                return !controller.Owner_CanOperate(explain: false);
            }
        }

        public float HoldSeconds => _dismantleHoldSeconds;

        public void HoldStarted() => DismantleHoldStartedRpc();

        public void HoldCanceled() => DismantleHoldCanceledRpc();

        /// <summary>Hold completed: dismantle. Refused while the harpoon is out (it would be lost).</summary>
        public void Interact()
        {
            if (!IsHarpoonHome)
            {
                if (_registry.Value.TryGetFirst(out ContributorNotice notice)) notice.Show(Loc.T(_dismantleRefusedNotice));
                return;
            }
            RequestDismantleRpc();
        }

        /// <summary>Tap: take the handle.</summary>
        public void Tap()
        {
            if (!TryGetLocalOperator(out StationOperatorController controller)) return;
            if (!controller.Owner_CanOperate(explain: true)) return;
            RequestOperateRpc();
        }

        private bool TryGetLocalOperator(out StationOperatorController controller)
        {
            controller = null;
            return _registry.Value.TryGetFirst(out controller) && controller != null;
        }

        // ─── Operating: server ───────────────────────────────────────────────

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestOperateRpc(RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            if (IsOperated)
            {
                if (_operator.Value == sender) GrantOperateRpc(RpcTarget.Single(sender, RpcTargetUse.Temp));
                return;
            }
            if (!Server_TryGetLivingPlayer(sender, out PlayerComponentsContainer player)) return;
            if (!Server_IsWithinReach(player)) return;

            _operator.Value = sender;
            if (OwnerClientId != sender) NetworkObject.ChangeOwnership(sender);
            GrantOperateRpc(RpcTarget.Single(sender, RpcTargetUse.Temp));
        }

        /// <param name="finalAim">The operator's last aim: its own owner-write may arrive after ownership is gone.</param>
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void ReleaseOperateRpc(Vector2 finalAim, RpcParams rpcParams = default)
        {
            if (_operator.Value != rpcParams.Receive.SenderClientId) return;
            Server_ClearOperator();
            finalAim.x = Mathf.Repeat(finalAim.x + 180f, 360f) - 180f;
            finalAim.y = Mathf.Clamp(finalAim.y, _pitchMin, _pitchMax);
            if (IsOwner && float.IsFinite(finalAim.x) && float.IsFinite(finalAim.y)) _aim.Value = finalAim;
        }

        private void Server_ClearOperator()
        {
            _operator.Value = NoOperator;
            _operatorOutOfReachChecks = 0;
            if (!IsOwnedByServer) NetworkObject.RemoveOwnership();
        }

        /// <summary>The operator left, died or disconnected without letting go: free the handle.</summary>
        private void Server_ValidateOperator()
        {
            if (!IsOperated || Time.unscaledTime < _nextOperatorCheckAt) return;
            _nextOperatorCheckAt = Time.unscaledTime + OperatorCheckInterval;
            ulong id = _operator.Value;
            bool connected = id == NetworkManager.ServerClientId || NetworkManager.ConnectedClients.ContainsKey(id);
            if (!connected || !Server_TryGetLivingPlayer(id, out PlayerComponentsContainer player))
            {
                Server_ClearOperator();
                return;
            }
            // Walked off without letting go (a lost release, a client-side abort): two checks in a row far away.
            float far = Mathf.Max(_maxUseDistance * 2f, 6f);
            _operatorOutOfReachChecks = (player.Root.position - transform.position).sqrMagnitude > far * far ? _operatorOutOfReachChecks + 1 : 0;
            if (_operatorOutOfReachChecks >= 2) Server_ClearOperator();
        }

        private int _operatorOutOfReachChecks;

        // ─── Operating: operator owner ───────────────────────────────────────

        [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
        private void GrantOperateRpc(RpcParams rpcParams = default)
        {
            if (!TryGetLocalOperator(out StationOperatorController controller))
            {
                Debug.LogError($"[{nameof(HarpoonLauncherMount)}] Operate granted, but the local player has no {nameof(StationOperatorController)} (run IRON MAW/Items/Rebuild Harpoon Launcher).", this);
                ReleaseOperateRpc(new Vector2(_shownYaw, _shownPitch));
                return;
            }
            if (controller.IsOperating && ReferenceEquals(controller.Station, this)) return;

            _turnVelocity = 0f;
            _locallyOperated = true;
            if (!controller.Owner_Begin(this)) _locallyOperated = false;
            else CameraShake.Local(CameraShake.Strength.Light, 0.3f);
        }


        public bool IsAvailable => this != null && IsSpawned;

        Transform IOperableStation.StationRoot => transform;

        public bool IsOperatedBy(ulong clientId) => _operator.Value == clientId;

        void IOperableStation.Owner_Steer(float turnAxis, float pitchDeltaDegrees, float deltaTime, Func<Vector3, bool> canStandAt)
        {
            _turnVelocity = Mathf.MoveTowards(_turnVelocity, Mathf.Clamp(turnAxis, -1f, 1f) * _turnSpeed, _turnAcceleration * deltaTime);
            float nextYaw = _shownYaw + _turnVelocity * deltaTime;
            if (_operatorRadius < 0f) _operatorRadius = NominalOperatorRadius;

            // The body walks around the column with the gun. Where the usual spot has no room or no floor it steps in
            // toward the column; only when even the closest spot is blocked does the turn stop.
            if (!TryFindStandRadius(nextYaw, canStandAt, out float radius))
            {
                _turnVelocity = 0f;
                nextYaw = _shownYaw;
                if (!TryFindStandRadius(nextYaw, canStandAt, out radius)) radius = _operatorRadius;
            }
            _operatorRadius = Mathf.MoveTowards(_operatorRadius, radius, _operatorStepSpeed * deltaTime);

            _shownYaw = Mathf.Repeat(nextYaw + 180f, 360f) - 180f;
            _shownPitch = Mathf.Clamp(_shownPitch + pitchDeltaDegrees, _pitchMin, _pitchMax);
            ApplyPivots();
        }

        void IOperableStation.Owner_Release()
        {
            if (!_locallyOperated) return;
            _locallyOperated = false;
            _turnVelocity = 0f;
            if (IsSpawned) ReleaseOperateRpc(new Vector2(_shownYaw, _shownPitch));
        }

        public Pose OperatorPose => new(OperatorPositionAt(_shownYaw, CurrentOperatorRadius), transform.rotation * Quaternion.Euler(0f, _shownYaw, 0f));

        private float NominalOperatorRadius => new Vector2(_operatorStandLocal.x, _operatorStandLocal.z).magnitude;
        private float CurrentOperatorRadius => _operatorRadius < 0f ? NominalOperatorRadius : _operatorRadius;

        /// <summary>Farthest free radius at this yaw, nominal first, stepping in to the minimum.</summary>
        private bool TryFindStandRadius(float yaw, Func<Vector3, bool> canStandAt, out float radius)
        {
            float nominal = NominalOperatorRadius;
            for (radius = nominal; radius >= _minOperatorRadius - 1e-3f; radius -= OperatorRadiusStep)
                if (canStandAt(OperatorPositionAt(yaw, radius))) return true;
            radius = nominal;
            return false;
        }

        public Pose ViewPose => new(_viewAnchor.position, _viewAnchor.rotation);

        float IOperableStation.ViewPitchDegrees => -_shownPitch;

        float IOperableStation.ViewFovDeltaDegrees => _viewFovDelta;

        Vector3 IOperableStation.OperatorVelocity
        {
            get
            {
                // Tangent of the orbit: positive yaw turns the body to its right.
                float radius = CurrentOperatorRadius;
                Vector3 right = transform.rotation * Quaternion.Euler(0f, _shownYaw, 0f) * Vector3.right;
                return right * (_turnVelocity * Mathf.Deg2Rad * radius);
            }
        }

        public bool TryGetGrips(out Transform leftHand, out Transform rightHand)
        {
            leftHand = _leftGrip;
            rightHand = _rightGrip;
            return leftHand != null && rightHand != null;
        }

        public bool TryGetElbowHints(out Transform leftElbow, out Transform rightElbow)
        {
            leftElbow = rightElbow = null;
            return false;
        }

        private Vector3 OperatorPositionAt(float yaw, float radius)
        {
            Vector3 pivotLocal = transform.InverseTransformPoint(_yawPivot.position);
            pivotLocal.y = 0f;
            Vector3 stand = _operatorStandLocal;
            float nominal = NominalOperatorRadius;
            if (nominal > 1e-4f) stand *= radius / nominal;
            return transform.TransformPoint(pivotLocal + Quaternion.Euler(0f, yaw, 0f) * stand);
        }

        // ─── Dismantle ───────────────────────────────────────────────────────

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void DismantleHoldStartedRpc(RpcParams rpcParams = default) =>
            _dismantleHoldStartedAt[rpcParams.Receive.SenderClientId] = GameClock.ServerNow(NetworkManager);

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void DismantleHoldCanceledRpc(RpcParams rpcParams = default) =>
            _dismantleHoldStartedAt.Remove(rpcParams.Receive.SenderClientId);

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestDismantleRpc(RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            bool held = _dismantleHoldStartedAt.TryGetValue(sender, out double startedAt);
            _dismantleHoldStartedAt.Remove(sender);

            if (!IsSpawned || IsOperated) return;
            if (_shot.Value.Phase != HarpoonPhase.Loaded) return;
            if (!held || GameClock.ServerNow(NetworkManager) - startedAt < _dismantleHoldSeconds - _holdTimeTolerance)
            {
                Debug.LogWarning($"[{nameof(HarpoonLauncherMount)}] Dismantle by client {sender} refused: hold too short or never started.", this);
                return;
            }
            if (!Server_TryGetLivingPlayer(sender, out PlayerComponentsContainer player) || !Server_IsWithinReach(player)) return;

            Vector3 up = transform.up;
            NetworkObject item = Instantiate(_itemPrefab, transform.position + up * 1.2f, transform.rotation * Quaternion.Euler(0f, _aim.Value.x, 0f));
            item.Spawn(destroyWithScene: true);

            if (item.TryGetComponent(out HeldItemBase heldItem))
            {
                heldItem.Server_ReleaseAsFreshSpawn(Vector3.zero, Vector3.zero);
                player.HeldItems.Server_GiveToHand(heldItem);
            }
            else
            {
                Debug.LogError($"[{nameof(HarpoonLauncherMount)}] {_itemPrefab.name} has no {nameof(HeldItemBase)}; it stays on the floor.", this);
            }

            DismantledRpc(transform.position);
            NetworkObject.Despawn(true);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void DismantledRpc(Vector3 at)
        {
            _audio.PlayDismantled(at);
            CameraShake.LocalAt(at, _mountShakeRadius, CameraShake.Strength.Medium, 0.45f);
        }

        [Tooltip("Players within this radius feel the launcher's fire, impacts, reel and dismantle.")]
        [SerializeField, Min(0f)] private float _mountShakeRadius = 12f;

        // ─── Server helpers ──────────────────────────────────────────────────

        private bool Server_IsWithinReach(PlayerComponentsContainer player) =>
            (player.Root.position - transform.position).sqrMagnitude <= _maxUseDistance * _maxUseDistance;

        private bool Server_TryGetLivingPlayer(ulong clientId, out PlayerComponentsContainer player)
        {
            player = null;
            foreach (PlayerComponentsContainer candidate in _registry.Value.GetAll<PlayerComponentsContainer>())
            {
                if (candidate == null || !candidate.IsSpawned || candidate.OwnerClientId != clientId) continue;
                player = candidate;
                return !candidate.Health.IsDead;
            }
            return false;
        }
    }
}
