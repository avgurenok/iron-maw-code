using Avgurenok.API;
using Avgurenok.Gameplay;
using System;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>The first sheet: quick dispatch, open/find a crew, settings, quit. Never closed while in the main menu.</summary>
    public class MainMenuUIPanel : UIPanel
    {
        [SerializeField, RequiredValue] private Button _quickDispatchButton;
        [SerializeField, RequiredValue] private Button _newCrewButton;
        [SerializeField, RequiredValue] private Button _newPasswordCrewButton;
        [SerializeField, RequiredValue] private Button _findCrewButton;
        [SerializeField, RequiredValue] private Button _settingsButton;
        [SerializeField, RequiredValue] private Button _quitButton;

        [SerializeField] private TMPro.TMP_Text _buildLabel;
        [Tooltip("\"A GAME BY {0}\" line under the title; {0} = Application.companyName in uppercase.")]
        [SerializeField] private TMPro.TMP_Text _bylineLabel;

        public event Action OnQuickDispatchClicked;
        public event Action OnNewCrewClicked;
        public event Action OnNewPasswordCrewClicked;
        public event Action OnFindCrewClicked;
        public event Action OnSettingsClicked;

        protected override void OnInitialize()
        {
            if (_buildLabel != null) _buildLabel.text = Application.version.ToUpperInvariant();
            if (_bylineLabel != null)
            {
                ApplyByline();
                Loc.Changed += ApplyByline;
            }
            _quickDispatchButton.onClick.AddListener(() => OnQuickDispatchClicked?.Invoke());
            _newCrewButton.onClick.AddListener(() => OnNewCrewClicked?.Invoke());
            _newPasswordCrewButton.onClick.AddListener(() => OnNewPasswordCrewClicked?.Invoke());
            _findCrewButton.onClick.AddListener(() => OnFindCrewClicked?.Invoke());
            _settingsButton.onClick.AddListener(() => OnSettingsClicked?.Invoke());
            _quitButton.onClick.AddListener(Quit); // hidden in the web player by HideInBrowser
        }

        private static void Quit()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        private void ApplyByline() =>
            _bylineLabel.text = Loc.F("A GAME BY {0}", Application.companyName.ToUpperInvariant());

        private void OnDestroy()
        {
            Loc.Changed -= ApplyByline;
            if (_quickDispatchButton != null) _quickDispatchButton.onClick.RemoveAllListeners();
            if (_newCrewButton != null) _newCrewButton.onClick.RemoveAllListeners();
            if (_newPasswordCrewButton != null) _newPasswordCrewButton.onClick.RemoveAllListeners();
            if (_findCrewButton != null) _findCrewButton.onClick.RemoveAllListeners();
            if (_settingsButton != null) _settingsButton.onClick.RemoveAllListeners();
            if (_quitButton != null) _quitButton.onClick.RemoveAllListeners();
        }
    }
}
