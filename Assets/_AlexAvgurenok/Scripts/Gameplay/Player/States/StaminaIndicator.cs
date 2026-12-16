using Avgurenok.API;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Stamina ring with a running man inside. On the HUD canvas (above the frost), so one canvas unit = one pixel
    /// of the 270p frame.
    /// Sprites are generated at exactly that size, no filtering. Hidden while stamina is full (unless adrenaline is active, then it blinks white/green);
    /// while exhausted the whole ring blinks blood red. Built by PlayerController for the local owner only.
    /// </summary>
    public class StaminaIndicator : MonoBehaviour
    {
        // 8x10 runner, top row first: the smallest figure that still reads as a person at 270p.
        private static readonly string[] RunnerGlyph =
        {
            ".....##.",
            ".....##.",
            "...####.",
            "..#.##.#",
            ".#..##..",
            "....##..",
            "...####.",
            "..##..#.",
            ".##...##",
            "#.......",
        };

        private PlayerStamina _stamina;
        private AdrenalinBoostState _adrenalin;
        private Image _track;
        private Image _ring;
        private Image _runner;
        private Color _color;
        private Color _trackColor;
        private Color _exhaustedColor;
        private Color _boostedColor;
        private float _blinkHz;
        private float _hideDelay;
        private float _fullTimer;

        public static StaminaIndicator Create(Camera camera, PlayerStamina stamina, AdrenalinBoostState adrenalin, Vector2 anchor, Vector2 offsetPixels,
            int diameterPixels, int thicknessPixels, Color color, Color trackColor, Color exhaustedColor,
            Color boostedColor, float blinkHz, float hideDelay)
        {
            GameObject root = HudCanvas.CreateLayer(camera, nameof(StaminaIndicator), HudOrder.Gauges).gameObject;
            var indicator = root.AddComponent<StaminaIndicator>();
            indicator._stamina = stamina;
            indicator._adrenalin = adrenalin;
            indicator._boostedColor = boostedColor;
            indicator._color = color;
            indicator._trackColor = trackColor;
            indicator._exhaustedColor = exhaustedColor;
            indicator._blinkHz = blinkHz;
            indicator._hideDelay = hideDelay;

            Sprite ring = BuildRingSprite(diameterPixels, thicknessPixels);
            Sprite runner = BuildRunnerSprite();
            indicator._track = CreateImage(root.transform, "Track", ring, anchor, offsetPixels, filled: false);
            indicator._ring = CreateImage(root.transform, "Ring", ring, anchor, offsetPixels, filled: true);
            indicator._runner = CreateImage(root.transform, "Runner", runner, anchor, offsetPixels, filled: false);
            indicator._fullTimer = hideDelay;
            indicator.SetVisible(false);
            return indicator;
        }

        private void Update()
        {
            if (_stamina == null) return;
            // A ghost has no stamina: its grip ring (GhostGripIndicator) takes this spot.
            if (PlayerGhost.LocalIsGhost)
            {
                SetVisible(false);
                return;
            }

            float normalized = Mathf.Clamp01(_stamina.Normalized);
            bool exhausted = _stamina.IsExhausted;
            bool boosted = _adrenalin != null && _adrenalin.IsBoosted;

            _fullTimer = normalized >= 1f && !exhausted && !boosted ? _fullTimer + Time.deltaTime : 0f;
            bool visible = _fullTimer < _hideDelay;
            SetVisible(visible);
            if (!visible) return;

            bool on = Mathf.Repeat(Time.time * _blinkHz, 1f) < 0.5f;
            if (exhausted)
            {
                // Hard on/off, no fade: it should feel like an alarm.
                Color c = on ? _exhaustedColor : Color.clear;
                _track.color = c;
                _runner.color = c;
                _ring.enabled = false;
                return;
            }

            _ring.enabled = true;
            _ring.fillAmount = normalized;
            // Adrenaline: hard white/green swap on the ring and runner, track untouched.
            Color fill = boosted && !on ? _boostedColor : _color;
            _ring.color = fill;
            _track.color = _trackColor;
            _runner.color = fill;
        }

        private void SetVisible(bool visible)
        {
            if (_track.enabled == visible) return;
            _track.enabled = visible;
            _ring.enabled = visible;
            _runner.enabled = visible;
        }

        private static Image CreateImage(Transform parent, string name, Sprite sprite, Vector2 anchor, Vector2 offset, bool filled)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            go.transform.SetParent(parent, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = anchor;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = offset;
            rect.sizeDelta = sprite.rect.size;

            var image = go.AddComponent<Image>();
            image.sprite = sprite;
            image.raycastTarget = false;
            if (filled)
            {
                image.type = Image.Type.Filled;
                image.fillMethod = Image.FillMethod.Radial360;
                image.fillOrigin = (int)Image.Origin360.Top;
                image.fillClockwise = false; // drains clockwise from the top, like the reference
            }
            return image;
        }

        private static Sprite BuildRingSprite(int size, int thickness)
        {
            var texture = NewTexture(size, size);
            float outer = size * 0.5f;
            float inner = outer - Mathf.Clamp(thickness, 1, size / 2);
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(outer, outer));
                pixels[y * size + x] = d <= outer && d >= inner
                    ? new Color32(255, 255, 255, 255)
                    : new Color32(255, 255, 255, 0);
            }
            return ToSprite(texture, pixels);
        }

        private static Sprite BuildRunnerSprite()
        {
            int h = RunnerGlyph.Length;
            int w = RunnerGlyph[0].Length;
            var texture = NewTexture(w, h);
            var pixels = new Color32[w * h];
            for (int row = 0; row < h; row++)
            for (int x = 0; x < w; x++)
                pixels[(h - 1 - row) * w + x] = RunnerGlyph[row][x] == '#'
                    ? new Color32(255, 255, 255, 255)
                    : new Color32(255, 255, 255, 0);
            return ToSprite(texture, pixels);
        }

        private static Texture2D NewTexture(int w, int h) => new(w, h, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp,
        };

        private static Sprite ToSprite(Texture2D texture, Color32[] pixels)
        {
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f), 100f);
        }
    }
}
