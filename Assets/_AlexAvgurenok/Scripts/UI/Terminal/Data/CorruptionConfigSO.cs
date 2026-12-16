using UnityEngine;

namespace Avgurenok.API
{
    [CreateAssetMenu(fileName = "CorruptionConfigSO", menuName = "Scriptable Objects/CorruptionConfigSO")]
    public class CorruptionConfigSO : ScriptableObject
    {
        [TextArea(2, 5)]
        [SerializeField] private string _corruptedCharsStringWithoutSpaces = "Ŧƒλ⌐▒▓█░▒▓█░▌▌■▬▀▄▲▼◄►◘�����╬╠╦╩╬═║╔╚╗╝╞╡╪╫╪╬╧╨╫╬╙╘Λ";
        [SerializeField] private float _corruptedCharChance = 0.007f;

        [SerializeField] private bool _corruptionFixingEnabled = true;
        [SerializeField] private float _minWaitingTimeToFixGlitch = 0.7f;
        [SerializeField] private float _maxWaitingTimeToFixGlitch = 1.2f;

        public CorruptionConfig GetCopy()
        {
            return new CorruptionConfig
            (
                _corruptedCharChance,
                _corruptedCharsStringWithoutSpaces,
                _corruptionFixingEnabled,
                _minWaitingTimeToFixGlitch,
                _maxWaitingTimeToFixGlitch
            );
        }
    }
}