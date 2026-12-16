using Avgurenok.API;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Heat-loss screen of the LOCAL player: the only way a player reads their warmth (no numbers or bars).
    /// Stages by PlayerWarmth.Value 100..0: ~85 frost edges, ~70 warm tones drain, ~50 view narrows,
    /// ~20 full-screen frost (capped, the world stays readable), 0 everything maxed (freezing: HP drains).
    /// A layer of the HUD canvas below every HUD element (<see cref="HudOrder.HeatLoss"/>).
    /// Color channels are deltas in GlobalVolumeCompositor; the Volume is never touched directly. Owner only.
    /// </summary>
    [DefaultExecutionOrder(130)] // after TrainWarmthPostFX (120), before GlobalVolumeCompositor (200)
    public class HeatLossScreenFX : MonoBehaviour, IGlobalVolumeEffectSource
    {
        [Header("Sprites")]
        [SerializeField] private Sprite _frostEdges;   // Frozen_screen_effect_0
        [SerializeField] private Sprite _frostFull;    // Frozen_screen_effect_1_FULL
        [SerializeField] private Sprite _pain;         // Pain_screen_effect (frost edges mirrored, blood red)

        [Header("Stages (warmth 100..0: x = stage starts, y = full strength)")]
        // "Warmth" names are deliberately new: old names (_edgesRange...) in Player.prefab hold ascending
        // frostbite ranges that would invert the screen.
        [SerializeField] private Vector2 _edgesWarmth = new(85f, 10f);
        [SerializeField] private Vector2 _chillWarmth = new(70f, 25f);
        [SerializeField] private Vector2 _narrowWarmth = new(50f, 4f);
        [SerializeField] private Vector2 _fullFrostWarmth = new(20f, 1f);

        [Header("Warm tone loss (deltas at full stage)")]
        [SerializeField, Range(-60f, 0f)] private float _temperature = -30f;
        [SerializeField, Range(-100f, 0f)] private float _saturation = -40f;
        [SerializeField, Range(-40f, 0f)] private float _contrast = -6f;
        [SerializeField, Range(-2f, 0f)] private float _exposureEv = -0.2f;

        [Header("View narrowing")]
        [Tooltip("Vignette.intensity at full stage (PixelVignette, drawn at 270p). MAX-combined with the other " +
                 "sources, so it only shows once it passes the profile's own 0.25.")]
        [SerializeField, Range(0f, 1f)] private float _narrowVignetteIntensity = 0.8f;

        [Header("Full frost")]
        [Tooltip("Final opacity of the full-screen frost sprite at zero warmth.")]
        [SerializeField, Range(0f, 1f)] private float _fullFrostMaxAlpha = 0.55f;

        [Header("Pain (any hit except heat loss; drawn over the frost)")]
        [Tooltip("Damage that gives full strength (the owl's 60).")]
        [SerializeField, Min(1f)] private float _painFullDamage = 60f;
        [Tooltip("Strength = (damage / full) ^ this: <1 keeps mid hits (knife 26) clearly visible.")]
        [SerializeField, Range(0.2f, 1f)] private float _painCurve = 0.6f;
        [Tooltip("Seconds at full alpha before fading, at full strength.")]
        [SerializeField, Min(0f)] private float _painHold = 0.6f;
        [Tooltip("Fade-out seconds at full strength (scaled down for weaker hits).")]
        [SerializeField, Min(0.1f)] private float _painFade = 4f;
        [Tooltip("Overscale of the pain sprite; the shake never moves farther than this margin, so edges never show.")]
        [SerializeField, Range(1f, 1.2f)] private float _painOverscale = 1.06f;
        [Tooltip("Shake frequency (Hz).")]
        [SerializeField, Min(0.5f)] private float _painShakeHz = 14f;

        [Tooltip("Speed at which the screen catches up to the server value (units/sec). Smooths network quantization.")]
        [SerializeField, Min(1f)] private float _followSpeed = 40f;

        public float ExposureEvDelta { get; private set; }
        public float LensDistortionDelta => 0f;
        public float TemperatureDelta { get; private set; }
        public float TintDelta => 0f;
        public float SaturationDelta { get; private set; }
        public float ContrastDelta { get; private set; }
        public float FogAttenuationMultiplier => 1f;
        public float VignetteIntensity { get; private set; }
        public Color VignetteColor => Color.black;

        private PlayerComponentsContainer _player;
        private PlayerWarmth _warmth;
        private RuntimeSlot<LegConditionEnvironment> _condition; // leg condition frost-edge floor (hard frost)
        private GlobalVolumeCompositor _compositor;
        private bool _registered;

        private GameObject _canvasRoot;
        private Image _edges;
        private Image _full;
        private Image _painImage;

        private PlayerHealth _painSource;
        private float _painDecayRate; // level units per second once the hold is over
        private float _painHoldLeft;
        private float _painLevel;     // current 0..1, alpha and shake amplitude

        private float _shown = PlayerWarmth.Max;
        private PlayerSpectateView _lastWatched;

        private void Update()
        {
            if (!ResolveLocal())
            {
                Teardown();
                return;
            }

            // A ghost can't freeze: no frost on its screen, whatever killed it. Watching a living contributor, it sees
            // their frost (their warmth arrives through PlayerSpectateView; the grade deltas here stay silenced).
            PlayerSpectateView watched = PlayerGhost.LocalSpectateTarget != null ? PlayerGhost.LocalSpectateTarget.SpectateView : null;
            float target = watched != null ? watched.Warmth
                : PlayerGhost.LocalIsGhost ? PlayerWarmth.Max
                : _player.Health.IsDead && _player.Health.DeathCause == PlayerDeathCause.HeatLoss
                ? 0f
                : _warmth.Value;
            if (watched != _lastWatched)
            {
                _lastWatched = watched;
                _shown = target; // a new pair of eyes: no thaw or freeze animation between them
            }
            if (PlayerGhost.LocalIsGhost && watched == null) _shown = target;
            _shown = Mathf.MoveTowards(_shown, target, _followSpeed * Time.deltaTime);

            Apply(_shown);
            ApplyPain();
        }

        private void HandlePain(int damage)
        {
            float strength = Mathf.Pow(Mathf.Clamp01(damage / _painFullDamage), _painCurve);
            if (strength < _painLevel) return; // a weaker hit never cuts a strong one short
            _painLevel = strength;
            _painHoldLeft = _painHold * strength;
            _painDecayRate = 1f / _painFade; // full strength fades in _painFade, weaker hits proportionally sooner
        }

        /// <summary>Short local flash (knife self-cut strokes): no hold, gone in <paramref name="seconds"/>.</summary>
        private void HandlePainFlash(float peak, float seconds)
        {
            if (peak < _painLevel) return;
            _painLevel = peak;
            _painHoldLeft = 0f;
            _painDecayRate = peak / Mathf.Max(0.05f, seconds);
        }

        private void ApplyPain()
        {
            if (_painHoldLeft > 0f) _painHoldLeft -= Time.deltaTime;
            else if (_painLevel > 0f)
                _painLevel = Mathf.Max(0f, _painLevel - Time.deltaTime * _painDecayRate);

            bool hidden = PlayerGhost.LocalIsGhost || _player.Health.IsDead;
            if (hidden) _painLevel = 0f;
            float alpha = _painLevel * _painLevel * (3f - 2f * _painLevel); // eased tail
            SetAlpha(_painImage, alpha);
            if (_painImage == null || alpha <= 0.002f) return;

            // Shake: scale and offset jitter inside the overscale margin, so the sprite's edges never enter the screen.
            var rt = (RectTransform)_painImage.transform;
            Vector2 size = ((RectTransform)_canvasRoot.transform).rect.size;
            float t = Time.time * _painShakeHz;
            float amp = _painLevel;
            float marginScale = _painOverscale - 1f;
            float scale = 1f + marginScale * (0.55f + 0.45f * amp * Mathf.PerlinNoise(t, 7.3f));
            Vector2 room = size * (scale - 1f) * 0.5f; // max offset still fully covering the screen
            Vector2 n = new(Mathf.PerlinNoise(t, 1.1f) * 2f - 1f, Mathf.PerlinNoise(3.7f, t) * 2f - 1f);
            rt.localScale = new Vector3(scale, scale, 1f);
            rt.anchoredPosition = Vector2.Scale(room, n) * amp;
        }

        private void OnDisable() => Teardown();

        private void OnDestroy()
        {
            _condition?.Dispose();
            Teardown();
        }

        /// <summary>Local player instance only. Resolved lazily because the network spawn arrives after OnEnable.</summary>
        private bool ResolveLocal()
        {
            if (_player == null) _player = PlayerComponentsContainer.Of(this);
            if (_player == null || !_player.IsSpawned || !_player.IsOwner || !_player.IsLocalPlayer) return false;

            if (_warmth == null) _warmth = _player.Warmth;
            if (_painSource == null && _player.Health != null)
            {
                _painSource = _player.Health;
                _painSource.OnPain += HandlePain;
                _painSource.OnPainFlash += HandlePainFlash;
            }
            if (_warmth == null) return false;

            if (_compositor == null) _compositor = _player.GetComponentInChildren<GlobalVolumeCompositor>(true);
            if (!_registered && _compositor != null)
            {
                _compositor.Register(this);
                _registered = true;
            }

            if (_canvasRoot == null && _player.CameraController != null && _player.CameraController.Camera != null)
                BuildCanvas(_player.CameraController.Camera);
            return true;
        }

        private void Teardown()
        {
            if (_registered && _compositor != null) _compositor.Unregister(this);
            _registered = false;

            ExposureEvDelta = 0f;
            TemperatureDelta = 0f;
            SaturationDelta = 0f;
            ContrastDelta = 0f;
            VignetteIntensity = 0f;
            _shown = PlayerWarmth.Max;

            if (_painSource != null)
            {
                _painSource.OnPain -= HandlePain;
                _painSource.OnPainFlash -= HandlePainFlash;
            }
            _painSource = null;
            _painLevel = 0f;
            _painHoldLeft = 0f;

            if (_canvasRoot != null) Destroy(_canvasRoot);
            _canvasRoot = null;
        }

        private void Apply(float warmth)
        {
            bool frozen = warmth <= 0f;

            float edges = Stage(_edgesWarmth, warmth);
            float chill = Stage(_chillWarmth, warmth);
            float narrow = Stage(_narrowWarmth, warmth);
            float full = Stage(_fullFrostWarmth, warmth);

            TemperatureDelta = _temperature * chill;
            SaturationDelta = _saturation * chill;
            ContrastDelta = _contrast * chill;
            ExposureEvDelta = _exposureEv * chill;

            _condition ??= ServiceLocator.Resolve<IRuntimeRegistry>().Slot<LegConditionEnvironment>();
            float floor = _condition.TryGet(out LegConditionEnvironment condition) && !PlayerGhost.LocalIsGhost ? condition.FrostEdges : 0f;
            SetAlpha(_edges, frozen ? 1f : Mathf.Max(edges, floor));
            SetAlpha(_full, _fullFrostMaxAlpha * (frozen ? 1f : full * full)); // transparent for long, then quickly up

            VignetteIntensity = _narrowVignetteIntensity * narrow;

            if (_canvasRoot != null)
                _canvasRoot.SetActive((warmth < PlayerWarmth.Max - 0.01f || _painLevel > 0f || floor > 0.002f) && !PlayerDeathCamera.IsActive);
        }

        private static float Stage(Vector2 range, float value)
        {
            float t = Mathf.InverseLerp(range.x, range.y, value);
            return t * t * (3f - 2f * t); // smoothstep: stages ease in and out
        }

        private static void SetAlpha(Graphic graphic, float alpha)
        {
            if (graphic == null) return;
            Color c = graphic.color;
            c.a = alpha;
            graphic.color = c;
            graphic.enabled = alpha > 0.002f;
        }

        private void BuildCanvas(Camera camera)
        {
            _canvasRoot = HudCanvas.CreateLayer(camera, "[HeatLossScreen]", HudOrder.HeatLoss, pixelPerfect: false).gameObject;

            _edges = AddLayer("FrostEdges", _frostEdges, Color.white);
            _full = AddLayer("FrostFull", _frostFull, Color.white);
            _painImage = AddLayer("Pain", _pain, Color.white); // last child: always over the frost

            _canvasRoot.SetActive(false);
        }

        private Image AddLayer(string layerName, Sprite sprite, Color color)
        {
            if (sprite == null) return null; // sprite not assigned: skip the layer

            var go = new GameObject(layerName, typeof(RectTransform)) { layer = _canvasRoot.layer };
            go.transform.SetParent(_canvasRoot.transform, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            var image = go.AddComponent<Image>();
            image.sprite = sprite;
            image.color = new Color(color.r, color.g, color.b, 0f);
            image.raycastTarget = false;
            image.enabled = false;
            return image;
        }
    }
}
