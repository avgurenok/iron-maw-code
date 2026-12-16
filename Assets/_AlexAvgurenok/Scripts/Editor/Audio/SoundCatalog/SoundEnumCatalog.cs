using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>One sound enum member as the editor sees it.</summary>
    internal sealed class SoundEnumEntry
    {
        public string Name;
        public int Value;
        /// <summary>"" means root (None and other service values).</summary>
        public string Group;
        public string Note;

        public SoundEnumEntry Clone() => (SoundEnumEntry)MemberwiseClone();
    }

    /// <summary>
    /// A sound enum managed by the Sound Catalog: where its file lives and which AudioLibrarySO list it binds to.
    /// The compiled enum (via reflection) is the source of truth and the file is only written,
    /// so hand-editing the enum does not break the catalog.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal sealed class SoundEnumDefinition
    {
        private const string ENUM_FOLDER = "Assets/_AlexAvgurenok/Scripts/API/Enums/Sounds/";

        public static readonly SoundEnumDefinition Sfx = new(typeof(SFXType), "SFX", "_sfxClips",
            "All positional SFX in the game. Clips are bound in AudioLibrarySO; groups are editor-only.");

        public static readonly SoundEnumDefinition Ui = new(typeof(UISoundType), "UI", "_uiClips",
            "2D UI and terminal sounds. Clips are bound in AudioLibrarySO; groups are editor-only.");

        public static readonly SoundEnumDefinition Music = new(typeof(MusicType), "Music", "_musicClips",
            "Music tracks. Clips are bound in AudioLibrarySO; groups are editor-only.");

        public static readonly SoundEnumDefinition[] All = { Sfx, Ui, Music };

        public readonly Type EnumType;
        public readonly string Label;
        public readonly string LibraryListField;
        public readonly string Summary;
        public string FilePath => ENUM_FOLDER + EnumType.Name + ".cs";

        private SoundEnumEntry[] _entries;

        private SoundEnumDefinition(Type enumType, string label, string libraryListField, string summary)
        {
            EnumType = enumType;
            Label = label;
            LibraryListField = libraryListField;
            Summary = summary;
        }

        public static SoundEnumDefinition For(Type enumType) => All.FirstOrDefault(d => d.EnumType == enumType);

        /// <summary>Enum members in catalog order: root, then groups alphabetically, by value within a group.</summary>
        public IReadOnlyList<SoundEnumEntry> Entries => _entries ??= ReadEntries();

        /// <summary>Shows written-but-uncompiled entries until the domain reload resets the cache.</summary>
        public void Stage(IEnumerable<SoundEnumEntry> entries) => _entries = Sort(entries.Select(e => e.Clone())).ToArray();

        public IEnumerable<string> Groups => Entries.Select(e => e.Group).Where(g => g.Length > 0).Distinct();

        public SoundEnumEntry Find(int value) => Entries.FirstOrDefault(e => e.Value == value);

        public SoundEnumEntry Find(string name) => Entries.FirstOrDefault(e => e.Name == name);

        private SoundEnumEntry[] ReadEntries()
        {
            var list = new List<SoundEnumEntry>();
            foreach (FieldInfo field in EnumType.GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var group = field.GetCustomAttribute<SoundGroupAttribute>();
                list.Add(new SoundEnumEntry
                {
                    Name = field.Name,
                    Value = Convert.ToInt32(field.GetRawConstantValue()),
                    Group = NormalizeGroup(group?.Path),
                    Note = group?.Note,
                });
            }
            return Sort(list).ToArray();
        }

        public static IEnumerable<SoundEnumEntry> Sort(IEnumerable<SoundEnumEntry> entries) =>
            entries.OrderBy(e => e.Group, StringComparer.Ordinal).ThenBy(e => e.Value);

        /// <summary>"  player / footsteps//Metal " → "player/footsteps/Metal". Case is preserved.</summary>
        public static string NormalizeGroup(string group)
        {
            if (string.IsNullOrWhiteSpace(group)) return "";
            var parts = group.Split('/').Select(p => p.Trim()).Where(p => p.Length > 0);
            return string.Join("/", parts);
        }
    }

    /// <summary>
    /// Reads and writes AudioLibrarySO clips through SerializedObject, with Undo and without knowing
    /// private fields other than the list names (SoundEnumDefinition.LibraryListField).
    /// </summary>
    internal static class SoundLibraryAccess
    {
        public static AudioLibrarySO FindLibrary()
        {
            string guid = AssetDatabase.FindAssets("t:" + nameof(AudioLibrarySO)).FirstOrDefault();
            return guid == null ? null : AssetDatabase.LoadAssetAtPath<AudioLibrarySO>(AssetDatabase.GUIDToAssetPath(guid));
        }

        /// <summary>value → clip. Empty list entries are included as null.</summary>
        public static Dictionary<int, AudioClip> ReadClips(AudioLibrarySO library, SoundEnumDefinition def)
        {
            var map = new Dictionary<int, AudioClip>();
            if (library == null) return map;

            var list = new SerializedObject(library).FindProperty(def.LibraryListField);
            for (int i = 0; i < list.arraySize; i++)
            {
                var element = list.GetArrayElementAtIndex(i);
                int value = element.FindPropertyRelative("type").intValue;
                var clip = element.FindPropertyRelative("clip").objectReferenceValue as AudioClip;
                // Runtime keeps the last duplicate (dictionary overwrite), so show the same.
                map[value] = clip;
            }
            return map;
        }

        public static void SetClips(AudioLibrarySO library, SoundEnumDefinition def, IEnumerable<(int value, AudioClip clip)> clips)
        {
            var so = new SerializedObject(library);
            var list = so.FindProperty(def.LibraryListField);

            foreach (var (value, clip) in clips)
            {
                SerializedProperty target = null;
                for (int i = 0; i < list.arraySize; i++)
                {
                    var element = list.GetArrayElementAtIndex(i);
                    if (element.FindPropertyRelative("type").intValue == value) target = element;
                }

                if (target == null)
                {
                    list.arraySize++;
                    target = list.GetArrayElementAtIndex(list.arraySize - 1);
                    target.FindPropertyRelative("type").intValue = value;
                }
                target.FindPropertyRelative("clip").objectReferenceValue = clip;
            }

            so.ApplyModifiedProperties();
            AssetDatabase.SaveAssetIfDirty(library);
        }
    }
}
