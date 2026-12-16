using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Installed Carrier safe (SafeItem places it, train cars only). Each time the train docks at a Repository the server
    /// drops one Banknote into the hollow and the door swings open (handle spins first); on departure every safe shuts.
    /// Notes nobody takes stay inside and pile up (no cap, user 2026-11-30). Installed closed, does nothing until the next
    /// arrival. The open door has no collider (crew walks through it). Living players: E hold = dismantle back into the
    /// item; the notes are separate items and stay where they lie.
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    public class SafeMount : NetworkBehaviour, IDeployedMount, IInteractable, IHoldInteractable, IInteractionPrompt, IRuntimable
    {
        [Header("Parts")]
        [SerializeField, RequiredValue, Tooltip("Shell colliders (floor, roof, walls); the first one is used for the reach check.")]
        private Collider[] _shell;
        [SerializeField, RequiredValue] private Transform _door;
        [SerializeField, RequiredValue, Tooltip("Closed door only: off as soon as the door swings, back on once it is shut.")]
        private Collider _doorCollider;
        [SerializeField, RequiredValue] private Transform _handle;
        [SerializeField, RequiredValue] private Transform _dial;
        [SerializeField, RequiredValue] private NetworkObject _itemPrefab;
        [SerializeField, RequiredValue] private HeldItemBase _banknotePrefab;
        [SerializeField, RequiredValue, Tooltip("Cavity floor center (mount space); notes land around it.")]
        private Transform _noteSpot;
        [SerializeField, Tooltip("Random note offset on the cavity floor (x across, y along the depth), meters.")]
        private Vector2 _noteJitter = new(0.05f, 0.07f);
        [SerializeField, Range(0f, 45f), Tooltip("Random note yaw around the safe's facing, degrees.")]
        private float _noteYawJitter = 20f;
        [SerializeField, Tooltip("Layers the drop ray lands the note on (cavity floor, earlier notes).")]
        private LayerMask _noteSupport = ~0;

        [Header("Animation (random per safe per cycle: several safes never move in step)")]
        [SerializeField, Tooltip("Door yaw when open, degrees around the hinge (negative = swings outward to the left of the hinge).")]
        private float _doorOpenYaw = -105f;
        [SerializeField, Tooltip("Handle turn, degrees around the door normal.")]
        private float _handleTurn = 200f;
        [SerializeField, Tooltip("Dial spin while the handle turns, degrees.")]
        private float _dialTurn = -540f;
        [SerializeField, Tooltip("Delay before the sequence starts, seconds (min, max).")]
        private Vector2 _startDelay = new(0.1f, 1.2f);
        [SerializeField, Tooltip("Handle + dial turn, seconds (min, max).")]
        private Vector2 _handleSeconds = new(0.55f, 0.9f);
        [SerializeField, Tooltip("Door swing, seconds (min, max).")]
        private Vector2 _doorSeconds = new(1.1f, 1.7f);

        [Header("Interaction")]
        [SerializeField, Min(0.2f)] private float _dismantleHoldSeconds = 1.6f;
        [SerializeField, Min(0.5f)] private float _maxUseDistance = 2.5f;
        [SerializeField, Range(0f, 1f), Tooltip("Server-side slack on the hold time (network latency).")]
        private float _holdTimeTolerance = 0.3f;
        [SerializeField] private Renderer[] _outlineRenderers;
        [SerializeField] private string _promptDismantle = "HOLD E  DISMANTLE";

        [Header("Audio")]
        [SerializeField] private SFXType _installedSfx = SFXType.LargeMetalInstall0;
        [SerializeField] private SFXType _dismantledSfx = SFXType.LargeMetalItemPickingUp0;
        [SerializeField] private SFXType _handleSfx = SFXType.LargeMetalInstall1;
        [SerializeField] private SFXType _doorSwingSfx = SFXType.LeverSqueakLoopable0;
        [SerializeField] private SFXType _doorShutSfx = SFXType.DoorMetalKnock0;
        [SerializeField, Range(0f, 1f)] private float _volume = 0.9f;

        private readonly NetworkVariable<MountPlacement> _placement = new(
            default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<bool> _open = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<double> _installedAt = new(
            0d, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Dictionary<ulong, double> _holdStartedAt = new();

        private MountPlacement? _pendingPlacement;
        private IDisposable _stationsSubscription;
        private StationDirector _stations;
        private bool _placementApplied;
        private bool _registered;

        // Local animation (cosmetic, every peer rolls its own timings).
        private Quaternion _doorClosed, _handleClosed, _dialClosed;
        private bool _animOpening;
        private float _animStart = float.NegativeInfinity;
        private float _handleDur = 0.7f, _doorDur = 1.4f;
        private float _handleT, _doorT;
        private bool _handleSfxPlayed, _doorSfxPlayed, _shutSfxPlayed = true;

        /// <summary>Server, before Spawn. Written into the variable in OnNetworkSpawn (lands in the spawn payload).</summary>
        public void Server_SetPlacement(MountPlacement placement) => _pendingPlacement = placement;

        public bool IsOpen => _open.Value;

        // ─── Lifecycle ───────────────────────────────────────────────────────

        private void Awake()
        {
            _doorClosed = _door.localRotation;
            _handleClosed = _handle.localRotation;
            _dialClosed = _dial.localRotation;
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            NetworkObject.AutoObjectParentSync = false;
            if (IsServer)
            {
                if (_pendingPlacement.HasValue) _placement.Value = _pendingPlacement.Value;
                _pendingPlacement = null;
                _open.Value = false;
                _installedAt.Value = GameClock.ServerNow(NetworkManager);
                _stationsSubscription = _registry.Value.Slot<StationDirector>().Bind(stations =>
                {
                    _stations = stations;
                    stations.OnPhaseChanged += Server_OnPhaseChanged;
                    return () =>
                    {
                        stations.OnPhaseChanged -= Server_OnPhaseChanged;
                        _stations = null;
                    };
                });
            }
            _placement.OnValueChanged += OnPlacementChanged;
            _open.OnValueChanged += OnOpenChanged;
            ApplyPlacement();
            SnapPose(_open.Value);
            _registry.Value.Register(this);
            _registered = true;
            if (GameClock.ServerNow(NetworkManager) - _installedAt.Value < 1.5d) PlaySfx(_installedSfx, transform.position);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _placement.OnValueChanged -= OnPlacementChanged;
            _open.OnValueChanged -= OnOpenChanged;
            _stationsSubscription?.Dispose();
            _stationsSubscription = null;
            _holdStartedAt.Clear();
            if (_registered && ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            _registered = false;
        }

        private void OnPlacementChanged(MountPlacement _, MountPlacement __) => ApplyPlacement();

        private void ApplyPlacement()
        {
            MountPlacement p = _placement.Value;
            Quaternion yaw = Quaternion.Euler(0f, p.Yaw, 0f);
            if (!p.IsOnTrain)
            {
                // Train-only placement rules; a ground safe can only come from a stale/modded client.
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
            TickAnimation();
        }

        // ─── Server: station cycle ───────────────────────────────────────────

        private void Server_OnPhaseChanged(StationPhase phase, int station)
        {
            if (!IsServer || !IsSpawned) return;
            if (phase == StationPhase.Docked)
            {
                if (!_placement.Value.IsOnTrain) return;
                Server_DropBanknote(station);
                _open.Value = true;
            }
            else if (_open.Value)
            {
                _open.Value = false;
            }
        }

        /// <summary>One note onto the cavity floor (or the pile already there), random spot and yaw; door still shut.</summary>
        private void Server_DropBanknote(int station)
        {
            Vector3 local = new(Random.Range(-_noteJitter.x, _noteJitter.x), 0f, Random.Range(-_noteJitter.y, _noteJitter.y));
            Vector3 spot = _noteSpot.TransformPoint(local);
            Vector3 up = _noteSpot.up;
            // Land on the floor or on the notes already lying there (cavity is ~0.7 m tall: start the ray well inside).
            Vector3 from = spot + up * 0.55f;
            float lift = 0.01f;
            if (Physics.Raycast(from, -up, out RaycastHit hit, 0.7f, _noteSupport, QueryTriggerInteraction.Ignore)
                && Vector3.Dot(hit.point - spot, up) > 0f)
                lift += Vector3.Dot(hit.point - spot, up);
            Quaternion rotation = Quaternion.AngleAxis(Random.Range(-_noteYawJitter, _noteYawJitter), up) * _noteSpot.rotation;

            HeldItemBase note = Instantiate(_banknotePrefab, spot + up * lift, rotation);
            note.NetworkObject.Spawn(destroyWithScene: true);
            note.Server_ReleaseAsFreshSpawnSettled(0.6f, 0.5f);
            Debug.Log($"[{nameof(SafeMount)}] Station {station}: banknote into {name}.", this);
        }

        // ─── Animation ───────────────────────────────────────────────────────

        private void OnOpenChanged(bool _, bool open)
        {
            // Restart from the current pose's end state; a flip mid-sequence (rare) snaps to the start of the new one.
            _animOpening = open;
            _animStart = Time.time + Random.Range(_startDelay.x, _startDelay.y);
            _handleDur = Random.Range(_handleSeconds.x, _handleSeconds.y);
            _doorDur = Random.Range(_doorSeconds.x, _doorSeconds.y);
            _handleSfxPlayed = _doorSfxPlayed = false;
            _shutSfxPlayed = open;
        }

        private void SnapPose(bool open)
        {
            _animOpening = open;
            _animStart = float.NegativeInfinity;
            _handleT = _doorT = open ? 1f : 0f;
            _handleSfxPlayed = _doorSfxPlayed = _shutSfxPlayed = true;
            ApplyPose();
        }

        private void TickAnimation()
        {
            if (float.IsNegativeInfinity(_animStart)) return;
            float e = Time.time - _animStart;
            if (e < 0f) return;

            if (_animOpening)
            {
                // Handle (and dial) first, then the door.
                _handleT = Mathf.Clamp01(e / _handleDur);
                _doorT = EaseDoor(Mathf.Clamp01((e - _handleDur) / _doorDur));
                if (!_handleSfxPlayed) { _handleSfxPlayed = true; PlaySfx(_handleSfx, _handle.position); }
                if (!_doorSfxPlayed && e >= _handleDur) { _doorSfxPlayed = true; PlaySfx(_doorSwingSfx, _door.position); }
                if (e >= _handleDur + _doorDur) _animStart = float.NegativeInfinity;
            }
            else
            {
                // Door swings shut, then the handle locks it.
                _doorT = 1f - EaseDoor(Mathf.Clamp01(e / _doorDur));
                _handleT = 1f - Mathf.Clamp01((e - _doorDur) / _handleDur);
                if (!_doorSfxPlayed) { _doorSfxPlayed = true; PlaySfx(_doorSwingSfx, _door.position); }
                if (!_shutSfxPlayed && e >= _doorDur) { _shutSfxPlayed = true; PlaySfx(_doorShutSfx, _door.position); }
                if (!_handleSfxPlayed && e >= _doorDur) { _handleSfxPlayed = true; PlaySfx(_handleSfx, _handle.position); }
                if (e >= _doorDur + _handleDur) _animStart = float.NegativeInfinity;
            }
            ApplyPose();
        }

        /// <summary>Heavy door: slow start, settles at the end.</summary>
        private static float EaseDoor(float t) => t * t * (3f - 2f * t);

        private void ApplyPose()
        {
            // Rotations in the parent's space (door around the vertical hinge, knobs around the door normal = local Z).
            _door.localRotation = Quaternion.Euler(0f, _doorOpenYaw * _doorT, 0f) * _doorClosed;
            _handle.localRotation = _handleClosed * Quaternion.Euler(0f, 0f, _handleTurn * _handleT);
            _dial.localRotation = _dialClosed * Quaternion.Euler(0f, 0f, _dialTurn * _handleT);
            _doorCollider.enabled = _doorT <= 0.001f;
        }

        // ─── IInteractable / IHoldInteractable ───────────────────────────────

        // Below loose items (0), unlike the other mounts (3): the notes inside sit right on the shell colliders, and an
        // aim tie at 0 picked the safe (playtest 2026-11-30). Any item hit wins; the safe only when nothing else is.
        public int Priority => -1;

        public bool CanInteract => IsSpawned && !PlayerGhost.LocalIsGhost;

        Renderer[] IHighlightable.GetOutlineRenderers() => CanInteract ? _outlineRenderers : Array.Empty<Renderer>();

        public float HoldSeconds => _dismantleHoldSeconds;

        public void HoldStarted() => HoldStartedRpc();

        public void HoldCanceled() => HoldCanceledRpc();

        public void Interact() => RequestDismantleRpc();

        string IInteractionPrompt.InteractionPrompt => IsSpawned && !PlayerGhost.LocalIsGhost ? Loc.T(_promptDismantle) : null;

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
            if (!held)
            {
                Debug.LogWarning($"[{nameof(SafeMount)}] Dismantle by client {sender} refused: hold too short or never started.", this);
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
                Debug.LogError($"[{nameof(SafeMount)}] {_itemPrefab.name} has no {nameof(HeldItemBase)}; it stays on the floor.", this);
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
            float best = float.MaxValue;
            foreach (Collider c in _shell)
                if (c != null) best = Mathf.Min(best, (c.ClosestPoint(p) - p).sqrMagnitude);
            return best <= _maxUseDistance * _maxUseDistance;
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
