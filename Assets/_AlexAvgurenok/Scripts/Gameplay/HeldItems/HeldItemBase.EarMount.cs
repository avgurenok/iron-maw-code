using Cysharp.Threading.Tasks;
using System.Threading;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Ear mount (CurrentSlot == EarMounted): the item takes a pocket but rides the head.
    /// Owner: HeldItemSlots flies it onto a camera-rigid anchor (no rotation lag), and on arrival its renderers
    /// hide; lights stay on, so the beam follows the view. Observers: parented to the wearer's ear bone anchor
    /// (PlayerBodyAnimator.EarAnchor), no smoothing. TrainRelativeSync stands down like for a worn hat.
    /// </summary>
    public abstract partial class HeldItemBase
    {
        [Header("Ear mount")]
        [Tooltip("Switch with a free pocket mounts this item by the ear instead of a regular pocket (flashlight).")]
        [SerializeField] private bool _earMountable;

        public bool IsEarMountable => _earMountable && IsPocketable;

        private bool _earMountedLocally;
        private bool _earHiddenForOwner;
        private Renderer[] _earRenderers;
        private CancellationTokenSource _earResolveCts;

        private void InitializeEarMountState()
        {
            CurrentSlot.OnValueChanged += OnSlotChangedForEarMount;
            SetEarMountedLocally(CurrentSlot.Value == HeldSlot.EarMounted);
        }

        private void ShutdownEarMountState()
        {
            CurrentSlot.OnValueChanged -= OnSlotChangedForEarMount;
            SetEarMountedLocally(false);
        }

        private void OnSlotChangedForEarMount(HeldSlot _, HeldSlot slot) => SetEarMountedLocally(slot == HeldSlot.EarMounted);

        private void SetEarMountedLocally(bool mounted)
        {
            if (_earMountedLocally == mounted) return;
            _earMountedLocally = mounted;

            CancelEarResolve();
            TrainSync?.NotifyWorn(mounted);

            if (IsOwner)
            {
                // Hiding waits for the flight to land (EquipToPocket hideForOwner); leaving shows it at once.
                if (!mounted) SetHiddenForOwner(false);
                return;
            }

            if (mounted)
            {
                _earResolveCts = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
                AttachToWearerEarAsync(_earResolveCts.Token).Forget();
            }
            else if (transform.parent != null && transform.parent.GetComponentInParent<PlayerBodyAnimator>() != null)
            {
                transform.SetParent(null, worldPositionStays: true);
            }
        }

        private async UniTaskVoid AttachToWearerEarAsync(CancellationToken token)
        {
            Transform ear = null;
            bool canceled = await UniTask
                .WaitUntil(() => TryResolveWearerEar(out ear), cancellationToken: token)
                .SuppressCancellationThrow();
            if (canceled) return; // slot changed again, or despawned waiting for the wearer

            EnterInertHoldState();
            PrepareRigidbodyForHold();
            transform.SetParent(ear, worldPositionStays: false);
            transform.localPosition = Vector3.zero;
            transform.localRotation = Quaternion.identity;
        }

        private bool TryResolveWearerEar(out Transform ear)
        {
            ear = null;
            NetworkManager manager = NetworkManager;
            if (manager == null || manager.SpawnManager == null) return false;

            // Not GetPlayerNetworkObject: it is server-only for other players' objects (null + error on clients).
            var players = manager.SpawnManager.GetPlayerNetworkObjects(OwnerClientId);
            NetworkObject player = players != null && players.Count > 0 ? players[0] : null;
            if (player == null) return false;

            PlayerBodyAnimator body = player.GetComponentInChildren<PlayerBodyAnimator>();
            if (body == null || body.EarAnchor == null) return false;

            ear = body.EarAnchor;
            return true;
        }

        private void CancelEarResolve()
        {
            _earResolveCts?.Cancel();
            _earResolveCts?.Dispose();
            _earResolveCts = null;
        }

        /// <summary>
        /// Owner-only mesh hiding (ear mount, back pocket). Renderers only: lights stay. Uses forceRenderingOff, not
        /// enabled, so scripts that toggle enabled (VoidLightMaterialSync's lens glow) can't bring a mesh back.
        /// </summary>
        private void SetHiddenForOwner(bool hidden)
        {
            if (_earHiddenForOwner == hidden) return;
            _earHiddenForOwner = hidden;

            _earRenderers ??= GetComponentsInChildren<Renderer>(includeInactive: true);
            foreach (Renderer r in _earRenderers)
                if (r != null) r.forceRenderingOff = hidden;
        }
    }
}
