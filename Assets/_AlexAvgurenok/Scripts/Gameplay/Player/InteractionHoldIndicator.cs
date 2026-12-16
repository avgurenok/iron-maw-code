using Avgurenok.API;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Radial "keep holding E" ring at the crosshair. On the local player's HUD canvas, so it goes through the same
    /// pixel RT as the world and stays chunky.
    /// Built in code by PlayerInteractor for the local owner only: the ring sprite is generated at its exact
    /// pixel size, so it is drawn 1:1 into the 270p frame instead of point-sampled down from a big texture.
    /// </summary>
    public class InteractionHoldIndicator : MonoBehaviour
    {
        private Image _ring;
        private Image _track;

        public static InteractionHoldIndicator Create(Camera camera, Color color, Color trackColor,
            float sizePixels, float thickness01)
        {
            GameObject root = HudCanvas.CreateLayer(camera, nameof(InteractionHoldIndicator), HudOrder.Gauges).gameObject;

            var indicator = root.AddComponent<InteractionHoldIndicator>();
            int size = Mathf.Max(4, Mathf.RoundToInt(sizePixels));
            Sprite sprite = BuildRingSprite(size, thickness01);
            indicator._track = CreateImage(root.transform, "Track", sprite, trackColor, sizePixels, filled: false);
            indicator._ring = CreateImage(root.transform, "Ring", sprite, color, sizePixels, filled: true);
            indicator._defaultColor = color;
            indicator.SetProgress(-1f);
            return indicator;
        }

        private Color _defaultColor;

        /// <summary>Fill color for the current hold; null restores the default.</summary>
        public void SetColor(Color? color) => _ring.color = color ?? _defaultColor;

        /// <summary>progress01 &lt; 0 hides the ring.</summary>
        public void SetProgress(float progress01)
        {
            bool visible = progress01 >= 0f;
            if (_ring.enabled != visible)
            {
                _ring.enabled = visible;
                _track.enabled = visible;
            }
            if (visible) _ring.fillAmount = Mathf.Clamp01(progress01);
        }

        private static Image CreateImage(Transform parent, string name, Sprite sprite, Color color, float size, bool filled)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            go.transform.SetParent(parent, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(size, size);

            var image = go.AddComponent<Image>();
            image.sprite = sprite;
            image.color = color;
            image.raycastTarget = false;
            if (filled)
            {
                image.type = Image.Type.Filled;
                image.fillMethod = Image.FillMethod.Radial360;
                image.fillOrigin = (int)Image.Origin360.Top;
                image.fillClockwise = true;
            }
            return image;
        }

        private static Sprite BuildRingSprite(int size, float thickness01)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };

            float outer = size * 0.5f;
            // Whole pixels, at least 2: a 1 px ring breaks into dots at 270p.
            float inner = outer - Mathf.Max(2, Mathf.RoundToInt(outer * Mathf.Clamp(thickness01, 0.05f, 1f)));
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(outer, outer));
                pixels[y * size + x] = d <= outer && d >= inner
                    ? new Color32(255, 255, 255, 255)
                    : new Color32(255, 255, 255, 0);
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);

            return Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }
    }
}
