using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.UI
{
    /// <summary>
    /// A sheet being laid on the desk: every time it is shown it slides up a little, fades in and
    /// settles at its own slight tilt (the rest pose; PaperSway adds the slow idle motion on top).
    /// The sheet also shrinks to fit when the screen is smaller than it (short browser windows, 21:9).
    /// </summary>
    [RequireComponent(typeof(CanvasGroup))]
    public class PaperSheetView : MonoBehaviour
    {
        private const float EnterTilt = 2.8f;
        private const float EnterDrop = 70f;
        private const float Duration = 0.34f;
        // A hitch frame (rows spawning, glyphs baking) must not eat the entrance: time advances by at most this per frame.
        private const float MaxStep = 1f / 30f;

        [SerializeField] private float _restTilt = 0.4f;
        [Tooltip("Space kept free around the sheet when it has to shrink to fit the screen.")]
        [SerializeField, Min(0f)] private float _fitMargin = 16f;

        private RectTransform _rect;
        private RectTransform _parent;
        private CanvasGroup _group;
        private Vector2 _rest;
        private Vector2 _fittedFor;
        private UIPanel _panel;
        private float _side;
        private float _progress = 1f;
        private bool _cached;

        private void Cache()
        {
            if (_cached) return;
            _cached = true;
            _rect = (RectTransform)transform;
            _parent = _rect.parent as RectTransform;
            _group = GetComponent<CanvasGroup>();
            _rest = _rect.anchoredPosition;
        }

        // A sheet inside a panel enters when the panel is revealed, not when it is merely activated:
        // the lobby sheets are opened invisibly under the wait slip and shown later.
        private void OnEnable()
        {
            Cache();
            FitToParent();

            _panel = GetComponentInParent<UIPanel>(true);
            if (_panel == null || _panel.IsRevealed) Enter();
            else _panel.OnRevealed += Enter;
        }

        private void Enter()
        {
            _side = Random.value < 0.5f ? -1f : 1f;
            _progress = 0f;
            Apply();
        }

        private void Update()
        {
            if (_progress >= 1f) return;
            _progress = Mathf.Min(1f, _progress + Mathf.Min(Time.unscaledDeltaTime, MaxStep) / Duration);
            Apply();
        }

        private void Apply()
        {
            float eased = 1f - Mathf.Pow(1f - _progress, 3f);
            _rect.anchoredPosition = _rest + new Vector2(0f, -EnterDrop * (1f - eased));
            _rect.localRotation = Quaternion.Euler(0f, 0f, Mathf.Lerp(EnterTilt * _side, _restTilt, eased));
            _group.alpha = Mathf.Clamp01(_progress / 0.8f);
        }

        // The window can be resized at any time (browser, windowed mode).
        private void LateUpdate()
        {
            if (_parent != null && _parent.rect.size != _fittedFor) FitToParent();
        }

        private void FitToParent()
        {
            // Only sheets laid on a full-screen layer; a card in a fixed holder is sized by its holder.
            if (_parent == null || _parent.anchorMin != Vector2.zero || _parent.anchorMax != Vector2.one) return;
            Vector2 room = _parent.rect.size;
            _fittedFor = room;
            Vector2 size = _rect.rect.size;
            if (size.x <= 0f || size.y <= 0f || room.x <= 0f || room.y <= 0f) return;

            float scale = Mathf.Min(1f,
                (room.x - 2f * _fitMargin) / size.x,
                (room.y - 2f * _fitMargin) / size.y);
            _rect.localScale = Vector3.one * Mathf.Max(0.1f, scale);
        }

        private void OnDisable()
        {
            if (_panel != null) _panel.OnRevealed -= Enter;
            _progress = 1f;
            if (!_cached) return;
            _rect.anchoredPosition = _rest;
            _rect.localRotation = Quaternion.Euler(0f, 0f, _restTilt);
            _group.alpha = 1f;
        }
    }
}
