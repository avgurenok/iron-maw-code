using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.UI
{
    /// <summary>Every sheet of the pause menu, wired by the paper menu builder.</summary>
    public class PauseMenuPanels : MonoBehaviour
    {
        [SerializeField, RequiredValue] private PauseMenuUIPanel _rootPanel;
        [SerializeField, RequiredValue] private SettingsUIPanel _settingsPanel;
        [SerializeField, RequiredValue] private SettingsHost _settingsHost;
        [SerializeField, RequiredValue] private ConfirmationUIPanel _leaveConfirmPanel;
        [SerializeField, RequiredValue] private ConfirmationUIPanel _displayConfirmPanel;
        [SerializeField, RequiredValue] private MessageUIPanel _forcedEndPanel;

        public PauseMenuUIPanel Root => _rootPanel;
        public SettingsUIPanel Settings => _settingsPanel;
        public SettingsHost SettingsHost => _settingsHost;
        public ConfirmationUIPanel LeaveConfirm => _leaveConfirmPanel;
        public ConfirmationUIPanel DisplayConfirm => _displayConfirmPanel;
        public MessageUIPanel ForcedEnd => _forcedEndPanel;

        public UIPanel[] AllUIPanels => new UIPanel[]
        {
            _rootPanel, _settingsPanel, _leaveConfirmPanel, _displayConfirmPanel, _forcedEndPanel,
        };
    }
}
