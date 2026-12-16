using Avgurenok.API;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// DevLaunchSettings inspector: Infinite Restart requires an immediate start (Immediate Start Game,
    /// or Offline Netcode, which implies it), so the toggle is grayed out without one.
    /// </summary>
    [CustomEditor(typeof(DevLaunchSettingsSO))]
    public class DevLaunchSettingsEditor : UnityEditor.Editor
    {
        private const string ImmediateStartField = "_immediateStartGameplayScene";
        private const string InfiniteRestartField = "_infiniteRestart";

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            bool immediateStart = serializedObject.FindProperty(ImmediateStartField).boolValue;

            SerializedProperty property = serializedObject.GetIterator();
            for (bool enterChildren = true; property.NextVisible(enterChildren); enterChildren = false)
            {
                if (property.propertyPath == "m_Script")
                {
                    using (new EditorGUI.DisabledScope(true))
                        EditorGUILayout.PropertyField(property);
                    continue;
                }

                if (property.propertyPath == InfiniteRestartField)
                {
                    using (new EditorGUI.DisabledScope(!immediateStart))
                        EditorGUILayout.PropertyField(property);
                    if (!immediateStart)
                        EditorGUILayout.HelpBox("Infinite Restart only works together with Immediate Start Game.", MessageType.None);
                    continue;
                }

                EditorGUILayout.PropertyField(property, true);
            }

            serializedObject.ApplyModifiedProperties();
        }
    }
}
