using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace Avgurenok.Editor
{
    [CustomPropertyDrawer(typeof(SFXType))]
    internal sealed class SFXTypeDrawer : SoundEnumDrawer { protected override Type EnumType => typeof(SFXType); }

    [CustomPropertyDrawer(typeof(UISoundType))]
    internal sealed class UISoundTypeDrawer : SoundEnumDrawer { protected override Type EnumType => typeof(UISoundType); }

    [CustomPropertyDrawer(typeof(MusicType))]
    internal sealed class MusicTypeDrawer : SoundEnumDrawer { protected override Type EnumType => typeof(MusicType); }

    /// <summary>
    /// Replaces the flat hundred-entry enum list with a searchable [SoundGroup] tree (AdvancedDropdown).
    /// Works in the plain inspector, under Odin, and in arrays.
    /// </summary>
    internal abstract class SoundEnumDrawer : PropertyDrawer
    {
        protected abstract Type EnumType { get; }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            EditorGUI.BeginProperty(position, label, property);
            Rect field = EditorGUI.PrefixLabel(position, GUIUtility.GetControlID(FocusType.Passive), label);

            var serializedObject = property.serializedObject;
            string path = property.propertyPath;
            int? value = property.hasMultipleDifferentValues ? null : property.intValue;
            DrawButton(field, SoundEnumDefinition.For(EnumType), value, picked =>
            {
                serializedObject.Update();
                serializedObject.FindProperty(path).intValue = picked;
                serializedObject.ApplyModifiedProperties();
            });

            EditorGUI.EndProperty();
        }

        /// <summary>Dropdown button shared by the Unity and Odin drawers. A null value means mixed multi-object values.</summary>
        internal static void DrawButton(Rect field, SoundEnumDefinition def, int? value, Action<int> onPick)
        {
            SoundEnumEntry current = value.HasValue ? def.Find(value.Value) : null;
            GUIContent button;
            if (!value.HasValue) button = new GUIContent("—");
            else if (current == null) button = new GUIContent($"⚠ {value.Value} (not in {def.EnumType.Name})");
            else button = new GUIContent(current.Name, Tooltip(current));

            if (EditorGUI.DropdownButton(field, button, FocusType.Keyboard))
                new SoundEnumDropdown(def, current?.Value, onPick).Show(field);
        }

        internal static string Tooltip(SoundEnumEntry e)
        {
            string where = e.Group.Length > 0 ? e.Group : "(root)";
            return string.IsNullOrEmpty(e.Note) ? $"{where} · {e.Value}" : $"{where} · {e.Value}\n{e.Note}";
        }
    }

    internal sealed class SoundEnumDropdown : AdvancedDropdown
    {
        private sealed class Item : AdvancedDropdownItem
        {
            public readonly int Value;
            public Item(string name, int value) : base(name) => Value = value;
        }

        private readonly SoundEnumDefinition _def;
        private readonly int? _current;
        private readonly Action<int> _onPick;

        public SoundEnumDropdown(SoundEnumDefinition def, int? current, Action<int> onPick) : base(new AdvancedDropdownState())
        {
            _def = def;
            _current = current;
            _onPick = onPick;
            minimumSize = new Vector2(320f, 420f);
        }

        protected override AdvancedDropdownItem BuildRoot()
        {
            var root = new AdvancedDropdownItem(_def.EnumType.Name);
            var folders = new Dictionary<string, AdvancedDropdownItem> { [""] = root };

            // Root members (None) first, then folders; Entries are already sorted that way.
            foreach (var entry in _def.Entries)
            {
                string label = entry.Value == _current ? "✓ " + entry.Name : entry.Name;
                GetFolder(folders, entry.Group).AddChild(new Item(label, entry.Value));
            }
            return root;
        }

        private static AdvancedDropdownItem GetFolder(Dictionary<string, AdvancedDropdownItem> folders, string path)
        {
            if (folders.TryGetValue(path, out var folder)) return folder;

            int slash = path.LastIndexOf('/');
            var parent = GetFolder(folders, slash < 0 ? "" : path.Substring(0, slash));
            folder = new AdvancedDropdownItem(slash < 0 ? path : path.Substring(slash + 1));
            parent.AddChild(folder);
            folders[path] = folder;
            return folder;
        }

        protected override void ItemSelected(AdvancedDropdownItem item)
        {
            if (item is Item sound) _onPick(sound.Value);
        }
    }
}
