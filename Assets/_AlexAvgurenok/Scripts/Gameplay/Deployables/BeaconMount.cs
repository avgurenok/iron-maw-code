using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Installed Carrier beacon (BeaconItem places it, on a train car or the ground). The lamp is a PoiBeacon child
    /// (its bought BeaconPalette color, slow flame flicker, long range, thin occlusion ray): always lit, no fuel or power
    /// needed, so the crew can find the Carrier from afar. The lamp glass and the point light follow the signal's flicker.
    /// Any number can stand. Living players: E hold = dismantle back into the item (color kept).
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    public class BeaconMount : NetworkBehaviour, IDeployedMount, IInteractable, IHoldInteractable, IInteractionPrompt, IRuntimable
    {
        [SerializeField, RequiredValue] private Collider _body;
        [SerializeField, RequiredValue] private NetworkObject _itemPrefab;
        [SerializeField, RequiredValue, Tooltip("The lamp signal (glow drawn by BeaconGlowFeature).")]
        private PoiBeacon _beacon;
        [SerializeField, Tooltip("Small point light at the lamp; tinted and flickered with the signal.")]
        private Light _lampLight;
        [SerializeField, Min(0f), Tooltip("Lamp glass (unlit) brightness at full flame.")]
        private float _lampEmission = 1f;
        [SerializeField, Range(0f, 1f), Tooltip("Glass brightness at the flame's lowest sag (the glow and the light follow the flame fully).")]
        private float _glassFloor = 0.6f;
        [SerializeField, Min(0.2f)] private float _dismantleHoldSeconds = 1.6f;
        [SerializeField, Min(0.5f)] private float _maxUseDistance = 2.5f;
        [SerializeField, Range(0f, 1f), Tooltip("Server-side slack on the hold time (network latency).")]
        private float _holdTimeTolerance = 0.3f;
        [SerializeField] private Renderer[] _outlineRenderers;
        [SerializeField] private SFXType _installedSfx = SFXType.ScrewdriverInstall0;
        [SerializeField] private SFXType _dismantledSfx = SFXType.LargeMetalItemPickingUp0;
        [SerializeField, Range(0f, 1f)] private float _volume = 0.9f;
        [SerializeField] private string _promptDismantle = "HOLD E  DISMANTLE";

        private readonly NetworkVariable<MountPlacement> _placement = new(
            default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<byte> _color = new(
            BeaconPalette.Default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<double> _installedAt = new(
            0d, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Dictionary<ulong, double> _holdStartedAt = new();

        private MountPlacement? _pendingPlacement;
        private byte _pendingColor = BeaconPalette.Default;
        private MaterialPropertyBlock _block;
        private Color _lampColor;
        private float _lightIntensity;
        private bool _placementApplied;
        private bool _registered;

        /// <summary>Server, before Spawn. Written into the variable in OnNetworkSpawn (lands in the spawn payload).</summary>
        public void Server_SetPlacement(MountPlacement placement) => _pendingPlacement = placement;

        /// <summary>The lamp's point light (prefab values are the reference for the shop display light).</summary>
        public Light LampLight => _lampLight;

        /// <summary>Server, before Spawn: the lamp color carried by the item.</summary>
        public void Server_SetColor(byte index) => _pendingColor = index;

        // ─── Lifecycle ───────────────────────────────────────────────────────

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            NetworkObject.AutoObjectParentSync = false;
            if (IsServer)
            {
                if (_pendingPlacement.HasValue) _placement.Value = _pendingPlacement.Value;
                _pendingPlacement = null;
                _color.Value = _pendingColor;
                _installedAt.Value = GameClock.ServerNow(NetworkManager);
            }
            _placement.OnValueChanged += OnPlacementChanged;
            _color.OnValueChanged += OnColorChanged;
            ApplyPlacement();
            ApplyColor();
            _beacon.SetOnline(true);
            _registry.Value.Register(this);
            _registered = true;
            if (GameClock.ServerNow(NetworkManager) - _installedAt.Value < 1.5d) PlaySfx(_installedSfx, transform.position);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _placement.OnValueChanged -= OnPlacementChanged;
            _color.OnValueChanged -= OnColorChanged;
            _holdStartedAt.Clear();
            if (_registered && ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            _registered = false;
        }

        private void OnPlacementChanged(MountPlacement _, MountPlacement __) => ApplyPlacement();

        private void OnColorChanged(byte _, byte __) => ApplyColor();

        private void ApplyColor()
        {
            _lampColor = BeaconPalette.Get(_color.Value);
            _beacon.SetSignalColor(BeaconPalette.Vivid(_lampColor));
            if (_lampLight != null)
            {
                if (_lightIntensity <= 0f) _lightIntensity = _lampLight.intensity;
                _lampLight.color = _lampColor;
            }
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
            ApplyFlicker();
        }

        /// <summary>Glass and light breathe with the signal's flame (deterministic, so every client agrees).</summary>
        private void ApplyFlicker()
        {
            float flame = _beacon.EvaluateBlink();
            _block ??= new MaterialPropertyBlock();
            BeaconPalette.ApplyToLamp(_outlineRenderers, _lampColor, _lampEmission * Mathf.Lerp(_glassFloor, 1f, flame), _block);
            if (_lampLight != null) _lampLight.intensity = _lightIntensity * flame;
        }

        // ─── IInteractable / IHoldInteractable ───────────────────────────────

        // Above loose items (0), below doors (5), like the other mounts.
        public int Priority => 3;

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
                Debug.LogWarning($"[{nameof(BeaconMount)}] Dismantle by client {sender} refused: hold too short or never started.", this);
                return;
            }
            if (!Server_TryGetPlayer(sender, out PlayerComponentsContainer player) || player.Health.IsDead || !Server_IsWithinReach(player)) return;

            NetworkObject item = Instantiate(_itemPrefab, transform.position + transform.up * 1.2f, transform.rotation);
            if (item.TryGetComponent(out BeaconItem beaconItem)) beaconItem.Server_SetColor(_color.Value);
            item.Spawn(destroyWithScene: true);
            if (item.TryGetComponent(out HeldItemBase heldItem))
            {
                heldItem.Server_ReleaseAsFreshSpawn(Vector3.zero, Vector3.zero);
                player.HeldItems.Server_GiveToHand(heldItem);
            }
            else
            {
                Debug.LogError($"[{nameof(BeaconMount)}] {_itemPrefab.name} has no {nameof(HeldItemBase)}; it stays on the floor.", this);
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

        private void PlaySfx(SFXType sfx, Vector3 at)
        {
            if (sfx != SFXType.None && ServiceLocator.TryResolve(out IAudioWriteService audio)) audio.PlaySFX(sfx, at, _volume);
        }
    }
}
