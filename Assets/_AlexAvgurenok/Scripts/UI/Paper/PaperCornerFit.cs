using UnityEngine;

namespace Avgurenok.UI
{
    /// <summary>
    /// Keeps a corner piece (the contributor card) beside the centered sheet instead of on top of it: it
    /// shrinks as the window narrows, and when there is no room left beside the sheet (square or tall
    /// window) it moves to the top-right corner, smaller, where it covers the least. It never disappears.
    /// </summary>
    public class PaperCornerFit : MonoBehaviour
    {
        [Tooltip("Width of the centered sheet the piece must stay clear of, margins included.")]
        [SerializeField, Min(0f)] private float _centerWidth = 712f;
        [Tooltip("Below this scale beside the sheet, the piece moves to the top-right corner instead.")]
        [SerializeField, Range(0.1f, 1f)] private float _minScale = 0.6f;
        [Tooltip("Gap to the screen edges in the top-right corner.")]
        [SerializeField, Min(0f)] private float _cornerMargin = 16f;
        [Tooltip("Largest share of the screen width the piece may take in the corner.")]
        [SerializeField, Range(0.1f, 1f)] private float _cornerMaxWidth = 0.4f;

        [Tooltip("Right-anchored piece: measures room from the right edge and shrinks in place instead of jumping to the top-right.")]
        [SerializeField] private bool _rightSide;

        private RectTransform _rect;
        private RectTransform _parent;
        private Vector2 _homeAnchor;
        private Vector2 _homePivot;
        private Vector2 _homePosition;
        private Vector2 _fittedFor;
        private Vector2 _shift;

        /// <summary>
        /// Runtime offset on top of the fitted position (a sheet sliding the piece off screen). Kept through every
        /// re-fit (enable, screen resize), so the piece cannot snap back while it is meant to be away.
        /// </summary>
        public Vector2 Shift
        {
            get => _shift;
            set
            {
                if (_shift == value) return;
                _shift = value;
                if (_rect != null) Fit();
            }
        }

        private void Awake()
        {
            _rect = (RectTransform)transform;
            _parent = _rect.parent as RectTransform;
            _homeAnchor = _rect.anchorMin;
            _homePivot = _rect.pivot;
            _homePosition = _rect.anchoredPosition;
        }

        private void OnEnable() => Fit();

        private void LateUpdate()
        {
            if (_parent != null && _parent.rect.size != _fittedFor) Fit();
        }

        private void Fit()
        {
            if (_parent == null) return;
            _fittedFor = _parent.rect.size;
            Vector2 size = _rect.rect.size;
            if (size.x <= 0f || size.y <= 0f) return;

            // Left-anchored home: room from the piece's left edge to the sheet's left edge.
            float room = (_fittedFor.x - _centerWidth) * 0.5f - (_rightSide ? -_homePosition.x : _homePosition.x);
            float besideScale = Mathf.Min(1f, room / size.x);
            if (_rightSide)
            {
                // Small and in its own corner, never over the sheet's text.
                Place(_homeAnchor, _homePivot, _homePosition, Mathf.Clamp(besideScale, 0.35f, 1f));
                return;
            }
            if (besideScale >= _minScale)
            {
                Place(_homeAnchor, _homePivot, _homePosition, besideScale);
                return;
            }

            float cornerScale = Mathf.Min(1f, _fittedFor.x * _cornerMaxWidth / size.x);
            Place(Vector2.one, Vector2.one, new Vector2(-_cornerMargin, -_cornerMargin), cornerScale);
        }

        private void Place(Vector2 anchor, Vector2 pivot, Vector2 position, float scale)
        {
            _rect.anchorMin = _rect.anchorMax = anchor;
            _rect.pivot = pivot;
            _rect.anchoredPosition = position + _shift;
            _rect.localScale = Vector3.one * scale;
        }
    }
}
