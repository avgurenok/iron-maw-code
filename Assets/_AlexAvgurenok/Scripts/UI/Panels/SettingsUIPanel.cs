using Avgurenok.API;
using System;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>The settings form's two lines. Values and apply logic live in SettingsHost; PaperMenu binds the two.</summary>
    public class SettingsUIPanel : UIPanel
    {
        [SerializeField, RequiredValue] private Button _cancelButton;
        [SerializeField, RequiredValue] private Button _applyAndExitButton;
        [Tooltip("Main menu only: the pause menu's settings have no such line.")]
        [SerializeField, FormerlySerializedAs("_resetStatsButton")] private Button _resetProgressButton;
        [Tooltip("Main menu only: deletes the player everywhere (server and this device).")]
        [SerializeField] private Button _deleteAccountButton;

        public event Action OnApplyAndExitClicked;
        public event Action OnResetProgressClicked;
        public event Action OnDeleteAccountClicked;

        protected override void OnInitialize()
        {
            _cancelButton.onClick.AddListener(RequestClose);
            _applyAndExitButton.onClick.AddListener(() => OnApplyAndExitClicked?.Invoke());
            if (_resetProgressButton != null) _resetProgressButton.onClick.AddListener(() => OnResetProgressClicked?.Invoke());
            if (_deleteAccountButton != null) _deleteAccountButton.onClick.AddListener(() => OnDeleteAccountClicked?.Invoke());
        }

        private void OnDestroy()
        {
            if (_cancelButton != null) _cancelButton.onClick.RemoveAllListeners();
            if (_applyAndExitButton != null) _applyAndExitButton.onClick.RemoveAllListeners();
            if (_resetProgressButton != null) _resetProgressButton.onClick.RemoveAllListeners();
            if (_deleteAccountButton != null) _deleteAccountButton.onClick.RemoveAllListeners();
        }
    }
}
