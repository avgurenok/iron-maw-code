using System.Collections.Generic;
using System.Linq;
using Avgurenok.Editor;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Locomotive snow. The model decides which faces are snowy: Blender
/// (<c>E:\Programs\3d\Models\Cowcatcher\cowcatcher33_snow.py</c>, GN "IM_SnowCover") assigns
/// <c>&lt;Base&gt;_Snow</c> to sky-facing faces, and PSX Lit draws the snow per texel on them.
/// This step creates, for each FBX material ending in _Snow, a Snow-enabled copy of the base
/// material and remaps the importer to it. Re-running refreshes copies from the base but keeps
/// hand-tuned snow parameters. Run after each new model, before Rebuild Locomotive Rig.
/// </summary>
public static class LocomotiveSnowMaterials
{
    private const string FbxPath = "Assets/_AlexAvgurenok/Models/LOCOMOTIVE_(Cowcatcher)/Cowcatcher.fbx";
    private const string SnowSuffix = "_Snow";

    // Snow parameters preserved when the copy is refreshed from the base material.
    private static readonly string[] SnowFloats = { "_SnowAmount", "_SnowBreakup", "_SnowDither" };

    [MenuItem("IRON MAW/Train/Sync Locomotive Snow Materials")]
    public static void Sync()
    {
        var importer = (ModelImporter)AssetImporter.GetAtPath(FbxPath);
        Dictionary<string, Material> remaps = importer.GetExternalObjectMap()
            .Where(p => p.Key.type == typeof(Material))
            .ToDictionary(p => p.Key.name, p => p.Value as Material);

        // Renderer materials carry the FBX names both before (embedded stubs) and after remap (our copies).
        string[] snowNames = AssetDatabase.LoadAssetAtPath<GameObject>(FbxPath)
            .GetComponentsInChildren<Renderer>(true)
            .SelectMany(r => r.sharedMaterials)
            .Where(m => m != null)
            .Select(m => m.name)
            .Where(n => n.EndsWith(SnowSuffix))
            .Distinct()
            .ToArray();

        int made = 0;
        foreach (string snowName in snowNames)
        {
            if (KitMaterialMerge.TryGetCanonical(KitMaterialMerge.Kit.Locomotive, snowName, out Material merged))
            {
                importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), snowName), merged);
                continue;
            }
            string baseName = snowName.Substring(0, snowName.Length - SnowSuffix.Length);
            if (!remaps.TryGetValue(baseName, out Material baseMaterial) || baseMaterial == null)
            {
                Debug.LogWarning($"[LocomotiveSnow] '{snowName}': base material '{baseName}' is not remapped, skipped.");
                continue;
            }

            string basePath = AssetDatabase.GetAssetPath(baseMaterial);
            string path = $"{System.IO.Path.GetDirectoryName(basePath)}/{snowName}.mat".Replace('\\', '/');
            var snow = AssetDatabase.LoadAssetAtPath<Material>(path);
            bool fresh = snow == null;
            if (fresh)
            {
                snow = new Material(baseMaterial) { name = snowName };
                AssetDatabase.CreateAsset(snow, path);
                made++;
            }

            var kept = SnowFloats.ToDictionary(p => p, p => snow.GetFloat(p));
            Color keptColor = snow.GetColor("_SnowColor");
            snow.CopyPropertiesFromMaterial(baseMaterial);
            snow.SetFloat("_SnowEnabled", 1f);
            if (fresh)
            {
                // Faces are pre-selected by the model, so start heavy; the shader only breaks up the edge.
                snow.SetFloat("_SnowAmount", 0.65f);
                snow.SetFloat("_SnowBreakup", 0.6f);
                snow.SetFloat("_SnowDither", 0.25f);
                snow.SetColor("_SnowColor", new Color(0.86f, 0.88f, 0.92f, 1f));
            }
            else
            {
                foreach (var pair in kept)
                    snow.SetFloat(pair.Key, pair.Value);
                snow.SetColor("_SnowColor", keptColor);
            }
            PSXMaterialConverter.SyncKeywords(snow);
            EditorUtility.SetDirty(snow);

            importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), snowName), snow);
        }

        AssetDatabase.SaveAssets();
        importer.SaveAndReimport();
        Debug.Log($"[LocomotiveSnow] {snowNames.Length} snow materials ({made} new) remapped on {FbxPath}.");
    }
}
