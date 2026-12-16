using UnityEngine;
using VolumetricFogAndMist2;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Station/street look switch, local on every machine from StationDirector's replicated state. Stations are
    /// closed on all sides, so there is no sun there (the directional light costs a shadow cascade pass, ~75 casters,
    /// and per-pixel lighting for nothing) and the fog uses the station profile.
    /// Street (open leg): the sun fades in and the fog switches to the exterior profile. It starts early, while the
    /// passed exit gate is still closing; it ends late, close to the arrival trigger. At zero the Light component is
    /// disabled, so URP drops it (and its shadows). The fog profile is exterior while the sun level is above zero,
    /// so it flips at the start of a fade-in and at the end of a fade-out. In between the profiles are lerped by the sun level. Visual only, so local Time is fine.
    /// Volumetric fog keeps its look otherwise: it reads the sun only with a day/night cycle profile.
    /// The leg condition in force (LegConditionDirector) scales and tints the sun, tints the sky and may bring its own
    /// street fog profile; all of it rides the same street level, so stations stay untouched.
    /// </summary>
    public class StationSunGate : MonoBehaviour
    {
        [Tooltip("Seconds for a full fade in (leaving the station).")]
        [SerializeField, Min(0.1f)] private float _fadeInSeconds = 2f;
        [Tooltip("Seconds for a full fade out (approaching the station).")]
        [SerializeField, Min(0.1f)] private float _fadeOutSeconds = 3f;
        [Tooltip("Extra meters before the arrival trigger the fade-out must be done by. Smaller = the street lasts longer.")]
        [SerializeField, Min(0f)] private float _marginMeters = 8f;
        [Tooltip("The fade-in starts once the passed exit gate is at most this open (0 = fully closed, 1 = any).")]
        [SerializeField, Range(0f, 1f)] private float _exitGateOpennessToStart = 0.6f;
        [Tooltip("Fog profile at stations.")]
        [SerializeField] private VolumetricFogProfile _stationFogProfile;
        [Tooltip("Fog profile on the street.")]
        [SerializeField] private VolumetricFogProfile _streetFogProfile;

        private StationDirector _director;
        private LegConditionDirector _conditions;
        private RunSystems _systems;
        private TrainAuthority Train => _systems != null ? _systems.Train : null; // Null until the train spawns here.
        private Light _sun;
        private float _baseIntensity;
        private float _level = -1f; // 0..1; -1 = not applied yet (snap on first frame)
        private VolumetricFog _fog;
        private VolumetricFogProfile _fogOriginal;
        private VolumetricFogProfile _fogApplied;
        private VolumetricFogProfile _fogBlend;
        private VolumetricFogProfile _stationTinted; // own copy of the station profile, albedo from the station's color scheme
        private StationSite _tintSite;               // site the copy is tinted for (null = untinted)
        private bool _approaching;                   // sun target is 0: the next station is the one that matters
        private Camera _bgCamera;
        private Color _bgOriginal;

        private void Awake()
        {
            _systems = RunSystems.Of(this);
            _director = RunSystems.Find<StationDirector>(this);
            _conditions = RunSystems.Find<LegConditionDirector>(this);
            if (_stationFogProfile == null || _streetFogProfile == null)
                Debug.LogError($"[{nameof(StationSunGate)}] fog profiles are not assigned, fog stays as in the scene.", this);
        }

        private void OnDisable()
        {
            RestoreSun();
            RestoreFog();
            RestoreBackground();
        }

        /// <summary>0 at a station .. 1 on the open street (the sun's fade). Leg condition effects ride it.</summary>
        public float StreetLevel => Mathf.Max(0f, _level);

        /// <summary>Environment of the leg condition in force; null when Normal or none.</summary>
        public LegConditionLook ConditionEnvironment
        {
            get
            {
                LegConditionSO c = _conditions != null && _conditions.IsSpawned ? _conditions.Driving : null;
                return c != null && c != _conditions.Settings.Normal ? c.Environment : null;
            }
        }

        private void Update()
        {
            UpdateSun();
            UpdateFog();
        }

        private void UpdateSun()
        {
            if (_sun == null && !TryBindSun()) return;

            // Lead covers the fade-out at the current speed, so the sun is gone before the gates start opening.
            float lead = (Train != null ? Train.CurrentSpeed : 0f) * _fadeOutSeconds + _marginMeters;
            // Fade-in may start with the exit gate still closing; once on, only the fade-out distance can end it.
            float target = _director.IsOpenLeg(lead, _exitGateOpennessToStart) ? 1f : 0f;
            _approaching = target < 0.5f && _director.Phase == StationPhase.Cruising;
            float seconds = target > _level ? _fadeInSeconds : _fadeOutSeconds;
            _level = _level < 0f ? target : Mathf.MoveTowards(_level, target, Time.deltaTime / seconds);

            LegConditionLook env = ConditionEnvironment;
            float scale = env != null ? env.SunIntensity : 1f;
            // No sun at all (polar night) drops the light: no shadow cascades for nothing.
            bool on = _level > 0f && scale > 0.001f;
            if (_sun.enabled != on) _sun.enabled = on;
            if (on) _sun.intensity = _baseIntensity * _level * scale;
            // The color has one writer (VoidDirectionalLightCorruption); the condition's tint rides along.
            WeatherOverrides.HasSunTint = env != null;
            WeatherOverrides.SunTint = env != null ? env.SunTint : Color.white;
            UpdateBackground(env);
        }

        // Camera clear color: black at stations, the scene's sky color on the street (follows the sun level).
        private void UpdateBackground(LegConditionLook env)
        {
            Camera cam = Camera.main;
            if (cam == null || cam.clearFlags != CameraClearFlags.SolidColor) return;
            if (cam != _bgCamera)
            {
                RestoreBackground();
                _bgCamera = cam;
                _bgOriginal = cam.backgroundColor;
            }
            Color street = env != null ? Color.Lerp(_bgOriginal, env.Sky, env.Sky.a) : _bgOriginal;
            street.a = _bgOriginal.a;
            cam.backgroundColor = Color.Lerp(Color.black, street, _level);
        }

        private void RestoreBackground()
        {
            if (_bgCamera != null) _bgCamera.backgroundColor = _bgOriginal;
            _bgCamera = null;
        }

        private void UpdateFog()
        {
            if (_level < 0f || _stationFogProfile == null || _streetFogProfile == null) return;

            // The volume stays inactive until the player camera binds (FogPlayerAnchor), and is recreated on restart.
            if (_fog == null)
            {
                var fogs = VolumetricFog.volumetricFogs;
                if (fogs.Count == 0) return;
                _fog = fogs[0];
                _fogOriginal = _fog.profile;
                _fogApplied = null;
            }

            // The leg condition may bring its own street profile (whiteout, polar night, starfall tint).
            LegConditionLook env = ConditionEnvironment;
            VolumetricFogProfile street = env != null && env.FogProfile != null ? env.FogProfile : _streetFogProfile;
            VolumetricFogProfile station = StationProfile();

            // The blend follows the sun level, so it inherits the early fade-in and late fade-out.
            if (_level > 0f && _level < 1f)
            {
                if (_fogBlend == null) _fogBlend = Instantiate(_stationFogProfile); // own copy: Lerp writes into it
                BlendFog(_fogBlend, station, street, _level);
                _fog.settings = _fogBlend;
                _fogApplied = _fogBlend;
                return;
            }

            VolumetricFogProfile wanted = _level >= 1f ? street : station;
            if (_fogApplied == wanted) return;
            _fog.settings = wanted; // shared asset reference: never instantiate (would copy per fog)
            _fogApplied = wanted;
        }

        /// <summary>
        /// Writes the station -> street blend at <paramref name="level"/> into <paramref name="blend"/>.
        /// VolumetricFogProfile.Lerp flips distantFog as a bool at 0.5 (the station profile has it off, the street on),
        /// which popped the far fog (and the far-tier facades behind it) in and out mid-fade. Here the side that has it
        /// lends all its distant-fog settings and fades in by color alpha, which scales the shader's opacity linearly
        /// (DistantFog.shader: alpha = sum * _Color.a).
        /// </summary>
        public static void BlendFog(VolumetricFogProfile blend, VolumetricFogProfile station, VolumetricFogProfile street, float level)
        {
            blend.Lerp(station, street, level);
            if (station.distantFog == street.distantFog) return;

            VolumetricFogProfile from = street.distantFog ? street : station;
            float weight = street.distantFog ? level : 1f - level;
            blend.distantFogShowInEditMode = from.distantFogShowInEditMode;
            blend.distantFogStartDistance = from.distantFogStartDistance;
            blend.distantFogDistanceDensity = from.distantFogDistanceDensity;
            blend.distantFogMaxHeight = from.distantFogMaxHeight;
            blend.distantFogHeightDensity = from.distantFogHeightDensity;
            blend.distantFogColor = from.distantFogColor;
            blend.distantFogColor.a *= weight;
            blend.distantFogDiffusionIntensity = from.distantFogDiffusionIntensity;
            blend.distantFogRenderQueue = from.distantFogRenderQueue;
            blend.distantFogBaseAltitude = from.distantFogBaseAltitude;
            blend.distantFogSymmetrical = from.distantFogSymmetrical;
            blend.distantFogTransparencySupport = from.distantFogTransparencySupport;
            blend.distantFogNoise = from.distantFogNoise;
            blend.distantFogNoiseTexture = from.distantFogNoiseTexture;
            blend.distantFogDistanceNoiseScale = from.distantFogDistanceNoiseScale;
            blend.distantFogDistanceNoiseStrength = from.distantFogDistanceNoiseStrength;
            blend.distantFogDistanceNoiseMaxDistance = from.distantFogDistanceNoiseMaxDistance;
            blend.distantFogNoiseWindDirection = from.distantFogNoiseWindDirection;
            blend.distantFog = weight > 0f;
        }

        // Station fog profile for the station in play: the scene asset, or its copy tinted by that station's scheme.
        // Retargets while the street profile is on screen (or when the train is already in the next station), so the tint never jumps.
        private VolumetricFogProfile StationProfile()
        {
            StationSite site = _director != null && _director.IsSpawned
                ? _director.GetSite(_director.StationIndex + (_approaching ? 1 : 0))
                : null;
            bool offscreen = _level >= 1f || _director.Phase != StationPhase.Cruising;
            if (site != null && site != _tintSite && (_tintSite == null || offscreen))
            {
                if (_stationTinted == null) _stationTinted = Instantiate(_stationFogProfile);
                _tintSite = site;
                Color baseline = _stationFogProfile.albedo;
                _stationTinted.albedo = site.TryGetFogAlbedo(baseline, out Color tinted) ? tinted : baseline;
                if (_fog != null && _fogApplied == _stationTinted) _fog.UpdateMaterialProperties();
            }
            return _stationTinted != null ? _stationTinted : _stationFogProfile;
        }

        private void OnDestroy()
        {
            if (_fogBlend != null) Destroy(_fogBlend);
            if (_stationTinted != null) Destroy(_stationTinted);
        }

        private bool TryBindSun()
        {
            _sun = RenderSettings.sun;
            if (_sun == null) return false;
            _baseIntensity = _sun.intensity;
            _level = -1f;
            return true;
        }

        private void RestoreSun()
        {
            if (_sun == null) return;
            _sun.intensity = _baseIntensity;
            WeatherOverrides.HasSunTint = false;
            _sun.enabled = true;
            _sun = null;
        }

        private void RestoreFog()
        {
            if (_fog != null && _fogOriginal != null) _fog.settings = _fogOriginal;
            _fog = null;
            _fogApplied = null;
        }
    }
}
