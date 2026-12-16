using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Visual half of the Adrenalin boost; only reads AdrenalinBoostState.IsBoosted, never writes it.
    /// Personal effect: disabled for non-owned instances, so a teammate's boost never touches my screen.
    /// FOV widen is a percentage of the camera's CURRENT horizontal FOV each frame, so it scales with
    /// run/crouch and VoidDread pull-in. Exposure and Lens Distortion go through GlobalVolumeCompositor
    /// (summed with TrainWarmthPostFX) to avoid last-writer-wins races.
    /// </summary>
    [DefaultExecutionOrder(100)]
    public class AdrenalinCameraFX : NetworkBehaviour, ICameraEffectSource, IGlobalVolumeEffectSource
    {
        [Header("Source")]
        [Tooltip("Same player's boost state — this component only reads IsBoosted, never writes it.")]
        [SerializeField, RequiredValue] private AdrenalinBoostState _boostState;
        [Tooltip("Same rig's compositor — mirrors VoidDreadCameraFX's registration pattern.")]
        [SerializeField, RequiredValue] private CameraEffectsCompositor _compositor;
        [Tooltip("Same rig. Sole writer of GlobalGameRenderingVolume; Exposure/LensDistortion go only through it.")]
        [SerializeField, RequiredValue] private GlobalVolumeCompositor _globalVolumeCompositor;
        [Tooltip("Local player's camera — read every frame for its CURRENT fieldOfView (see class doc).")]
        [SerializeField, RequiredValue] private Camera _camera;

        [Header("FOV Widen")]
        [Tooltip("The view widens by this percentage of the current FOV while the boost is active.")]
        [SerializeField, Range(0f, 30f)] private float _fovWidenPercent = 8f;
        [Tooltip("Rise/fall speed of the FOV effect (Lerp, 1/sec).")]
        [SerializeField] private float _fovLerpSpeed = 4f;

        [Header("Shake")]
        [Tooltip("Small constant camera tremor for the whole boost (summed with VoidDread via the compositor).")]
        [SerializeField] private float _shakeAmplitude = 0.015f;
        [SerializeField] private float _shakeFrequency = 22f;
        [SerializeField] private float _shakeLerpSpeed = 5f;

        [Header("Global Volume — Exposure (night-vision-lite)")]
        [Tooltip("EV added to Exposure while MY boost is active. Summed with TrainWarmthPostFX, " +
                 "which may be pulling exposure down at the same time.")]
        [SerializeField] private float _exposureBoost = 0.6f;
        [SerializeField] private float _exposureLerpSpeed = 3f;

        [Header("Global Volume — Lens Distortion")]
        [Tooltip("Lens Distortion intensity added while MY boost is active. NEGATIVE bulges the frame " +
                 "outward. Keep it subtle: it underlines the FOV widen. The profile rests at 0.")]
        [SerializeField, Range(-1f, 0f)] private float _lensDistortionIntensity = -0.25f;
        [SerializeField] private float _lensDistortionLerpSpeed = 3f;

        // ─── ICameraEffectSource ───────────────────────────────────────────────────

        public Vector3 ShakeOffset { get; private set; }
        public float LeanRollDegrees => 0f;
        public float FOVDeltaDegrees { get; private set; }

        // ─── IGlobalVolumeEffectSource ─────────────────────────────────────────────

        public float ExposureEvDelta { get; private set; }
        public float LensDistortionDelta { get; private set; }
        public float TemperatureDelta => 0f;
        public float TintDelta => 0f;
        public float SaturationDelta => 0f;
        public float ContrastDelta => 0f;
        public float FogAttenuationMultiplier => 1f;

        // ─── Private ──────────────────────────────────────────────────────────────

        private float _currentShakeWeight;
        private float _shakeSeedX;
        private float _shakeSeedY;
        private bool _isActiveForLocalPlayer;

        // ─── Lifecycle ────────────────────────────────────────────────────────────

        private void Awake()
        {
            // Two independent Perlin axes need different seeds or X/Y shake would be perfectly correlated.
            _shakeSeedX = Random.Range(0f, 1000f);
            _shakeSeedY = Random.Range(0f, 1000f);
        }

        public override void OnNetworkSpawn()
        {
            if (!IsOwner || !IsLocalPlayer)
            {
                enabled = false; // Update() never runs at all for remote instances on this client
                return;
            }

            _isActiveForLocalPlayer = true;
            _compositor.Register(this);
            _globalVolumeCompositor.Register(this);
        }

        public override void OnNetworkDespawn()
        {
            if (!_isActiveForLocalPlayer) return;
            _isActiveForLocalPlayer = false;

            _compositor.Unregister(this);
            _globalVolumeCompositor.Unregister(this);
            ForceFxOff();
        }

        private void Update()
        {
            if (!_isActiveForLocalPlayer) return;

            bool isBoosted = _boostState.IsBoosted;
            TickFOV(isBoosted);
            TickShake(isBoosted);
            TickGlobalVolumeChannels(isBoosted);
        }

        // ─── FOV ──────────────────────────────────────────────────────────────────

        private void TickFOV(bool isBoosted)
        {
            float target = isBoosted ? CameraFov.CurrentHorizontal(_camera) * (_fovWidenPercent / 100f) : 0f;
            FOVDeltaDegrees = Mathf.Lerp(FOVDeltaDegrees, target, _fovLerpSpeed * Time.deltaTime);
        }

        // ─── Shake ────────────────────────────────────────────────────────────────

        private void TickShake(bool isBoosted)
        {
            float targetWeight = isBoosted ? 1f : 0f;
            _currentShakeWeight = Mathf.Lerp(_currentShakeWeight, targetWeight, _shakeLerpSpeed * Time.deltaTime);

            if (_currentShakeWeight <= 0.0001f)
            {
                ShakeOffset = Vector3.zero;
                return;
            }

            float t = Time.time * _shakeFrequency;
            float x = (Mathf.PerlinNoise(_shakeSeedX, t) - 0.5f) * 2f;
            float y = (Mathf.PerlinNoise(_shakeSeedY, t) - 0.5f) * 2f;
            ShakeOffset = new Vector3(x, y, 0f) * (_shakeAmplitude * _currentShakeWeight);
        }

        // ─── Global Volume Channels ─────────────────────────────────────────────────

        private void TickGlobalVolumeChannels(bool isBoosted)
        {
            float exposureTarget = isBoosted ? _exposureBoost : 0f;
            ExposureEvDelta = Mathf.MoveTowards(ExposureEvDelta, exposureTarget, _exposureLerpSpeed * Time.deltaTime);

            float distortionTarget = isBoosted ? _lensDistortionIntensity : 0f;
            LensDistortionDelta = Mathf.MoveTowards(LensDistortionDelta, distortionTarget, _lensDistortionLerpSpeed * Time.deltaTime);
        }

        /// <summary>Idempotent choke point back to the safe/off state — mirrors VoidDreadCameraFX.ForceDreadFxOff.</summary>
        private void ForceFxOff()
        {
            ShakeOffset = Vector3.zero;
            FOVDeltaDegrees = 0f;
            _currentShakeWeight = 0f;
            ExposureEvDelta = 0f;
            LensDistortionDelta = 0f;
        }
    }
}