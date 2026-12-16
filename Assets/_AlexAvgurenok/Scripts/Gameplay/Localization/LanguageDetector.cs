using System;
using System.Runtime.InteropServices;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// First-run language guess: the OS language on desktop; in the browser, any Russian entry in the
    /// browser's language list (a Russian OS usually lists it even when the UI language is English).
    /// Anything else is English. The editor stays English so tests are deterministic (see <c>loc.detect</c>).
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class LanguageDetector
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] private static extern string IronMaw_GetBrowserLanguages();
#endif

        public static GameLanguage Detect() => Detect(out _);

        public static GameLanguage Detect(out string source)
        {
#if UNITY_EDITOR
            source = "editor: always English";
            return GameLanguage.English;
#elif UNITY_WEBGL
            string list = ReadBrowserLanguages();
            source = $"browser languages '{list}'";
            return FromBrowserList(list);
#else
            SystemLanguage system = Application.systemLanguage;
            source = $"system language {system}";
            return system == SystemLanguage.Russian ? GameLanguage.Russian : GameLanguage.English;
#endif
        }

        /// <summary>Russian when any entry ("ru", "ru-RU", ...) is Russian.</summary>
        public static GameLanguage FromBrowserList(string list)
        {
            if (string.IsNullOrEmpty(list)) return GameLanguage.English;
            foreach (string entry in list.Split(','))
            {
                string code = entry.Trim();
                if (code.Equals("ru", StringComparison.OrdinalIgnoreCase)
                    || code.StartsWith("ru-", StringComparison.OrdinalIgnoreCase)
                    || code.StartsWith("ru_", StringComparison.OrdinalIgnoreCase))
                    return GameLanguage.Russian;
            }
            return GameLanguage.English;
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        private static string ReadBrowserLanguages()
        {
            try
            {
                string list = IronMaw_GetBrowserLanguages();
                if (!string.IsNullOrEmpty(list)) return list;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[LanguageDetector] Browser language lookup failed, using Application.systemLanguage: {ex}");
            }
            return Application.systemLanguage == SystemLanguage.Russian ? "ru" : "";
        }
#endif
    }
}
