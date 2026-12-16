using Avgurenok.API;
using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// "Write your name" slip. MainMenuUIHost keeps it over the first sheet while the contributor has no
    /// name: it has no cancel line and Esc does nothing, so nobody enters a crew under a placeholder.
    /// </summary>
    public class NameEntryUIPanel : UIPanel
    {
        [SerializeField, RequiredValue] private TMP_InputField _nameInput;
        [SerializeField, RequiredValue] private Button _saveButton;
        [SerializeField, RequiredValue] private TMP_Text _noteText;

        private readonly Lazy<IPlayerInfoWriteService> _writer = new(() => ServiceLocator.Resolve<IPlayerInfoWriteService>());
        private readonly Lazy<IMenuSoundService> _sounds = new(() => ServiceLocator.Resolve<IMenuSoundService>());

        protected override void OnInitialize()
        {
            _nameInput.characterLimit = OperatorSignature.MaxLength;
            _nameInput.onSubmit.AddListener(Commit);
            _saveButton.onClick.AddListener(() => Commit(_nameInput.text));
        }

        private void OnDestroy()
        {
            if (_nameInput != null) _nameInput.onSubmit.RemoveAllListeners();
            if (_saveButton != null) _saveButton.onClick.RemoveAllListeners();
        }

        public override void HandleOpen()
        {
            base.HandleOpen();
            _nameInput.text = string.Empty;
            _noteText.text = NameRules.Hint;
            _noteText.color = PaperPalette.FadedInk;
            _nameInput.ActivateInputField();
            _nameInput.Select();
        }

        private void Commit(string raw)
        {
            if (!OperatorSignature.TryNormalize(raw, out string name, out SignatureRejection rejection))
            {
                _noteText.text = NameRules.Refusal(rejection);
                _noteText.color = PaperPalette.Stamp;
                _sounds.Value.Play(MenuSoundEvent.Error);
                _nameInput.ActivateInputField();
                return;
            }

            _writer.Value.SetNickname(name);
            RequestClose();
        }
    }
}
