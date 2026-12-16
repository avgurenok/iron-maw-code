using Cysharp.Threading.Tasks;
using System.Threading;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Observers: a pocketed item is parented to the matching pocket anchor on the wearer's body, which steps with the
    /// retro clock (PlayerBodyAnimator bone anchors). The streamed owner pose is not used: the owner's anchors glide
    /// between ticks, so following it showed other players' pockets smooth instead of stepped.
    /// </summary>
    public abstract partial class HeldItemBase
    {
        /// <summary>Which pocket the item sits in while CurrentSlot == InPocket. Owner-written before the slot.</summary>
        public NetworkVariable<PocketSide> PocketSideNet { get; } = new(
            PocketSide.Right,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner
        );

        [Tooltip("Observers: seconds to blend from the item's pose to the wearer's pocket when it lands there.")]
        [SerializeField] private float _observedPocketBlendTime = 0.12f;

        private Transform _observedPocketAnchor;
        private CancellationTokenSource _observedPocketCts;
        private float _observedPocketBlend; // 0..1, 1 = exactly on the pocket pose

        private void InitializeObservedPocketState()
        {
            // After InitializeEarMountState: on EarMounted → InPocket the ear handler must release first.
            CurrentSlot.OnValueChanged += OnSlotChangedForObservedPocket;
            PocketSideNet.OnValueChanged += OnPocketSideChangedForObservedPocket;
            RefreshObservedPocket();
        }

        private void ShutdownObservedPocketState()
        {
            CurrentSlot.OnValueChanged -= OnSlotChangedForObservedPocket;
            PocketSideNet.OnValueChanged -= OnPocketSideChangedForObservedPocket;
            ReleaseObservedPocket();
        }

        private void OnSlotChangedForObservedPocket(HeldSlot _, HeldSlot __) => RefreshObservedPocket();
        private void OnPocketSideChangedForObservedPocket(PocketSide _, PocketSide __) => RefreshObservedPocket();

        private void RefreshObservedPocket()
        {
            ReleaseObservedPocket();
            if (IsOwner || CurrentSlot.Value != HeldSlot.InPocket) return;

            _observedPocketCts = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
            AttachToWearerPocketAsync(PocketSideNet.Value, _observedPocketCts.Token).Forget();
        }

        private async UniTaskVoid AttachToWearerPocketAsync(PocketSide side, CancellationToken token)
        {
            Transform anchor = null;
            bool canceled = await UniTask
                .WaitUntil(() => TryResolveWearerPocket(side, out anchor), cancellationToken: token)
                .SuppressCancellationThrow();
            if (canceled) return; // slot changed again, or despawned waiting for the wearer

            EnterInertHoldState();
            PrepareRigidbodyForHold();
            TrainSync?.NotifyWorn(true); // stop the streamed pose from fighting the parenting
            transform.SetParent(anchor, worldPositionStays: true);
            _observedPocketAnchor = anchor;
            _observedPocketBlend = 0f;
        }

        private bool TryResolveWearerPocket(PocketSide side, out Transform anchor)
        {
            anchor = null;
            NetworkManager manager = NetworkManager;
            if (manager == null || manager.SpawnManager == null) return false;

            // Not GetPlayerNetworkObject: it is server-only for other players' objects (see EarMount).
            var players = manager.SpawnManager.GetPlayerNetworkObjects(OwnerClientId);
            NetworkObject player = players != null && players.Count > 0 ? players[0] : null;
            if (player == null) return false;

            HeldItemController controller = player.GetComponentInChildren<HeldItemController>();
            anchor = controller != null ? controller.PocketAnchorFor(side) : null;
            return anchor != null;
        }

        private void ReleaseObservedPocket()
        {
            _observedPocketCts?.Cancel();
            _observedPocketCts?.Dispose();
            _observedPocketCts = null;

            if (_observedPocketAnchor == null) return;
            if (transform.parent == _observedPocketAnchor) transform.SetParent(null, worldPositionStays: true);
            _observedPocketAnchor = null;

            // Ear mount and hat keep the stream off themselves; their handlers may already have run.
            HeldSlot slot = CurrentSlot.Value;
            TrainSync?.NotifyWorn(slot == HeldSlot.EarMounted || slot == HeldSlot.Worn);
        }

        /// <summary>Observer LateUpdate: blends onto the pocket pose, then just rides the stepped anchor. True if it ran.</summary>
        private bool TickObservedPocket()
        {
            if (_observedPocketAnchor == null) return false;
            if (transform.parent != _observedPocketAnchor) // someone else re-parented it (ear, hat, drop)
            {
                _observedPocketAnchor = null;
                return false;
            }

            Quaternion targetRot = Quaternion.Euler(_pocketLocalEulerAngles);
            if (_observedPocketBlend >= 1f)
            {
                transform.SetLocalPositionAndRotation(_pocketLocalPosition, targetRot);
                return true;
            }

            _observedPocketBlend = _observedPocketBlendTime > 0f
                ? Mathf.Min(1f, _observedPocketBlend + Time.deltaTime / _observedPocketBlendTime)
                : 1f;
            float t = 1f - Mathf.Exp(-6f * _observedPocketBlend);
            if (_observedPocketBlend >= 1f) t = 1f;
            transform.SetLocalPositionAndRotation(
                Vector3.Lerp(transform.localPosition, _pocketLocalPosition, t),
                Quaternion.Slerp(transform.localRotation, targetRot, t));
            return true;
        }
    }
}
