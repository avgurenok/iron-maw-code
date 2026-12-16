using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Inspector for "IRON MAW/Black Hole": regular properties plus an "Excluded Materials" list of
    /// materials the lens neither distorts nor smears into neighboring pixels.
    /// A shader can't reference materials, so the list lives in a material override tag (GUIDs joined by ';')
    /// and is enforced on the excluded side: they get _BlackHoleStencil = 4, their forward pass writes stencil
    /// bit 2, and BlackHoleDistortionFeature turns that into the mask the lens reads. Only shaders with that
    /// property support it (currently IRON MAW/PSX Lit).
    /// </summary>
    internal class BlackHoleShaderGUI : ShaderGUI
    {
        private const string ExcludedTag = "BlackHoleExcludedMaterials";
        private const string StencilProperty = "_BlackHoleStencil";
        private const float StencilExcluded = 4f;
        private const string BlackHoleShaderName = "IRON MAW/Black Hole";

        public override void OnGUI(MaterialEditor materialEditor, MaterialProperty[] properties)
        {
            base.OnGUI(materialEditor, properties);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Excluded Materials", EditorStyles.boldLabel);

            if (materialEditor.targets.Length != 1 || materialEditor.target is not Material blackHole)
            {
                EditorGUILayout.HelpBox("The exclusion list can only be edited on a single material.", MessageType.Info);
                return;
            }

            EditorGUILayout.HelpBox(
                "The lens won't distort objects with these materials or pull them into neighboring pixels' distortion " +
                "(e.g. the monster's body around the head). Works with the IRON MAW/PSX Lit shader.",
                MessageType.None);

            List<Material> excluded = ReadList(blackHole);
            Material toAdd = null;
            int toRemove = -1;

            for (int i = 0; i < excluded.Count; i++)
            {
                Material material = excluded[i];
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(true))
                        EditorGUILayout.ObjectField(material, typeof(Material), false);
                    if (GUILayout.Button("−", GUILayout.Width(24)))
                        toRemove = i;
                }

                if (material == null)
                    EditorGUILayout.HelpBox("Material was deleted from the project; remove this row.", MessageType.Warning);
                else if (!material.HasProperty(StencilProperty))
                    EditorGUILayout.HelpBox($"Shader \"{material.shader.name}\" can't be excluded from the lens " +
                                            "(requires IRON MAW/PSX Lit).", MessageType.Warning);
                else if (!Mathf.Approximately(material.GetFloat(StencilProperty), StencilExcluded))
                {
                    // Fix only on click: OnGUI runs every repaint and must not silently write other assets.
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.HelpBox("The material's exclusion flag was reset.", MessageType.Warning);
                        if (GUILayout.Button("Apply", GUILayout.Width(60)))
                            SetExcluded(material, true);
                    }
                }
            }

            Material picked = (Material)EditorGUILayout.ObjectField("Add", null, typeof(Material), false);
            if (picked != null && picked != blackHole && !excluded.Contains(picked))
                toAdd = picked;

            if (toAdd == null && toRemove < 0) return;

            Undo.RecordObject(blackHole, "Edit Black Hole Excluded Materials");
            if (toAdd != null)
            {
                excluded.Add(toAdd);
                SetExcluded(toAdd, true);
            }
            if (toRemove >= 0)
            {
                Material removed = excluded[toRemove];
                excluded.RemoveAt(toRemove);
                if (removed != null && !IsListedByOtherBlackHole(removed, blackHole))
                    SetExcluded(removed, false);
            }
            WriteList(blackHole, excluded);
        }

        private static List<Material> ReadList(Material blackHole)
        {
            string raw = blackHole.GetTag(ExcludedTag, false, string.Empty);
            return raw.Split(';', System.StringSplitOptions.RemoveEmptyEntries)
                      .Select(guid => AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid)))
                      .ToList();
        }

        private static void WriteList(Material blackHole, List<Material> excluded)
        {
            IEnumerable<string> guids = excluded
                .Where(material => material != null)
                .Select(material => AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(material)))
                .Where(guid => !string.IsNullOrEmpty(guid));
            blackHole.SetOverrideTag(ExcludedTag, string.Join(";", guids));
            EditorUtility.SetDirty(blackHole);
        }

        private static void SetExcluded(Material material, bool excluded)
        {
            if (!material.HasProperty(StencilProperty)) return;
            Undo.RecordObject(material, excluded ? "Exclude From Black Hole Lens" : "Include In Black Hole Lens");
            material.SetFloat(StencilProperty, excluded ? StencilExcluded : 0f);
            EditorUtility.SetDirty(material);
        }

        // A material may be listed by several black holes; only clear its flag if no other lists it.
        private static bool IsListedByOtherBlackHole(Material material, Material except)
        {
            string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(material));
            foreach (string matGuid in AssetDatabase.FindAssets("t:Material"))
            {
                var other = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(matGuid));
                if (other == null || other == except || other.shader == null || other.shader.name != BlackHoleShaderName)
                    continue;
                if (other.GetTag(ExcludedTag, false, string.Empty).Split(';').Contains(guid))
                    return true;
            }
            return false;
        }
    }
}
