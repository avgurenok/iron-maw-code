using Avgurenok.API;
using System;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>The pause root sheet: back to the game, settings, leave the crew (plus the voice block under it).</summary>
    public class PauseMenuUIPanel : UIPanel
    {
        [SerializeField, RequiredValue] private Button _resumeButton;
        [SerializeField, RequiredValue] private Button _settingsButton;
        [SerializeField, RequiredValue] private Button _leaveButton;

        public event Action OnResumeClicked;
        public event Action OnSettingsClicked;
        public event Action OnLeaveClicked;

        protected override void OnInitialize()
        {
            _resumeButton.onClick.AddListener(() => OnResumeClicked?.Invoke());
            _settingsButton.onClick.AddListener(() => OnSettingsClicked?.Invoke());
            _leaveButton.onClick.AddListener(() => OnLeaveClicked?.Invoke());
        }

        private void OnDestroy()
        {
            if (_resumeButton != null) _resumeButton.onClick.RemoveAllListeners();
            if (_settingsButton != null) _settingsButton.onClick.RemoveAllListeners();
            if (_leaveButton != null) _leaveButton.onClick.RemoveAllListeners();
        }
    }
}
