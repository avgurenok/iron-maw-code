using Avgurenok.API;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.Core
{
    /// <summary>
    /// Pixel-frame presenter: a Screen Space - Overlay canvas that shows the game camera's
    /// RenderTexture. It must NOT contain a camera.
    ///
    /// Do not add a camera back: an empty camera here only hid the editor-only "Display 1 - No
    /// cameras rendering" warning (toggle it off via right-click on the Game tab) and cost a full
    /// second render pass per frame (~2-3 ms). An Overlay canvas renders after all cameras without
    /// needing any. The backbuffer clear is done by the full-screen black _letterbox instead
    /// (see RenderResolutionManager.SyncBackbufferCover).
    /// </summary>
    public class RetroPresenter : MonoBehaviour
    {
        [SerializeField, RequiredValue] private Canvas _canvas;
        [SerializeField, RequiredValue] private RawImage _image;
        [SerializeField, RequiredValue] private Image _letterbox;

        private RectTransform _imageRect;

        private void Awake()
        {
            _imageRect = _image.rectTransform;

            // The real game UI canvases sit on top; the presenter must never catch the cursor.
            _image.raycastTarget = false;
            _letterbox.raycastTarget = false;

            // Enforce camera-less Overlay: Screen Space - Camera would silently stop drawing without an active camera.
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.worldCamera = null;

            SetImageVisible(false);
            SetBackbufferCover(false);
        }

        // Pixel mode: full-screen black cover + RT on top. The cover fills letterbox bars and
        // clears the backbuffer in place of the camera that now renders into the RenderTexture.
        public void Show(Texture target, Vector2Int presentSize)
        {
            _image.texture = target;
            _imageRect.sizeDelta = presentSize;
            SetBackbufferCover(true);
            SetImageVisible(true);
        }

        public void SetTexture(Texture target) => _image.texture = target;

        public void SetLetterboxColor(Color color) => _letterbox.color = color;

        // Native mode. Leaves the cover alone: SyncBackbufferCover owns it, since "no RenderTexture"
        // and "some camera clears the screen" are separate questions.
        public void Hide()
        {
            SetImageVisible(false);
            _image.texture = null;
        }

        // Full-screen black fill: one UI quad instead of a whole camera pass.
        public void SetBackbufferCover(bool visible)
        {
            if (_letterbox.enabled != visible) _letterbox.enabled = visible;
        }

        // enabled instead of SetActive: no draw call either way, without OnEnable/OnDisable churn on the hierarchy.
        private void SetImageVisible(bool visible)
        {
            if (_image.enabled != visible) _image.enabled = visible;
        }
    }
}
