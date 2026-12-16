using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;
using VolumetricFogAndMist2;

namespace Avgurenok.Editor
{
    /// <summary>
    /// "Volumetric Fog Light" inspector: two fields plus a status line that says whether the fog really
    /// sees this light and, if not, why. Adds "Make Volumetric (Fog)" to the Light context menu.
    /// </summary>
    [CustomEditor(typeof(FogLightResponse))]
    [CanEditMultipleObjects]
    public sealed class FogLightResponseEditor : UnityEditor.Editor
    {
        private SerializedProperty _volumetric;
        private SerializedProperty _intensity;
        private SerializedProperty _shadows;

        private void OnEnable()
        {
            _volumetric = serializedObject.FindProperty("_volumetric");
            _intensity = serializedObject.FindProperty("_fogMultiplier");
            _shadows = serializedObject.FindProperty("_fogShadows");
        }

        public override bool RequiresConstantRepaint() => true;

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.PropertyField(_volumetric, new GUIContent("Volumetric",
                "The light glows in the Volumetric Fog. Off = the fog ignores this light (zero cost)."));
            using (new EditorGUI.DisabledScope(!_volumetric.boolValue && !_volumetric.hasMultipleDifferentValues))
            {
                EditorGUILayout.PropertyField(_intensity, new GUIContent("Fog Intensity",
                    "Strength of this light's glow in the fog. 1 = as the fog's Native Lights Multiplier gives. " +
                    "Lit surfaces are unaffected."));
                EditorGUILayout.PropertyField(_shadows, new GUIContent("Fog Shadows",
                    "Shadows cut the glow in the fog (needs Shadows on the Light). Off = cheaper; lit surfaces keep their shadows."));
            }
            serializedObject.ApplyModifiedProperties();

            if (targets.Length == 1) DrawStatus((FogLightResponse)target);
        }

        private static void DrawStatus(FogLightResponse r)
        {
            Light light = r.GetComponent<Light>();
            string problem = null;
            MessageType type = MessageType.Warning;

            if (!r.Volumetric) { problem = "Not volumetric: the fog ignores this light."; type = MessageType.Info; }
            else if (r.FogIntensity <= 0f) problem = "Fog Intensity is 0: no glow in the fog.";
            else if (light.type == LightType.Directional) problem = "Directional lights are not drawn by fog native lights.";
            else if (light.lightmapBakeType == LightmapBakeType.Baked) problem = "Baked light: the fog sees only realtime/mixed lights.";
            else if (!r.isActiveAndEnabled || !light.isActiveAndEnabled || light.intensity <= 0f)
            { problem = "Light is off (disabled, inactive or intensity 0): no glow until it turns on."; type = MessageType.Info; }

            VolumetricFog fog = Object.FindAnyObjectByType<VolumetricFog>(FindObjectsInactive.Include);
            if (problem == null && fog != null && !fog.enableNativeLights)
                problem = $"Fog '{fog.name}' has Native Lights OFF: no fog light glows.";

            if (problem == null && Application.isPlaying && !r.IsUploaded)
                problem = $"Over the limit of {FogLightResponse.MaxLights} fog lights in the frame: skipped.";

            if (problem != null)
            {
                EditorGUILayout.HelpBox(problem, type);
                return;
            }

            string shadows = light.shadows == LightShadows.None ? ""
                : r.FogShadows ? " Fog Shadows on: the fog samples its shadow map (costly)."
                : " Fog Shadows off: surfaces keep shadows, the fog skips them.";
            string fogNote = fog == null ? " No fog volume in the open scenes." : "";
            EditorGUILayout.HelpBox(
                $"Glows in the fog ({FogLightResponse.UploadedCount}/{FogLightResponse.MaxLights} fog lights in the last frame).{shadows}{fogNote}",
                MessageType.None);
        }

        [MenuItem("CONTEXT/Light/Make Volumetric (Fog)")]
        private static void MakeVolumetric(MenuCommand command)
        {
            var light = (Light)command.context;
            if (!light.TryGetComponent(out FogLightResponse r))
                r = Undo.AddComponent<FogLightResponse>(light.gameObject);
            Undo.RecordObject(r, "Make Volumetric (Fog)");
            r.Volumetric = true;
            EditorUtility.SetDirty(r);
        }

        [MenuItem("CONTEXT/Light/Make Volumetric (Fog)", true)]
        private static bool MakeVolumetricValidate(MenuCommand command) =>
            !((Light)command.context).TryGetComponent(out FogLightResponse r) || !r.Volumetric;
    }
}
