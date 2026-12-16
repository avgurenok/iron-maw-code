using TMPro;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Translates a static TMP label: <see cref="_key"/> holds the English text, re-applied on language change.
    /// Builders add it to every printed line. Text that code rewrites at runtime is left alone.
    /// </summary>
    [RequireComponent(typeof(TMP_Text))]
    [DisallowMultipleComponent]
    public class LocText : MonoBehaviour
    {
        [SerializeField] private string _key;
        [Tooltip("Optional wrapper around the translated key, e.g. \"[ {0} ]\".")]
        [SerializeField] private string _format;
        [Tooltip("> 0: resize the parent (a bracket button) to text length x this + padding.")]
        [SerializeField] private float _fitCharWidth;
        [SerializeField] private float _fitPadding;

        private TMP_Text _text;
        private string _applied;

        public string Key => _key;

        /// <summary>Builder hook: records the English text as the key.</summary>
        public void SetKey(string english, string format = null)
        {
            _key = english;
            _format = format;
        }

        private void Awake() => _text = GetComponent<TMP_Text>();

        private void OnEnable()
        {
            Loc.Changed += Apply;
            Apply();
        }

        private void OnDisable() => Loc.Changed -= Apply;

        private void Apply()
        {
            if (string.IsNullOrEmpty(_key)) return;
            // Code took over this label (counters, names): not ours to translate.
            if (_text.text != Compose(_key) && _text.text != _applied) return;
            _applied = Compose(Loc.T(_key));
            _text.text = _applied;
            FitParent();
        }

        /// <summary>Builder hook: the parent is sized from the label, so it must follow the translation.</summary>
        public void SetFit(float charWidth, float padding)
        {
            _fitCharWidth = charWidth;
            _fitPadding = padding;
        }

        private void FitParent()
        {
            if (_fitCharWidth <= 0f || transform.parent is not RectTransform parent) return;
            float width = _applied.Length * _fitCharWidth + _fitPadding;
            parent.sizeDelta = new Vector2(width, parent.sizeDelta.y);
            if (parent.TryGetComponent(out UnityEngine.UI.LayoutElement layout)) layout.preferredWidth = layout.minWidth = width;
        }

        private string Compose(string inner) => string.IsNullOrEmpty(_format) ? inner : string.Format(_format, inner);
    }
}
