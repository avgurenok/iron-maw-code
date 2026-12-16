using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Installed coffin (train only, CoffinItem places it). One charge per leg: a ghost holds E on it and stands up alive
    /// beside it, Bloodied with random HP in that band; the old corpse stays (well return still lifts the penalty).
    /// The lid slides aside while spent. Charge = <see cref="_usedAtStation"/> differs from StationDirector.StationIndex,
    /// which changes when the train begins arriving at the next station, so the coffin is ready again for the next leg
    /// with no event wiring, and the spent state survives dismantle/reinstall (carried by CoffinItem).
    ///
    /// Living players: E hold = dismantle back into the carried item. Ghosts: E hold = revive (charged only).
    /// For a local ghost a charged coffin is outlined bold violet from afar (OutlineRendererFeature, anomaly channel);
    /// close up the usual white use-target outline joins it.
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    public class CoffinMount : NetworkBehaviour, IDeployedMount, IInteractable, IHoldInteractable, IGhostInteractable,
        IInteractionPrompt, IReviveSpot, IRuntimable
    {
        public const int NeverUsed = -1;

        [Header("Lid")]
        [SerializeField, RequiredValue] private Transform _lid;
        [Tooltip("Off while the lid is open: an open lid must never wall in the revived Contributor.")]
        [SerializeField] private Collider _lidCollider;
        [Tooltip("Spent lid = turned by Open Euler around this point, then moved by Open Offset (coffin model space). " +
                 "Lying: hinge 0, slid aside onto the rim. Standing: turned edge-on and leaned against the coffin beside it.")]
        [SerializeField] private Vector3 _lidHinge;
        [SerializeField] private Vector3 _lidOpenEuler = new(0f, -8f, -4f);
        [SerializeField] private Vector3 _lidOpenOffset = new(0.34f, -0.03f, -0.12f);

        [Header("Use")]
        [SerializeField, Min(0.2f)] private float _reviveHoldSeconds = 3f;
        [SerializeField, Min(0.2f)] private float _dismantleHoldSeconds = 1.6f;
        [Tooltip("Server: max distance from the requester to the coffin's collider, meters.")]
        [SerializeField, Min(0.5f)] private float _maxUseDistance = 2.5f;
        [Tooltip("Server: the measured hold may fall short of the required one by this much (RPC jitter), seconds.")]
        [SerializeField, Range(0f, 1f)] private float _holdTimeTolerance = 0.3f;
        [Tooltip("Body state after the revive: HP is random inside its band (PlayerHealth.Server_ReviveWounded).")]
        [SerializeField] private ForgottenDamageState _reviveLook = ForgottenDamageState.Bloodied;
        [SerializeField, RequiredValue] private Collider _body;
        [Tooltip("Carried item spawned on dismantle.")]
        [SerializeField, RequiredValue] private NetworkObject _itemPrefab;

        [Header("Revive exit")]
        [Tooltip("Where the revived stands, in order of preference; forward = the way they face.")]
        [SerializeField] private Transform[] _exitPoints = Array.Empty<Transform>();
        [Tooltip("Layers that block an exit spot (walls, crates, other players).")]
        [SerializeField] private LayerMask _exitBlockers;
        [SerializeField, RequiredValue] private CoffinRiseView _riseView;

        [Header("Ghost outline")]
        [SerializeField] private Color _ghostOutlineColor = new(0.62f, 0.2f, 1f, 1f);
        [SerializeField, Range(1, 3)] private int _ghostOutlineThickness = 3;
        [SerializeField, Min(1f)] private float _ghostOutlineRange = 120f;
        [SerializeField] private Renderer[] _outlineRenderers = Array.Empty<Renderer>();

        [Header("Audio")]
        [SerializeField] private SFXType _installedSfx = SFXType.ScrewdriverInstall0;
        [SerializeField] private SFXType _dismantledSfx = SFXType.WoodBoxBigPickingUp0;
        [SerializeField] private SFXType _lidSfx = SFXType.WoodFalling0;
        [SerializeField, Range(0f, 1f)] private float _volume = 0.9f;

        [Header("Prompts")]
        [SerializeField] private string _promptDismantle = "HOLD E  DISMANTLE";
        [SerializeField] private string _promptRevive = "HOLD E  RETURN TO THE BODY";
        [SerializeField] private string _promptSpentGhost = "THE COFFIN IS SPENT UNTIL THE NEXT REPOSITORY.";

        private readonly NetworkVariable<MountPlacement> _placement = new(
            default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<int> _usedAtStation = new(
            NeverUsed, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<double> _installedAt = new(
            0d, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Dictionary<ulong, double> _holdStartedAt = new();

        private MountPlacement? _pendingPlacement;
        private int _pendingUsedAtStation = NeverUsed;
        private bool _placementApplied;
        private bool _registered;
        private Vector3 _lidClosedPosition;
        private Quaternion _lidClosedRotation;
        private bool _lidShownOpen;
        private StationDirector _stations;

        // ─── Public state ────────────────────────────────────────────────────

        /// <summary>Station index the charge was spent at, or NeverUsed. Everyone.</summary>
        public int UsedAtStation => _usedAtStation.Value;

        /// <summary>Ready to revive one ghost this leg. Everyone.</summary>
        public bool IsCharged => IsChargedFor(_usedAtStation.Value);

        public Renderer[] OutlineRenderers => _outlineRenderers;
        public Color GhostOutlineColor => _ghostOutlineColor;
        public int GhostOutlineThickness => _ghostOutlineThickness;

        /// <summary>Violet outline strength for the local viewer: only a local ghost sees it, only while charged.</summary>
        public float GhostOutlineAlpha(Vector3 viewer)
        {
            if (!IsSpawned || !PlayerGhost.LocalIsGhost || !IsCharged) return 0f;
            float d = Vector3.Distance(viewer, transform.position);
            return Mathf.Clamp01((_ghostOutlineRange - d) / (_ghostOutlineRange * 0.15f));
        }

        private bool IsChargedFor(int usedAt)
        {
            if (usedAt == NeverUsed) return true;
            StationDirector stations = ResolveStations();
            return stations != null && stations.StationIndex != usedAt;
        }

        private StationDirector ResolveStations()
        {
            if (_stations != null) return _stations;
            _registry.Value.TryGetFirst(out _stations);
            return _stations;
        }

        // ─── Server API ──────────────────────────────────────────────────────

        /// <summary>Server, before Spawn. Written into the variable in OnNetworkSpawn (lands in the spawn payload).</summary>
        public void Server_SetPlacement(MountPlacement placement) => _pendingPlacement = placement;

        /// <summary>Server, before Spawn: the charge state carried by the item.</summary>
        public void Server_SetUsedAtStation(int station) => _pendingUsedAtStation = station;

        // ─── Lifecycle ───────────────────────────────────────────────────────

        private void Awake()
        {
            if (_lid != null)
            {
                _lidClosedPosition = _lid.localPosition;
                _lidClosedRotation = _lid.localRotation;
            }
            if (_exitBlockers.value == 0)
                _exitBlockers = LayerMask.GetMask("Default", "TransparentFX", "Train", "Railroad", "POI", "DefaultPlayer", "Creature", "WorldItem");
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            NetworkObject.AutoObjectParentSync = false;
            if (IsServer)
            {
                if (_pendingPlacement.HasValue) _placement.Value = _pendingPlacement.Value;
                _pendingPlacement = null;
                _usedAtStation.Value = _pendingUsedAtStation;
                _installedAt.Value = GameClock.ServerNow(NetworkManager);
            }
            _placement.OnValueChanged += OnPlacementChanged;
            ApplyPlacement();
            ApplyLid(force: true, playSound: false);
            _registry.Value.Register(this);
            _registered = true;
            if (GameClock.ServerNow(NetworkManager) - _installedAt.Value < 1.5d) PlaySfx(_installedSfx, transform.position);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _placement.OnValueChanged -= OnPlacementChanged;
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
            ApplyLid(force: false, playSound: true);
        }

        /// <summary>Instant switch, no animation: closed while charged, open (slid or swung, see _lidHinge) while spent.</summary>
        private void ApplyLid(bool force, bool playSound)
        {
            if (_lid == null) return;
            bool open = !IsCharged;
            if (!force && open == _lidShownOpen) return;
            _lidShownOpen = open;
            if (open)
            {
                Quaternion turn = Quaternion.Euler(_lidOpenEuler);
                Vector3 position = _lidHinge + turn * (_lidClosedPosition - _lidHinge) + _lidOpenOffset;
                _lid.SetLocalPositionAndRotation(position, turn * _lidClosedRotation);
            }
            else
            {
                _lid.SetLocalPositionAndRotation(_lidClosedPosition, _lidClosedRotation);
            }
            if (_lidCollider != null) _lidCollider.enabled = !open;
            if (playSound) PlaySfx(_lidSfx, _lid.position);
        }

        // ─── IInteractable / IHoldInteractable ───────────────────────────────

        // Above loose items (0), below doors (5), like the harpoon launcher.
        public int Priority => 3;

        public bool CanInteract => IsSpawned && (!PlayerGhost.LocalIsGhost || IsCharged);

        Renderer[] IHighlightable.GetOutlineRenderers() => CanInteract ? _outlineRenderers : Array.Empty<Renderer>();

        GhostAction IGhostInteractable.GhostAction => GhostAction.None;

        public float HoldSeconds => PlayerGhost.LocalIsGhost ? _reviveHoldSeconds : _dismantleHoldSeconds;

        public void HoldStarted() => HoldStartedRpc();

        public void HoldCanceled() => HoldCanceledRpc();

        public void Interact()
        {
            if (PlayerGhost.LocalIsGhost) RequestReviveRpc();
            else RequestDismantleRpc();
        }

        string IInteractionPrompt.InteractionPrompt
        {
            get
            {
                if (!IsSpawned) return null;
                if (!PlayerGhost.LocalIsGhost) return Loc.T(_promptDismantle);
                return Loc.T(IsCharged ? _promptRevive : _promptSpentGhost);
            }
        }

        // ─── Server: hold bookkeeping ────────────────────────────────────────

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void HoldStartedRpc(RpcParams rpcParams = default) =>
            _holdStartedAt[rpcParams.Receive.SenderClientId] = GameClock.ServerNow(NetworkManager);

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void HoldCanceledRpc(RpcParams rpcParams = default) =>
            _holdStartedAt.Remove(rpcParams.Receive.SenderClientId);

        private bool Server_TakeHold(ulong sender, float required)
        {
            bool held = _holdStartedAt.TryGetValue(sender, out double startedAt);
            _holdStartedAt.Remove(sender);
            return held && GameClock.ServerNow(NetworkManager) - startedAt >= required - _holdTimeTolerance;
        }

        // ─── Server: revive ──────────────────────────────────────────────────

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestReviveRpc(RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            bool held = Server_TakeHold(sender, _reviveHoldSeconds);
            if (!IsSpawned) return;
            if (!held)
            {
                Debug.LogWarning($"[{nameof(CoffinMount)}] Revive by client {sender} refused: hold too short or never started.", this);
                return;
            }
            if (!Server_TryGetPlayer(sender, out PlayerComponentsContainer player)) return;
            PlayerGhost ghost = player.Ghost;
            if (ghost == null || !ghost.IsGhost || !player.Health.IsDead)
            {
                Debug.LogWarning($"[{nameof(CoffinMount)}] Revive by client {sender} refused: not a ghost.", this);
                return;
            }
            if (!IsCharged || !Server_IsWithinReach(player)) return;
            StationDirector stations = ResolveStations();
            if (stations == null)
            {
                Debug.LogError($"[{nameof(CoffinMount)}] Revive refused: no StationDirector to stamp the charge with.", this);
                return;
            }

            _usedAtStation.Value = stations.StationIndex;
            // The spot first, then the revive: the owner places the body at whichever lands second.
            ReviveHereRpc(RpcTarget.Single(sender, RpcTargetUse.Temp));
            player.Health.Server_ReviveWounded(_reviveLook);
            Debug.Log($"[{nameof(CoffinMount)}] Client {sender} revived from the coffin (station {stations.StationIndex}).", this);
        }

        [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
        private void ReviveHereRpc(RpcParams rpcParams = default)
        {
            PlayerComponentsContainer me = Owner_LocalPlayer();
            if (me == null || me.VoidExposure == null)
            {
                Debug.LogError($"[{nameof(CoffinMount)}] Revive spot arrived but the local player is missing.", this);
                return;
            }
            me.VoidExposure.Owner_SetReviveSpot(this);
        }

        // ─── IReviveSpot (owner) ─────────────────────────────────────────────

        bool IReviveSpot.Owner_TryGetSpot(PlayerComponentsContainer player, out Vector3 feet, out Vector3 lookAt)
        {
            feet = lookAt = default;
            if (this == null || !IsSpawned) return false;
            Physics.SyncTransforms();
            CharacterController cc = player.CharacterController;
            float radius = cc != null ? cc.radius : 0.3f;
            float height = cc != null ? cc.height : 1.8f;

            // Coffins in a corner or packed side by side: an exit counts only with the same floor as the coffin under it
            // (not a crate top, not the ground under the porch), room for the whole body, and a clear line from the
            // coffin (never the far side of a wall or of the next coffin).
            Vector3 up = transform.up;
            Vector3 from = _body.bounds.center;
            foreach (Transform exit in _exitPoints)
            {
                if (exit == null) continue;
                if (!TryFloorUnder(exit.position, out Vector3 floor)) continue;
                if (Mathf.Abs(Vector3.Dot(floor - transform.position, up)) > MaxExitStep) continue;
                if (IsBlocked(floor, radius, height, player)) continue;
                if (!IsLineClear(from, floor + up * 1f, player)) continue;
                feet = floor;
                lookAt = floor + exit.forward * 3f + up * 1.5f;
                return true;
            }

            // Boxed in on every side: the caller falls back to the crew cage muster point.
            Debug.LogWarning($"[{nameof(CoffinMount)}] Every exit of the coffin is blocked; reviving at the crew cage.", this);
            return false;
        }

        /// <summary>How far the exit floor may sit above or below the coffin's own support, meters.</summary>
        private const float MaxExitStep = 0.3f;

        private readonly RaycastHit[] _lineHits = new RaycastHit[8];

        private bool IsLineClear(Vector3 from, Vector3 to, PlayerComponentsContainer self)
        {
            Vector3 delta = to - from;
            int n = Physics.RaycastNonAlloc(from, delta.normalized, _lineHits, delta.magnitude, _exitBlockers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                Collider c = _lineHits[i].collider;
                if (c == null || c.transform.IsChildOf(transform) || PlayerComponentsContainer.Of(c) == self) continue;
                if (IsSmallLooseItem(c)) continue;
                return false;
            }
            return true;
        }

        private static bool IsSmallLooseItem(Collider c)
        {
            HeldItemBase item = c.GetComponentInParent<HeldItemBase>();
            return item != null && item.Size != ItemSize.Big;
        }

        void IReviveSpot.Owner_OnPlaced(PlayerComponentsContainer player)
        {
            if (_riseView != null) _riseView.Owner_Play(player, this);
        }

        private bool TryFloorUnder(Vector3 point, out Vector3 floor)
        {
            floor = point;
            if (!Physics.Raycast(point + transform.up * 0.8f, -transform.up, out RaycastHit hit, 1.6f, _exitBlockers, QueryTriggerInteraction.Ignore))
                return false;
            if (hit.collider.transform.IsChildOf(transform)) return false; // standing on our own lid
            floor = hit.point;
            return true;
        }

        private readonly Collider[] _overlaps = new Collider[8];

        private bool IsBlocked(Vector3 feet, float radius, float height, PlayerComponentsContainer self)
        {
            Vector3 up = transform.up;
            Vector3 bottom = feet + up * (radius + 0.08f);
            Vector3 top = feet + up * Mathf.Max(radius + 0.08f, height - radius);
            int n = Physics.OverlapCapsuleNonAlloc(bottom, top, radius, _overlaps, _exitBlockers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                Collider c = _overlaps[i];
                if (c == null || PlayerComponentsContainer.Of(c) == self) continue;
                if (IsSmallLooseItem(c)) continue; // get pushed; Big ones (corpses, coal sacks) would be stood on
                return true;
            }
            return false;
        }

        // ─── Server: dismantle ───────────────────────────────────────────────

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestDismantleRpc(RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            bool held = Server_TakeHold(sender, _dismantleHoldSeconds);
            if (!IsSpawned) return;
            if (!held)
            {
                Debug.LogWarning($"[{nameof(CoffinMount)}] Dismantle by client {sender} refused: hold too short or never started.", this);
                return;
            }
            if (!Server_TryGetPlayer(sender, out PlayerComponentsContainer player) || player.Health.IsDead || !Server_IsWithinReach(player)) return;

            NetworkObject item = Instantiate(_itemPrefab, transform.position + transform.up * 1.2f, transform.rotation);
            if (item.TryGetComponent(out CoffinItem coffinItem)) coffinItem.Server_SetUsedAtStation(_usedAtStation.Value);
            item.Spawn(destroyWithScene: true);

            if (item.TryGetComponent(out HeldItemBase heldItem))
            {
                heldItem.Server_ReleaseAsFreshSpawn(Vector3.zero, Vector3.zero);
                player.HeldItems.Server_GiveToHand(heldItem);
            }
            else
            {
                Debug.LogError($"[{nameof(CoffinMount)}] {_itemPrefab.name} has no {nameof(HeldItemBase)}; it stays on the floor.", this);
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
            return (_body.ClosestPoint(p) - p).sqrMagnitude <= _maxUseDistance * _maxUseDistance;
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

        private PlayerComponentsContainer Owner_LocalPlayer()
        {
            foreach (PlayerComponentsContainer candidate in _registry.Value.GetAll<PlayerComponentsContainer>())
                if (candidate != null && candidate.IsSpawned && candidate.IsOwner) return candidate;
            return null;
        }

        private void PlaySfx(SFXType sfx, Vector3 at)
        {
            if (sfx != SFXType.None && ServiceLocator.TryResolve(out IAudioWriteService audio)) audio.PlaySFX(sfx, at, _volume);
        }
    }
}
