using UnityEngine;

namespace Avgurenok.API
{
    [CreateAssetMenu(fileName = "TypingConfigSO", menuName = "Scriptable Objects/TypingConfigSO")]
    public class TypingConfigSO : ScriptableObject
    {
        [SerializeField] private float _minCharDelaySeconds = 0.014f;
        [SerializeField] private float _maxCharDelaySeconds = 0.031f;
        [SerializeField] private char _endTypedSymbol = '▌';

        public TypingConfig GetCopy()
        {
            return new TypingConfig
            (
                _minCharDelaySeconds,
                _maxCharDelaySeconds,
                _endTypedSymbol
            );
        }
    }
}