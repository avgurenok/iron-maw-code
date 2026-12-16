using UnityEngine;

namespace Avgurenok.API
{
    // 📄 Editable/localizable source for the HelloScreen warning text.
    [CreateAssetMenu(fileName = "HelloScreenText", menuName = "Ironway/HelloScreen Text")]
    public class HelloScreenTextSO : ScriptableObject
    {
        [SerializeField, TextArea(10, 40)] private string _body;

        [Tooltip("Seconds the screen stays visible before it starts fading, if not skipped.")]
        [SerializeField] private float _minimumDisplaySeconds = 8f;
        [SerializeField] private bool _autoSkipForDebug = false;

        public string Body => _body;
        public float MinimumDisplaySeconds => _autoSkipForDebug ? 0f : _minimumDisplaySeconds;
    }
}