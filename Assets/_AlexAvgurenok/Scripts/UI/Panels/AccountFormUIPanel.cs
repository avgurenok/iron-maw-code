using Avgurenok.API;
using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Avgurenok.Gameplay;

namespace Avgurenok.UI
{
    /// <summary>
    /// Account name + password slip (sign in, or a new account with a repeated password). Enter steps to the next
    /// field and sends from the last one; Tab is the menu's Cancel (Esc leaves fullscreen in browsers). Format mistakes are
    /// written on the slip itself; server answers come back as separate slips from AccountFlow.
    /// </summary>
    public class AccountFormUIPanel : UIPanel
    {
        [SerializeField, RequiredValue] private TMP_InputField _usernameInput;
        [SerializeField, RequiredValue] private TMP_InputField _passwordInput;
        [Tooltip("Optional: new-account form only.")]
        [SerializeField] private TMP_InputField _repeatInput;
        [SerializeField, RequiredValue] private TMP_Text _noteText;
        [SerializeField, RequiredValue] private Button _submitButton;
        [SerializeField, RequiredValue] private Button _cancelButton;
        [Tooltip("New account: the password must pass the full rule set before it is sent.")]
        [SerializeField] private bool _isSignUp;
        [SerializeField] private string _idleNote = "";

        private readonly Lazy<IMenuSoundService> _sounds = new(() => ServiceLocator.Resolve<IMenuSoundService>());

        /// <summary>(username, password) after the local format check passed.</summary>
        public event Action<string, string> OnSubmit;

        private bool _busy;

        protected override void OnInitialize()
        {
            _usernameInput.characterLimit = AccountCredentialRules.UsernameMax;
            _passwordInput.characterLimit = AccountCredentialRules.PasswordMax;
            SetUpPassword(_passwordInput);
            if (_repeatInput != null) SetUpPassword(_repeatInput);

            _usernameInput.onSubmit.AddListener(_ => Focus(_passwordInput));
            _passwordInput.onSubmit.AddListener(_ => { if (_repeatInput != null) Focus(_repeatInput); else Submit(); });
            if (_repeatInput != null) _repeatInput.onSubmit.AddListener(_ => Submit());
            _submitButton.onClick.AddListener(Submit);
            _cancelButton.onClick.AddListener(RequestClose);
        }

        private void OnDestroy()
        {
            if (_usernameInput != null) _usernameInput.onSubmit.RemoveAllListeners();
            if (_passwordInput != null) _passwordInput.onSubmit.RemoveAllListeners();
            if (_repeatInput != null) _repeatInput.onSubmit.RemoveAllListeners();
            if (_submitButton != null) _submitButton.onClick.RemoveAllListeners();
            if (_cancelButton != null) _cancelButton.onClick.RemoveAllListeners();
        }

        public override void HandleOpen()
        {
            base.HandleOpen();
            _usernameInput.text = string.Empty;
            ClearPasswords();
            SetBusy(false);
            ShowNote(_idleNote, error: false);
            Focus(_usernameInput);
        }

        public override void HandleClose()
        {
            base.HandleClose();
            ClearPasswords();
            SetBusy(false);
        }

        /// <summary>Request in flight: fields and the submit line are locked, CANCEL stays live.</summary>
        public void SetBusy(bool busy)
        {
            _busy = busy;
            _submitButton.interactable = !busy;
            _usernameInput.interactable = !busy;
            _passwordInput.interactable = !busy;
            if (_repeatInput != null) _repeatInput.interactable = !busy;
            if (busy) ShowNote(Loc.T("CHECKING THE REGISTER..."), error: false);
        }

        /// <summary>Back from a refusal slip: keep the name, retype the password.</summary>
        public void PrepareRetry(string note)
        {
            SetBusy(false);
            ClearPasswords();
            ShowNote(note ?? _idleNote, error: !string.IsNullOrEmpty(note));
            Focus(_passwordInput);
        }

        public void ShowRefusal(string text)
        {
            ShowNote(text, error: true);
            _sounds.Value.Play(MenuSoundEvent.Error);
        }

        private void Submit()
        {
            if (_busy) return;
            string username = _usernameInput.text?.Trim();
            string password = _passwordInput.text;

            string refusal;
            bool ok = AccountCredentialRules.TryValidateUsername(username, out refusal)
                      && (_isSignUp
                          ? AccountCredentialRules.TryValidateNewPassword(password, out refusal)
                          : AccountCredentialRules.TryValidatePasswordForSignIn(password, out refusal));
            if (ok && _repeatInput != null && _repeatInput.text != password)
            {
                ok = false;
                refusal = "THE TWO PASSWORDS DO NOT MATCH.";
            }

            if (!ok)
            {
                ShowRefusal(Loc.T(refusal)); // API rules text, translated here (numbers are part of the key)
                return;
            }
            OnSubmit?.Invoke(username, password);
        }

        private void ShowNote(string text, bool error)
        {
            _noteText.text = text ?? string.Empty;
            _noteText.color = error ? PaperPalette.Stamp : PaperPalette.FadedInk;
        }

        private void ClearPasswords()
        {
            _passwordInput.text = string.Empty;
            if (_repeatInput != null) _repeatInput.text = string.Empty;
        }

        private static void SetUpPassword(TMP_InputField field)
        {
            field.contentType = TMP_InputField.ContentType.Password;
            field.asteriskChar = '*';
            field.ForceLabelUpdate();
        }

        private static void Focus(TMP_InputField field)
        {
            field.ActivateInputField();
            field.Select();
        }
    }
}
