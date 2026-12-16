using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The head slot. One per player, on the player prefab root. Owns the head anchor, the
    /// "exactly one hat" invariant, and the ToggleWearHat input routing. The actual wearing
    /// logic lives in Hat — this class only decides WHICH hat and WHEN. 🎩
    ///
    /// ─── Input model: one key, three outcomes, checked strictly in this order ──────
    ///   1. Already wearing something → take it off, back into the inventory (or the floor).
    ///   2. Hat in HAND               → put that one on.
    ///   3. Aiming at a loose hat     → put that one on straight off the ground.
    /// Deterministic, and E is left completely alone — Interact keeps meaning "pick up",
    /// so a hat lying next to a ladder can never make the ladder ambiguous.
    ///
    /// Case 3 reads InteractionPredictor's CURRENT target rather than running its own cast,
    /// so it can only ever act on the thing the outline is already showing the player. 🎯
    ///
    /// Ordering rule: wearing MUST empty the slot first (ReleaseFromSlots) and only then write
    /// the wear state, otherwise two systems claim one item. See Hat's class doc.
    /// </summary>
    [RequireComponent(typeof(HeldItemController))]
    public class PlayerHatWearer : NetworkBehaviour
    {
        [Header("References")]
        [Tooltip("Where the hat attaches (HatAnchor). PlayerBodyAnimator reparents it to the head bone on all clients in Awake.")]
        [SerializeField, RequiredValue] private Transform _headAnchor;

        public Transform HeadAnchor => _headAnchor;

        /// <summary>
        /// The hat currently on this head — tracked on EVERY client, written by Hat through
        /// NotifyHatAttached/NotifyHatDetached. Read by the server to reject a second hat.
        /// </summary>
        public Hat WornHat { get; private set; }

        /// <summary>The worn hat's bonus, or no effect bareheaded. Valid on every machine.</summary>
        public HatPerks Perks => WornHat != null ? WornHat.Perks : HatPerks.None;

        private const int SlotOrder = 3; // hand, right pocket, left pocket
        private const float OwnershipWaitSeconds = 2f;
        private const float HintSeconds = 12f;
        private const string TakeOffHint = "H  TAKE OFF HAT";
        private static readonly Color HintInk = new(0.78f, 0.76f, 0.7f);

        private HeldItemController _heldItems;
        private IInteractionPredictor _predictor;
        private Hat _lastTakenOff;

        private IInputReadService Input => _input.Value;
        private readonly Lazy<IInputReadService> _input =
            new(() => ServiceLocator.Resolve<IInputReadService>());
        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        // Only the local player's predictor is ever registered, so TryGetFirst is exact.
        // Resolved lazily because InteractionPredictor registers in its own OnNetworkSpawn.
        private IInteractionPredictor Predictor
        {
            get
            {
                if (_predictor == null) _runtimeRegistry.Value.TryGetFirst(out _predictor);
                return _predictor;
            }
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            if (!IsOwner || !IsLocalPlayer) return;

            _heldItems = PlayerComponentsContainer.Of(this).HeldItems;
            if (_heldItems == null)
                Debug.LogError($"[{nameof(PlayerHatWearer)}] HeldItemController not found; a removed hat will have nowhere to go.", this);

            Input.OnPlayerToggleWearHat += Owner_HandleToggleWearHat;
        }

        public override void OnNetworkDespawn()
        {
            if (IsOwner && IsLocalPlayer)
                Input.OnPlayerToggleWearHat -= Owner_HandleToggleWearHat;

            ReleaseWornHatOnDespawn();
            base.OnNetworkDespawn();
        }

        /// <summary>
        /// 🛟 The hat is a Unity child of this player — leaving it attached while we vanish
        /// destroys a still-spawned NetworkObject. Unparent on every client; the server
        /// additionally resets the networked state, since the old owner is already gone.
        /// </summary>
        private void ReleaseWornHatOnDespawn()
        {
            if (WornHat == null) return;

            Hat hat = WornHat;
            WornHat = null;

            hat.transform.SetParent(null, worldPositionStays: true);
            if (IsServer) hat.Server_ForceRelease();
        }

        private void Owner_HandleToggleWearHat()
        {
            if (!IsSpawned || !IsOwner || !IsLocalPlayer || PlayerGhost.LocalIsGhost) return; // a ghost has no head to dress

            if (WornHat != null)
            {
                Owner_TakeOffCurrentHat();
                return;
            }

            if (TryPickSlottedHat(out Hat slotted))
            {
                Owner_WearFromHand(slotted);
                return;
            }

            if (TryGetAimedHat(out Hat groundHat))
                groundHat.RequestWearFromWorldRpc(NetworkObject);
        }

        /// <summary>
        /// Hat in hand first, then right pocket, then left. The hat taken off last is skipped while
        /// another one is available, so repeated presses cycle through all carried hats.
        /// </summary>
        private bool TryPickSlottedHat(out Hat pick)
        {
            pick = null;
            if (_heldItems == null) return false;

            Hat fallback = null;
            for (int i = 0; i < SlotOrder; i++)
            {
                HeldItemBase item = i == 0 ? _heldItems.HandItem : _heldItems.PocketItem(i == 1 ? PocketSide.Right : PocketSide.Left);
                if (item is not Hat hat) continue;
                if (hat == _lastTakenOff) { fallback = hat; continue; }
                pick = hat;
                return true;
            }

            pick = fallback;
            return pick != null;
        }

        // ─── Shop purchase: the new hat goes straight on ──────────────────────────

        /// <summary>Server-only. Hands a freshly spawned hat to the buyer's head instead of the inventory.</summary>
        public void Server_GiveWorn(Hat hat)
        {
            if (!IsServer || hat == null) return;
            hat.Server_CommitClaim(OwnerClientId);
            hat.WakeForInteraction();
            if (hat.NetworkObject.OwnerClientId != OwnerClientId)
                hat.NetworkObject.ChangeOwnership(OwnerClientId);
            WearPurchasedRpc(hat.NetworkObject);
        }

        [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
        private void WearPurchasedRpc(NetworkObjectReference hatRef) => Owner_WearPurchased(hatRef).Forget();

        private async UniTaskVoid Owner_WearPurchased(NetworkObjectReference hatRef)
        {
            if (!IsOwner || !IsLocalPlayer || !hatRef.TryGet(out NetworkObject netObj) || !netObj.TryGetComponent(out Hat hat)) return;

            float deadline = Time.time + OwnershipWaitSeconds;
            bool canceled = await UniTask
                .WaitUntil(() => (hat != null && hat.IsSpawned && hat.IsOwner) || Time.time > deadline, cancellationToken: destroyCancellationToken)
                .SuppressCancellationThrow();
            if (canceled || hat == null || !hat.IsSpawned || !hat.IsOwner || hat.IsWorn) return;

            if (WornHat != null) Owner_TakeOffCurrentHat(); // the old hat goes back to the inventory
            hat.Owner_WearOn(this);
            if (WornHat == hat && _runtimeRegistry.Value.TryGetFirst(out HatHintCaption hint))
            {
                ContributorNotice.HideLine<ScrollHintCaption>(); // same screen spot: the newer hint replaces the older one
                hint.ShowAlarm(Loc.T(TakeOffHint), HintInk, HintSeconds);
            }
        }

        /// <summary>
        /// 🔑 Slot first, wear state second — never the other way round. If ReleaseFromSlots
        /// fails the hat is still owned by the inventory, so we must NOT write the wear state:
        /// that is precisely the two-owners-one-item bug this ordering exists to prevent.
        /// </summary>
        private void Owner_WearFromHand(Hat hat)
        {
            if (!_heldItems.ReleaseFromSlots(hat)) return;
            hat.Owner_WearOn(this);
        }

        /// <summary>
        /// Take-off routing, in the order the player expects to find it again:
        /// right pocket → left pocket → hand → floor. StoreOrDrop never refuses.
        /// </summary>
        private void Owner_TakeOffCurrentHat()
        {
            Hat hat = WornHat;
            _lastTakenOff = hat;
            hat.Owner_TakeOff();
            _heldItems?.StoreOrDrop(hat);
        }

        private bool TryGetAimedHat(out Hat hat)
        {
            hat = null;
            IInteractionPredictor predictor = Predictor;
            if (predictor == null) return false;

            hat = predictor.Current.Interactable as Hat;
            return hat != null && !hat.IsHeld.Value;
        }

        // Called by Hat on every client.

        public void NotifyHatAttached(Hat hat)
        {
            // ⚠️ Two hats on one head is a bug, not a stacking feature. The input path already
            // gates it; this only catches a race, and only the server can actually fix it.
            if (WornHat != null && WornHat != hat && IsServer) WornHat.Server_ForceRelease();
            WornHat = hat;
        }

        public void NotifyHatDetached(Hat hat)
        {
            if (WornHat != hat) return;
            WornHat = null;
        }
    }
}