using Avgurenok.API;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// Global overlay icon for the local mic mute: red crossed mic while muted, green mic for a moment
    /// after unmuting. Lives above every menu (main, pause, in-game), so one component covers all of them.
    /// Shown only on a real state change, never on a no-op set. Pixel art 1:1 on the 270p RetroGrid reference canvas.
    /// </summary>
    public class MicMuteIndicator : MonoBehaviour
    {
        private const int Scale = 1;
        private const float UnmuteShowSeconds = 2f;
        private static readonly Vector2 Margin = new(17f, 50f); // 11 px icon centered over the loadout doll head (doll x 3 + 1 pad + col 18 = 22), 6 px above it (head top y 43)
        private static readonly Color MutedColor = new(0.9f, 0.1f, 0.1f, 1f);
        private static readonly Color LiveColor = new(0.25f, 0.9f, 0.35f, 1f);

        // 11x15 microphone, top row first.
        private static readonly string[] Glyph =
        {
            "...#####...",
            "...#####...",
            "...#####...",
            "...#####...",
            "...#####...",
            "...#####...",
            "#..#####..#",
            "#..#####..#",
            "#..#####..#",
            ".#.......#.",
            "..#.....#..",
            "...#####...",
            ".....#.....",
            ".....#.....",
            "...#####...",
        };

        private IVoiceMixerService _mixer;
        private Image _image;
        private Sprite _micSprite;
        private Sprite _crossedSprite;
        private bool _muted;
        private float _hideAt = -1f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Spawn()
        {
            var go = new GameObject(nameof(MicMuteIndicator), typeof(RectTransform));
            DontDestroyOnLoad(go);
            go.AddComponent<MicMuteIndicator>();
        }

        private void Awake()
        {
            var canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.pixelPerfect = true;
            canvas.sortingOrder = 500;
            var scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = RetroGrid.ReferenceResolution;
            scaler.matchWidthOrHeight = 1f;

            _micSprite = BuildSprite(crossed: false);
            _crossedSprite = BuildSprite(crossed: true);

            var iconGo = new GameObject("Icon", typeof(RectTransform));
            iconGo.transform.SetParent(transform, false);
            var rect = (RectTransform)iconGo.transform;
            rect.anchorMin = rect.anchorMax = Vector2.zero;
            rect.pivot = new Vector2(0f, 0f);
            rect.anchoredPosition = Margin;
            rect.sizeDelta = _micSprite.rect.size * Scale;
            _image = iconGo.AddComponent<Image>();
            _image.raycastTarget = false;
            _image.enabled = false;
        }

        private void OnDestroy()
        {
            if (_mixer != null) _mixer.OnLocalMicMuteChanged -= HandleMuteChanged;
        }

        private void Update()
        {
            if (_mixer == null)
            {
                if (!ServiceLocator.TryResolve(out _mixer)) return;
                _muted = _mixer.IsLocalMicMuted();
                _mixer.OnLocalMicMuteChanged += HandleMuteChanged;
                Refresh();
            }

            if (_hideAt >= 0f && Time.unscaledTime >= _hideAt)
            {
                _hideAt = -1f;
                Refresh();
            }
        }

        private void HandleMuteChanged(bool muted)
        {
            if (muted == _muted) return;
            _muted = muted;
            _hideAt = muted ? -1f : Time.unscaledTime + UnmuteShowSeconds;
            Refresh();
        }

        private void Refresh()
        {
            bool show = _muted || _hideAt >= 0f;
            _image.enabled = show;
            if (!show) return;
            _image.sprite = _muted ? _crossedSprite : _micSprite;
            _image.color = _muted ? MutedColor : LiveColor;
        }

        private static Sprite BuildSprite(bool crossed)
        {
            int h = Glyph.Length;
            int w = Glyph[0].Length;
            var pixels = new Color32[w * h];
            var white = new Color32(255, 255, 255, 255);
            for (int row = 0; row < h; row++)
            for (int x = 0; x < w; x++)
            {
                if (Glyph[row][x] != '#') continue;
                if (crossed && Mathf.Abs(x - SlashX(row, w, h) - 0.5f) <= 1.5f) continue; // 1 px gap each side of the 2 px slash
                pixels[(h - 1 - row) * w + x] = white;
            }

            if (crossed)
                for (int row = 0; row < h; row++)
                {
                    int lx = SlashX(row, w, h);
                    for (int dx = 0; dx <= 1; dx++)
                        if (lx + dx < w) pixels[(h - 1 - row) * w + lx + dx] = white;
                }

            var texture = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return Sprite.Create(texture, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f);
        }

        // Top-left to bottom-right diagonal.
        private static int SlashX(int row, int w, int h) => Mathf.RoundToInt(row * (w - 2f) / (h - 1f));
    }
}
