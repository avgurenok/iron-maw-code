using Avgurenok.API;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Blood-red arc circling the screen center toward whatever threat reports via <see cref="ThreatArc"/>
    /// (shooter-style threat indicator; owl dive, hunter closing in, ...). Shown only while <see cref="ThreatArc.IsActive"/>. Rules that keep it honest and readable:
    /// the bearing is recomputed every frame from the threat's LIVE position against the camera's current yaw (so turning
    /// the head moves the arc, never a stale snapshot), measured on the horizontal plane (pitch ignored, so looking
    /// up/down never spins it), held when the threat is straight overhead (the bearing is undefined there), and lightly
    /// smoothed with SmoothDampAngle so network interpolation steps don't jitter it.
    /// On the HUD canvas, like HealthIndicator. Created and destroyed with the health HUD.
    /// </summary>
    public class ThreatArcIndicator : MonoBehaviour
    {
        private const float Radius = 78f;           // canvas px from the screen center to the arc's mid-line
        private const float HalfArcDegrees = 26f;
        private const float Thickness = 7f;         // canvas px at the arc's middle; tips taper to nothing
        private const float AngleSmoothSeconds = 0.06f;
        private const float FadeInPerSecond = 10f;
        private const float FadeOutPerSecond = 2.5f;
        private const float OverheadPlanarEpsilon = 0.5f; // m; closer than this on the ground plane = overhead
        private static readonly Color BloodRed = new(0.62f, 0.02f, 0.03f, 1f);

        private Camera _camera;
        private RectTransform _pivot;
        private Image _arc;
        private Texture2D _texture;
        private Sprite _sprite;
        private float _angle;
        private float _angleVelocity;
        private float _alpha;
        private bool _hasAngle;

        public static ThreatArcIndicator Create(Camera camera)
        {
            // Rotated sprite: pixel snapping would make it crawl.
            GameObject root = HudCanvas.CreateLayer(camera, nameof(ThreatArcIndicator), HudOrder.ThreatArc, pixelPerfect: false).gameObject;
            var indicator = root.AddComponent<ThreatArcIndicator>();
            indicator.Build(camera);
            return indicator;
        }

        private void Build(Camera camera)
        {
            _camera = camera;

            var pivotGo = new GameObject("Pivot", typeof(RectTransform));
            pivotGo.layer = gameObject.layer;
            pivotGo.transform.SetParent(transform, false);
            _pivot = (RectTransform)pivotGo.transform;
            _pivot.anchorMin = _pivot.anchorMax = new Vector2(0.5f, 0.5f);
            _pivot.sizeDelta = Vector2.zero;

            _sprite = BuildArcSprite(out _texture, out Vector2 size, out float centerY);
            var arcGo = new GameObject("Arc", typeof(RectTransform), typeof(Image));
            arcGo.layer = gameObject.layer;
            arcGo.transform.SetParent(_pivot, false);
            _arc = arcGo.GetComponent<Image>();
            _arc.sprite = _sprite;
            _arc.raycastTarget = false;
            _arc.color = new Color(BloodRed.r, BloodRed.g, BloodRed.b, 0f);
            RectTransform rect = _arc.rectTransform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = size;
            rect.anchoredPosition = new Vector2(0f, centerY);
            _arc.enabled = false;
        }

        /// <summary>White arc centered on "up", tapering in width and alpha toward both tips.</summary>
        private static Sprite BuildArcSprite(out Texture2D texture, out Vector2 size, out float centerY)
        {
            float halfRad = HalfArcDegrees * Mathf.Deg2Rad;
            float outer = Radius + Thickness * 0.5f;
            float inner = Radius - Thickness * 0.5f;
            int width = Mathf.CeilToInt(2f * outer * Mathf.Sin(halfRad)) + 2;
            float yMin = inner * Mathf.Cos(halfRad) - 1f;
            int height = Mathf.CeilToInt(outer - yMin) + 2;

            texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                name = "ThreatArc",
            };
            var pixels = new Color32[width * height];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                float px = x + 0.5f - width * 0.5f;
                float py = y + 0.5f + yMin;
                float r = Mathf.Sqrt(px * px + py * py);
                float t = Mathf.Abs(Mathf.Atan2(px, py)) / halfRad; // 0 middle, 1 tip
                if (t >= 1f) continue;
                float taper = 1f - t * t;
                float half = Thickness * 0.5f * taper;
                float d = Mathf.Abs(r - Radius);
                if (d > half) continue;
                float a = taper * Mathf.Lerp(1f, 0.55f, d / Mathf.Max(0.01f, half));
                pixels[y * width + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(255f * a));
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);

            size = new Vector2(width, height);
            centerY = yMin + height * 0.5f;
            return Sprite.Create(texture, new Rect(0f, 0f, width, height), new Vector2(0.5f, 0.5f), 1f);
        }

        private void Update()
        {
            if (_camera == null) return;
            Transform cam = _camera.transform;
            float dt = Time.deltaTime;
            bool active = ThreatArc.IsActive;
            if (active && TryBearing(cam, ThreatArc.Source, out float bearing))
            {
                if (!_hasAngle) { _angle = bearing; _angleVelocity = 0f; _hasAngle = true; }
                else _angle = Mathf.SmoothDampAngle(_angle, bearing, ref _angleVelocity, AngleSmoothSeconds);
            }

            _alpha = Mathf.MoveTowards(_alpha, active && _hasAngle ? 1f : 0f, (active ? FadeInPerSecond : FadeOutPerSecond) * dt);
            if (_alpha <= 0f)
            {
                _hasAngle = false;
                if (_arc.enabled) _arc.enabled = false;
                return;
            }

            _arc.enabled = true;
            _pivot.localRotation = Quaternion.Euler(0f, 0f, -_angle);
            float strength = ThreatArc.Strength;
            _arc.color = new Color(BloodRed.r, BloodRed.g, BloodRed.b, _alpha * strength);
        }

        /// <summary>Clockwise degrees from the camera's flattened forward to the threat on the ground plane.</summary>
        private static bool TryBearing(Transform cam, Vector3 source, out float bearing)
        {
            bearing = 0f;
            Vector3 to = source - cam.position;
            to.y = 0f;
            if (to.sqrMagnitude < OverheadPlanarEpsilon * OverheadPlanarEpsilon) return false;

            // Looking straight down/up: the camera's up vector carries the facing instead.
            Vector3 forward = cam.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.01f) { forward = cam.forward.y < 0f ? cam.up : -cam.up; forward.y = 0f; }
            if (forward.sqrMagnitude < 0.0001f) return false;

            bearing = Vector3.SignedAngle(forward, to, Vector3.up);
            return true;
        }

        private void OnDestroy()
        {
            if (_sprite != null) Destroy(_sprite);
            if (_texture != null) Destroy(_texture);
        }
    }
}
