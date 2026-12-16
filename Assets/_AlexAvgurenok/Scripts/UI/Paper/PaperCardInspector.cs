using Avgurenok.API;
using DG.Tweening;
using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// A small card on the desk you can pick up. Hovering the paper (not its buttons) lifts it with a little
    /// jolt; a click brings it to the middle of the screen, as tall as the screen allows, over a dimmed desk. A click outside it or
    /// Esc (the menu host calls TryCollapse) lays it back in its place.
    /// </summary>
    public class PaperCardInspector : MonoBehaviour, IPointerEnterHandler, IPointerMoveHandler, IPointerExitHandler, IPointerClickHandler
    {
        [SerializeField, RequiredValue] private RectTransform _card;
        [Tooltip("Full-screen dim behind the raised card; its Button closes the card.")]
        [SerializeField, RequiredValue] private CanvasGroup _dim;
        [SerializeField, RequiredValue] private Button _dimButton;
        [Tooltip("Sheet that lies over the card at rest (the main menu sheet). Raised, the dim and the card move just above it; " +
                 "laid back, they return under it. Slips later in the hierarchy stay on top either way.")]
        [SerializeField] private Transform _coverSheet;
        [Tooltip("Other sheets the raised card must also clear (the wardrobe): it lands just above the LAST of them all.")]
        [SerializeField] private Transform[] _moreCovers = Array.Empty<Transform>();
        [Tooltip("Hovering these (the card's own controls) does not jolt the card.")]
        [SerializeField] private RectTransform[] _controls = Array.Empty<RectTransform>();

        [Header("Hover")]
        [SerializeField] private float _hoverLift = 1.035f;
        [SerializeField] private float _hoverJolt = 2.2f;

        [Header("Raised")]
        [Tooltip("Gap between the raised card and the screen edges, in canvas units: the card fills the height but this.")]
        [SerializeField, Min(0f)] private float _raisedMargin = 6f;
        [SerializeField] private float _raiseDuration = 0.28f;

        private readonly Lazy<IMenuSoundService> _sounds = new(() => ServiceLocator.Resolve<IMenuSoundService>());

        // anchoredPosition, not localPosition: PaperCornerFit moves the holder's pivot (bottom-left ↔ top-right),
        // which shifts the card's localPosition by its own size but leaves anchoredPosition alone.
        private Vector2 _restPosition;
        private Quaternion _restRotation;
        private bool _restCached;
        private bool _overPaper;
        private Sequence _motion;
        private Tween _hoverScale;
        private Tween _jolt;
        // Raised, or on its way up or back: hover must not touch the motion (the shrinking card passes under the cursor).
        private bool _busy;

        public bool IsRaised { get; private set; }

        private void Awake()
        {
            _dimButton.onClick.AddListener(Collapse);
            SetDim(0f, blocks: false);
        }

        private void OnDestroy()
        {
            if (_dimButton != null) _dimButton.onClick.RemoveListener(Collapse);
        }

        private void OnEnable() => LayUnderCover();

        private void OnDisable()
        {
            _motion?.Kill();
            _hoverScale?.Kill();
            _jolt?.Kill();
            _overPaper = false;
            _busy = false;
            // Sibling order is restored in OnEnable: hierarchy changes are refused while a parent is deactivating.
            if (!_restCached) return;
            IsRaised = false;
            _card.anchoredPosition = _restPosition;
            _card.localRotation = _restRotation;
            _card.localScale = Vector3.one;
            SetDim(0f, blocks: false);
        }

        public void OnPointerEnter(PointerEventData eventData) => TrackHover(eventData);
        public void OnPointerMove(PointerEventData eventData) => TrackHover(eventData);

        public void OnPointerExit(PointerEventData eventData)
        {
            if (eventData.pointerCurrentRaycast.gameObject != null
                && eventData.pointerCurrentRaycast.gameObject.transform.IsChildOf(transform)) return;
            SetHovered(false);
        }

        // Clicks on the card's buttons and field never get here: those controls take the click themselves.
        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left || IsRaised) return;
            Raise();
        }

        /// <summary>Esc: lays a raised card back. False when there was nothing to close.</summary>
        public bool TryCollapse()
        {
            if (!IsRaised) return false;
            Collapse();
            return true;
        }

        private void TrackHover(PointerEventData eventData)
        {
            GameObject hit = eventData.pointerCurrentRaycast.gameObject;
            SetHovered(hit != null && hit.transform.IsChildOf(transform) && !IsOverControl(hit.transform));
        }

        private bool IsOverControl(Transform hit)
        {
            foreach (RectTransform control in _controls)
                if (control != null && control.gameObject.activeInHierarchy && hit.IsChildOf(control)) return true;
            return false;
        }

        private void SetHovered(bool overPaper)
        {
            if (overPaper == _overPaper) return;
            _overPaper = overPaper;
            if (_busy) return;
            CacheRest();

            _hoverScale?.Kill();
            _hoverScale = _card.DOScale(overPaper ? _hoverLift : 1f, 0.12f).SetEase(Ease.OutQuad).SetUpdate(true);
            if (!overPaper) return;

            // A jolt, not a wobble: one short kick that settles back to the card's own tilt.
            _jolt?.Kill(complete: true);
            _jolt = _card.DOPunchRotation(new Vector3(0f, 0f, _hoverJolt), 0.3f, 6, 0.5f).SetUpdate(true);
            _sounds.Value.Play(MenuSoundEvent.Hover);
        }

        private void Raise()
        {
            CacheRest();
            IsRaised = true;
            _busy = true;
            _hoverScale?.Kill();
            _jolt?.Kill(complete: true);
            _sounds.Value.Play(MenuSoundEvent.CardRaise);

            var layer = (RectTransform)transform.parent;
            Vector3 centerLocal = transform.InverseTransformPoint(layer.TransformPoint(layer.rect.center));
            Vector2 center = (Vector2)(centerLocal - _card.localPosition) + _card.anchoredPosition;
            Vector2 room = layer.rect.size - 2f * _raisedMargin * Vector2.one;
            Vector2 size = _card.rect.size;
            float fit = Mathf.Min(room.x / size.x, room.y / size.y);
            float scale = fit / Mathf.Max(0.01f, transform.localScale.x); // the holder may be shrunk by PaperCornerFit

            SetDim(_dim.alpha, blocks: true);
            LiftOverCover();
            Animate(center, Quaternion.identity, scale, dimAlpha: 1f);
        }

        // Rest order: Dim, Card, Cover. SetSiblingIndex(cover index) on a node before the cover lands it right after the cover.
        private int _restDimIndex = -1;

        private void LiftOverCover()
        {
            if (_coverSheet == null || _restDimIndex >= 0) return;
            if (_dim.transform.parent != transform.parent || _coverSheet.parent != transform.parent)
            {
                Debug.LogError($"[PaperCardInspector] {name}: dim, card and cover sheet must be siblings; card stays under the cover.", this);
                return;
            }
            Transform top = _coverSheet;
            foreach (Transform cover in _moreCovers)
                if (cover != null && cover.parent == transform.parent && cover.GetSiblingIndex() > top.GetSiblingIndex()) top = cover;
            _restDimIndex = _dim.transform.GetSiblingIndex();
            transform.SetSiblingIndex(top.GetSiblingIndex());
            _dim.transform.SetSiblingIndex(top.GetSiblingIndex());
        }

        private void LayUnderCover()
        {
            if (_restDimIndex < 0) return;
            _dim.transform.SetSiblingIndex(_restDimIndex);
            transform.SetSiblingIndex(_restDimIndex + 1);
            _restDimIndex = -1;
        }

        private void Collapse()
        {
            if (!IsRaised) return;
            IsRaised = false;
            _sounds.Value.Play(MenuSoundEvent.CardCollapse);
            _dim.blocksRaycasts = false;
            Animate(_restPosition, _restRotation, 1f, dimAlpha: 0f);
            _motion.OnComplete(() =>
            {
                _busy = false;
                LayUnderCover();
                if (_overPaper) _hoverScale = _card.DOScale(_hoverLift, 0.12f).SetEase(Ease.OutQuad).SetUpdate(true);
            });
        }

        private void Animate(Vector2 position, Quaternion rotation, float scale, float dimAlpha)
        {
            _motion?.Kill();
            _motion = DOTween.Sequence().SetUpdate(true)
                .Join(_card.DOAnchorPos(position, _raiseDuration).SetEase(Ease.OutCubic))
                .Join(_card.DOLocalRotateQuaternion(rotation, _raiseDuration).SetEase(Ease.OutCubic))
                .Join(_card.DOScale(scale, _raiseDuration).SetEase(Ease.OutCubic))
                .Join(_dim.DOFade(dimAlpha, _raiseDuration * 0.8f));
        }

        private void CacheRest()
        {
            if (_restCached) return;
            _restCached = true;
            _restPosition = _card.anchoredPosition;
            _restRotation = _card.localRotation;
        }

        private void SetDim(float alpha, bool blocks)
        {
            _dim.alpha = alpha;
            _dim.blocksRaycasts = blocks;
            _dim.interactable = blocks;
        }
    }
}
