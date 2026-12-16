using Avgurenok.API;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace Avgurenok.Core
{
    /// <summary>
    /// Renders the game's custom cursor image, positioned every frame at the real mouse
    /// position (Screen Space - Overlay canvas, so no coordinate correction is needed even
    /// under the retro pixelated render pipeline — RenderResolutionManager already exempts
    /// Overlay canvases from the internal render-resolution scaling).
    ///
    /// Show()/Hide() are driven entirely by InputManager (see ICustomCursorService) — this
    /// class only knows HOW to draw the cursor, never WHEN it should be visible.
    ///
    /// 🔒 LateUpdate() unconditionally re-pins Cursor.visible = false every frame — a safety
    /// net against any future/overlooked direct "Cursor.visible = true" call elsewhere in the
    /// project (GameUIHost used to have exactly that, see its EnterUIMode/ExitUIMode history).
    /// This is the one class allowed to make the OS cursor visible, and it never does.
    ///
    /// Pixel art: the rect is a whole number of screen pixels per sprite pixel
    /// (CursorSkinSO.PixelScaleFor, the canvas scaler's factor divided out) and sits on whole
    /// pixels, so point-filtered art never gets uneven pixels.
    /// Tint layer: a skin with a TintMask gets a child Image over the sprite in the SetTintColor
    /// color (the hand cursor's sleeve wears the coat on the Worker Profile photo).
    /// Frames of the default skin, picked every frame: over an interactable TMP_InputField = Text
    /// (the pencil; the UI module's last mouse raycast, no extra raycasts), left button held =
    /// Pressed, else Normal. SetCursor turns the automatic frames off until ResetToDefaultCursor.
    /// </summary>
    [DefaultExecutionOrder(-500)]
    internal class CustomCursorManager : MonoBehaviour, ICustomCursorService
    {
        [SerializeField, RequiredValue] private RectTransform _cursorRect;
        [SerializeField, RequiredValue] private Image _cursorImage;
        [SerializeField, RequiredValue] private CursorSkinSO _defaultSkin;

        public bool IsVisible { get; private set; }

        private Image _tintImage;
        private Canvas _rootCanvas;
        private Vector2 _spritePixels;
        private bool _tintActive;
        private int _fitHeight = -1;
        private float _fitCanvasScale = -1f;

        private enum Frame { None, Normal, Pressed, Text }
        private Frame _frame;
        private bool _overridden;
        private GameObject _lastHit;
        private bool _lastHitIsText;

        private void Awake()
        {
            _rootCanvas = _cursorRect.GetComponentInParent<Canvas>().rootCanvas;
            _tintImage = CreateTintLayer();
            SetTintColor(_defaultSkin.DefaultTint);
            ResetToDefaultCursor();
            Hide();
        }

        private void Update()
        {
            if (!IsVisible || Mouse.current == null) return;
            if (!_overridden) ShowFrame(PickFrame());
            FitToScreen();
            Follow();
        }

        // 🔒 See class doc — this is the single place in the project allowed to set
        // Cursor.visible = true, and it deliberately never does.
        private void LateUpdate() => Cursor.visible = false;

        public void Show()
        {
            IsVisible = true;
            _cursorImage.enabled = true;
            _tintImage.enabled = _tintActive;
            FitToScreen();

            // Avoids a one-frame stale-position flash if Show() is called from code that
            // doesn't run again this frame before Update() would otherwise refresh it.
            if (Mouse.current != null) Follow();
        }

        public void Hide()
        {
            IsVisible = false;
            _cursorImage.enabled = false;
            _tintImage.enabled = false;
        }

        public void SetCursor(Sprite sprite, Vector2 pivot)
        {
            _overridden = true;
            _frame = Frame.None;
            Apply(sprite, pivot, null);
        }

        public void ResetToDefaultCursor()
        {
            _overridden = false;
            _frame = Frame.None;
            ShowFrame(Frame.Normal);
        }

        private Frame PickFrame()
        {
            if (_defaultSkin.TextSprite != null && OverTextInput()) return Frame.Text;
            return _defaultSkin.PressedSprite != null && Mouse.current.leftButton.isPressed ? Frame.Pressed : Frame.Normal;
        }

        private void ShowFrame(Frame frame)
        {
            if (frame == _frame) return;
            _frame = frame;
            switch (frame)
            {
                case Frame.Pressed: Apply(_defaultSkin.PressedSprite, _defaultSkin.Pivot, _defaultSkin.PressedTintMask); break;
                case Frame.Text: Apply(_defaultSkin.TextSprite, _defaultSkin.TextPivot, null); break;
                default: Apply(_defaultSkin.Sprite, _defaultSkin.Pivot, _defaultSkin.TintMask); break;
            }
        }

        // The UI module's last raycast for the mouse (may be a frame old): no extra raycasts.
        private bool OverTextInput()
        {
            if (EventSystem.current == null || EventSystem.current.currentInputModule is not InputSystemUIInputModule module)
                return false;
            RaycastResult hit = module.GetLastRaycastResult(Mouse.current.deviceId);
            if (!hit.isValid) return false;
            if (hit.gameObject != _lastHit)
            {
                _lastHit = hit.gameObject;
                _lastHitIsText = _lastHit.GetComponentInParent<TMP_InputField>() is { } field && field.IsInteractable();
            }
            return _lastHitIsText;
        }

        public void SetTintColor(Color32 color) =>
            _tintImage.color = MaskTint.Lift(color, _defaultSkin.TintMainShade);

        private void Apply(Sprite sprite, Vector2 pivot, Sprite tintMask)
        {
            _cursorImage.sprite = sprite;
            _cursorRect.pivot = pivot;
            _spritePixels = sprite.rect.size;
            _tintActive = tintMask != null;
            _tintImage.sprite = tintMask;
            _tintImage.enabled = IsVisible && _tintActive;
            _fitHeight = -1;
            FitToScreen();
        }

        private void FitToScreen()
        {
            float canvasScale = _rootCanvas.scaleFactor;
            if (Screen.height == _fitHeight && Mathf.Approximately(canvasScale, _fitCanvasScale)) return;
            _fitHeight = Screen.height;
            _fitCanvasScale = canvasScale;
            _cursorRect.sizeDelta = _spritePixels * _defaultSkin.PixelScaleFor(Screen.height) / canvasScale;
        }

        // Whole-pixel position: with the pivot on a sprite pixel edge every art pixel covers whole screen pixels.
        private void Follow()
        {
            Vector2 p = Mouse.current.position.ReadValue();
            _cursorRect.position = new Vector3(Mathf.Round(p.x), Mathf.Round(p.y), 0f);
        }

        private Image CreateTintLayer()
        {
            var go = new GameObject("CursorTint", typeof(RectTransform), typeof(Image));
            var rect = (RectTransform)go.transform;
            rect.SetParent(_cursorRect, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            var image = go.GetComponent<Image>();
            image.raycastTarget = false;
            image.enabled = false;
            return image;
        }
    }
}
