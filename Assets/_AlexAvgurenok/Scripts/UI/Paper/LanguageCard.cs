using Avgurenok.API;
using Avgurenok.Gameplay;
using DG.Tweening;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>Language card in the main menu's corner: two big buttons; the current language is stamped red.</summary>
    public class LanguageCard : MonoBehaviour
    {
        [Tooltip("The paper piece that spins on a click (stretched, pivot in the middle).")]
        [SerializeField, RequiredValue] private RectTransform _card;
        [SerializeField] private float _spinSeconds = 0.6f;
        [SerializeField] private float _jerk = 8f;
        [SerializeField, RequiredValue] private Button _english;
        [SerializeField, RequiredValue] private Image _englishFill;
        [SerializeField, RequiredValue] private TMP_Text _englishLabel;
        [SerializeField, RequiredValue] private Button _russian;
        [SerializeField, RequiredValue] private Image _russianFill;
        [SerializeField, RequiredValue] private TMP_Text _russianLabel;

        private Sequence _spin;
        private Quaternion _restRotation;
        private Vector2 _restPosition;

        private void Awake()
        {
            _english.onClick.AddListener(() => Pick(GameLanguage.English));
            _russian.onClick.AddListener(() => Pick(GameLanguage.Russian));
        }

        private void Pick(GameLanguage language)
        {
            Loc.SetLanguage(language);
            Spin();
        }

        /// <summary>A jerk and one full turn around the card's own center, then back to the exact rest pose.</summary>
        private void Spin()
        {
            if (_spin != null && _spin.IsActive()) _spin.Kill(complete: true);
            _restRotation = _card.localRotation;
            _restPosition = _card.anchoredPosition;
            _spin = DOTween.Sequence().SetUpdate(true).SetLink(gameObject)
                .Join(_card.DOLocalRotate(_restRotation.eulerAngles + new Vector3(0f, 0f, -360f), _spinSeconds, RotateMode.FastBeyond360).SetEase(Ease.OutBack))
                .Join(_card.DOShakeAnchorPos(_spinSeconds, _jerk, 30, 90f, false, true))
                .OnKill(RestPose);
        }

        private void RestPose()
        {
            if (_card == null) return;
            _card.localRotation = _restRotation;
            _card.anchoredPosition = _restPosition;
        }

        private void OnEnable()
        {
            Loc.Changed += Refresh;
            Refresh();
        }

        private void OnDisable()
        {
            Loc.Changed -= Refresh;
            if (_spin != null && _spin.IsActive()) _spin.Kill();
        }

        private void OnDestroy()
        {
            if (_english != null) _english.onClick.RemoveAllListeners();
            if (_russian != null) _russian.onClick.RemoveAllListeners();
        }

        private void Refresh()
        {
            Apply(_englishFill, _englishLabel, Loc.Current == GameLanguage.English);
            Apply(_russianFill, _russianLabel, Loc.Current == GameLanguage.Russian);
        }

        private static void Apply(Image fill, TMP_Text label, bool current)
        {
            fill.color = current ? PaperPalette.Signal : PaperPalette.Paper;
            label.color = current ? PaperPalette.Paper : PaperPalette.Ink;
        }
    }
}
