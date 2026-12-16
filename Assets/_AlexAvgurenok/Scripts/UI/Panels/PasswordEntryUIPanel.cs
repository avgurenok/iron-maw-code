using Avgurenok.API;
using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>One-field slip (password or join code). The field clears and takes focus whenever it opens.</summary>
    public class PasswordEntryUIPanel : UIPanel
    {
        private const float ConfirmCooldownSeconds = 2f;

        [SerializeField, RequiredValue] private Button _confirmButton;
        [SerializeField, RequiredValue] private Button _cancelButton;
        [SerializeField, RequiredValue] private TMP_InputField _passwordInputField;

        /// <summary>(entered text, target id set by SetTargetId, e.g. the lobby to join).</summary>
        public event Action<string, string> OnConfirmClicked;

        public string TargetId { get; private set; }

        private ButtonCooldown _cooldown;

        public void SetTargetId(string id) => TargetId = id;

        protected override void OnInitialize()
        {
            _cooldown = new ButtonCooldown(_confirmButton, ConfirmCooldownSeconds);
            _cancelButton.onClick.AddListener(RequestClose);
            _confirmButton.onClick.AddListener(Confirm);
            OnPanelOpened += ClearField;
            OnPanelClosed += ClearField;
            ClearField();
        }

        private void Confirm()
        {
            string text = _passwordInputField.text;
            if (string.IsNullOrEmpty(text)) return;
            OnConfirmClicked?.Invoke(text, TargetId);
            _cooldown.Trigger();
        }

        private void ClearField()
        {
            _passwordInputField.text = string.Empty;
            _passwordInputField.ActivateInputField();
            _passwordInputField.Select();
        }

        private void OnDestroy()
        {
            _cooldown?.Dispose();
            if (_confirmButton != null) _confirmButton.onClick.RemoveAllListeners();
            if (_cancelButton != null) _cancelButton.onClick.RemoveAllListeners();
        }
    }
}
