using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// User-editable Audio Import presets in ProjectSettings/AudioImportPresets.json (versioned, never in a build).
    /// Seeded from <see cref="AudioImportPreset.BuiltIn"/> when the file is missing. Read fresh on every call.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class AudioImportPresetStore
    {
        public const string FilePath = "ProjectSettings/AudioImportPresets.json";

        [Serializable]
        private sealed class FileData
        {
            public List<AudioImportPreset> presets = new();
        }

        public static List<AudioImportPreset> All()
        {
            if (!File.Exists(FilePath))
            {
                var seed = AudioImportPreset.BuiltIn.Select(b =>
                {
                    var p = b.make();
                    p.name = b.name;
                    return p;
                }).ToList();
                Write(seed);
                return seed;
            }
            try
            {
                var data = JsonUtility.FromJson<FileData>(File.ReadAllText(FilePath));
                return data?.presets?.Where(p => !string.IsNullOrWhiteSpace(p.name)).ToList() ?? new List<AudioImportPreset>();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AudioImportPresetStore] cannot read {FilePath}, presets unavailable: {ex}");
                return new List<AudioImportPreset>();
            }
        }

        public static AudioImportPreset Find(string name) =>
            All().FirstOrDefault(p => string.Equals(p.name, name?.Trim(), StringComparison.OrdinalIgnoreCase))?.Clone();

        /// <summary>Adds or overwrites (case-insensitive name match keeps the list position).</summary>
        public static void Save(string name, AudioImportPreset preset)
        {
            name = name?.Trim();
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("preset name is empty");
            var list = All();
            var copy = preset.Clone();
            copy.name = name;
            int i = list.FindIndex(p => string.Equals(p.name, name, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) list[i] = copy;
            else list.Add(copy);
            Write(list);
        }

        public static bool Delete(string name)
        {
            var list = All();
            int removed = list.RemoveAll(p => string.Equals(p.name, name?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (removed > 0) Write(list);
            return removed > 0;
        }

        public static bool Rename(string from, string to)
        {
            to = to?.Trim();
            if (string.IsNullOrEmpty(to)) throw new ArgumentException("new preset name is empty");
            var list = All();
            if (list.Any(p => string.Equals(p.name, to, StringComparison.OrdinalIgnoreCase)
                              && !string.Equals(p.name, from, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"preset '{to}' already exists");
            var target = list.FirstOrDefault(p => string.Equals(p.name, from, StringComparison.OrdinalIgnoreCase));
            if (target == null) return false;
            target.name = to;
            Write(list);
            return true;
        }

        private static void Write(List<AudioImportPreset> list) =>
            File.WriteAllText(FilePath, JsonUtility.ToJson(new FileData { presets = list }, true));
    }
}
