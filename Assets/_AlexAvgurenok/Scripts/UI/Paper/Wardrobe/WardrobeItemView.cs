using Avgurenok.Gameplay;
using DG.Tweening;
using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    public enum WardrobePieceState : byte { ForSale, Owned, Worn }

    /// <summary>
    /// One piece on a wardrobe clothesline: its hanging art on a pendulum, a small tag on a string under it (coin +
    /// price / green check = owned / orange tag + check = worn) and, for premium pieces, rare 2D sparkles. Brushing it
    /// swings it; a click selects it (it lifts and leans toward the receipt). Shows only what the panel hands in.
    /// </summary>
    public class WardrobeItemView : MonoBehaviour, IPointerEnterHandler, IPointerClickHandler
    {
        [SerializeField, RequiredValue] private RectTransform _swingRoot;
        [SerializeField, RequiredValue] private PaperPendulum _swing;
        [SerializeField, RequiredValue] private RawImage _art;
        [Tooltip("Selection outline: the piece's HangOutline silhouette behind the art.")]
        [SerializeField, RequiredValue] private RawImage _highlight;
        [SerializeField, RequiredValue] private RectTransform _tagSwingRoot;
        [SerializeField, RequiredValue] private PaperPendulum _tagSwing;
        [SerializeField, RequiredValue] private RectTransform _tag;
        [SerializeField, RequiredValue] private Graphic _tagPaper;
        [SerializeField, RequiredValue] private RectTransform _priceGroup;
        [SerializeField, RequiredValue] private TMP_Text _price;
        [SerializeField, RequiredValue] private Graphic _check;
        [SerializeField, RequiredValue] private RectTransform _hit;
        [SerializeField] private RectTransform[] _sparkles = Array.Empty<RectTransform>();

        [SerializeField] private Color _kraft = new Color32(206, 172, 112, 255);
        [SerializeField] private Color _worn = new Color32(228, 86, 24, 255);
        [SerializeField] private Color _ownedCheck = new Color32(10, 112, 42, 255);
        [SerializeField] private Color _wornCheck = new Color32(38, 34, 36, 255);
        [SerializeField] private Color _priceInk = new Color32(38, 34, 36, 255);
        [SerializeField] private Color _priceShort = new Color32(150, 42, 36, 255);
        [Tooltip("Degrees the selected piece leans toward the receipt (+ = the bottom swings right).")]
        [SerializeField] private float _selectedLean = 5f;
        [SerializeField] private Vector2 _sparkleEvery = new(1.6f, 4.5f);

        public event Action<WardrobeItemView> OnClicked;

        public OutfitPieceSO Piece { get; private set; }
        public WardrobePieceState State { get; private set; }

        private bool _selected;
        private float[] _nextSparkle = Array.Empty<float>();
        private Tween _lift;

        /// <summary>
        /// Hangs the piece's art at this many screen px per art px; the tag string starts at its hem. <paramref name="hookRow"/>
        /// = the art row that sits on the line (a coat's hook curl wraps over the rope; 0 = the art's top edge).
        /// </summary>
        public void Bind(OutfitPieceSO piece, float scale, float tagDrop, float hookRow = 0f)
        {
            Piece = piece;
            name = "Item_" + piece.Id;
            Texture2D art = piece.HangArt;
            _art.texture = art;
            Vector2 size = art != null ? new Vector2(art.width, art.height) * scale : new Vector2(120f, 160f);
            _art.rectTransform.sizeDelta = size;
            float lift = hookRow * scale;
            _art.rectTransform.anchoredPosition = new Vector2(0f, lift);
            _art.enabled = art != null;
            Texture2D outline = piece.HangOutline;
            _highlight.texture = outline;
            _highlight.enabled = outline != null;
            if (outline != null) _highlight.rectTransform.sizeDelta = new Vector2(outline.width, outline.height) * scale;
            _highlight.rectTransform.anchoredPosition = new Vector2(0f, lift + scale); // 1 art px above the art's top
            _highlight.canvasRenderer.SetAlpha(0f);
            _tagSwingRoot.anchoredPosition = new Vector2(0f, lift - size.y + tagDrop);
            _hit.sizeDelta = new Vector2(size.x, size.y + 90f);
            _hit.anchoredPosition = new Vector2(0f, lift);
            _tag.localEulerAngles = new Vector3(0f, 0f, UnityEngine.Random.Range(-8f, 8f)); // hand-hung, never in step
            _nextSparkle = new float[_sparkles.Length];
            for (int i = 0; i < _sparkles.Length; i++)
            {
                _sparkles[i].gameObject.SetActive(piece.Premium);
                _sparkles[i].localScale = Vector3.zero;
                _nextSparkle[i] = Time.unscaledTime + UnityEngine.Random.Range(0.3f, _sparkleEvery.y);
            }
        }

        public void Render(WardrobePieceState state, int price, bool affordable)
        {
            State = state;
            bool forSale = state == WardrobePieceState.ForSale;
            _priceGroup.gameObject.SetActive(forSale);
            _check.gameObject.SetActive(!forSale);
            _tagPaper.color = state == WardrobePieceState.Worn ? _worn : _kraft;
            _check.color = state == WardrobePieceState.Worn ? _wornCheck : _ownedCheck;
            if (forSale)
            {
                _price.text = price.ToString(System.Globalization.CultureInfo.InvariantCulture);
                _price.color = affordable ? _priceInk : _priceShort;
            }
        }

        public void SetSelected(bool selected)
        {
            if (_selected == selected) return;
            _selected = selected;
            _swing.Lean(selected ? _selectedLean : 0f);
            _lift?.Kill();
            _lift = DOTween.Sequence().SetUpdate(true).SetLink(gameObject)
                .Join(_swingRoot.DOScale(selected ? 1.08f : 1f, 0.22f).SetEase(selected ? Ease.OutBack : Ease.OutCubic));
            _highlight.CrossFadeAlpha(selected ? 1f : 0f, 0.15f, true);
            if (selected) Kick(1.4f);
        }

        /// <summary>A swing: brush (1), select (1.4), bought / worn (2+).</summary>
        public void Kick(float strength)
        {
            float side = UnityEngine.Random.value < 0.5f ? -1f : 1f;
            _swing.Kick(side * 55f * strength);
            _tagSwing.Kick(-side * 110f * strength);
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            Kick(0.8f);
            WardrobeSounds.Play(WardrobeSound.Brush);
        }

        public void OnPointerClick(PointerEventData eventData) => OnClicked?.Invoke(this);

        private void Update()
        {
            if (Piece == null || !Piece.Premium) return;
            for (int i = 0; i < _sparkles.Length; i++)
            {
                if (Time.unscaledTime < _nextSparkle[i]) continue;
                _nextSparkle[i] = Time.unscaledTime + UnityEngine.Random.Range(_sparkleEvery.x, _sparkleEvery.y);
                Twinkle(_sparkles[i]);            }
        }

        private void Twinkle(RectTransform sparkle)
        {
            sparkle.DOKill(true);
            sparkle.localScale = Vector3.zero;
            sparkle.localRotation = Quaternion.identity;
            float peak = UnityEngine.Random.Range(0.6f, 1f);
            DOTween.Sequence().SetUpdate(true).SetLink(sparkle.gameObject).SetTarget(sparkle)
                .Append(sparkle.DOScale(peak, 0.16f).SetEase(Ease.OutBack))
                .Join(sparkle.DOLocalRotate(new Vector3(0f, 0f, 45f), 0.5f))
                .Append(sparkle.DOScale(0f, 0.3f).SetEase(Ease.InCubic));
        }

        private void OnDisable()
        {
            _lift?.Kill();
            foreach (RectTransform s in _sparkles)
            {
                if (s == null) continue;
                s.DOKill();
                s.localScale = Vector3.zero;
            }
            if (_swingRoot != null) _swingRoot.localScale = _selected ? Vector3.one * 1.08f : Vector3.one;
        }
    }
}
