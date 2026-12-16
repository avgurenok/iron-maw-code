using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Visual half of "losing the train's warmth". Reports deltas to GlobalVolumeCompositor —
    /// never writes any HDRP parameter itself, because Exposure is shared with AdrenalinCameraFX.
    ///
    /// Channel ownership (no overlap with VoidDreadCameraFX by construction):
    /// VoidDread requests Vignette (MAX-combined) + owns its glitch pass.
    /// This owns WhiteBalance / Fog / ColorAdjustments.saturation + .contrast, SHARES Exposure additively.
    /// Nothing is claimed twice, so both systems can peak simultaneously without fighting.
    ///
    /// Design intent: the world does not get scarier as you walk away — it gets POORER. Warmth leaves first
    /// (nobody consciously notices), then light and distance, then colour itself. Every value
    /// here is a subtraction. Restoration on the way back is the same ramp run backwards at the
    /// same speed, which is the entire teaching mechanism: three steps toward the train and the
    /// world visibly warms up again. Do not slow the return down for drama. 🧊
    /// </summary>
    [DefaultExecutionOrder(120)] // after TrainWarmthDirector, before GlobalVolumeCompositor (200)
    public class TrainWarmthPostFX : MonoBehaviour, IGlobalVolumeEffectSource
    {
        [Header("Refs")]
        [Tooltip("Same rig. The only writer of GlobalGameRenderingVolume.")]
        [SerializeField, RequiredValue] private GlobalVolumeCompositor _compositor;

        [Tooltip("Director on the SAME prefab. Direct reference, not the registry; see TrainWarmthDirector.IsLocalAuthority.")]
        [SerializeField, RequiredValue] private TrainWarmthDirector _director;

        [Header("Chill: warmth fades (up to the first threshold)")]
        [Tooltip("White Balance temperature delta at full ChillT. Negative = colder. " +
                 "Keep it gentle: the image should stop being warm, not turn BLUE.")]
        [SerializeField, Range(-40f, 0f)] private float _temperatureAtFullChill = -12f;

        [Tooltip("White Balance tint delta at full ChillT. Shares the channel with the severed tint and the values ADD, " +
                 "so keep it small. Positive (green) plus cold temperature = the color of SHADE, away from any fire.")]
        [SerializeField, Range(-15f, 15f)] private float _tintAtFullChill = 4f;

        [Tooltip("Contrast delta at full ChillT. Down only: fire is the only source of hard shadows, so without it " +
                 "the image turns MILKY, not dark. The only channel that hits FORM rather than brightness or color.")]
        [SerializeField, Range(-40f, 0f)] private float _contrastAtFullChill = -9f;

        [Header("Dim: light fades (tier 1 to tier 2)")]
        [Tooltip("Exposure delta (EV) at full DimT. Adds to adrenaline rather than fighting it.")]
        [SerializeField, Range(-2f, 0f)] private float _exposureEvAtFullDim = -0.55f;

        [Tooltip("Visibility multiplier at full DimT. Lower = fog closes in (volumetric density x 1/value). " +
                 "Not cosmetic: it physically shortens visibility and pressures decisions.")]
        [SerializeField, Range(0.2f, 1f)] private float _fogMultiplierAtFullDim = 0.6f;

        [Tooltip("Saturation delta at full DimT; slight desaturation before the critical tier.")]
        [SerializeField, Range(-200f, 0f)] private float _saturationAtFullDim = -18f;

        [Header("Severed: color dies (tier 2 to tier 3)")]
        [Tooltip("Extra Exposure delta (EV) at full SeveredT, on top of Dim.")]
        [SerializeField, Range(-2f, 0f)] private float _exposureEvAtFullSevered = -0.4f;

        [Tooltip("Extra Fog multiplier on top of Dim (multiplied).")]
        [SerializeField, Range(0.2f, 1f)] private float _fogMultiplierAtFullSevered = 0.75f;

        [Tooltip("Extra saturation delta on top of Dim. Target is nearly gray, but NOT zero.")]
        [SerializeField, Range(-200f, 0f)] private float _saturationAtFullSevered = -45f;

        [Tooltip("White Balance tint delta at full SeveredT. Positive shifts toward green, " +
                 "the color of a failing phosphor rather than 'dramatic desaturation'.")]
        [SerializeField, Range(-30f, 30f)] private float _tintAtFullSevered = 11f;

        [Header("Fallback")]
        [Tooltip("Decay speed toward neutral (1/sec) when the director is gone (death, despawn, scene change).")]
        [SerializeField, Min(0.1f)] private float _fallbackDecaySpeed = 1.5f;

        public float ExposureEvDelta { get; private set; }
        public float LensDistortionDelta => 0f;
        public float TemperatureDelta { get; private set; }
        public float TintDelta { get; private set; }
        public float SaturationDelta { get; private set; }
        public float ContrastDelta { get; private set; }
        public float FogAttenuationMultiplier { get; private set; } = 1f;

        private bool _isRegistered;

        private void OnDisable()
        {
            UnregisterFromCompositor();
            ResetChannels();
        }

        private void Update()
        {
            // IsLocalAuthority is set in OnNetworkSpawn (after OnEnable), so registration is lazy; remote instances never register.
            if (!_director.IsLocalAuthority)
            {
                UnregisterFromCompositor();
                return;
            }

            if (!_isRegistered)
            {
                _compositor.Register(this);
                _isRegistered = true;
            }

            if (!_director.HasTrain)
            {
                DecayToNeutral();
                return;
            }

            ApplyStages(_director.ChillT, _director.DimT, _director.SeveredT);
        }

        private void UnregisterFromCompositor()
        {
            if (!_isRegistered) return;
            _isRegistered = false;
            _compositor.Unregister(this);
        }

        private void ApplyStages(float chillT, float dimT, float severedT)
        {
            TemperatureDelta = _temperatureAtFullChill * chillT;
            ContrastDelta = _contrastAtFullChill * chillT;

            // ChillT saturates at tier 1 and stays, forming a base under the severed tint; opposite
            // signs pass through neutral on purpose (shade gives way to phosphor).
            TintDelta = _tintAtFullChill * chillT + _tintAtFullSevered * severedT;

            ExposureEvDelta = _exposureEvAtFullDim * dimT + _exposureEvAtFullSevered * severedT;
            SaturationDelta = _saturationAtFullDim * dimT + _saturationAtFullSevered * severedT;

            // Multipliers compound: severed tightens fog on top of dim.
            FogAttenuationMultiplier =
                Mathf.Lerp(1f, _fogMultiplierAtFullDim, dimT) *
                Mathf.Lerp(1f, _fogMultiplierAtFullSevered, severedT);
        }

        private void DecayToNeutral()
        {
            float step = _fallbackDecaySpeed * Time.deltaTime;
            TemperatureDelta = Mathf.MoveTowards(TemperatureDelta, 0f, Mathf.Abs(_temperatureAtFullChill) * step);
            TintDelta = Mathf.MoveTowards(TintDelta, 0f,
                (Mathf.Abs(_tintAtFullChill) + Mathf.Abs(_tintAtFullSevered)) * step + 0.01f);
            ExposureEvDelta = Mathf.MoveTowards(ExposureEvDelta, 0f, step);
            SaturationDelta = Mathf.MoveTowards(SaturationDelta, 0f, 100f * step);
            ContrastDelta = Mathf.MoveTowards(ContrastDelta, 0f, Mathf.Abs(_contrastAtFullChill) * step + 0.01f);
            FogAttenuationMultiplier = Mathf.MoveTowards(FogAttenuationMultiplier, 1f, step);
        }

        private void ResetChannels()
        {
            TemperatureDelta = 0f;
            TintDelta = 0f;
            ExposureEvDelta = 0f;
            SaturationDelta = 0f;
            ContrastDelta = 0f;
            FogAttenuationMultiplier = 1f;
        }
    }
}
