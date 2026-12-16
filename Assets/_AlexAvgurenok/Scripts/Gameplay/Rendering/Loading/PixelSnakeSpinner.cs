using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Chunky ring spinner: a snake chasing its own tail, redrawn into a tiny point-filtered texture
    /// at a retro frame rate. The snake breathes between a short dash and most of the ring.
    /// </summary>
    [RequireComponent(typeof(RawImage))]
    public sealed class PixelSnakeSpinner : MonoBehaviour
    {
        /// <summary>Texture side in retro pixels; the view shows it at one canvas unit per texel.</summary>
        public const int Size = 56;

        private const float OuterRadius = 27.5f;
        private const float InnerRadius = 19.5f;
        private const int HeadSteps = 24;
        private const float FrameRate = 12f;
        private const float LapSeconds = 1.4f;
        private const float BreathSeconds = 2.6f;
        private const float MinArc = 0.1f;
        private const float MaxArc = 0.72f;
        private const int ShadeLevels = 4;
        private const byte TrackAlpha = 34;

        private Texture2D _texture;
        private Color32[] _pixels;

        // Clockwise ring position 0..1 per texel, negative outside the ring.
        private float[] _ringPosition;

        private int _drawnFrame = -1;

        private void Awake()
        {
            _texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false)
            {
                name = "PixelSnakeSpinner",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
            };
            _pixels = new Color32[Size * Size];
            _ringPosition = BuildRing();

            GetComponent<RawImage>().texture = _texture;
            Redraw(0f);
        }

        private void OnDestroy()
        {
            if (_texture != null) Destroy(_texture);
        }

        private void Update()
        {
            float time = Time.unscaledTime;
            int frame = Mathf.FloorToInt(time * FrameRate);
            if (frame == _drawnFrame) return;
            _drawnFrame = frame;
            Redraw(frame / FrameRate);
        }

        private static float[] BuildRing()
        {
            var ring = new float[Size * Size];
            float center = Size * 0.5f;
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    float dx = x + 0.5f - center;
                    float dy = y + 0.5f - center;
                    float distance = Mathf.Sqrt(dx * dx + dy * dy);
                    bool inRing = distance <= OuterRadius && distance >= InnerRadius;
                    // atan2(x, y): 0 at twelve o'clock, growing clockwise (texture rows go up).
                    ring[y * Size + x] = inRing ? Mathf.Repeat(Mathf.Atan2(dx, dy) / (2f * Mathf.PI), 1f) : -1f;
                }
            }
            return ring;
        }

        private void Redraw(float time)
        {
            float head = Mathf.Floor(time / LapSeconds * HeadSteps) / HeadSteps;
            float breath = 0.5f - 0.5f * Mathf.Cos(2f * Mathf.PI * time / BreathSeconds);
            float arc = Mathf.Lerp(MinArc, MaxArc, breath);

            for (int i = 0; i < _pixels.Length; i++)
            {
                float position = _ringPosition[i];
                if (position < 0f)
                {
                    _pixels[i] = default;
                    continue;
                }

                float behindHead = Mathf.Repeat(head - position, 1f);
                byte alpha = TrackAlpha;
                if (behindHead < arc)
                {
                    float level = Mathf.Ceil((1f - behindHead / arc) * ShadeLevels) / ShadeLevels;
                    alpha = (byte)Mathf.Max(TrackAlpha, Mathf.RoundToInt(level * 255f));
                }
                _pixels[i] = new Color32(255, 255, 255, alpha);
            }

            _texture.SetPixels32(_pixels);
            _texture.Apply(false);
        }
    }
}
