using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Local player's "operating a device" mode (IOperableStation: the harpoon launcher today). The device asks the
    /// server and calls Owner_Begin once granted; from then on this controller owns the body: the CharacterController is
    /// off (like a ladder), A/D and the mouse go to the device, and the root and the camera are placed where the device
    /// says. E (PlayerInteractor), Esc, death, freezing, the void's pull or a vanished device end it.
    /// A plain MonoBehaviour on [Interaction]: all networking is the device's.
    /// </summary>
    [DefaultExecutionOrder(60)] // after TrainPassenger(50): its CC-off carry is overwritten by the device pose
    public class StationOperatorController : MonoBehaviour, IRuntimable, ICameraViewOverride
    {
        [Header("Standing checks")]
        [Tooltip("Solid layers the operator's body must not turn into.")]
        [SerializeField] private LayerMask _blockingLayers;
        [Tooltip("Layers that count as floor under the operator's feet.")]
        [SerializeField] private LayerMask _floorLayers;
        [Tooltip("Torso radius for the turn check: thinner than the capsule, so brushing a rail or a crate edge is fine.")]
        [SerializeField, Min(0.05f)] private float _bodyRadius = 0.18f;
        [SerializeField, Min(0.5f)] private float _bodyHeight = 1.7f;
        [Tooltip("Things lower than this over the feet never block the turn (hatches, chimney bases, ladder tops).")]
        [SerializeField, Min(0f)] private float _stepHeight = 0.55f;
        [Tooltip("How far below the feet the floor may be before the spot counts as a drop.")]
        [SerializeField, Min(0.05f)] private float _floorProbeDepth = 0.35f;
        [Tooltip("Seconds after Begin during which the server's operator flag may still be in flight.")]
        [SerializeField, Min(0f)] private float _grantGraceSeconds = 1.5f;

        [Header("View")]
        [Tooltip("Blink and thinner fog while operating (the gunner sees farther).")]
        [SerializeField] private OperatorViewStyle _viewStyle = new();

        [Header("Prompt")]
        [Tooltip("Shown when E can't take the device right now (hands full of a Big item, no free pocket).")]
        [SerializeField] private string _handsFullNotice = "FREE YOUR HANDS FIRST.";

        public bool IsOperating => _station != null;
        public IOperableStation Station => _station;

        /// <summary>World velocity of the body's own motion while operating (leg animation).</summary>
        public Vector3 OperatorVelocity => _station != null ? _station.OperatorVelocity : Vector3.zero;

        private readonly Lazy<IInputReadService> _input = new(() => ServiceLocator.Resolve<IInputReadService>());
        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private Func<Vector3, bool> _canStandAt;

        private PlayerComponentsContainer _player;
        private IOperableStation _station;
        private float _beganAt;
        private bool _registered;
        private ControlPromptCaption _prompt;
        private OperatorViewFX _viewFx;

        private void Awake()
        {
            _player = PlayerComponentsContainer.Of(this);
            _canStandAt = CanStandAt;
            if (_blockingLayers.value == 0)
                _blockingLayers = LayerMask.GetMask("Default", "TransparentFX", "Water", "Train", "Railroad", "POI", "DefaultPlayer");
            if (_floorLayers.value == 0)
                _floorLayers = LayerMask.GetMask("Default", "TransparentFX", "Train", "Railroad", "POI");
        }

        private bool IsLocalOwner => _player != null && _player.IsSpawned && _player.IsOwner && _player.IsLocalPlayer;

        private void Update()
        {
            if (!_registered && IsLocalOwner)
            {
                _registry.Value.Register(this);
                _input.Value.OnPlayerUseItem += HandlePrimary;
                _input.Value.OnPlayerAltUseItem += HandleSecondary;
                _registered = true;
            }
            if (_viewFx != null)
            {
                _viewFx.SetOperating(_station != null);
                _viewFx.Tick(Time.deltaTime);
            }
            if (_station == null) return;

            if (!_station.IsAvailable)
            {
                End();
                return;
            }
            if (!_station.IsOperatedBy(_player.OwnerClientId) && Time.time > _beganAt + _grantGraceSeconds)
            {
                // Tell the server too: a late operator flag would otherwise leave it holding the device for us.
                Owner_Exit();
                return;
            }

            if (MustLetGo())
            {
                Owner_Exit();
                return;
            }

            IInputReadService input = _input.Value;
            float lookMultiplier = _player.FrozenState != null ? _player.FrozenState.LookMultiplier : 1f;
            // The stand checks probe the train, which moved its colliders in Update (autoSyncTransforms is off).
            Physics.SyncTransforms();
            _station.Owner_Steer(input.PlayerMoveValue.x, input.PlayerLookValue.y * lookMultiplier, Time.deltaTime, _canStandAt);
            ApplyBodyPose();

            if (_prompt == null) _registry.Value.TryGetFirst(out _prompt);
            _prompt?.Show(Loc.T(_station.ControlsPrompt));
        }

        private void OnDisable()
        {
            if (_station != null) End();
            _viewFx?.Dispose();
            _viewFx = null;
            if (_registered && ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            if (_registered && ServiceLocator.TryResolve(out IInputReadService input))
            {
                input.OnPlayerUseItem -= HandlePrimary;
                input.OnPlayerAltUseItem -= HandleSecondary;
            }
            _registered = false;
        }

        // Item input is blocked while operating (HeldItemController), so LMB/RMB belong to the device.
        private void HandlePrimary()
        {
            if (_station != null && _station.IsAvailable && !MustLetGo()) _station.Owner_PrimaryAction();
        }

        private void HandleSecondary()
        {
            if (_station != null && _station.IsAvailable && !MustLetGo()) _station.Owner_SecondaryAction();
        }

        /// <summary>Owner: can this player take a device right now? Shows a notice when the hands are the problem.</summary>
        public bool Owner_CanOperate(bool explain)
        {
            if (!IsLocalOwner || _station != null || MustLetGo()) return false;
            if (_player.LadderClimb != null && _player.LadderClimb.IsClimbing) return false;

            HeldItemBase hand = _player.HeldItems.HandItem;
            bool handsOk = hand == null || (hand.Size == ItemSize.Small && !hand.IsLockedForUse && !hand.IsSlotLocked);
            if (!handsOk && explain && _registry.Value.TryGetFirst(out ContributorNotice notice)) notice.Show(Loc.T(_handsFullNotice));
            return handsOk;
        }

        /// <summary>Owner: the server granted the device. False (and the device is released) if the hands can't be freed.</summary>
        public bool Owner_Begin(IOperableStation station)
        {
            if (station == null || !IsLocalOwner) return false;
            if (_station != null && _station != station) Owner_Exit();
            if (!Owner_CanOperate(explain: true) || !_player.HeldItems.Owner_TryFreeHand())
            {
                station.Owner_Release();
                return false;
            }

            _station = station;
            _beganAt = Time.time;
            _viewFx ??= new OperatorViewFX(_viewStyle, _player.CameraController.Camera);
            _player.CharacterController.enabled = false;
            _player.CameraController.ViewOverride = this;
            ApplyBodyPose();
            return true;
        }

        /// <summary>Owner: let go (E, Esc, death). Tells the device, then restores free control.</summary>
        public void Owner_Exit()
        {
            if (_station == null) return;
            _station.Owner_Release();
            End();
        }

        private void End()
        {
            _station = null;
            // Also runs from OnDisable while the player is torn down: siblings may already be gone.
            if (_player == null || _player.CharacterController == null || _player.PlayerController == null) return;

            if (_player.CameraController != null && ReferenceEquals(_player.CameraController.ViewOverride, this))
                _player.CameraController.ViewOverride = null;

            // Same exit as a ladder: the void may have claimed the body, and the CC must stay off then.
            bool bodyClaimedByVoid = _player.VoidExposure != null && _player.VoidExposure.IsBodyClaimed;
            _player.CharacterController.enabled = !bodyClaimedByVoid;
            _player.PlayerController.ResetVelocities();

            TrainPassenger passenger = _player.TrainPassenger;
            if (passenger != null && passenger.IsOnTrain.Value && !passenger.IsStillInsideCurrentTrainZones(_player.Root.position))
                passenger.Disembark();
        }

        private bool MustLetGo()
        {
            if (_player.Health != null && _player.Health.IsDead) return true;
            if (_player.VoidExposure != null && _player.VoidExposure.IsGripDenied) return true;
            if (_player.HarpoonTether != null && _player.HarpoonTether.IsDragged) return true;
            return _player.FrozenState != null && _player.FrozenState.IsMovementLocked;
        }

        private void ApplyBodyPose()
        {
            Pose pose = _station.OperatorPose;
            Vector3 forward = Vector3.ProjectOnPlane(pose.rotation * Vector3.forward, Vector3.up);
            Quaternion yawOnly = forward.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(forward, Vector3.up) : _player.Root.rotation;
            _player.Root.SetPositionAndRotation(pose.position, yawOnly);
        }

        bool ICameraViewOverride.TryGetView(out Pose view, out float pitchDegrees, out float fovDeltaDegrees)
        {
            if (_station == null || !_station.IsAvailable)
            {
                view = default;
                pitchDegrees = fovDeltaDegrees = 0f;
                return false;
            }
            view = _station.ViewPose;
            pitchDegrees = _station.ViewPitchDegrees;
            fovDeltaDegrees = _station.ViewFovDeltaDegrees;
            return true;
        }

        /// <summary>Room for the body at this root position, with floor under it. The device's own colliders don't count.</summary>
        private bool CanStandAt(Vector3 root) =>
            BodySpace.CanStandAt(root, _bodyRadius, _bodyHeight, _floorProbeDepth, _blockingLayers, _floorLayers,
                _player.Root, _station != null ? _station.StationRoot : null, _stepHeight);
    }
}
