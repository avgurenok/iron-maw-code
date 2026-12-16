using UnityEngine;

namespace Avgurenok.API
{
    [CreateAssetMenu(fileName = "AppearanceConfigSO", menuName = "Scriptable Objects/AppearanceConfigSO")]
    public class UIConfigSO : ScriptableObject
    {
        [SerializeField] private string _prompt = "A:";
        [SerializeField] private float _clearingDelaySeconds = 0.23f;

        public UIConfig GetCopy()
        {
            return new UIConfig
            (
                _prompt,
                _clearingDelaySeconds
            );
        }
    }
}