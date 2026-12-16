using Avgurenok.API;
using DG.Tweening;
using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// Universal hover/press feedback for any interactive UI element.
    /// Attach directly to a Button (or any RectTransform) — no other setup required.
    /// Scales up on hover/select, scales down further on press, plays click sound on full click cycle.
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public class InteractiveUIElement : MonoBehaviour,
        IPointerEnterHandler, IPointerExitHandler,
        IPointerDownHandler, IPointerUpHandler, IPointerClickHandler,
        ISelectHandler, IDeselectHandler
    {
        [Header("Scale")]
        [SerializeField] private float _hoverScale = 1.08f;
        [SerializeField] private float _pressScale = 0.92f;
        [SerializeField] private float _normalScale = 1f;

        [Header("Timing")]
        [SerializeField] private float _hoverDuration = 0.15f;
        [SerializeField] private float _pressDuration = 0.08f;
        [SerializeField] private Ease _ease = Ease.OutQuad;

        [Header("Sound")]
        [Tooltip("The clip lives in MenuSoundsSO.")]
        [SerializeField] private bool _playClickSound = true;

        private RectTransform _rectTransform;
        private Selectable _selectable;
        private Tween _scaleTween;
        private bool _isHovered;
        private bool _isPressed;

        private readonly Lazy<IMenuSoundService> _sounds =
            new(() => ServiceLocator.Resolve<IMenuSoundService>());

        private void Awake()
        {
            _rectTransform = (RectTransform)transform;
            _selectable = GetComponent<Selectable>();
        }

        private bool IsInteractable => enabled && (_selectable == null || _selectable.interactable);

        public void OnPointerEnter(PointerEventData eventData)
        {
            _isHovered = true;
            if (IsInteractable) AnimateTo(_hoverScale, _hoverDuration);
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            _isHovered = false;
            if (!_isPressed) AnimateTo(_normalScale, _hoverDuration);
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            _isPressed = true;
            if (IsInteractable) AnimateTo(_pressScale, _pressDuration);
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            _isPressed = false;
            float target = _isHovered ? _hoverScale : _normalScale;
            AnimateTo(target, _pressDuration);
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (!IsInteractable || !_playClickSound) return;
            _sounds.Value.Play(MenuSoundEvent.Click);
        }

        public void OnSelect(BaseEventData eventData)
        {
            if (IsInteractable) AnimateTo(_hoverScale, _hoverDuration);
        }

        public void OnDeselect(BaseEventData eventData)
        {
            if (!_isPressed) AnimateTo(_normalScale, _hoverDuration);
        }

        private void AnimateTo(float targetScale, float duration)
        {
            _scaleTween?.Kill();
            _scaleTween = _rectTransform
                .DOScale(targetScale, duration)
                .SetEase(_ease)
                .SetUpdate(true);
        }

        private void OnDisable()
        {
            _scaleTween?.Kill();
            _rectTransform.localScale = Vector3.one * _normalScale;
            _isHovered = false;
            _isPressed = false;
        }
    }
}