using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Drives footstep SFX for THIS player, for every client in the session.
    ///
    /// The OWNER decides *when* a step happens by listening to PlayerCameraController's
    /// OnBobStep — the exact same signal that drives the visual head-bob, including the
    /// one-shot ladder-rung impulse. This guarantees audio and visuals never drift apart:
    /// no bob on the train → no footstep, bob on a rung → one footstep per rung, etc.
    ///
    /// The surface comes from PlayerGroundSurface, the clips from GroundSurfaceSoundsSO.
    ///
    /// Snow steps also leave a footprint (SnowPrints, every client locally) at the ankle of the planted (lower) foot of
    /// the first-person clone: the same legs whose plant fires OnBobStep, so print and sound match the real footfall.
    /// Clone hidden (timer bob): alternating feet beside the root. SnowPrints re-checks real snow on each client.
    ///
    /// Each listener applies its OWN occlusion: a step on the other side of the hull
    /// (train vs snow) is muffled, exactly like VoicePlayerAudioLink does for voice.
    ///
    /// Attach to the same GameObject as PlayerController.
    /// </summary>
    public class PlayerFootstepAudio : NetworkBehaviour
    {
        [Tooltip("Step clips and volumes per surface; shared with PlayerJumpLandAudio.")]
        [SerializeField, RequiredValue] private GroundSurfaceSoundsSO _sounds;
        [SerializeField, Range(0f, 0.3f)] private float _volumeVariance = 0.08f;

        [Header("Occlusion")]
        [Tooltip("Volume multiplier when listener and step source are on opposite sides of the hull.")]
        [SerializeField, Range(0f, 1f)] private float _occludedVolumeMultiplier = 0.35f;
        [Tooltip("Low-pass cutoff when the step is behind a wall; same as for voice.")]
        [SerializeField] private float _occludedLowPassCutoffHz = 1300f;

        [Header("Distance Falloff")]
        [Tooltip("Within this distance the footstep plays at full volume.")]
        [SerializeField] private float _minDistance = 3f;
        [Tooltip("Beyond this distance the footstep is inaudible.")]
        [SerializeField] private float _maxDistance = 18f;

        [Header("Footprints")]
        [Tooltip("Print quad side, m (the sole fills the middle of the square texture).")]
        [SerializeField, Range(0.15f, 0.8f)] private float _printSize = 0.34f;
        [Tooltip("Print center ahead of the ankle bone, m (the ankle sits over the heel half of the boot).")]
        [SerializeField, Range(0f, 0.2f)] private float _printToeOffset = 0.06f;
        [Tooltip("Toes turned out from the body direction, degrees (left foot left, right foot right).")]
        [SerializeField, Range(0f, 20f)] private float _printToeOut = 6f;
        [Tooltip("Minimum print distance from the body axis, m: the animated ankles nearly cross, a trail needs two lines.")]
        [SerializeField, Range(0f, 0.2f)] private float _minFootSpread = 0.08f;
        [Tooltip("Feet apart from the body axis when the first-person clone is hidden (timer bob), m.")]
        [SerializeField, Range(0f, 0.3f)] private float _fallbackFootSpacing = 0.11f;
        [Tooltip("Seconds a player print stays, including the fade.")]
        [SerializeField, Min(1f)] private float _printLifetimeSeconds = 240f;
        [Tooltip("Dither dissolve at the end of the lifetime, s.")]
        [SerializeField, Min(0.1f)] private float _printFadeSeconds = 30f;
        [Tooltip("Landing (jump, fall) on snow presses both boots in when the vertical impact speed is at least this, m/s " +
                 "(a jump lands at ~4-5; stepping off a curb is lower).")]
        [SerializeField, Min(0f)] private float _landPrintMinSpeed = 2.5f;
        [Tooltip("Landing prints: max boot distance ahead/behind the body, m (mid-air leg poses swing far).")]
        [SerializeField, Range(0f, 0.5f)] private float _landMaxAlong = 0.2f;

        private PlayerCameraController _cameraController;
        private PlayerGroundSurface _ground;
        private PlayerBodyAnimator _bodyAnimator;
        private VoiceProximityController _proximity;
        private SnowPrints _prints;
        private bool _fallbackLeft;
        private PlayerController _playerController;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private readonly Lazy<IAudioWriteService> _audio =
            new(() => ServiceLocator.Resolve<IAudioWriteService>());

        private IDisposable _proximitySubscription;
        private IDisposable _printsSubscription;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            _proximitySubscription = _registry.Value.Slot<VoiceProximityController>().Bind(proximity => { _proximity = proximity; return () => _proximity = null; });
            _printsSubscription = _registry.Value.Slot<SnowPrints>().Bind(prints => { _prints = prints; return () => _prints = null; });

            // 🦶 Only the OWNER reacts to bob steps — everyone else just plays what's told.
            if (!IsOwner || !IsLocalPlayer) return;

            var player = PlayerComponentsContainer.Of(this);
            _cameraController = player.CameraController;
            _ground = player.GroundSurface;
            _bodyAnimator = player.BodyAnimator;
            _playerController = player.PlayerController;
            if (_cameraController != null)
                _cameraController.OnBobStep += RequestStep;
            if (_playerController != null)
                _playerController.OnLanded += RequestLandPrints;
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();

            _proximitySubscription?.Dispose();
            _printsSubscription?.Dispose();

            if (!IsOwner || !IsLocalPlayer) return;

            if (_cameraController != null)
                _cameraController.OnBobStep -= RequestStep;
            if (_playerController != null)
                _playerController.OnLanded -= RequestLandPrints;
        }

        private void RequestStep()
        {
            if (PlayerGhost.LocalIsGhost) return; // a ghost makes no sound
            GroundSurface surface = _ground != null ? _ground.Current : GroundSurface.Snow;
            if (!_sounds.TryGetStep(surface, out SFXType clip, out float baseVolume)) return;

            float volume = Mathf.Clamp01(baseVolume + UnityEngine.Random.Range(-_volumeVariance, _volumeVariance));

            // Footprint only where the step sounds like snow (bound snow ground); each client re-checks its own ground.
            bool print = surface == GroundSurface.Snow;
            Vector3 printAt = default, printForward = default;
            if (print) GetPrintPose(out printAt, out printForward);

            // 🔊 Play locally first — the owner is also a listener, and NotMe RPCs skip them.
            PlayLocalStep(clip, transform.position, volume);
            if (print) SpawnPrint(printAt, printForward);
            // Net rule: world positions travel in the shared (floating-origin) frame.
            PlayStepRpc(clip, WorldOrigin.ToShared(transform.position), volume, print,
                print ? WorldOrigin.ToShared(printAt) : default, new Vector2(printForward.x, printForward.z));
        }

        // 📡 Owner → everyone. Each client resolves its own occlusion locally —
        // occlusion depends on the LISTENER's position, which differs per client.
        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Owner)]
        private void PlayStepRpc(SFXType clip, Vector3 sharedPosition, float baseVolume, bool print, Vector3 sharedPrintAt,
            Vector2 printForwardXZ)
        {
            PlayLocalStep(clip, WorldOrigin.FromShared(sharedPosition), baseVolume);
            if (print) SpawnPrint(WorldOrigin.FromShared(sharedPrintAt), new Vector3(printForwardXZ.x, 0f, printForwardXZ.y));
        }

        // Planted foot of the first-person clone (the legs that time the step), toes along the body, turned out a little.
        private void GetPrintPose(out Vector3 at, out Vector3 forward)
        {
            FirstPersonBody body = _bodyAnimator != null ? _bodyAnimator.FirstPerson : null;
            int foot = _cameraController != null ? _cameraController.LastStepFoot : -1;
            if (body != null && body.TryGetPlantedAnkle(foot, out Vector3 ankle, out bool isLeft))
            {
                FootPrintPose(ankle, isLeft, float.PositiveInfinity, out at, out forward);
                return;
            }
            _fallbackLeft = !_fallbackLeft;
            FallbackPrintPose(_fallbackLeft, out at, out forward);
        }

        // Owner: a snow landing (jump, fall) presses both boots in where the clone's ankles are at touchdown.
        private void RequestLandPrints(float impactSpeed)
        {
            if (PlayerGhost.LocalIsGhost || impactSpeed < _landPrintMinSpeed) return;
            if (_ground == null || _ground.Current != GroundSurface.Snow) return;

            FirstPersonBody body = _bodyAnimator != null ? _bodyAnimator.FirstPerson : null;
            Vector3 left, right;
            if (body != null && body.TryGetPlantedAnkle(0, out Vector3 leftAnkle, out _)
                             && body.TryGetPlantedAnkle(1, out Vector3 rightAnkle, out _))
            {
                // Mid-air poses can swing a leg far forward/back: keep both boots under the body.
                FootPrintPose(leftAnkle, true, _landMaxAlong, out left, out _);
                FootPrintPose(rightAnkle, false, _landMaxAlong, out right, out _);
            }
            else
            {
                FallbackPrintPose(true, out left, out _);
                FallbackPrintPose(false, out right, out _);
            }
            // One body direction over the wire; SpawnLandPrints turns each toe out.
            Vector3 forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;

            SpawnLandPrints(left, right, forward);
            LandPrintsRpc(WorldOrigin.ToShared(left), WorldOrigin.ToShared(right), new Vector2(forward.x, forward.z));
        }

        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Owner)]
        private void LandPrintsRpc(Vector3 sharedLeft, Vector3 sharedRight, Vector2 forwardXZ)
            => SpawnLandPrints(WorldOrigin.FromShared(sharedLeft), WorldOrigin.FromShared(sharedRight),
                new Vector3(forwardXZ.x, 0f, forwardXZ.y));

        private void SpawnLandPrints(Vector3 left, Vector3 right, Vector3 forward)
        {
            SpawnPrint(left, Quaternion.AngleAxis(-_printToeOut, Vector3.up) * forward);
            SpawnPrint(right, Quaternion.AngleAxis(_printToeOut, Vector3.up) * forward);
        }

        // The animated gait walks almost a single line (ankles ±3 cm): keep at least _minFootSpread to each side.
        private void FootPrintPose(Vector3 ankle, bool isLeft, float maxAlong, out Vector3 at, out Vector3 forward)
        {
            Vector3 bodyForward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
            Vector3 bodyRight = Vector3.Cross(Vector3.up, bodyForward);
            Vector3 offset = ankle - transform.position;
            float along = Mathf.Clamp(Vector3.Dot(offset, bodyForward), -maxAlong, maxAlong);
            float side = Vector3.Dot(offset, bodyRight);
            side = isLeft ? Mathf.Min(side, -_minFootSpread) : Mathf.Max(side, _minFootSpread);
            at = transform.position + bodyForward * (along + _printToeOffset) + bodyRight * side;
            forward = Quaternion.AngleAxis(isLeft ? -_printToeOut : _printToeOut, Vector3.up) * bodyForward;
        }

        // First-person clone hidden (timer bob): feet beside the root.
        private void FallbackPrintPose(bool isLeft, out Vector3 at, out Vector3 forward)
        {
            Vector3 bodyForward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
            Vector3 bodyRight = Vector3.Cross(Vector3.up, bodyForward);
            at = transform.position + bodyRight * (isLeft ? -_fallbackFootSpacing : _fallbackFootSpacing);
            forward = Quaternion.AngleAxis(isLeft ? -_printToeOut : _printToeOut, Vector3.up) * bodyForward;
        }

        private void SpawnPrint(Vector3 at, Vector3 forward)
        {
            if (_prints != null) _prints.TrySpawn(at, forward, _printSize, _printLifetimeSeconds, _printFadeSeconds);
        }

        private void PlayLocalStep(SFXType clip, Vector3 worldPosition, float baseVolume)
        {
            (float volume, float? lowPassCutoffHz) = ResolveOcclusion(worldPosition, baseVolume);
            var rolloff = new SFXRolloff(_minDistance, _maxDistance, AudioRolloffMode.Linear, lowPassCutoffHz);
            _audio.Value.PlaySFX(clip, worldPosition, volume, rolloff);
        }

        // 🧱 Single source of truth for "is this step behind the hull from the listener's
        // point of view" — volume ducking and low-pass cutoff always travel together,
        // so there's no way for one to fire without the other.
        private (float volume, float? lowPassCutoffHz) ResolveOcclusion(Vector3 sourceWorldPosition, float baseVolume)
        {
            if (_proximity == null) return (baseVolume, null);
            if (!_proximity.TryGetSpatialState(sourceWorldPosition, out var state)) return (baseVolume, null);
            if (!state.IsOccluded) return (baseVolume, null);

            return (baseVolume * _occludedVolumeMultiplier, _occludedLowPassCutoffHz);
        }
    }
}