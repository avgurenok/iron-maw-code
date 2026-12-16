using UnityEngine;
using Unity.Services.Core;
using Unity.Services.Authentication;
using Avgurenok.API;
using System;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace Avgurenok.Core
{
    public class AnonAuthenticator : IAuthenticator
    {
        // AuthenticationService.Instance throws until UnityServices.InitializeAsync completes, so check State first.
        // IsExpired: token went stale (e.g. tab hidden too long); still "signed in" but Lobby/Relay will reject it.
        public string PlayerId => IsSignedIn ? AuthenticationService.Instance.PlayerId : null;
        public bool IsSignedIn => IsServicesInitialized
                                  && AuthenticationService.Instance.IsSignedIn
                                  && !AuthenticationService.Instance.IsExpired;
        public bool IsServicesInitialized =>
                InitializationState == ServicesInitializationState.Initialized;

        public ServicesInitializationState InitializationState => UnityServices.State;

        // Single-flight: concurrent callers share one sign-in, since a second sign-in during the first
        // fails with "invalid state SigningIn". UniTaskCompletionSource (not UniTask.Preserve) because
        // Preserve throws "can not await twice" for two concurrent awaiters.
        private UniTaskCompletionSource _signIn;

        /// <summary>Auth profile of a username/password account: its session token survives reloads, so it resumes.</summary>
        public const string AccountProfile = "account";

#if UNITY_WEBGL && !UNITY_EDITOR
        // Tabs on one origin share PlayerPrefs (IndexedDB) and thus the cached anonymous token, so two tabs
        // would get the same PlayerId. A per-page-load profile gives each tab its own account.
        // Profile format: at most 30 chars, [a-zA-Z0-9_-].
        private static readonly string WebTabProfile = "web_" + Guid.NewGuid().ToString("N").Substring(0, 12);
        public static string AnonymousProfile => WebTabProfile;
#elif UNITY_EDITOR
        // MPPM clones share the main editor's PlayerPrefs, so the cached token would make every instance the same
        // player and a crew could never fill. A clone's project lives in Library/VP/<id>: its own profile per clone.
        public static string AnonymousProfile => ClonedEditorProfile ??= ResolveEditorProfile();
        [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // project path, fixed for the editor's life
        private static string ClonedEditorProfile;

        private static string ResolveEditorProfile()
        {
            string path = UnityEngine.Application.dataPath.Replace('\\', '/');
            int vp = path.IndexOf("/Library/VP/", StringComparison.Ordinal);
            if (vp < 0) return "default";
            string id = path.Substring(vp + "/Library/VP/".Length).Split('/')[0];
            return ("mppm_" + id).Length <= 30 ? "mppm_" + id : "mppm_" + id.Substring(0, 25);
        }
#else
        public static string AnonymousProfile => "default";
#endif

        /// <summary>Signs out (if needed) and switches the auth profile. SwitchProfile only works signed out.</summary>
        public static void SwitchProfile(string profile)
        {
            var auth = AuthenticationService.Instance;
            if (auth.Profile == profile) return;
            if (auth.IsSignedIn || auth.IsExpired) auth.SignOut();
            auth.SwitchProfile(profile);
        }

        public UniTask InitializeServicesAsync(CancellationToken ct = default)
        {
            if (IsSignedIn)
                return UniTask.CompletedTask;

            var signIn = _signIn;
            if (signIn == null)
            {
                signIn = new UniTaskCompletionSource();
                _signIn = signIn;
                RunSignInAsync(signIn).Forget();
            }

            // Local copy: if sign-in completed synchronously, finally has already cleared _signIn.
            return signIn.Task.AttachExternalCancellation(ct);
        }

        private async UniTaskVoid RunSignInAsync(UniTaskCompletionSource signIn)
        {
            try
            {
                await SignInCoreAsync();
                signIn.TrySetResult();
            }
            catch (Exception ex)
            {
                signIn.TrySetException(ex);
            }
            finally
            {
                // A finished (or failed) operation is never reused; the next call starts a fresh attempt.
                if (_signIn == signIn) _signIn = null;
            }
        }

        private async UniTask SignInCoreAsync()
        {
            try
            {
                if (UnityServices.State != ServicesInitializationState.Initialized)
                {
                    // A remembered account boots straight into its own profile and resumes its session token.
                    string profile = AccountSessionMemory.IsRemembered ? AccountProfile : AnonymousProfile;
                    await UnityServices.InitializeAsync(new InitializationOptions().SetProfile(profile));
                }

                var auth = AuthenticationService.Instance;
                bool account = auth.Profile == AccountProfile;
                if (account && !auth.IsSignedIn && !auth.SessionTokenExists)
                {
                    Debug.LogWarning($"[{nameof(AnonAuthenticator)}] Remembered account has no session token; falling back to a local record.");
                    DropAccount();
                    account = false;
                }

                // SignInAnonymouslyAsync resumes the cached session (anonymous or account) and recovers from Expired;
                // no SignOut() before it, which would break an in-flight sign-in.
                if (!auth.IsSignedIn || auth.IsExpired)
                {
                    try
                    {
                        await auth.SignInAnonymouslyAsync();
                    }
                    catch (AuthenticationException ex) when (account && ex.ErrorCode == AuthenticationErrorCodes.InvalidSessionToken)
                    {
                        Debug.LogWarning($"[{nameof(AnonAuthenticator)}] Account session expired on the server; falling back to a local record: {ex}");
                        DropAccount();
                        await auth.SignInAnonymouslyAsync();
                    }
                }

                Debug.Log($"Signed in ({auth.Profile}): {auth.PlayerId}");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[{nameof(AnonAuthenticator)}] Sign-in failed: {ex.Message}");
                throw;
            }
        }

        private static void DropAccount()
        {
            AccountSessionMemory.Forget();
            SwitchProfile(AnonymousProfile);
        }
    }
}
