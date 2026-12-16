using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Builds Winter_pack, a PSX version of ANGRY MESH "Nature Pack - Winter Environment". The vendor
    /// asset is only read as a template, never modified.
    /// Pipeline: Blender scripts <c>E:\Programs\3d\Models\WinterPack\winterpack_textures.py</c> and
    /// <c>winterpack_meshes.py</c> write PNG/FBX (see the README there); this builder sets import settings
    /// and creates "IRON MAW/PSX Lit" materials and prefabs.
    /// Prefabs copy the vendor ones (colliders, hierarchy) with new meshes: vendor LOD0 is dropped, LOD1
    /// becomes LOD0, trees/bushes get a cross billboard LOD1, props have a single level. Thresholds come from the vendor.
    /// </summary>
    internal static class WinterPackBuilder
    {
        private const string MenuPath = "IRON MAW/Asset Pipeline/Winter Pack/Build Materials And Prefabs";
        private const string SourceRoot = "Assets/ANGRY MESH/Nature Pack - Winter Environment";
        private const string PackRoot = "Assets/_AlexAvgurenok/Winter_pack";
        private const string TexturesRoot = PackRoot + "/Textures";
        private const string ModelsRoot = PackRoot + "/Models";
        private const string MaterialsRoot = PackRoot + "/Materials";
        private const string PrefabsRoot = PackRoot + "/Prefabs";

        // Vendor prefab folders to port (Particles aren't PSX and aren't needed).
        private static readonly string[] PrefabFolders = { "Trees", "Props", "Rocks", "Background", "Grasses" };

        // Cutout (alpha-clip) texture groups: clamped, alpha from the PNG.
        private static readonly string[] CutoutGroups = { "/Billboards/", "/Grass/", "/T_Branch_" };

        [MenuItem(MenuPath)]
        private static void Build()
        {
            try
            {
                AssetDatabase.StartAssetEditing();
                ConfigureTextures();
                ConfigureModels();
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }
            AssetDatabase.Refresh();

            var materials = new Dictionary<Material, Material>();
            int prefabs = 0;
            foreach (string folder in PrefabFolders)
            {
                foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { $"{SourceRoot}/Prefabs/{folder}" }))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (BuildPrefab(path, folder, materials))
                        prefabs++;
                }
            }
            int ground = BuildGroundMaterials();
            AssetDatabase.SaveAssets();
            Debug.Log($"[WinterPack] {prefabs} prefabs, {materials.Count} materials, {ground} ground materials -> {PackRoot}");
        }

        private static void ConfigureTextures()
        {
            foreach (string guid in AssetDatabase.FindAssets("t:Texture2D", new[] { TexturesRoot }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (AssetImporter.GetAtPath(path) is not TextureImporter importer)
                    continue;

                bool cutout = CutoutGroups.Any(path.Contains);
                // Mips only for ground (shimmers at grazing angles); elsewhere they'd cost a third more web memory.
                bool mips = path.Contains("/Ground/");

                importer.textureType = TextureImporterType.Default;
                importer.sRGBTexture = true;
                importer.filterMode = FilterMode.Point;
                importer.mipmapEnabled = mips;
                importer.wrapMode = cutout ? TextureWrapMode.Clamp : TextureWrapMode.Repeat;
                importer.alphaSource = cutout ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None;
                importer.alphaIsTransparency = cutout;
                importer.npotScale = TextureImporterNPOTScale.None;
                importer.maxTextureSize = 256;
                // HQ (BC7/ASTC): plain DXT 4x4 blocks look like dirt on point-filtered 128 px textures; uncompressed costs 4x.
                importer.textureCompression = TextureImporterCompression.CompressedHQ;
                importer.SaveAndReimport();
            }
        }

        private static void ConfigureModels()
        {
            foreach (string guid in AssetDatabase.FindAssets("t:Model", new[] { ModelsRoot }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (AssetImporter.GetAtPath(path) is not ModelImporter importer)
                    continue;

                importer.materialImportMode = ModelImporterMaterialImportMode.None;
                importer.importNormals = ModelImporterNormals.Import;
                // PSX Lit has no normal map, so tangents would only waste memory.
                importer.importTangents = ModelImporterTangents.None;
                importer.importBlendShapes = false;
                importer.importVisibility = false;
                importer.importCameras = false;
                importer.importLights = false;
                importer.importAnimation = false;
                importer.animationType = ModelImporterAnimationType.None;
                importer.addCollider = false;
                importer.isReadable = false;
                importer.meshCompression = ModelImporterMeshCompression.Medium;
                importer.SaveAndReimport();
            }
        }

        private enum Kind { Bark, Branch, Billboard, Grass, Prop, Background }

        private static Kind KindOf(Material source)
        {
            string shader = source.shader.name;
            if (shader.Contains("Tree Bark")) return Kind.Bark;
            if (shader.Contains("Tree Leaf")) return Kind.Branch;
            if (shader.Contains("Tree Cross")) return Kind.Billboard;
            if (shader.Contains("Grass")) return Kind.Grass;
            return source.name.StartsWith("Mountain") ? Kind.Background : Kind.Prop;
        }

        private static Material ConvertMaterial(Material source, Dictionary<Material, Material> cache)
        {
            if (source == null)
                return null;
            if (cache.TryGetValue(source, out Material done))
                return done;

            Kind kind = KindOf(source);
            Texture2D texture = FindPackTexture(source);
            string path = $"{MaterialsRoot}/{kind}/M_{source.name}.mat";
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                material = new Material(Shader.Find(PSXMaterialConverter.PSXShaderName));
                AssetDatabase.CreateAsset(material, path);
            }

            material.SetTexture("_BaseMap", texture);
            // Vendor tint is dropped: our textures are already desaturated, lighting and LUT set the tone.
            material.SetColor("_BaseColor", Color.white);
            material.SetFloat("_UseNormalMap", 0f);

            bool cutout = kind is Kind.Branch or Kind.Billboard or Kind.Grass;
            material.SetFloat("_AlphaClip", cutout ? 1f : 0f);
            material.SetFloat("_Cutoff", 0.5f);
            // Ink Edges: leaf-on-leaf outlines dropped, only the contour stays (PSX Lit _InkFoliage).
            material.SetFloat("_InkFoliage", cutout ? 1f : 0f);
            material.SetFloat("_Cull", cutout ? (float)CullMode.Off : (float)CullMode.Back);
            // Mountains are huge triangles that vertex lighting can't light (see PSXMaterialConverter).
            material.SetFloat("_PSXLighting", kind == Kind.Background ? 1f : 0f);

            bool tree = kind is Kind.Bark or Kind.Branch;
            material.SetFloat("_UseVertexColor", tree ? 1f : 0f);
            material.SetFloat("_VertexColorAlphaAO", tree ? 1f : 0f);
            material.SetFloat("_VertexColorStrength", tree ? GetFloat(source, 0.5f, "_OcclusionStrength") : 1f);

            // Billboards and grass already have snow baked into their textures.
            bool snow = kind is Kind.Bark or Kind.Branch or Kind.Prop or Kind.Background;
            material.SetFloat("_SnowEnabled", snow ? 1f : 0f);
            material.SetFloat("_SnowBreakup", 0.6f);
            material.SetFloat("_SnowDither", 0.25f);
            material.SetFloat("_SnowAmount", kind switch
            {
                Kind.Bark => 0.4f,
                Kind.Background => 0.6f,
                _ => 0.5f,
            });

            // Wind comes from vendor material values; billboards and grass use a linear R weight.
            bool wind = kind is Kind.Bark or Kind.Branch or Kind.Billboard or Kind.Grass;
            material.SetFloat("_WindEnabled", wind ? 1f : 0f);
            switch (kind)
            {
                case Kind.Bark:
                case Kind.Branch:
                    material.SetFloat("_WindTrunk", GetFloat(source, 1f, "_WindTrunkAmplitude"));
                    material.SetFloat("_WindTrunkStiffness", GetFloat(source, 2f, "_WindTrunkStiffness"));
                    material.SetFloat("_WindLeaf", kind == Kind.Branch ? GetFloat(source, 1f, "_WindLeafAmplitude") : 0f);
                    material.SetFloat("_WindLeafSpeed", GetFloat(source, 2f, "_WindLeafSpeed"));
                    material.SetFloat("_WindLeafScale", GetFloat(source, 15f, "_WindLeafScale"));
                    break;
                case Kind.Billboard:
                    material.SetFloat("_WindTrunk", GetFloat(source, 1f, "_WindAmplitude"));
                    material.SetFloat("_WindTrunkStiffness", 1f);
                    material.SetFloat("_WindLeaf", 0f);
                    break;
                case Kind.Grass:
                    // The vendor's global grass amplitude was 0.5 vs 0.2 for trees.
                    material.SetFloat("_WindTrunk", 2.5f * GetFloat(source, 1f, "_WindAmplitude"));
                    material.SetFloat("_WindTrunkStiffness", 1f);
                    material.SetFloat("_WindLeaf", 0f);
                    break;
            }

            PSXMaterialConverter.SyncKeywords(material);
            EditorUtility.SetDirty(material);
            if (texture == null)
                Debug.LogWarning($"[WinterPack] '{source.name}': no pack texture found.", source);
            cache[source] = material;
            return material;
        }

        private static Texture2D FindPackTexture(Material source)
        {
            foreach (string property in new[] { "_MainTex", "_BaseAlbedoASmoothness" })
            {
                if (!source.HasProperty(property) || source.GetTexture(property) == null)
                    continue;
                string stem = Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(source.GetTexture(property)));
                string name = "T_" + stem.Replace("_Albedo", "");
                string guid = AssetDatabase.FindAssets($"{name} t:Texture2D", new[] { TexturesRoot })
                    .FirstOrDefault(g => Path.GetFileNameWithoutExtension(AssetDatabase.GUIDToAssetPath(g)) == name);
                if (guid != null)
                    return AssetDatabase.LoadAssetAtPath<Texture2D>(AssetDatabase.GUIDToAssetPath(guid));
            }
            return null;
        }

        private static float GetFloat(Material material, float fallback, string property) =>
            material.HasProperty(property) ? material.GetFloat(property) : fallback;

        private static int BuildGroundMaterials()
        {
            int count = 0;
            foreach (string guid in AssetDatabase.FindAssets("t:Texture2D", new[] { $"{TexturesRoot}/Ground" }))
            {
                var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(AssetDatabase.GUIDToAssetPath(guid));
                string path = $"{MaterialsRoot}/Ground/M_Ground_{texture.name.Substring(2)}.mat";
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (material == null)
                {
                    material = new Material(Shader.Find(PSXMaterialConverter.PSXShaderName));
                    AssetDatabase.CreateAsset(material, path);
                }
                material.SetTexture("_BaseMap", texture);
                // Ground is large planes: per-pixel lighting.
                material.SetFloat("_PSXLighting", 1f);
                PSXMaterialConverter.SyncKeywords(material);
                EditorUtility.SetDirty(material);
                count++;
            }
            return count;
        }

        private static bool BuildPrefab(string sourcePath, string folder, Dictionary<Material, Material> materials)
        {
            var source = AssetDatabase.LoadAssetAtPath<GameObject>(sourcePath);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
            try
            {
                PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);

                Dictionary<string, Mesh> packMeshes = null;
                var keep = new List<Renderer>();
                foreach (var filter in instance.GetComponentsInChildren<MeshFilter>(true))
                {
                    Mesh old = filter.sharedMesh;
                    packMeshes ??= LoadPackMeshes(old);
                    if (packMeshes == null)
                    {
                        Debug.LogWarning($"[WinterPack] {sourcePath}: no pack FBX for mesh '{old?.name}', skipped.");
                        return false;
                    }

                    var renderer = filter.GetComponent<MeshRenderer>();
                    Mesh mesh = MapMesh(old.name, packMeshes, forRenderer: true);
                    if (mesh == null)
                    {
                        // Drop vendor LOD0 (and props' LOD2).
                        if (filter.transform.childCount == 0 && filter.GetComponents<Component>().Length <= 3)
                            Object.DestroyImmediate(filter.gameObject);
                        else
                        {
                            Object.DestroyImmediate(renderer);
                            Object.DestroyImmediate(filter);
                        }
                        continue;
                    }

                    Bounds before = renderer.bounds;
                    Matrix4x4 oldToWorld = filter.transform.localToWorldMatrix;
                    Material[] oldMaterials = renderer.sharedMaterials;
                    AlignToPackMesh(filter.transform);
                    filter.sharedMesh = mesh;
                    renderer.sharedMaterials = MatchSubmeshes(old, oldToWorld, mesh, filter.transform.localToWorldMatrix)
                        .Select(j => ConvertMaterial(oldMaterials[Mathf.Min(j, oldMaterials.Length - 1)], materials))
                        .ToArray();
                    CheckBounds(sourcePath, before, renderer.bounds);
                    keep.Add(renderer);
                }

                foreach (var collider in instance.GetComponentsInChildren<MeshCollider>(true))
                {
                    if (collider.sharedMesh == null || packMeshes == null)
                        continue;
                    Mesh mesh = MapMesh(collider.sharedMesh.name, packMeshes, forRenderer: false);
                    if (mesh == null)
                    {
                        Debug.LogWarning($"[WinterPack] {sourcePath}: collider mesh '{collider.sharedMesh.name}' has no pack twin.");
                        continue;
                    }
                    AlignToPackMesh(collider.transform);
                    collider.sharedMesh = mesh;
                }

                RebuildLods(instance, keep);

                string outPath = $"{PrefabsRoot}/{folder}/{source.name}.prefab";
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                PrefabUtility.SaveAsPrefabAsset(instance, outPath);
                return true;
            }
            finally
            {
                Object.DestroyImmediate(instance);
            }
        }

        /// <summary>
        /// For each pack submesh, returns the vendor submesh (material slot) with the closest world bounds.
        /// Submesh order differs between the 3ds Max vendor FBX and Blender output; bark and canopy bounds differ reliably.
        /// </summary>
        private static int[] MatchSubmeshes(Mesh vendor, Matrix4x4 vendorToWorld, Mesh pack, Matrix4x4 packToWorld)
        {
            var result = new int[pack.subMeshCount];
            for (int i = 0; i < pack.subMeshCount; i++)
            {
                Bounds target = WorldBounds(pack.GetSubMesh(i).bounds, packToWorld);
                float best = float.MaxValue;
                for (int j = 0; j < vendor.subMeshCount; j++)
                {
                    Bounds candidate = WorldBounds(vendor.GetSubMesh(j).bounds, vendorToWorld);
                    float score = Vector3.Distance(target.center, candidate.center) + (target.size - candidate.size).magnitude;
                    if (score < best)
                    {
                        best = score;
                        result[i] = j;
                    }
                }
            }
            return result;
        }

        private static Bounds WorldBounds(Bounds local, Matrix4x4 toWorld)
        {
            var world = new Bounds(toWorld.MultiplyPoint3x4(local.center), Vector3.zero);
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 offset = Vector3.Scale(local.extents, new Vector3(
                    (corner & 1) == 0 ? -1f : 1f, (corner & 2) == 0 ? -1f : 1f, (corner & 4) == 0 ? -1f : 1f));
                world.Encapsulate(toWorld.MultiplyPoint3x4(local.center + offset));
            }
            return world;
        }

        /// <summary>All meshes of the pack FBX that should contain the vendor mesh's twin.</summary>
        private static Dictionary<string, Mesh> LoadPackMeshes(Mesh vendorMesh)
        {
            if (vendorMesh == null)
                return null;
            string asset = Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(vendorMesh));
            string guid = AssetDatabase.FindAssets($"{asset} t:Model", new[] { ModelsRoot })
                .FirstOrDefault(g => Path.GetFileNameWithoutExtension(AssetDatabase.GUIDToAssetPath(g)) == asset);
            if (guid == null)
                return null;
            return AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GUIDToAssetPath(guid))
                .OfType<Mesh>()
                .ToDictionary(m => m.name);
        }

        /// <summary>
        /// Maps a vendor mesh name to a pack mesh: LOD0 -> none, LOD1 -> LOD0, LOD2 -> LOD1 for vegetation.
        /// Props have no LOD1, so colliders that used LOD2 get LOD0.
        /// </summary>
        private static Mesh MapMesh(string vendorName, Dictionary<string, Mesh> pack, bool forRenderer)
        {
            if (pack.TryGetValue(vendorName, out Mesh same) && !vendorName.EndsWith("_LOD0") &&
                !vendorName.EndsWith("_LOD1") && !vendorName.EndsWith("_LOD2"))
                return same; // grass, *_COL

            int cut = vendorName.LastIndexOf("_LOD");
            if (cut < 0)
                return null;
            string stem = vendorName.Substring(0, cut);
            int lod = vendorName[cut + 4] - '0';

            if (lod == 0)
                return forRenderer ? null : pack.GetValueOrDefault(stem + "_LOD0");
            if (lod == 1)
                return pack.GetValueOrDefault(stem + "_LOD0");
            if (pack.TryGetValue(stem + "_LOD1", out Mesh far))
                return far;
            return forRenderer ? null : pack.GetValueOrDefault(stem + "_LOD0");
        }

        /// <summary>
        /// Vendor FBX nodes carry a -90° X rotation (3ds Max Z-up); pack FBX are already in Unity axes at unit scale.
        /// </summary>
        private static void AlignToPackMesh(Transform node)
        {
            node.localRotation = Quaternion.identity;
            node.localScale = Vector3.one;
        }

        private static void CheckBounds(string prefab, Bounds before, Bounds after)
        {
            float tolerance = Mathf.Max(0.15f, before.size.magnitude * 0.08f);
            if (Vector3.Distance(before.center, after.center) > tolerance ||
                (before.size - after.size).magnitude > tolerance * 2f)
                Debug.LogWarning($"[WinterPack] {prefab}: bounds moved {before.center}/{before.size} -> {after.center}/{after.size}");
        }

        private static void RebuildLods(GameObject instance, List<Renderer> renderers)
        {
            var group = instance.GetComponentInChildren<LODGroup>(true);
            if (group == null)
                return;

            LOD[] vendor = group.GetLODs();
            float cull = vendor.Length > 0 ? vendor[^1].screenRelativeTransitionHeight : 0.01f;
            Renderer[] near = renderers.Where(r => r.GetComponent<MeshFilter>().sharedMesh.name.EndsWith("_LOD0")).ToArray();
            Renderer[] far = renderers.Where(r => r.GetComponent<MeshFilter>().sharedMesh.name.EndsWith("_LOD1")).ToArray();

            LOD[] lods;
            if (far.Length > 0)
            {
                // The billboard kicks in where the vendor's LOD1 ended.
                float billboard = vendor.Length > 2 ? vendor[1].screenRelativeTransitionHeight : cull * 5f;
                lods = new[] { new LOD(billboard, near), new LOD(cull, far) };
            }
            else
            {
                lods = new[] { new LOD(cull, near.Length > 0 ? near : renderers.ToArray()) };
            }
            group.SetLODs(lods);
            group.RecalculateBounds();
        }
    }
}
