using Avgurenok.API;
using Sirenix.OdinInspector.Editor;
using Sirenix.Utilities.Editor;
using System;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    // Odin draws enums with its own EnumDrawer and never calls Unity PropertyDrawers, so the same
    // tree is hooked up here too. Priority is above EnumDrawer but below attribute drawers
    // (ValueDropdown etc.), so an explicit attribute on the field still wins.
    [DrawerPriority(0, 0, 2000)]
    internal sealed class SFXTypeOdinDrawer : SoundEnumOdinDrawer<SFXType> { }

    [DrawerPriority(0, 0, 2000)]
    internal sealed class UISoundTypeOdinDrawer : SoundEnumOdinDrawer<UISoundType> { }

    [DrawerPriority(0, 0, 2000)]
    internal sealed class MusicTypeOdinDrawer : SoundEnumOdinDrawer<MusicType> { }

    internal abstract class SoundEnumOdinDrawer<T> : OdinValueDrawer<T> where T : struct, Enum
    {
        // The pick arrives from the dropdown window outside of drawing, so apply it on the next inspector frame.
        private int? _picked;

        protected override void DrawPropertyLayout(GUIContent label)
        {
            if (_picked.HasValue)
            {
                ValueEntry.SmartValue = (T)Enum.ToObject(typeof(T), _picked.Value);
                _picked = null;
                GUI.changed = true;
            }

            Rect rect = EditorGUILayout.GetControlRect(label != null);
            if (label != null) rect = EditorGUI.PrefixLabel(rect, label);

            int? value = ValueEntry.ValueState == PropertyValueState.PrimitiveValueConflict
                ? null
                : Convert.ToInt32(ValueEntry.SmartValue);

            SoundEnumDrawer.DrawButton(rect, SoundEnumDefinition.For(typeof(T)), value, picked =>
            {
                _picked = picked;
                GUIHelper.RequestRepaint();
            });
        }
    }
}
