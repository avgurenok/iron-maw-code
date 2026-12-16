using System;
using Unity.Scripting.LifecycleManagement;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace Avgurenok.API
{
    public static class CTSExtensions
    {
        public static void SafeCancelAndDispose(ref CancellationTokenSource cts)
        {
            if (cts == null) return;
            try
            {
                cts?.Cancel();
                cts?.Dispose();
                cts = null;
            }
            catch
            {
                // CTS has been disposed earlier
            }
        }

        /// <summary>
        /// Use "using var cts = CTSExtensions.CreateTenSecondsCts();" for a CTS that cancels itself after 10 seconds.
        /// </summary>
        public static CancellationTokenSource CreateTenSecondsCts() => CreateTimeoutCts(TimeSpan.FromSeconds(10));
        public static CancellationTokenSource CreateTwentySecondsCts() => CreateTimeoutCts(TimeSpan.FromSeconds(20));

        /// <summary>
        /// Replacement for <c>new CancellationTokenSource(timeout)</c>. The standard one relies on
        /// System.Threading.Timer, which may never fire in single-threaded WebGL. This one ticks on the
        /// PlayerLoop (realtime). Safe with <c>using var</c>: a disposed CTS is silently skipped.
        /// </summary>
        public static CancellationTokenSource CreateTimeoutCts(TimeSpan timeout)
        {
            var cts = new CancellationTokenSource();
            PlayerLoopTimer.StartNew(timeout, false, DelayType.Realtime, PlayerLoopTiming.Update,
                CancellationToken.None, SafeCancelState, cts);
            return cts;
        }

        /// <summary>
        /// Like <see cref="CreateTimeoutCts(TimeSpan)"/>, but also linked to an external token; cancels on whichever comes first.
        /// To tell a timeout from external cancellation, check <c>!linkedToken.IsCancellationRequested</c>.
        /// </summary>
        public static CancellationTokenSource CreateTimeoutCts(TimeSpan timeout, CancellationToken linkedToken)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(linkedToken);
            PlayerLoopTimer.StartNew(timeout, false, DelayType.Realtime, PlayerLoopTiming.Update,
                CancellationToken.None, SafeCancelState, cts);
            return cts;
        }

        /// <summary>Cancel without Dispose, for a CTS that another await may still be reading.</summary>
        public static void SafeCancel(CancellationTokenSource cts)
        {
            if (cts == null) return;
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        [NoAutoStaticsCleanup]
        private static readonly Action<object> SafeCancelState = state =>
        {
            try { ((CancellationTokenSource)state).Cancel(); }
            catch (ObjectDisposedException) { }
        };
    }
}