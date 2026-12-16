using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Lives on the root of the PlayerPrefab and is the ONE place player modules find each other.
    /// The prefab is split into module objects (Root body, [Interaction], [Inventory], [Status],
    /// [World], [Audio], CameraRoot/[FX], CameraRoot/[Ears], Body) — so a module never assumes a
    /// sibling sits on its own GameObject. Instead of GetComponent it asks the container:
    /// <c>PlayerComponentsContainer.Of(this).Stamina</c>. External systems that only have a
    /// collider (the CharacterController on the root) go the same way via <see cref="Of"/>.
    ///
    /// Registered for EVERY player (local and remote alike) — coop systems need
    /// access to other players' components just as much as their own.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class PlayerComponentsContainer : NetworkBehaviour, IRuntimable
    {
        [Header("Root — body, locomotion, train riding")]
        [SerializeField, RequiredValue] private CharacterController _characterController;
        [SerializeField, RequiredValue] private PlayerController _playerController;
        [SerializeField, RequiredValue] private TrainPassenger _trainPassenger;
        [SerializeField, RequiredValue] private PlayerGroundSurface _groundSurface;

        [Header("[Interaction]")]
        [SerializeField, RequiredValue] private PlayerInteractor _interactor;
        [SerializeField, RequiredValue] private InteractionPredictor _interactionPredictor;
        [SerializeField, RequiredValue] private DraggableController _draggableController;
        [SerializeField, RequiredValue] private LadderClimbController _ladderClimb;
        [Tooltip("Written by IRON MAW/Items/Rebuild Harpoon Launcher; resolved from children if empty.")]
        [SerializeField] private StationOperatorController _stationOperator;
        [SerializeField] private PlayerHarpoonTether _harpoonTether;

        [Header("[Inventory]")]
        [SerializeField, RequiredValue] private HeldItemController _heldItems;
        [SerializeField, RequiredValue] private PlayerHatWearer _hatWearer;

        [Header("[Status]")]
        [SerializeField, RequiredValue] private PlayerStamina _stamina;
        [SerializeField, RequiredValue] private FrozenPlayerState _frozenState;
        [SerializeField, RequiredValue] private VoidExposureState _voidExposure;
        [SerializeField, RequiredValue] private AdrenalinBoostState _adrenalinBoost;
        [SerializeField, RequiredValue] private PlayerHealth _health;
        [SerializeField, UnityEngine.Serialization.FormerlySerializedAs("_frostbite")] private PlayerWarmth _warmth;
        [Tooltip("Written by IRON MAW/Player/Setup Ghost; resolved from children if empty.")]
        [SerializeField] private PlayerGhost _ghost;
        [Tooltip("Written by IRON MAW/Player/Setup Outfits; resolved from children if empty.")]
        [SerializeField] private PlayerOutfitSync _outfit;
        private PlayerBodyAnimator _bodyAnimator;
        [Tooltip("Written by IRON MAW/Player/Setup Ghost; resolved from children if empty.")]
        [SerializeField] private PlayerSpectateView _spectateView;

        [Header("[World]")]
        [SerializeField, RequiredValue] private PlayerTrainProximity _trainProximity;
        [SerializeField, RequiredValue] private TrainWarmthDirector _warmthDirector;
        [SerializeField, RequiredValue] private VoidDreadDirector _dreadDirector;

        [Header("CameraRoot")]
        [SerializeField, RequiredValue] private PlayerCameraController _cameraController;

        /// <summary>Resolves the container of the player that owns <paramref name="anyPart"/> —
        /// any module, child object, or the root collider. Null if it isn't part of a player.</summary>
        public static PlayerComponentsContainer Of(Component anyPart) =>
            anyPart != null ? anyPart.GetComponentInParent<PlayerComponentsContainer>(includeInactive: true) : null;

        /// <summary>The moving root: write player position/yaw here, never on a module's own transform.</summary>
        public Transform Root => transform;

        public CharacterController CharacterController => _characterController;
        public PlayerController PlayerController => _playerController;
        public TrainPassenger TrainPassenger => _trainPassenger;
        public PlayerGroundSurface GroundSurface => _groundSurface;

        public PlayerInteractor Interactor => _interactor;
        public InteractionPredictor InteractionPredictor => _interactionPredictor;
        public DraggableController DraggableController => _draggableController;
        public LadderClimbController LadderClimb => _ladderClimb;
        public StationOperatorController StationOperator =>
            _stationOperator != null ? _stationOperator : _stationOperator = GetComponentInChildren<StationOperatorController>(true);
        public PlayerHarpoonTether HarpoonTether =>
            _harpoonTether != null ? _harpoonTether : _harpoonTether = GetComponentInChildren<PlayerHarpoonTether>(true);

        public HeldItemController HeldItems => _heldItems;
        public PlayerHatWearer HatWearer => _hatWearer;

        public PlayerStamina Stamina => _stamina;

        /// <summary>Needed by remote clients: IsFreezingOrFrozen is a NetworkVariable readable by everyone.</summary>
        public FrozenPlayerState FrozenState => _frozenState;
        public VoidExposureState VoidExposure => _voidExposure;
        public AdrenalinBoostState AdrenalinBoost => _adrenalinBoost;

        /// <summary>HP (server + owner), body state and death (everyone). Server-authoritative.</summary>
        public PlayerHealth Health => _health;

        /// <summary>Warmth 0..100, 100 is full (server + owner); stun and numb legs (owner).</summary>
        public PlayerWarmth Warmth => _warmth != null ? _warmth : _warmth = GetComponentInChildren<PlayerWarmth>(true);

        /// <summary>Ghost state after death (everyone reads IsGhost). Dead stays dead for every rule; see PlayerGhost.</summary>
        public PlayerGhost Ghost => _ghost != null ? _ghost : _ghost = GetComponentInChildren<PlayerGhost>(true);

        /// <summary>Outfit sync (owner writes, everyone dresses). Owner: Outfit.Owner_Wear; saved choice: IPlayerInfoWriteService.SetOutfit.</summary>
        public PlayerOutfitSync Outfit => _outfit != null ? _outfit : _outfit = GetComponentInChildren<PlayerOutfitSync>(true);

        /// <summary>The third-person body (head bone, held item IK, mouth point).</summary>
        public PlayerBodyAnimator BodyAnimator =>
            _bodyAnimator != null ? _bodyAnimator : _bodyAnimator = GetComponentInChildren<PlayerBodyAnimator>(true);

        /// <summary>
        /// Mouth point and facing (exhale smoke, cold breath, items at the lips): in front of the camera for the local
        /// player, at the body's head for everyone else. Tuned on PlayerBodyAnimator.
        /// </summary>
        public bool TryGetMouth(out Vector3 mouth, out Vector3 forward)
        {
            PlayerBodyAnimator body = BodyAnimator;
            if (body != null)
            {
                bool own = IsOwner && _cameraController != null;
                if (!body.TryGetMouth(own ? _cameraController.transform : null, out mouth, out forward)) return false;
                // Callers before PlayerController (item/condition Update) see the eye where the car left it last frame:
                // the exhale then lagged behind a fast train by one frame of travel.
                if (own && _trainPassenger != null) mouth = _trainPassenger.CarryPending(mouth);
                return true;
            }
            mouth = forward = default;
            return false;
        }

        /// <summary>Spectate network side: whom this player's ghost watches, and the eye pose sent while watched.</summary>
        public PlayerSpectateView SpectateView =>
            _spectateView != null ? _spectateView : _spectateView = GetComponentInChildren<PlayerSpectateView>(true);

        /// <summary>Needed by remote clients: TierIndex is a NetworkVariable readable by everyone, so each
        /// client knows which teammates crossed the critical threshold without extra RPCs.</summary>
        public PlayerTrainProximity TrainProximity => _trainProximity;
        public TrainWarmthDirector WarmthDirector => _warmthDirector;
        public VoidDreadDirector DreadDirector => _dreadDirector;

        public PlayerCameraController CameraController => _cameraController;

        /// <summary>The single breath of this player (CameraRoot child); stun handlers pulse it.</summary>
        public PlayerBreathAudio Breath =>
            _breath != null ? _breath : _breath = GetComponentInChildren<PlayerBreathAudio>(true);
        private PlayerBreathAudio _breath;

        /// <summary>Victim-side stun presentation (screen, breath, shake); every stun source plays through it.</summary>
        public PlayerStunFeedback StunFeedback =>
            _stunFeedback != null ? _stunFeedback : _stunFeedback = GetComponentInChildren<PlayerStunFeedback>(true);
        private PlayerStunFeedback _stunFeedback;

        /// <summary>Stable identity key — resolved async, may be empty for a few frames after spawn.</summary>
        public string LobbyPlayerId { get; private set; }

        /// <summary>Fires once LobbyPlayerId has been successfully resolved. Safe to subscribe late.</summary>
        public event Action<PlayerComponentsContainer> OnIdentityResolved;

        public bool IsIdentityResolved => !string.IsNullOrEmpty(LobbyPlayerId);

        private IPlayerRegistry _playerRegistry;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            TryResolveIdentity();
            ServiceLocator.Resolve<IRuntimeRegistry>().Register(this);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();

            if (_playerRegistry != null)
                _playerRegistry.OnPlayerRegistered -= HandlePlayerRegistryChanged;

            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
        }

        private void TryResolveIdentity()
        {
            var registry = ServiceLocator.Resolve<IRuntimeRegistry>();
            if (!registry.TryGetFirst(out _playerRegistry))
            {
                Debug.LogWarning($"[{nameof(PlayerComponentsContainer)}] IPlayerRegistry not registered yet.", this);
                return;
            }

            // Fast path: identity might already be in the NetworkList by the time we spawn.
            if (_playerRegistry.TryResolve(OwnerClientId, out var info))
            {
                CompleteResolution(info.LobbyPlayerId.ToString());
                return;
            }

            // Safety net: AnnounceIdentityServerRpc + NetworkList round-trip hasn't landed yet.
            _playerRegistry.OnPlayerRegistered += HandlePlayerRegistryChanged;
        }

        private void HandlePlayerRegistryChanged(PlayerInfo info)
        {
            if (IsIdentityResolved) return;
            if (info.ClientId != OwnerClientId) return;

            _playerRegistry.OnPlayerRegistered -= HandlePlayerRegistryChanged;
            CompleteResolution(info.LobbyPlayerId.ToString());
        }

        private void CompleteResolution(string lobbyPlayerId)
        {
            LobbyPlayerId = lobbyPlayerId;
            OnIdentityResolved?.Invoke(this);
        }
    }
}