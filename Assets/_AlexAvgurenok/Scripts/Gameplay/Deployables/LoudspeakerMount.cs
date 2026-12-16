using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Installed Carrier loudspeaker (LoudspeakerItem places it, on a train car or the ground): a PA stand, mic toward the
    /// installer (-Z), three horns facing away (+Z). Any number can stand. Only the base, post and mic collide (the horn
    /// head overhangs the porch freely). Living players: E tap = step up to the mic (StationOperatorController: body and
    /// view locked behind the mic, E again lets go at once), E hold = dismantle back into the item (refused while someone
    /// speaks). Server decides the operator; the mount keeps server ownership (nothing to steer).
    /// The operator's voice plays only from HornPoint, megaphone-coloured, for everyone (VoicePlayerAudioLink, VoiceRoute.Loudspeaker).
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    public class LoudspeakerMount : NetworkBehaviour, IDeployedMount, IInteractable, ITapOrHoldInteractable, IBlockableInteractable,
        IOperableStation, IInteractionPrompt, IRuntimable
    {
        public const ulong NoOperator = ulong.MaxValue;

        [SerializeField, RequiredValue, Tooltip("Colliders of the base, post and mic: reach checks and aim.")]
        private Collider[] _body;
        [SerializeField, RequiredValue] private NetworkObject _itemPrefab;
        [SerializeField, RequiredValue, Tooltip("Middle horn mouth: where the operator's voice comes from.")]
        private Transform _hornPoint;
        [SerializeField, RequiredValue, Tooltip("Mic capsule: the operator's mouth goes here.")]
        private Transform _micPoint;
        [SerializeField, RequiredValue, Tooltip("Operator feet behind the mic, facing the horns (+Z).")]
        private Transform _operatorStand;
        [SerializeField, RequiredValue, Tooltip("Operator camera: eye height over the stand, looking at the mic.")]
        private Transform _viewAnchor;
        [SerializeField, RequiredValue, Tooltip("Right hand IK target (wrist pose) on the push-to-talk box, thumb on the button. One-handed: the left arm hangs.")]
        private Transform _rightGrip;
        [SerializeField, RequiredValue, Tooltip("Right elbow IK hint: down and out, so the arm hangs instead of flaring.")]
        private Transform _rightElbowHint;
        [SerializeField, Range(-30f, 10f), Tooltip("Operator FOV change, degrees: a slight narrowing.")]
        private float _viewFovDelta = -6f;
        [SerializeField, Min(0.2f)] private float _dismantleHoldSeconds = 1.6f;
        [SerializeField, Min(0.5f)] private float _maxUseDistance = 2.5f;
        [SerializeField, Range(0f, 1f), Tooltip("Server-side slack on the hold time (network latency).")]
        private float _holdTimeTolerance = 0.3f;
        [SerializeField] private Renderer[] _outlineRenderers;
        [SerializeField] private SFXType _installedSfx = SFXType.ScrewdriverInstall0;
        [SerializeField] private SFXType _dismantledSfx = SFXType.LargeMetalItemPickingUp0;
        [SerializeField, Range(0f, 1f)] private float _volume = 0.9f;
        [SerializeField] private SFXType _grabSfx = SFXType.None;
        [SerializeField] private SFXType _releaseSfx = SFXType.None;
        [SerializeField] private string _promptApproach = "E  SPEAK     HOLD E  DISMANTLE";
        [SerializeField] private string _promptOperating = "SPEAKING THROUGH THE LOUDSPEAKER    E  LET GO";
        [SerializeField] private string _dismantleRefusedNotice = "SOMEONE IS SPEAKING INTO IT.";

        private readonly NetworkVariable<MountPlacement> _placement = new(
            default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<ulong> _operator = new(
            NoOperator, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<double> _installedAt = new(
            0d, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Dictionary<ulong, double> _holdStartedAt = new();

        private MountPlacement? _pendingPlacement;
        private bool _placementApplied;
        private bool _registered;
        private bool _locallyOperated;
        private float _nextOperatorCheckAt;
        private int _operatorOutOfReachChecks;

        private const float OperatorCheckInterval = 0.5f;

        public ulong OperatorClientId => _operator.Value;
        public bool IsOperated => _operator.Value != NoOperator;

        /// <summary>Server, before Spawn. Written into the variable in OnNetworkSpawn (lands in the spawn payload).</summary>
        public void Server_SetPlacement(MountPlacement placement) => _pendingPlacement = placement;

        /// <summary>Middle horn mouth (voice source).</summary>
        public Transform HornPoint => _hornPoint;

        /// <summary>Mic capsule (operator's mouth target).</summary>
        public Transform MicPoint => _micPoint;

        // ─── Lifecycle ───────────────────────────────────────────────────────

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            NetworkObject.AutoObjectParentSync = false;
            if (IsServer)
            {
                if (_pendingPlacement.HasValue) _placement.Value = _pendingPlacement.Value;
                _pendingPlacement = null;
                _installedAt.Value = GameClock.ServerNow(NetworkManager);
            }
            _placement.OnValueChanged += OnPlacementChanged;
            _operator.OnValueChanged += OnOperatorChanged;
            ApplyPlacement();
            _registry.Value.Register(this);
            _registered = true;
            OperableStations.Add(this);
            if (GameClock.ServerNow(NetworkManager) - _installedAt.Value < 1.5d) PlaySfx(_installedSfx, transform.position);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _placement.OnValueChanged -= OnPlacementChanged;
            _operator.OnValueChanged -= OnOperatorChanged;
            OperableStations.Remove(this);
            _locallyOperated = false;
            _holdStartedAt.Clear();
            if (_registered && ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            _registered = false;
        }

        private void OnPlacementChanged(MountPlacement _, MountPlacement __) => ApplyPlacement();

        private void OnOperatorChanged(ulong previous, ulong current)
        {
            if (current != NoOperator) PlaySfx(_grabSfx, _micPoint.position);
            else if (previous != NoOperator) PlaySfx(_releaseSfx, _micPoint.position);
        }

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

            Transform anchor = _registry.Value.TryGetFirst(out TrainAnchorRegistry anchors) && anchors != null
                ? anchors.Resolve(p.AnchorId) : null;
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

        private void Update()
        {
            if (!IsSpawned) return;
            if (!_placementApplied) ApplyPlacement();
            if (IsServer) Server_ValidateOperator();
        }

        // ─── IInteractable / ITapOrHoldInteractable ──────────────────────────

        // Above loose items (0), below doors (5), like the other mounts.
        public int Priority => 3;

        public bool CanInteract => IsSpawned && !IsOperated && !PlayerGhost.LocalIsGhost;

        Renderer[] IHighlightable.GetOutlineRenderers() => CanInteract ? _outlineRenderers : Array.Empty<Renderer>();

        /// <summary>Greyed while the local hands hold something Big: neither action would go through.</summary>
        bool IBlockableInteractable.IsActionBlocked =>
            TryGetLocalOperator(out StationOperatorController controller) && !controller.Owner_CanOperate(explain: false);

        public float HoldSeconds => _dismantleHoldSeconds;

        public void HoldStarted() => HoldStartedRpc();

        public void HoldCanceled() => HoldCanceledRpc();

        /// <summary>Hold completed: dismantle (the server refuses it while someone speaks).</summary>
        public void Interact()
        {
            if (IsOperated)
            {
                if (_registry.Value.TryGetFirst(out ContributorNotice notice)) notice.Show(Loc.T(_dismantleRefusedNotice));
                return;
            }
            RequestDismantleRpc();
        }

        /// <summary>Tap: step up to the mic.</summary>
        public void Tap()
        {
            if (!TryGetLocalOperator(out StationOperatorController controller)) return;
            if (!controller.Owner_CanOperate(explain: true)) return;
            RequestOperateRpc();
        }

        string IInteractionPrompt.InteractionPrompt => CanInteract ? Loc.T(_promptApproach) : null;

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
                // A repeated request (lost grant): grant again; anyone else waits.
                if (_operator.Value == sender) GrantOperateRpc(RpcTarget.Single(sender, RpcTargetUse.Temp));
                return;
            }
            if (!Server_TryGetPlayer(sender, out PlayerComponentsContainer player) || player.Health.IsDead) return;
            if (!Server_IsWithinReach(player)) return;

            _operator.Value = sender;
            GrantOperateRpc(RpcTarget.Single(sender, RpcTargetUse.Temp));
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void ReleaseOperateRpc(RpcParams rpcParams = default)
        {
            if (_operator.Value == rpcParams.Receive.SenderClientId) Server_ClearOperator();
        }

        private void Server_ClearOperator()
        {
            _operator.Value = NoOperator;
            _operatorOutOfReachChecks = 0;
        }

        /// <summary>The operator left, died or disconnected without letting go: free the mic.</summary>
        private void Server_ValidateOperator()
        {
            if (!IsOperated || Time.unscaledTime < _nextOperatorCheckAt) return;
            _nextOperatorCheckAt = Time.unscaledTime + OperatorCheckInterval;
            ulong id = _operator.Value;
            bool connected = id == NetworkManager.ServerClientId || NetworkManager.ConnectedClients.ContainsKey(id);
            if (!connected || !Server_TryGetPlayer(id, out PlayerComponentsContainer player) || player.Health.IsDead)
            {
                Server_ClearOperator();
                return;
            }
            // Walked off without letting go (a lost release, a client-side abort): two checks in a row far away.
            float far = Mathf.Max(_maxUseDistance * 2f, 6f);
            _operatorOutOfReachChecks = (player.Root.position - transform.position).sqrMagnitude > far * far ? _operatorOutOfReachChecks + 1 : 0;
            if (_operatorOutOfReachChecks >= 2) Server_ClearOperator();
        }

        // ─── Operating: operator owner ───────────────────────────────────────

        [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
        private void GrantOperateRpc(RpcParams rpcParams = default)
        {
            if (!TryGetLocalOperator(out StationOperatorController controller))
            {
                Debug.LogError($"[{nameof(LoudspeakerMount)}] Operate granted, but the local player has no {nameof(StationOperatorController)} (run IRON MAW/Items/Rebuild Harpoon Launcher).", this);
                ReleaseOperateRpc();
                return;
            }
            if (controller.IsOperating && ReferenceEquals(controller.Station, this)) return;

            _locallyOperated = true;
            if (!controller.Owner_Begin(this)) _locallyOperated = false;
        }

        // ─── IOperableStation ────────────────────────────────────────────────

        string IOperableStation.ControlsPrompt => _promptOperating;

        public bool IsAvailable => this != null && IsSpawned;

        Transform IOperableStation.StationRoot => transform;

        public bool IsOperatedBy(ulong clientId) => _operator.Value == clientId;

        // Body and view are locked: nothing to steer.
        void IOperableStation.Owner_Steer(float turnAxis, float pitchDeltaDegrees, float deltaTime, Func<Vector3, bool> canStandAt) { }

        void IOperableStation.Owner_Release()
        {
            if (!_locallyOperated) return;
            _locallyOperated = false;
            if (IsSpawned) ReleaseOperateRpc();
        }

        void IOperableStation.Owner_PrimaryAction() { }

        void IOperableStation.Owner_SecondaryAction() { }

        public Pose OperatorPose => new(_operatorStand.position, _operatorStand.rotation);

        public Pose ViewPose => new(_viewAnchor.position, _viewAnchor.rotation);

        // Positive is down: the anchor's own pitch over the mount's horizon.
        float IOperableStation.ViewPitchDegrees => Mathf.DeltaAngle(0f, _viewAnchor.localEulerAngles.x);

        float IOperableStation.ViewFovDeltaDegrees => _viewFovDelta;

        Vector3 IOperableStation.OperatorVelocity => Vector3.zero;

        public bool TryGetGrips(out Transform leftHand, out Transform rightHand)
        {
            leftHand = null; // one-handed: the left arm hangs on its clip
            rightHand = _rightGrip;
            return rightHand != null;
        }

        public bool TryGetElbowHints(out Transform leftElbow, out Transform rightElbow)
        {
            leftElbow = null;
            rightElbow = _rightElbowHint;
            return rightElbow != null;
        }

        // ─── Server: dismantle ───────────────────────────────────────────────

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void HoldStartedRpc(RpcParams rpcParams = default) =>
            _holdStartedAt[rpcParams.Receive.SenderClientId] = GameClock.ServerNow(NetworkManager);

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void HoldCanceledRpc(RpcParams rpcParams = default) =>
            _holdStartedAt.Remove(rpcParams.Receive.SenderClientId);

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestDismantleRpc(RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            bool held = _holdStartedAt.TryGetValue(sender, out double startedAt)
                        && GameClock.ServerNow(NetworkManager) - startedAt >= _dismantleHoldSeconds - _holdTimeTolerance;
            _holdStartedAt.Remove(sender);
            if (!IsSpawned) return;
            if (IsOperated)
            {
                Debug.LogWarning($"[{nameof(LoudspeakerMount)}] Dismantle by client {sender} refused: client {_operator.Value} is speaking.", this);
                return;
            }
            if (!held)
            {
                Debug.LogWarning($"[{nameof(LoudspeakerMount)}] Dismantle by client {sender} refused: hold too short or never started.", this);
                return;
            }
            if (!Server_TryGetPlayer(sender, out PlayerComponentsContainer player) || player.Health.IsDead || !Server_IsWithinReach(player)) return;

            NetworkObject item = Instantiate(_itemPrefab, transform.position + transform.up * 1.2f, transform.rotation);
            item.Spawn(destroyWithScene: true);
            if (item.TryGetComponent(out HeldItemBase heldItem))
            {
                heldItem.Server_ReleaseAsFreshSpawn(Vector3.zero, Vector3.zero);
                player.HeldItems.Server_GiveToHand(heldItem);
            }
            else
            {
                Debug.LogError($"[{nameof(LoudspeakerMount)}] {_itemPrefab.name} has no {nameof(HeldItemBase)}; it stays on the floor.", this);
            }

            DismantledRpc(transform.position);
            NetworkObject.Despawn(true);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void DismantledRpc(Vector3 at) => PlaySfx(_dismantledSfx, at);

        // ─── Helpers ─────────────────────────────────────────────────────────

        private bool Server_IsWithinReach(PlayerComponentsContainer player)
        {
            Vector3 p = player.Root.position + Vector3.up * 0.9f;
            float max = _maxUseDistance * _maxUseDistance;
            foreach (Collider c in _body)
                if (c != null && (c.ClosestPoint(p) - p).sqrMagnitude <= max) return true;
            return false;
        }

        private bool Server_TryGetPlayer(ulong clientId, out PlayerComponentsContainer player)
        {
            player = null;
            foreach (PlayerComponentsContainer candidate in _registry.Value.GetAll<PlayerComponentsContainer>())
            {
                if (candidate == null || !candidate.IsSpawned || candidate.OwnerClientId != clientId) continue;
                player = candidate;
                return true;
            }
            return false;
        }

        private void PlaySfx(SFXType sfx, Vector3 at)
        {
            if (sfx != SFXType.None && ServiceLocator.TryResolve(out IAudioWriteService audio)) audio.PlaySFX(sfx, at, _volume);
        }
    }
}
