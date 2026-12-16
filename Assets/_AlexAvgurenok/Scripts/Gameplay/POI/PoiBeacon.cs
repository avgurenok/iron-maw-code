using Unity.Scripting.LifecycleManagement;
using System;
using System.Collections.Generic;
using Avgurenok.API;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    public enum BeaconScaleMode
    {
        WorldFixed,
        ConstantScreenSize,
        MinimumScreenSize
    }

    /// <summary>
    /// Long-range signal light on top of a point of interest. Fades in/out by distance,
    /// occlusion and blink pattern. Fully client-side and deterministic — costs zero
    /// network traffic. 🔦
    ///
    /// No mesh, no Renderer — BeaconGlowFeature draws the signal as a fullscreen,
    /// screen-space glow from ScreenPosition/ScreenRadius/EmissiveColor below. Two problems a
    /// mesh quad couldn't solve at once: a real quad is clipped by the CAMERA'S OWN far plane
    /// before ZTest Always ever runs (clip-space clipping happens ahead of the fragment stage),
    /// and Small Mesh Culling silently drops anything that projects smaller than the project's
    /// screen-percentage floor — exactly what this signal is supposed to do at 200m. Projecting
    /// the position ourselves (WorldToViewportPoint, not a vertex pipeline) sidesteps both;
    /// same technique BlackHoleDistortionPass already uses in this project for the identical
    /// "must read from any distance" requirement.
    ///
    /// This class still owns the only occlusion check that matters (_occluders below):
    /// whatever's on that mask genuinely blocks the beacon (IsSignalVisible goes false);
    /// everything else can't, by construction.
    /// </summary>
    [DisallowMultipleComponent]
    public partial class PoiBeacon : MonoBehaviour, IRuntimable
    {
        /// <summary>Swap this from GameFlow to NetworkManager server time so every client blinks together.</summary>
        [AutoStaticsCleanup]
        public static Func<float> ClockSource = () => Time.time;

        [Header("References")]
        [SerializeField, RequiredValue, Tooltip("Soft radial glow sprite drawn by BeaconGlowFeature. Shape lives in the sprite's alpha — RGB alone is closer to flat white.")]
        private Texture2D _glowSprite;

        [SerializeField, Tooltip("Optional real light for close range readability. Disabled far away.")]
        private Light _localLight;

        [SerializeField, Tooltip("Optional Lens Flare (SRP). Handles soft depth occlusion for free.")]
        private LensFlareComponentSRP _lensFlare;

        [SerializeField, Tooltip("Optional: any point on the rails. Gizmos measure beacon-to-track distance from it.")]
        private Transform _trackReference;

        [Header("Signal")]
        [SerializeField, ColorUsage(false, true), Tooltip("HDR color of the lamp. Keep it saturated — fog kills weak reds.")]
        private Color _signalColor = new(1f, 0.05f, 0.03f, 1f);

        [SerializeField, Min(0f), Tooltip("Emissive multiplier at full strength. Drives bloom.")]
        private float _emissionIntensity = 40f;

        [SerializeField, Min(1f), Tooltip("Beyond this distance the signal is completely invisible. This is the scouting reward radius.")]
        private float _maxSignalDistance = 220f;

        [SerializeField, Min(0f), Tooltip("Inside this distance the signal is at full strength.")]
        private float _fullSignalDistance = 70f;

        [SerializeField, Tooltip("Falloff between full and max distance. Keep it flat then steep for a crisp 'detection edge'.")]
        private AnimationCurve _distanceFalloff = new(new Keyframe(0f, 1f), new Keyframe(0.75f, 0.75f), new Keyframe(1f, 0f));

        [Header("Near Fade")]
        [SerializeField, Min(0f), Tooltip("Billboard starts fading out below this distance so the real lamp mesh takes over.")]
        private float _nearFadeStart = 18f;

        [SerializeField, Min(0f), Tooltip("Billboard is fully hidden below this distance.")]
        private float _nearFadeEnd = 6f;

        [Header("Screen Size")]
        [SerializeField, Tooltip("WorldFixed = physical size. ConstantScreenSize = always same pixels. MinimumScreenSize = physical, but never sub-pixel.")]
        private BeaconScaleMode _scaleMode = BeaconScaleMode.MinimumScreenSize;

        [SerializeField, Min(0.01f), Tooltip("Physical size of the lamp glow in meters.")]
        private float _worldSize = 0.4f;

        [SerializeField, Range(0.02f, 5f), Tooltip("Angular size in degrees. ~0.3 keeps the dot readable at 200m without turning into a balloon.")]
        private float _angularSizeDegrees = 0.3f;

        [Header("Occlusion")]
        [SerializeField, Tooltip("Sphere-cast from camera to lamp so trees and hills hide the signal.")]
        private bool _useOcclusion = true;

        [SerializeField, Tooltip("Layers that block the signal. Exclude foliage cards, include trunks and terrain.")]
        private LayerMask _occluders = ~0;

        [SerializeField, Min(0.02f), Tooltip("Seconds between occlusion checks. 0.15-0.3 is plenty.")]
        private float _occlusionCheckInterval = 0.2f;

        [SerializeField, Min(0f), Tooltip("Cast radius. Bigger = thin branches stop flickering the signal.")]
        private float _occlusionCastRadius = 0.35f;

        [SerializeField, Min(0f), Tooltip("Hits closer to the camera than this must also block the thin center ray. The fat cast can't fit through a cab window it is looking out of and grazes the frame.")]
        private float _thinRayNearRange = 6f;

        [SerializeField, Tooltip("Hits on whatever this beacon is mounted to (its transform.root, e.g. the train it is bolted to) never block the signal, beyond _strictOcclusionRange.")]
        private bool _ignoreRootHits;

        [SerializeField, Min(0f), Tooltip("Within this camera distance occlusion is exact: own-root hits block (a player inside the train under a roof beacon) and no grace.")]
        private float _strictOcclusionRange;

        [SerializeField, Min(0f), Tooltip("Seconds the signal stays after its line of sight got blocked (beyond _strictOcclusionRange): walking through a forest, trunks only blink it. 0 = hide at once.")]
        private float _occlusionGraceSeconds;

        [SerializeField, Min(0f), Tooltip("Extra rays from the camera shifted this far left and right; blocked only if all are. 0 = one ray.")]
        private float _occlusionProbeSpread;

        [SerializeField, Tooltip("Undo the global grading's exposure drop and desaturation (warmth Critical, etc.) for this glow: a lost player must still see it.")]
        private bool _compensateGrading;

        [SerializeField, Min(0.1f), Tooltip("How fast the signal fades when blocked. Low = soft, believable.")]
        private float _occlusionFadeSpeed = 5f;

        [Header("Local Light")]
        [SerializeField, Min(0f), Tooltip("Real light is switched off beyond this distance.")]
        private float _lightCullDistance = 60f;

        [Header("Blink")]
        [SerializeField]
        private BeaconBlinkPattern _blink = new();

        private Camera _camera;
        private Transform _cameraTransform;
        private float _phaseOffset;
        private int _seed;
        private float _occlusionValue = 1f;
        private float _occlusionTarget = 1f;
        private float _nextOcclusionCheck;
        private float _lastClearTime = float.NegativeInfinity;
        private GlobalVolumeCompositor _compositor;
        private readonly RaycastHit[] _occlusionHits = new RaycastHit[8];
        private bool _isOnline = true;

        private IDisposable _subscription;

        public Vector3 SignalPosition => transform.position;
        public bool IsOnline => _isOnline;

        public bool IsSignalVisible { get; private set; }

        /// <summary>The player camera the screen numbers were computed for; the glow draws only on it.</summary>
        public Camera ViewCamera => _camera;
        public Vector2 ScreenPosition { get; private set; }
        public float ScreenAspect { get; private set; }
        public float ScreenRadius { get; private set; }
        public Color EmissiveColor { get; private set; }
        public Texture2D GlowSprite => _glowSprite;

        /// <summary>Kill or restore the beacon, e.g. after the POI is looted or a monster tears the mast down.</summary>
        public void SetOnline(bool value) => _isOnline = value;

        /// <summary>Signal tint (HDR scale stays _emissionIntensity), e.g. a Carrier beacon's bought color.</summary>
        public void SetSignalColor(Color color) => _signalColor = color;

        /// <summary>Current blink/flicker value 0..1 (same on every client), for lamps and lights that follow the signal.</summary>
        public float EvaluateBlink() => ClockSource == null ? 1f : _blink.Evaluate(ClockSource(), _phaseOffset, _seed);

        private void Awake()
        {
            if (_glowSprite == null)
            {
                Debug.LogError($"[PoiBeacon] No glow sprite assigned on '{name}'.", this);
                enabled = false;
                return;
            }

            IRuntimeRegistry registry = ServiceLocator.Resolve<IRuntimeRegistry>();
            registry.Register(this);
            _subscription = registry.Subscribe<PlayerCameraController>(Attach, Detach);

            _seed = transform.position.GetHashCode();
            _phaseOffset = Mathf.Abs(_seed % 997) / 997f * _blink.CycleDuration;
        }

        private void OnDestroy()
        {
            _subscription?.Dispose();
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry))
                registry.Unregister(this);
        }

        // Register/Unregister stay Awake/OnDestroy (matches every other IRuntimable in the
        // project), but IsSignalVisible has to drop the instant Unity deactivates this
        // GameObject by any path OTHER than SetOnline — LateUpdate simply stops running on a
        // disabled object, so without this the last computed value would freeze at whatever it
        // was and BeaconGlowFeature would keep drawing a beacon nobody turned off on purpose.
        private void OnDisable()
        {
            IsSignalVisible = false;
        }

        private void LateUpdate()
        {
            if (!TryResolveCamera())
                return;

            float distance = Vector3.Distance(_cameraTransform.position, SignalPosition);
            float strength = _isOnline ? EvaluateStrength(distance) : 0f;

            UpdateOcclusion(distance, strength);
            ApplySignal(strength * _occlusionValue, distance);
            UpdateLocalLight(distance, strength);
        }

        /// <summary>Distance visibility multiplied by the current blink value.</summary>
        private float EvaluateStrength(float distance)
        {
            float visibility = EvaluateDistanceVisibility(distance) * EvaluateNearFade(distance);
            if (visibility <= 0f)
                return 0f;

            return visibility * _blink.Evaluate(ClockSource(), _phaseOffset, _seed);
        }

        public float EvaluateDistanceVisibility(float distance)
        {
            if (distance >= _maxSignalDistance)
                return 0f;
            if (distance <= _fullSignalDistance)
                return 1f;

            float t = Mathf.InverseLerp(_fullSignalDistance, _maxSignalDistance, distance);
            return Mathf.Clamp01(_distanceFalloff.Evaluate(t));
        }

        private float EvaluateNearFade(float distance)
        {
            if (_nearFadeStart <= _nearFadeEnd)
                return 1f;

            return Mathf.Clamp01(Mathf.InverseLerp(_nearFadeEnd, _nearFadeStart, distance));
        }

        private void UpdateOcclusion(float distance, float strength)
        {
            if (!_useOcclusion || strength <= 0f)
                return;

            if (Time.time >= _nextOcclusionCheck)
            {
                _nextOcclusionCheck = Time.time + _occlusionCheckInterval;
                bool blocked = IsBlocked(distance);
                if (!blocked) _lastClearTime = Time.time;
                bool strict = distance <= _strictOcclusionRange;
                _occlusionTarget = blocked && (strict || Time.time - _lastClearTime >= _occlusionGraceSeconds) ? 0f : 1f;
            }

            _occlusionValue = Mathf.MoveTowards(_occlusionValue, _occlusionTarget, _occlusionFadeSpeed * Time.deltaTime);
        }

        private bool IsBlocked(float distance)
        {
            Vector3 origin = _cameraTransform.position;
            if (!IsBlockedFrom(origin, distance)) return false;
            if (_occlusionProbeSpread <= 0f) return true;
            Vector3 side = _cameraTransform.right * _occlusionProbeSpread;
            return IsBlockedFrom(origin + side, distance) && IsBlockedFrom(origin - side, distance);
        }

        private bool IsBlockedFrom(Vector3 origin, float cameraDistance)
        {
            float distance = Vector3.Distance(origin, SignalPosition);
            Vector3 direction = (SignalPosition - origin).normalized;
            float castLength = Mathf.Max(distance - _occlusionCastRadius * 2f, 0.1f);

            int count = Physics.SphereCastNonAlloc(origin, _occlusionCastRadius, direction, _occlusionHits,
                castLength, _occluders, QueryTriggerInteraction.Ignore);
            // The mast's own lamp housing surrounds the signal (more so on a scaled-up mast): never self-occlude.
            Transform mast = transform.parent != null ? transform.parent : transform;
            for (int i = 0; i < count; i++)
            {
                Transform hit = _occlusionHits[i].transform;
                if (hit.IsChildOf(mast)) continue;
                if (_ignoreRootHits && cameraDistance > _strictOcclusionRange && hit.root == transform.root) continue;
                // Near the camera only the exact line of sight counts (window frames, cab walls beside the glass).
                RaycastHit sphereHit = _occlusionHits[i];
                if (sphereHit.distance < _thinRayNearRange
                    && !sphereHit.collider.Raycast(new Ray(origin, direction), out _, castLength)) continue;
                // Pylons and wires are see-through lattice: the signal always shines through the power line.
                if (hit.GetComponentInParent<PowerLineMeshes>() != null) continue;
                // Glass has no collider of its own; the wall box behind it does. The signal passes if the
                // center ray crosses a transparent mesh sitting inside the hit collider (cab windows).
                if (PassesThroughGlass(_occlusionHits[i].collider, origin, direction)) continue;
                return true;
            }
            return false;
        }

        private readonly Dictionary<Transform, MeshRenderer[]> _glassByRoot = new();

        private bool PassesThroughGlass(Collider collider, Vector3 origin, Vector3 direction)
        {
            Transform root = collider.transform.root;
            if (!_glassByRoot.TryGetValue(root, out MeshRenderer[] glass))
            {
                glass = CollectGlass(root);
                _glassByRoot[root] = glass;
            }

            if (glass.Length == 0) return false;
            var ray = new Ray(origin, direction);
            Bounds wall = collider.bounds;
            foreach (MeshRenderer pane in glass)
            {
                if (pane == null || !pane.enabled || !pane.gameObject.activeInHierarchy) continue;
                Bounds bounds = pane.bounds;
                if (bounds.Intersects(wall) && bounds.IntersectRay(ray)) return true;
            }
            return false;
        }

        private static MeshRenderer[] CollectGlass(Transform root)
        {
            var result = new List<MeshRenderer>();
            foreach (MeshRenderer renderer in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                foreach (Material material in renderer.sharedMaterials)
                {
                    if (material == null || material.renderQueue < (int)RenderQueue.Transparent) continue;
                    result.Add(renderer);
                    break;
                }
            }
            return result.ToArray();
        }

        private void ApplySignal(float value, float distance)
        {
            bool visible = value > 0.001f && TryResolveScreenSignal(distance);
            IsSignalVisible = visible;

            if (_lensFlare != null)
                _lensFlare.intensity = value;

            if (!visible)
                return;

            EmissiveColor = (_compensateGrading ? CompensateGrading(_signalColor) : _signalColor) * (_emissionIntensity * value);
        }

        /// <summary>Inverse of the grading deltas this glow passes through (it is drawn before post): exposure drop
        /// and desaturation are undone, so the color reads the same in warmth Critical as in normal play.</summary>
        private Color CompensateGrading(Color color)
        {
            if (_compositor == null && _cameraTransform != null)
                _compositor = _cameraTransform.root.GetComponentInChildren<GlobalVolumeCompositor>(true);
            if (_compositor == null) return color;

            VolumeGrading grading = _compositor.LastGrading;
            if (grading.Saturation < 0f)
            {
                // URP saturation: lerp(luma, c, 1 + s/100); push the color out by the inverse factor.
                float k = 1f / Mathf.Max(0.25f, 1f + grading.Saturation / 100f);
                float luma = color.r * 0.2126f + color.g * 0.7152f + color.b * 0.0722f;
                color = new Color(Mathf.Max(0f, luma + (color.r - luma) * k), Mathf.Max(0f, luma + (color.g - luma) * k),
                    Mathf.Max(0f, luma + (color.b - luma) * k), color.a);
            }
            if (grading.Exposure < 0f) color *= Mathf.Pow(2f, -grading.Exposure);
            return color;
        }

        // Screen-space numbers for BeaconGlowFeature (same math as BlackHoleDistortionPass), with a cheap
        // viewport-intersection reject so the pass skips fullscreen draws nobody would see.
        private bool TryResolveScreenSignal(float distance)
        {
            Vector3 viewport = _camera.WorldToViewportPoint(SignalPosition);
            if (viewport.z <= 0.01f)
                return false; // behind the camera — x/y are meaningless past this point

            float aspect = _camera.aspect;
            float halfFovRad = _camera.fieldOfView * 0.5f * Mathf.Deg2Rad;
            float safeDistance = Mathf.Max(distance, 0.01f);
            float radius = ResolveScale(distance) / (2f * safeDistance * Mathf.Tan(halfFovRad));

            float dx = (Mathf.Clamp01(viewport.x) - viewport.x) * Mathf.Max(aspect, 0.1f);
            float dy = Mathf.Clamp01(viewport.y) - viewport.y;
            if (dx * dx + dy * dy > radius * radius)
                return false;

            ScreenPosition = new Vector2(viewport.x, viewport.y);
            ScreenAspect = aspect;
            ScreenRadius = radius;
            return true;
        }

        private float ResolveScale(float distance)
        {
            float angular = distance * Mathf.Tan(_angularSizeDegrees * Mathf.Deg2Rad);

            return _scaleMode switch
            {
                BeaconScaleMode.WorldFixed => _worldSize,
                BeaconScaleMode.ConstantScreenSize => angular,
                BeaconScaleMode.MinimumScreenSize => Mathf.Max(_worldSize, angular),
                _ => _worldSize
            };
        }

        private void UpdateLocalLight(float distance, float strength)
        {
            if (_localLight == null)
                return;

            bool shouldBeOn = _isOnline && distance <= _lightCullDistance;
            if (_localLight.enabled != shouldBeOn)
                _localLight.enabled = shouldBeOn;

            if (shouldBeOn)
                _localLight.intensity = _emissionIntensity * strength;
        }

        // The player camera registers on spawn but stays off under the loading screen. No signal until it
        // renders, or the glow lands on the menu/loading camera through the fading loading view.
        private bool TryResolveCamera()
        {
            if (_camera != null && _camera.isActiveAndEnabled)
            {
                _cameraTransform = _camera.transform;
                return true;
            }

            IsSignalVisible = false;
            if (_lensFlare != null) _lensFlare.intensity = 0f;
            return false;
        }

        private void Attach(PlayerCameraController camera)
        {
            _camera = camera.Camera;
            _cameraTransform = _camera.transform;
            _compositor = null;
        }
        private void Detach(PlayerCameraController camera)
        {
            if (_camera == camera.Camera)
            {
                _camera = null;
                _cameraTransform = null;
                _compositor = null;
            }
        }
    }
}
