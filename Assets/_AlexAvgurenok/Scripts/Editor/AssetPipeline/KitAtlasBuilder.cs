using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Kit atlas: the locomotive, station kit and power line draw with three materials instead of ~60.
    ///   Collect: reads every FBX material slot of the three kits, turns each opaque PSX Lit material into a palette
    ///     entry (glow = unlit or emissive lamps/screens), records slot -> entry. Station and pylon go Pixel (fewer
    ///     draws per module), the locomotive keeps each material's Vertex/Pixel mode. Slots already on an atlas
    ///     material are kept, so collecting again after the re-export loses nothing.
    ///   Bake: texture strip -> Texture2DArray (one 256 px slice per texture, Point), palette texture (256 x 2 RGBAHalf),
    ///     IM_AtlasPixel / IM_AtlasVertex / IM_AtlasGlow, and kit_atlas.json for the Blender export
    ///     (im_decals.export_fbx atlas_kit=...: per face vertex alpha = entry, UV *= ST, slot -> atlas material).
    /// Not in the atlas: decals, glass, maw, wire, CRT, runtime-swapped distance lamps, the lit emissive headlamp and lamp glass.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class KitAtlasBuilder
    {
        public const string Folder = "Assets/_AlexAvgurenok/Materials&Textures/_Atlas";
        public const string AssetPath = "Assets/_AlexAvgurenok/Settings/Rendering/KitAtlas.asset";
        public const string StripPath = Folder + "/T_KitAtlas.png";
        public const string PalettePath = Folder + "/T_KitAtlasPalette.asset";
        public const string JsonPath = Folder + "/kit_atlas.json";
        public const string PixelMaterial = "IM_AtlasPixel";
        public const string VertexMaterial = "IM_AtlasVertex";
        public const string GlowMaterial = "IM_AtlasGlow";
        private const string MaterialTemplate = "Assets/_AlexAvgurenok/Materials&Textures/_station/IM_walls.mat";
        private const string WhitePath = "Assets/_AlexAvgurenok/Materials&Textures/Noise/Total_White.png";
        private const string LocoFbx = "Assets/_AlexAvgurenok/Models/LOCOMOTIVE_(Cowcatcher)/Cowcatcher.fbx";
        private const string PylonFbx = "Assets/_AlexAvgurenok/Models/PowerLine/PowerLine_Pylon.fbx";
        private const string StationFbxFolder = "Assets/_AlexAvgurenok/Models/Station/Kit_v2";
        private const string GroundSurfacesPath = "Assets/_AlexAvgurenok/Settings/Rendering/GroundSurfaceMaterials.asset";
        private const int SliceSize = 256;
        private const int StripColumns = 8;

        // Lit emissive parts that rely on the cab lighting, and lamps the distance panel swaps at runtime.
        private static readonly string[] Excluded = { "IM_Eye", "IM_Lamp_Glass" };
        private const string ExcludedPrefix = "IM_Distance";

        public static string MaterialName(KitAtlasMode mode) => mode switch
        {
            KitAtlasMode.Vertex => VertexMaterial,
            KitAtlasMode.Glow => GlowMaterial,
            _ => PixelMaterial,
        };

        public static bool IsAtlasMaterial(string name) => name is PixelMaterial or VertexMaterial or GlowMaterial;

        public static Material LoadMaterial(string name) => AssetDatabase.LoadAssetAtPath<Material>($"{Folder}/{name}.mat");

        /// <summary>IM_Atlas* names, and slots the atlas absorbed (kit = station / loco / pylon), resolve to an atlas material.</summary>
        public static bool TryGetAtlasMaterial(string kit, string slot, out Material material)
        {
            material = null;
            string name = null;
            if (IsAtlasMaterial(slot)) name = slot;
            else
            {
                var atlas = AssetDatabase.LoadAssetAtPath<KitAtlasSO>(AssetPath);
                KitAtlasSO.Slot s = atlas != null ? atlas.Slots.Find(x => x.Kit == kit && x.Name == slot) : null;
                if (s != null && s.Entry >= 0 && s.Entry < atlas.Entries.Count) name = MaterialName(atlas.Entries[s.Entry].Mode);
            }
            if (name == null) return false;
            material = LoadMaterial(name);
            if (material == null) Debug.LogError($"[{nameof(KitAtlasBuilder)}] {Folder}/{name}.mat is missing (run Kit Atlas/Bake).");
            return material != null;
        }

        /// <summary>
        /// After the atlas re-export: remap IM_Atlas* on the loco / pylon / station importers, drop the remaps of slots
        /// the atlas absorbed (no such slot in the FBX any more), then delete kit materials nothing references.
        /// </summary>
        [MenuItem("IRON MAW/Materials/Kit Atlas/Apply To Kit Importers")]
        public static void ApplyToImporters()
        {
            var atlas = AssetDatabase.LoadAssetAtPath<KitAtlasSO>(AssetPath);
            var paths = new List<(string Path, string Kit)> { (LocoFbx, "loco"), (PylonFbx, "pylon") };
            paths.AddRange(AssetDatabase.FindAssets("t:Model", new[] { StationFbxFolder }).Select(g => (AssetDatabase.GUIDToAssetPath(g), "station")));
            int changed = 0;
            foreach (var (path, kit) in paths)
            {
                if (AssetImporter.GetAtPath(path) is not ModelImporter importer) continue;
                var absorbed = new HashSet<string>(atlas.Slots.Where(s => s.Kit == kit).Select(s => s.Name));
                bool dirty = false;
                foreach (var p in importer.GetExternalObjectMap().Where(p => p.Key.type == typeof(Material)).ToList())
                {
                    if (!absorbed.Contains(p.Key.name)) continue;
                    importer.RemoveRemap(p.Key);
                    dirty = true;
                }
                foreach (KitAtlasMode mode in Enum.GetValues(typeof(KitAtlasMode)))
                {
                    Material mat = LoadMaterial(MaterialName(mode));
                    var id = new AssetImporter.SourceAssetIdentifier(typeof(Material), MaterialName(mode));
                    bool has = importer.GetExternalObjectMap().TryGetValue(id, out UnityEngine.Object cur) && cur == mat;
                    if (has || mat == null) continue;
                    importer.AddRemap(id, mat);
                    dirty = true;
                }
                if (!dirty) continue;
                importer.SaveAndReimport();
                changed++;
            }
            int deleted = DeleteUnusedKitMaterials();
            Debug.Log($"[{nameof(KitAtlasBuilder)}] Atlas remaps on {changed} importers, {deleted} unused kit materials deleted.");
        }

        private static readonly string[] KitMaterialFolders =
        {
            "Assets/_AlexAvgurenok/Materials&Textures/_LOCOMOTIVE_Cowcatcher",
            "Assets/_AlexAvgurenok/Materials&Textures/_station",
            "Assets/_AlexAvgurenok/Materials&Textures/_powerline",
        };

        // Read by builders / gameplay code by path or name, not through an asset reference.
        private static readonly string[] KeepByCode = { "IM_walls", "IM_Dark", "M_AltarCRT", "M_GroundHoleMask" };
        private const string KeepPrefix = "IM_Distance_";

        /// <summary>Deletes .mat files in the kit folders that no asset references and no builder reads by name.</summary>
        private static int DeleteUnusedKitMaterials()
        {
            var candidates = new HashSet<string>(AssetDatabase.FindAssets("t:Material", KitMaterialFolders).Select(AssetDatabase.GUIDToAssetPath));
            candidates.RemoveWhere(p =>
            {
                string n = Path.GetFileNameWithoutExtension(p);
                return KeepByCode.Contains(n) || n.StartsWith(KeepPrefix, StringComparison.Ordinal);
            });

            var used = new HashSet<string>();
            foreach (string asset in AssetDatabase.GetAllAssetPaths())
            {
                if (!asset.StartsWith("Assets/", StringComparison.Ordinal) || candidates.Contains(asset)) continue;
                string ext = Path.GetExtension(asset).ToLowerInvariant();
                if (ext is not (".prefab" or ".unity" or ".asset" or ".fbx" or ".mat")) continue;
                foreach (string dep in AssetDatabase.GetDependencies(asset, false))
                    if (candidates.Contains(dep)) used.Add(dep);
            }
            int deleted = 0;
            foreach (string path in candidates.Where(p => !used.Contains(p)).OrderBy(p => p, StringComparer.Ordinal))
            {
                if (AssetDatabase.DeleteAsset(path)) { deleted++; Debug.Log($"[{nameof(KitAtlasBuilder)}] Deleted unused {path}"); }
                else Debug.LogError($"[{nameof(KitAtlasBuilder)}] Could not delete {path}.");
            }
            return deleted;
        }

        [MenuItem("IRON MAW/Materials/Kit Atlas/Collect From Kit Materials")]
        public static void Collect()
        {
            KitAtlasSO atlas = LoadOrCreateAtlas();
            var byKey = new Dictionary<string, int>();
            for (int i = 0; i < atlas.Entries.Count; i++) byKey[atlas.Entries[i].Key] = i;
            // Glow entries are retired: their slots go back to their own materials on the next export.
            var slots = atlas.Slots.Where(s => s.Entry < 0 || s.Entry >= atlas.Entries.Count || atlas.Entries[s.Entry].Mode != KitAtlasMode.Glow)
                .ToDictionary(s => (s.Kit, s.Name));

            int added = 0;
            foreach (var (kit, slot, material) in KitSlots())
            {
                if (material == null || IsAtlasMaterial(material.name)) continue;
                KitAtlasMode? mode = Classify(material, kit);
                if (mode == null) continue;
                string key = $"{AssetDatabase.GetAssetPath(material)}|{mode}";
                if (!byKey.TryGetValue(key, out int index))
                {
                    if (atlas.Entries.Count >= KitAtlasSO.MaxEntries)
                    {
                        Debug.LogError($"[{nameof(KitAtlasBuilder)}] Palette full ({KitAtlasSO.MaxEntries}), {key} skipped.");
                        continue;
                    }
                    index = atlas.Entries.Count;
                    atlas.Entries.Add(new KitAtlasSO.Entry());
                    byKey[key] = index;
                    added++;
                }
                FillEntry(atlas.Entries[index], key, material, mode.Value);
                slots[(kit, slot)] = new KitAtlasSO.Slot { Kit = kit, Name = slot, Entry = index };
            }
            atlas.Slots = slots.Values.OrderBy(s => s.Kit, StringComparer.Ordinal).ThenBy(s => s.Name, StringComparer.Ordinal).ToList();
            EditorUtility.SetDirty(atlas);
            AssetDatabase.SaveAssetIfDirty(atlas);
            Debug.Log($"[{nameof(KitAtlasBuilder)}] Collected: {atlas.Entries.Count} entries ({added} new), {atlas.Slots.Count} slots.", atlas);
        }

        [MenuItem("IRON MAW/Materials/Kit Atlas/Bake")]
        public static void Bake()
        {
            KitAtlasSO atlas = AssetDatabase.LoadAssetAtPath<KitAtlasSO>(AssetPath);
            if (atlas == null || atlas.Entries.Count == 0)
            {
                Debug.LogError($"[{nameof(KitAtlasBuilder)}] {AssetPath} is missing or empty: run Collect first.");
                return;
            }
            List<Texture2D> slices = SliceTextures(atlas);
            Texture2DArray array = WriteStrip(slices);
            Texture2D palette = WritePalette(atlas);
            if (array == null || palette == null) return;
            EnsureMaterial(KitAtlasMode.Pixel, array, palette);
            EnsureMaterial(KitAtlasMode.Vertex, array, palette);
            WriteJson(atlas);
            WriteSurfaces(atlas);
            AssetDatabase.SaveAssets();
            Debug.Log($"[{nameof(KitAtlasBuilder)}] Baked {slices.Count} slices, {atlas.Entries.Count} entries -> {Folder}.", atlas);
        }

        private static KitAtlasSO LoadOrCreateAtlas()
        {
            if (!AssetDatabase.IsValidFolder(Folder))
                AssetDatabase.CreateFolder(Path.GetDirectoryName(Folder)!.Replace('\\', '/'), Path.GetFileName(Folder));
            var atlas = AssetDatabase.LoadAssetAtPath<KitAtlasSO>(AssetPath);
            if (atlas != null) return atlas;
            atlas = ScriptableObject.CreateInstance<KitAtlasSO>();
            AssetDatabase.CreateAsset(atlas, AssetPath);
            return atlas;
        }

        /// <summary>(kit, Blender slot name, Unity material it is remapped to) for the three kits.</summary>
        private static IEnumerable<(string Kit, string Slot, Material Material)> KitSlots()
        {
            foreach (var p in RemapsOf(LocoFbx)) yield return ("loco", p.Key, p.Value);
            foreach (var p in RemapsOf(PylonFbx)) yield return ("pylon", p.Key, p.Value);
            var station = new Dictionary<string, Material>();
            foreach (string guid in AssetDatabase.FindAssets("t:Model", new[] { StationFbxFolder }))
                foreach (var p in RemapsOf(AssetDatabase.GUIDToAssetPath(guid)))
                    station[p.Key] = p.Value;
            foreach (var p in station) yield return ("station", p.Key, p.Value);
        }

        private static Dictionary<string, Material> RemapsOf(string path)
        {
            if (AssetImporter.GetAtPath(path) is not ModelImporter importer)
            {
                Debug.LogError($"[{nameof(KitAtlasBuilder)}] No model importer at {path}.");
                return new Dictionary<string, Material>();
            }
            return importer.GetExternalObjectMap()
                .Where(p => p.Key.type == typeof(Material) && p.Value is Material)
                .ToDictionary(p => p.Key.name, p => (Material)p.Value);
        }

        private static KitAtlasMode? Classify(Material m, string kit)
        {
            if (m.shader == null || m.shader.name != "IRON MAW/PSX Lit") return null;
            if (m.renderQueue != (int)RenderQueue.Geometry) return null;
            if (m.IsKeywordEnabled("_ALPHATEST_ON") || m.IsKeywordEnabled("_PSX_DECAL") || m.IsKeywordEnabled("_PSX_WIRE")
                || m.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT")) return null;
            if (Excluded.Contains(m.name) || m.name.StartsWith(ExcludedPrefix, StringComparison.Ordinal)) return null;
            // Lamps, lit windows, screens and digit drums keep their own Unlit materials: few draws, exact look.
            if (m.IsKeywordEnabled("_PSX_UNLIT") || m.IsKeywordEnabled("_EMISSION")) return null;
            if (kit != "loco") return KitAtlasMode.Pixel; // static kits: one material per module beats Gouraud on props
            return m.IsKeywordEnabled("_PSXLIGHTING_PIXEL") ? KitAtlasMode.Pixel : KitAtlasMode.Vertex;
        }

        private static void FillEntry(KitAtlasSO.Entry e, string key, Material m, KitAtlasMode mode)
        {
            e.Key = key;
            e.Mode = mode;
            e.Texture = m.GetTexture("_BaseMap") as Texture2D;
            e.ST = m.GetVector("_BaseMap_ST");
            Color baseColor = m.GetColor("_BaseColor").linear;
            bool unlit = m.IsKeywordEnabled("_PSX_UNLIT");
            // A lit emissive surface (lit windows, the altar screen) glows with its emission color ([HDR]: stored linear).
            Color emission = m.GetColor("_EmissionColor");
            e.Tint = mode == KitAtlasMode.Glow && !unlit ? new Color(emission.r, emission.g, emission.b, 1f) : baseColor;
            e.VertexColor = m.IsKeywordEnabled("_VERTEXCOLOR_ON") ? m.GetFloat("_VertexColorStrength") : 0f;
            e.Snow = m.IsKeywordEnabled("_PSX_SNOW") ? m.GetFloat("_SnowAmount") : 0f;
            e.Affine = m.GetFloat("_AffineStrength");
            var surfaces = AssetDatabase.LoadAssetAtPath<Gameplay.GroundSurfaceMaterialsSO>(GroundSurfacesPath);
            e.Surface = surfaces != null && surfaces.TryGetSurface(m, out Gameplay.GroundSurface surface) ? (int)surface : -1;
        }

        /// <summary>Footsteps: atlas materials + surface per palette entry; the absorbed source materials leave the bindings.</summary>
        private static void WriteSurfaces(KitAtlasSO atlas)
        {
            var surfaces = AssetDatabase.LoadAssetAtPath<Gameplay.GroundSurfaceMaterialsSO>(GroundSurfacesPath);
            if (surfaces == null)
            {
                Debug.LogError($"[{nameof(KitAtlasBuilder)}] {GroundSurfacesPath} missing: atlas footsteps not bound.");
                return;
            }
            var mats = Enum.GetValues(typeof(KitAtlasMode)).Cast<KitAtlasMode>().Select(m => LoadMaterial(MaterialName(m))).Where(m => m != null).ToArray();
            int[] perEntry = atlas.Entries.Select(e => e.Surface).ToArray();
            var absorbed = new HashSet<Material>(atlas.Entries
                .Select(e => AssetDatabase.LoadAssetAtPath<Material>(e.Key.Split('|')[0])).Where(m => m != null));
            surfaces.EditorSetAtlas(mats, perEntry, absorbed);
            EditorUtility.SetDirty(surfaces);
            AssetDatabase.SaveAssetIfDirty(surfaces);
        }

        private static List<Texture2D> SliceTextures(KitAtlasSO atlas)
        {
            var white = AssetDatabase.LoadAssetAtPath<Texture2D>(WhitePath);
            var list = new List<Texture2D>();
            foreach (KitAtlasSO.Entry e in atlas.Entries)
            {
                Texture2D t = e.Texture != null ? e.Texture : white;
                if (!list.Contains(t)) list.Add(t);
            }
            return list;
        }

        public static int SliceOf(KitAtlasSO atlas, KitAtlasSO.Entry e)
        {
            var white = AssetDatabase.LoadAssetAtPath<Texture2D>(WhitePath);
            return SliceTextures(atlas).IndexOf(e.Texture != null ? e.Texture : white);
        }

        /// <summary>Slices left to right, top to bottom (Unity's flipbook order), each point-resampled to 256 px.</summary>
        private static Texture2DArray WriteStrip(List<Texture2D> slices)
        {
            int rows = (slices.Count + StripColumns - 1) / StripColumns;
            var strip = new Texture2D(SliceSize * StripColumns, SliceSize * rows, TextureFormat.RGBA32, false);
            strip.SetPixels32(Enumerable.Repeat(new Color32(255, 0, 255, 255), strip.width * strip.height).ToArray());
            RenderTexture rt = RenderTexture.GetTemporary(SliceSize, SliceSize, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            RenderTexture previous = RenderTexture.active;
            try
            {
                for (int i = 0; i < slices.Count; i++)
                {
                    Texture2D src = slices[i];
                    FilterMode filter = src.filterMode;
                    src.filterMode = FilterMode.Point;
                    Graphics.Blit(src, rt);
                    src.filterMode = filter;
                    RenderTexture.active = rt;
                    int x = (i % StripColumns) * SliceSize;
                    int y = strip.height - (i / StripColumns + 1) * SliceSize;
                    strip.ReadPixels(new Rect(0, 0, SliceSize, SliceSize), x, y);
                }
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
            }
            strip.Apply();
            File.WriteAllBytes(StripPath, strip.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(strip);
            AssetDatabase.ImportAsset(StripPath, ImportAssetOptions.ForceSynchronousImport);

            var importer = (TextureImporter)AssetImporter.GetAtPath(StripPath);
            var settings = new TextureImporterSettings();
            importer.ReadTextureSettings(settings);
            settings.textureShape = TextureImporterShape.Texture2DArray;
            settings.flipbookColumns = StripColumns;
            settings.flipbookRows = rows;
            settings.filterMode = FilterMode.Point;
            settings.wrapMode = TextureWrapMode.Repeat;
            settings.mipmapEnabled = true;
            settings.sRGBTexture = true;
            settings.alphaSource = TextureImporterAlphaSource.None;
            importer.SetTextureSettings(settings);
            importer.maxTextureSize = Mathf.Max(SliceSize * StripColumns, SliceSize * rows);
            importer.textureCompression = TextureImporterCompression.CompressedHQ;
            importer.SaveAndReimport();

            var array = AssetDatabase.LoadAssetAtPath<Texture2DArray>(StripPath);
            if (array == null || array.depth < slices.Count)
                Debug.LogError($"[{nameof(KitAtlasBuilder)}] {StripPath} did not import as a {slices.Count}-slice array (got {(array != null ? array.depth : 0)}).");
            return array;
        }

        /// <summary>Row 0 = tint rgb + vertex color strength, row 1 = slice, snow, affine. Updated in place (GUID kept).</summary>
        public static Texture2D WritePalette(KitAtlasSO atlas)
        {
            var palette = AssetDatabase.LoadAssetAtPath<Texture2D>(PalettePath);
            bool fresh = palette == null;
            if (fresh)
                palette = new Texture2D(KitAtlasSO.MaxEntries, 2, TextureFormat.RGBAHalf, false, true) { name = "T_KitAtlasPalette" };
            palette.filterMode = FilterMode.Point;
            palette.wrapMode = TextureWrapMode.Clamp;
            var pixels = new Color[KitAtlasSO.MaxEntries * 2];
            for (int i = 0; i < atlas.Entries.Count && i < KitAtlasSO.MaxEntries; i++)
            {
                KitAtlasSO.Entry e = atlas.Entries[i];
                pixels[i] = new Color(e.Tint.r, e.Tint.g, e.Tint.b, e.VertexColor);
                pixels[KitAtlasSO.MaxEntries + i] = new Color(SliceOf(atlas, e), e.Snow, e.Affine, 0f);
            }
            palette.SetPixels(pixels);
            palette.Apply(false, false);
            if (fresh)
            {
                if (!AssetDatabase.IsValidFolder(Folder)) LoadOrCreateAtlas();
                AssetDatabase.CreateAsset(palette, PalettePath);
            }
            else
            {
                EditorUtility.SetDirty(palette);
                AssetDatabase.SaveAssetIfDirty(palette);
            }
            return palette;
        }

        private static void EnsureMaterial(KitAtlasMode mode, Texture2DArray array, Texture2D palette)
        {
            string name = MaterialName(mode);
            string path = $"{Folder}/{name}.mat";
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                var template = AssetDatabase.LoadAssetAtPath<Material>(MaterialTemplate);
                if (template == null)
                {
                    Debug.LogError($"[{nameof(KitAtlasBuilder)}] Template {MaterialTemplate} missing: {name} not created.");
                    return;
                }
                mat = new Material(template) { name = name };
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(WhitePath)); // texel grid only: 256 px like the slices
            mat.SetTextureScale("_BaseMap", Vector2.one);
            mat.SetTextureOffset("_BaseMap", Vector2.zero);
            mat.SetColor("_BaseColor", Color.white);
            mat.SetTexture("_AtlasArray", array);
            mat.SetTexture("_AtlasPalette", palette);
            mat.SetFloat("_AtlasEnabled", 1f);
            mat.SetFloat("_UseVertexColor", 1f);
            mat.SetFloat("_VertexColorAlphaAO", 0f);
            mat.SetFloat("_UseNormalMap", 0f);
            mat.SetFloat("_EmissionEnabled", 0f);
            mat.SetFloat("_PSXLighting", mode == KitAtlasMode.Vertex ? 0f : 1f);
            bool glow = mode == KitAtlasMode.Glow;
            mat.SetFloat("_Unlit", glow ? 1f : 0f);
            mat.SetFloat("_SnowEnabled", glow ? 0f : 1f);
            mat.SetFloat("_SnowBreakup", 0.6f);
            mat.SetFloat("_SnowDither", 0.25f);
            mat.SetColor("_SnowColor", new Color(0.86f, 0.88f, 0.92f, 1f));
            mat.SetFloat("_DepthOffsetFactor", glow ? -1f : 0f); // lamps/windows sit 4 mm proud of their housings
            mat.SetFloat("_DepthOffsetUnits", glow ? -2f : 0f);
            PSXMaterialConverter.SyncKeywords(mat);
            EditorUtility.SetDirty(mat);
        }

        private static void WriteJson(KitAtlasSO atlas)
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append("{\n \"materials\": {");
            sb.Append(string.Join(", ", Enum.GetValues(typeof(KitAtlasMode)).Cast<KitAtlasMode>().Select(m => $"\"{m}\": \"{MaterialName(m)}\"")));
            sb.Append("},\n \"entries\": [\n");
            for (int i = 0; i < atlas.Entries.Count; i++)
            {
                KitAtlasSO.Entry e = atlas.Entries[i];
                sb.Append($"  {{\"index\": {i}, \"mode\": \"{e.Mode}\", \"st\": [{e.ST.x.ToString(inv)}, {e.ST.y.ToString(inv)}, {e.ST.z.ToString(inv)}, {e.ST.w.ToString(inv)}], \"key\": \"{e.Key}\"}}");
                sb.Append(i + 1 < atlas.Entries.Count ? ",\n" : "\n");
            }
            sb.Append(" ],\n \"slots\": {\n");
            var kits = atlas.Slots.GroupBy(s => s.Kit).ToList();
            for (int k = 0; k < kits.Count; k++)
            {
                sb.Append($"  \"{kits[k].Key}\": {{");
                sb.Append(string.Join(", ", kits[k].Select(s => $"\"{s.Name}\": {s.Entry}")));
                sb.Append(k + 1 < kits.Count ? "},\n" : "}\n");
            }
            sb.Append(" }\n}\n");
            File.WriteAllText(JsonPath, sb.ToString());
            AssetDatabase.ImportAsset(JsonPath);
        }
    }
}
