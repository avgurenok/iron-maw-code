using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Services.Authentication;
using Unity.Services.CloudSave;
using Unity.Services.CloudSave.Models;
using Unity.Services.Core;
using UnityEngine;
using UnityEngine.Scripting;
using Avgurenok.Gameplay;

namespace Avgurenok.Core
{
    /// <summary>
    /// Username/password accounts on top of the anonymous sign-in, plus the contributor record in Cloud Save.
    /// An account lives in its own auth profile (AnonAuthenticator.AccountProfile) so its session token resumes on
    /// the next launch; a failed attempt switches back to the anonymous profile and resumes that player.
    /// </summary>
    public sealed class AccountService : IAccountService, IInitializable, IDisposable
    {
        private const string RecordKey = "contributor";
        private const int RecordVersion = 1;
        private const int RequestTimeoutSeconds = 20;

        private readonly IAuthenticator _authenticator;
        private readonly bool _offline;
        private readonly AccountThrottle _throttle = new();
        private readonly Lazy<IPlayerLocalProfile> _profile = new(() => ServiceLocator.Resolve<IPlayerLocalProfile>());
        private readonly Lazy<IPlayerInfoWriteService> _profileWriter = new(() => ServiceLocator.Resolve<IPlayerInfoWriteService>());
        private readonly CancellationTokenSource _lifetime = new();

        private bool _applyingCloudRecord;
        private IUserDataResetService _dataReset;

        public bool IsInitialized { get; private set; }
        public bool IsBusy { get; private set; }
        public AccountMode Mode => _offline ? AccountMode.Unavailable
            : AccountSessionMemory.IsRemembered ? AccountMode.Online : AccountMode.Local;
        public string Username => Mode == AccountMode.Online ? AccountSessionMemory.Username : null;
        public TimeSpan LockoutRemaining => _throttle.Remaining;

        public event Action OnChanged;
        public event Action<string> OnBackgroundError;

        public AccountService(IAuthenticator authenticator, bool offline)
        {
            _authenticator = authenticator ?? throw new ArgumentNullException(nameof(authenticator));
            _offline = offline;
        }

        public void Initialize()
        {
            if (IsInitialized) return;
            IsInitialized = true;
            if (_offline) return;

            _profile.Value.OnNicknameResolved += HandleLocalNicknameChanged;
            _profile.Value.OnHairColorChanged += HandleLocalHairChanged;
            Loc.Chosen += HandleLocalLanguageChosen;
            if (ServiceLocator.TryResolve(out _dataReset)) _dataReset.OnLocalUserDataReset += HandleLocalDataReset;
            else Debug.LogError($"[{nameof(AccountService)}] IUserDataResetService is not registered: a data reset won't sign the account out.");

            if (AccountSessionMemory.IsRemembered) ResumeAtBootAsync(_lifetime.Token).Forget();
        }

        public void Dispose()
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
            Loc.Chosen -= HandleLocalLanguageChosen;
            if (_offline || !IsInitialized) return;
            if (ServiceLocator.TryResolve(out IPlayerLocalProfile profile))
            {
                profile.OnNicknameResolved -= HandleLocalNicknameChanged;
                profile.OnHairColorChanged -= HandleLocalHairChanged;
            }
            if (_dataReset != null) _dataReset.OnLocalUserDataReset -= HandleLocalDataReset;
        }

        // ─── Sign in / up / out ────────────────────────────────────────────────

        public UniTask<AccountResult> SignInAsync(string username, string password, CancellationToken ct = default)
        {
            username = username?.Trim();
            if (!AccountCredentialRules.TryValidateUsername(username, out string refusal)
                || !AccountCredentialRules.TryValidatePasswordForSignIn(password, out refusal))
                return UniTask.FromResult(new AccountResult(AccountResultKind.InvalidFormat, refusal));

            return RunCredentialFlowAsync(username, signUp: false,
                auth => auth.SignInWithUsernamePasswordAsync(username, password), ct);
        }

        public UniTask<AccountResult> SignUpAsync(string username, string password, CancellationToken ct = default)
        {
            username = username?.Trim();
            if (!AccountCredentialRules.TryValidateUsername(username, out string refusal)
                || !AccountCredentialRules.TryValidateNewPassword(password, out refusal))
                return UniTask.FromResult(new AccountResult(AccountResultKind.InvalidFormat, refusal));

            return RunCredentialFlowAsync(username, signUp: true,
                auth => auth.SignUpWithUsernamePasswordAsync(username, password), ct);
        }

        public async UniTask SignOutAsync(CancellationToken ct = default)
        {
            EnsureUsable();
            if (Mode != AccountMode.Online) return;
            BeginBusy();
            try
            {
                await _authenticator.EnsureServicesInitializedAsync(ct);
                var auth = AuthenticationService.Instance;

                // Last push of the account's statistics. A failure loses nothing: they stay in the account cache.
                try
                {
                    if (ServiceLocator.TryResolve(out IPlayerStatsAccountLink stats)) await stats.SyncAsync(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Debug.LogWarning($"[{nameof(AccountService)}] Statistics not synced before sign-out (kept in the account cache): {ex}");
                }

                // Forget the account's token: the next launch must not resume it.
                if (auth.Profile == AnonAuthenticator.AccountProfile) auth.SignOut(clearCredentials: true);
                AccountSessionMemory.Forget();
                AnonAuthenticator.SwitchProfile(AnonAuthenticator.AnonymousProfile);
                await auth.SignInAnonymouslyAsync();
                // A fresh local record: no name or statistics carried over from the account.
                _profileWriter.Value.RelieveOperator();
                if (ServiceLocator.TryResolve(out IPlayerStatsAccountLink leaving)) leaving.LeaveAccount();
                Debug.Log($"[{nameof(AccountService)}] Signed out; local record ({auth.PlayerId}).");
            }
            finally
            {
                EndBusy();
            }
        }

        // ─── Delete (GDPR erasure) ─────────────────────────────────────────────

        public async UniTask DeleteAccountAsync(CancellationToken ct = default)
        {
            EnsureUsable();
            if (_dataReset == null) throw new InvalidOperationException("IUserDataResetService is not registered: the local half can't be wiped.");
            BeginBusy();
            try
            {
                await _authenticator.EnsureServicesInitializedAsync(ct);
                var auth = AuthenticationService.Instance;
                bool online = Mode == AccountMode.Online;
                string deleted = auth.PlayerId;

                // 1. The signed-in player: the account when online, else this device's anonymous player. Throws = nothing
                //    deleted yet (or only its Cloud Save data): the local record stays and the player can retry.
                await ErasePlayerAsync(auth, ct);
                if (online) AccountSessionMemory.Forget(); // the account is gone: never resume it, even after a crash here

                // 2. Online: the device's anonymous player behind the account goes too. Best effort: it holds no data.
                if (online)
                {
                    try
                    {
                        AnonAuthenticator.SwitchProfile(AnonAuthenticator.AnonymousProfile);
                        if (auth.SessionTokenExists)
                        {
                            await auth.SignInAnonymouslyAsync();
                            await ErasePlayerAsync(auth, ct);
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Debug.LogWarning($"[{nameof(AccountService)}] Account deleted, but this device's anonymous player was not: {ex}");
                    }
                }

                // 3. This device: every local key (name, statistics cache, settings, session tokens) as on a fresh install.
                _dataReset.ResetLocalData();

                // 4. A brand-new anonymous player, so the menu (crews, Relay) keeps working; the name slip asks again.
                AnonAuthenticator.SwitchProfile(AnonAuthenticator.AnonymousProfile);
                if (!auth.IsSignedIn)
                {
                    auth.ClearSessionToken();
                    await auth.SignInAnonymouslyAsync();
                }
                Debug.Log($"[{nameof(AccountService)}] Player {deleted} deleted ({(online ? "account" : "local")}); new anonymous player {auth.PlayerId}.");
            }
            finally
            {
                EndBusy();
            }
        }

        /// <summary>Deletes the signed-in player's Cloud Save data, then the player itself (the SDK signs out after).</summary>
        private static async UniTask ErasePlayerAsync(IAuthenticationService auth, CancellationToken ct)
        {
            await CloudSaveService.Instance.Data.Player.DeleteAllAsync(new Unity.Services.CloudSave.Models.Data.Player.DeleteAllOptions())
                .AsUniTask().Timeout(TimeSpan.FromSeconds(RequestTimeoutSeconds));
            ct.ThrowIfCancellationRequested();
            // No outer timeout on auth calls (see RunCredentialFlowAsync): the SDK ends the request itself.
            await auth.DeleteAccountAsync();
        }

        private async UniTask<AccountResult> RunCredentialFlowAsync(string username, bool signUp,
            Func<IAuthenticationService, System.Threading.Tasks.Task> request, CancellationToken ct)
        {
            EnsureUsable();
            if (Mode == AccountMode.Online) throw new InvalidOperationException("Already signed in to an account.");
            TimeSpan wait = _throttle.Remaining;
            if (wait > TimeSpan.Zero) return Locked(wait);

            BeginBusy();
            try
            {
                await _authenticator.EnsureServicesInitializedAsync(ct);
                var auth = AuthenticationService.Instance;
                AnonAuthenticator.SwitchProfile(AnonAuthenticator.AccountProfile);
                auth.ClearSessionToken(); // a leftover token from an older account must not answer for this one

                // No outer timeout on auth calls: an abandoned call keeps the SDK in SigningIn and blocks the
                // switch back. The SDK ends every request itself (its own timeout and retries).
                try
                {
                    await request(auth);
                }
                catch (RequestFailedException ex)
                {
                    await RestoreLocalAsync();
                    if (ex.Message != null && ex.Message.Contains("provider is not available", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Accounts are switched off on the server for now. Try again later.", ex);
                    AccountResult? expected = Classify(ex, signUp);
                    if (expected == null) throw;
                    Debug.Log($"[{nameof(AccountService)}] {(signUp ? "Sign-up" : "Sign-in")} refused: {expected.Value.Kind} ({ex.ErrorCode} {ex.Message})");
                    return expected.Value;
                }
                catch
                {
                    await RestoreLocalAsync();
                    throw;
                }

                _throttle.Reset();
                AccountSessionMemory.Remember(auth.PlayerInfo?.Username ?? username);
                Debug.Log($"[{nameof(AccountService)}] {(signUp ? "Signed up" : "Signed in")} as {Username} ({auth.PlayerId}).");
                RaiseChanged();

                // The account is in; a record sync failure is reported but does not undo it.
                bool syncFailed = false;
                try
                {
                    if (signUp) await SaveRecordAsync(ct);
                    else await PullRecordAsync(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    syncFailed = true;
                    Debug.LogWarning($"[{nameof(AccountService)}] Signed in, but the record sync failed: {ex}");
                }

                // The unsynced local statistics move into the account (and merge with the cloud) even if the name sync failed.
                try
                {
                    if (ServiceLocator.TryResolve(out IPlayerStatsAccountLink stats)) await stats.EnterAccountAsync(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    syncFailed = true;
                    Debug.LogWarning($"[{nameof(AccountService)}] Signed in, but the statistics sync failed: {ex}");
                }

                if (syncFailed)
                    OnBackgroundError?.Invoke(Loc.T("YOU ARE SIGNED IN, BUT YOUR RECORD COULD NOT BE SYNCED. CHECK THE CONNECTION."));
                return AccountResult.Ok;
            }
            finally
            {
                EndBusy();
            }
        }

        private AccountResult? Classify(RequestFailedException ex, bool signUp)
        {
            int code = ex.ErrorCode;
            if (code == CommonErrorCodes.TooManyRequests)
            {
                _throttle.RegisterServerLimit();
                return Locked(_throttle.Remaining);
            }
            if (code == AuthenticationErrorCodes.BannedUser)
                return new AccountResult(AccountResultKind.WrongCredentials, Loc.T("THIS ACCOUNT IS SUSPENDED."));

            if (signUp)
            {
                if (code == AuthenticationErrorCodes.AccountAlreadyLinked || code == CommonErrorCodes.Conflict)
                    return new AccountResult(AccountResultKind.UsernameTaken, Loc.T("THIS ACCOUNT NAME IS ALREADY TAKEN. CHOOSE ANOTHER."));
                if (code == AuthenticationErrorCodes.InvalidParameters || code == CommonErrorCodes.InvalidRequest)
                    return new AccountResult(AccountResultKind.InvalidFormat, Loc.T("THE REGISTER REFUSED THIS NAME OR PASSWORD. TRY ANOTHER."));
                return null;
            }

            // The server's WRONG_USERNAME_PASSWORD title has no SDK code (Unknown); its detail names it.
            bool wrong = (code == CommonErrorCodes.Unknown && ex.Message != null
                          && ex.Message.Contains("username or password", StringComparison.OrdinalIgnoreCase))
                         || code == AuthenticationErrorCodes.InvalidParameters
                         || code == CommonErrorCodes.InvalidRequest
                         || code == CommonErrorCodes.InvalidToken
                         || code == CommonErrorCodes.Forbidden
                         || code == CommonErrorCodes.NotFound;
            if (!wrong) return null;

            _throttle.RegisterFailure();
            TimeSpan wait = _throttle.Remaining;
            if (wait > TimeSpan.Zero) return Locked(wait, true);
            int left = _throttle.TriesBeforeLock;
            return new AccountResult(AccountResultKind.WrongCredentials,
                left == 1 ? Loc.F("THE NAME OR PASSWORD IS WRONG. {0} MORE TRY BEFORE A PAUSE.", left)
                    : Loc.F("THE NAME OR PASSWORD IS WRONG. {0} MORE TRIES BEFORE A PAUSE.", left));
        }

        private static AccountResult Locked(TimeSpan wait, bool wrongCredentials = false) =>
            new(AccountResultKind.TooManyAttempts, wrongCredentials
                ? Loc.F("THE NAME OR PASSWORD IS WRONG. TOO MANY TRIES. WAIT {0} AND TRY AGAIN.", FormatWait(wait))
                : Loc.F("TOO MANY TRIES. WAIT {0} AND TRY AGAIN.", FormatWait(wait)));

        public static string FormatWait(TimeSpan wait)
        {
            int seconds = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));
            return seconds < 60 ? Loc.F("{0} SEC", seconds) : Loc.F("{0}:{1} MIN", seconds / 60, (seconds % 60).ToString("00"));
        }

        /// <summary>Back to the anonymous profile after a refused attempt; resumes that player's cached session.</summary>
        private async UniTask RestoreLocalAsync()
        {
            try
            {
                var auth = AuthenticationService.Instance;
                // A request that failed through a timeout may still be finishing inside the SDK.
                await UniTask.WaitWhile(() => auth.State == AuthenticationState.SigningIn)
                    .Timeout(TimeSpan.FromSeconds(RequestTimeoutSeconds));
                AnonAuthenticator.SwitchProfile(AnonAuthenticator.AnonymousProfile);
                if (!auth.IsSignedIn) await auth.SignInAnonymouslyAsync();
            }
            catch (Exception ex)
            {
                // The anonymous sign-in is retried lazily by the next Lobby/Relay call; the refusal is what the player needs now.
                Debug.LogWarning($"[{nameof(AccountService)}] Could not resume the local record after a refused attempt: {ex}");
            }
        }

        // ─── Contributor record (Cloud Save) ───────────────────────────────────

        /// <summary>Cloud Save JSON. Append fields only; Newtonsoft reads missing ones as defaults.</summary>
        [Preserve]
        private sealed class ContributorRecord
        {
            [Preserve] public int version;
            [Preserve] public string nickname;
            // -1 = never saved (older records): the pull then keeps the local color and pushes it.
            [Preserve] public int hairColor = -1;
            // -1 = never chosen: the pull then keeps the local language (and pushes it if one was chosen).
            [Preserve] public int language = -1;
            [Preserve] public ContributorRecord() { }
        }

        private async UniTask SaveRecordAsync(CancellationToken ct)
        {
            IPlayerLocalProfile profile = _profile.Value;
            if (!profile.HasSignature) return;
            var record = new ContributorRecord { version = RecordVersion, nickname = profile.Nickname, hairColor = profile.HairColor,
                language = Loc.HasChosen ? (int)Loc.Current : -1 };
            var data = new Dictionary<string, object> { { RecordKey, record } };
            await CloudSaveService.Instance.Data.Player.SaveAsync(data).AsUniTask().Timeout(TimeSpan.FromSeconds(RequestTimeoutSeconds));
            ct.ThrowIfCancellationRequested();
        }

        /// <summary>Cloud wins when it has a name; an empty cloud record takes the local one.</summary>
        private async UniTask PullRecordAsync(CancellationToken ct)
        {
            var keys = new HashSet<string> { RecordKey };
            Dictionary<string, Item> items = await CloudSaveService.Instance.Data.Player.LoadAsync(keys).AsUniTask().Timeout(TimeSpan.FromSeconds(RequestTimeoutSeconds));
            ct.ThrowIfCancellationRequested();

            ContributorRecord record = items != null && items.TryGetValue(RecordKey, out Item item)
                ? item.Value.GetAs<ContributorRecord>()
                : null;

            bool cloudHasHair = record != null && record.hairColor >= 0 && record.hairColor < HairPalette.Count;
            if (cloudHasHair) ApplyCloudRecord(() => _profileWriter.Value.SetHairColor((byte)record.hairColor));

            bool cloudHasLanguage = record != null && Enum.IsDefined(typeof(GameLanguage), record.language);
            if (cloudHasLanguage) ApplyCloudRecord(() => Loc.SetLanguage((GameLanguage)record.language));

            if (record == null || !OperatorSignature.TryNormalize(record.nickname, out string name, out _))
            {
                await SaveRecordAsync(ct);
                return;
            }

            if (!(_profile.Value.HasSignature && _profile.Value.Nickname == name))
                ApplyCloudRecord(() => _profileWriter.Value.SetNickname(name));

            // An older record without a hair color (or without the language, when one was chosen here) takes the local values.
            if (!cloudHasHair || (!cloudHasLanguage && Loc.HasChosen)) await SaveRecordAsync(ct);
        }

        private void ApplyCloudRecord(Action apply)
        {
            _applyingCloudRecord = true;
            try { apply(); }
            finally { _applyingCloudRecord = false; }
        }

        private void HandleLocalHairChanged(byte _) => HandleLocalNicknameChanged(null);

        private void HandleLocalLanguageChosen(GameLanguage _) => HandleLocalNicknameChanged(null);

        private void HandleLocalNicknameChanged(string _)
        {
            if (_applyingCloudRecord || IsBusy || Mode != AccountMode.Online || !_profile.Value.HasSignature) return;
            PushNicknameAsync(_lifetime.Token).Forget();
        }

        private async UniTaskVoid PushNicknameAsync(CancellationToken ct)
        {
            try
            {
                await _authenticator.EnsureServicesInitializedAsync(ct);
                await SaveRecordAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Debug.LogWarning($"[{nameof(AccountService)}] Nickname not saved to Cloud Save: {ex}");
                OnBackgroundError?.Invoke(Loc.T("YOUR CHANGE WAS MADE ON THIS COMPUTER, BUT NOT IN YOUR ACCOUNT. CHECK THE CONNECTION AND TRY AGAIN."));
            }
        }

        private async UniTaskVoid ResumeAtBootAsync(CancellationToken ct)
        {
            BeginBusy();
            try
            {
                await _authenticator.EnsureServicesInitializedAsync(ct);
                // AnonAuthenticator drops a dead account session back to a local record.
                if (Mode == AccountMode.Online)
                {
                    await PullRecordAsync(ct);
                    if (ServiceLocator.TryResolve(out IPlayerStatsAccountLink stats)) await stats.SyncAsync(ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Debug.LogWarning($"[{nameof(AccountService)}] Account resume/sync at boot failed: {ex}");
            }
            finally
            {
                EndBusy();
            }
        }

        /// <summary>PlayerPrefs (account flag and tokens) are gone: leave the account in memory too.</summary>
        private void HandleLocalDataReset()
        {
            try
            {
                if (UnityServices.State == ServicesInitializationState.Initialized
                    && AuthenticationService.Instance.Profile == AnonAuthenticator.AccountProfile)
                    AnonAuthenticator.SwitchProfile(AnonAuthenticator.AnonymousProfile);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
            RaiseChanged();
        }

        // ─── Helpers ───────────────────────────────────────────────────────────

        private void EnsureUsable()
        {
            if (_offline) throw new InvalidOperationException("Accounts are unavailable in an offline launch.");
            if (IsBusy) throw new InvalidOperationException("Another account operation is already running.");
            if (ServiceLocator.TryResolve(out ILobbyReadService lobby) && lobby.SessionState != LobbySessionState.Idle)
                throw new InvalidOperationException("Leave the crew before changing the account.");
        }

        private void BeginBusy()
        {
            IsBusy = true;
            RaiseChanged();
        }

        private void EndBusy()
        {
            IsBusy = false;
            RaiseChanged();
        }

        private void RaiseChanged() => OnChanged?.Invoke();
    }
}
