using DG.Tweening;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// Press-and-hold feedback for any clickable paper object: on pointer down the targets squash at once, keep
    /// sinking slowly while the button is held (a creak), and spring back with an overshoot on release over the
    /// object (a click); dragging off lets them settle without the pop. Sits on the GameObject that receives the
    /// pointer events (next to its Button). Owns the local scale of its targets: never point it at a transform that
    /// another script scales.
    /// </summary>
    public class PaperPress : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerEnterHandler, IPointerExitHandler
    {
        [Tooltip("Squashed together. Empty = this transform.")]
        [SerializeField] private Transform[] _targets = System.Array.Empty<Transform>();
        [Tooltip("Scale at the moment of the press (x, y).")]
        [SerializeField] private Vector2 _pressScale = new(0.94f, 0.94f);
        [Tooltip("Extra squash reached after holding for _holdSeconds (multiplies _pressScale).")]
        [SerializeField, Range(0.8f, 1f)] private float _holdSquash = 0.97f;
        [SerializeField, Min(0.05f)] private float _holdSeconds = 0.6f;
        [Tooltip("Release pop: the OutBack overshoot.")]
        [SerializeField, Min(0f)] private float _overshoot = 4f;

        private Vector3[] _rest;
        private Selectable _selectable;
        private Sequence _seq;
        private bool _down;
        private bool _over;
        private bool _squashed;
        private Vector3 _downLossy; // this rect's world scale at the press, before the squash

        public void Configure(Vector2 pressScale, params Transform[] targets)
        {
            _pressScale = pressScale;
            _targets = targets ?? System.Array.Empty<Transform>();
        }

        private Transform[] Targets => _targets.Length > 0 ? _targets : new[] { transform };

        private void Awake()
        {
            _selectable = GetComponent<Selectable>();
            _targets = Targets;
            _rest = new Vector3[_targets.Length];
            for (int i = 0; i < _targets.Length; i++) _rest[i] = _targets[i] != null ? _targets[i].localScale : Vector3.one;
        }

        private bool Interactable => _selectable == null || _selectable.IsInteractable();

        public void OnPointerDown(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left || !Interactable) return;
            _down = true;
            _downLossy = transform.lossyScale;
            Squash();
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left || !_down) return;
            _down = false;
            Release(pop: _over);
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            _over = true;
            if (_down && !_squashed) Squash(); // dragged back on while still held
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            _over = false;
            // The squash itself shrinks the hit rect out from under a pointer held near its edge; releasing then
            // would grow it back under the pointer and loop enter/exit (and hover sounds) every frame.
            if (_down && !InsideRestFootprint(eventData)) Release(pop: false);
        }

        private bool InsideRestFootprint(PointerEventData eventData)
        {
            if (transform is not RectTransform rt) return false;
            Camera cam = eventData.enterEventCamera != null ? eventData.enterEventCamera : eventData.pressEventCamera;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, eventData.position, cam, out Vector2 local)) return false;
            Vector3 now = rt.lossyScale;
            if (Mathf.Approximately(_downLossy.x, 0f) || Mathf.Approximately(_downLossy.y, 0f)) return false;
            var rest = new Vector2(local.x * now.x / _downLossy.x, local.y * now.y / _downLossy.y);
            return rt.rect.Contains(rest);
        }

        private void Squash()
        {
            _squashed = true;
            Restart();
            for (int i = 0; i < _targets.Length; i++)
            {
                if (_targets[i] == null) continue;
                Vector3 pressed = Scaled(_rest[i], _pressScale);
                Vector3 held = Scaled(pressed, new Vector2(_holdSquash, _holdSquash));
                _seq.Insert(0f, _targets[i].DOScale(pressed, 0.06f).SetEase(Ease.OutQuad));
                _seq.Insert(0.06f, _targets[i].DOScale(held, _holdSeconds).SetEase(Ease.InOutSine));
            }
        }

        private void Release(bool pop)
        {
            _squashed = false;
            Restart();
            for (int i = 0; i < _targets.Length; i++)
            {
                if (_targets[i] == null) continue;
                _seq.Insert(0f, pop
                    ? _targets[i].DOScale(_rest[i], 0.32f).SetEase(Ease.OutBack, _overshoot)
                    : _targets[i].DOScale(_rest[i], 0.14f).SetEase(Ease.OutQuad));
            }
        }

        private void Restart()
        {
            _seq?.Kill();
            _seq = DOTween.Sequence().SetUpdate(true).SetLink(gameObject);
        }

        private static Vector3 Scaled(Vector3 s, Vector2 k) => new(s.x * k.x, s.y * k.y, s.z);

        private void OnDisable()
        {
            _seq?.Kill();
            _down = _over = _squashed = false;
            if (_rest == null) return;
            for (int i = 0; i < _targets.Length; i++)
                if (_targets[i] != null) _targets[i].localScale = _rest[i];
        }
    }
}
