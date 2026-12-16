using Avgurenok.API;
using System;
using TMPro;
using UnityEngine;

namespace Avgurenok.UI
{
    /// <summary>"PLEASE WAIT" slip over a create/join/refresh; beeps when the wait ends. Quick Dispatch writes its steps on it.</summary>
    public class LobbyLoadingUIPanel : UIPanel
    {
        [Tooltip("Optional line under PLEASE WAIT that says what is being waited for. Empty = hidden.")]
        [SerializeField] private TMP_Text _statusText;

        private readonly Lazy<IMenuSoundService> _sounds = new(() => ServiceLocator.Resolve<IMenuSoundService>());

        public void SetStatus(string text)
        {
            if (_statusText == null) return;
            _statusText.text = text ?? string.Empty;
            _statusText.gameObject.SetActive(!string.IsNullOrEmpty(text));
        }

        protected override void OnInitialize() => SetStatus(null);

        public override void HandleClose()
        {
            base.HandleClose();
            SetStatus(null);
            _sounds.Value.Play(MenuSoundEvent.WaitEnded);
        }
    }
}
