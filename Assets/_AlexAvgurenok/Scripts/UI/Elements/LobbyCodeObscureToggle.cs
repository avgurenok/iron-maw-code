using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Avgurenok.UI
{
    /// <summary>
    /// Shows text as █████ blocks by default. Click and release to reveal the real
    /// text, click again to obscure it back. Self-contained: detects external
    /// text changes (e.g. lobby code regenerated) every frame and re-obscures
    /// automatically without any code elsewhere needing to know this exists.
    /// </summary>
    [RequireComponent(typeof(TMP_Text))]
    public class LobbyCodeObscureToggle : MonoBehaviour, IPointerClickHandler
    {
        private const char ObscureChar = '█';

        private TMP_Text _text;
        private string _realText;
        private string _lastAppliedText;
        private bool _isRevealed;

        private void Awake()
        {
            _text = GetComponent<TMP_Text>();
            _realText = _text.text;
            Obscure();
        }

        private void Update()
        {
            // 🔄 External code (lobby system) may overwrite _text.text directly at any
            // time. If the currently displayed string doesn't match what we last set
            // ourselves, someone else changed it underneath us — treat it as the new real text.
            if (_text.text == _lastAppliedText) return;

            _realText = _text.text;
            _isRevealed = false;
            Obscure();
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            _isRevealed = !_isRevealed;

            if (_isRevealed)
                Reveal();
            else
                Obscure();
        }

        private void Reveal() => ApplyText(_realText);

        private void Obscure() => ApplyText(new string(ObscureChar, _realText.Length));

        private void ApplyText(string value)
        {
            _text.text = value;
            _lastAppliedText = value;
        }
    }
}