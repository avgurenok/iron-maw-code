using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// A wearable head item. Every hat-specific rule lives here — the three-slot inventory
    /// knows nothing about wearing, and HeldItemBase's procedural hold rig stands down
    /// completely while the hat sits on a head (see EnterInertHoldState). 🎩
    ///
    /// ─── THE invariant ─────────────────────────────────────────────────────────────
    /// A worn hat is in NO slot, and a slotted hat is NOT worn. Exactly one system owns an
    /// item's pose at any moment. Violating this is what let Switch tear a hat off a head and
    /// Drop throw it while every remote client still rendered it worn — so the hand/pocket
    /// slot is emptied (HeldItemController.ReleaseFromSlots) BEFORE the wear state is written,
    /// and CurrentSlot == Worn slot-locks the item on the way back (HeldItemBase.IsSlotLocked).
    ///
    /// ─── Network model ─────────────────────────────────────────────────────────────
    /// One owner-written NetworkVariable carries the whole feature: WearerObjectId, the
    /// NetworkObjectId of the player whose head this hat is on (0 = not worn). Every client
    /// reacts to it identically by PARENTING the hat to that player's head anchor — nothing
    /// about the transform is replicated while worn, so it costs zero bandwidth and can't
    /// jitter. TrainRelativeSync is told to stand down (NotifyWorn) so its observer path
    /// doesn't fight the parenting, which also keeps NetworkTransform switched off.
    ///
    /// ─── Where it sits, and who sees it ────────────────────────────────────────────
    /// The head anchor lives on the HEAD BONE on every client, owner included (moved there
    /// by PlayerBodyAnimator in Awake) — one pose source, no camera involved, so the hat is
    /// on the same bone everywhere. The wearer's own copy is shadow-only, like their body;
    /// that is also why a worn hat never gets HeldItemLayerAssigner / HeldItemClipDetector.
    ///
    /// ─── Why not NetworkObject parenting ───────────────────────────────────────────
    /// AutoObjectParentSync is already false project-wide for held items (TrainRelativeSync
    /// sets it in OnNetworkSpawn) — every client re-derives the visual parent from replicated
    /// STATE rather than from a replicated parent message. Hats follow the same rule, so a
    /// late joiner gets the correct result from OnNetworkSpawn alone, with no extra traffic.
    ///
    /// ─── Audio ─────────────────────────────────────────────────────────────────────
    /// No RPC: the NetworkVariable change IS the network event and it fires on every client.
    /// The only case that must stay quiet is the initial state replay on spawn/late join —
    /// hence the `silent` flag threaded through the attach/detach path.
    /// </summary>
    public class Hat : HeldItemBase, IShopDescribed
    {
        // Outlined from afar: tools, hats, harpoon, adrenalin and coal only; Remnants must be searched for.
        protected override bool IsWorldMarkable => true;

        /// <summary>Sentinel for "on nobody's head". NetworkObjectIds start at 1, so 0 is safe.</summary>
        public const ulong NoWearer = 0;

        // How long the granted client waits for ownership to actually land before giving up.
        // The competing-request claim window itself now lives on HeldItemBase
        // (Server_IsClaimableBy / Server_CommitClaim) — every pickup path shares it.
        private const float OwnershipWaitSeconds = 2f;

        [Header("🎩 Wear pose")]
        [Tooltip("Local pose on the head anchor. Same values on every client; edit only here.")]
        [SerializeField] private Vector3 _wearLocalPosition = Vector3.zero;
        [SerializeField] private Vector3 _wearLocalEulerAngles = Vector3.zero;

        [Header("🎩 Wear from world")]
        [Tooltip("Max distance at which the SERVER allows wearing the hat straight off the ground. Keep slightly above InteractionPredictor._castDistance.")]
        [SerializeField] private float _maxWearFromWorldDistance = 3.5f;

        [Header("🎩 Shop and perk")]
        [Tooltip("Name on a shop display.")]
        [SerializeField] private string _shopTitle = "HAT";
        [Tooltip("What the perk does, in the machine's voice, no numbers.")]
        [SerializeField] private string _shopDescription = string.Empty;
        [Tooltip("Small bonus while worn.")]
        [SerializeField] private HatPerks _perks = new();

        [Header("🎩 Wear audio")]
        [Tooltip("Put-on sound pool. Everyone hears it as a reaction to the NetworkVariable change; no separate RPC needed.")]
        [SerializeField] private SFXRangePicker _wearSfx;
        [Tooltip("Take-off sound pool.")]
        [SerializeField] private SFXRangePicker _takeOffSfx;
        // Volume/reach: AudioTuning -> HeldItems.hatWear.

        public NetworkVariable<ulong> WearerObjectId { get; } = new(
            NoWearer,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner
        );

        public bool IsWorn => WearerObjectId.Value != NoWearer;

        public HatPerks Perks => _perks ?? HatPerks.None;
        public string ShopTitle => _shopTitle;
        public string ShopDescription => string.IsNullOrEmpty(_shopDescription)
            ? WearHint
            : _shopDescription + "\n" + WearHint;

        private const string WearHint = "H  WEAR / TAKE OFF";

        protected override string AltUseHint => ControlHints.WearHat;

        private PlayerHatWearer _wearer;
        private CancellationTokenSource _resolveCts;

        // Own-hat invisibility: the modes we overwrote, restored verbatim on take-off.
        private Renderer[] _renderers;
        private ShadowCastingMode[] _authoredShadowModes;
        private bool _hiddenForLocalWearer;

        private readonly Lazy<IAudioWriteService> _audioService =
            new(() => ServiceLocator.Resolve<IAudioWriteService>());

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            WearerObjectId.OnValueChanged += OnWearerChanged;

            // 🕰️ Late join: reproduce whatever the current state is, silently — nobody just
            // put this hat on, we simply arrived after they did.
            ApplyWearState(WearerObjectId.Value, silent: true);
        }

        public override void OnNetworkDespawn()
        {
            WearerObjectId.OnValueChanged -= OnWearerChanged;
            CancelPendingResolve();
            DetachFromWearer(silent: true);
            base.OnNetworkDespawn();
        }

        private void OnWearerChanged(ulong _, ulong newWearerId) =>
            ApplyWearState(newWearerId, silent: false);

        /// <summary>
        /// Puts an ALREADY-OWNED hat onto a head. ⚠️ The caller MUST have emptied the slot
        /// that held it first (HeldItemController.ReleaseFromSlots) — see the class invariant.
        /// </summary>
        public void Owner_WearOn(PlayerHatWearer wearer)
        {
            if (!IsSpawned || !IsOwner || IsWorn || wearer == null) return;
            if (wearer.WornHat != null) return; // one hat per head, re-checked locally

            WearerObjectId.Value = wearer.NetworkObject.NetworkObjectId;
        }

        /// <summary>
        /// Takes the hat off. Does NOT decide where it goes — the caller re-homes it through
        /// HeldItemController.StoreOrDrop (pocket → pocket → hand → floor).
        /// </summary>
        public void Owner_TakeOff()
        {
            if (!IsSpawned || !IsOwner || !IsWorn) return;
            WearerObjectId.Value = NoWearer;
        }

        /// <summary>
        /// Wear straight off the floor, skipping the inventory. The requester doesn't own the
        /// hat yet, so the server arbitrates exactly like RequestPickupItemServerRpc does for
        /// a normal pickup, then hands ownership over so the requester can write the state. 🌍
        /// </summary>
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        public void RequestWearFromWorldRpc(NetworkObjectReference wearerRef, RpcParams rpcParams = default)
        {
            ulong requesterId = rpcParams.Receive.SenderClientId;
            if (!Server_CanGrantWear(wearerRef, requesterId, out NetworkObject wearerObj)) return;

            Server_CommitClaim(requesterId);

            // Same order as HeldItemController.RequestPickupItemServerRpc: wake while the server can still write Activity, then hand off ownership.
            WakeForInteraction();

            // ChangeOwnership to the current owner triggers an NGO warning and a redundant message to observers.
            if (NetworkObject.OwnerClientId != requesterId)
                NetworkObject.ChangeOwnership(requesterId);

            ConfirmWearFromWorldRpc(wearerObj.NetworkObjectId);
        }

        /// <summary>
        /// Host-authoritative gate for a from-the-ground wear. The claim window exists because
        /// IsHeld is written by the NEW owner a full round-trip later — without it a second
        /// request landing in that gap passes the !IsHeld check and steals the grant. ⏱️
        /// </summary>
        private bool Server_CanGrantWear(NetworkObjectReference wearerRef, ulong requesterId, out NetworkObject wearerObj)
        {
            wearerObj = null;
            if (!Server_IsClaimableBy(requesterId)) return false;
            if (TryGetComponent(out FrozenItemState frozen) && frozen.IsFrozen) return false;
            if (!wearerRef.TryGet(out wearerObj)) return false;
            if (wearerObj.OwnerClientId != requesterId) return false; // 🚫 nobody dresses anybody else

            var wearer = wearerObj.GetComponentInChildren<PlayerHatWearer>();
            if (wearer == null || wearer.WornHat != null) return false; // one hat per head

            // 📏 Reach check. The client picks the target, the server decides it was actually
            // within arm's length — otherwise a desynced (or lying) client wears a hat from
            // across the map, which is exactly what a stale slot reference looked like.
            Vector3 head = wearer.HeadAnchor != null ? wearer.HeadAnchor.position : wearerObj.transform.position;
            return Vector3.Distance(head, transform.position) <= _maxWearFromWorldDistance;
        }

        [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
        private void ConfirmWearFromWorldRpc(ulong wearerObjectId) =>
            Owner_ApplyConfirmedWear(wearerObjectId).Forget();

        // ⏳ Ownership travels in its own message, so an owner-permission NetworkVariable can't
        // be written the instant this lands. Bounded wait — losing an ownership race must not
        // park a task forever waiting for an IsOwner that is never coming back.
        private async UniTaskVoid Owner_ApplyConfirmedWear(ulong wearerObjectId)
        {
            float deadline = Time.time + OwnershipWaitSeconds;
            bool canceled = await UniTask
                .WaitUntil(() => IsOwner || Time.time > deadline, cancellationToken: destroyCancellationToken)
                .SuppressCancellationThrow();

            if (canceled || !IsSpawned || !IsOwner || IsWorn) return;
            WearerObjectId.Value = wearerObjectId;
        }

        /// <summary>
        /// Called when the wearer despawns (disconnect, death, respawn). The hat is a Unity
        /// CHILD of that player's transform, so without this it gets destroyed along with them
        /// while still spawned on the network. Takes ownership back and resets the state. 🛟
        /// </summary>
        public void Server_ForceRelease()
        {
            if (!IsServer || !IsSpawned) return;

            if (!IsOwner) NetworkObject.ChangeOwnership(NetworkManager.ServerClientId);

            DetachFromWearer(silent: true);
            Unequip();

            WearerObjectId.Value = NoWearer;
            CurrentSlot.Value = HeldSlot.Dropped;
            IsHeld.Value = false;
        }

        /// <summary>
        /// The single place the hat's visual parenting is decided. The wearer's NetworkObject
        /// may not exist locally yet — spawn order between two players isn't guaranteed — so
        /// resolution retries asynchronously instead of silently leaving the hat in mid-air.
        /// </summary>
        private void ApplyWearState(ulong wearerObjectId, bool silent)
        {
            CancelPendingResolve();

            if (wearerObjectId == NoWearer)
            {
                DetachFromWearer(silent);
                return;
            }

            if (TryResolveWearer(wearerObjectId, out PlayerHatWearer wearer))
            {
                AttachToWearer(wearer, silent);
                return;
            }

            _resolveCts = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
            AwaitWearerAndAttach(wearerObjectId, silent, _resolveCts.Token).Forget();
        }

        private async UniTaskVoid AwaitWearerAndAttach(ulong wearerObjectId, bool silent, CancellationToken token)
        {
            PlayerHatWearer wearer = null;
            bool canceled = await UniTask
                .WaitUntil(() => TryResolveWearer(wearerObjectId, out wearer), cancellationToken: token)
                .SuppressCancellationThrow();

            if (canceled) return; // state changed again, or we died waiting
            AttachToWearer(wearer, silent);
        }

        private bool TryResolveWearer(ulong wearerObjectId, out PlayerHatWearer wearer)
        {
            wearer = null;
            NetworkManager manager = NetworkManager.Singleton;
            if (manager == null || manager.SpawnManager == null) return false;
            if (!manager.SpawnManager.SpawnedObjects.TryGetValue(wearerObjectId, out NetworkObject netObj)) return false;

            wearer = netObj.GetComponentInChildren<PlayerHatWearer>();
            return wearer != null;
        }

        private void AttachToWearer(PlayerHatWearer wearer, bool silent)
        {
            if (wearer == null || wearer.HeadAnchor == null || _wearer == wearer) return;
            if (_wearer != null) _wearer.NotifyHatDetached(this);

            EnterInertHoldState();
            PrepareRigidbodyForHold();
            TrainSync?.NotifyWorn(true);

            transform.SetParent(wearer.HeadAnchor, worldPositionStays: false);
            transform.localPosition = _wearLocalPosition;
            transform.localRotation = Quaternion.Euler(_wearLocalEulerAngles);

            // 🪖 Never HeldItemLayerAssigner here — a worn hat stays on its world layer on every
            // client. The own hat is invisible to its wearer (shadow only, like the body), so
            // there is nothing for HeldItemClipDetector to protect: it was switched off by
            // ReleaseFromSlots on the way from the hand and simply stays off.
            ApplyLocalWearerVisibility(hidden: wearer.IsLocalPlayer);

            _wearer = wearer;
            wearer.NotifyHatAttached(this);

            Owner_WriteWornSlotState();
            if (!silent) PlayHatSfx(_wearSfx.GetRandomClipNoRepeat());
            if (!silent && wearer.IsLocalPlayer) CameraShake.Local(CameraShake.Strength.Light, 0.3f);
        }

        /// <summary>Idempotent — safe to call twice (despawn racing a state change).</summary>
        private void DetachFromWearer(bool silent)
        {
            if (_wearer == null) return;

            PlayerHatWearer previous = _wearer;
            _wearer = null;

            ApplyLocalWearerVisibility(hidden: false);

            transform.SetParent(null, worldPositionStays: true);
            TrainSync?.NotifyWorn(false);
            previous.NotifyHatDetached(this);

            if (!silent) PlayHatSfx(_takeOffSfx.GetRandomClipNoRepeat());
            if (!silent && previous.IsLocalPlayer) CameraShake.Local(CameraShake.Strength.Light, 0.3f);
        }

        /// <summary>
        /// IsHeld = true does double duty: RefreshColliderState kills the colliders on every
        /// client, and TrainRelativeSync's HeldByAnyone keeps NetworkTransform off. Worn is
        /// also what slot-locks the item against Drop/Switch — see IsSlotLocked. 🔒
        /// </summary>
        private void Owner_WriteWornSlotState()
        {
            if (!IsSpawned || !IsOwner) return;
            CurrentSlot.Value = HeldSlot.Worn;
            IsHeld.Value = true;
        }

        /// <summary>
        /// 👻 Own hat = shadow only, same rule PlayerBodyAnimator applies to the own body: the
        /// anchor sits on the head bone, i.e. inside the camera, so a visible hat would only
        /// ever show up as its inside. Idempotent; restores the AUTHORED modes, not On.
        /// </summary>
        private void ApplyLocalWearerVisibility(bool hidden)
        {
            if (_hiddenForLocalWearer == hidden) return;
            _hiddenForLocalWearer = hidden;

            if (_renderers == null)
            {
                _renderers = GetComponentsInChildren<Renderer>(includeInactive: true);
                _authoredShadowModes = new ShadowCastingMode[_renderers.Length];
                for (int i = 0; i < _renderers.Length; i++)
                    if (_renderers[i] != null) _authoredShadowModes[i] = _renderers[i].shadowCastingMode;
            }

            for (int i = 0; i < _renderers.Length; i++)
            {
                if (_renderers[i] == null) continue;
                _renderers[i].shadowCastingMode = hidden ? ShadowCastingMode.ShadowsOnly : _authoredShadowModes[i];
            }
        }

        private void PlayHatSfx(SFXType clip)
        {
            if (clip == SFXType.None) return;

            SfxTune tune = Tune(AudioTuningSO.Instance.HeldItems.hatWear);
            _audioService.Value.PlaySFX(clip, transform.position, tune.volume, tune.Rolloff());
        }

        private void CancelPendingResolve()
        {
            _resolveCts?.Cancel();
            _resolveCts?.Dispose();
            _resolveCts = null;
        }
    }
}