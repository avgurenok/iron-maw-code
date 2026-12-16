using Avgurenok.API;
using DG.Tweening;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// Small paper tab that puts the game into full screen (itch.io's own button is easy to miss).
    /// Hidden while already full screen; in the pause menu only shown while the menu is open.
    /// </summary>
    [RequireComponent(typeof(CanvasGroup))]
    public class FullscreenTab : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        [SerializeField, RequiredValue] private Button _button;
        [Tooltip("The paper piece that squashes and jerks on a click.")]
        [SerializeField, RequiredValue] private RectTransform _card;
        [SerializeField] private float _pressSeconds = 0.4f;
        [SerializeField] private float _squash = 0.82f;
        [SerializeField] private float _jerk = 7f;
        [SerializeField] private float _tiltDegrees = 6f;
        [Tooltip("Hover: the tab is picked up, straightened and grows a little, with a small wiggle.")]
        [SerializeField] private float _hoverScale = 1.08f;
        [SerializeField] private float _hoverSeconds = 0.18f;
        [SerializeField] private float _hoverWiggleDegrees = 3f;
        [Tooltip("Optional: show only while this pause menu is open.")]
        [SerializeField] private PauseMenuController _pauseMenu;

        private CanvasGroup _group;
        private bool _shown = true;
        private bool _hovered;
        private bool _restCached;
        private Vector2 _restPosition;
        private Quaternion _restRotation;
        private Tween _hover;
        private Sequence _press;

        private void Awake()
        {
            _group = GetComponent<CanvasGroup>();
            // WebGL defers the request to the end of this click, which the browser accepts as a user gesture.
            _button.onClick.AddListener(OnClick);
        }

        public void OnPointerEnter(PointerEventData eventData) => SetHovered(true);
        public void OnPointerExit(PointerEventData eventData) => SetHovered(false);

        private void OnClick()
        {
            Press();
            Screen.fullScreen = true;
        }

        // The sheet view settles the card in on enable; the rest pose is read on the first touch, after that.
        private void CacheRest()
        {
            if (_restCached) return;
            _restCached = true;
            _restPosition = _card.anchoredPosition;
            _restRotation = _card.localRotation;
        }

        private Vector3 TargetScale => Vector3.one * (_hovered ? _hoverScale : 1f);
        private Quaternion TargetRotation => _hovered ? Quaternion.identity : _restRotation;

        private void SetHovered(bool hovered)
        {
            CacheRest();
            _hovered = hovered;
            if (_press != null && _press.IsActive()) return; // the press ends on the new target
            _hover?.Kill();
            Sequence s = DOTween.Sequence().SetUpdate(true).SetLink(gameObject)
                .Join(_card.DOScale(TargetScale, _hoverSeconds).SetEase(Ease.OutBack, 2.5f))
                .Join(_card.DOLocalRotateQuaternion(TargetRotation, _hoverSeconds).SetEase(Ease.OutQuad));
            if (hovered)
                s.Append(_card.DOPunchRotation(new Vector3(0f, 0f, _hoverWiggleDegrees), 0.3f, 8, 0.6f));
            _hover = s;
        }

        /// <summary>Squash, overshoot back, with a damped jerk and tilt; ends on the hover/rest pose.</summary>
        private void Press()
        {
            CacheRest();
            _hover?.Kill();
            if (_press != null && _press.IsActive()) _press.Kill();
            _card.anchoredPosition = _restPosition;
            _card.localRotation = TargetRotation;
            float half = _pressSeconds * 0.3f;
            _press = DOTween.Sequence().SetUpdate(true).SetLink(gameObject)
                .Append(_card.DOScale(TargetScale * _squash, half).SetEase(Ease.OutQuad))
                .Append(_card.DOScale(TargetScale, _pressSeconds - half).SetEase(Ease.OutBack, 3f))
                .Insert(0f, _card.DOShakeAnchorPos(_pressSeconds, _jerk, 30, 90f, false, true))
                .Insert(0f, _card.DOShakeRotation(_pressSeconds, new Vector3(0f, 0f, _tiltDegrees), 24, 90f, true))
                .OnKill(SettlePose);
        }

        private void SettlePose()
        {
            if (_card == null) return;
            _card.anchoredPosition = _restPosition;
            _card.localRotation = TargetRotation;
            _card.localScale = TargetScale;
        }

        private void OnDisable()
        {
            _hover?.Kill();
            if (_press != null && _press.IsActive()) _press.Kill();
            _hovered = false;
            if (_restCached && _card != null)
            {
                _card.anchoredPosition = _restPosition;
                _card.localRotation = _restRotation;
                _card.localScale = Vector3.one;
            }
        }

        private void LateUpdate()
        {
            bool show = !Screen.fullScreen && (_pauseMenu == null || _pauseMenu.IsOpen);
            if (show == _shown) return;
            _shown = show;
            _group.alpha = show ? 1f : 0f;
            _group.interactable = show;
            _group.blocksRaycasts = show;
        }
    }
}
