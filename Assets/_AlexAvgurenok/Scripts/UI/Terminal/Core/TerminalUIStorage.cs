using Avgurenok.API;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    public class TerminalUIStorage : MonoBehaviour
    {
        public RectTransform History => _history;
        public PassiveScrollRect ScrollRect => _scrollRect;
        public RectTransform InputLine => _inputLine;
        public TMP_Text PromptLabel => _promptLabel;
        public TMP_InputField InputField => _inputField;
        public RectTransformWatcher HistoryWatcher => _historyWatcher;
        public GraphicRaycaster Raycaster => _raycaster;

        [Header("UI Objects")]
        [SerializeField, RequiredValue] private RectTransform _history;
        [SerializeField, RequiredValue] private PassiveScrollRect _scrollRect;
        [SerializeField, RequiredValue] private RectTransform _inputLine;
        [SerializeField, RequiredValue] private TMP_Text _promptLabel;
        [SerializeField, RequiredValue] private TMP_InputField _inputField;

        [Header("Other UI Components")]
        [SerializeField, RequiredValue] private RectTransformWatcher _historyWatcher;
        [SerializeField, RequiredValue] private GraphicRaycaster _raycaster;
    }
}