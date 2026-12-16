using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Threading;

namespace Avgurenok.UI
{
    /// <summary>
    /// Applies display settings with an automatic revert on timeout.
    /// New values are NOT written to PlayerPrefs until Keep(), so if the game hangs
    /// in an unreadable mode and gets killed, a working config remains on disk.
    /// </summary>
    public sealed class DisplaySettingsRevertGuard : IDisposable
    {
        private readonly ISettingsReadService _query;
        private readonly ISettingsWriteService _command;
        private readonly IInputWriteService _input;
        private readonly IAudioWriteService _audio;
        private readonly int _countdownSeconds;
        private readonly CancellationToken _lifetimeToken;

        private CancellationTokenSource _countdownCts;
        private SettingsData _snapshot;

        public bool IsAwaitingConfirmation { get; private set; }

        public event Action<int> OnCountdownTick;
        public event Action OnConfirmationRequired;
        public event Action OnResolved;

        public DisplaySettingsRevertGuard(
            ISettingsReadService query,
            ISettingsWriteService command,
            IInputWriteService input,
            IAudioWriteService audio,
            CancellationToken lifetimeToken,
            int countdownSeconds = 10)
        {
            _query = query;
            _command = command;
            _input = input;
            _audio = audio;
            _lifetimeToken = lifetimeToken;
            _countdownSeconds = Math.Max(3, countdownSeconds);
        }

        public void Apply(in SettingsData newSettings)
        {
            if (IsAwaitingConfirmation) return;

            _snapshot = _query.CurrentSettings;

            _command.UploadSettings(in newSettings);
            _command.ApplyCurrentSettings(_input, _audio);

            if (!RequiresConfirmation(in _snapshot, in newSettings))
            {
                _command.SaveCurrentSettings();
                OnResolved?.Invoke();
                return;
            }

            IsAwaitingConfirmation = true;
            OnConfirmationRequired?.Invoke();
            RunCountdownAsync().Forget();
        }

        public void Keep()
        {
            if (!IsAwaitingConfirmation) return;

            IsAwaitingConfirmation = false;
            StopCountdown();
            _command.SaveCurrentSettings();
            OnResolved?.Invoke();
        }

        public void Revert()
        {
            if (!IsAwaitingConfirmation) return;

            IsAwaitingConfirmation = false;
            StopCountdown();

            _command.UploadSettings(in _snapshot);
            _command.ApplyCurrentSettings(_input, _audio);
            _command.SaveCurrentSettings();
            OnResolved?.Invoke();
        }

        public void Dispose() => StopCountdown();

        // Only what can physically make the screen unreadable. VSync and FPS
        // are excluded: they never stop the player from reaching the button.
        private static bool RequiresConfirmation(in SettingsData previous, in SettingsData next)
        {
            return previous.ScreenMode != next.ScreenMode
                || previous.ResolutionWidth != next.ResolutionWidth
                || previous.ResolutionHeight != next.ResolutionHeight;
        }

        private async UniTaskVoid RunCountdownAsync()
        {
            _countdownCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
            CancellationToken token = _countdownCts.Token;

            try
            {
                for (int remaining = _countdownSeconds; remaining > 0; remaining--)
                {
                    OnCountdownTick?.Invoke(remaining);
                    await UniTask.Delay(TimeSpan.FromSeconds(1), ignoreTimeScale: true, cancellationToken: token);
                }
                Revert();
            }
            catch (OperationCanceledException)
            {
                // Keep()/Revert() or host destroyed: already resolved
            }
        }

        private void StopCountdown()
        {
            _countdownCts?.Cancel();
            _countdownCts?.Dispose();
            _countdownCts = null;
        }
    }
}