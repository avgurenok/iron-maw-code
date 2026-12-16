using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Faint dot at the screen center: a visual anchor against motion sickness, not a crosshair.
    /// On the HUD canvas (1 unit = 1 frame pixel), placed in whole pixels: at 270p the center is a pixel corner,
    /// so the default 2x2 block sits exactly on it (a 1 px dot can't).
    /// </summary>
    public class FocusDot : MonoBehaviour
    {
        private RectTransform _root;
        private RectTransform _dot;
        private Image _image;
        private int _sizePixels;

        public static FocusDot Create(Camera camera, Color color, int sizePixels)
        {
            RectTransform root = HudCanvas.CreateLayer(camera, nameof(FocusDot), HudOrder.FocusDot);

            var dot = new GameObject("Dot", typeof(RectTransform)) { layer = root.gameObject.layer };
            dot.transform.SetParent(root, false);
            var rect = (RectTransform)dot.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero;

            var image = dot.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;

            var focusDot = root.gameObject.AddComponent<FocusDot>();
            focusDot._root = root;
            focusDot._dot = rect;
            focusDot._image = image;
            focusDot._sizePixels = Mathf.Max(1, sizePixels);
            return focusDot;
        }

        private void LateUpdate()
        {
            bool visible = !PlayerDeathCamera.IsActive;
            if (_image.enabled != visible) _image.enabled = visible;
            if (!visible) return;

            // Integer division: for even frame sizes the block is centered on the center pixel corner.
            Vector2 size = _root.rect.size;
            int half = _sizePixels / 2;
            _dot.anchoredPosition = new Vector2(Mathf.FloorToInt(size.x) / 2 - half, Mathf.FloorToInt(size.y) / 2 - half);
            _dot.sizeDelta = new Vector2(_sizePixels, _sizePixels);
        }
    }
}
