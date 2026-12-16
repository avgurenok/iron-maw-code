using Unity.Netcode;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>A pocket slot. Values index HeldItemSlots' per-pocket arrays; append only.</summary>
    public enum PocketSide
    {
        Left,
        Right,
        Back,
        /// <summary>Behind, below Back; exists only while a worn outfit piece grants it (OutfitPerks.ExtraBeltSlots).</summary>
        Belt
    }

    /// <summary>
    /// Owns the physical/procedural side of the item slots — hand, left pocket,
    /// right pocket, back, and the belt while an outfit perk grants it (SetBeltEnabled). Pure C# (not a NetworkBehaviour): HeldItemController owns one
    /// instance and drives it from RPC callbacks and local input. All network authority
    /// checks (IsOwner, IsSpawned) stay in HeldItemController's RPC layer — this class
    /// assumes it is only ever called when the caller already owns the items.
    /// The pocket pose comes from the anchor itself (the back anchor points the item's
    /// forward axis up, so a flashlight on the back shines upward).
    ///
    /// ─── Switch model ──────────────────────────────────────────────────────────────
    /// Switch always swaps Hand ↔ pocket[_nextSwapSide], never pocket ↔ pocket directly.
    /// After each swap the pointer moves to the next OCCUPIED pocket in FillOrder
    /// (Right → Left → Back → Belt), so repeated presses cycle every carried item through the
    /// hand without wasted presses on empty pockets. With 0-1 items in the whole system
    /// a background normalizer silently parks the lone item in the Right pocket — Switch
    /// then always reads as a clean Right↔Hand ping-pong. See NormalizeSingleItem.
    /// </summary>
    public class HeldItemSlots
    {
        /// <summary>Pickup, stow and Switch-cycle order.</summary>
        [NoAutoStaticsCleanup]
        private static readonly PocketSide[] FillOrder = { PocketSide.Right, PocketSide.Left, PocketSide.Back, PocketSide.Belt };
        private const int PocketCount = 4;

        private readonly Transform _cameraRoot;
        private readonly Transform _cameraTransform;
        private readonly Transform[] _pocketAnchors = new Transform[PocketCount];
        private readonly bool[] _pocketOnEar = new bool[PocketCount];
        private readonly Transform _earAnchor;
        private readonly NetworkObject _ownerNetworkObject;
        private readonly TrainPassenger _trainPassenger;
        private readonly DropTuning _dropTuning;

        public HeldItemBase HandItem { get; private set; }
        private readonly HeldItemBase[] _pocketItems = new HeldItemBase[PocketCount];

        private TrainRelativeSync _handSync;
        private readonly TrainRelativeSync[] _pocketSyncs = new TrainRelativeSync[PocketCount];

        /// <summary>Which pocket the NEXT Switch press will swap with the hand.</summary>
        private PocketSide _nextSwapSide = PocketSide.Right;

        public HeldItemSlots(
            Transform cameraRoot,
            Transform cameraTransform,
            Transform pocketAnchorLeft,
            Transform pocketAnchorRight,
            Transform pocketAnchorBack,
            Transform pocketAnchorBelt,
            Transform earAnchor,
            NetworkObject ownerNetworkObject,
            TrainPassenger trainPassenger,
            DropTuning dropTuning)
        {
            _cameraRoot = cameraRoot;
            _cameraTransform = cameraTransform;
            _pocketAnchors[(int)PocketSide.Left] = pocketAnchorLeft;
            _pocketAnchors[(int)PocketSide.Right] = pocketAnchorRight;
            _pocketAnchors[(int)PocketSide.Back] = pocketAnchorBack;
            _pocketAnchors[(int)PocketSide.Belt] = pocketAnchorBelt;
            _earAnchor = earAnchor;
            _ownerNetworkObject = ownerNetworkObject;
            _trainPassenger = trainPassenger;
            _dropTuning = dropTuning;
        }

        private bool PlayerOnTrain =>
            _trainPassenger != null && _trainPassenger.IsOnTrain.Value;

        private Transform PocketAnchor(PocketSide side) => _pocketAnchors[(int)side];

        public HeldItemBase PocketItem(PocketSide side) => _pocketItems[(int)side];

        /// <summary>Any occupancy change clears the ear flag; MountHandOnEar sets it after.</summary>
        private void SetPocketItem(PocketSide side, HeldItemBase item)
        {
            _pocketItems[(int)side] = item;
            _pocketOnEar[(int)side] = false;
        }

        private bool IsOnEar(PocketSide side) => _pocketOnEar[(int)side];

        public bool IsPocketOnEar(PocketSide side) => IsOnEar(side);

        private bool IsEarTaken()
        {
            foreach (bool onEar in _pocketOnEar) if (onEar) return true;
            return false;
        }

        /// <summary>The back pocket sits behind the owner camera: its item's mesh hides for the owner once landed.</summary>
        private static bool HidesForOwner(PocketSide side) => side is PocketSide.Back or PocketSide.Belt;

        /// <summary>The belt pocket exists only while granted (outfit perk); the other pockets always do.</summary>
        public bool BeltEnabled { get; private set; }

        private bool IsPocketEnabled(PocketSide side) => side != PocketSide.Belt || (BeltEnabled && PocketAnchor(side) != null);

        /// <summary>
        /// Grants or revokes the belt pocket (owner, on outfit change). Revoking re-homes its item, never loses it:
        /// a free pocket, else the hand, else the floor (a normal drop). An ear-mounted item moves its logical pocket only.
        /// </summary>
        public void SetBeltEnabled(bool enabled)
        {
            if (BeltEnabled == enabled) return;
            BeltEnabled = enabled;
            if (enabled) return;

            HeldItemBase item = PocketItem(PocketSide.Belt);
            if (_nextSwapSide == PocketSide.Belt) _nextSwapSide = PocketSide.Right;
            if (item == null) return;

            TrainRelativeSync sync = PocketSync(PocketSide.Belt);
            bool onEar = IsOnEar(PocketSide.Belt);
            SetPocketItem(PocketSide.Belt, null);
            SetPocketSync(PocketSide.Belt, null);

            if (TryGetFreePocket(out PocketSide side))
            {
                SetPocketItem(side, item);
                SetPocketSync(side, sync);
                if (onEar) _pocketOnEar[(int)side] = true;
                else
                {
                    item.TransitionTo(PocketAnchor(side), becomesHand: false, hideForOwnerOnArrival: HidesForOwner(side));
                    WritePocketState(item, side);
                }
            }
            else if (HandItem == null)
            {
                item.GetComponent<HeldItemLayerAssigner>().Assign(_ownerNetworkObject);
                item.TransitionTo(_cameraRoot, becomesHand: true);
                HandItem = item;
                _handSync = sync;
                WriteHeldState(item, HeldSlot.InHand);
            }
            else
            {
                ApplyTrainAttachment(sync);
                DropItemInternal(item, ref sync);
            }
            NormalizeSingleItem();
        }

        /// <summary>
        /// Switch with an ear-mountable item (flashlight) in hand and a free pocket: the item takes that pocket
        /// logically but flies to the ear anchor (rigid to the camera). The pointer then moves on to the
        /// other items, so the next press cycles them instead of pulling the flashlight straight back.
        /// </summary>
        private bool TryMountHandOnEar()
        {
            HeldItemBase item = HandItem;
            if (item == null || !item.IsEarMountable || _earAnchor == null) return false;
            if (!TryGetFreePocket(out PocketSide side)) return false;

            HandItem = null;
            item.GetComponent<HeldItemLayerAssigner>().Unassign();
            item.TransitionTo(_earAnchor, becomesHand: false, rigidPocket: true, hideForOwnerOnArrival: true);

            SetPocketItem(side, item);
            _pocketOnEar[(int)side] = true;
            SetPocketSync(side, _handSync);
            _handSync = null;

            WriteHeldState(item, HeldSlot.EarMounted);
            _nextSwapSide = side;
            AdvanceSwapSide();
            return true;
        }

        private TrainRelativeSync PocketSync(PocketSide side) => _pocketSyncs[(int)side];

        private void SetPocketSync(PocketSide side, TrainRelativeSync sync) => _pocketSyncs[(int)side] = sync;

        private bool TryGetFreePocket(out PocketSide side)
        {
            foreach (PocketSide candidate in FillOrder)
            {
                if (PocketItem(candidate) != null || !IsPocketEnabled(candidate)) continue;
                side = candidate;
                return true;
            }

            side = PocketSide.Right;
            return false;
        }

        /// <summary>
        /// Equip directly into the hand — instant, no transition flight. Used for a
        /// Big item's own pickup path, a scripted starting item, or a Small item
        /// falling back to the hand because all pockets were already full at pickup
        /// time. Caller (HeldItemController) must guarantee the hand is empty; this
        /// never evicts an existing occupant.
        /// </summary>
        public void EquipHand(HeldItemBase item, bool announcePickup = true)
        {
            var sync = item.GetComponent<TrainRelativeSync>();
            ApplyTrainAttachment(sync);

            item.GetComponent<HeldItemLayerAssigner>().Assign(_ownerNetworkObject);
            item.GetComponent<NetworkObject>().AutoObjectParentSync = false;
            item.Equip(_cameraRoot);
            if (announcePickup) item.NotifyPickedUp(fromGround: true);

            HandItem = item;
            _handSync = sync;
            _handSync?.NotifyHeld();

            WriteHeldState(item, HeldSlot.InHand);
            NormalizeSingleItem();
        }

        /// <param name="impulseScale">Throw speed relative to a normal drop: 0 just lets it fall, above 1 throws (ghost).</param>
        public void DropHand(float impulseScale = 1f)
        {
            if (HandItem == null) return;
            HeldItemBase item = HandItem;
            HandItem = null;

            item.GetComponent<HeldItemLayerAssigner>().Unassign();
            DropItemInternal(item, ref _handSync, impulseScale);
            NormalizeSingleItem();
        }

        /// <summary>
        /// Clears the hand slot for a consumed item (thrown into furnace/hopper).
        ///
        /// Does NOT drop the item into the world — the NetworkObject is being despawned
        /// by the server in parallel. We only need to:
        ///   1. Unassign the custom render layer (HDRP CustomPass).
        ///   2. Release TrainRelativeSync so train detach events don't fire post-despawn.
        ///   3. Call SilentRelease on the item (no physics, no colliders).
        ///   4. Null out the slot.
        ///
        /// WriteHeldState is intentionally skipped — the NetworkVariable is about to be
        /// destroyed along with the NetworkObject. Writing to a despawning NV throws. 🚫
        /// </summary>
        public void ClearHand()
        {
            if (HandItem == null) return;

            HeldItemBase item = HandItem;
            HandItem = null;

            item.GetComponent<HeldItemLayerAssigner>().Unassign();

            _handSync?.NotifyReleased();
            _handSync = null;

            item.SilentRelease();
            NormalizeSingleItem();
        }

        /// <summary>
        /// Entry point for every regular (non-Big) pickup: tries the right pocket
        /// first, then left, then back. Returns false if all pockets are occupied —
        /// caller is responsible for refusing the pickup request in that case.
        /// </summary>
        public bool TryEquipToFreePocket(HeldItemBase item, bool announcePickup = true)
        {
            // Big items never fit a pocket (a given/dismantled Big item while the hand holds another Big one).
            if (!item.IsPocketable) return false;
            if (!TryGetFreePocket(out PocketSide side)) return false;

            EquipPocket(side, item, announcePickup);
            _nextSwapSide = side; // one Switch press brings the fresh pickup to the hand
            return true;
        }

        public bool HasFreePocket => TryGetFreePocket(out _);

        /// <summary>
        /// Relocates the current hand item into a free pocket (right, left, back) so the
        /// hand can receive a Big pickup. This is convenience, NOT a player action — the player
        /// asked for the big thing on the floor, not for pocket management. 🎒
        ///
        /// Uses the same spring flight as Switch, so it reads as the character deliberately
        /// pocketing what they were holding rather than as a teleport.
        /// Returns false when the hand is empty, holds a Big item (never pocketable), or both
        /// pockets are already occupied — caller must refuse the pickup in that last case.
        /// </summary>
        public bool TryStowHandToPocket()
        {
            if (HandItem == null || HandItem.Size == ItemSize.Big) return false;

            if (!TryGetFreePocket(out PocketSide side)) return false;

            // Flashlight goes to the ear (it lights properly there), unless the ear is already taken.
            if (!IsEarTaken() && TryMountHandOnEar()) return true;

            HeldItemBase item = HandItem;
            HandItem = null;

            item.GetComponent<HeldItemLayerAssigner>().Unassign();
            item.TransitionTo(PocketAnchor(side), becomesHand: false, hideForOwnerOnArrival: HidesForOwner(side));

            SetPocketItem(side, item);
            SetPocketSync(side, _handSync);
            _handSync = null;

            // 🔁 Point the next Switch back at what we just stowed — the player never asked
            // to bury it, so one press must return it, not dig through the other pocket.
            _nextSwapSide = side;

            WritePocketState(item, side);
            return true;
        }

        private void EquipPocket(PocketSide side, HeldItemBase item, bool announcePickup = true)
        {
            var sync = item.GetComponent<TrainRelativeSync>();
            ApplyTrainAttachment(sync);

            item.GetComponent<NetworkObject>().AutoObjectParentSync = false;
            item.EquipToPocket(PocketAnchor(side), hideForOwner: HidesForOwner(side));
            if (announcePickup) item.NotifyPickedUp(fromGround: true);

            SetPocketItem(side, item);
            SetPocketSync(side, sync);
            sync?.NotifyHeld();

            WritePocketState(item, side);
        }

        public void DropPocket(PocketSide side)
        {
            HeldItemBase item = PocketItem(side);
            if (item == null) return;
            SetPocketItem(side, null);

            TrainRelativeSync sync = PocketSync(side);
            DropItemInternal(item, ref sync);
            SetPocketSync(side, sync);
            NormalizeSingleItem();
        }

        /// <summary>
        /// Re-homes an item the player already owns but that belongs to NO slot — the hat coming
        /// off the head is the only caller today. Right pocket → left pocket → hand → floor.
        /// Never refuses: the floor is always a valid answer. 🎩
        ///
        /// Pickup SFX is suppressed on purpose — the caller already played its own "took it off"
        /// sound, and layering the generic pickup click plus the cloth-friction one-shot on top
        /// turns a single action into three overlapping noises.
        /// </summary>
        public void TryStoreOrDrop(HeldItemBase item)
        {
            if (item == null) return;
            if (TryEquipToFreePocket(item, announcePickup: false)) return;

            if (HandItem == null)
            {
                EquipHand(item, announcePickup: false);
                return;
            }

            DropLooseItem(item);
        }

        /// <summary>
        /// Removes an item from whichever slot holds it WITHOUT dropping it — the caller is taking
        /// over its pose (currently only Hat, moving it onto a head). Mirrors ClearHand's contract:
        /// no physics, no WriteHeldState, no drop impulse. The new owner of the item's state writes
        /// CurrentSlot/IsHeld itself.
        ///
        /// TrainRelativeSync is deliberately NOT told it was released — the item is still held, just
        /// by a head instead of a hand, and calling NotifyReleased here would flicker NetworkTransform
        /// back on for a tick before Hat.NotifyWorn(true) switches it off again. 🎩
        /// </summary>
        public bool TryReleaseFromSlots(HeldItemBase item)
        {
            if (item == null) return false;

            if (HandItem == item)
            {
                HandItem = null;
                _handSync = null;
                ReleaseSilently(item);
                NormalizeSingleItem();
                return true;
            }

            foreach (PocketSide side in FillOrder)
                if (TryReleasePocket(side, item)) return true;
            return false;
        }

        private bool TryReleasePocket(PocketSide side, HeldItemBase item)
        {
            if (PocketItem(side) != item) return false;

            SetPocketItem(side, null);
            SetPocketSync(side, null);
            ReleaseSilently(item);
            NormalizeSingleItem();
            return true;
        }

        private static void ReleaseSilently(HeldItemBase item)
        {
            item.GetComponent<HeldItemLayerAssigner>().Unassign();
            item.SilentRelease();
        }

        /// <summary>Throws an item belonging to no slot into the world — same physics/audio as a normal drop.</summary>
        private void DropLooseItem(HeldItemBase item)
        {
            TrainRelativeSync sync = item.GetComponent<TrainRelativeSync>();
            ApplyTrainAttachment(sync); // otherwise a hat taken off while moving slides off the train
            DropItemInternal(item, ref sync);
            NormalizeSingleItem();
        }

        /// <summary>
        /// The one and only Switch action. Swaps Hand with whichever pocket
        /// _nextSwapSide currently points at (empty slots swap too — an empty
        /// pocket receiving the hand item and an empty hand receiving the pocket
        /// item is a perfectly normal outcome, not a special case).
        /// Big items block this entirely — caller must check before calling.
        /// </summary>
        public void Switch()
        {
            if (TryMountHandOnEar()) return;

            // Pointer on an empty pocket with an empty hand (hat to head, drop): pull a real item instead of a wasted press.
            if (PocketItem(_nextSwapSide) == null && HandItem == null) AdvanceSwapSide();
            SwapHandWithPocket(_nextSwapSide);
            AdvanceSwapSide();
        }

        /// <summary>
        /// Reverse Switch: swaps Hand with the previous occupied pocket before the pointer in FillOrder, then parks
        /// the pointer on it, so a forward press right after undoes this swap exactly and repeated presses walk the
        /// carried items in the opposite order.
        /// </summary>
        public void SwitchBack()
        {
            if (TryMountHandOnEar()) return;

            PocketSide side = PreviousOccupiedPocket(_nextSwapSide);
            SwapHandWithPocket(side);
            _nextSwapSide = side;
        }

        /// <summary>Walks FillOrder backwards from a pocket; falls back to the pocket itself when no other one holds an item.</summary>
        private PocketSide PreviousOccupiedPocket(PocketSide from)
        {
            int start = System.Array.IndexOf(FillOrder, from);
            for (int step = 1; step < FillOrder.Length; step++)
            {
                PocketSide candidate = FillOrder[(start - step + FillOrder.Length) % FillOrder.Length];
                if (IsSwapStop(candidate)) return candidate;
            }
            return from;
        }

        /// <summary>
        /// Swaps Hand with the given pocket side. Either side of the swap (or both)
        /// may be empty — an empty slot receiving/giving up nothing is a normal,
        /// expected outcome here, not a special case (see Switch model in class doc).
        /// </summary>
        private void SwapHandWithPocket(PocketSide side)
        {
            HeldItemBase movingToPocket = HandItem;
            HeldItemBase movingToHand = PocketItem(side);

            // No free pocket: the flashlight still goes to the ear, taking the slot of the item it swaps with.
            bool toEar = movingToPocket != null && movingToPocket.IsEarMountable && _earAnchor != null;
            if (movingToPocket != null)
            {
                movingToPocket.GetComponent<HeldItemLayerAssigner>().Unassign();
                if (toEar) movingToPocket.TransitionTo(_earAnchor, becomesHand: false, rigidPocket: true, hideForOwnerOnArrival: true);
                else movingToPocket.TransitionTo(PocketAnchor(side), becomesHand: false, hideForOwnerOnArrival: HidesForOwner(side));
            }

            if (movingToHand != null)
            {
                movingToHand.GetComponent<HeldItemLayerAssigner>().Assign(_ownerNetworkObject);
                movingToHand.TransitionTo(_cameraRoot, becomesHand: true);
                movingToHand.NotifyPickedUp(fromGround: false); // Switch, not a ground pickup — no friction layer
            }

            HeldItemBase moved = movingToHand != null ? movingToHand : movingToPocket;
            if (moved != null && moved.IsOwner) CameraShake.Local(CameraShake.Strength.Tiny, 0.2f);

            HandItem = movingToHand;
            SetPocketItem(side, movingToPocket);
            _pocketOnEar[(int)side] = toEar;

            TrainRelativeSync handSyncBefore = _handSync;
            _handSync = PocketSync(side);
            SetPocketSync(side, handSyncBefore);

            if (movingToHand != null) WriteHeldState(movingToHand, HeldSlot.InHand);
            if (movingToPocket != null)
            {
                if (toEar) WriteHeldState(movingToPocket, HeldSlot.EarMounted);
                else WritePocketState(movingToPocket, side);
            }
        }

        /// <summary>
        /// Moves the swap pointer to the next swap stop after the current one in FillOrder
        /// (see IsSwapStop). With 0-1 items it stays Right (see NormalizeSingleItem).
        /// </summary>
        private void AdvanceSwapSide()
        {
            if (TotalItemCount() <= 1)
            {
                _nextSwapSide = PocketSide.Right;
                return;
            }

            int start = System.Array.IndexOf(FillOrder, _nextSwapSide);
            for (int step = 1; step < FillOrder.Length; step++)
            {
                PocketSide candidate = FillOrder[(start + step) % FillOrder.Length];
                if (!IsSwapStop(candidate)) continue;
                _nextSwapSide = candidate;
                return;
            }
        }

        /// <summary>
        /// Occupied pockets are swap stops, plus the first free pocket while a Small item is in the hand: with any
        /// slot free, the cycle always has a press that stows the hand item and leaves the hand empty.
        /// </summary>
        private bool IsSwapStop(PocketSide side)
        {
            if (PocketItem(side) != null) return true;
            if (HandItem == null || HandItem.Size == ItemSize.Big) return false;
            return TryGetFreePocket(out PocketSide free) && free == side;
        }

        private int TotalItemCount()
        {
            int count = HandItem != null ? 1 : 0;
            foreach (HeldItemBase item in _pocketItems)
                if (item != null) count++;
            return count;
        }

        /// <summary>
        /// Background housekeeping — NOT a player action. Whenever exactly one item
        /// exists across all three slots and it isn't already in the right pocket,
        /// relocates it there via the same spring-flight TransitionTo uses for Switch,
        /// so the move reads as a deliberate reposition rather than a snap. This is
        /// what makes every Switch press with a single item feel like a clean
        /// Right↔Hand ping-pong instead of occasionally wasting a press moving
        /// pocket-to-pocket. Call after any operation that can change slot occupancy
        /// (equip/drop/clear).
        /// </summary>
        private void NormalizeSingleItem()
        {
            if (TotalItemCount() > 1) return;

            _nextSwapSide = PocketSide.Right;

            foreach (PocketSide side in FillOrder)
            {
                if (side == PocketSide.Right || PocketItem(side) == null) continue;

                HeldItemBase lone = PocketItem(side);
                TrainRelativeSync sync = PocketSync(side);
                bool onEar = IsOnEar(side);
                SetPocketItem(side, null);
                SetPocketSync(side, null);

                SetPocketItem(PocketSide.Right, lone);
                SetPocketSync(PocketSide.Right, sync);

                // An ear-mounted item only changes its logical pocket: it stays on the ear.
                if (onEar)
                {
                    _pocketOnEar[(int)PocketSide.Right] = true;
                    return;
                }

                ApplyTrainAttachment(sync);
                lone.GetComponent<NetworkObject>().AutoObjectParentSync = false;
                lone.TransitionTo(PocketAnchor(PocketSide.Right), becomesHand: false);

                WritePocketState(lone, PocketSide.Right);
                return;
            }
        }

        /// <summary>
        /// Hunter strike: flings everything in hand and pockets away from the striker in a ±70° upward fan,
        /// each item on its own ray around the chest, so items spread out instead of piling up.
        /// Physics, sound, and train attachment match a normal throw.
        /// </summary>
        public void ScatterAll(Vector3 strikerPosition, float impulse)
        {
            Vector3 center = _cameraRoot.position - Vector3.up * 0.4f;
            Vector3 away = center - strikerPosition;
            away.y = 0f;
            away = away.sqrMagnitude > 0.01f ? away.normalized : -_cameraTransform.forward;

            if (HandItem != null)
            {
                HeldItemBase item = HandItem;
                HandItem = null;
                item.GetComponent<HeldItemLayerAssigner>().Unassign();
                ScatterItemInternal(item, ref _handSync, center, away, impulse);
            }

            foreach (PocketSide side in FillOrder)
            {
                HeldItemBase item = PocketItem(side);
                if (item == null) continue;
                SetPocketItem(side, null);
                TrainRelativeSync sync = PocketSync(side);
                ScatterItemInternal(item, ref sync, center, away, impulse);
                SetPocketSync(side, sync);
            }

            NormalizeSingleItem();
        }

        private void ScatterItemInternal(HeldItemBase item, ref TrainRelativeSync sync, Vector3 center, Vector3 away, float impulse)
        {
            Vector3 direction = Quaternion.AngleAxis(Random.Range(-70f, 70f), Vector3.up) * away;
            Vector3 start = center + direction * 0.45f;
            if (Physics.Raycast(center, direction, out RaycastHit hit, 0.6f))
                start = center + direction * Mathf.Max(0.1f, hit.distance - 0.15f);

            item.transform.position = start;
            item.transform.rotation = Random.rotation;
            item.Unequip();
            sync?.NotifyReleased();
            if (!PlayerOnTrain) sync?.DetachFromTrain();
            sync = null;

            var rb = item.GetComponent<Rigidbody>();
            Physics.SyncTransforms();
            float speed = impulse * Random.Range(0.75f, 1.3f);
            rb.linearVelocity = direction * speed + Vector3.up * (speed * Random.Range(0.35f, 0.6f));
            rb.angularVelocity = Random.insideUnitSphere * (_dropTuning.AngularImpulse * 3f);

            item.IgnoreThrowerBriefly(_dropTuning.SelfCollisionIgnoreDuration);
            item.NotifyThrown();
            WriteHeldState(item, HeldSlot.Dropped);
        }

        private void DropItemInternal(HeldItemBase item, ref TrainRelativeSync sync, float impulseScale = 1f)
        {
            bool overridden = item.TryGetDropOverride(out Pose dropPose, out Vector3 dropVelocity);
            if (overridden) item.transform.SetPositionAndRotation(dropPose.position, dropPose.rotation);
            else PositionForDrop(item);
            item.Unequip();
            sync?.NotifyReleased();
            // An overridden drop lands far from the player: never in the player's car frame.
            if (!PlayerOnTrain || overridden) sync?.DetachFromTrain();
            sync = null;
            if (overridden)
            {
                var rb = item.GetComponent<Rigidbody>();
                Physics.SyncTransforms();
                rb.linearVelocity = dropVelocity;
                rb.angularVelocity = Random.insideUnitSphere * _dropTuning.AngularImpulse;
            }
            else ApplyDropImpulse(item, impulseScale);
            item.IgnoreThrowerBriefly(_dropTuning.SelfCollisionIgnoreDuration);
            item.NotifyThrown();
            WriteHeldState(item, HeldSlot.Dropped);
        }

        /// <summary>
        /// Places the item just in front of the camera, raycast-clamped so it doesn't
        /// land inside a wall. Runs while the item is still kinematic — physics only
        /// takes over once Unequip() flips isKinematic off, right after this.
        /// </summary>
        private void PositionForDrop(HeldItemBase item)
        {
            Vector3 dropOrigin = _cameraTransform.position;
            Vector3 dropDirection = _cameraTransform.forward;
            float dropDist = _dropTuning.Distance;

            if (Physics.Raycast(dropOrigin, dropDirection, out RaycastHit hit, _dropTuning.Distance))
                dropDist = Mathf.Max(0.3f, hit.distance - 0.15f);

            item.transform.position = dropOrigin + dropDirection * dropDist + Vector3.up * 0.08f;
            item.transform.rotation = _cameraTransform.rotation;
        }

        private void ApplyDropImpulse(HeldItemBase item, float impulseScale = 1f)
        {
            var rb = item.GetComponent<Rigidbody>();

            // Sync physics engine to the new position before applying velocity —
            // otherwise the impulse is computed against the stale pre-drop transform.
            Physics.SyncTransforms();

            Vector3 dropDirection = _cameraTransform.forward;
            rb.linearVelocity = dropDirection * (_dropTuning.Impulse * impulseScale);
            rb.angularVelocity = Random.insideUnitSphere * _dropTuning.AngularImpulse;
        }

        /// <summary>
        /// Attaches to the SAME anchor the player is currently riding — a held item must
        /// never anchor to a different car than the player, or its local-space math would
        /// drift the moment the two cars flex apart mid-turn. See TrainCarAnchor's doc.
        /// </summary>
        private void ApplyTrainAttachment(TrainRelativeSync sync)
        {
            if (sync == null) return;

            TrainCarAnchor anchor = _trainPassenger != null ? _trainPassenger.CurrentAnchor : null;
            if (anchor != null)
                sync.AttachToTrain(anchor);
            else
                sync.DetachFromTrain();
        }

        /// <summary>Re-applies train attachment for every currently-held item — called on boarding change.</summary>
        public void RefreshTrainAttachment()
        {
            ApplyTrainAttachment(_handSync);
            foreach (TrainRelativeSync sync in _pocketSyncs)
                ApplyTrainAttachment(sync);
        }

        /// <summary>Drops every pocket's item (death). Right goes last: each drop may normalize a lone item into it.</summary>
        public void DropAllPockets()
        {
            for (int i = FillOrder.Length - 1; i >= 0; i--)
                DropPocket(FillOrder[i]);
        }

        public bool AllPocketsFull => !HasFreePocket;

        /// <summary>Side before slot: observers re-attach on either change (see HeldItemBase.ObservedPocket).</summary>
        private static void WritePocketState(HeldItemBase item, PocketSide side)
        {
            if (item.IsSpawned && item.IsOwner) item.PocketSideNet.Value = side;
            WriteHeldState(item, HeldSlot.InPocket);
        }

        private static void WriteHeldState(HeldItemBase item, HeldSlot slot)
        {
            if (!item.IsSpawned) return;
            if (!item.IsOwner)
            {
                Debug.LogError($"[HeldItemSlots] Lost ownership of '{item.name}' before writing {slot} — item will stay stuck.", item);
                return;
            }
            item.CurrentSlot.Value = slot;
            item.IsHeld.Value = slot != HeldSlot.Dropped;
        }

        public struct DropTuning
        {
            public float Distance;
            public float Impulse;
            public float AngularImpulse;
            public float SelfCollisionIgnoreDuration;
        }

    }
}