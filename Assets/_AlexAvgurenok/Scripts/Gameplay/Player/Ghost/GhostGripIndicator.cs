using Avgurenok.API;
using System;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.Gameplay
{
    [Serializable]
    public class GhostGripHudStyle
    {
        [Tooltip("Ring center in canvas pixels, the same spot as the stamina ring (which hides for a ghost).")]
        public Vector2 Anchor = new(0f, 0f);
        public Vector2 Offset = new(86f, 16f); // same spot as the living stamina ring
        [Min(8)] public int Diameter = 20;
        [Min(1)] public int Thickness = 2;
        public Color Color = new(0.45f, 0.6f, 0.74f, 1f);
        public Color TrackColor = new(0.78f, 0.76f, 0.7f, 0.15f);
        [Tooltip("Below the lift threshold the ring and hand blink in this color: nothing can be picked up.")]
        public Color SpentColor = new(0.3f, 0.33f, 0.38f, 1f);
        [Min(0.1f)] public float BlinkHz = 3f;
    }

    /// <summary>
    /// Ghost carry grip: a ring with an open hand inside, on the stamina ring's spot (HUD canvas, 1 unit = 1 px of the
    /// 270p frame, point-filtered sprites). Always shown while the local player is a
    /// ghost; blinks while the grip is too weak to lift anything. Built by PlayerGhost for the local owner.
    /// </summary>
    public class GhostGripIndicator : MonoBehaviour
    {
        // 10x11 open hand, palm toward the viewer, thumb out to the right.
        [NoAutoStaticsCleanup]
        private static readonly string[] HandGlyph =
        {
            "...#.#....",
            ".#.#.#.#..",
            ".#.#.#.#..",
            ".#.#.#.#..",
            ".#######.#",
            ".#######.#",
            ".########.",
            ".#######..",
            "..######..",
            "...####...",
            "...####...",
        };

        private PlayerGhost _ghost;
        private GhostGripHudStyle _style;
        private Image _track;
        private Image _ring;
        private Image _hand;

        public static GhostGripIndicator Create(Camera camera, PlayerGhost ghost, GhostGripHudStyle style)
        {
            GameObject root = HudCanvas.CreateLayer(camera, nameof(GhostGripIndicator), HudOrder.Gauges).gameObject;
            var indicator = root.AddComponent<GhostGripIndicator>();
            indicator._ghost = ghost;
            indicator._style = style;
            Sprite ring = HudSprites.Ring(style.Diameter, style.Thickness);
            Sprite hand = HudSprites.Glyph(HandGlyph);
            indicator._track = HudSprites.CreateImage(root.transform, "Track", ring, style.Anchor, style.Offset, radialFill: false);
            indicator._ring = HudSprites.CreateImage(root.transform, "Ring", ring, style.Anchor, style.Offset, radialFill: true);
            indicator._hand = HudSprites.CreateImage(root.transform, "Hand", hand, style.Anchor, style.Offset, radialFill: false);
            indicator._track.color = style.TrackColor;
            return indicator;
        }

        private void Update()
        {
            if (_ghost == null) return;
            // Watching through living eyes there is no hand to tire: the ring steps aside.
            bool hidden = _ghost.IsSpectating;
            _track.enabled = _ring.enabled = _hand.enabled = !hidden;
            if (hidden) return;
            float grip = Mathf.Clamp01(_ghost.CarryNormalized);
            _ring.fillAmount = grip;

            bool spent = grip < _ghost.LiftThreshold;
            bool on = Mathf.Repeat(Time.unscaledTime * _style.BlinkHz, 1f) < 0.5f;
            Color color = spent ? (on ? _style.SpentColor : Color.clear) : _style.Color;
            _ring.color = color;
            _hand.color = color;
        }
    }

    /// <summary>Point-filtered HUD sprites generated at their exact pixel size (rings, ASCII-art glyphs).</summary>
    public static class HudSprites
    {
        public static Sprite Ring(int size, int thickness)
        {
            var pixels = new Color32[size * size];
            float outer = size * 0.5f;
            float inner = outer - Mathf.Clamp(thickness, 1, size / 2);
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(outer, outer));
                pixels[y * size + x] = d <= outer && d >= inner ? new Color32(255, 255, 255, 255) : new Color32(255, 255, 255, 0);
            }
            return ToSprite(size, size, pixels);
        }

        /// <summary>'#' = white pixel, anything else transparent; first row is the top.</summary>
        public static Sprite Glyph(string[] rows)
        {
            int h = rows.Length, w = rows[0].Length;
            var pixels = new Color32[w * h];
            for (int row = 0; row < h; row++)
            for (int x = 0; x < w; x++)
                pixels[(h - 1 - row) * w + x] = rows[row][x] == '#' ? new Color32(255, 255, 255, 255) : new Color32(255, 255, 255, 0);
            return ToSprite(w, h, pixels);
        }

        public static Image CreateImage(Transform parent, string name, Sprite sprite, Vector2 anchor, Vector2 offset, bool radialFill)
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
            if (!radialFill) return image;
            image.type = Image.Type.Filled;
            image.fillMethod = Image.FillMethod.Radial360;
            image.fillOrigin = (int)Image.Origin360.Top;
            image.fillClockwise = false;
            return image;
        }

        private static Sprite ToSprite(int w, int h, Color32[] pixels)
        {
            var texture = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return Sprite.Create(texture, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f);
        }
    }
}
