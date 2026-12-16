using DG.Tweening;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Avgurenok.UI
{
    /// <summary>Click toy for printed text: a short, damped jitter (position + slight tilt). Needs a raycast target.</summary>
    [RequireComponent(typeof(RectTransform))]
    public class PaperShakeOnClick : MonoBehaviour, IPointerClickHandler, IPointerEnterHandler
    {
        [SerializeField] private float _strength = 6f;
        [SerializeField] private float _tiltDegrees = 2.5f;
        [SerializeField] private float _duration = 0.35f;
        [Tooltip("Also shakes (once, not while still shaking) when the pointer enters.")]
        [SerializeField] private bool _shakeOnHover;

        private RectTransform _rt;
        private Vector2 _restPos;
        private Quaternion _restRot;
        private Sequence _seq;

        private void Awake()
        {
            _rt = (RectTransform)transform;
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            if (_shakeOnHover && (_seq == null || !_seq.IsActive())) Shake();
        }

        public void OnPointerClick(PointerEventData eventData) => Shake();

        private void Shake()
        {
            // Re-click mid-shake: snap back first so the rest pose never drifts.
            if (_seq != null && _seq.IsActive()) Settle();
            _restPos = _rt.anchoredPosition;
            _restRot = _rt.localRotation;
            _seq = DOTween.Sequence().SetUpdate(true).SetLink(gameObject)
                .Join(_rt.DOShakeAnchorPos(_duration, _strength, 28, 90f, false, true))
                .Join(_rt.DOShakeRotation(_duration, new Vector3(0f, 0f, _tiltDegrees), 24, 90f, true))
                .OnKill(Settle);
        }

        private void Settle()
        {
            if (_rt == null) return;
            _rt.anchoredPosition = _restPos;
            _rt.localRotation = _restRot;
        }

        private void OnDisable()
        {
            if (_seq != null && _seq.IsActive()) _seq.Kill();
        }
    }
}
