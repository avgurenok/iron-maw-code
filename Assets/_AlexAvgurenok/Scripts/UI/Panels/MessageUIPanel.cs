using Avgurenok.API;
using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>Notice slip: text and an OK line. Without a button it is a notice the player can't dismiss.</summary>
    public class MessageUIPanel : UIPanel
    {
        [SerializeField, RequiredValue] private TMP_Text _messageText;
        [Tooltip("Optional. Empty = the notice can't be dismissed (forced session end).")]
        [SerializeField] private Button _closeButton;
        [Tooltip("Random error beep when the slip opens.")]
        [SerializeField] private bool _errorBeep;

        private readonly Lazy<IMenuSoundService> _sounds = new(() => ServiceLocator.Resolve<IMenuSoundService>());

        protected override void OnInitialize()
        {
            if (_closeButton != null) _closeButton.onClick.AddListener(RequestClose);
            OnPanelClosed += ClearText;
        }

        public override void HandleOpen()
        {
            base.HandleOpen();
            if (_errorBeep) _sounds.Value.Play(MenuSoundEvent.Error);
        }

        public void SetMessageText(string text) => _messageText.text = text;

        private void ClearText() => _messageText.text = string.Empty;

        private void OnDestroy()
        {
            if (_closeButton != null) _closeButton.onClick.RemoveAllListeners();
        }
    }
}
