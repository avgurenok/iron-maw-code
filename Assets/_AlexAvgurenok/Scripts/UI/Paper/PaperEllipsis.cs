using TMPro;
using UnityEngine;
using Avgurenok.Gameplay;

namespace Avgurenok.UI
{
    /// <summary>"PLEASE WAIT" with dots that keep coming, so a slow connect never looks frozen.</summary>
    [RequireComponent(typeof(TMP_Text))]
    public class PaperEllipsis : MonoBehaviour
    {
        [SerializeField] private string _text = "PLEASE WAIT";
        [SerializeField] private float _step = 0.4f;

        private TMP_Text _label;
        private float _started;

        private void Awake() => _label = GetComponent<TMP_Text>();

        private void OnEnable() => _started = Time.unscaledTime;

        private void Update()
        {
            int dots = (int)((Time.unscaledTime - _started) / _step) % 4;
            // Padded so the centred line does not jump as the dots grow.
            _label.text = Loc.T(_text) + new string('.', dots) + new string(' ', 3 - dots);
        }
    }
}
