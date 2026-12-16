using Cysharp.Threading.Tasks;
using System;
using System.Threading;

namespace Avgurenok.API
{
    /// <summary>Where the contributor's record lives.</summary>
    public enum AccountMode
    {
        /// <summary>Anonymous player; the record lives in this browser/computer only.</summary>
        Local,
        /// <summary>Signed in with a username and password; the record is in Cloud Save.</summary>
        Online,
        /// <summary>No Unity Services (offline dev launch): accounts can't be used.</summary>
        Unavailable,
    }

    /// <summary>Expected outcomes of a sign-in or sign-up. Anything unexpected is thrown instead.</summary>
    public enum AccountResultKind
    {
        Success,
        /// <summary>Username or password failed the local format check; nothing was sent.</summary>
        InvalidFormat,
        WrongCredentials,
        UsernameTaken,
        /// <summary>Client lockout after repeated failures, or the server answered 429.</summary>
        TooManyAttempts,
    }

    public readonly struct AccountResult
    {
        public AccountResultKind Kind { get; }
        /// <summary>Player-facing line (upper case, menu voice). Empty on success.</summary>
        public string Message { get; }
        public bool IsSuccess => Kind == AccountResultKind.Success;

        public AccountResult(AccountResultKind kind, string message = "")
        {
            Kind = kind;
            Message = message ?? string.Empty;
        }

        public static AccountResult Ok => new(AccountResultKind.Success);
    }

    /// <summary>
    /// Username/password accounts (Unity Authentication) and the contributor record kept in Cloud Save.
    /// Methods throw on unexpected failures (network, services down); expected refusals come back as AccountResult.
    /// </summary>
    public interface IAccountService : IService
    {
        AccountMode Mode { get; }
        /// <summary>Account username while Online, else null.</summary>
        string Username { get; }
        /// <summary>A sign-in, sign-up or sign-out is running.</summary>
        bool IsBusy { get; }
        /// <summary>Time left before another sign-in attempt is allowed (client brute-force throttle).</summary>
        TimeSpan LockoutRemaining { get; }

        /// <summary>Mode or username changed.</summary>
        event Action OnChanged;
        /// <summary>A background sync failed (player-facing text). The UI shows it as an error slip.</summary>
        event Action<string> OnBackgroundError;

        UniTask<AccountResult> SignInAsync(string username, string password, CancellationToken ct = default);
        UniTask<AccountResult> SignUpAsync(string username, string password, CancellationToken ct = default);
        /// <summary>Back to a fresh local record; the local name is cleared, so the name slip asks again.</summary>
        UniTask SignOutAsync(CancellationToken ct = default);

        /// <summary>
        /// Deletes the player for good (GDPR erasure): the Cloud Save data and the Unity Authentication player of the
        /// account (when signed in) and of this device's anonymous player, then every local key; ends signed in as a
        /// brand-new anonymous player (the name slip asks again). Throws if the server part failed: nothing local is
        /// wiped then, so the player can retry. Main menu only, outside a crew.
        /// </summary>
        UniTask DeleteAccountAsync(CancellationToken ct = default);
    }
}
