using System;
using System.Collections;
using System.Threading;

namespace Avgurenok.API
{
    public interface IProgressBar
    {
        ProgressBarConfigSO Config { get; }
        event Action<string> OnTextUpdated;
        event Action<bool> OnCompleted;
        float Progress { get; }
        bool IsRunning { get; }
        void SetProgressImmediate(float normalized);
        IEnumerator StartAnimation(CancellationToken token, float targetProgress = 1f, float? duration = null);
        void Tick(float deltaTime);
        void StopAndCancel();
        void Reset();
    }
}