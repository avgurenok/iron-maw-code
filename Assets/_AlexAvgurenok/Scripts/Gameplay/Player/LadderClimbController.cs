using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Handles ladder climbing for the local player. LadderClimb (the IInteractable on the ladder)
    /// finds this controller through IRuntimeRegistry and calls BeginClimb() on E.
    /// The CC is disabled while climbing so PhysX does not fight manual placement; it stays off on
    /// exit if the void has claimed the body (see FinishClimb).
    /// A disabled CC makes the player immune to anything moving them via PlayerController,
    /// including the void's pull, so VoidExposureState tears the player off (Owner_TearOffLadder)
    /// and BeginClimb refuses a grab under the same condition. Any future state that disables
    /// the CC needs the same treatment. Rungs follow the train via TransformPoint.
    /// </summary>
    [DefaultExecutionOrder(0)]
    [RequireComponent(typeof(PlayerInteractor))]
    public class LadderClimbController : NetworkBehaviour, IRuntimable
    {
        [Header("Climb Speeds")]
        [SerializeField] private float _rungTravelDuration = 0.42f;
        [SerializeField] private float _rungPauseDuration = 0.18f;
        [SerializeField] private AnimationCurve _rungTravelCurve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);

        [Header("Camera Shake on Rung Grab")]
        [SerializeField] private float _grabShakeAmplitude = 0.022f;
        [SerializeField] private float _grabShakeDuration = 0.25f;

        [Header("Camera Bob Impulse on Rung Step")]
        [SerializeField] private float _rungBobAmplitude = 0.03f;

        [Header("Camera Yaw Constraint")]
        [SerializeField, Range(10f, 90f)] private float _yawConstraintDeg = 55f;
        [SerializeField] private float _yawReturnDuration = 0.4f;

        [Header("Initial Snap")]
        [SerializeField] private float _grabSnapDuration = 0.18f;

        [Header("References")]
        [SerializeField] private Transform _cameraRoot;

        [Header("Grab Audio")]
        [Tooltip("Shared clothing friction pool; the same asset HeldItemBase (Throw) and PlayerJumpLandAudio use.")]
        [SerializeField, RequiredValue] private FrictionSFXLibrarySO _grabFrictionLibrary;
        [SerializeField, Range(0f, 1f)] private float _grabFrictionVolume = 0.6f;
        [SerializeField] private float _grabFrictionMinDistance = 2f;
        [SerializeField] private float _grabFrictionMaxDistance = 14f;

        [Header("Grab Audio Occlusion")]
        [Tooltip("Volume multiplier when the listener and the grab source are on opposite sides of the hull.")]
        [SerializeField, Range(0f, 1f)] private float _grabOccludedVolumeMultiplier = 0.35f;
        [Tooltip("Low-pass cutoff when the grab is behind a wall; same as footsteps and voice.")]
        [SerializeField] private float _grabOccludedLowPassCutoffHz = 1300f;

        [Header("Camera Pitch Constraint")]
        [SerializeField, Range(0f, 85f)] private float _pitchMaxOnLadder = 60f;
        [SerializeField, Range(-85f, 0f)] private float _pitchMinOnLadder = -60f;

        // Player position/yaw live on the prefab root, not on this module object.
        private Transform _rootCache;
        private Transform _root => _rootCache != null ? _rootCache : (_rootCache = PlayerComponentsContainer.Of(this).Root);
        private CharacterController _cc;
        private PlayerController _playerController;
        private PlayerInteractor _interactor;
        private TrainPassenger _trainPassenger;
        private PlayerCameraController _cameraController;
        private VoidExposureState _voidExposure;
        private IInputReadService _inputService;
        private IRuntimeRegistry _registry;
        private VoiceProximityController _proximity;
        private IDisposable _proximitySubscription;

        public bool IsClimbing => _activeClimb != null;

        private LadderClimb _activeClimb;
        private int _currentRungIndex;
        private float _climbInputY;

        private float _shakeTimer;
        private float _shakeCurrent;

        public float CameraShakeOffset { get; private set; }

        // Camera constraints read by PlayerCameraController.
        public float PitchMin { get; private set; } = -85f;
        public float PitchMax { get; private set; } = 85f;
        public bool IsAligningPitch { get; private set; }
        public float PitchAlignTarget { get; private set; }
        public float PitchAlignProgress { get; private set; }
        public float LadderBaseYaw { get; private set; }
        public float YawConstraintDeg => _yawConstraintDeg;
        public bool IsReturningYaw { get; private set; }
        public float YawReturnFrom { get; private set; }
        public float YawReturnProgress { get; private set; }

        private float _yawReturnTimer;

        /// <summary>The car under the player turned (PlayerCameraController.AddCarriedYaw); yaw limits turn with it.</summary>
        public void ShiftYawFrame(float degrees)
        {
            LadderBaseYaw += degrees;
            YawReturnFrom += degrees;
        }
        private float _pitchAlignFrom;
        private CancellationTokenSource _climbCts;

        private readonly Lazy<IInputReadService> _inputLazy =
            new(() => ServiceLocator.Resolve<IInputReadService>());
        private readonly Lazy<IRuntimeRegistry> _registryLazy =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Lazy<IAudioWriteService> _audioLazy =
            new(() => ServiceLocator.Resolve<IAudioWriteService>());

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            // Every client resolves grab-SFX occlusion from its OWN listener position —
            // same reasoning as PlayerFootstepAudio, so this subscription is not owner-gated.
            _proximitySubscription = _registryLazy.Value.Slot<VoiceProximityController>().Bind(proximity => { _proximity = proximity; return () => _proximity = null; });

            if (!IsOwner || !IsLocalPlayer) return;

            var player = PlayerComponentsContainer.Of(this);
            _cc = player.CharacterController;
            _playerController = player.PlayerController;
            _interactor = player.Interactor;
            _trainPassenger = player.TrainPassenger;
            _cameraController = player.CameraController;
            _voidExposure = player.VoidExposure;
            _inputService = _inputLazy.Value;
            _registry = _registryLazy.Value;

            // Registered so LadderClimb.Interact() can find this controller.
            _registry.Register<LadderClimbController>(this);

            _inputService.OnPlayerJump += HandleCancelInput;
            _inputService.OnPlayerCancel += HandleCancelInput;
            _interactor.OnCancelPressed += HandleCancelInput;
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();

            _proximitySubscription?.Dispose();

            if (!IsOwner || !IsLocalPlayer) return;

            _registry?.Unregister<LadderClimbController>(this);

            _inputService.OnPlayerJump -= HandleCancelInput;
            _inputService.OnPlayerCancel -= HandleCancelInput;

            if (_interactor != null)
                _interactor.OnCancelPressed -= HandleCancelInput;

            CancelClimb();
        }

        private void Update()
        {
            if (!IsOwner || !IsLocalPlayer) return;

            TickCameraShake();

            if (IsReturningYaw)
            {
                _yawReturnTimer += Time.deltaTime;
                YawReturnProgress = Mathf.Clamp01(_yawReturnTimer / _yawReturnDuration);
                if (YawReturnProgress >= 1f) IsReturningYaw = false;
            }

            if (IsClimbing)
                _climbInputY = _inputService.PlayerMoveValue.y;
        }

        /// <summary>
        /// Called by LadderClimb when the player presses E on that ladder.
        /// </summary>
        public void BeginClimb(LadderClimb ladder)
        {
            if (!IsOwner || !IsLocalPlayer) return;
            if (IsClimbing || ladder == null) return;

            // Must use the exact tear-off condition, or grab/tear-off would loop forever.
            // Also covers surrender and death.
            // A ghost's body counts as claimed (dead) but it climbs: the void has no hold on it.
            if (_voidExposure != null && _voidExposure.IsGripDenied && !IsGhost) return;

            _activeClimb = ladder;
            _currentRungIndex = ladder.FindNearestRungIndex(_root.position);

            Vector3 flat = Vector3.ProjectOnPlane(ladder.WorldFacingNormal, Vector3.up);
            LadderBaseYaw = flat.sqrMagnitude > 0.001f
                ? Quaternion.LookRotation(flat, Vector3.up).eulerAngles.y
                : _root.eulerAngles.y;

            PitchMin = _pitchMinOnLadder;
            PitchMax = _pitchMaxOnLadder;
            IsAligningPitch = false;
            IsReturningYaw = false;

            PlayGrabFrictionSfx();

            _cc.enabled = false;

            ladder.SetOccupied(true);

            _climbCts = new CancellationTokenSource();
            RunClimbLoop(_climbCts.Token).Forget();
        }

        /// <summary>
        /// Called by VoidExposureState when the void's pull passes the tear-off threshold. Same path
        /// as letting go, so there is no second exit branch. Idempotent; safe to call every frame.
        /// Owner_* contract: owner only, local, no RPC; others see the result via NetworkTransform.
        /// </summary>
        public void Owner_TearOffLadder()
        {
            if (!IsOwner || !IsLocalPlayer) return;
            if (!IsClimbing) return;

            CancelClimb();
        }

        private void HandleCancelInput()
        {
            if (!IsClimbing) return;
            CancelClimb();
        }

        private void ExitClimbBottom() => FinishClimb(exitTop: false);

        private void ExitClimbTop()
        {
            IsReturningYaw = true;
            _yawReturnTimer = 0f;
            YawReturnFrom = _root.eulerAngles.y;
            YawReturnProgress = 0f;
            FinishClimb(exitTop: true);
        }

        private void CancelClimb()
        {
            if (_climbCts != null)
            {
                _climbCts.Cancel();
                _climbCts.Dispose();
                _climbCts = null;
            }
            FinishClimb(exitTop: false);
        }

        private void FinishClimb(bool exitTop)
        {
            if (_activeClimb != null)
                _activeClimb.SetOccupied(false);

            _activeClimb = null;
            _climbInputY = 0f;
            PitchMin = -85f;
            PitchMax = 85f;
            IsAligningPitch = false;

            // Surrender and death keep the CC off and move the transform manually; re-enabling it
            // would return control mid-march and apply the frozen AccumulatedVelocity twice.
            bool bodyClaimedByVoid = _voidExposure != null && _voidExposure.IsBodyClaimed && !IsGhost;

            _cc.enabled = !bodyClaimedByVoid;
            _playerController.ResetVelocities();

            // IsOnTrain can be stale here: the ladder just moved the player directly (CC was
            // disabled during the climb), so the last boarding-zone trigger event might not
            // reflect where they actually ended up. Re-check via the anchor they were last on.
            if (_trainPassenger != null && _trainPassenger.IsOnTrain.Value)
            {
                bool stillInZone = _trainPassenger.IsStillInsideCurrentTrainZones(_root.position);
                if (!stillInZone)
                    _trainPassenger.Disembark();
            }
        }

        private bool IsGhost
        {
            get
            {
                PlayerGhost ghost = PlayerComponentsContainer.Of(this).Ghost;
                return ghost != null && ghost.IsGhost;
            }
        }

        // A ghost climbs as many times faster as it runs.
        private float Pace => IsGhost ? PlayerComponentsContainer.Of(this).Ghost.SpeedMultiplier : 1f;
        private float RungTravel => _rungTravelDuration / Pace;
        private float RungPause => _rungPauseDuration / Pace;

        private async UniTaskVoid RunClimbLoop(CancellationToken ct)
        {
            Vector3 localStart = _activeClimb.transform.InverseTransformPoint(_root.position);
            Vector3 localSnap = _activeClimb.transform.InverseTransformPoint(
                _activeClimb.GetRungWorldPosition(_currentRungIndex));

            await AnimatePosition(localStart, localSnap, _grabSnapDuration, ct);
            if (ct.IsCancellationRequested) return;

            FireGrabShake();
            CameraShake.Local(CameraShake.Strength.Light, 0.3f);

            while (!ct.IsCancellationRequested && _activeClimb != null)
            {
                await HoldOnCurrentRung(RungPause, ct);
                if (ct.IsCancellationRequested) return;

                // After the pause, wait indefinitely for input.
                while (Mathf.Abs(_climbInputY) < 0.2f)
                {
                    _root.position = _activeClimb.GetRungWorldPosition(_currentRungIndex);
                    await UniTask.Yield(PlayerLoopTiming.LastUpdate, ct);
                    if (ct.IsCancellationRequested || _activeClimb == null) return;
                }

                int direction = _climbInputY > 0.2f ? 1 : (_climbInputY < -0.2f ? -1 : 0);
                if (direction == 0) continue; // input dropped to zero since the wait-loop check

                int targetRung = Mathf.Clamp(_currentRungIndex + direction, 0, _activeClimb.RungCount - 1);

                if (targetRung == _currentRungIndex)
                {
                    if (direction > 0) { ExitClimbTop(); return; }
                    else { ExitClimbBottom(); return; }
                }

                Vector3 localFrom = _activeClimb.transform.InverseTransformPoint(
                    _activeClimb.GetRungWorldPosition(_currentRungIndex));
                Vector3 localTo = _activeClimb.transform.InverseTransformPoint(
                    _activeClimb.GetRungWorldPosition(targetRung));

                await AnimatePosition(localFrom, localTo, RungTravel, ct);
                if (ct.IsCancellationRequested) return;

                _currentRungIndex = targetRung;
                FireGrabShake();
                _cameraController?.TriggerBobImpulse(_rungBobAmplitude);
                CameraShake.Local(CameraShake.Strength.Tiny * 1.5f, 0.25f);

                if (_currentRungIndex == _activeClimb.RungCount - 1 && direction > 0)
                {
                    await UniTask.Delay(TimeSpan.FromSeconds(RungPause * 0.5f), cancellationToken: ct);
                    if (ct.IsCancellationRequested) return;

                    Vector3 localTop = _activeClimb.transform.InverseTransformPoint(
                        _activeClimb.GetRungWorldPosition(_currentRungIndex));
                    Vector3 localExit = _activeClimb.transform.InverseTransformPoint(
                        _activeClimb.GetExitPosition());

                    _pitchAlignFrom = _cameraRoot != null ? _cameraRoot.localEulerAngles.x : 0f;
                    if (_pitchAlignFrom > 180f) _pitchAlignFrom -= 360f;
                    PitchAlignTarget = 0f;
                    IsAligningPitch = true;

                    await AnimatePositionWithPitchAlign(localTop, localExit, RungTravel, ct);
                    if (ct.IsCancellationRequested) return;

                    ExitClimbTop();
                    return;
                }

                if (_currentRungIndex == 0 && direction < 0)
                {
                    await UniTask.Delay(TimeSpan.FromSeconds(RungPause * 0.5f), cancellationToken: ct);
                    if (ct.IsCancellationRequested) return;
                    ExitClimbBottom();
                    return;
                }
            }
        }

        /// <summary>Holds position on the current rung for a fixed duration — always runs after every step, input or not.</summary>
        private async UniTask HoldOnCurrentRung(float duration, CancellationToken ct)
        {
            float elapsed = 0f;
            while (elapsed < duration)
            {
                if (ct.IsCancellationRequested || _activeClimb == null) return;
                elapsed += Time.deltaTime;
                _root.position = _activeClimb.GetRungWorldPosition(_currentRungIndex);
                await UniTask.Yield(PlayerLoopTiming.LastUpdate, ct);
            }
        }

        private async UniTask AnimatePosition(
            Vector3 localFrom, Vector3 localTo, float duration, CancellationToken ct)
        {
            if (_activeClimb == null) return;
            if (duration <= 0f)
            {
                _root.position = _activeClimb.transform.TransformPoint(localTo);
                return;
            }

            float elapsed = 0f;
            while (elapsed < duration)
            {
                if (ct.IsCancellationRequested || _activeClimb == null) return;
                elapsed += Time.deltaTime;
                float curveT = _rungTravelCurve.Evaluate(Mathf.Clamp01(elapsed / duration));
                Vector3 wFrom = _activeClimb.transform.TransformPoint(localFrom);
                Vector3 wTo = _activeClimb.transform.TransformPoint(localTo);
                _root.position = Vector3.LerpUnclamped(wFrom, wTo, curveT);
                await UniTask.Yield(PlayerLoopTiming.LastUpdate, ct);
            }

            if (_activeClimb != null)
                _root.position = _activeClimb.transform.TransformPoint(localTo);
        }

        private async UniTask AnimatePositionWithPitchAlign(
            Vector3 localFrom, Vector3 localTo, float duration, CancellationToken ct)
        {
            if (_activeClimb == null) return;
            if (duration <= 0f)
            {
                _root.position = _activeClimb.transform.TransformPoint(localTo);
                PitchAlignProgress = 1f;
                return;
            }

            float elapsed = 0f;
            while (elapsed < duration)
            {
                if (ct.IsCancellationRequested || _activeClimb == null) return;
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                float smoothT = t * t * (3f - 2f * t);
                Vector3 wFrom = _activeClimb.transform.TransformPoint(localFrom);
                Vector3 wTo = _activeClimb.transform.TransformPoint(localTo);
                _root.position = Vector3.LerpUnclamped(wFrom, wTo, _rungTravelCurve.Evaluate(t));
                PitchAlignProgress = smoothT;
                await UniTask.Yield(PlayerLoopTiming.LastUpdate, ct);
            }

            if (_activeClimb != null)
                _root.position = _activeClimb.transform.TransformPoint(localTo);

            PitchAlignProgress = 1f;
        }

        // Same networking shape as PlayerFootstepAudio: the owner picks the clip and RPCs it;
        // each client resolves occlusion from its own listener position.
        /// <summary>Fabric friction one-shot on grab; same shared pool as HeldItemBase.Throw.</summary>
        private void PlayGrabFrictionSfx()
        {
            if (PlayerGhost.LocalIsGhost) return; // a ghost has no cloth to rustle; also skips the RPC
            SFXType clip = _grabFrictionLibrary.GetRandomClip();
            Vector3 worldPosition = _root.position;

            PlayLocalGrabSfx(clip, worldPosition);
            PlayGrabSfxRpc(clip, worldPosition);
        }

        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Owner)]
        private void PlayGrabSfxRpc(SFXType clip, Vector3 worldPosition)
        {
            PlayLocalGrabSfx(clip, worldPosition);
        }

        private void PlayLocalGrabSfx(SFXType clip, Vector3 worldPosition)
        {
            (float volume, float? lowPassCutoffHz) = ResolveGrabOcclusion(worldPosition, _grabFrictionVolume);
            var rolloff = new SFXRolloff(_grabFrictionMinDistance, _grabFrictionMaxDistance, AudioRolloffMode.Linear, lowPassCutoffHz);
            _audioLazy.Value.PlaySFX(clip, worldPosition, volume, rolloff);
        }

        // Volume ducking and low-pass cutoff always travel together.
        private (float volume, float? lowPassCutoffHz) ResolveGrabOcclusion(Vector3 sourceWorldPosition, float baseVolume)
        {
            if (_proximity == null) return (baseVolume, null);
            if (!_proximity.TryGetSpatialState(sourceWorldPosition, out var state)) return (baseVolume, null);
            if (!state.IsOccluded) return (baseVolume, null);

            return (baseVolume * _grabOccludedVolumeMultiplier, _grabOccludedLowPassCutoffHz);
        }

        private void FireGrabShake()
        {
            _shakeTimer = _grabShakeDuration;
            _shakeCurrent = _grabShakeAmplitude;
        }

        private void TickCameraShake()
        {
            if (_shakeTimer <= 0f) { CameraShakeOffset = 0f; return; }
            _shakeTimer -= Time.deltaTime;
            float t = Mathf.Clamp01(_shakeTimer / _grabShakeDuration);
            CameraShakeOffset = _shakeCurrent * t * Mathf.Sin(t * Mathf.PI);
        }
    }
}