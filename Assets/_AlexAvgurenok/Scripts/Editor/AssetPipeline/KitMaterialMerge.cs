using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avgurenok.Gameplay;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Material merge for the locomotive, station kit and power line models: FBX material slots whose look is close
    /// enough to another material are remapped to that one ("canonical") instead of owning a .mat of their own.
    /// The Blender sources keep their slot names; only the Unity remap changes, so re-exports stay compatible.
    /// StationKitBuilder, PowerLineKitBuilder and LocomotiveSnowMaterials resolve slots through <see cref="TryGetCanonical"/>,
    /// so a rebuild never recreates a merged material.
    /// IRON MAW/Materials/Apply Kit Material Merge writes the remaps into every FBX of the three sets, drops the merged
    /// materials from GroundSurfaceMaterials and deletes their .mat files once nothing references them. Idempotent.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class KitMaterialMerge
    {
        public enum Kit { Locomotive, Station, PowerLine }

        private const string LocoMats = "Assets/_AlexAvgurenok/Materials&Textures/_LOCOMOTIVE_Cowcatcher/";
        private const string StationMats = "Assets/_AlexAvgurenok/Materials&Textures/_station/";
        private const string PowerLineMats = "Assets/_AlexAvgurenok/Materials&Textures/_powerline/";
        private const string LocoFbx = "Assets/_AlexAvgurenok/Models/LOCOMOTIVE_(Cowcatcher)/Cowcatcher.fbx";
        private const string StationFbxFolder = "Assets/_AlexAvgurenok/Models/Station/Kit_v2";
        private const string PowerLineFbx = "Assets/_AlexAvgurenok/Models/PowerLine/PowerLine_Pylon.fbx";
        private const string GroundSurfacesPath = "Assets/_AlexAvgurenok/Settings/Rendering/GroundSurfaceMaterials.asset";

        // Slot name -> canonical material path, per kit (slot names collide between kits: IM_Metal, IM_Decal).
        // Empty since the kit atlas (KitAtlasBuilder) absorbed every merged slot; add here only a merge of a material
        // that stays outside the atlas (decals, glass, special shaders).
        private static readonly Dictionary<Kit, Dictionary<string, string>> Aliases = new()
        {
            [Kit.Locomotive] = new Dictionary<string, string>(),
            [Kit.Station] = new Dictionary<string, string>(),
            [Kit.PowerLine] = new Dictionary<string, string>(),
        };

        // Unused leftovers to delete together with merged materials (paths).
        private static readonly string[] Orphans = Array.Empty<string>();

        public static string KitKey(Kit kit) => kit switch
        {
            Kit.Locomotive => "loco",
            Kit.PowerLine => "pylon",
            _ => "station",
        };

        /// <summary>
        /// Material a kit slot resolves to: an atlas material (IM_Atlas* slots, and old slots the kit atlas absorbed:
        /// they never get a .mat again), else a merge alias. False = the slot keeps its own material.
        /// </summary>
        public static bool TryGetCanonical(Kit kit, string slot, out Material material)
        {
            material = null;
            if (KitAtlasBuilder.TryGetAtlasMaterial(KitKey(kit), slot, out material)) return true;
            if (!Aliases[kit].TryGetValue(slot, out string path)) return false;
            material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
                Debug.LogError($"[{nameof(KitMaterialMerge)}] Canonical material {path} for slot {slot} ({kit}) is missing.");
            return material != null;
        }

        [MenuItem("IRON MAW/Materials/Apply Kit Material Merge")]
        public static void Apply()
        {
            int importers = 0;
            importers += RemapImporter(LocoFbx, Kit.Locomotive) ? 1 : 0;
            importers += RemapImporter(PowerLineFbx, Kit.PowerLine) ? 1 : 0;
            foreach (string guid in AssetDatabase.FindAssets("t:Model", new[] { StationFbxFolder }))
                importers += RemapImporter(AssetDatabase.GUIDToAssetPath(guid), Kit.Station) ? 1 : 0;

            var merged = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (kit, map) in Aliases)
                foreach (string slot in map.Keys)
                    merged.Add(MergedAssetPath(kit, slot));
            merged.UnionWith(Orphans);
            merged.RemoveWhere(p => AssetDatabase.LoadAssetAtPath<Material>(p) == null);

            DropFromGroundSurfaces(merged);
            int deleted = DeleteUnreferenced(merged);
            AssetDatabase.SaveAssets();
            Debug.Log($"[{nameof(KitMaterialMerge)}] Remapped {importers} FBX importers, deleted {deleted} merged materials.");
        }

        /// <summary>Where the merged slot's own material used to live (same folder rules as the builders).</summary>
        private static string MergedAssetPath(Kit kit, string slot) => kit switch
        {
            Kit.Locomotive => LocoMats + slot + ".mat",
            Kit.PowerLine => PowerLineMats + slot + ".mat",
            _ => StationMats + slot + ".mat",
        };

        private static bool RemapImporter(string path, Kit kit)
        {
            if (AssetImporter.GetAtPath(path) is not ModelImporter importer)
            {
                Debug.LogError($"[{nameof(KitMaterialMerge)}] No model importer at {path}.");
                return false;
            }

            Dictionary<string, UnityEngine.Object> current = importer.GetExternalObjectMap()
                .Where(p => p.Key.type == typeof(Material))
                .ToDictionary(p => p.Key.name, p => p.Value);
            bool changed = false;
            // Slots no renderer uses: drop the remap so the orphan .mat loses its last user (the FBX keeps a stub).
            foreach (var (slot, target) in current)
            {
                if (target == null || !Orphans.Contains(AssetDatabase.GetAssetPath(target))) continue;
                importer.RemoveRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), slot));
                changed = true;
            }
            foreach (var (slot, canonicalPath) in Aliases[kit])
            {
                if (!current.TryGetValue(slot, out UnityEngine.Object target)) continue;
                var canonical = AssetDatabase.LoadAssetAtPath<Material>(canonicalPath);
                if (canonical == null)
                {
                    Debug.LogError($"[{nameof(KitMaterialMerge)}] Canonical material {canonicalPath} is missing, {slot} on {path} left as is.");
                    continue;
                }
                if (target == canonical) continue;
                importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), slot), canonical);
                changed = true;
            }
            if (changed) importer.SaveAndReimport();
            return changed;
        }

        private static void DropFromGroundSurfaces(HashSet<string> merged)
        {
            var surfaces = AssetDatabase.LoadAssetAtPath<GroundSurfaceMaterialsSO>(GroundSurfacesPath);
            if (surfaces == null)
            {
                Debug.LogError($"[{nameof(KitMaterialMerge)}] {GroundSurfacesPath} is missing: footstep bindings not cleaned.");
                return;
            }
            var so = new SerializedObject(surfaces);
            SerializedProperty bindings = so.FindProperty("_bindings");
            for (int b = 0; b < bindings.arraySize; b++)
            {
                SerializedProperty list = bindings.GetArrayElementAtIndex(b).FindPropertyRelative("Materials");
                for (int i = list.arraySize - 1; i >= 0; i--)
                {
                    UnityEngine.Object mat = list.GetArrayElementAtIndex(i).objectReferenceValue;
                    if (mat != null && merged.Contains(AssetDatabase.GetAssetPath(mat)))
                    {
                        list.GetArrayElementAtIndex(i).objectReferenceValue = null;
                        list.DeleteArrayElementAtIndex(i);
                    }
                }
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssetIfDirty(surfaces); // the reference scan reads dependencies from disk
        }

        /// <summary>Deletes each merged material unless an asset under Assets/ still depends on it (that one is logged).</summary>
        private static int DeleteUnreferenced(HashSet<string> merged)
        {
            var referencedBy = new Dictionary<string, string>();
            foreach (string asset in AssetDatabase.GetAllAssetPaths())
            {
                if (!asset.StartsWith("Assets/", StringComparison.Ordinal) || merged.Contains(asset)) continue;
                string ext = Path.GetExtension(asset);
                if (ext is not (".prefab" or ".unity" or ".asset" or ".mat" or ".fbx" or ".controller" or ".playable")) continue;
                foreach (string dep in AssetDatabase.GetDependencies(asset, false))
                    if (merged.Contains(dep)) referencedBy.TryAdd(dep, asset);
            }

            int deleted = 0;
            foreach (string path in merged)
            {
                if (referencedBy.TryGetValue(path, out string user))
                {
                    Debug.LogError($"[{nameof(KitMaterialMerge)}] {path} is still referenced by {user}: not deleted.");
                    continue;
                }
                if (AssetDatabase.DeleteAsset(path)) deleted++;
                else Debug.LogError($"[{nameof(KitMaterialMerge)}] Could not delete {path}.");
            }
            return deleted;
        }
    }
}
