using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// A Big item carried in both hands and installed as a mount (harpoon launcher, coffin).
    /// In hand, a local hologram shows where it would stand (green: valid, red: not, MountPlacementRules); holding LMB
    /// fills the crosshair ring, then the install request goes to the server with the pose in the car's local space
    /// (the train moves a lot in one round trip). The server re-checks holder, hold time, reach and the whole placement
    /// itself, spawns the mount (an <see cref="IDeployedMount"/>) and tells the owner, who consumes this item from the hand.
    /// G drops it at any time, including mid-hold.
    /// </summary>
    public abstract class DeployableItem : HeldItemBase
    {
        // Outlined from afar: tools, hats, harpoon, adrenalin and coal only; Remnants must be searched for.
        protected override bool IsWorldMarkable => true;

        [Header("Deployable")]
        [SerializeField, RequiredValue] private NetworkObject _mountPrefab;
        [SerializeField] private MountPlacementRules _placement = new();
        [SerializeField, Min(0.2f)] private float _installHoldSeconds = 1.4f;
        [Tooltip("Server: the measured hold may fall short of the required one by this much (RPC jitter), seconds.")]
        [SerializeField, Range(0f, 1f)] private float _holdTimeTolerance = 0.3f;
        [Tooltip("Owner: give up waiting for the server's answer after this long, seconds.")]
        [SerializeField, Min(0.5f)] private float _serverReplyTimeout = 3f;

        [Header("Carry")]
        [Tooltip("In-hand rotation, degrees (CameraRoot space). The root is the cannon pivot; the column hangs below.")]
        [SerializeField] private Vector3 _carryEuler = new(6f, -8f, 0f);
        [Tooltip("Sway/bob scale in hand: a mount is too heavy to bob like a flashlight.")]
        [SerializeField, Range(0f, 1f)] private float _carrySwayScale = 0.45f;

        [Header("Hologram")]
        [SerializeField, RequiredValue] private Material _hologramMaterial;
        [SerializeField] private Color _validColor = new(0.35f, 1f, 0.45f, 0.4f);
        [SerializeField] private Color _invalidColor = new(1f, 0.25f, 0.2f, 0.4f);
        [SerializeField, Min(0f)] private float _hologramPulseHz = 0.8f;

        [Header("Audio")]
        [Tooltip("Local: LMB hold starts (bracing the item). The installed mount plays its own install sound for everyone.")]
        [SerializeField] private SFXType _installHoldSfx = SFXType.None;
        [SerializeField, Range(0f, 1f)] private float _installHoldVolume = 0.8f;

        [Header("Prompts")]
        [SerializeField] private string _noFootingNotice = "NO FOOTING FOR THE LAUNCHER HERE.";
        [SerializeField] private string _refusedNotice = "THE LAUNCHER DID NOT TAKE HOLD.";


        /// <summary>The installed half's prefab (e.g. to mirror its lamp on a shop display).</summary>
        protected NetworkObject MountPrefab => _mountPrefab;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private PlacementHologram _hologram;
        private MountPlacementCandidate _candidate;
        private bool _holding;
        private float _holdElapsed;
        private bool _awaitingServer;
        private float _awaitDeadline;

        // Server-only: when the current holder started holding LMB, in server time. Negative: no hold.
        private double _serverHoldStartedAt = -1d;

        private const float LeftoverDespawnSeconds = 3f;

        protected override void ModifyHoldPose(ref Vector3 localPosition, ref Quaternion localRotation, ref float swayScale)
        {
            localRotation = Quaternion.Euler(_carryEuler);
            swayScale *= _carrySwayScale;
        }

        // ─── Owner: preview and hold ─────────────────────────────────────────

        protected override void OnEquip()
        {
            _placement.EnsureLayerDefaults();
            if (IsOwner && _hologram == null && _mountPrefab != null && _hologramMaterial != null)
                _hologram = PlacementHologram.Create(_mountPrefab.transform, _hologramMaterial, _validColor, _invalidColor, _hologramPulseHz);
        }

        protected override void OnUnequip()
        {
            CancelHold();
            _awaitingServer = false;
            SetLockedForUse(false);
            DestroyHologram();
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            if (_holding) ShowRing(-1f);
            _holding = false;
            DestroyHologram();
        }

        private void Update()
        {
            if (!IsSpawned || !IsOwner || !IsUsableNow || _hologram == null) return;
            PlayerComponentsContainer me = PlayerComponentsContainer.Of(this);
            if (me == null) return;

            if (_awaitingServer)
            {
                _hologram.Hide();
                if (Time.time > _awaitDeadline) EndAwait(refused: true);
                return;
            }

            Transform eye = me.HeldItems.CameraTransform;
            _candidate = _placement.Aim(eye.position, eye.forward, me.Root.forward, me.Root);
            if (_candidate.HasSurface) _hologram.Show(_candidate.Position, _candidate.Rotation, _candidate.IsValid);
            else _hologram.Hide();

            if (!_holding) return;
            if (!_candidate.IsValid)
            {
                CancelHold();
                return;
            }

            _holdElapsed += Time.deltaTime;
            if (_holdElapsed < _installHoldSeconds)
            {
                ShowRing(_holdElapsed / _installHoldSeconds);
                return;
            }

            CompleteHold();
        }

        protected override string UseHint => "HOLD LMB  INSTALL";

        /// <summary>LMB down: start the install hold on a valid spot, or refuse with a twitch and a notice.</summary>
        protected override void OnUseInternal()
        {
            SuppressUseSoundOnce();
            if (_awaitingServer || _holding) return;
            if (!_candidate.IsValid)
            {
                NudgeRefused();
                PlayRefusedSound();
                ShowNotice(_noFootingNotice);
                return;
            }

            _holding = true;
            _holdElapsed = 0f;
            ShowRing(0f);
            if (_installHoldSfx != SFXType.None && ServiceLocator.TryResolve(out IAudioWriteService audio))
                audio.PlaySFX(_installHoldSfx, _candidate.Position, _installHoldVolume);
            InstallHoldStartedRpc();
        }

        public override void OnUseReleased() => CancelHold();

        private void CancelHold()
        {
            if (!_holding) return;
            _holding = false;
            ShowRing(-1f);
        }

        private void CompleteHold()
        {
            _holding = false;
            ShowRing(-1f);

            MountPlacement placement = ToPlacement(_candidate);
            _awaitingServer = true;
            _awaitDeadline = Time.time + _serverReplyTimeout;
            SetLockedForUse(true); // no drop/switch while the server decides
            RequestInstallRpc(placement);
        }

        /// <summary>Car-local pose on a train (the car moves a lot in one round trip), world pose elsewhere.</summary>
        private static MountPlacement ToPlacement(in MountPlacementCandidate candidate)
        {
            if (candidate.Anchor == null)
                return new MountPlacement
                {
                    AnchorId = TrainAnchorRegistry.NoAnchor,
                    Position = WorldOrigin.ToShared(candidate.Position),
                    Yaw = candidate.Rotation.eulerAngles.y,
                };

            Transform anchor = candidate.Anchor.transform;
            return new MountPlacement
            {
                AnchorId = candidate.Anchor.AnchorId,
                Position = anchor.InverseTransformPoint(candidate.Position),
                Yaw = (Quaternion.Inverse(anchor.rotation) * candidate.Rotation).eulerAngles.y,
            };
        }

        [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
        private void InstallResultRpc(bool accepted)
        {
            if (!_awaitingServer) return;
            EndAwait(refused: !accepted);
            if (!accepted) return;

            PlayerComponentsContainer me = PlayerComponentsContainer.Of(this);
            if (me != null && me.HeldItems.HandItem == this) me.HeldItems.ConsumeHandItem();
        }

        private void EndAwait(bool refused)
        {
            _awaitingServer = false;
            SetLockedForUse(false);
            if (!refused) return;
            NudgeRefused();
            PlayRefusedSound();
            ShowNotice(_refusedNotice);
        }

        // ─── Server ──────────────────────────────────────────────────────────

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void InstallHoldStartedRpc() => _serverHoldStartedAt = GameClock.ServerNow(NetworkManager);

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void RequestInstallRpc(MountPlacement placement, RpcParams rpcParams = default)
        {
            bool accepted = Server_TryInstall(placement, rpcParams.Receive.SenderClientId, out string reason);
            _serverHoldStartedAt = -1d;
            if (!accepted) Debug.LogWarning($"[{nameof(DeployableItem)}] Install by client {rpcParams.Receive.SenderClientId} refused: {reason}.", this);
            InstallResultRpc(accepted);
        }

        private bool Server_TryInstall(MountPlacement placement, ulong sender, out string reason)
        {
            reason = null;
            if (sender != OwnerClientId) { reason = "sender is not the owner"; return false; }
            if (Server_IsConsumed || !IsHeld.Value || CurrentSlot.Value != HeldSlot.InHand) { reason = "item not in hand"; return false; }
            if (!Server_TryGetHolder(out PlayerComponentsContainer holder)) { reason = "holder missing or dead"; return false; }

            double now = GameClock.ServerNow(NetworkManager);
            if (_serverHoldStartedAt < 0d || now - _serverHoldStartedAt < _installHoldSeconds - _holdTimeTolerance)
            {
                reason = "hold too short or never started";
                return false;
            }

            if (!Server_ResolvePose(placement, out Vector3 position, out Quaternion rotation)) { reason = $"anchor {placement.AnchorId} unknown"; return false; }
            // Just after a rebase the holder may still render its pre-shift pose here (owner NT teleport in flight).
            if (!WorldOrigin.RecentlyShifted && (holder.Root.position - position).sqrMagnitude > _placement.ServerReach * _placement.ServerReach) { reason = "out of reach"; return false; }

            _placement.EnsureLayerDefaults();
            if (!_placement.Validate(position, rotation, holder.Root, out TrainCarAnchor anchor)) { reason = "placement blocked"; return false; }
            byte serverAnchorId = anchor != null ? anchor.AnchorId : TrainAnchorRegistry.NoAnchor;
            if (serverAnchorId != placement.AnchorId) { reason = $"carrier mismatch (client {placement.AnchorId}, server {serverAnchorId})"; return false; }

            Server_MarkConsumed();
            NetworkObject mount = Instantiate(_mountPrefab, position, rotation);
            if (!mount.TryGetComponent(out IDeployedMount mountLogic))
            {
                Destroy(mount.gameObject);
                reason = $"{_mountPrefab.name} has no {nameof(IDeployedMount)}";
                Debug.LogError($"[{nameof(DeployableItem)}] {reason}.", this);
                return false;
            }
            mountLogic.Server_SetPlacement(placement);
            Server_ConfigureMount(mount);
            mount.Spawn(destroyWithScene: true);

            Server_DespawnLeftoverAsync().Forget();
            return true;
        }

        /// <summary>Server, after the placement and before Spawn: hand item state over to the mount (coffin charge).</summary>
        protected virtual void Server_ConfigureMount(NetworkObject mount) { }

        private bool Server_ResolvePose(in MountPlacement placement, out Vector3 position, out Quaternion rotation)
        {
            position = placement.WorldPosition;
            rotation = Quaternion.Euler(0f, placement.Yaw, 0f);
            if (!placement.IsOnTrain) return true;

            if (!_registry.Value.TryGetFirst(out TrainAnchorRegistry anchors) || anchors == null) return false;
            Transform anchor = anchors.Resolve(placement.AnchorId);
            if (anchor == null) return false;
            position = anchor.TransformPoint(placement.Position);
            rotation = anchor.rotation * rotation;
            return true;
        }

        /// <summary>The owner consumes the item on the accept; if it never does (left, lost the reply), the server does.</summary>
        private async UniTaskVoid Server_DespawnLeftoverAsync()
        {
            bool canceled = await UniTask.Delay(TimeSpan.FromSeconds(LeftoverDespawnSeconds),
                cancellationToken: this.GetCancellationTokenOnDestroy()).SuppressCancellationThrow();
            if (canceled || this == null || !IsSpawned) return;
            Server_RemoveFromWorld();
        }

        private bool Server_TryGetHolder(out PlayerComponentsContainer holder)
        {
            holder = null;
            foreach (PlayerComponentsContainer player in _registry.Value.GetAll<PlayerComponentsContainer>())
            {
                if (player == null || !player.IsSpawned || player.OwnerClientId != OwnerClientId) continue;
                holder = player;
                return !player.Health.IsDead;
            }
            return false;
        }

        // ─── Helpers ─────────────────────────────────────────────────────────

        private void ShowRing(float progress01)
        {
            PlayerComponentsContainer me = PlayerComponentsContainer.Of(this);
            if (me != null) me.Interactor.ShowExternalHoldProgress(progress01);
        }

        private void ShowNotice(string text)
        {
            if (_registry.Value.TryGetFirst(out ContributorNotice notice)) notice.Show(Loc.T(text));
        }

        private void DestroyHologram()
        {
            if (_hologram == null) return;
            Destroy(_hologram.gameObject);
            _hologram = null;
        }
    }
}
