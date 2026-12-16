using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// Greys a button out for a moment after use, so a double click or a quick retry can't fire a
    /// second lobby request inside the service's rate limit.
    /// </summary>
    public sealed class ButtonCooldown : IDisposable
    {
        private readonly Button _button;
        private readonly TimeSpan _duration;
        private CancellationTokenSource _cts;

        public ButtonCooldown(Button button, float seconds)
        {
            _button = button;
            _duration = TimeSpan.FromSeconds(seconds);
        }

        public void Trigger()
        {
            Reset();
            _cts = new CancellationTokenSource();
            RunAsync(_cts.Token).Forget();
        }

        /// <summary>Stops a running cooldown and makes the button usable again.</summary>
        public void Reset()
        {
            Cancel();
            if (_button != null) _button.interactable = true;
        }

        public void Dispose() => Cancel();

        private async UniTaskVoid RunAsync(CancellationToken token)
        {
            _button.interactable = false;
            if (await UniTask.Delay(_duration, ignoreTimeScale: true, cancellationToken: token).SuppressCancellationThrow()) return;
            if (_button != null) _button.interactable = true;
        }

        private void Cancel()
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        }
    }
}
