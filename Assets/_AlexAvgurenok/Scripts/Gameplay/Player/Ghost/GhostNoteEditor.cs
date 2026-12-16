using Avgurenok.API;
using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The ghost's handwriting desk (P): the sheet exactly as the fax will print it (PaperSheetArt at 1 texel = 1 pixel
    /// of the 270p frame) next to the limits and the keys. Typing goes straight to the keyboard's text stream; the
    /// Player map is blocked meanwhile, so nothing else hears the keys. ENTER or a click on PRINT sends the text,
    /// SHIFT+ENTER breaks a line, TAB cancels. Only what the fax font has (ASCII, Cyrillic, N-sign, guillemets, em dash).
    /// </summary>
    public class GhostNoteEditor : MonoBehaviour
    {
        private const float BackspaceRepeatDelay = 0.4f;
        private const float BackspaceRepeatInterval = 0.05f;
        private const float CaretBlinkSeconds = 0.5f;
        private const float RefusedFlashSeconds = 0.35f;

        private static readonly Color32 Ink = new(225, 228, 232, 255);
        private static readonly Color32 DimInk = new(150, 156, 165, 255);
        private static readonly Color32 RefusedInk = new(255, 120, 90, 255);
        private static readonly Color32 Shadow = new(0, 0, 0, 220);

        private PaperFontSO _font;
        private Action<string> _onSubmit;
        private Action _onClosed;
        private string _text = string.Empty;
        private int _openedFrame;
        private bool _closed;

        private RawImage _sheet;
        private Texture2D _sheetTexture;
        private bool _caretShown;
        private float _nextCaretFlip;
        private bool _dirty = true;

        private PixelLabel _counter;
        private PixelLabel _button;
        private Image _buttonBack;
        private float _refusedUntil;
        private float _nextBackspaceAt;

        private readonly Lazy<IInputWriteService> _inputWrite = new(() => ServiceLocator.Resolve<IInputWriteService>());
        private readonly Lazy<ICustomCursorService> _cursor = new(() => ServiceLocator.Resolve<ICustomCursorService>());

        public static GhostNoteEditor Open(PaperFontSO font, Action<string> onSubmit, Action onClosed)
        {
            var root = new GameObject(nameof(GhostNoteEditor), typeof(RectTransform));
            var editor = root.AddComponent<GhostNoteEditor>();
            editor._font = font;
            editor._onSubmit = onSubmit;
            editor._onClosed = onClosed;
            editor._openedFrame = Time.frameCount;
            editor.Build();
            editor.TakeInput();
            return editor;
        }

        /// <summary>Closes without printing. restoreInput: hand the Player map back (false while the run is torn down).</summary>
        public void Close(bool restoreInput)
        {
            if (_closed) return;
            _closed = true;
            ReleaseInput(restoreInput);
            _onClosed?.Invoke();
            Destroy(gameObject);
        }

        private void TakeInput()
        {
            _inputWrite.Value.SetActionMapToBlocked();
            Cursor.lockState = CursorLockMode.None;
            _cursor.Value.Show();
            if (Keyboard.current != null) Keyboard.current.onTextInput += HandleTextInput;
        }

        private void ReleaseInput(bool restorePlayer)
        {
            if (Keyboard.current != null) Keyboard.current.onTextInput -= HandleTextInput;
            if (restorePlayer) _inputWrite.Value.SetActionMapToPlayer();
        }

        private void OnDestroy()
        {
            if (!_closed)
            {
                // Destroyed with the scene: never steal input back from whatever is unloading it.
                _closed = true;
                ReleaseInput(restorePlayer: false);
            }
            if (_sheetTexture != null) Destroy(_sheetTexture);
        }

        // ─── Input ────────────────────────────────────────────────────────────

        private void HandleTextInput(char c)
        {
            // The P that opened the desk arrives in the same input update.
            if (_closed || Time.frameCount == _openedFrame) return;
            if (!PaperSheetArt.IsNoteChar(c)) return; // control keys are read in Update
            TryAppend(c);
        }

        private void TryAppend(char c)
        {
            string next = _text + c;
            if (!PaperSheetArt.NoteFits(next))
            {
                _refusedUntil = Time.unscaledTime + RefusedFlashSeconds;
                return;
            }
            _text = next;
            _dirty = true;
        }

        private void Update()
        {
            if (_closed) return;
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && Time.frameCount != _openedFrame)
            {
                // Tab, not Esc: in a browser Esc drops pointer lock and fullscreen.
                if (keyboard.tabKey.wasPressedThisFrame)
                {
                    Close(restoreInput: true);
                    return;
                }
                bool enter = keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame;
                if (enter && keyboard.shiftKey.isPressed) TryAppend('\n');
                else if (enter)
                {
                    Submit();
                    return;
                }
                TickBackspace(keyboard);
            }

            Mouse mouse = Mouse.current;
            bool hover = mouse != null && RectTransformUtility.RectangleContainsScreenPoint(_buttonBack.rectTransform, mouse.position.ReadValue(), null);
            _buttonBack.color = hover ? new Color(1f, 1f, 1f, 0.28f) : new Color(1f, 1f, 1f, 0.12f);
            if (hover && mouse.leftButton.wasPressedThisFrame)
            {
                Submit();
                return;
            }

            if (Time.unscaledTime >= _nextCaretFlip)
            {
                _caretShown = !_caretShown;
                _nextCaretFlip = Time.unscaledTime + CaretBlinkSeconds;
                _dirty = true;
            }
            if (_dirty) Redraw();
            RedrawCounter();
        }

        private void TickBackspace(Keyboard keyboard)
        {
            if (!keyboard.backspaceKey.isPressed || _text.Length == 0) return;
            float now = Time.unscaledTime;
            if (keyboard.backspaceKey.wasPressedThisFrame) _nextBackspaceAt = now + BackspaceRepeatDelay;
            else if (now >= _nextBackspaceAt) _nextBackspaceAt = now + BackspaceRepeatInterval;
            else return;
            _text = _text[..^1];
            _dirty = true;
        }

        private void Submit()
        {
            if (string.IsNullOrWhiteSpace(_text))
            {
                _refusedUntil = Time.unscaledTime + RefusedFlashSeconds;
                return;
            }
            string text = _text;
            Action<string> submit = _onSubmit;
            _onClosed = null; // the submit callback owns the outcome
            Close(restoreInput: true);
            submit?.Invoke(text);
        }

        // ─── View ─────────────────────────────────────────────────────────────

        private void Build()
        {
            var canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.pixelPerfect = true;
            canvas.sortingOrder = 300;
            var scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = RetroGrid.ReferenceResolution;
            scaler.matchWidthOrHeight = 1f;

            var backdrop = NewChild<Image>("Backdrop");
            Stretch(backdrop.rectTransform);
            backdrop.color = new Color(0f, 0f, 0f, 0.72f);
            backdrop.raycastTarget = false;

            _sheet = NewChild<RawImage>("Sheet");
            Place(_sheet.rectTransform, new Vector2(-80f, 0f), new Vector2(PaperSheetArt.Width, PaperSheetArt.Height));
            _sheet.raycastTarget = false;

            PixelLabel.Create(transform, _font, new[] { Loc.T("HANDWRITTEN NOTE"), Loc.T("THE FAX WILL PRINT IT"), Loc.T("AS YOU SEE IT.") }, Ink, Shadow)
                .Place(new Vector2(18f, 96f));
            _counter = PixelLabel.Create(transform, _font, new[] { " " }, Ink, Shadow);
            _counter.Place(new Vector2(18f, 40f));
            PixelLabel.Create(transform, _font, new[] { Loc.T("ENTER  PRINT"), Loc.T("SHIFT+ENTER  NEW LINE"), Loc.T("BACKSPACE  ERASE"), Loc.T("TAB  TEAR IT UP") }, DimInk, Shadow)
                .Place(new Vector2(18f, -10f));

            _buttonBack = NewChild<Image>("PrintButton");
            Place(_buttonBack.rectTransform, new Vector2(88f, -92f), new Vector2(100f, 24f));
            _buttonBack.raycastTarget = false;
            _button = PixelLabel.Create(transform, _font, new[] { Loc.T("[ PRINT ]") }, Ink, Shadow);
            _button.PlaceCentered(new Vector2(88f, -92f));
        }

        private void Redraw()
        {
            _dirty = false;
            string preview = _caretShown && PaperSheetArt.NoteFits(_text + "_") ? _text + "_" : _text;
            var content = new PaperContent
            {
                Kind = PaperKind.Note,
                Seed = 7,
                NoteText = new Unity.Collections.FixedString512Bytes(preview),
            };
            if (_sheetTexture != null) Destroy(_sheetTexture);
            _sheetTexture = PaperSheetArt.Render(content, _font);
            _sheet.texture = _sheetTexture;
        }

        private string _counterText;

        private void RedrawCounter()
        {
            int lines = PaperSheetArt.WrapNote(_text).Count;
            bool refused = Time.unscaledTime < _refusedUntil;
            string text = Loc.F("{0}/{1} CHARACTERS", _text.Length, PaperSheetArt.NoteMaxChars)
                          + "\n" + Loc.F("{0}/{1} LINES", lines, PaperSheetArt.NoteMaxLines)
                          + (refused ? "\n" + Loc.T("NO MORE ROOM") : "\n ");
            if (text == _counterText) return;
            _counterText = text;
            _counter.SetText(text.Split('\n'), refused ? RefusedInk : Ink);
        }

        private T NewChild<T>(string childName) where T : Graphic
        {
            var go = new GameObject(childName, typeof(RectTransform));
            go.transform.SetParent(transform, false);
            return go.AddComponent<T>();
        }

        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }

        private static void Place(RectTransform rect, Vector2 center, Vector2 size)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = center;
            rect.sizeDelta = size;
        }
    }

    /// <summary>A few lines of the paper pixel font drawn on the CPU into a RawImage, 1 texel = 1 canvas pixel, hard shadow.</summary>
    public class PixelLabel : MonoBehaviour
    {
        private const int LineGap = 2;

        private PaperFontSO _font;
        private RawImage _image;
        private Texture2D _texture;
        private Color32 _shadow;

        public static PixelLabel Create(Transform parent, PaperFontSO font, string[] lines, Color32 ink, Color32 shadow)
        {
            var go = new GameObject(nameof(PixelLabel), typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var label = go.AddComponent<PixelLabel>();
            label._font = font;
            label._shadow = shadow;
            label._image = go.AddComponent<RawImage>();
            label._image.raycastTarget = false;
            label.SetText(lines, ink);
            return label;
        }

        /// <summary>Left edge at x, vertical center at y (canvas pixels from the screen center).</summary>
        public void Place(Vector2 leftCenter)
        {
            var rect = _image.rectTransform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0f, 0.5f);
            rect.anchoredPosition = new Vector2(leftCenter.x, leftCenter.y + (_texture.height % 2) * 0.5f);
        }

        public void PlaceCentered(Vector2 center)
        {
            var rect = _image.rectTransform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = center + new Vector2(_texture.width % 2 * 0.5f, _texture.height % 2 * 0.5f);
        }

        public void SetText(string[] lines, Color32 ink)
        {
            int columns = 1;
            foreach (string line in lines) columns = Mathf.Max(columns, line.Length);
            int cellW = _font.CellWidth, cellH = _font.CellHeight;
            int width = columns * cellW + 1, height = lines.Length * (cellH + LineGap) - LineGap + 1;

            if (_texture == null || _texture.width != width || _texture.height != height)
            {
                if (_texture != null) Destroy(_texture);
                _texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
                {
                    name = "PixelLabel",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                };
            }

            var pixels = new Color32[width * height];
            for (int l = 0; l < lines.Length; l++)
            for (int i = 0; i < lines[l].Length; i++)
            for (int y = 0; y < cellH; y++)
            for (int x = 0; x < cellW; x++)
            {
                if (!_font.Pixel(lines[l][i], x, y)) continue;
                int px = i * cellW + x, py = height - 1 - (l * (cellH + LineGap) + y);
                if (px + 1 < width && py - 1 >= 0 && pixels[(py - 1) * width + px + 1].a == 0) pixels[(py - 1) * width + px + 1] = _shadow;
                pixels[py * width + px] = ink;
            }
            _texture.SetPixels32(pixels);
            _texture.Apply(false, false);
            _image.texture = _texture;
            _image.rectTransform.sizeDelta = new Vector2(width, height);
        }

        private void OnDestroy()
        {
            if (_texture != null) Destroy(_texture);
        }
    }
}
