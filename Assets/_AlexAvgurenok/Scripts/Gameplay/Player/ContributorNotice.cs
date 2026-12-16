using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// A short machine notice under the crosshair for the local player ("BLADES REMAIN SEALED UNTIL DEPARTURE.").
    /// On the HUD canvas, like InteractionHoldIndicator, so it goes through the same 270p pixel RT as the world. The text is drawn on the CPU with the paper pixel font (one canvas pixel = one retro
    /// pixel) with a hard drop shadow, fades in and out in ordered-dither steps instead of alpha, and now and then a line
    /// slips by one pixel, like a tired signal. Show() again while visible just keeps it up.
    /// Built by PlayerInteractor for the local owner; found through IRuntimeRegistry (by concrete type, so subclasses
    /// such as RemnantPriceCaption are separate lines that never steal Show() calls).
    /// </summary>
    public class ContributorNotice : MonoBehaviour, IRuntimable
    {
        private const int Pad = 2;
        private const int LineGap = 2;
        private const int FadeSteps = 4;

        // 4x4 Bayer thresholds (0..15).
        [NoAutoStaticsCleanup]
        private static readonly int[] Bayer = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private PaperFontSO _font;
        private RawImage _image;
        private Texture2D _texture;
        private Color32[] _pixels;
        private Color32 _ink;
        private Color32 _activeInk;
        private float _activeHoldSeconds;
        private Color32 _shadow;
        private float _offsetY;
        private float _holdSeconds;
        private float _fadeSeconds;

        private string _text;
        private string[] _lines = Array.Empty<string>();
        private float _shownAt = float.NegativeInfinity;
        private float _lastShowAt = float.NegativeInfinity;
        private int _drawnLevel = -1;
        private int _drawnSlip;
        private int _slipLine;
        private float _slipUntil;
        private float _nextSlipAt;

        /// <param name="sortingOrder">Order on the HUD canvas (<see cref="HudOrder"/>); any HUD order is above the screen effects.</param>
        public static T Create<T>(Camera camera, PaperFontSO font, Color ink, Color shadow, float offsetY,
            float holdSeconds, float fadeSeconds, int sortingOrder = HudOrder.Notice) where T : ContributorNotice
        {
            GameObject root = HudCanvas.CreateLayer(camera, typeof(T).Name, sortingOrder).gameObject;

            var imageObject = new GameObject("Text", typeof(RectTransform));
            imageObject.layer = root.layer;
            imageObject.transform.SetParent(root.transform, false);
            var image = imageObject.AddComponent<RawImage>();
            image.raycastTarget = false;
            image.enabled = false;

            T created = root.AddComponent<T>();
            ContributorNotice notice = created;
            notice._font = font;
            notice._image = image;
            notice._ink = ink;
            notice._activeInk = ink;
            notice._shadow = shadow;
            notice._offsetY = offsetY;
            notice._holdSeconds = Mathf.Max(0.1f, holdSeconds);
            notice._activeHoldSeconds = notice._holdSeconds;
            notice._fadeSeconds = Mathf.Max(0.05f, fadeSeconds);
            return created;
        }

        private void OnEnable() => _registry.Value.Register(this);

        private void OnDisable()
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
        }

        private void OnDestroy()
        {
            if (_texture != null) Destroy(_texture);
        }

        /// <summary>Loc.T on every '\n' line of an English text (hint blocks hold one key per line).</summary>
        protected static string TranslateLines(string text)
        {
            if (string.IsNullOrEmpty(text) || Loc.Current == GameLanguage.English) return text;
            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++) lines[i] = Loc.T(lines[i]);
            return string.Join("\n", lines);
        }

        /// <summary>Shows (or keeps showing) the notice. Lines are split on '\n'. The text is already translated.</summary>
        public void Show(string text)
        {
            if (string.IsNullOrEmpty(text) || _font == null) return;
            if (Time.unscaledTime < _lockUntil)
            {
                // An alarm owns the line: one-shot notices wait their turn, per-frame prompts of other lines are dropped.
                if (QueuesShows) Enqueue(text, null, _holdSeconds);
                return;
            }
            ShowInternal(text, null, _holdSeconds);
        }

        /// <summary>
        /// An alarm: same line in another ink (red for the dead-end crate) held for <paramref name="holdSeconds"/>.
        /// It owns the line for its whole hold; alarms and notices arriving meanwhile queue up and show in turn,
        /// never covering one another. The same text again while it is up just extends it.
        /// </summary>
        public void ShowAlarm(string text, Color ink, float holdSeconds)
        {
            if (string.IsNullOrEmpty(text) || _font == null) return;
            holdSeconds = Mathf.Max(0.1f, holdSeconds);
            float now = Time.unscaledTime;
            if (now < _lockUntil && text != _text)
            {
                Enqueue(text, ink, holdSeconds);
                return;
            }
            _lockUntil = now + holdSeconds;
            ShowInternal(text, ink, holdSeconds);
        }

        /// <summary>Drops the line at once (no fade), along with any alarm lock and queued lines.</summary>
        public void Hide()
        {
            _queue.Clear();
            _lockUntil = 0f;
            _lastShowAt = float.NegativeInfinity;
            _text = null;
            if (_image != null) _image.enabled = false;
        }

        /// <summary>Hides the local player's line of type T, if any (lines sharing one screen spot replace each other).</summary>
        public static void HideLine<T>() where T : ContributorNotice
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry) && registry.TryGetFirst(out T line)) line.Hide();
        }

        private const int MaxQueued = 8;

        private readonly Queue<(string text, Color? ink, float hold)> _queue = new();
        private float _lockUntil;

        /// <summary>Plain Show() calls queue behind an alarm. Only the generic line does: the others are per-frame prompts.</summary>
        protected virtual bool QueuesShows => GetType() == typeof(ContributorNotice);

        private void Enqueue(string text, Color? ink, float hold)
        {
            if (text == _text) return;
            foreach (var queued in _queue)
                if (queued.text == text) return;
            if (_queue.Count >= MaxQueued) _queue.Dequeue();
            _queue.Enqueue((text, ink, hold));
        }

        private void ShowInternal(string text, Color? ink, float holdSeconds)
        {
            if (string.IsNullOrEmpty(text) || _font == null) return;
            if (!ink.HasValue && BlocksPlainShow) return;

            float now = Time.unscaledTime;
            bool visible = now - _lastShowAt < _activeHoldSeconds + _fadeSeconds;
            Color32 inkNow = ink.HasValue ? (Color32)ink.Value : _ink;
            if (!inkNow.Equals(_activeInk))
            {
                _activeInk = inkNow;
                _text = null; // redraw in the new ink
            }
            _activeHoldSeconds = holdSeconds;
            if (text != _text)
            {
                _text = text;
                _lines = text.Split('\n');
                Allocate();
                visible = false;
            }
            if (!visible) _shownAt = now;
            _lastShowAt = now;
            _drawnLevel = -1;
        }

        /// <summary>While true, plain Show() calls are ignored (an alarm owns the line); ShowAlarm still goes through.</summary>
        protected virtual bool BlocksPlainShow => false;

        protected virtual void Update()
        {
            float now = Time.unscaledTime;
            if (_queue.Count > 0 && now >= _lockUntil)
            {
                var next = _queue.Dequeue();
                _lockUntil = now + next.hold;
                ShowInternal(next.text, next.ink, next.hold);
            }

            if (_texture == null) return;

            float fadeIn = (now - _shownAt) / _fadeSeconds;
            float fadeOut = (_lastShowAt + _activeHoldSeconds + _fadeSeconds - now) / _fadeSeconds;
            int level = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(fadeIn, fadeOut) * FadeSteps) + 1, 0, FadeSteps);
            if (fadeOut <= 0f) level = 0;

            if (level == 0)
            {
                if (_image.enabled) _image.enabled = false;
                return;
            }

            // A line slips by a pixel for a moment every now and then.
            if (now >= _nextSlipAt)
            {
                _slipLine = UnityEngine.Random.Range(0, _lines.Length) + 1;
                _slipUntil = now + 0.12f;
                _nextSlipAt = now + UnityEngine.Random.Range(0.6f, 2f);
            }
            int slip = now < _slipUntil ? _slipLine : 0;

            if (level != _drawnLevel || slip != _drawnSlip) Draw(level, slip);
            if (!_image.enabled) _image.enabled = true;
        }

        private void Allocate()
        {
            int columns = 0;
            foreach (string line in _lines) columns = Mathf.Max(columns, line.Length);
            int width = columns * _font.CellWidth + Pad * 2 + 2; // +1 slip, +1 shadow
            int height = _lines.Length * (_font.CellHeight + LineGap) - LineGap + Pad * 2 + 1;

            if (_texture == null || _texture.width != width || _texture.height != height)
            {
                if (_texture != null) Destroy(_texture);
                _texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
                {
                    name = "ContributorNotice_Text",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                };
                _pixels = new Color32[width * height];
            }

            _image.texture = _texture;
            var rect = _image.rectTransform;
            Vector2 anchor = ScreenAnchor;
            rect.anchorMin = rect.anchorMax = rect.pivot = anchor;
            rect.sizeDelta = new Vector2(width, height);
            if (anchor == new Vector2(0.5f, 0.5f))
            {
                // Whole pixels on the 270p grid: an odd size centred on a half pixel would sample between texels.
                var pos = new Vector2(width % 2 * 0.5f, Mathf.Round(_offsetY) + height % 2 * 0.5f);
                ClearBottomLeftHud(ref pos, width, height);
                rect.anchoredPosition = pos;
                return;
            }
            // Edge-hugging: the pivot sits on the anchored edge, the margin pulls it inward.
            Vector2 margin = EdgeMargin;
            rect.anchoredPosition = new Vector2(anchor.x > 0.5f ? -margin.x : margin.x, anchor.y > 0.5f ? -margin.y : margin.y);
        }

        /// <summary>Canvas px at the bottom-left kept free for the health heart, stamina ring and mic icon (0 = none).</summary>
        protected virtual float BottomLeftHudWidth => 0f;

        private const float BottomLeftHudHeight = 34f;

        // A centered line that would run under the bottom-left HUD slides right, or rises above it when too wide to slide.
        private void ClearBottomLeftHud(ref Vector2 pos, int width, int height)
        {
            float reserve = BottomLeftHudWidth;
            if (reserve <= 0f) return;
            Rect canvas = ((RectTransform)transform).rect;
            float bottom = canvas.height * 0.5f + pos.y - height * 0.5f;
            if (bottom >= BottomLeftHudHeight) return;
            float left = canvas.width * 0.5f + pos.x - width * 0.5f;
            if (left >= reserve) return;
            float shift = Mathf.Ceil(reserve - left);
            if (left + shift + width <= canvas.width) pos.x += shift;
            else pos.y += Mathf.Ceil(BottomLeftHudHeight - bottom);
        }

        /// <summary>Where the line hangs on the screen: (0.5, 0.5) = centre with the offset, else a corner/edge (0..1).</summary>
        protected virtual Vector2 ScreenAnchor => new(0.5f, 0.5f);

        /// <summary>Distance from the anchored edges in 270p pixels (ignored for the centre anchor).</summary>
        protected virtual Vector2 EdgeMargin => Vector2.zero;

        /// <summary>level 1..FadeSteps: share of pixels drawn through the Bayer mask. slip: 1-based line nudged right.</summary>
        private void Draw(int level, int slip)
        {
            _drawnLevel = level;
            _drawnSlip = slip;
            int width = _texture.width, height = _texture.height;
            int cellW = _font.CellWidth, cellH = _font.CellHeight;
            int threshold = level * 16 / FadeSteps;
            Array.Clear(_pixels, 0, _pixels.Length);

            for (int l = 0; l < _lines.Length; l++)
            {
                string line = _lines[l];
                int left = Pad + (_texture.width - Pad * 2 - 2 - line.Length * cellW) / 2 + (slip == l + 1 ? 1 : 0);
                int top = Pad + l * (cellH + LineGap);
                for (int i = 0; i < line.Length; i++)
                    for (int y = 0; y < cellH; y++)
                        for (int x = 0; x < cellW; x++)
                        {
                            if (!_font.Pixel(line[i], x, y)) continue;
                            int px = left + i * cellW + x, py = height - 1 - (top + y);
                            if (Bayer[(py & 3) * 4 + (px & 3)] >= threshold) continue;
                            Plot(px + 1, py - 1, _shadow, width, height, overwrite: false);
                            Plot(px, py, _activeInk, width, height, overwrite: true);
                        }
            }

            _texture.SetPixels32(_pixels);
            _texture.Apply(false, false);
        }

        private void Plot(int x, int y, Color32 color, int width, int height, bool overwrite)
        {
            if (x < 0 || y < 0 || x >= width || y >= height) return;
            int k = y * width + x;
            if (!overwrite && _pixels[k].a != 0) return;
            _pixels[k] = color;
        }
    }
}
