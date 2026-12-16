using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>How the delay between retry attempts grows.</summary>
    public enum RetryDelayStrategy
    {
        /// <summary>Constant delay.</summary>
        Fixed,

        /// <summary>delay * attempt.</summary>
        Linear,

        /// <summary>delay * 2^attempt.</summary>
        Exponential,
    }

    /// <summary>Retry parameters.</summary>
    public readonly struct RetryOptions
    {
        /// <summary>Maximum number of attempts (default 3).</summary>
        public int MaxRetries { get; }

        /// <summary>Base delay between attempts in milliseconds (default 1000).</summary>
        public int DelayMs { get; }

        /// <summary>Delay growth strategy (default Exponential).</summary>
        public RetryDelayStrategy DelayStrategy { get; }

        /// <summary>Decides whether an exception is worth retrying. Null retries on any exception.</summary>
        public Func<Exception, bool> ShouldRetry { get; }

        /// <summary>Called after each failed attempt with (exception, 1-based attempt, max attempts).</summary>
        public Action<Exception, int, int> OnRetry { get; }

        public RetryOptions(
            int maxRetries = 3,
            int delayMs = 1000,
            RetryDelayStrategy delayStrategy = RetryDelayStrategy.Exponential,
            Func<Exception, bool> shouldRetry = null,
            Action<Exception, int, int> onRetry = null)
        {
            if (maxRetries < 1)
                throw new ArgumentOutOfRangeException(nameof(maxRetries), "Must be >= 1.");
            if (delayMs < 0)
                throw new ArgumentOutOfRangeException(nameof(delayMs), "Must be >= 0.");

            MaxRetries = maxRetries;
            DelayMs = delayMs;
            DelayStrategy = delayStrategy;
            ShouldRetry = shouldRetry;
            OnRetry = onRetry;
        }

        /// <summary>Standard preset that logs failures with Debug.LogWarning.</summary>
        public static RetryOptions Default => new RetryOptions(
            maxRetries: 3,
            delayMs: 1000,
            delayStrategy: RetryDelayStrategy.Exponential,
            onRetry: (ex, attempt, max) =>
                Debug.LogWarning($"[Retry] Attempt {attempt}/{max} failed: {ex.Message}"));
    }

    /// <summary>
    /// Retries operations on failure. Supports Action, Action&lt;T&gt;, Func&lt;UniTask&gt;, Func&lt;UniTask&lt;T&gt;&gt;
    /// and their CancellationToken variants.
    /// </summary>
    public static class RetryHelper
    {
        private static int ComputeDelay(RetryOptions opts, int attempt)
        {
            return opts.DelayStrategy switch
            {
                RetryDelayStrategy.Fixed => opts.DelayMs,
                RetryDelayStrategy.Linear => opts.DelayMs * (attempt + 1),
                RetryDelayStrategy.Exponential => opts.DelayMs * (1 << attempt),
                _ => opts.DelayMs
            };
        }

        private static async UniTask<T> ExecuteInternalAsync<T>(
            Func<UniTask<T>> operation,
            RetryOptions opts,
            CancellationToken ct)
        {
            for (int attempt = 0; attempt < opts.MaxRetries; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    return await operation();
                }
                catch (OperationCanceledException)
                {
                    throw; // never swallow cancellation
                }
                catch (Exception ex)
                {
                    bool isLastAttempt = attempt == opts.MaxRetries - 1;

                    if (opts.ShouldRetry != null && !opts.ShouldRetry(ex))
                        throw;

                    opts.OnRetry?.Invoke(ex, attempt + 1, opts.MaxRetries);

                    if (isLastAttempt)
                        throw;

                    // Realtime: a DeltaTime delay stretches badly in a hidden browser tab (~1 FPS, clamped deltaTime).
                    int delay = ComputeDelay(opts, attempt);
                    if (delay > 0)
                        await UniTask.Delay(delay, DelayType.Realtime, PlayerLoopTiming.Update, ct);
                }
            }

            // Unreachable with MaxRetries >= 1, but the compiler requires a return.
            throw new InvalidOperationException("Retry loop exited unexpectedly.");
        }

        /// <summary>Runs an async operation with a result, retrying on failure.</summary>
        public static UniTask<T> ExecuteAsync<T>(
            Func<UniTask<T>> operation,
            RetryOptions opts = default,
            CancellationToken ct = default)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
            if (opts.MaxRetries == 0) opts = RetryOptions.Default;
            return ExecuteInternalAsync<T>(operation, opts, ct);
        }

        /// <summary>Runs an async operation without a result, retrying on failure.</summary>
        public static async UniTask ExecuteAsync(
            Func<UniTask> operation,
            RetryOptions opts = default,
            CancellationToken ct = default)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
            if (opts.MaxRetries == 0) opts = RetryOptions.Default;

            await ExecuteInternalAsync(async () => { await operation(); return true; }, opts, ct);
        }

        /// <summary>Runs an async operation with a result, passing the CancellationToken into the factory.</summary>
        public static UniTask<T> ExecuteAsync<T>(
            Func<CancellationToken, UniTask<T>> operation,
            RetryOptions opts = default,
            CancellationToken ct = default)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
            if (opts.MaxRetries == 0) opts = RetryOptions.Default;
            return ExecuteAsync(() => operation(ct), opts, ct);
        }

        /// <summary>Runs an async operation without a result, passing the CancellationToken into the factory.</summary>
        public static UniTask ExecuteAsync(
            Func<CancellationToken, UniTask> operation,
            RetryOptions opts = default,
            CancellationToken ct = default)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
            if (opts.MaxRetries == 0) opts = RetryOptions.Default;
            return ExecuteAsync(() => operation(ct), opts, ct);
        }

        /// <summary>Runs a synchronous operation, retrying on failure. Delays between attempts are async.</summary>
        public static UniTask ExecuteAsync(
            Action operation,
            RetryOptions opts = default,
            CancellationToken ct = default)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
            if (opts.MaxRetries == 0) opts = RetryOptions.Default;
            return ExecuteAsync(() => { operation(); return UniTask.CompletedTask; }, opts, ct);
        }

        /// <summary>Runs a synchronous operation with an argument, retrying on failure.</summary>
        public static UniTask ExecuteAsync<T>(
            Action<T> operation,
            T arg,
            RetryOptions opts = default,
            CancellationToken ct = default)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
            if (opts.MaxRetries == 0) opts = RetryOptions.Default;
            return ExecuteAsync(() => { operation(arg); return UniTask.CompletedTask; }, opts, ct);
        }

        /// <summary>Runs an async operation with an argument and no result, retrying on failure.</summary>
        public static UniTask ExecuteAsync<T>(
            Func<T, UniTask> operation,
            T arg,
            RetryOptions opts = default,
            CancellationToken ct = default)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
            if (opts.MaxRetries == 0) opts = RetryOptions.Default;
            return ExecuteAsync(() => operation(arg), opts, ct);
        }

        /// <summary>Runs an async operation with an argument and a result, retrying on failure.</summary>
        public static UniTask<TResult> ExecuteAsync<TArg, TResult>(
            Func<TArg, UniTask<TResult>> operation,
            TArg arg,
            RetryOptions opts = default,
            CancellationToken ct = default)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
            if (opts.MaxRetries == 0) opts = RetryOptions.Default;
            return ExecuteAsync(() => operation(arg), opts, ct);
        }
    }
}