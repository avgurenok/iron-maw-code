using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    public enum GameLanguage
    {
        English = 0,
        Russian = 1,
    }

    /// <summary>
    /// String localization, gettext style: the English source text IS the key. <c>Loc.T("SETTINGS")</c> returns
    /// the translation for the current language, or the English text when the table has none.
    /// Tables are TSV TextAssets on <see cref="LocalizationSettingsSO"/>. Send keys over the network, never translated text.
    /// </summary>
    public static partial class Loc
    {
        private const string PrefKey = "iron_maw.language";

        [NoAutoStaticsCleanup] private static GameLanguage? _current;
        // Run-scoped so each Play session re-reads the (possibly edited) table.
        [AutoStaticsCleanup] private static Dictionary<string, string> _table;
        [NoAutoStaticsCleanup] private static GameLanguage _tableLanguage;

        // Keys looked up in a non-English language without a translation (loc.missing cheat).
        [AutoStaticsCleanup] private static readonly HashSet<string> _missing = new();

        /// <summary>Raised after the language changes; LocText components re-apply on it.</summary>
        [AutoStaticsCleanup] public static event Action Changed;

        public static GameLanguage Current
        {
            get
            {
                // No saved choice yet (first run): guess from the system/browser; not saved, so the guess stays fresh until the player picks.
                _current ??= PlayerPrefs.HasKey(PrefKey)
                    ? (GameLanguage)PlayerPrefs.GetInt(PrefKey)
                    : LanguageDetector.Detect();
                return _current.Value;
            }
        }

        /// <summary>Raised when a language is picked (by the player or from the account), also when it equals the guess; the account sync listens.</summary>
        [AutoStaticsCleanup] public static event Action<GameLanguage> Chosen;

        /// <summary>True once a language was picked; until then <see cref="Current"/> is only a guess.</summary>
        public static bool HasChosen => PlayerPrefs.HasKey(PrefKey);

        public static IReadOnlyCollection<string> Missing => _missing;

        public static void SetLanguage(GameLanguage language)
        {
            bool same = language == Current;
            if (same && HasChosen) return;
            _current = language;
            PlayerPrefs.SetInt(PrefKey, (int)language);
            PlayerPrefs.Save();
            if (!same) Changed?.Invoke();
            Chosen?.Invoke(language);
        }

        /// <summary>Drops the parsed table so the next lookup re-reads the TSV (editing tables live).</summary>
        public static void Reload()
        {
            _table = null;
            _missing.Clear();
            Changed?.Invoke();
        }

        /// <summary>Translation of <paramref name="english"/>; the English text itself when missing.</summary>
        public static string T(string english)
        {
            if (string.IsNullOrEmpty(english) || Current == GameLanguage.English) return english;
            Dictionary<string, string> table = Table();
            if (table.TryGetValue(english, out string text)) return text;
            _missing.Add(english);
            return english;
        }

        /// <summary><see cref="T"/> then string.Format: <c>Loc.F("{0} KM", n)</c>.</summary>
        public static string F(string english, params object[] args)
        {
            string format = T(english);
            try
            {
                return string.Format(format, args);
            }
            catch (FormatException ex)
            {
                Debug.LogError($"[Loc] Bad format in translation of '{english}' ({Current}): '{format}'. {ex}");
                return string.Format(english, args);
            }
        }

        public static bool Has(string english) =>
            Current == GameLanguage.English || Table().ContainsKey(english);

        private static Dictionary<string, string> Table()
        {
            if (_table != null && _tableLanguage == Current) return _table;
            _tableLanguage = Current;
            TextAsset tsv = LocalizationSettingsSO.Instance.TableFor(Current);
            _table = tsv != null ? LocTable.Parse(tsv.text, tsv.name) : new Dictionary<string, string>();
            if (tsv == null) Debug.LogError($"[Loc] No table for {Current} on LocalizationSettings.");
            return _table;
        }
    }
}
