using System;

namespace Avgurenok.Core
{
    // 🖥️ Read-only snapshot facts about the host machine, taken once at startup.
    internal static class SystemFactsResolver
    {
        public static DateTime? ResolveProfileCreationDate()
        {
            try
            {
                string profilePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return System.IO.Directory.GetCreationTime(profilePath);
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning($"🖥️ Failed to read profile creation date: {e}");
                return null;
            }
        }

        public static TimeSpan SystemUptime()
        {
            return TimeSpan.FromMilliseconds(Environment.TickCount);
        }

        public static (string TimeZoneName, DateTime LocalTime) ResolveTimeZoneSnapshot()
        {
            var zone = TimeZoneInfo.Local;
            return (zone.DisplayName, DateTime.Now);
        }
    }
}