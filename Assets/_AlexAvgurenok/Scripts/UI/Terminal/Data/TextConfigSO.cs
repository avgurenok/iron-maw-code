using TMPro;
using UnityEngine;

namespace Avgurenok.API
{
    [CreateAssetMenu(fileName = "TextConfigSO", menuName = "Scriptable Objects/TextConfigSO")]
    public class TextConfigSO : ScriptableObject
    {
        [SerializeField, RequiredValue] private TMP_Text _linePrefab;
        [SerializeField, RequiredValue] private TMP_Text _indentPrefab;
        [SerializeField] private Color _defaultColor = new Color(0.3f, 1f, 0.3f);
        [SerializeField] private Color _errorColor = new Color(0.3f, 1f, 0.3f);

        public TextConfig GetCopy()
        {
            return new TextConfig
            (
                _linePrefab,
                _indentPrefab,
                _defaultColor,
                _errorColor
            );
        }
    }
}