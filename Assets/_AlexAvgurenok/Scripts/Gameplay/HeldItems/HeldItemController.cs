using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;
using Cysharp.Threading.Tasks;
using System.Threading;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Input and network layer for the four item slots: Hand, Left, Right and Back pockets.
    /// All physical/procedural slot logic lives in HeldItemSlots.
    ///
    /// ─── Interaction model ───────────────────────────────────────────────────────
    /// Pickup is no longer scanned for here. HeldItemBase implements IInteractable
    /// directly (Priority 0 — lowest documented tier), so InteractionPredictor picks
    /// it up in its normal SphereCast alongside ladders/doors/levers, and E calls
    /// HeldItemBase.Interact() → RequestPickup(this) on this controller. This also
    /// means items get the shared outline highlight for free, and E now requires
    /// actually looking at the item (see InteractionPredictor's crouch override for
    /// the "item buried under a ladder" edge case).
    ///
    /// ─── Slot rules ──────────────────────────────────────────────────────────────
    ///   • A Big item in hand blocks Big pickup only; Small items still go to free pockets.
    ///   • Regular (Small) pickup otherwise goes to a pocket — right pocket first,
    ///     then left, then back. Only if ALL pockets are already occupied does it fall back
    ///     to the hand, and only if the hand itself is empty. Refused if every slot
    ///     is full.
    ///   • Big item pickup ALWAYS goes to the hand directly — it never touches a
    ///     pocket. If the hand holds a Small item, that item is auto-stowed into a
    ///     free pocket (right, left, back) rather than refusing the pickup —
    ///     "where do I put this gasket" is bookkeeping, not a decision worth a refusal.
    ///     Only if ALL pockets are also full is the Big pickup refused. While a Big
    ///     item is in the hand, Switch is fully blocked (Drop is the only way out).
    ///   • Switch swaps Hand ↔ one pocket at a time — see HeldItemSlots' class doc
    ///     for the full alternation/normalization model. A Small item landing in
    ///     the hand via the pocket-full fallback does NOT touch the swap queue —
    ///     only Switch itself and single-item normalization move that pointer.
    ///
    /// ─── Refusal feedback ────────────────────────────────────────────────────────
    /// EvaluatePickup is the single source of truth for "would this pickup be refused,
    /// and why". It feeds BOTH the greyed-out outline (read every frame by
    /// HeldItemBase.IsActionBlocked → InteractionPredictor → OutlineCustomPass, before
    /// the player presses anything) and the nudge/audio reaction after a refused press.
    /// One function, so prediction and reality can never disagree. 🩶
    ///
    /// ─── Network ─────────────────────────────────────────────────────────────────
    /// Host-authoritative, but host trusts clients. Eviction decisions (what gets
    /// displaced and where) are made by the owning client; the server only arbitrates
    /// ownership of the newly picked-up NetworkObject.
    /// </summary>
    public class HeldItemController : NetworkBehaviour, IRuntimable
    {
        // ─── Inspector ────────────────────────────────────────────────────────────

        [Header("References")]
        [SerializeField] private Transform _cameraRoot;
        [SerializeField] private Transform _cameraTransform;
        [Tooltip("Belt-mounted anchor for the left pocket slot.")]
        [SerializeField, RequiredValue] private Transform _pocketAnchorLeft;
        [Tooltip("Belt-mounted anchor for the right pocket slot.")]
        [SerializeField, RequiredValue] private Transform _pocketAnchorRight;
        [Tooltip("Back slot anchor: forward points up, up points away from the back, so items stand upright along the spine.")]
        [SerializeField, RequiredValue] private Transform _pocketAnchorBack;
        [Tooltip("Belt slot anchor (behind, below Back): used only while a worn outfit piece grants the belt (OutfitPerks.ExtraBeltSlots).")]
        [SerializeField, RequiredValue] private Transform _pocketAnchorBelt;
        [Tooltip("Owner-side ear mount (flashlight): a child of the camera by the right ear, so the beam follows the view.")]
        [SerializeField, RequiredValue] private Transform _earMountAnchor;

        [Header("Starting Item")]
        [SerializeField] private HeldItemBase _startingItemPrefab;

        [Header("Drop")]
        [Tooltip("Distance in front of camera on drop (m).")]
        [SerializeField] private float _dropDistance = 1.0f;
        [Tooltip("Forward impulse on drop (m/s).")]
        [SerializeField] private float _dropImpulse = 2.5f;
        [Tooltip("Random angular impulse on drop (rad/s).")]
        [SerializeField] private float _dropAngularImpulse = 3.0f;
        [Tooltip("Ignore collision with the thrower for this many seconds after a drop.")]
        [SerializeField] private float _selfCollisionIgnoreDuration = 2f;

        [Header("Switch")]
        [Tooltip("Pause after an item switch (s), so one wheel flick does not cycle past the wanted item.")]
        [SerializeField] private float _switchCooldownSeconds = 0.2f;

        [Header("HUD (local owner)")]
        [SerializeField] private LoadoutHudStyle _loadoutHud = new();

        // ─── Private ──────────────────────────────────────────────────────────────

        private float _nextSwitchTime;
        private LoadoutIndicator _loadoutIndicator;

        /// <summary>Local owner only; PlayerController builds it with the other gauges.</summary>
        public void CreateHud(Camera camera, PlayerHatWearer hat)
        {
            if (_loadoutIndicator != null || camera == null) return;
            _loadoutIndicator = LoadoutIndicator.Create(camera, this, hat, _loadoutHud);
        }

        public void DestroyHud()
        {
            if (_loadoutIndicator != null) Destroy(_loadoutIndicator.gameObject);
            _loadoutIndicator = null;
        }

        private HeldItemSlots _slots;
        private TrainPassenger _trainPassenger;
        private PlayerOutfitSync _outfit;

        private IInputReadService Input => _input.Value;
        private readonly Lazy<IInputReadService> _input =
            new(() => ServiceLocator.Resolve<IInputReadService>());
        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private CancellationTokenSource _spawnCts;

        /// <summary>Max wait for ownership after an item is granted, see SafeEquipPickedUpItem.</summary>
        private const float OwnershipWaitSeconds = 2f;

        private TrainCarAnchor _lastKnownAnchor;
        private bool _hasLastKnownAnchor;

        private HeldItemBase _forceDropSubscribedItem;

        /// <summary>The eye: reading and aiming items work from it, not from CameraRoot.</summary>
        public Transform CameraTransform => _cameraTransform;

        private PlayerGhost _ghostCache;

        /// <summary>A ghost has one hand and no pockets; it may only read and stick paper (IGhostUsableItem).</summary>
        private bool IsGhost
        {
            get
            {
                if (_ghostCache == null) _ghostCache = PlayerComponentsContainer.Of(this).Ghost;
                return _ghostCache != null && _ghostCache.IsGhost;
            }
        }

        private bool BlocksGhostUse(HeldItemBase hand) => IsGhost && hand is not IGhostUsableItem;

        /// <summary>
        /// Owner, ghost: lets go of the hand item. throwIt = a G throw paid by the grip; otherwise it just falls (grip
        /// spent, teleport, note desk).
        /// </summary>
        public void Owner_GhostDropHand(bool throwIt)
        {
            if (!IsSpawned || !IsOwner || !IsLocalPlayer || _slots?.HandItem == null) return;
            float scale = throwIt && _ghostCache != null && _ghostCache.Owner_SpendThrow() ? _ghostCache.ThrowImpulseScale : 0f;
            _slots.DropHand(scale);
            TrackForceDropSubscription(_slots.HandItem);
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _spawnCts = new CancellationTokenSource();

            _trainPassenger = PlayerComponentsContainer.Of(this).TrainPassenger;
            _outfit = PlayerComponentsContainer.Of(this).Outfit;

            if (!IsOwner || !IsLocalPlayer) return;

            _runtimeRegistry.Value.Register(this);

            _slots = BuildSlots();
            Bind();

            if (_startingItemPrefab != null)
                SpawnStartingItemRpc();
        }

        private void Update()
        {
            if (!IsSpawned || !IsOwner || !IsLocalPlayer || _trainPassenger == null) return;

            // Polled, not an event: the outfit NV may spawn after this behaviour; Perks is cached per outfit.
            bool belt = _outfit != null && _outfit.Perks.ExtraBeltSlots > 0;
            if (_slots != null && _slots.BeltEnabled != belt)
            {
                _slots.SetBeltEnabled(belt);
                TrackForceDropSubscription(_slots.HandItem);
            }

            TrainCarAnchor current = _trainPassenger.CurrentAnchor;
            if (_hasLastKnownAnchor && current == _lastKnownAnchor) return;

            _hasLastKnownAnchor = true;
            _lastKnownAnchor = current;
            _slots?.RefreshTrainAttachment();
        }

        private HeldItemSlots BuildSlots()
        {
            var dropTuning = new HeldItemSlots.DropTuning
            {
                Distance = _dropDistance,
                Impulse = _dropImpulse,
                AngularImpulse = _dropAngularImpulse,
                SelfCollisionIgnoreDuration = _selfCollisionIgnoreDuration
            };

            return new HeldItemSlots(
                _cameraRoot, _cameraTransform, _pocketAnchorLeft, _pocketAnchorRight, _pocketAnchorBack, _pocketAnchorBelt, _earMountAnchor,
                NetworkObject, _trainPassenger, dropTuning);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _spawnCts?.Cancel();
            _spawnCts?.Dispose();
            _spawnCts = null;

            if (!IsOwner || !IsLocalPlayer) return;

            _runtimeRegistry.Value.Unregister(this);

            UnBind();
            TrackForceDropSubscription(null);
        }

        /// <summary>
        /// The item currently held in the player's hand slot.
        /// Read by FurnaceInteractable and CargoHopper before consuming.
        /// </summary>
        public HeldItemBase HandItem => _slots?.HandItem;

        public HeldItemBase PocketItem(PocketSide side) => _slots?.PocketItem(side);

        /// <summary>Owner: the belt pocket exists now (worn outfit perk); the loadout HUD shows its square only then.</summary>
        public bool BeltEnabled => _slots != null && _slots.BeltEnabled;

        /// <summary>True while this pocket's item rides on the ear instead (owner only; the loadout HUD shows the ear slot).</summary>
        public bool IsPocketOnEar(PocketSide side) => _slots != null && _slots.IsPocketOnEar(side);

        /// <summary>Camera-rigid anchor where an ear-mounted flashlight rides (the owner's beam follows the view exactly).</summary>
        public Transform EarMountAnchor => _earMountAnchor;

        /// <summary>Pocket anchor on this body; valid on every client (observers parent pocketed items to it).</summary>
        public Transform PocketAnchorFor(PocketSide side) => side switch
        {
            PocketSide.Left => _pocketAnchorLeft,
            PocketSide.Back => _pocketAnchorBack,
            PocketSide.Belt => _pocketAnchorBelt,
            _ => _pocketAnchorRight,
        };

        /// <summary>
        /// Consumes the item in the hand slot: clears it locally, then despawns the
        /// NetworkObject on the server. No physics drop — item vanishes into the furnace.
        ///
        /// Call sequence:
        ///   1. _slots.ClearHand()  — local: unassign layer, release sync, SilentRelease.
        ///   2. ConsumeHandItemServerRpc — server: Despawn(destroy:true) → all clients.
        ///
        /// The local clear runs first for immediate visual response. The RPC arriving a
        /// frame later on the server despawns the object cleanly everywhere. ✅
        /// </summary>
        public void ConsumeHandItem()
        {
            if (!IsOwner || !IsLocalPlayer) return;
            if (_slots?.HandItem == null) return;

            NetworkObject netObj = _slots.HandItem.GetComponent<NetworkObject>();
            _slots.ClearHand();
            ConsumeHandItemServerRpc(netObj);
        }

        /// <summary>
        /// Entry point for an item entering the slot system from OUTSIDE the pickup flow —
        /// currently only a hat leaving the head. Pocket → pocket → hand → floor, never refused.
        /// </summary>
        public void StoreOrDrop(HeldItemBase item)
        {
            if (!IsSpawned || !IsOwner || !IsLocalPlayer || _slots == null || item == null) return;
            _slots.TryStoreOrDrop(item);
            TrackForceDropSubscription(_slots.HandItem);
        }

        /// <summary>
        /// Hands an item OUT of the slot system without dropping it — the caller takes over both
        /// its pose and its CurrentSlot/IsHeld state. Only Hat uses this (hand/pocket → head).
        /// Returns false if the item wasn't in any slot, in which case the caller MUST abort:
        /// writing a new "owner of the pose" while the inventory still holds a claim is the whole
        /// class of bug this exists to prevent. 🎩
        /// </summary>
        public bool ReleaseFromSlots(HeldItemBase item)
        {
            if (!IsSpawned || !IsOwner || !IsLocalPlayer || _slots == null || item == null) return false;

            bool released = _slots.TryReleaseFromSlots(item);
            TrackForceDropSubscription(_slots.HandItem);
            return released;
        }

        /// <summary>
        /// Death: everything from hand, pockets and head drops to the floor, ignoring IsLockedForUse.
        /// Called by the owner on PlayerHealth.OnDied.
        /// </summary>
        public void Owner_DropEverything()
        {
            if (!IsSpawned || !IsOwner || !IsLocalPlayer || _slots == null) return;

            Hat hat = PlayerComponentsContainer.Of(this).HatWearer.WornHat;
            if (hat != null && hat.IsOwner)
            {
                hat.Owner_TakeOff();
                _slots.TryStoreOrDrop(hat);
            }

            _slots.DropHand();
            _slots.DropAllPockets();
            TrackForceDropSubscription(null);
        }

        /// <summary>
        /// Altar well fall: before the player is returned to the station, every sellable item (Remnant, pouch with
        /// remnants) in hand and pockets drops straight down the shaft, where AltarWell sells it as usual.
        /// Returns how many items were dropped.
        /// </summary>
        public int Owner_DropSellables()
        {
            if (!IsSpawned || !IsOwner || !IsLocalPlayer || _slots == null) return 0;

            // Each drop may normalize a lone item into another slot: rescan until nothing sellable is left.
            int dropped = 0;
            for (int guard = 0; guard < 8; guard++)
            {
                if (_slots.HandItem != null && AltarIntake.IsSellable(_slots.HandItem)) _slots.DropHand(0f);
                else if (!TryDropSellablePocket()) break;
                dropped++;
            }
            TrackForceDropSubscription(_slots.HandItem);
            return dropped;
        }

        private bool TryDropSellablePocket()
        {
            foreach (PocketSide side in (PocketSide[])Enum.GetValues(typeof(PocketSide)))
            {
                HeldItemBase item = _slots.PocketItem(side);
                if (item == null || !AltarIntake.IsSellable(item)) continue;
                _slots.DropPocket(side);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Hunter strike: hand and all pockets scatter away from the hit; the hat stays on.
        /// Called by the owner on PlayerWarmth.StrikeStunRpc.
        /// </summary>
        public void Owner_ScatterEverything(Vector3 strikerPosition, float impulse)
        {
            if (!IsSpawned || !IsOwner || !IsLocalPlayer || _slots == null) return;
            _slots.ScatterAll(strikerPosition, impulse);
            TrackForceDropSubscription(null);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void ConsumeHandItemServerRpc(NetworkObjectReference itemRef)
        {
            if (!itemRef.TryGet(out NetworkObject netObj)) return;
            // IsSpawned guard — in the unlikely event client cleared and RPC races with
            // another despawn (e.g. player disconnect), don't double-despawn. 🛡️
            if (netObj.IsSpawned)
                netObj.Despawn(destroy: true);
        }

        // ─── Input Binding ────────────────────────────────────────────────────────

        private void Bind()
        {
            // 📦 Pickup is no longer driven from here — HeldItemBase.Interact() (via
            // InteractionPredictor/PlayerInteractor) calls RequestPickup() directly.
            // This binds only the remaining item-management inputs.
            Input.OnPlayerUseItem += OnUse;
            Input.OnPlayerUseItemReleased += OnUseReleased;
            Input.OnPlayerAltUseItem += OnAltUse;
            Input.OnPlayerAltUseItemReleased += OnAltUseReleased;
            Input.OnPlayerDropItem += OnDrop;
            Input.OnPlayerSwitchItemForward += OnSwitchForward;
            Input.OnPlayerSwitchItemBack += OnSwitchBack;
        }

        private void UnBind()
        {
            Input.OnPlayerUseItem -= OnUse;
            Input.OnPlayerUseItemReleased -= OnUseReleased;
            Input.OnPlayerAltUseItem -= OnAltUse;
            Input.OnPlayerAltUseItemReleased -= OnAltUseReleased;
            Input.OnPlayerDropItem -= OnDrop;
            Input.OnPlayerSwitchItemForward -= OnSwitchForward;
            Input.OnPlayerSwitchItemBack -= OnSwitchBack;
        }

        // ─── Input Handlers ───────────────────────────────────────────────────────

        // Operating a station (harpoon launcher) takes the hands: no item input reaches the slots.
        private bool IsOperatingStation
        {
            get
            {
                StationOperatorController station = PlayerComponentsContainer.Of(this).StationOperator;
                return station != null && station.IsOperating;
            }
        }

        // The crosshair is on a board sheet (it takes the mouse buttons), or a reading view is open.
        private bool PointerTaken => PointerCapture.Blocks(PlayerComponentsContainer.Of(this).InteractionPredictor);

        private void OnUse()
        {
            if (!IsSpawned || !IsOwner || !IsLocalPlayer || IsOperatingStation || PointerTaken) return;
            HeldItemBase hand = _slots.HandItem;
            if (hand == null || !hand.IsUsableNow || hand.IsLockedForUse || BlocksGhostUse(hand)) return;
            hand.OnUse();
        }

        // Not gated by IsLockedForUse: a hold-to-use item must always hear the release.
        private void OnUseReleased()
        {
            if (!IsSpawned || !IsOwner || !IsLocalPlayer) return;
            HeldItemBase hand = _slots.HandItem;
            if (hand != null && hand.IsUsableNow && !BlocksGhostUse(hand)) hand.OnUseReleased();
        }

        /// <summary>RMB: the item's secondary action (knife: self-cut). Same gates as OnUse.</summary>
        private void OnAltUse()
        {
            if (!IsSpawned || !IsOwner || !IsLocalPlayer || IsOperatingStation || PointerTaken) return;
            HeldItemBase hand = _slots.HandItem;
            if (hand == null || !hand.IsUsableNow || hand.IsLockedForUse || hand.BlocksItemInput || BlocksGhostUse(hand)) return;
            hand.OnAltUse();
        }

        // Not gated by IsLockedForUse: a hold-to-alt-use item (knife self-cut) must always hear the release.
        private void OnAltUseReleased()
        {
            if (!IsSpawned || !IsOwner || !IsLocalPlayer) return;
            HeldItemBase hand = _slots.HandItem;
            if (hand != null) hand.OnAltUseReleased();
        }

        /// <summary>
        /// Owner: empties the hand for a two-handed action (operating a station). A Small item goes to a free pocket;
        /// false if the hand holds a Big or locked item or no pocket is free.
        /// </summary>
        public bool Owner_TryFreeHand()
        {
            if (!IsSpawned || !IsOwner || !IsLocalPlayer || _slots == null) return false;
            HeldItemBase hand = _slots.HandItem;
            if (hand == null) return true;
            if (hand.Size == ItemSize.Big || hand.IsLockedForUse || hand.IsSlotLocked) return false;
            bool stowed = _slots.TryStowHandToPocket();
            TrackForceDropSubscription(_slots.HandItem);
            return stowed;
        }

        private void OnDrop()
        {
            if (!IsSpawned || !IsOwner || !IsLocalPlayer || IsOperatingStation) return;
            if (_slots.HandItem == null || _slots.HandItem.IsLockedForUse || _slots.HandItem.BlocksItemInput) return;
            if (_slots.HandItem.IsSlotLocked) return; // 🎩 worn — not ours to throw
            if (_slots.HandItem.RefusesVoluntaryDrop)
            {
                _slots.HandItem.NudgeRefused();
                _slots.HandItem.PlayRefusedSound();
                _slots.HandItem.OnVoluntaryDropRefused();
                return;
            }
            if (IsGhost)
            {
                Owner_GhostDropHand(throwIt: true);
                return;
            }
            _slots.DropHand();
            TrackForceDropSubscription(_slots.HandItem);
        }

        /// <summary>
        /// Called by HeldItemBase.Interact() when InteractionPredictor resolves that
        /// item as the current E-press target. Replaces the old OverlapSphere scan —
        /// the item is already known, no proximity search needed here anymore.
        ///
        /// A Big item in hand blocks Big pickup only; Small items still go to free pockets.
        ///
        /// Otherwise routes to one of two pickup paths depending on item size:
        ///   • Big   → straight into the hand. Requires an empty hand.
        ///   • Small → pocket first (right, left, back). Only if BOTH pockets are
        ///     already full does it fall back to the hand — and only if the hand
        ///     is empty. Refused outright if every slot is occupied.
        /// </summary>
        public void RequestPickup(HeldItemBase item)
        {
            if (!IsSpawned || !IsOwner || !IsLocalPlayer) return;

            PickupRefusal refusal = EvaluatePickup(item);
            if (refusal != PickupRefusal.None)
            {
                Owner_ReportRefusal(item, refusal);
                return;
            }

            RequestPickupItemServerRpc(item.GetComponent<NetworkObject>());
        }

        /// <summary>
        /// Would a pickup of this item be refused right now, and why? Pure query — no side
        /// effects, safe to call every frame. Called by HeldItemBase.IsActionBlocked for the
        /// greyed outline and by RequestPickup for the actual decision, so what the player
        /// sees before pressing E is by construction what E will do. 🎯
        ///
        /// Auto-stow is accounted for here: a Small item in hand is NOT a blocker for a Big
        /// pickup as long as some pocket is free — it just gets moved out of the way.
        /// </summary>
        public PickupRefusal EvaluatePickup(HeldItemBase item)
        {
            if (_slots == null || item == null || item.IsHeld.Value) return PickupRefusal.ItemUnavailable;
            HeldItemBase hand = _slots.HandItem;
            if (IsGhost)
            {
                // One hand, no pockets, and a grip that has to hold out.
                if (hand != null) return PickupRefusal.BothHandsOccupied;
                return _ghostCache.Owner_CanLift ? PickupRefusal.None : PickupRefusal.GhostGripSpent;
            }
            if (PlayerComponentsContainer.Of(this).Health.IsDead) return PickupRefusal.ItemUnavailable; // the dead don't pick up

            if (item.Size == ItemSize.Big)
            {
                if (hand == null) return PickupRefusal.None;
                if (hand.Size == ItemSize.Big) return PickupRefusal.BothHandsOccupied;
                return _slots.HasFreePocket ? PickupRefusal.None : PickupRefusal.NoRoomToStow;
            }

            if (_slots.AllPocketsFull && hand != null) return PickupRefusal.AllSlotsFull;

            return PickupRefusal.None;
        }

        /// <summary>
        /// Local-only refusal reaction: the target twitches, and — when the blocker is what
        /// the player is CARRYING — so does the hand item. Two things moving at once is the
        /// whole message: "this one is in the way of that one", with no text and no icon. 👋
        ///
        /// Sound plays ONLY on the ground target — it's the thing the player actually pressed
        /// E on. Playing it a second time from the hand item as well would just double it up
        /// into one loud, ear-hurting stereo "no" for a single refusal. Deliberately not
        /// networked: other players seeing/hearing random items react would be noise.
        /// </summary>
        private void Owner_ReportRefusal(HeldItemBase item, PickupRefusal refusal)
        {
            if (item != null)
            {
                item.NudgeRefused();
                item.PlayRefusedSound();
            }

            if (!refusal.IsCarryingProblem()) return;
            _slots?.HandItem?.NudgeRefused(); // visual only — see method doc above
        }

        /// <summary>
        /// The single Switch action: swaps Hand with whichever pocket is next in
        /// line. Fully blocked while a Big item occupies the hand — Big items never
        /// fit in a pocket, so there is nothing a swap could legally do with one.
        /// See HeldItemSlots.Switch for the alternation/normalization rules.
        /// </summary>
        private void OnSwitchForward() => TrySwitchSlots(forward: true);

        private void OnSwitchBack() => TrySwitchSlots(forward: false);

        private void TrySwitchSlots(bool forward)
        {
            if (!IsSpawned || !IsOwner || !IsLocalPlayer || IsOperatingStation || IsGhost) return;
            // The wheel fires a burst per flick: a short pause keeps one scroll from cycling every item.
            if (Time.unscaledTime < _nextSwitchTime) return;
            if (_slots.HandItem != null && _slots.HandItem.IsSlotLocked) return; // 🎩 worn — not ours to move
            if (_slots.HandItem != null && _slots.HandItem.BlocksItemInput) return;
            if (_slots.HandItem != null && _slots.HandItem.Size == ItemSize.Big)
            {
                // 🚫 Only one item is involved here (no ground target to pair it with),
                // so sound + nudge together on the Big item is correct — not a double-up.
                _slots.HandItem.NudgeRefused();
                _slots.HandItem.PlayRefusedSound();
                return;
            }
            if (_slots.HandItem != null && _slots.HandItem.IsLockedForUse) return;

            _nextSwitchTime = Time.unscaledTime + _switchCooldownSeconds;
            if (forward) _slots.Switch();
            else _slots.SwitchBack();
            TrackForceDropSubscription(_slots.HandItem);
        }

        // ─── Spawn Flow ───────────────────────────────────────────────────────────

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void SpawnStartingItemRpc(RpcParams rpcParams = default)
        {
            ulong ownerClientId = rpcParams.Receive.SenderClientId;

            HeldItemBase instance = Instantiate(_startingItemPrefab);
            NetworkObject netObj = instance.GetComponent<NetworkObject>();
            netObj.SpawnWithOwnership(ownerClientId);

            EquipPickedUpItemRpc(netObj);
        }

        /// <summary>
        /// Server-only. Hands a freshly spawned item to this player, straight into the hand (not a pocket):
        /// same claim + ownership path as a pickup, then the owner equips it. Used for the start-of-game manual.
        /// <paramref name="wakeIfRefused"/>: with no room, the owner wakes it and it falls where it was spawned
        /// (a cigarette drawn from the pack with full pockets); otherwise it stays put, still ours.
        /// </summary>
        public void Server_GiveToHand(HeldItemBase item, bool wakeIfRefused = false) =>
            Server_Grant(item, itemRef => EquipGivenItemRpc(itemRef, wakeIfRefused)).Forget();

        /// <summary>
        /// Shared server grant. Item prefabs spawn without observers (WorldItemInterestService), and NetworkShow of an
        /// object spawned this frame is deferred to the end of the frame while RPCs go out at once: the equip RPC would
        /// reach a remote owner before the object does ("item not found", item left on the floor). Show it, wait a
        /// frame, then claim, transfer ownership and send the equip RPC.
        /// </summary>
        private async UniTaskVoid Server_Grant(HeldItemBase item, Action<NetworkObjectReference> equipRpc)
        {
            if (!IsServer || item == null || !item.IsSpawned) return;
            NetworkObject netObj = item.NetworkObject;
            if (!netObj.IsNetworkVisibleTo(OwnerClientId))
            {
                netObj.NetworkShow(OwnerClientId);
                bool canceled = await UniTask.NextFrame(_spawnCts.Token).SuppressCancellationThrow();
                if (canceled || item == null || !item.IsSpawned || !IsSpawned) return;
            }
            item.Server_CommitClaim(OwnerClientId);
            // Wake before the ownership change, as in RequestPickupItemServerRpc: Activity is owner-write.
            item.WakeForInteraction();
            if (netObj.OwnerClientId != OwnerClientId)
                netObj.ChangeOwnership(OwnerClientId);
            equipRpc(netObj);
        }

        /// <summary>
        /// Server-only. Hands a freshly spawned item to this player straight into a free pocket (never the hand): same
        /// claim + ownership path as Server_GiveToHand. Used for the personal card, the second start-of-game item.
        /// </summary>
        public void Server_GiveToPocket(HeldItemBase item) => Server_Grant(item, EquipGivenToPocketRpc).Forget();

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void EquipGivenToPocketRpc(NetworkObjectReference itemRef)
        {
            if (!IsOwner || !IsLocalPlayer) return;
            WhenGrantedItemArrives(itemRef, nameof(EquipGivenToPocketRpc), item => EquipGivenToPocket(item).Forget()).Forget();
        }

        /// <summary>
        /// Owner-side. The equip RPC can outrun the item's spawn: a grant issued outside the player loop (a cheat from the
        /// editor dispatcher) sends it before NGO flushes the deferred NetworkShow, despite Server_Grant's frame wait.
        /// Wait for the item to arrive instead of dropping the grant.
        /// </summary>
        private async UniTaskVoid WhenGrantedItemArrives(NetworkObjectReference itemRef, string caller, Action<HeldItemBase> equip)
        {
            NetworkObject netObj = null;
            if (!itemRef.TryGet(out netObj))
            {
                float deadline = Time.time + OwnershipWaitSeconds;
                bool canceled = await UniTask
                    .WaitUntil(() => itemRef.TryGet(out netObj) || Time.time > deadline, cancellationToken: _spawnCts.Token)
                    .SuppressCancellationThrow();
                if (canceled) return;
            }
            if (netObj == null || !netObj.TryGetComponent(out HeldItemBase item))
            {
                Debug.LogError($"[HeldItemController] {caller}: item {itemRef.NetworkObjectId} not found after {OwnershipWaitSeconds}s.");
                return;
            }
            equip(item);
        }

        private async UniTaskVoid EquipGivenToPocket(HeldItemBase item)
        {
            float deadline = Time.time + OwnershipWaitSeconds;
            bool canceled = await UniTask
                .WaitUntil(() => (item.IsSpawned && item.IsOwner) || Time.time > deadline, cancellationToken: _spawnCts.Token)
                .SuppressCancellationThrow();
            if (canceled || !item.IsSpawned || !item.IsOwner || item.IsHeld.Value) return;

            // No free pocket: it stays where it was spawned, still ours.
            _slots.TryEquipToFreePocket(item, announcePickup: false);
        }

        /// <summary>
        /// Server-only. Hands a freshly spawned item over as if the player had picked it up with E (Small: pocket first,
        /// Big: hand, stowing a small hand item). When nothing fits, the new owner wakes it and it falls where it was
        /// spawned. Used by the station shop.
        /// </summary>
        public void Server_GiveAsPickup(HeldItemBase item) => Server_Grant(item, EquipPurchasedItemRpc).Forget();

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void EquipPurchasedItemRpc(NetworkObjectReference itemRef)
        {
            if (!IsOwner || !IsLocalPlayer) return;
            WhenGrantedItemArrives(itemRef, nameof(EquipPurchasedItemRpc),
                item => SafeEquipPickedUpItem(item, wakeIfRefused: true).Forget()).Forget();
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void EquipGivenItemRpc(NetworkObjectReference itemRef, bool wakeIfRefused)
        {
            if (!IsOwner || !IsLocalPlayer) return;
            WhenGrantedItemArrives(itemRef, nameof(EquipGivenItemRpc), item => EquipGivenItem(item, wakeIfRefused).Forget()).Forget();
        }

        private async UniTaskVoid EquipGivenItem(HeldItemBase item, bool wakeIfRefused)
        {
            float deadline = Time.time + OwnershipWaitSeconds;
            bool canceled = await UniTask
                .WaitUntil(() => (item.IsSpawned && item.IsOwner) || Time.time > deadline, cancellationToken: _spawnCts.Token)
                .SuppressCancellationThrow();
            if (canceled || !item.IsSpawned || !item.IsOwner || item.IsHeld.Value) return;

            HeldItemBase hand = _slots.HandItem;
            bool handFree = hand == null || (hand.Size == ItemSize.Small && _slots.TryStowHandToPocket());
            if (handFree) _slots.EquipHand(item);
            else if (!_slots.TryEquipToFreePocket(item))
            {
                // Nowhere to put it: it stays where it was spawned, still ours (falls if asked to).
                if (wakeIfRefused) item.WakeForInteraction();
                return;
            }

            TrackForceDropSubscription(_slots.HandItem);
        }

        // ─── Pickup Flow ──────────────────────────────────────────────────────────

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void RequestPickupItemServerRpc(
            NetworkObjectReference itemRef,
            RpcParams rpcParams = default)
        {
            if (!itemRef.TryGet(out NetworkObject netObj))
            {
                Debug.LogWarning("[HeldItemController] RequestPickupItemServerRpc: item not found.");
                return;
            }

            if (!netObj.TryGetComponent(out HeldItemBase item))
            {
                Debug.LogWarning("[HeldItemController] RequestPickupItemServerRpc: no HeldItemBase.");
                return;
            }

            ulong requesterId = rpcParams.Receive.SenderClientId;

            if (PlayerComponentsContainer.Of(this).Health.IsDead && !IsGhost)
            {
                Debug.Log("[HeldItemController] Pickup denied — requester is dead.");
                return;
            }

            // Not just !IsHeld: IsHeld is owner-write and lands a full round-trip after the grant, so two
            // players picking up in that gap would both pass. The item's claim window closes that gap.
            if (!item.Server_IsClaimableBy(requesterId))
            {
                Debug.Log("[HeldItemController] Pickup denied — item is already held or claimed.");
                return;
            }

            // Claim only after ALL checks, or a rival gets blocked by a request that is about to fail.
            item.Server_CommitClaim(requesterId);

            // Wake BEFORE changing ownership: Activity is owner-write. If the equip RPC outruns the
            // Activity delta, Equip/EquipToPocket/TransitionTo also wake it locally.
            item.WakeForInteraction();

            // ChangeOwnership to the current owner logs a warning and sends a redundant message.
            if (netObj.OwnerClientId != requesterId)
                netObj.ChangeOwnership(requesterId);

            EquipPickedUpItemRpc(netObj);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void EquipPickedUpItemRpc(NetworkObjectReference itemRef)
        {
            // Ownership check goes FIRST: with interest management (WorldItemInterestService) the item
            // may not be visible to bystanders, so resolving the reference there would fail and log errors.
            if (!IsOwner || !IsLocalPlayer) return;

            if (!itemRef.TryGet(out NetworkObject netObj))
            {
                Debug.LogError("[HeldItemController] EquipPickedUpItemRpc: item not found.");
                return;
            }

            if (!netObj.TryGetComponent(out HeldItemBase item))
            {
                Debug.LogError("[HeldItemController] EquipPickedUpItemRpc: no HeldItemBase.");
                return;
            }

            SafeEquipPickedUpItem(item).Forget();
        }

        /// <summary>
        /// Routes a freshly-owned pickup to its slot:
        ///   • Big   → hand only, auto-stowing whatever Small item was in the hand into
        ///     a free pocket first. Nothing is ever evicted to the FLOOR — if no pocket
        ///     is free the pickup is simply refused and the world state is untouched.
        ///   • Small → free pocket first (right, left, back); falls back to the hand
        ///     only if all pockets are already occupied.
        ///
        /// Re-validates the target slot right before equipping, not just back in
        /// RequestPickup — the RPC round-trip leaves a window where the player can
        /// Switch/Drop/pick up something else, and neither EquipHand nor
        /// TryEquipToFreePocket ever evicts an existing occupant by design. This
        /// includes the case where a SECOND pickup's RPC (e.g. a Big item) resolves
        /// first and fills the hand before this one lands — Big-in-hand blocks every
        /// pickup, so that's re-checked here too, not just back in RequestPickup's
        /// point-in-time snapshot. If every slot this item could legally go into
        /// filled up (or got Big-blocked) in that window, the item is simply left
        /// alone — it was never equipped by any slot on this client (IsHeld/CurrentSlot
        /// only get written from inside HeldItemSlots' Equip* methods, which the losing
        /// branch never reaches), so it's still sitting in the world exactly as
        /// RequestPickupItemServerRpc found it, just under new ownership — a valid
        /// pickup target again, no cleanup required.
        /// </summary>
        private async UniTaskVoid SafeEquipPickedUpItem(HeldItemBase newItem, bool wakeIfRefused = false)
        {
            if (!IsOwner || !IsLocalPlayer) return;

            // Ownership arrives in a separate message. The wait is bounded so the task never hangs;
            // on timeout we just skip equipping and the server claim expires on its own.
            float deadline = Time.time + OwnershipWaitSeconds;
            bool canceled = await UniTask
                .WaitUntil(() => (newItem.IsSpawned && newItem.IsOwner) || Time.time > deadline,
                           cancellationToken: _spawnCts.Token)
                .SuppressCancellationThrow();

            if (canceled || !newItem.IsSpawned || !newItem.IsOwner) return;

            // A remote client's E spam can send several requests for one item before IsHeld round-trips; the server
            // re-grants to the same requester, so the second equip would put the same item into a second pocket.
            if (newItem.IsHeld.Value) return;

            // A frozen item can be picked up; the new owner thaws it before equipping.
            if (newItem.TryGetComponent(out FrozenItemState frozenItem)) frozenItem.Owner_Thaw();

            if (IsGhost)
            {
                if (_slots.HandItem != null) Owner_RefuseEquip(newItem, PickupRefusal.BothHandsOccupied, wakeIfRefused);
                else _slots.EquipHand(newItem);
                TrackForceDropSubscription(_slots.HandItem);
                return;
            }

            if (newItem.Size == ItemSize.Big)
            {
                if (_slots.HandItem != null && _slots.HandItem.Size == ItemSize.Big)
                {
                    Owner_RefuseEquip(newItem, PickupRefusal.BothHandsOccupied, wakeIfRefused); // 🏁 lost the race — a Big pickup landed first
                    return;
                }

                // 🎒 Hand busy with a Small item — move it aside instead of refusing.
                if (_slots.HandItem != null && !_slots.TryStowHandToPocket())
                {
                    Owner_RefuseEquip(newItem, PickupRefusal.NoRoomToStow, wakeIfRefused); // 🏁 lost the race — pockets filled up meanwhile
                    return;
                }
                _slots.EquipHand(newItem);
            }
            else
            {
                if (!_slots.TryEquipToFreePocket(newItem))
                {
                    if (_slots.HandItem != null)
                    {
                        Owner_RefuseEquip(newItem, PickupRefusal.AllSlotsFull, wakeIfRefused); // 🏁 lost the race — every slot filled up meanwhile
                        return;
                    }
                    _slots.EquipHand(newItem);
                }
            }

            TrackForceDropSubscription(_slots.HandItem);
        }

        /// <summary>
        /// Nowhere to put it. A bought item was never on the floor: the new owner wakes it (the server's wake before the
        /// ownership change never reaches the owner) so it falls instead of hanging in the air.
        /// </summary>
        private void Owner_RefuseEquip(HeldItemBase item, PickupRefusal refusal, bool wake)
        {
            if (wake)
            {
                item.WakeForInteraction();
                return;
            }
            Owner_ReportRefusal(item, refusal);
        }

        /// <summary>
        /// Single point of truth for RequestForceDrop subscription — always unsubscribes the
        /// previous hand item first, so a consumable that empties itself (e.g. Adrenalin at
        /// zero uses) can never leave a stale handler wired to an item no longer in the hand.
        /// </summary>
        private void TrackForceDropSubscription(HeldItemBase newHandItem)
        {
            if (_forceDropSubscribedItem == newHandItem) return;

            if (_forceDropSubscribedItem != null)
                _forceDropSubscribedItem.RequestForceDrop -= OnHandItemRequestedForceDrop;

            _forceDropSubscribedItem = newHandItem;
            if (_forceDropSubscribedItem != null)
                _forceDropSubscribedItem.RequestForceDrop += OnHandItemRequestedForceDrop;
        }

        /// <summary>
        /// Guards against the item having already left the hand by some other path (e.g. a
        /// manual drop that raced the event) — only acts if it's still the current hand occupant.
        /// </summary>
        private void OnHandItemRequestedForceDrop()
        {
            if (_slots.HandItem != _forceDropSubscribedItem) return;
            _slots.DropHand();
            TrackForceDropSubscription(null);
        }
    }
}