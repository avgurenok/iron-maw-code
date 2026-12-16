using System;
using System.Globalization;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Client-side brute-force brake for sign-in: a few free tries, then a doubling pause. Kept in PlayerPrefs,
    /// so a reload does not reset it. Only a courtesy layer: a modified client skips it, so the real limit is
    /// Unity Authentication's server-side rate limiting (429), which we also respect.
    /// </summary>
    internal sealed class AccountThrottle
    {
        private const string FailsKey = "Account.Fails";
        private const string LockUntilKey = "Account.LockUntil";

        public const int FreeAttempts = 3;
        private const double FirstLockSeconds = 30;
        private const double MaxLockSeconds = 15 * 60;

        public int Failures => PlayerPrefs.GetInt(FailsKey, 0);
        public int TriesBeforeLock => Math.Max(0, FreeAttempts - Failures);

        public TimeSpan Remaining
        {
            get
            {
                string raw = PlayerPrefs.GetString(LockUntilKey, string.Empty);
                if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long until)) return TimeSpan.Zero;
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                return until > now ? TimeSpan.FromSeconds(until - now) : TimeSpan.Zero;
            }
        }

        public void RegisterFailure()
        {
            int fails = Failures + 1;
            PlayerPrefs.SetInt(FailsKey, fails);
            if (fails >= FreeAttempts) Lock(LockFor(fails));
            PlayerPrefs.Save();
        }

        /// <summary>The server said 429: hold off at least the first pause.</summary>
        public void RegisterServerLimit()
        {
            Lock(TimeSpan.FromSeconds(FirstLockSeconds));
            PlayerPrefs.Save();
        }

        public void Reset()
        {
            PlayerPrefs.DeleteKey(FailsKey);
            PlayerPrefs.DeleteKey(LockUntilKey);
            PlayerPrefs.Save();
        }

        private static TimeSpan LockFor(int fails)
        {
            int doublings = Math.Min(fails - FreeAttempts, 10);
            double seconds = FirstLockSeconds * Math.Pow(2, doublings);
            return TimeSpan.FromSeconds(Math.Min(seconds, MaxLockSeconds));
        }

        private static void Lock(TimeSpan duration)
        {
            long until = DateTimeOffset.UtcNow.Add(duration).ToUnixTimeSeconds();
            PlayerPrefs.SetString(LockUntilKey, until.ToString(CultureInfo.InvariantCulture));
        }
    }
}
