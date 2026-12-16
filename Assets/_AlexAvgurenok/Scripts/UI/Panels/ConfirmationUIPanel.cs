using Avgurenok.API;
using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>Yes/no slip. Open it through PaperMenu.Ask; each answer fires once.</summary>
    public class ConfirmationUIPanel : UIPanel
    {
        private const float ConfirmCooldownSeconds = 2f;

        [SerializeField, RequiredValue] private TMP_Text _messageText;
        [SerializeField, RequiredValue] private Button _confirmButton;
        [SerializeField, RequiredValue] private Button _cancelButton;

        private Action _onConfirm;
        private Action _onCancel;
        private bool _confirmCooldown;
        private ButtonCooldown _cooldown;

        protected override void OnInitialize()
        {
            _cooldown = new ButtonCooldown(_confirmButton, ConfirmCooldownSeconds);
            _confirmButton.onClick.AddListener(Confirm);
            _cancelButton.onClick.AddListener(Cancel);
            OnPanelClosed += ClearAnswers;
        }

        /// <param name="message">Null keeps the text authored on the slip.</param>
        /// <param name="confirmCooldown">After a yes, grey the button for a moment (guards lobby requests).</param>
        public void Ask(string message, Action onConfirm, Action onCancel, bool confirmCooldown)
        {
            if (message != null) _messageText.text = message;
            _onConfirm = onConfirm;
            _onCancel = onCancel;
            _confirmCooldown = confirmCooldown;
        }

        /// <summary>Live text update (countdowns); the answers stay as they are.</summary>
        public void UpdateMessage(string message) => _messageText.text = message;

        /// <summary>The "no" answer; Esc on the slip ends up here.</summary>
        public void Cancel()
        {
            Action answer = _onCancel;
            ClearAnswers();
            answer?.Invoke();
        }

        private void Confirm()
        {
            Action answer = _onConfirm;
            bool cooldown = _confirmCooldown;
            ClearAnswers();
            answer?.Invoke();
            if (cooldown) _cooldown.Trigger();
        }

        private void ClearAnswers()
        {
            _onConfirm = null;
            _onCancel = null;
        }

        private void OnDestroy()
        {
            _cooldown?.Dispose();
            if (_confirmButton != null) _confirmButton.onClick.RemoveAllListeners();
            if (_cancelButton != null) _cancelButton.onClick.RemoveAllListeners();
        }
    }
}
