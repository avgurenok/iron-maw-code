using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using Unity.Services.Core;
using UnityEngine;
using Avgurenok.Gameplay;

namespace Avgurenok.UI
{
    /// <summary>
    /// Account lines of the contributor card: sign-in and new-account forms, the sign-out question, and the
    /// slips that report each answer. Expected refusals go on a small slip that leads back to the form; anything
    /// unexpected closes every account slip and shows the shared error slip.
    /// </summary>
    public sealed class AccountFlow : IDisposable
    {
        private readonly MainMenuUIHost _host;
        private readonly MainMenuPanels _panels;
        private readonly IAccountService _account;
        private readonly CompositeDisposable _disposables = new();
        private AccountFormUIPanel _retryForm;
        private bool _disposed;

        public AccountFlow(MainMenuUIHost host, MainMenuPanels panels, IAccountService account)
        {
            _host = host ? host : throw new ArgumentNullException(nameof(host));
            _panels = panels ? panels : throw new ArgumentNullException(nameof(panels));
            _account = account ?? throw new ArgumentNullException(nameof(account));

            ContributorCardUI card = panels.ContributorCard;
            _disposables.AddSubscriptions(
                (() => card.OnSignInClicked += OpenSignIn, () => card.OnSignInClicked -= OpenSignIn),
                (() => card.OnSignUpClicked += OpenSignUp, () => card.OnSignUpClicked -= OpenSignUp),
                (() => card.OnSignOutClicked += AskSignOut, () => card.OnSignOutClicked -= AskSignOut),
                (() => panels.SignIn.OnSubmit += SubmitSignIn, () => panels.SignIn.OnSubmit -= SubmitSignIn),
                (() => panels.SignUp.OnSubmit += SubmitSignUp, () => panels.SignUp.OnSubmit -= SubmitSignUp),
                (() => panels.AccountRefusal.OnPanelClosed += ReturnToForm, () => panels.AccountRefusal.OnPanelClosed -= ReturnToForm),
                (() => account.OnBackgroundError += ShowBackgroundError, () => account.OnBackgroundError -= ShowBackgroundError));
        }

        public void Dispose()
        {
            _disposed = true;
            _disposables.Dispose();
        }

        // ─── Card lines ────────────────────────────────────────────────────────

        private void OpenSignIn() => OpenForm(_panels.SignIn);
        private void OpenSignUp() => OpenForm(_panels.SignUp);

        private void OpenForm(AccountFormUIPanel form)
        {
            if (_account.Mode != AccountMode.Local || _account.IsBusy) return;
            CollapseCard();
            _host.Menu.Open(form);
        }

        private void AskSignOut()
        {
            if (_account.Mode != AccountMode.Online || _account.IsBusy) return;
            CollapseCard();
            _host.Ask(Loc.F("SIGN OUT OF {0}?\n\nYOUR RECORD STAYS SAFE IN THE ACCOUNT. THIS DEVICE STARTS A NEW LOCAL RECORD, AND YOU WRITE A NAME AGAIN.", _account.Username),
                () => SignOutAsync().Forget(), confirmCooldown: false);
        }

        // ─── Requests ─────────────────────────────────────────────────────────

        private void SubmitSignIn(string username, string password) =>
            RunFormAsync(_panels.SignIn, () => _account.SignInAsync(username, password),
                () => Loc.F("WELCOME BACK. YOU ARE SIGNED IN AS {0}.\n\nYOUR RECORD IS LOADED FROM THE ACCOUNT.", _account.Username)).Forget();

        private void SubmitSignUp(string username, string password) =>
            RunFormAsync(_panels.SignUp, () => _account.SignUpAsync(username, password),
                () => Loc.F("ACCOUNT {0} IS CREATED, AND YOU ARE SIGNED IN.\n\nYOUR RECORD IS NOW KEPT IN THE ACCOUNT: SIGN IN ON ANY DEVICE TO GET IT BACK.", _account.Username)).Forget();

        private async UniTaskVoid RunFormAsync(AccountFormUIPanel form, Func<UniTask<AccountResult>> request, Func<string> successText)
        {
            form.SetBusy(true);
            AccountResult result;
            try
            {
                result = await request();
            }
            catch (Exception ex)
            {
                Fail(ex);
                return;
            }
            if (_disposed) return;

            if (result.IsSuccess)
            {
                CloseAccountSlips();
                ShowNotice(successText());
                return;
            }

            // A format slip-up is the player's typo: keep it on the form.
            if (result.Kind == AccountResultKind.InvalidFormat && form.IsShown)
            {
                form.SetBusy(false);
                form.ShowRefusal(Loc.T(result.Message));
                return;
            }

            form.SetBusy(false);
            _retryForm = form.IsShown ? form : null;
            _panels.AccountRefusal.SetMessageText(Loc.T(result.Message));
            _host.Menu.Open(_panels.AccountRefusal);
        }

        private async UniTaskVoid SignOutAsync()
        {
            _host.ShowStatusWaiting(Loc.T("SIGNING OUT"));
            try
            {
                await _account.SignOutAsync();
            }
            catch (Exception ex)
            {
                Fail(ex);
                return;
            }
            if (_disposed) return;
            _host.CloseWaiting();
            // The name slip is already up (the local name was cleared); this note sits on top of it.
            ShowNotice(Loc.T("YOU ARE SIGNED OUT. YOUR RECORD STAYS IN THE ACCOUNT.\n\nTHIS DEVICE NOW KEEPS A NEW LOCAL RECORD."));
        }

        // ─── Slips ────────────────────────────────────────────────────────────

        private void ReturnToForm()
        {
            AccountFormUIPanel form = _retryForm;
            _retryForm = null;
            if (form != null && form.IsShown) form.PrepareRetry(null);
        }

        private void ShowNotice(string text)
        {
            _panels.AccountNotice.SetMessageText(text);
            _host.Menu.Open(_panels.AccountNotice);
        }

        private void ShowBackgroundError(string text)
        {
            if (_disposed) return;
            _host.ShowError(text);
        }

        private void Fail(Exception ex)
        {
            if (ex is OperationCanceledException && _disposed) return;
            if (ex is TimeoutException || ex is RequestFailedException)
                Debug.LogWarning($"[{nameof(AccountFlow)}] Account request failed: {ex}");
            else
                Debug.LogException(ex);
            if (_disposed) return;

            CloseAccountSlips();
            _host.CloseWaiting();
            _host.ShowError(Describe(ex));
        }

        private void CloseAccountSlips()
        {
            _retryForm = null;
            _host.Menu.Close(_panels.AccountRefusal);
            _host.Menu.Close(_panels.SignIn);
            _host.Menu.Close(_panels.SignUp);
        }

        private void CollapseCard()
        {
            if (_panels.ContributorCard.TryGetComponent(out PaperCardInspector inspector)) inspector.TryCollapse();
        }

        private static string Describe(Exception ex) => ex switch
        {
            TimeoutException => Loc.T("THE ACCOUNT SERVICE DID NOT ANSWER IN TIME. CHECK THE CONNECTION AND TRY AGAIN."),
            RequestFailedException r when r.ErrorCode == CommonErrorCodes.TransportError
                                          || r.ErrorCode == CommonErrorCodes.ServiceUnavailable
                                          || r.ErrorCode == CommonErrorCodes.Timeout
                => Loc.T("NO CONNECTION TO THE ACCOUNT SERVICE. CHECK THE CONNECTION AND TRY AGAIN."),
            RequestFailedException r => Loc.F("THE ACCOUNT SERVICE REFUSED THE REQUEST (CODE {0}). TRY AGAIN LATER.", r.ErrorCode),
            InvalidOperationException => Loc.T(ex.Message.ToUpperInvariant()),
            _ => Loc.T("THE ACCOUNT REQUEST FAILED. TRY AGAIN LATER."),
        };
    }
}
