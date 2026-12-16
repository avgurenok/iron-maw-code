using Avgurenok.API;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using DG.Tweening;


namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Item size class. Drives pocket eligibility in HeldItemController:
    /// Small items can be parked in the belt pocket slot, Big items cannot
    /// and occupy the hand exclusively (no pickup/switch while holding one).
    /// </summary>
    public enum ItemSize
    {
        Small,
        Big
    }

    /// <summary>
    /// Where this item currently lives relative to its owning player.
    /// Dropped — free in the world, pickable.
    /// InHand  — equipped to CameraRoot, full procedural sway/bob active, OnUse reachable.
    /// InPocket — parked on the belt anchor, static pose, not reachable by OnUse.
    /// </summary>
    public enum HeldSlot
    {
        Dropped,
        InHand,
        InPocket,

        /// <summary>Pinned to a player's head anchor (Hat). Not part of the three-slot
        /// inventory — the item rides another transform and the hold rig is fully off.</summary>
        Worn, // appended last and never reordered: Unity serializes enums by index

        /// <summary>Hidden inside a Pouch: server-owned, hidden on every machine, the pouch drives its pose.</summary>
        Pouched,

        /// <summary>Takes a pocket but rides the head by the ear (flashlight): owner = rigid to the camera,
        /// hidden except its light; observers = head bone, no smoothing. See HeldItemBase.EarMount.</summary>
        EarMounted
    }

    /// <summary>
    /// Base class for a held item. Rigidbody is always present on the prefab but state-driven:
    /// held → kinematic, colliders off (procedural animation drives position);
    /// dropped → non-kinematic, colliders on (physics object in the world).
    /// Three-layer offset: Unity hierarchy (free), procedural local-space offsets (LateUpdate),
    /// single localPosition write: _holdOffset + SmoothDamp(_proceduralOffset → 0).
    ///
    /// Pocket support: a Small item can also be parked on a belt anchor (HeldSlot.InPocket).
    /// While pocketed, the sway/bob/rotation pipeline is skipped entirely — the item just
    /// rides the anchor's transform directly, like any other child. Switching between hand
    /// and pocket plays a short spring-eased transition (see TransitionTo).
    ///
    /// Partial: Dormancy/HeldItemBase.Dormancy.cs holds the world-item sleep mode (off the network tick,
    /// physics and scripts disabled, distance-gated colliders).
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    [RequireComponent(typeof(Rigidbody))]
    [RequireComponent(typeof(NetworkRigidbody))]
    [RequireComponent(typeof(HeldItemLayerAssigner))]
    [RequireComponent(typeof(NetworkTransform))]
    [RequireComponent(typeof(TrainRelativeSync))]
    [RequireComponent(typeof(FrozenItemState))]
    [RequireComponent(typeof(HeldItemClipDetector))]
    public abstract partial class HeldItemBase : NetworkBehaviour, IInteractable, IHoldInteractable, IBlockableInteractable, IInteractionPrompt, IGhostInteractable
    {
        // ─── Inspector ────────────────────────────────────────────────────────

        [Header("Slot")]
        [Tooltip("Big items live in the hand only — they can never be pocketed.")]
        [SerializeField] private ItemSize _itemSize = ItemSize.Small;

        public ItemSize Size => _itemSize;
        public bool IsPocketable => _itemSize == ItemSize.Small;

        [Tooltip("Kilograms. ItemWeightRules (Resources) turns it into pickup hold time, walk speed and stamina drain.")]
        [SerializeField, Min(0f)] private float _weightKg = 1f;

        public float WeightKg => _weightKg * WeightScale;

        /// <summary>Runtime weight multiplier over the prefab weight (anomalous Remnants are heavier).</summary>
        protected virtual float WeightScale => 1f;

        /// <summary>Pickup never takes a shorter hold than this, s (anomalous Remnants).</summary>
        protected virtual float MinPickupHoldSeconds => 0f;

        /// <summary>Owner, in hand: true refuses a voluntary drop/throw (forced drops still happen).</summary>
        public virtual bool RefusesVoluntaryDrop => false;

        /// <summary>Owner: called when a voluntary drop was refused, so the item can explain why.</summary>
        public virtual void OnVoluntaryDropRefused() { }

        [Header("Furnace")]
        [Tooltip("What this item is to the furnace. Edit in IRON MAW -> Balance -> Fuel Catalog, not here.")]
        [SerializeField] private FuelCategory _fuelCategory = FuelCategory.Trash;
        [Tooltip("Boiler pressure when burned (gauge scale 0-100). Meat: per piece. 0 burns for nothing (paper). " +
                 "Edit in IRON MAW -> Balance -> Fuel Catalog, not here.")]
        [SerializeField, Min(0f)] private float _fuelPressure = 1.5f;

        public FuelCategory FuelCategory => _fuelCategory;
        public float FuelPressure => _fuelPressure;

        // ─── Network State ────────────────────────────────────────────────────

        /// <summary>
        /// True while this item is equipped by a player, in either the hand or the pocket.
        /// Server and all clients can READ it; only the current owner can WRITE it.
        /// HeldItemController writes true on equip (hand or pocket) and false on drop.
        /// Used by the server-side pickup RPC to verify the item is available.
        /// Kept as a plain bool for backward compatibility — HeldSlot below carries
        /// the hand/pocket distinction for code that needs it (e.g. OnUse gating).
        /// </summary>
        public NetworkVariable<bool> IsHeld { get; } = new(
            false,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner
        );

        /// <summary>
        /// Current slot (Dropped / InHand / InPocket). Owner-written, everyone-readable —
        /// same authority model as IsHeld. Flashlight-style items should check this
        /// (via IsUsableNow) instead of IsHeld when gating OnUse, since a pocketed
        /// item must not react to use input even though IsHeld is true.
        /// </summary>
        public NetworkVariable<HeldSlot> CurrentSlot { get; } = new(
            HeldSlot.Dropped,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner
        );

        /// <summary>Never outlined from afar (aim outline only), for the item's whole life. Server sets it right after Spawn (StationHiddenLoot).</summary>
        public NetworkVariable<bool> NoWorldMark { get; } = new(
            false,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server
        );

        /// <summary>True only when actively in-hand — the only state where OnUse should fire.</summary>
        public bool IsUsableNow => CurrentSlot.Value == HeldSlot.InHand;

        /// <summary>
        /// True while the item's pose is owned by something OUTSIDE the three-slot inventory —
        /// today that means a hat on a head. Drop/Switch must refuse: the slot system doesn't own
        /// this item right now, and moving it would tear it off whatever is actually holding it. 🎩
        /// </summary>
        public bool IsSlotLocked => CurrentSlot.Value == HeldSlot.Worn;

        /// <summary>
        /// Set true by an item mid-OnUseInternal that runs a multi-second scripted sequence
        /// (e.g. Adrenalin's injection animation) and needs to block drop/switch for the
        /// duration while sway/bob keeps running normally. HeldItemController must check this
        /// alongside its own drop/switch input handlers (OnDrop / OnSwitchForward / OnSwitchBack) —
        /// this flag intentionally does NOT gate OnUse() itself, only external drop/switch requests;
        /// each item is responsible for its own re-entrancy guard against OnUse() (see Adrenalin).
        /// </summary>
        public bool IsLockedForUse { get; private set; }

        /// <summary>Item-specific code (OnUseInternal) sets this; always paired, never left true.</summary>
        protected void SetLockedForUse(bool locked) => IsLockedForUse = locked;

        // ─── Server-side grant claim ───────────────────────────────────────────
        //
        // The claim window exists because IsHeld is owner-write and lands a full round-trip after the
        // grant; without it a second request in that gap passes !IsHeld and steals the item. The state
        // lives on the ITEM (the contested resource), not on per-player controllers.
        // Server-only fields, intentionally not networked.

        private const float ServerClaimWindowSeconds = 1.5f;

        private float _serverClaimExpiry;
        private ulong _serverClaimedBy;
        private bool _serverConsumed;

        /// <summary>
        /// Server-only, one-way. The item is spoken for by a system that will despawn it later (a credited item still
        /// falling down an altar well): nobody may claim, scoop or hand it any more.
        /// </summary>
        public void Server_MarkConsumed() => _serverConsumed = true;

        public bool Server_IsConsumed => _serverConsumed;

        /// <summary>
        /// Server-only. True if this item is free to be granted to <paramref name="requesterId"/>
        /// right now — not already held, and not inside another requester's live claim window.
        /// Pure check: commit with <see cref="Server_CommitClaim"/> once every OTHER condition
        /// (reach, frozen, slot availability) has passed too.
        /// </summary>
        public bool Server_IsClaimableBy(ulong requesterId)
        {
            if (_serverConsumed || IsHeld.Value || _pouchedLocally) return false;
            return Time.time >= _serverClaimExpiry || _serverClaimedBy == requesterId;
        }

        /// <summary>
        /// Server-only. Reserves this item for <paramref name="requesterId"/> until IsHeld
        /// round-trips back. Call ONLY after the grant is actually decided — committing early
        /// would block a rival whose request is about to be rejected for another reason.
        /// </summary>
        public void Server_CommitClaim(ulong requesterId)
        {
            _serverClaimedBy = requesterId;
            _serverClaimExpiry = Time.time + ServerClaimWindowSeconds;
        }

        // ─── IInteractable ─────────────────────────────────────────────────────
        //
        // 🎯 Priority 0 — lowest of the documented tiers (Ladder=10, Door=5, Item=0).
        // A pickable item never steals E away from a ladder/door standing on top of
        // it; InteractionPredictor has a separate crouch-based override for the case
        // where the player deliberately kneels next to a buried item (see its doc).

        int IInteractable.Priority => 0;

        /// <summary>
        /// Pickable only while free. IsSpawned is required: with interest management
        /// (WorldItemInterestService) far items sit in the scene unspawned, where IsHeld reads a default false.
        /// </summary>
        bool IInteractable.CanInteract => IsSpawned && !IsHeld.Value && !_pouchedLocally;

        /// <summary>A ghost may pick any item up (its grip pays for the carry).</summary>
        GhostAction IGhostInteractable.GhostAction => GhostAction.None;

        /// <summary>
        /// Routes the pickup through the local player's HeldItemController — same
        /// ownership/eviction rules as before, just triggered by InteractionPredictor
        /// instead of a separate OverlapSphere scan.
        /// </summary>
        void IInteractable.Interact()
        {
            ResolveLocalControllerLazily();
            if (_localController != null) _localController.RequestPickup(this);
        }

        // ─── IHoldInteractable: heavy items take a hold to lift ────────────────

        /// <summary>A refused pickup stays instant so the refusal shows at once instead of after a full hold.</summary>
        float IHoldInteractable.HoldSeconds
        {
            get
            {
                ResolveLocalControllerLazily();
                if (_localController != null && _localController.EvaluatePickup(this) != PickupRefusal.None) return 0f;
                return Mathf.Max(ItemWeightRules.Instance.PickupHoldSeconds(this), MinPickupHoldSeconds);
            }
        }

        void IHoldInteractable.HoldStarted() { }
        void IHoldInteractable.HoldCanceled() { }

        string IInteractionPrompt.InteractionPrompt =>
            ((IHoldInteractable)this).HoldSeconds > 0f ? ControlHints.HoldPickUp : ControlHints.PickUp;

        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private HeldItemController _localController;

        /// <summary>
        /// "Aimable, but E would do nothing right now" — the local player's hands are full,
        /// this item is frozen, etc. Drives the greyed-out outline BEFORE the press, so the
        /// rule is learned by looking rather than by pressing and getting silence. 🩶
        /// Polled every frame by InteractionPredictor, but only for the single current target.
        /// </summary>
        bool IBlockableInteractable.IsActionBlocked
        {
            get
            {
                ResolveLocalControllerLazily();
                if (_localController == null) return false;
                return _localController.EvaluatePickup(this) != PickupRefusal.None;
            }
        }

        // Re-resolves whenever the reference goes null (player respawn kills the old one) —
        // a registry lookup for one targeted item per frame is cheaper than a stale cache bug.
        private void ResolveLocalControllerLazily()
        {
            if (_localController != null) return;
            _runtimeRegistry.Value.TryGetFirst(out _localController);
        }

        /// <summary>
        /// No outline while equipped, even during the one-frame gap before CanInteract propagates.
        /// Renderers are cached: this is polled every frame and GetComponentsInChildren allocates.
        /// </summary>
        Renderer[] IHighlightable.GetOutlineRenderers()
        {
            // Unspawned means the server hasn't shown it to this client yet; see CanInteract.
            if (!IsSpawned || IsHeld.Value || _pouchedLocally) return System.Array.Empty<Renderer>();
            if (_cachedRenderers == null) _cachedRenderers = GetComponentsInChildren<Renderer>(includeInactive: true);
            return _cachedRenderers;
        }

        // ─── Use gating ─────────────────────────────────────────────────────

        [Header("Use")]
        [Tooltip("Whether OnUse() may be called for this item. Off by default: most pickups have no active use.")]
        [SerializeField] private bool _isCanBeUsed = false;

        /// <summary>Gates both OnUse() dispatch and the use-sound. See OnUse().</summary>
        public bool IsCanBeUsed => _isCanBeUsed;

        [Tooltip("Off: the use-sound plays on press (OnUse). On: OnUse stays silent and the item plays it itself via " +
                 "PlayUseSoundNow() when the button is released (hold-to-use items such as the grapple hook).")]
        [SerializeField] private bool _useSoundOnRelease = false;

        /// <summary>Plays the use-sound now. For items with Use Sound On Release: call at the moment that counts (a real throw).</summary>
        protected void PlayUseSoundNow()
        {
            if (_isCanBeUsed) PlayAudioEverywhere(ItemAudioEvent.Use);
        }

        // ─── Audio ──────────────────────────────────────────────────────────

        [Header("Audio")]
        [SerializeField] private ItemAudio _audio = new();

        [Tooltip("Volumes and reach of this item's sounds come from Settings/Audio/AudioTuning. Tick only when THIS item must differ (a loud shot, a far horn).")]
        [SerializeField] private SfxOverride _sfxOverride = new();

        /// <summary>The AudioTuning value for one sound, replaced by this prefab's override when enabled. Subclasses call it for their own sounds.</summary>
        protected SfxTune Tune(in SfxTune baseline, float trim = 1f) =>
            _sfxOverride.Apply(ItemSoundTrim.Scale(baseline, trim));

        [Tooltip("Per-sound loudness trim against AudioTuning (1 = as tuned). For one clip that is recorded louder or quieter than the others.")]
        [SerializeField] private ItemSoundTrim _trim = new();

        /// <summary>
        /// Encapsulates pickup/use one-shot SFX for a held item: clip choice, volume,
        /// rolloff and same-hull occlusion. Modeled on PlayerFootstepAudio's occlusion
        /// resolution — a step and a pickup click are the same kind of "positional
        /// one-shot that should be muffled through the train hull" sound.
        ///
        /// Kept as a plain [Serializable] payload (not a NetworkBehaviour) — HeldItemBase
        /// is already networked, so playback/RPC dispatch lives on the outer class and
        /// this inner type only owns tuning data + the actual PlaySFX call.
        /// </summary>
        [Serializable]
        private class ItemAudio
        {
            [Tooltip("Clip played when the item enters the hand (from the ground OR a pocket).")]
            [SerializeField] private SFXType _pickupClip = SFXType.None;

            [Tooltip("Clip played on use (OnUse). Ignored if IsCanBeUsed is off.")]
            [SerializeField] private SFXType _useClip = SFXType.None;

            [Header("Throw")]
            [Tooltip("Shared clothing-friction pool, same asset PlayerJumpLandAudio uses for jumps. Clip is random from the pool for every item; volume is tuned in AudioTuning.")]
            [SerializeField, RequiredValue] private FrictionSFXLibrarySO _throwFrictionLibrary;

            [Header("Refused")]
            [Tooltip("Short 'no' — cloth rustle, grunt, dull knock. Local-only, never networked.")]
            [SerializeField] private SFXType _refusedClip = SFXType.None;

            // Volumes, reach and occlusion: Settings/Audio/AudioTuning -> HeldItems.

            private readonly Lazy<IAudioWriteService> _audioService =
                new(() => ServiceLocator.Resolve<IAudioWriteService>());

            private VoiceProximityController _proximity;
            private bool _proximityResolved;

            private static AudioTuningSO.HeldItemsSection T => AudioTuningSO.Instance.HeldItems;

            public void PlayPickup(Vector3 worldPosition, in SfxTune tune) => Play(_pickupClip, worldPosition, tune);
            public void PlayUse(Vector3 worldPosition, in SfxTune tune) => Play(_useClip, worldPosition, tune);
            public void PlayThrow(Vector3 worldPosition, in SfxTune tune) => Play(_throwFrictionLibrary.GetRandomClip(), worldPosition, tune);
            public void PlayPickupFriction(Vector3 worldPosition, in SfxTune tune) => Play(_throwFrictionLibrary.GetRandomClip(), worldPosition, tune);
            public void PlayRefused(Vector3 worldPosition, in SfxTune tune) => Play(_refusedClip, worldPosition, tune);

            private void Play(SFXType clip, Vector3 worldPosition, in SfxTune tune)
            {
                if (clip == SFXType.None) return;

                (float volume, float? lowPassCutoffHz) = ResolveOcclusion(worldPosition, tune.volume);
                _audioService.Value.PlaySFX(clip, worldPosition, volume, tune.Rolloff(lowPassCutoffHz));
            }

            // 🧱 Same single-source-of-truth pattern as PlayerFootstepAudio.ResolveOcclusion —
            // volume ducking and low-pass cutoff always travel together.
            private (float volume, float? lowPassCutoffHz) ResolveOcclusion(Vector3 sourceWorldPosition, float baseVolume)
            {
                ResolveProximityLazily();
                if (_proximity == null) return (baseVolume, null);
                if (!_proximity.TryGetSpatialState(sourceWorldPosition, out var state)) return (baseVolume, null);
                if (!state.IsOccluded) return (baseVolume, null);

                return (baseVolume * T.occludedVolumeMultiplier, T.occludedLowPassCutoffHz);
            }

            // VoiceProximityController isn't guaranteed to exist yet at Awake/Spawn time
            // for every item (spawn order varies) — resolve on first actual playback instead.
            private void ResolveProximityLazily()
            {
                if (_proximityResolved) return;
                ServiceLocator.Resolve<IRuntimeRegistry>().TryGetFirst(out _proximity);
                _proximityResolved = true;
            }
        }

        // ─── Refusal nudge ────────────────────────────────────────────────────

        [Header("Refusal nudge")]
        [Tooltip("Visual mesh root. Punched when a pickup is refused. NEVER the item root — the root carries the collider/rigidbody and is driven by the procedural hold rig.")]
        [SerializeField, RequiredValue] private Transform _visualRoot;
        [Tooltip("Positional punch of the refusal nudge, in _visualRoot local space (m).")]
        [SerializeField] private Vector3 _refusalNudgeOffset = new(0f, 0.012f, -0.022f);
        [Tooltip("Rotational punch of the refusal nudge (degrees).")]
        [SerializeField] private Vector3 _refusalNudgeRotation = new(4f, 0f, 7f);
        [Tooltip("Duration of the refusal nudge (s).")]
        [SerializeField] private float _refusalNudgeDuration = 0.26f;

        /// <summary>Visual mesh root, for purely cosmetic child poses/scale (knife animation, meat growth).</summary>
        protected Transform VisualRoot => _visualRoot;

        private Vector3 _visualBaseLocalPosition;
        private Quaternion _visualBaseLocalRotation;
        private bool _visualBasePoseCaptured;
        private Sequence _refusalNudgeTween;

        /// <summary>
        /// Local-only "no" reaction: the mesh twitches in place. Silent by design — call
        /// this on BOTH the item the player tried to take and the item already in their
        /// hand (see Owner_ReportRefusal), but only PlayRefusedSound on the actual target,
        /// or two items twitching at once means two overlapping "no" sounds hurting the
        /// player's ears for one refusal. 👋
        ///
        /// Punches the visual child, never the item root: the root owns the collider and is
        /// written every LateUpdate by the hold rig, so touching it would fight the rig and
        /// shove the collider around the world.
        /// </summary>
        public void NudgeRefused()
        {
            if (_visualRoot == null) return;

            if (!_visualBasePoseCaptured)
            {
                _visualBaseLocalPosition = _visualRoot.localPosition;
                _visualBaseLocalRotation = _visualRoot.localRotation;
                _visualBasePoseCaptured = true;
            }

            // Re-press must restart cleanly from the authored pose, not stack onto a
            // half-finished punch — otherwise mashing E slowly walks the mesh off its anchor.
            if (_refusalNudgeTween != null && _refusalNudgeTween.IsActive()) _refusalNudgeTween.Kill();
            _visualRoot.localPosition = _visualBaseLocalPosition;
            _visualRoot.localRotation = _visualBaseLocalRotation;

            float duration = Mathf.Max(0.05f, _refusalNudgeDuration);
            _refusalNudgeTween = DOTween.Sequence()
                .Join(_visualRoot.DOPunchPosition(_refusalNudgeOffset, duration, vibrato: 8, elasticity: 0.55f))
                .Join(_visualRoot.DOPunchRotation(_refusalNudgeRotation, duration, vibrato: 8, elasticity: 0.55f))
                .SetLink(gameObject);
        }

        /// <summary>
        /// The "no" sound. Kept separate from NudgeRefused — only ONE of the two items
        /// involved in a refusal should ever call this (see Owner_ReportRefusal), while
        /// BOTH should visually nudge. Calling it from both sides doubles the sound and
        /// reads as broken, not as emphasis.
        /// </summary>
        public void PlayRefusedSound() => _audio.PlayRefused(transform.position, Tune(AudioTuningSO.Instance.HeldItems.refused, _trim.refused));

        [Header("Hold position")]
        [Tooltip("Item offset in CameraRoot local space. X = right, Y = down (negative), Z = forward.")]
        [SerializeField] private Vector3 _holdOffset = new(0.25f, -0.18f, 0.45f);
        [Tooltip("Idle hold rotation (Euler, degrees) in CameraRoot local space. (0,0,0) = item root points along the camera forward. Items whose ModifyHoldPose sets its own rotation override this.")]
        [SerializeField] private Vector3 _holdRotationEuler;

        [Header("Sway — mouse rotation inertia")]
        [Tooltip("How far the item drifts sideways on yaw. 0.04–0.08.")]
        [SerializeField] private float _swayAmount = 0.055f;
        [Tooltip("How far the item tilts on pitch.")]
        [SerializeField] private float _swayAmountV = 0.035f;
        [Tooltip("Sway return speed. Lower = heavier item feel.")]
        [SerializeField] private float _swaySmoothTime = 0.04f;
        [Tooltip("Max sway displacement in meters.")]
        [SerializeField] private float _swayClamp = 0.06f;

        [Header("Forward bob — reaction to forward/backward movement")]
        [Tooltip("+Z when moving backward, -Z when moving forward. Value = max shift in meters.")]
        [SerializeField] private float _forwardBobAmount = 0.04f;
        [Tooltip("Smooth time for the forward shift.")]
        [SerializeField] private float _forwardSmoothTime = 0.05f;

        [Header("Sideward bob — reaction to lateral movement")]
        [Tooltip("Item lags behind on strafe. Max shift in meters.")]
        [SerializeField] private float _sidewardBobAmount = 0.03f;
        [Tooltip("Smooth time for the sideward shift.")]
        [SerializeField] private float _sidewardSmoothTime = 0.05f;

        [Header("Upward bob — reaction to vertical movement (jump/fall)")]
        [Tooltip("Item lags downward on jump and leads upward on fall. Max shift in meters.")]
        [SerializeField] private float _upwardBobAmount = 0.05f;
        [Tooltip("Smooth time for the upward shift. Slightly higher than forward — falling feels heavier.")]
        [SerializeField] private float _upwardSmoothTime = 0.06f;

        [Header("Bob amplify — camera bob amplification on the item")]
        [Tooltip("Item bobs slightly more than the camera. 1 = exact match, 1.4 = 40% amplification.")]
        [SerializeField] private float _bobAmplifyXY = 1.3f;
        [Tooltip("Amplification multiplier along Z (forward/backward per step).")]
        [SerializeField] private float _bobAmplifyZ = 0.6f;
        [Tooltip("Smooth time for amplified bob. Should be lower than sway.")]
        [SerializeField] private float _bobSmoothTime = 0.02f;

        [Header("Rotation smoothing")]
        [Tooltip("Rotation lag time constant (s). 0 = rigid, 0.008 = barely, 0.05 = heavy.")]
        [SerializeField] private float _rotationSmoothTime = 0.008f;

        [Header("Hand ↔ Pocket transition")]
        [Tooltip("Local-space pose on the pocket anchor (belt-mounted, no headbob influence).")]
        [SerializeField] private Vector3 _pocketLocalPosition = Vector3.zero;
        [SerializeField] private Vector3 _pocketLocalEulerAngles = Vector3.zero;
        [Tooltip("Spring frequency for the swap flight — higher = snappier, more overshoot.")]
        [SerializeField] private float _transitionSpringFrequency = 6f;
        [Tooltip("Spring damping ratio. 1 = critically damped (no overshoot), <1 = bouncy.")]
        [Range(0.2f, 1.5f)]
        [SerializeField] private float _transitionDampingRatio = 0.85f;
        [Tooltip("Transition is force-completed after this many seconds even if the spring hasn't settled — prevents a stuck item if the target anchor moves erratically.")]
        [SerializeField] private float _transitionTimeout = 0.6f;
        [Tooltip("After the spring flight hands off to Equip()/EquipToPocket(), any tiny remaining gap between the flight's last pose and the exact pinned pose is smoothed out over this many seconds instead of snapping — kills the visible micro-jolt at handoff.")]
        [SerializeField] private float _finalSettleTime = 0.06f;

        [Header("Pocket rotation lag")]
        [Tooltip("Like the in-hand rotation lag, but weaker — the belt-mounted item barely registers turning. Higher = heavier/slower catch-up.")]
        [SerializeField] private float _pocketRotationSmoothTime = 0.008f;

        [Header("Throw self-collision")]
        [Tooltip("Layer the item moves to for a moment after a throw so it doesn't push the thrower. Must not collide with the player layer in the Layer Collision Matrix.")]
        [SerializeField] private string _throwIgnoreLayerName = "DroppedItem_SelfIgnore";

        private CancellationTokenSource _throwIgnoreCts;

        private Transform _cameraRoot;
        private Transform _pocketAnchor;

        // Hand ↔ pocket transition state. While _transitionTarget != null, LateUpdate
        // skips the normal sway/bob pipeline entirely and instead springs the item's
        // WORLD position/rotation toward the target anchor. Parenting only happens
        // once the spring has settled (see TickTransition).
        // Swap feel, applied on top of the per-prefab serialized spring frequency (prefabs override field defaults).
        private const float SwapSpeedScale = 1.6f;        // overall swap speed-up
        private const float SwapRotationBoost = 1.8f;     // rotation catches up faster than position
        private const float SwapMinSpeed = 1.2f;          // m/s floor near the goal
        private const float SwapMinAngularSpeed = 540f;   // deg/s floor near the goal

        private Transform _transitionTarget;
        private bool _transitionTargetIsHand;
        private Vector3 _transitionPosVelocity;
        private float _transitionElapsed;
        private bool _isPocketed;
        private bool _pocketRigid; // ear mount: pinned to a camera anchor, no rotation lag
        private bool _transitionRigid;
        private bool _transitionHideForOwner;

        // Final settle: the tiny leftover gap between the spring flight's last pose
        // and the exact pinned pose, smoothed out additively over _finalSettleTime
        // instead of snapping at handoff. Lives on top of whatever ApplyPosition/
        // ApplyRotation/ApplyPocketRotationLag already compute — see TickFinalSettle.
        private Vector3 _settlePosOffset;
        private Vector3 _settlePosVelocity;
        private Quaternion _settleRotOffset = Quaternion.identity;
        private float _settleRotVelocity;
        private float _settleElapsed;
        private bool _isSettling;

        // Sway
        private Vector3 _swayOffset;
        private Vector3 _swayVelocity;

        // Forward / sideward / upward bob
        private float _forwardOffset;
        private float _forwardVelocity;
        private float _sidewardOffset;
        private float _sidewardVelocity;
        private float _upwardOffset;
        private float _upwardVelocity;

        // Bob amplify
        private Vector3 _lastCameraRootLocalPos;
        private Vector3 _bobOffset;
        private Vector3 _bobVelocity;

        // Rotation
        private Quaternion _smoothedRotation;

        // Final procedural offset (visible in Inspector for debugging).
        private Vector3 _proceduralOffset;

        // Cached once — RequireComponent(Rigidbody) guarantees presence.
        private Rigidbody _rigidbody;

        // Read by dormancy: a frozen item is already locked by its own system; two systems locking one Rigidbody would fight.
        private FrozenItemState _frozenItemState;

        private Vector3 _transitionPrevTargetPos;
        private Quaternion _transitionPrevTargetRot;

        public override void OnNetworkSpawn()
        {
            _frozenItemState = GetComponent<FrozenItemState>();
            _gearRenderers = GetComponentsInChildren<Renderer>(true);
            CarriedGearShadows.TagRenderers(_gearRenderers, IsHeld.Value);

            // Dormancy caches/subscriptions first: ApplyNetworkActivity below relies on them.
            InitializeDormancy();

            IsHeld.OnValueChanged += OnIsHeldChanged;

            // The spawn payload carries all variables at once, so an untouched item falls asleep immediately with no network traffic.
            ApplyNetworkActivity(atSpawn: true);
            RefreshColliderState(); // catch up for late joiners
            InitializePouchState();
            InitializeEarMountState();
            InitializeObservedPocketState();

            if (IsServer) ServerEvaluateInitialPlacementAsync(_dormancyCts.Token).Forget();
        }

        public override void OnNetworkDespawn()
        {
            IsHeld.OnValueChanged -= OnIsHeldChanged;
            ShutdownPouchState();
            ShutdownEarMountState();
            ShutdownObservedPocketState();
            ShutdownDormancy();
            RestoreLandedPlayerCollisions();

            _throwIgnoreCts?.Cancel();
            _throwIgnoreCts?.Dispose();
            _throwIgnoreCts = null;

            if (_destroyHuskOnDespawn) Destroy(gameObject);
        }

        private bool _destroyHuskOnDespawn;

        /// <summary>
        /// Server: removes the item from the world for good (furnace, altar well, cleanup behind the train). Spawned
        /// prefabs despawn with destroy. In-scene placed items must use Despawn(false) (NGO warns that destroying them
        /// misbehaves), so every machine is told first and destroys its unspawned husk in OnNetworkDespawn.
        /// </summary>
        public void Server_RemoveFromWorld()
        {
            if (!IsServer || !IsSpawned) return;
            if (!NetworkObject.InScenePlaced)
            {
                NetworkObject.Despawn(true);
                return;
            }

            // Reliable RPCs are delivered before the despawn message that follows them.
            DestroyHuskOnDespawnRpc();
            _destroyHuskOnDespawn = true;
            NetworkObject.Despawn(false);
        }

        [Rpc(SendTo.NotServer)]
        private void DestroyHuskOnDespawnRpc() => _destroyHuskOnDespawn = true;

        private Renderer[] _gearRenderers;

        // Carried items (hand, pocket) are tagged so flashlight beams skip their shadows; dropped ones cast normally.
        private void OnIsHeldChanged(bool _, bool isHeld)
        {
            CarriedGearShadows.TagRenderers(_gearRenderers, isHeld);
            RefreshColliderState();
        }


        // ─── Public API ───────────────────────────────────────────────────────

        /// <summary>
        /// Equip the item.
        /// </summary>
        /// <param name="cameraRoot">
        ///   CameraRoot transform — the eye-level object PlayerCameraController uses
        ///   for pitch / height / bob. Item is parented here to inherit all camera motion.
        /// </param>
        public void Equip(Transform cameraRoot)
        {
            // WakeForInteraction, not bare WakeUp: Activity is owner-write, so the equipping owner must declare Live itself.
            // Idempotent if already Live.
            WakeForInteraction();
            CancelTransition();
            _isPocketed = false;
            SetHiddenForOwner(false);
            _cameraRoot = cameraRoot;
            _holderPlayer = PlayerComponentsContainer.Of(cameraRoot);
            _pocketAnchor = null;

            PrepareRigidbodyForHold();

            ResolveHoldPose(out Vector3 holdPosition, out _holdLocalRotation, out _);
            transform.SetParent(_cameraRoot, worldPositionStays: false);
            transform.localPosition = holdPosition;
            transform.localRotation = _holdLocalRotation;

            ResetProceduralOffsets();
            _viewmodelHold.Reset();

            gameObject.SetActive(true);
            OnEquip();
        }

        /// <summary>
        /// Shared kinematic/collider setup for both Equip() and EquipToPocket() —
        /// the item is a held physics object either way, just parented differently.
        /// </summary>
        protected void PrepareRigidbodyForHold()
        {
            if (_rigidbody == null) _rigidbody = GetComponent<Rigidbody>();

            _rigidbody.constraints = RigidbodyConstraints.None;
            _rigidbody.interpolation = RigidbodyInterpolation.None;
            _rigidbody.collisionDetectionMode = CollisionDetectionMode.Discrete;

            // Setting velocity on a kinematic body logs warnings; flush only on the dynamic → held transition.
            if (!_rigidbody.isKinematic)
            {
                _rigidbody.linearVelocity = Vector3.zero;
                _rigidbody.angularVelocity = Vector3.zero;
                _rigidbody.isKinematic = true;
            }
            // Colliders are driven by IsHeld and distance gating, see RefreshColliderState.
        }

        /// <summary>Zeroes all procedural sway/bob state — only meaningful for the in-hand rig.</summary>
        private void ResetProceduralOffsets()
        {
            _swayOffset = Vector3.zero;
            _swayVelocity = Vector3.zero;
            _forwardOffset = 0f;
            _forwardVelocity = 0f;
            _sidewardOffset = 0f;
            _sidewardVelocity = 0f;
            _upwardOffset = 0f;
            _upwardVelocity = 0f;
            _bobOffset = Vector3.zero;
            _bobVelocity = Vector3.zero;
            _proceduralOffset = Vector3.zero;
            _lastWorldPosInit = false; // a stale last position would kick the bob on re-equip

            _lastCameraRootLocalPos = _cameraRoot.localPosition;

            // Initialize smoothed rotation to avoid a snap on the first frame.
            _smoothedRotation = _cameraRoot.rotation * _holdLocalRotation;
        }

        /// <summary>
        /// Park the item on the belt pocket anchor. Only valid for Small items —
        /// callers (HeldItemController) are responsible for checking IsPocketable
        /// before calling this; it is not re-checked here to keep this a dumb setter.
        ///
        /// Unlike Equip(), there is no procedural sway/bob — the item is a static
        /// child of the pocket anchor and just rides its transform like normal
        /// Unity hierarchy. Physics is kept kinematic/collider-off, same as in-hand.
        /// </summary>
        public void EquipToPocket(Transform pocketAnchor, bool rigid = false, bool hideForOwner = false)
        {
            if (!IsPocketable)
            {
                Debug.LogError($"[HeldItemBase] {name}: EquipToPocket called on a Big item. " +
                                "Caller must check IsPocketable before routing to the pocket slot.");
                return;
            }

            WakeForInteraction(); // see Equip
            CancelTransition();
            _isPocketed = true;
            _pocketRigid = rigid;
            _cameraRoot = null;
            _pocketAnchor = pocketAnchor;

            PrepareRigidbodyForHold();

            transform.SetParent(pocketAnchor, worldPositionStays: false);
            transform.localPosition = _pocketLocalPosition;
            transform.localRotation = Quaternion.Euler(_pocketLocalEulerAngles);

            // Initialize the lag target to the anchor's CURRENT world rotation
            // composed with the local pocket pose — avoids a snap on the first frame.
            _smoothedRotation = pocketAnchor.rotation * Quaternion.Euler(_pocketLocalEulerAngles);

            gameObject.SetActive(true);
            OnEquip();
            SetHiddenForOwner(hideForOwner && IsOwner);
        }

        /// <summary>
        /// Begin a spring-eased flight from the item's current world pose to its
        /// final resting pose on targetAnchor. Used for the hand↔pocket swap so
        /// both items feel physically displaced rather than instantly teleported.
        ///
        /// becomesHand selects both the target pose AND what happens once the
        /// spring settles:
        ///   true  → flies to CameraRoot composed with this item's own _holdOffset/
        ///           identity rotation (i.e. exactly where Equip() would place it),
        ///           then finishes via Equip(targetAnchor) — full procedural rig resumes.
        ///   false → flies to the pocket anchor's raw pose (EquipToPocket has no
        ///           offset composition need beyond what's already baked into
        ///           _pocketLocalPosition, applied only once parented at the end),
        ///           then finishes via EquipToPocket(targetAnchor).
        ///
        /// The item keeps its physics/collider state from whatever Equip variant
        /// is currently active (kinematic, colliders off) — only the transform
        /// is driven manually for the duration of the flight.
        /// </summary>
        public void TransitionTo(Transform targetAnchor, bool becomesHand, bool rigidPocket = false, bool hideForOwnerOnArrival = false)
        {
            WakeForInteraction(); // see Equip
            transform.SetParent(null, worldPositionStays: true);

            _cameraRoot = null;
            _isSettling = false;
            _transitionTarget = targetAnchor;
            _transitionTargetIsHand = becomesHand;
            _transitionRigid = rigidPocket && !becomesHand;
            _transitionHideForOwner = hideForOwnerOnArrival && !becomesHand;
            SetHiddenForOwner(false);
            _transitionPosVelocity = Vector3.zero;
            _transitionElapsed = 0f;

            _transitionPrevTargetPos = targetAnchor.position;
            _transitionPrevTargetRot = targetAnchor.rotation;
        }

        /// <summary>Backwards-compatibility overload.</summary>
        public void Equip(Transform cameraRoot, Transform playerBody)
            => Equip(cameraRoot);

        public void Unequip()
        {
            CancelTransition();
            _isPocketed = false;
            SetHiddenForOwner(false);
            OnUnequip();

            if (_rigidbody == null) _rigidbody = GetComponent<Rigidbody>();
            _rigidbody.isKinematic = false;

            // The only way back into the world, so restore the prefab's authored mode (see HeldItemBase.Dormancy.cs).
            _rigidbody.collisionDetectionMode = _authoredCollisionMode;
            _rigidbody.linearVelocity = Vector3.zero;
            _rigidbody.angularVelocity = Vector3.zero;
            // Colliders are driven by IsHeld and distance gating, see RefreshColliderState.

            transform.SetParent(null, worldPositionStays: true);
            _cameraRoot = null;
            _pocketAnchor = null;
        }

        /// <summary>
        /// Silently removes this item from its current slot without enabling physics or
        /// colliders. Used exclusively by ConsumeHandItem — the NetworkObject is about
        /// to be despawned server-side, so no physics transition is needed or wanted.
        ///
        /// ⚠️ Do NOT use for regular drop logic. Use Unequip() for that.
        /// </summary>
        internal void SilentRelease()
        {
            CancelTransition();
            _isPocketed = false;
            SetHiddenForOwner(false);
            _cameraRoot = null;
            _pocketAnchor = null;
            OnUnequip();
            // Physics and colliders stay as-is — the object is being destroyed immediately.
        }

        /// <summary>
        /// Puts the item into "held, but somebody else's transform drives it" mode: the entire
        /// LateUpdate rig (sway/bob/pocket lag/transition flight) stands down and whatever this
        /// object is parented to owns the pose outright. Used by Hat while worn. 🎩
        /// Physics is NOT touched — call PrepareRigidbodyForHold alongside it.
        /// </summary>
        protected void EnterInertHoldState()
        {
            CancelTransition();
            _isPocketed = false;
            SetHiddenForOwner(false);
            _cameraRoot = null;
            _pocketAnchor = null;
        }

        /// <summary>
        /// Fired by an item that wants to be forcibly dropped from the hand right now — e.g.
        /// Adrenalin auto-ejecting itself once its uses run out. HeldItemController is the only
        /// subscriber (it owns HeldItemSlots.DropHand); this class has no drop authority itself,
        /// it only requests it. No-op if the item isn't currently the hand occupant.
        /// </summary>
        public event Action RequestForceDrop;

        protected void RaiseRequestForceDrop() => RequestForceDrop?.Invoke();

        /// <summary>
        /// Plays the pickup SFX for this item. Call exactly once per "item newly
        /// enters the player's possession or the hand specifically" event: pickup off
        /// the ground (lands in hand or a pocket) AND Switch flying an item INTO the
        /// hand both count; the item leaving the hand for a pocket during Switch does
        /// NOT (it was already in the player's possession a moment ago).
        /// Callers: HeldItemSlots.EquipHand / EquipPocket / SwapHandWithPocket (hand side).
        ///
        /// <paramref name="fromGround"/>: true ONLY for an actual ground pickup, never
        /// for Switch — layers the shared clothing-friction one-shot (same pool as the
        /// throw sound) on top of the item's own clip, simulating the player bending
        /// down to grab it. Unconditional: fires even if the item has no _pickupClip.
        /// </summary>
        public void NotifyPickedUp(bool fromGround = false)
        {
            if (!IsSpawned || !IsOwner) return;
            PlayAudioEverywhere(ItemAudioEvent.Pickup);
            if (fromGround)
            {
                PlayAudioEverywhere(ItemAudioEvent.PickupFriction);
                CameraShake.Local(HeftShake(CameraShake.Strength.Tiny, CameraShake.Strength.Heavy), 0.4f);
            }
        }

        // 0 kg -> light, 25 kg+ -> heavy; Big items never feel lighter than halfway.
        private float HeftShake(float light, float heavy)
        {
            float heft = Mathf.Clamp01(WeightKg / 25f);
            if (_itemSize != ItemSize.Small) heft = Mathf.Max(heft, 0.5f);
            return Mathf.Lerp(light, heavy, heft);
        }

        /// <summary>
        /// Plays the throw/drop SFX for this item — the same fabric-friction pool used
        /// for the player's own jump takeoff (see FrictionSFXLibrarySO). Call exactly
        /// once per physical drop into the world. Caller: HeldItemSlots.DropItemInternal.
        /// </summary>
        public void NotifyThrown()
        {
            if (!IsSpawned || !IsOwner) return;
            PlayAudioEverywhere(ItemAudioEvent.Throw);
            CameraShake.Local(HeftShake(CameraShake.Strength.Light, CameraShake.Strength.Heavy * 1.3f), 0.45f);
        }

        private bool _suppressNextUseSound;

        /// <summary>
        /// Call from within OnUseInternal to make THIS OnUse() call fully silent — no use-sound
        /// plays, even though OnUse() still ran. Self-clearing: only affects the current call,
        /// never leaks into the next. For items that can become fully inert (e.g. Adrenalin with
        /// zero uses left) and need OnUse() to be a true no-op, sound included.
        /// </summary>
        protected void SuppressUseSoundOnce() => _suppressNextUseSound = true;

        /// <summary>
        /// Sealed use dispatcher — DO NOT override. Item-specific behavior goes in
        /// OnUseInternal(). This wrapper is the only thing allowed to decide whether
        /// the use-sound plays, which is what guarantees every IsCanBeUsed item makes
        /// a sound on use without each subclass having to remember to call it.
        /// </summary>
        public void OnUse()
        {
            if (!_isCanBeUsed) return;
            OnUseInternal();

            bool suppressed = _suppressNextUseSound;
            _suppressNextUseSound = false;
            if (!suppressed && !_useSoundOnRelease) PlayAudioEverywhere(ItemAudioEvent.Use);
        }

        public virtual void OnAltUse() { }

        /// <summary>RMB / Q released while this item is in the owner's hand. Hold-to-alt-use items cancel here.</summary>
        public virtual void OnAltUseReleased() { }

        /// <summary>Owner, in hand: true mutes RMB, the wheel and drop (LMB still works). The fresh manual uses it.</summary>
        public virtual bool BlocksItemInput => false;

        // ─── Key hints (HeldItemHintCaption, bottom-right while in hand) ──────────

        /// <summary>LMB line, shown only while IsCanBeUsed. Short: "LMB  TOGGLE".</summary>
        protected virtual string UseHint => null;

        /// <summary>RMB line, independent of IsCanBeUsed (OnAltUse is not gated by it).</summary>
        protected virtual string AltUseHint => null;

        protected virtual string DropHint => ControlHints.Drop;

        private string _hintUse, _hintAlt, _hintDrop, _hintText;

        /// <summary>The hand hint block (use, alt use, drop), cached until a line changes. Empty when nothing applies.</summary>
        public string ControlsHint
        {
            get
            {
                string use = _isCanBeUsed ? UseHint : null;
                string alt = AltUseHint;
                string drop = IsSlotLocked || IsLockedForUse ? null : DropHint;
                if (_hintText != null && use == _hintUse && alt == _hintAlt && drop == _hintDrop) return _hintText;

                _hintUse = use;
                _hintAlt = alt;
                _hintDrop = drop;
                var lines = new System.Collections.Generic.List<string>(3);
                if (!string.IsNullOrEmpty(use)) lines.Add(use);
                if (!string.IsNullOrEmpty(alt)) lines.Add(alt);
                if (!string.IsNullOrEmpty(drop)) lines.Add(drop);
                return _hintText = string.Join("\n", lines);
            }
        }

        /// <summary>
        /// Owner, on a hand drop (G): the item may land somewhere else than in front of the camera (a thrown grapple
        /// hook drops where its head is), with its own velocity. False: the usual drop.
        /// </summary>
        public virtual bool TryGetDropOverride(out Pose pose, out Vector3 velocity)
        {
            pose = default;
            velocity = default;
            return false;
        }

        /// <summary>LMB released while this item is in the owner's hand. Hold-to-use items cancel or finish here.</summary>
        public virtual void OnUseReleased() { }

        /// <summary>Override this instead of OnUse() to add item-specific use behavior.</summary>
        protected virtual void OnUseInternal() { }

        /// <summary>Which one-shot ItemAudio should play — kept as an enum instead of a bool now that a third case (Throw) exists.</summary>
        private enum ItemAudioEvent { Pickup, Use, Throw, PickupFriction }

        // 🔊 Owner plays locally first (NotMe RPCs skip the sender), same pattern as
        // PlayerFootstepAudio.RequestStep — avoids a round-trip echo for the local player.
        private void PlayAudioEverywhere(ItemAudioEvent audioEvent)
        {
            Vector3 position = transform.position;
            PlayAudioLocal(audioEvent, position);
            PlayAudioRpc(audioEvent, position);
        }

        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Owner)]
        private void PlayAudioRpc(ItemAudioEvent audioEvent, Vector3 worldPosition) => PlayAudioLocal(audioEvent, worldPosition);

        private void PlayAudioLocal(ItemAudioEvent audioEvent, Vector3 worldPosition)
        {
            switch (audioEvent)
            {
                case ItemAudioEvent.Pickup: _audio.PlayPickup(worldPosition, Tune(AudioTuningSO.Instance.HeldItems.pickup, _trim.pickup)); break;
                case ItemAudioEvent.Use: _audio.PlayUse(worldPosition, Tune(AudioTuningSO.Instance.HeldItems.use, _trim.use)); break;
                case ItemAudioEvent.Throw: _audio.PlayThrow(worldPosition, Tune(AudioTuningSO.Instance.HeldItems.throwItem, _trim.throwItem)); break;
                case ItemAudioEvent.PickupFriction: _audio.PlayPickupFriction(worldPosition, Tune(AudioTuningSO.Instance.HeldItems.pickupFriction, _trim.pickupFriction)); break;
            }
        }

        // ─── LateUpdate ───────────────────────────────────────────────────────
        //
        // Runs after PlayerCameraController.LateUpdate(), which has already written
        // CameraRoot.localPosition (bob + height) and localRotation (pitch).
        // Script Execution Order: HeldItemBase must be BELOW PlayerCameraController.

        private void LateUpdate()
        {
            // A lying item runs LateUpdate only until rest is detected; then it disables itself and costs nothing.
            TickRestDetection();
            if (TickObservedPocket()) return;

            // Mid-swap flight takes over the transform entirely — skip both the
            // normal in-hand rig and the pocket rig while it runs.
            if (_transitionTarget != null)
            {
                TickTransition();
                return;
            }

            if (_isPocketed)
            {
                // Rigid still rewrites the base pose every frame: the settle below multiplies onto it, and on a
                // stale rotation those offsets accumulate into a permanent counter-tilt.
                if (_pocketRigid) transform.localRotation = Quaternion.Euler(_pocketLocalEulerAngles);
                else ApplyPocketRotationLag();
                // Position-only settle is hand-exclusive — see TickFinalSettlePosition's
                // doc for why applying it to the pocket's hard-pinned localPosition
                // causes the item to drift away from the belt over time.
                if (_isSettling) TickFinalSettleRotation();
                TickSettleLifetime();
                return;
            }

            if (_cameraRoot == null) return;

            TickSway();
            TickDirectionalBob();
            TickBobAmplify();
            ApplyPosition();
            ApplyRotation();
            if (_isSettling)
            {
                TickFinalSettlePosition();
                TickFinalSettleRotation();
            }
            TickSettleLifetime();

            _lastCameraRootLocalPos = _cameraRoot.localPosition;

            // Sway/bob is simulated every frame but shown only on retro ticks, relative to CameraRoot so the camera stays smooth.
            if (RetroAnimationClock.StepViewmodel)
                _viewmodelHold.Apply(transform, null, RetroAnimationClock.Ticked);
        }

        private RetroPoseHold _viewmodelHold;

        // ─── Hand ↔ Pocket transition ──────────────────────────────────────────
        //
        // Critically-damped (or slightly under-damped) spring toward the target
        // anchor's current world pose. Re-evaluated every frame so a moving target
        // (player turning, walking) is tracked rather than chased toward a stale point.

        private void TickTransition()
        {
            if (_transitionTarget == null) // target may vanish (disconnect mid-switch)
            {
                CancelTransition();
                return;
            }

            _transitionElapsed += Time.deltaTime;

            // 1) Transport the item by the target's frame delta (as TrainRelativeSync.ApplyAnchorDeltaToRigidbody does),
            // so the spring below only closes a small static remainder instead of chasing a moving point.
            Vector3 targetPos = _transitionTarget.position;
            Quaternion targetRot = _transitionTarget.rotation;

            Vector3 posDelta = targetPos - _transitionPrevTargetPos;
            Quaternion rotDelta = targetRot * Quaternion.Inverse(_transitionPrevTargetRot);
            Vector3 rotContribution =
                (_transitionPrevTargetPos + rotDelta * (transform.position - _transitionPrevTargetPos))
                - transform.position;

            transform.position += posDelta + rotContribution;
            transform.rotation = rotDelta * transform.rotation;

            _transitionPrevTargetPos = targetPos;
            _transitionPrevTargetRot = targetRot;

            // 2) Spring toward the final local pose.
            (Vector3 targetLocalPos, Quaternion targetLocalRot) = GetTransitionTargetLocalPose();
            Vector3 currentLocalPos = _transitionTarget.InverseTransformPoint(transform.position);
            Quaternion currentLocalRot = Quaternion.Inverse(_transitionTarget.rotation) * transform.rotation;

            float dt = Time.deltaTime;
            Vector3 newLocalPos = SpringDamp(
                currentLocalPos, targetLocalPos, ref _transitionPosVelocity,
                _transitionSpringFrequency * SwapSpeedScale, _transitionDampingRatio, dt);

            // Position: the spring crawls asymptotically near the goal, so guarantee a minimum approach speed.
            Vector3 toGoal = targetLocalPos - newLocalPos;
            float goalDist = toGoal.magnitude;
            if (goalDist > 1e-5f)
            {
                float minStep = Mathf.Min(goalDist, SwapMinSpeed * dt);
                float springStep = Vector3.Distance(newLocalPos, currentLocalPos);
                if (springStep < minStep && Vector3.Dot(newLocalPos - currentLocalPos, toGoal) >= 0f)
                    newLocalPos += toGoal / goalDist * (minStep - springStep);
            }

            // Rotation: exponential catch-up (faster than the position spring) with a minimum angular speed floor,
            // so the item keeps following the turning wrist instead of crawling in the last degrees.
            float rotAngle = Quaternion.Angle(currentLocalRot, targetLocalRot);
            float rotFraction = 1f - Mathf.Exp(-_transitionSpringFrequency * SwapSpeedScale * SwapRotationBoost * dt);
            float rotStep = Mathf.Max(rotAngle * rotFraction, Mathf.Min(rotAngle, SwapMinAngularSpeed * dt));
            Quaternion newLocalRot = rotAngle > 1e-4f
                ? Quaternion.Slerp(currentLocalRot, targetLocalRot, rotStep / rotAngle)
                : targetLocalRot;

            transform.position = _transitionTarget.TransformPoint(newLocalPos);
            transform.rotation = _transitionTarget.rotation * newLocalRot;

            float posError = Vector3.Distance(newLocalPos, targetLocalPos);
            float angleError = Quaternion.Angle(newLocalRot, targetLocalRot);
            bool settled = posError < 0.02f && angleError < 3f && _transitionPosVelocity.sqrMagnitude < 0.04f;
            bool timedOut = _transitionElapsed >= _transitionTimeout;

            if (settled || timedOut)
                CompleteTransition();
        }

        private (Vector3 position, Quaternion rotation) GetTransitionTargetLocalPose()
        {
            if (!_transitionTargetIsHand) return (Vector3.zero, Quaternion.identity);
            ResolveHoldPose(out Vector3 position, out Quaternion rotation, out _);
            return (position, rotation);
        }

        private void CompleteTransition()
        {
            Transform target = _transitionTarget;
            bool becomesHand = _transitionTargetIsHand;
            _transitionTarget = null;

            // Snapshot the flight's last pose BEFORE handoff — Equip()/EquipToPocket()
            // immediately overwrite transform.position/rotation via SetParent + the
            // exact pinned local pose, so this is the only chance to measure the gap.
            Vector3 preHandoffPos = transform.position;
            Quaternion preHandoffRot = transform.rotation;

            if (becomesHand)
                Equip(target);
            else
                EquipToPocket(target, _transitionRigid, _transitionHideForOwner);

            BeginFinalSettle(preHandoffPos, preHandoffRot);
        }

        /// <summary>
        /// Captures the gap between where the spring flight left off and where
        /// Equip()/EquipToPocket() just pinned the item, then primes the settle
        /// offset to smooth that gap away over _finalSettleTime instead of letting
        /// it read as a snap. See TickFinalSettlePosition/Rotation for the decay.
        ///
        /// Position gap is converted into the NEW parent's local space (not left
        /// in world space) — TickFinalSettlePosition adds it to localPosition every
        /// frame, and only a local-space vector is meaningful there. For the hand
        /// this also means the offset rides along correctly even as the player turns
        /// mid-settle, instead of pointing in a now-stale world direction.
        /// </summary>
        private void BeginFinalSettle(Vector3 preHandoffPos, Quaternion preHandoffRot)
        {
            Vector3 worldPosGap = preHandoffPos - transform.position;
            _settlePosOffset = transform.parent != null
                ? transform.parent.InverseTransformVector(worldPosGap)
                : worldPosGap;

            _settleRotOffset = Quaternion.Inverse(transform.rotation) * preHandoffRot;
            _settlePosVelocity = Vector3.zero;
            _settleRotVelocity = 0f;
            _settleElapsed = 0f;
            _isSettling = _finalSettleTime > 0f
                       && (_settlePosOffset.sqrMagnitude > 0.000001f
                           || Quaternion.Angle(Quaternion.identity, _settleRotOffset) > 0.01f);
        }

        private void CancelTransition()
        {
            _transitionTarget = null;
            _isSettling = false;
        }

        /// <summary>
        /// Smoothly bleeds off the leftover POSITION gap captured in BeginFinalSettle.
        /// Hand-only: ApplyPosition() rewrites transform.localPosition from scratch
        /// every frame (_holdOffset + procedural offsets), so adding this on top of
        /// localPosition is naturally "absorbed" — it never accumulates drift even
        /// while CameraRoot keeps moving, because next frame's ApplyPosition starts
        /// fresh from _holdOffset again.
        ///
        /// NEVER call this for the pocket: EquipToPocket only sets localPosition
        /// ONCE — there's no per-frame rewrite to absorb a world-space nudge, so an
        /// offset applied via transform.position there permanently corrupts
        /// localPosition and the item drifts away as the (moving) pocket anchor
        /// keeps carrying that stale local offset along with it. That was the bug:
        /// the bigger _finalSettleTime, the more frames of accumulated drift before
        /// the offset decayed to zero. Position in the pocket is hard-pinned by
        /// design — only rotation gets a settle there (see TickFinalSettleRotation).
        /// </summary>
        private void TickFinalSettlePosition()
        {
            _settlePosOffset = Vector3.SmoothDamp(
                _settlePosOffset, Vector3.zero, ref _settlePosVelocity, _finalSettleTime);
            transform.localPosition += _settlePosOffset;
        }

        /// <summary>
        /// Smoothly bleeds off the leftover ROTATION gap captured in BeginFinalSettle.
        /// Safe for both hand and pocket — rotation is written as a world-space
        /// quaternion multiply on top of whatever ApplyRotation/ApplyPocketRotationLag
        /// already computed, and doesn't interact with localPosition at all.
        /// </summary>
        private void TickFinalSettleRotation()
        {
            float angle = Quaternion.Angle(Quaternion.identity, _settleRotOffset);
            if (angle <= 0.01f) return;

            float smoothed = Mathf.SmoothDampAngle(angle, 0f, ref _settleRotVelocity, _finalSettleTime);
            _settleRotOffset = Quaternion.Slerp(Quaternion.identity, _settleRotOffset, smoothed / angle);
            transform.rotation = transform.rotation * _settleRotOffset;
        }

        /// <summary>
        /// Advances the settle timer and disables it once the tracked gap(s) have
        /// decayed below a visible threshold, or after a timeout. Position is only
        /// part of the decay check while in-hand — the pocket never ticks
        /// TickFinalSettlePosition, so _settlePosOffset there never shrinks and
        /// would otherwise force every pocket settle to run until timeout.
        /// </summary>
        private void TickSettleLifetime()
        {
            if (!_isSettling) return;

            _settleElapsed += Time.deltaTime;

            float angle = Quaternion.Angle(Quaternion.identity, _settleRotOffset);
            bool positionSettled = _isPocketed || _settlePosOffset.sqrMagnitude < 0.000001f;
            bool decayed = positionSettled && angle < 0.01f;
            bool timedOut = _settleElapsed >= _finalSettleTime * 4f;
            if (decayed || timedOut)
                _isSettling = false;
        }

        /// <summary>
        /// Semi-implicit Euler integration of a damped harmonic oscillator.
        /// Frequency in Hz (oscillations/sec if undamped), dampingRatio: 1 = critical, &lt;1 = bouncy.
        /// Stable for any dt — unlike naive spring integration this won't blow up on lag spikes.
        /// </summary>
        private static Vector3 SpringDamp(
            Vector3 current, Vector3 target, ref Vector3 velocity,
            float frequency, float dampingRatio, float dt)
        {
            float angularFreq = 2f * Mathf.PI * frequency;
            Vector3 displacement = current - target;

            float f = 1f + 2f * dt * dampingRatio * angularFreq;
            float oo = angularFreq * angularFreq;
            float hoo = dt * oo;
            float detInv = 1f / (f + dt * hoo);
            Vector3 detX = f * displacement + dt * velocity;
            Vector3 detV = velocity + hoo * -displacement;

            Vector3 newDisplacement = detX * detInv;
            velocity = detV * detInv;

            return target + newDisplacement;
        }

        // ─── Sway ─────────────────────────────────────────────────────────────
        //
        // Mouse-rotation inertia: item "lags behind" the camera.
        // Implemented as a local-space offset on CameraRoot.
        // Delta source: differentiate world rotation of CameraRoot each frame
        // instead of reading Input.GetAxis — respects sensitivity, axis inversion, etc.

        private Quaternion _lastCameraWorldRot;
        private bool _lastCameraWorldRotInit;

        private void TickSway()
        {
            if (!_lastCameraWorldRotInit)
            {
                _lastCameraWorldRot = _cameraRoot.rotation;
                _lastCameraWorldRotInit = true;
            }

            // Per-frame rotation delta in world space.
            Quaternion delta = _cameraRoot.rotation * Quaternion.Inverse(_lastCameraWorldRot);
            _lastCameraWorldRot = _cameraRoot.rotation;

            // Convert to angle-axis (small angles per frame — no gimbal lock).
            delta.ToAngleAxis(out float angle, out Vector3 axis);
            if (angle > 180f) angle -= 360f;     // short arc

            // Project onto CameraRoot local axes.
            Vector3 localAxis = _cameraRoot.InverseTransformDirection(axis);
            float yawDelta = localAxis.y * angle;   // Y rotation = horizontal
            float pitchDelta = localAxis.x * angle; // X rotation = vertical

            // Sway target: item moves AGAINST the rotation direction (inertia).
            Vector3 targetSway = new Vector3(
                -yawDelta * _swayAmount,
                -pitchDelta * _swayAmountV,
                 0f
            );
            targetSway = Vector3.ClampMagnitude(targetSway, _swayClamp);

            // Add impulse to offset, then smoothly return to zero.
            _swayOffset = Vector3.SmoothDamp(
                _swayOffset + targetSway * (1f - Mathf.Exp(-Time.deltaTime / 0.016f)),
                Vector3.zero,
                ref _swayVelocity,
                _swaySmoothTime
            );
        }

        // ─── Directional bob — forward / sideward / upward ───────────────────
        //
        // All three axes share one world position delta from CameraRoot — no per-axis desync.
        //
        // Forward:  dot with _cameraRoot.forward → item pushes in (Z–) when moving forward.
        // Sideward: dot with horizontal right (pitch-excluded) → item lags opposite to strafe.
        // Upward:   dot with Vector3.up (world vertical) → item lags down on jump, leads on fall.

        private Vector3 _lastWorldPos; // CameraRoot position in _lastBobSpace's frame (world when null)
        private Transform _lastBobSpace;
        private bool _lastWorldPosInit;
        private PlayerComponentsContainer _holderPlayer; // set on Equip (owner viewmodel only)

        /// <summary>Car the holder rides (owner-side anchor), or null.</summary>
        private Transform RiddenCar()
        {
            TrainPassenger passenger = _holderPlayer != null ? _holderPlayer.TrainPassenger : null;
            TrainCarAnchor anchor = passenger != null ? passenger.CurrentAnchor : null;
            return anchor != null ? anchor.transform : null;
        }

        private void TickDirectionalBob()
        {
            // On the train the carry is not the player's own motion: measure in the ridden car's frame. In world space a
            // fast train pushed the item into the body looking forward and out of it looking back (the FP hand followed).
            Transform space = RiddenCar();
            Vector3 here = space != null ? space.InverseTransformPoint(_cameraRoot.position) : _cameraRoot.position;
            if (!_lastWorldPosInit || space != _lastBobSpace)
            {
                _lastWorldPos = here;
                _lastBobSpace = space;
                _lastWorldPosInit = true;
            }

            Vector3 worldDelta = here - _lastWorldPos;
            if (space != null) worldDelta = space.TransformVector(worldDelta);
            if (WorldOrigin.IsJump(worldDelta)) worldDelta = Vector3.zero; // rebase/teleport: no sway kick
            _lastWorldPos = here;

            float dt = Time.deltaTime > 0f ? Time.deltaTime : 1f / 60f;

            // ── Forward ──────────────────────────────────────────────────────
            float forwardSpeed = Vector3.Dot(worldDelta, _cameraRoot.forward) / dt;
            float targetForward = -Mathf.Clamp(forwardSpeed, -5f, 5f) / 5f * _forwardBobAmount;
            _forwardOffset = Mathf.SmoothDamp(
                _forwardOffset, targetForward, ref _forwardVelocity, _forwardSmoothTime);

            // ── Sideward ─────────────────────────────────────────────────────
            // Use horizontal right (exclude pitch) to avoid a false vertical component when looking down.
            Vector3 flatRight = Vector3.ProjectOnPlane(_cameraRoot.right, Vector3.up).normalized;
            float sidewardSpeed = Vector3.Dot(worldDelta, flatRight) / dt;
            float targetSideward = -Mathf.Clamp(sidewardSpeed, -5f, 5f) / 5f * _sidewardBobAmount;
            _sidewardOffset = Mathf.SmoothDamp(
                _sidewardOffset, targetSideward, ref _sidewardVelocity, _sidewardSmoothTime);

            // ── Upward ───────────────────────────────────────────────────────
            // World vertical — we care about body vertical speed, not camera look direction.
            float verticalSpeed = Vector3.Dot(worldDelta, Vector3.up) / dt;
            float targetUpward = -Mathf.Clamp(verticalSpeed, -12f, 12f) / 12f * _upwardBobAmount;
            _upwardOffset = Mathf.SmoothDamp(
                _upwardOffset, targetUpward, ref _upwardVelocity, _upwardSmoothTime);
        }

        // ─── Bob amplify ──────────────────────────────────────────────────────
        //
        // CameraRoot already bobs from headbob (PlayerCameraController writes localPosition).
        // Item amplifies that motion by _bobAmplifyXY to give a sense of weight.
        // Delta of CameraRoot.localPosition per frame = bob vector; multiply and smooth.

        private void TickBobAmplify()
        {
            Vector3 bobDelta = _cameraRoot.localPosition - _lastCameraRootLocalPos;

            // Amplify XY (vertical + horizontal bob), Z uses a separate multiplier.
            Vector3 amplified = new Vector3(
                bobDelta.x * _bobAmplifyXY,
                bobDelta.y * _bobAmplifyXY,
                bobDelta.z * _bobAmplifyZ
            );

            // SmoothDamp adds inertia — item slightly lags behind the camera.
            _bobOffset = Vector3.SmoothDamp(
                _bobOffset + amplified,
                Vector3.zero,
                ref _bobVelocity,
                _bobSmoothTime
            );
        }

        // ─── Apply ────────────────────────────────────────────────────────────

        private void ApplyPosition()
        {
            // Directional bob maps to CameraRoot local axes:
            // forward → Z, sideward → X (inverted), upward → Y.
            Vector3 directional = new Vector3(_sidewardOffset, _upwardOffset, _forwardOffset);

            _proceduralOffset = _swayOffset + directional + _bobOffset;

            ResolveHoldPose(out Vector3 holdPosition, out _holdLocalRotation, out _holdSwayScale);
            transform.localPosition = holdPosition + _proceduralOffset * _holdSwayScale;
        }

        private void ApplyRotation()
        {
            // The lag is sway too: a pose that holds still must also turn with the camera.
            ApplyRotationLag(_cameraRoot.rotation * _holdLocalRotation, _rotationSmoothTime * _holdSwayScale);
        }

        // Written by ApplyPosition, read by ApplyRotation in the same frame.
        private Quaternion _holdLocalRotation = Quaternion.identity;
        private float _holdSwayScale = 1f;

        /// <summary>
        /// Authored in-hand pose in CameraRoot space without sway: observed bodies rebuild big items from it. Without the
        /// held action: bodies take that from HeldAction in body terms.
        /// </summary>
        public void GetHoldPose(out Vector3 localPosition, out Quaternion localRotation) =>
            ResolveHoldPose(out localPosition, out localRotation, out _, includeAction: false);

        private void ResolveHoldPose(out Vector3 position, out Quaternion rotation, out float swayScale, bool includeAction = true)
        {
            position = _holdOffset;
            rotation = Quaternion.Euler(_holdRotationEuler);
            swayScale = 1f;
            ModifyHoldPose(ref position, ref rotation, ref swayScale);
            if (includeAction) HeldAction?.ApplyFirstPerson(ref position, ref rotation, ref swayScale);
        }

        /// <summary>
        /// Procedural action timeline (HeldActionClipSO): a shot, a cut, a puff. Null for items without one. The viewmodel
        /// pose comes from it here, the observed body's from PlayerBodyAnimator.
        /// </summary>
        public HeldActionRunner HeldAction { get; protected set; }

        /// <summary>World point a Target-anchored action reaches for (a teammate's chest); false = no target.</summary>
        public virtual bool TryGetHeldActionTarget(out Vector3 worldPoint)
        {
            worldPoint = default;
            return false;
        }

        /// <summary>
        /// In-hand pose in CameraRoot space, recomputed every frame on top of the authored _holdOffset
        /// (a sheet raised to the eyes). swayScale damps sway/bob for poses that must hold still.
        /// </summary>
        protected virtual void ModifyHoldPose(ref Vector3 localPosition, ref Quaternion localRotation, ref float swayScale) { }

        /// <summary>
        /// Weaker counterpart to ApplyRotation — the belt-mounted item barely lags
        /// behind the player's turning, unlike the hand which sways noticeably.
        /// Position stays hard-pinned to the pocket anchor (set once in EquipToPocket);
        /// only rotation is allowed to trail, via the same ApplyRotationLag math.
        /// </summary>
        private void ApplyPocketRotationLag()
        {
            if (_pocketAnchor == null) return;

            Quaternion target = _pocketAnchor.rotation * Quaternion.Euler(_pocketLocalEulerAngles);
            ApplyRotationLag(target, _pocketRotationSmoothTime);
        }

        /// <summary>
        /// Shared rotation-lag math: smoothly chases a target world rotation,
        /// taking the short arc. Used for the in-hand rig (full strength, chasing
        /// CameraRoot) and the pocket rig (weaker, chasing the pocket anchor) —
        /// see ApplyRotation and ApplyPocketRotationLag.
        /// </summary>
        private void ApplyRotationLag(Quaternion target, float smoothTime)
        {
            // Short arc.
            if (Quaternion.Dot(_smoothedRotation, target) < 0f)
                target = new Quaternion(-target.x, -target.y, -target.z, -target.w);

            // Plain exponential chase, no velocity: SmoothDampAngle restarted from 0 every frame kept its velocity, so the
            // item went on turning a few frames after the camera stopped. 0 = rigid.
            float dt = Time.deltaTime;
            if (smoothTime <= 0f || dt <= 0f || Quaternion.Angle(_smoothedRotation, target) < 0.001f)
                _smoothedRotation = target;
            else
                _smoothedRotation = Quaternion.Slerp(_smoothedRotation, target, 1f - Mathf.Exp(-dt / smoothTime));
            transform.rotation = _smoothedRotation;
        }

        /// <summary>
        /// World items live on WorldItem rather than Default, which doesn't collide with players, so items never
        /// push the player capsule or act as a step. Only Default-layer children are moved; prefabs stay untouched.
        /// </summary>
        private void MoveToWorldItemLayer()
        {
            int worldItem = LayerMask.NameToLayer(WorldItemLayerName);
            if (worldItem == -1)
            {
                Debug.LogError($"[HeldItemBase] Layer '{WorldItemLayerName}' not found (AgentScripts/SetupWorldItemLayer.cs).");
                return;
            }
            foreach (Transform t in GetComponentsInChildren<Transform>(includeInactive: true))
                if (t.gameObject.layer == 0) t.gameObject.layer = worldItem;
        }

        private const string WorldItemLayerName = "WorldItem";

        public void IgnoreThrowerBriefly(float duration)
        {
            int ignoreLayer = LayerMask.NameToLayer(_throwIgnoreLayerName);
            if (ignoreLayer == -1)
            {
                Debug.LogError($"[HeldItemBase] Layer '{_throwIgnoreLayerName}' not found.");
                return;
            }

            int groundLayer = gameObject.layer; // already reset to the world layer at this point
            SetLayerRecursive(gameObject, ignoreLayer);

            _throwIgnoreCts?.Cancel();
            _throwIgnoreCts = new CancellationTokenSource();
            RestoreLayerAfterDelay(groundLayer, duration, _throwIgnoreCts.Token).Forget();
        }

        private async UniTaskVoid RestoreLayerAfterDelay(int groundLayer, float duration, CancellationToken token)
        {
            bool wasCanceled = await UniTask.Delay(TimeSpan.FromSeconds(duration), cancellationToken: token).SuppressCancellationThrow();
            if (wasCanceled || this == null) return;
            SetLayerRecursive(gameObject, groundLayer);
        }

        private static void SetLayerRecursive(GameObject root, int layer)
        {
            root.layer = layer;
            foreach (Transform child in root.transform)
                SetLayerRecursive(child.gameObject, layer);
        }

        // ─── Virtual hooks ────────────────────────────────────────────────────

        protected virtual void OnEquip() { }
        protected virtual void OnUnequip() { }
    }
}