using Avgurenok.API;
using Avgurenok.Gameplay;
using DG.Tweening;
using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// The wardrobe's receipt slip: icon + name + kind, the piece's plain "+" (green) / "-" (red) lines and one action
    /// button (BUY + coin price / WEAR / WORN). Reprints (feeds out of the top) on every selection. Feedback: NotEnough =
    /// the slip shakes, the price flashes red, BUY greys; Bought = a PAID stamp slams down and the button turns WEAR.
    /// Holds no data of its own: the panel prints what the wallet says.
    /// </summary>
    public class WardrobeReceipt : MonoBehaviour
    {
        public enum Action : byte { Buy, Wear, Worn }

        [SerializeField, RequiredValue] private RectTransform _slip;
        [SerializeField, RequiredValue] private RawImage _icon;
        [SerializeField, RequiredValue] private TMP_Text _name;
        [SerializeField, RequiredValue] private TMP_Text _kind;
        [SerializeField] private GameObject[] _lineRows = Array.Empty<GameObject>();
        [SerializeField] private TMP_Text[] _lineSigns = Array.Empty<TMP_Text>();
        [SerializeField] private TMP_Text[] _lineTexts = Array.Empty<TMP_Text>();
        [SerializeField, RequiredValue] private Button _button;
        [SerializeField, RequiredValue] private Image _buttonFace;
        [SerializeField, RequiredValue] private Graphic _buttonFrame;
        [SerializeField, RequiredValue] private TMP_Text _buttonLabel;
        [SerializeField, RequiredValue] private GameObject _priceGroup;
        [SerializeField, RequiredValue] private TMP_Text _price;
        [SerializeField, RequiredValue] private RectTransform _paidStamp;
        [SerializeField, RequiredValue] private Button _close;

        [SerializeField] private Color _plus = new Color32(10, 112, 42, 255);
        [SerializeField] private Color _minus = new Color32(150, 42, 36, 255);
        [SerializeField] private Color _ink = new Color32(38, 34, 36, 255);
        [SerializeField] private Color _signal = new Color32(228, 86, 24, 255);
        [SerializeField] private Color _paper = new Color32(246, 244, 236, 255);
        [SerializeField] private Color _greyFace = new Color32(200, 190, 170, 255);
        [SerializeField] private Color _fadedInk = new Color32(38, 34, 36, 150);

        public event System.Action OnActionClicked;
        public event System.Action OnCloseClicked;

        public Action CurrentAction { get; private set; }

        private OutfitPieceSO _piece;
        private bool _affordable;
        private int _priceValue;
        private Vector2 _slipRest;
        private Sequence _print, _shake, _stamp;

        private void Awake()
        {
            _slipRest = _slip.anchoredPosition;
            _paidStamp.gameObject.SetActive(false);
            _button.onClick.AddListener(() => OnActionClicked?.Invoke());
            _close.onClick.AddListener(() => OnCloseClicked?.Invoke());
            Loc.Changed += Reprint;
        }

        private void OnDestroy()
        {
            Loc.Changed -= Reprint;
            _button.onClick.RemoveAllListeners();
            _close.onClick.RemoveAllListeners();
        }

        private void OnDisable()
        {
            _print?.Kill(true);
            _shake?.Kill(true);
            _stamp?.Kill(true);
        }

        /// <summary>Prints the piece. <paramref name="feed"/> = a new selection: the slip feeds out again.</summary>
        public void Print(OutfitPieceSO piece, WardrobePieceState state, int price, bool affordable, bool feed)
        {
            bool samePiece = piece == _piece;
            _piece = piece;
            _priceValue = price;
            _affordable = affordable;
            CurrentAction = state switch
            {
                WardrobePieceState.ForSale => Action.Buy,
                WardrobePieceState.Owned => Action.Wear,
                _ => Action.Worn,
            };
            if (!samePiece || feed) _paidStamp.gameObject.SetActive(false);
            Reprint();
            if (feed) Feed();
        }

        private void Reprint()
        {
            if (_piece == null) return;
            _icon.texture = _piece.Icon;
            _icon.enabled = _piece.Icon != null; // every icon is 24x23 art px: the builder's slot fits them all
            _name.text = Loc.T(_piece.DisplayName);
            _kind.text = Loc.T(_piece.Slot == OutfitSlot.Boots ? "BOOTS" : "UNIFORM");

            int row = 0;
            foreach (string line in _piece.Pros) Line(row++, "+", line, _plus);
            foreach (string line in _piece.Cons) Line(row++, "-", line, _minus);
            for (; row < _lineRows.Length; row++) _lineRows[row].SetActive(false);

            _priceGroup.SetActive(CurrentAction == Action.Buy);
            _price.text = _priceValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
            switch (CurrentAction)
            {
                case Action.Buy:
                    _buttonLabel.text = Loc.T("BUY");
                    _buttonFace.color = _affordable ? _signal : _greyFace;
                    _buttonFrame.color = Color.clear;
                    _buttonLabel.color = _affordable ? _ink : _fadedInk;
                    _price.color = _affordable ? _ink : _minus;
                    _button.interactable = true; // a short purse still gets the shake, not a dead button
                    break;
                case Action.Wear:
                    _buttonLabel.text = Loc.T("WEAR");
                    _buttonFace.color = _paper;
                    _buttonFrame.color = _ink;
                    _buttonLabel.color = _ink;
                    _button.interactable = true;
                    break;
                default: // orange = current, like the worn piece's tag
                    _buttonLabel.text = Loc.T("WORN");
                    _buttonFace.color = _paper;
                    _buttonFrame.color = _signal;
                    _buttonLabel.color = _signal;
                    _button.interactable = false;
                    break;
            }
        }

        private void Line(int row, string sign, string text, Color color)
        {
            if (row >= _lineRows.Length)
            {
                Debug.LogError($"[WardrobeReceipt] {_piece.Id} has more than {_lineRows.Length} +/- lines; the rest are not printed.", this);
                return;
            }
            _lineRows[row].SetActive(true);
            _lineSigns[row].text = sign;
            _lineSigns[row].color = color;
            _lineTexts[row].text = Loc.T(text);
            _lineTexts[row].color = color;
        }

        // The slip feeds out of the printer: it grows down from its top edge, a tiny overshoot, settles.
        private void Feed()
        {
            _print?.Kill(true);
            _slip.localScale = new Vector3(1f, 0.05f, 1f);
            _print = DOTween.Sequence().SetUpdate(true).SetLink(gameObject)
                .Append(_slip.DOScaleY(1f, 0.26f).SetEase(Ease.OutBack, 1.2f))
                .OnKill(() => { if (_slip != null) _slip.localScale = Vector3.one; });
        }

        /// <summary>NotEnough: shake, the price flashes red three times, BUY greys out.</summary>
        public void ShowNotEnough()
        {
            _shake?.Kill(true);
            _affordable = false;
            Reprint();
            _slip.anchoredPosition = _slipRest;
            _shake = DOTween.Sequence().SetUpdate(true).SetLink(gameObject)
                .Join(_slip.DOShakeAnchorPos(0.45f, new Vector2(16f, 3f), 32, 0f, false, true))
                .Join(DOTween.Sequence()
                    .Append(_price.DOColor(_ink, 0.07f)).Append(_price.DOColor(_minus, 0.07f))
                    .Append(_price.DOColor(_ink, 0.07f)).Append(_price.DOColor(_minus, 0.07f))
                    .Append(_price.DOColor(_ink, 0.07f)).Append(_price.DOColor(_minus, 0.07f)))
                .OnKill(() => { if (_slip != null) _slip.anchoredPosition = _slipRest; });
        }

        /// <summary>Bought: the PAID stamp slams down (big → its size, quick fade-in) and the slip jolts.</summary>
        public void ShowPaid()
        {
            _stamp?.Kill(true);
            _paidStamp.gameObject.SetActive(true);
            _paidStamp.localScale = Vector3.one * 2.4f;
            var group = _paidStamp.GetComponent<CanvasGroup>();
            if (group != null) group.alpha = 0f;
            Sequence seq = DOTween.Sequence().SetUpdate(true).SetLink(gameObject)
                .Append(_paidStamp.DOScale(1f, 0.16f).SetEase(Ease.InQuad));
            if (group != null) seq.Join(group.DOFade(1f, 0.1f));
            seq.AppendCallback(() => WardrobeSounds.Play(WardrobeSound.Stamp))
                .Append(_slip.DOPunchAnchorPos(new Vector2(0f, -10f), 0.25f, 8, 0.6f))
                .OnKill(() =>
                {
                    if (_paidStamp != null) _paidStamp.localScale = Vector3.one;
                    if (group != null) group.alpha = 1f;
                    if (_slip != null) _slip.anchoredPosition = _slipRest;
                });
            _stamp = seq;
        }
    }
}
