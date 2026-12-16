using Avgurenok.API;
using Cysharp.Threading.Tasks;
using DG.Tweening;
using System.Threading;
using TMPro;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The opaque loading screen: snake spinner, status line, rotating notices, elapsed clock and, while
    /// dispatching, the crew roster. Built from code on the loading canvas (Screen Space - Overlay), laid out
    /// in 640x360 retro units with an integer CanvasScaler factor so every glyph and texel stays a crisp block.
    /// Camera-independent: it covers whatever is (or is not) rendering underneath.
    /// </summary>
    public sealed class LoadingScreenView : MonoBehaviour
    {
        public enum Mode
        {
            Dispatch,
            Return,
        }

        private const float RetroWidth = 640f;
        private const float RetroHeight = 360f;
        private const float FontSize = 16f;
        // One retro pixel between glyphs (TMP spacing is em/100): VGA8's own 1 px gap vanished under the dithered
        // ink edge and mixed-case advice lines read as a smear.
        private const float LetterSpacing = 100f / FontSize;
        // Advice lines wrap (the longest are ~90 characters, the line holds ~65); 4 retro px between them.
        private const float NoticeLineSpacing = 4f * 100f / FontSize;
        private const float Margin = 24f;
        private const float DotsPeriod = 0.5f;
        private const float NoticePeriod = 4f;
        private const float RosterRefreshPeriod = 0.5f;

        private const byte DimAlpha = 110;
        // Advice is read, not glanced at: at 110 the alpha dither ate its strokes.
        private const byte NoticeAlpha = 170;

        /// <summary>HUD muted beige (PlayerStamina._hudColor, loadout slots): the loading screens speak the HUD's ink.</summary>
        [NoAutoStaticsCleanup] private static readonly Color32 HudInk = new(186, 171, 125, 255);

        private readonly LoadingRoster _roster = new();

        private Canvas _canvas;
        private CanvasScaler _scaler;
        private CanvasGroup _group;
        private Image _backdropImage;
        private RectTransform _content;
        private CanvasGroup _contentGroup;
        private RawImage _spinnerImage;
        private TMP_Text _status;
        private TMP_Text _notice;
        private TMP_Text _progressNote;
        private TMP_Text _rosterText;
        private TMP_Text _recordText;

        private Color32 _ink;
        private Color32 _dim;
        private string _dimHex;

        private Mode _mode;
        private string[] _notices;
        private float _shownAt;
        private int _dots = -1;
        private int _noticeIndex = -1;
        private int _noticeOffset;
        private float _nextRosterRefresh;

        public float Alpha => _group.alpha;
        public bool IsVisible => gameObject.activeSelf && _group.alpha > 0f;

        /// <summary>Unscaled time the view last went from hidden to visible.</summary>
        public float ShownAt => _shownAt;

        public static LoadingScreenView Create(Canvas canvas, TMP_FontAsset font, Material fontMaterial, Material imageMaterial)
        {
            var root = new GameObject("LoadingView", typeof(RectTransform), typeof(CanvasGroup));
            root.layer = canvas.gameObject.layer;
            var rect = (RectTransform)root.transform;
            rect.SetParent(canvas.transform, false);
            Stretch(rect);

            var view = root.AddComponent<LoadingScreenView>();
            view.Build(canvas, font, fontMaterial, imageMaterial);
            return view;
        }

        private void Build(Canvas canvas, TMP_FontAsset font, Material fontMaterial, Material imageMaterial)
        {
            _canvas = canvas;
            _canvas.pixelPerfect = true;
            if (!_canvas.TryGetComponent(out _scaler)) _scaler = _canvas.gameObject.AddComponent<CanvasScaler>();
            _scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
            ApplyPixelScale();

            _group = GetComponent<CanvasGroup>();
            _group.alpha = 0f;
            _group.blocksRaycasts = false;
            _group.interactable = false;

            var backdrop = new GameObject("Backdrop", typeof(RectTransform), typeof(Image));
            backdrop.transform.SetParent(transform, false);
            Stretch((RectTransform)backdrop.transform);
            _backdropImage = backdrop.GetComponent<Image>();
            _backdropImage.material = imageMaterial;
            _backdropImage.color = Color.black;

            // Everything but the backdrop: fades out on its own, before the backdrop starts to go.
            var content = new GameObject("Content", typeof(RectTransform), typeof(CanvasGroup));
            _content = (RectTransform)content.transform;
            _content.SetParent(transform, false);
            Stretch(_content);
            _contentGroup = content.GetComponent<CanvasGroup>();
            _contentGroup.interactable = false;
            _contentGroup.blocksRaycasts = false;

            var spinner = new GameObject("Spinner", typeof(RectTransform), typeof(RawImage));
            var spinnerRect = (RectTransform)spinner.transform;
            spinnerRect.SetParent(_content, false);
            spinnerRect.anchorMin = spinnerRect.anchorMax = spinnerRect.pivot = new Vector2(0.5f, 0.5f);
            spinnerRect.sizeDelta = new Vector2(PixelSnakeSpinner.Size, PixelSnakeSpinner.Size);
            spinnerRect.anchoredPosition = new Vector2(0f, 36f);
            _spinnerImage = spinner.GetComponent<RawImage>();
            _spinnerImage.raycastTarget = false;
            _spinnerImage.material = imageMaterial;
            spinner.AddComponent<PixelSnakeSpinner>();

            _status = CreateText("Status", font, fontMaterial, new Vector2(0.5f, 0.5f), new Vector2(0f, -12f), TextAlignmentOptions.Top);
            _notice = CreateText("Notice", font, fontMaterial, new Vector2(0.5f, 0.5f), new Vector2(0f, -34f), TextAlignmentOptions.Top);
            _notice.textWrappingMode = TextWrappingModes.Normal;
            _notice.lineSpacing = NoticeLineSpacing;
            // Dispatch only, same slot as the return notice: shader warmup progress.
            _progressNote = CreateText("ProgressNote", font, fontMaterial, new Vector2(0.5f, 0.5f), new Vector2(0f, -34f), TextAlignmentOptions.Top);
            _progressNote.gameObject.SetActive(false);
            _rosterText = CreateText("Roster", font, fontMaterial, new Vector2(0f, 0f), new Vector2(Margin, Margin), TextAlignmentOptions.BottomLeft);
            // Same box size and line count as the roster, anchored to the RIGHT edge: with the integer pixel scale a window
            // wider than 16:9 is wider than 640 units, and a left-anchored box ended the column two thirds across the screen.
            _recordText = CreateText("Records", font, fontMaterial, new Vector2(1f, 0f), new Vector2(-Margin, Margin), TextAlignmentOptions.BottomRight);

            ApplyPalette(Mode.Dispatch);
            gameObject.SetActive(false);
        }

        private TMP_Text CreateText(string name, TMP_FontAsset font, Material fontMaterial, Vector2 anchor, Vector2 position, TextAlignmentOptions alignment)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            var rect = (RectTransform)go.transform;
            rect.SetParent(_content, false);
            rect.anchorMin = rect.anchorMax = anchor;
            rect.pivot = new Vector2(anchor.x, alignment is TextAlignmentOptions.Top ? 1f : anchor.y);
            rect.anchoredPosition = position;
            rect.sizeDelta = new Vector2(RetroWidth - 2f * Margin, 0f);

            var text = go.GetComponent<TextMeshProUGUI>();
            text.font = font;
            text.fontSharedMaterial = fontMaterial;
            text.fontSize = FontSize;
            text.characterSpacing = LetterSpacing;
            text.alignment = alignment;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.overflowMode = TextOverflowModes.Overflow;
            text.raycastTarget = false;
            return text;
        }

        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }

        /// <summary>Activates the view in a mode; restarts its clock only when it was hidden.</summary>
        public void Show(Mode mode)
        {
            bool wasHidden = !IsVisible;
            if (wasHidden || mode != _mode)
            {
                _mode = mode;
                _notices = LoadingScreenCopy.ReturnNotices;
                ApplyPalette(mode);
                _rosterText.gameObject.SetActive(mode == Mode.Dispatch);
                _recordText.gameObject.SetActive(mode == Mode.Dispatch);
                _notice.gameObject.SetActive(mode == Mode.Return);
                _progressNote.gameObject.SetActive(false);
                _dots = _noticeIndex = -1;
                _nextRosterRefresh = 0f;
            }

            if (wasHidden)
            {
                _shownAt = Time.unscaledTime;
                _noticeOffset = Random.Range(0, _notices.Length);
            }

            // A new show cancels a fade-out in flight: content and backdrop are back to opaque.
            _contentGroup.DOKill();
            _backdropImage.DOKill();
            _contentGroup.alpha = 1f;
            _backdropImage.color = Color.black;

            gameObject.SetActive(true);
            // Now, not in the next Update: a stall right after Show would freeze the view at the old scale.
            ApplyPixelScale();
            _group.blocksRaycasts = true;
            Refresh();
        }

        // One ink for both modes: the HUD beige. The backdrop is pure black in both:
        // the retro dither leaves 0 alone, while the (8,7,7) desk color still sprouted grey dots.
        private void ApplyPalette(Mode mode)
        {
            _ink = HudInk;
            _dim = new Color32(_ink.r, _ink.g, _ink.b, DimAlpha);
            _dimHex = "#" + ColorUtility.ToHtmlStringRGBA(_dim);

            _backdropImage.color = Color.black;
            _spinnerImage.color = _ink;
            _status.color = _ink;
            _rosterText.color = _ink;
            _recordText.color = _ink;
            _notice.color = new Color32(_ink.r, _ink.g, _ink.b, NoticeAlpha);
            _progressNote.color = _notice.color;
        }

        public bool HasProgressNote => _progressNote.gameObject.activeSelf;

        /// <summary>Dim line under the status (dispatch); null or empty hides it. Text is already localized.</summary>
        public void SetProgressNote(string text)
        {
            bool show = !string.IsNullOrEmpty(text) && _mode == Mode.Dispatch;
            if (_progressNote.gameObject.activeSelf != show) _progressNote.gameObject.SetActive(show);
            if (show && _progressNote.text != text) _progressNote.text = text;
        }

        /// <summary>
        /// Opaque at once, no tween: a fade driven by frame time stalls at partial alpha when the
        /// scene load blocks the main thread, so the very next rendered frame must already be fully covered.
        /// </summary>
        public void ShowOpaque(Mode mode)
        {
            Show(mode);
            _group.DOKill();
            _group.alpha = 1f;
        }

        /// <summary>Fades from the current alpha; hides and stops blocking clicks once it reaches 0.</summary>
        public Tween FadeTo(float target, float duration, Ease ease = Ease.Linear)
        {
            _group.DOKill();
            Tween tween = _group.DOFade(target, duration).SetEase(ease).SetUpdate(true);
            if (target <= 0f) tween.OnComplete(Hide);
            return tween;
        }

        public UniTask FadeAsync(float target, float duration, Ease ease, CancellationToken ct)
            => FadeTo(target, duration, ease).ToUniTask(cancellationToken: ct);

        /// <summary>
        /// Two-stage exit: the text and snake fade fast and alone, leaving a bare dark screen for a beat,
        /// then the backdrop fades slowly. Hides the view at the end.
        /// </summary>
        public async UniTask FadeOutAsync(float contentDuration, float backdropDuration, Ease backdropEase, CancellationToken ct)
        {
            _group.DOKill();
            _contentGroup.DOKill();
            _backdropImage.DOKill();

            await _contentGroup.DOFade(0f, contentDuration).SetEase(Ease.Linear).SetUpdate(true).ToUniTask(cancellationToken: ct);
            await _backdropImage.DOFade(0f, backdropDuration).SetEase(backdropEase).SetUpdate(true).ToUniTask(cancellationToken: ct);
            Hide();
        }

        public void Hide()
        {
            _group.DOKill();
            _contentGroup.DOKill();
            _backdropImage.DOKill();
            _group.alpha = 0f;
            _group.blocksRaycasts = false;
            gameObject.SetActive(false);
        }

        // Right before UI layout and render of every frame, after any script changed the screen or render size: a scale
        // applied in Update lags one frame, and when that frame is followed by a compile stall the browser keeps showing
        // the view off-center/stretched for the whole stall.
        private void OnEnable() => Canvas.preWillRenderCanvases += ApplyPixelScale;

        private void OnDisable() => Canvas.preWillRenderCanvases -= ApplyPixelScale;

        private void OnDestroy()
        {
            _group.DOKill();
            _contentGroup.DOKill();
            _backdropImage.DOKill();
        }

        private void Update()
        {
            ApplyPixelScale();
            Refresh();
        }

        private void ApplyPixelScale()
        {
            if (_scaler == null) return; // OnEnable during Create, before the fields exist
            float fit = Mathf.Min(Screen.width / RetroWidth, Screen.height / RetroHeight);
            float factor = Mathf.Max(1f, Mathf.Floor(fit));
            if (!Mathf.Approximately(_scaler.scaleFactor, factor)) _scaler.scaleFactor = factor;
            // CanvasScaler copies its factor to the canvas only in its own Update; set the canvas now as well.
            if (_canvas != null && !Mathf.Approximately(_canvas.scaleFactor, factor)) _canvas.scaleFactor = factor;
        }

        private void Refresh()
        {
            float elapsed = Time.unscaledTime - _shownAt;

            int dots = Mathf.FloorToInt(elapsed / DotsPeriod) % 4;
            if (dots != _dots)
            {
                _dots = dots;
                string status = Loc.T(_mode == Mode.Dispatch ? LoadingScreenCopy.DispatchStatus : LoadingScreenCopy.ReturnStatus);
                // Padded so the centered line does not shift as the dots grow.
                _status.text = status + new string('.', dots) + new string(' ', 3 - dots);
            }

            int noticeIndex = Mathf.FloorToInt(elapsed / NoticePeriod);
            if (_mode == Mode.Return && noticeIndex != _noticeIndex)
            {
                _noticeIndex = noticeIndex;
                _notice.text = Loc.T(_notices[(noticeIndex + _noticeOffset) % _notices.Length]);
            }

            if (_mode == Mode.Dispatch && Time.unscaledTime >= _nextRosterRefresh)
            {
                _nextRosterRefresh = Time.unscaledTime + RosterRefreshPeriod;
                _rosterText.text = _roster.Build(_dimHex, out string records);
                _recordText.text = records;
            }
        }
    }
}
