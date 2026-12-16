using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Typewriter caption under the crosshair for MonsterSightingEvent: text appears letter by letter, white with the
    /// words in {braces} in red, and stalls on those words (slowly spelled, letter by letter). Drawn like
    /// ContributorNotice: a CPU texture of the paper bitmap font on a Screen Space - Camera canvas, so it lives on
    /// the 270p grid; ends by dissolving through an ordered-dither mask.
    /// </summary>
    public class SightingCaption : MonoBehaviour
    {
        private const int Pad = 2;
        private const int LineGap = 3;
        private const int FadeSteps = 4;

        [NoAutoStaticsCleanup]
        private static readonly int[] Bayer = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

        private struct Glyph
        {
            public char Char;
            public bool Red;
            public int Line;
            public int Column;
            public float Time;
        }

        private PaperFontSO _font;
        private RawImage _image;
        private Texture2D _texture;
        private Color32[] _pixels;
        private Color32 _white = new(200, 196, 186, 255);
        private Color32 _red = new(172, 30, 24, 255);
        private Color32 _shadow;
        private float _offsetY;
        private int _scale = 1;
        private float _shakePixels;
        private Vector2 _shake;
        private float _nextShakeAt;
        private Vector2 _basePosition;

        private readonly List<Glyph> _glyphs = new();
        private int _lineCount;
        private float _startTime;
        private float _fadeStart = float.PositiveInfinity;
        private float _fadeSeconds = 0.6f;
        private int _drawnCount = -1;
        private int _drawnLevel = -1;
        private bool _playing;

        private const float ShakeStepSeconds = 1f / 12f;

        /// <summary>
        /// Integer pixel scale of the text, red ink and a shake: the whole caption jumps by up to
        /// <paramref name="shakePixels"/> source pixels in X and Y at 12 Hz (the retro animation tick). 0 = still.
        /// </summary>
        public void Style(int scale, Color32 redInk, float shakePixels)
        {
            _scale = Mathf.Max(1, scale);
            _red = redInk;
            _shakePixels = Mathf.Max(0f, shakePixels);
            _drawnCount = -1;
        }

        /// <summary>Order on the HUD canvas (<see cref="HudOrder"/>).</summary>
        public void SetSortingOrder(int order) => GetComponent<Canvas>().sortingOrder = order;

        /// <summary>Seconds until every letter is typed (valid after Play).</summary>
        public float TypingSeconds { get; private set; }

        public static SightingCaption Create(Camera camera, PaperFontSO font, Color shadow, float offsetY)
        {
            GameObject root = HudCanvas.CreateLayer(camera, nameof(SightingCaption), HudOrder.Caption).gameObject;

            var imageObject = new GameObject("Text", typeof(RectTransform));
            imageObject.layer = root.layer;
            imageObject.transform.SetParent(root.transform, false);
            var image = imageObject.AddComponent<RawImage>();
            image.raycastTarget = false;
            image.enabled = false;

            var caption = root.AddComponent<SightingCaption>();
            caption._font = font;
            caption._image = image;
            caption._shadow = shadow;
            caption._offsetY = offsetY;
            return caption;
        }

        private void OnDestroy()
        {
            if (_texture != null) Destroy(_texture);
        }

        /// <summary>
        /// Starts typing. Lines split on '\n'; a word in {braces} is red and typed slowly with pauses around it.
        /// </summary>
        public void Play(string markup, float letterSeconds, float redLetterSeconds, float redPauseSeconds)
        {
            _glyphs.Clear();
            float t = 0f;
            int line = 0, column = 0;
            bool red = false;
            foreach (char c in markup)
            {
                if (c == '\n') { line++; column = 0; t += letterSeconds * 4f; continue; }
                if (c == '{') { red = true; t += redPauseSeconds; continue; }
                if (c == '}') { red = false; t += redPauseSeconds * 0.7f; continue; }
                _glyphs.Add(new Glyph { Char = c, Red = red, Line = line, Column = column++, Time = t });
                t += red ? redLetterSeconds : letterSeconds;
            }
            _lineCount = line + 1;
            TypingSeconds = t;
            _startTime = Time.unscaledTime;
            _fadeStart = float.PositiveInfinity;
            _drawnCount = _drawnLevel = -1;
            _playing = true;
            Allocate();
        }

        /// <summary>Begins the dithered dissolve now.</summary>
        public void FadeOut(float seconds)
        {
            _fadeSeconds = Mathf.Max(0.05f, seconds);
            _fadeStart = Time.unscaledTime;
        }

        public void Hide()
        {
            _playing = false;
            if (_image != null) _image.enabled = false;
        }

        private void Update()
        {
            if (!_playing || _texture == null) return;

            float now = Time.unscaledTime;
            float elapsed = now - _startTime;
            int count = 0;
            while (count < _glyphs.Count && _glyphs[count].Time <= elapsed) count++;

            int level = FadeSteps;
            if (now >= _fadeStart)
            {
                float k = 1f - (now - _fadeStart) / _fadeSeconds;
                level = Mathf.Clamp(Mathf.CeilToInt(k * FadeSteps), 0, FadeSteps);
                if (level == 0) { Hide(); return; }
            }

            if (count != _drawnCount || level != _drawnLevel) Draw(count, level);
            if (!_image.enabled) _image.enabled = true;
            ApplyShake(now);
        }

        private void ApplyShake(float now)
        {
            if (_shakePixels > 0f && now >= _nextShakeAt)
            {
                _nextShakeAt = now + ShakeStepSeconds;
                _shake = new Vector2(Mathf.Round(UnityEngine.Random.Range(-_shakePixels, _shakePixels)),
                    Mathf.Round(UnityEngine.Random.Range(-_shakePixels, _shakePixels))) * _scale;
            }
            else if (_shakePixels <= 0f) _shake = Vector2.zero;
            _image.rectTransform.anchoredPosition = _basePosition + _shake;
        }

        private void Allocate()
        {
            int columns = 0;
            foreach (Glyph g in _glyphs) columns = Mathf.Max(columns, g.Column + 1);
            int width = columns * _font.CellWidth + Pad * 2 + 1;
            int height = _lineCount * (_font.CellHeight + LineGap) - LineGap + Pad * 2 + 1;

            if (_texture == null || _texture.width != width || _texture.height != height)
            {
                if (_texture != null) Destroy(_texture);
                _texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
                {
                    name = "SightingCaption_Text",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                };
                _pixels = new Color32[width * height];
            }

            _image.texture = _texture;
            var rect = _image.rectTransform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(width, height) * _scale;
            _basePosition = new Vector2(width % 2 * 0.5f, Mathf.Round(_offsetY) + height % 2 * 0.5f);
            rect.anchoredPosition = _basePosition;
        }

        private void Draw(int count, int level)
        {
            _drawnCount = count;
            _drawnLevel = level;
            int width = _texture.width, height = _texture.height;
            int cellW = _font.CellWidth, cellH = _font.CellHeight;
            int threshold = level * 16 / FadeSteps;
            Array.Clear(_pixels, 0, _pixels.Length);

            // Each line is centred on its full width, so letters do not shift while typing.
            var lineColumns = new int[_lineCount];
            foreach (Glyph g in _glyphs) lineColumns[g.Line] = Mathf.Max(lineColumns[g.Line], g.Column + 1);

            for (int i = 0; i < count; i++)
            {
                Glyph g = _glyphs[i];
                int left = Pad + (width - Pad * 2 - 1 - lineColumns[g.Line] * cellW) / 2 + g.Column * cellW;
                int top = Pad + g.Line * (cellH + LineGap);
                Color32 ink = g.Red ? _red : _white;
                for (int y = 0; y < cellH; y++)
                    for (int x = 0; x < cellW; x++)
                    {
                        if (!_font.Pixel(g.Char, x, y)) continue;
                        int px = left + x, py = height - 1 - (top + y);
                        if (Bayer[(py & 3) * 4 + (px & 3)] >= threshold) continue;
                        Plot(px + 1, py - 1, _shadow, width, height, overwrite: false);
                        Plot(px, py, ink, width, height, overwrite: true);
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
