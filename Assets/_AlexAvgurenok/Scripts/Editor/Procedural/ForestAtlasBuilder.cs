using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Forest atlas: the ~43 Winter_pack PSX Lit materials of the forest kit collapse into a few shared materials
    /// (opaque / alpha-clip x 128 / 256 px). Run by ForestKitBuilder (IRON MAW/Railroad/Rebuild Forest Kit); idempotent.
    ///   Per material -> one palette entry (tint, vertex color strength, alpha-as-AO, snow, affine, wind shape, texture slice).
    ///   Per group (alpha clip, texture size) -> one Texture2DArray (Point, no mips, texture wrap kept) + one material
    ///   (PSX Lit, _PSX_ATLAS_UV2: the entry index rides in Mesh.uv3.x, so vertex alpha keeps the AO and RGB the wind weights).
    ///   Per mesh -> a copy with uv3 = entry of its submesh material. Per prefab -> a Prefab Variant with the new meshes and
    ///   materials. Colliders, LODGroups and the vendor-derived originals stay untouched.
    /// A prefab whose materials do not fit (pixel-lit mountains) keeps its original.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class ForestAtlasBuilder
    {
        public const string Folder = "Assets/_AlexAvgurenok/Materials&Textures/ForestAtlas";
        private const string PrefabFolder = "Assets/_AlexAvgurenok/Procedural/Railroad/ForestAtlas/Prefabs";
        private const string MeshFolder = "Assets/_AlexAvgurenok/Procedural/Railroad/ForestAtlas/Meshes";
        private const string PalettePath = Folder + "/T_ForestAtlasPalette.asset";
        private const string ShaderName = "IRON MAW/PSX Lit";
        private const int PaletteRows = 4;
        private const int MaxEntries = 256;
        private const int StripColumns = 8;

        /// <summary>Palette entry of one source material (what the shader reads, see PSXLitInput).</summary>
        private sealed class Entry
        {
            public Material Source;
            public string Group;
            public Texture2D Texture;
            public int Slice;
            public int Index;
        }

        /// <summary>One shared material: alpha-clip flag and texture size decide it (wrap and cull must agree inside).</summary>
        private sealed class Group
        {
            public string Name;
            public bool Clip;
            public int Size;
            public TextureWrapMode Wrap;
            public float Cull;
            public readonly List<Texture2D> Slices = new();
            public Material Template;
        }

        /// <summary>
        /// Source prefab -> atlas variant for every prefab whose materials fit; the others are not in the map.
        /// Call with the full kit list: entries and slices are assigned over all of it.
        /// </summary>
        public static Dictionary<GameObject, GameObject> Build(IReadOnlyList<GameObject> sources)
        {
            var result = new Dictionary<GameObject, GameObject>();
            var eligible = new List<GameObject>();
            var entries = new Dictionary<Material, Entry>();
            var groups = new Dictionary<string, Group>();

            foreach (GameObject source in sources)
            {
                if (!TryClassify(source, groups, entries, out string reason))
                {
                    Debug.Log($"[{nameof(ForestAtlasBuilder)}] {source.name} keeps its own materials: {reason}", source);
                    continue;
                }
                eligible.Add(source);
            }
            if (eligible.Count == 0) return result;

            List<Entry> ordered = entries.Values.OrderBy(e => AssetDatabase.GetAssetPath(e.Source), StringComparer.Ordinal).ToList();
            if (ordered.Count > MaxEntries)
            {
                Debug.LogError($"[{nameof(ForestAtlasBuilder)}] {ordered.Count} materials exceed the {MaxEntries}-entry palette: atlas skipped.");
                return result;
            }
            for (int i = 0; i < ordered.Count; i++) ordered[i].Index = i;

            EnsureFolders();
            Dictionary<string, Material> materials = WriteGroups(groups, ordered, out Texture2D palette);
            if (materials == null) return result;

            var meshes = new MeshCopies();
            foreach (GameObject source in eligible)
            {
                GameObject variant = WriteVariant(source, entries, materials, meshes);
                if (variant != null) result[source] = variant;
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"[{nameof(ForestAtlasBuilder)}] Forest atlas: {entries.Count} materials -> {materials.Count} " +
                      $"({string.Join(", ", materials.Keys)}), {meshes.Count} meshes, {result.Count}/{sources.Count} prefabs -> {Folder}.", palette);
            return result;
        }

        private static void EnsureFolders()
        {
            foreach (string folder in new[] { Folder, PrefabFolder, MeshFolder })
                Directory.CreateDirectory(Path.GetFullPath(folder));
            AssetDatabase.Refresh();
        }

        // Classification

        private static bool TryClassify(GameObject prefab, Dictionary<string, Group> groups, Dictionary<Material, Entry> entries, out string reason)
        {
            var found = new List<Material>();
            foreach (Renderer r in prefab.GetComponentsInChildren<Renderer>(true))
            {
                if (r is not MeshRenderer || !r.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null)
                {
                    reason = $"{r.name} is not a plain MeshRenderer with a mesh";
                    return false;
                }
                Material[] mats = r.sharedMaterials;
                if (mats.Length < filter.sharedMesh.subMeshCount)
                {
                    reason = $"{r.name} has fewer materials than submeshes";
                    return false;
                }
                foreach (Material m in mats.Take(filter.sharedMesh.subMeshCount))
                {
                    if (m == null) { reason = $"{r.name} has an empty material slot"; return false; }
                    if (!Fits(m, out reason)) return false;
                    found.Add(m);
                }
            }
            if (found.Count == 0) { reason = "no renderers"; return false; }

            var added = new List<(Material, Entry)>();
            foreach (Material m in found.Distinct())
            {
                if (entries.ContainsKey(m)) continue;
                if (!TryEntry(m, groups, out Entry entry, out reason)) return false;
                added.Add((m, entry));
            }
            foreach ((Material m, Entry e) in added) entries[m] = e;
            reason = null;
            return true;
        }

        /// <summary>Plain opaque or alpha-clip, vertex-lit PSX Lit surface with a square Texture2D: the only thing the atlas can express.</summary>
        private static bool Fits(Material m, out string reason)
        {
            reason = null;
            if (m.shader == null || m.shader.name != ShaderName) reason = $"{m.name} is not {ShaderName}";
            else if (m.GetFloat("_Surface") > 0.5f) reason = $"{m.name} is transparent";
            else if (m.GetFloat("_PSXLighting") > 0.5f) reason = $"{m.name} is pixel-lit (large flat surface)";
            else if (m.IsKeywordEnabled("_PSX_UNLIT") || m.IsKeywordEnabled("_EMISSION") || m.IsKeywordEnabled("_PSX_DECAL")
                     || m.IsKeywordEnabled("_PSX_WIRE") || m.IsKeywordEnabled("_NORMALMAP") || m.IsKeywordEnabled("_PSX_ATLAS")
                     || m.IsKeywordEnabled("_PSX_ATLAS_UV2") || m.IsKeywordEnabled("_PSX_SPECULAR")) reason = $"{m.name} uses unlit/emission/decal/wire/normal/specular";
            else if (m.GetTexture("_BaseMap") is not Texture2D tex || tex.width != tex.height) reason = $"{m.name} has no square Base Map";
            else if (m.GetTextureScale("_BaseMap") != Vector2.one || m.GetTextureOffset("_BaseMap") != Vector2.zero) reason = $"{m.name} has tiling/offset";
            return reason == null;
        }

        private static bool TryEntry(Material m, Dictionary<string, Group> groups, out Entry entry, out string reason)
        {
            entry = null;
            reason = null;
            var tex = (Texture2D)m.GetTexture("_BaseMap");
            bool clip = m.GetFloat("_AlphaClip") > 0.5f;
            string name = $"ForestAtlas_{(clip ? "Clip" : "Opaque")}_{tex.width}";
            if (!groups.TryGetValue(name, out Group group))
            {
                group = new Group { Name = name, Clip = clip, Size = tex.width, Wrap = tex.wrapMode, Cull = m.GetFloat("_Cull"), Template = m };
                groups.Add(name, group);
            }
            else if (group.Wrap != tex.wrapMode || !Mathf.Approximately(group.Cull, m.GetFloat("_Cull")))
            {
                reason = $"{m.name} has a different wrap/cull than {group.Template.name} (group {name})";
                return false;
            }
            if (!group.Slices.Contains(tex)) group.Slices.Add(tex);
            entry = new Entry { Source = m, Group = name, Texture = tex };
            return true;
        }

        // Textures, palette, materials

        private static Dictionary<string, Material> WriteGroups(Dictionary<string, Group> groups, List<Entry> ordered, out Texture2D palette)
        {
            palette = null;
            var materials = new Dictionary<string, Material>();
            foreach (Group group in groups.Values.OrderBy(g => g.Name, StringComparer.Ordinal))
            {
                group.Slices.Sort((a, b) => string.CompareOrdinal(AssetDatabase.GetAssetPath(a), AssetDatabase.GetAssetPath(b)));
                foreach (Entry e in ordered.Where(e => e.Group == group.Name)) e.Slice = group.Slices.IndexOf(e.Texture);
                Texture2DArray array = WriteArray(group);
                if (array == null) return null;
                materials[group.Name] = WriteMaterial(group, array);
            }
            palette = WritePalette(ordered);
            foreach (Material m in materials.Values) m.SetTexture("_AtlasPalette", palette);
            foreach (Material m in materials.Values) EditorUtility.SetDirty(m);
            return materials;
        }

        /// <summary>
        /// Slices as a strip PNG (compact in git, flipbook order: left to right, top to bottom) imported as an uncompressed
        /// Point array without mips: the same texels the source materials sample.
        /// </summary>
        private static Texture2DArray WriteArray(Group group)
        {
            string path = $"{Folder}/T_{group.Name}.png";
            int columns = Mathf.Min(StripColumns, group.Slices.Count);
            int rows = (group.Slices.Count + columns - 1) / columns;
            var strip = new Texture2D(group.Size * columns, group.Size * rows, TextureFormat.RGBA32, false, false);
            strip.SetPixels32(Enumerable.Repeat(new Color32(255, 0, 255, 255), strip.width * strip.height).ToArray());
            RenderTexture rt = RenderTexture.GetTemporary(group.Size, group.Size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            RenderTexture previous = RenderTexture.active;
            try
            {
                for (int i = 0; i < group.Slices.Count; i++)
                {
                    Texture2D src = group.Slices[i];
                    FilterMode filter = src.filterMode;
                    src.filterMode = FilterMode.Point;
                    Graphics.Blit(src, rt); // 1:1, same size: exact texels
                    src.filterMode = filter;
                    RenderTexture.active = rt;
                    strip.ReadPixels(new Rect(0, 0, group.Size, group.Size), (i % columns) * group.Size, strip.height - (i / columns + 1) * group.Size);
                }
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
            }
            strip.Apply();
            File.WriteAllBytes(path, strip.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(strip);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);

            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            var settings = new TextureImporterSettings();
            importer.ReadTextureSettings(settings);
            settings.textureShape = TextureImporterShape.Texture2DArray;
            settings.flipbookColumns = columns;
            settings.flipbookRows = rows;
            settings.filterMode = FilterMode.Point;
            settings.wrapMode = group.Wrap;
            settings.mipmapEnabled = false;
            settings.sRGBTexture = true;
            settings.alphaSource = TextureImporterAlphaSource.FromInput;
            settings.alphaIsTransparency = false; // alpha edges are already baked into the slices
            settings.readable = false;
            importer.SetTextureSettings(settings);
            importer.maxTextureSize = group.Size * Mathf.Max(columns, rows);
            importer.textureCompression = TextureImporterCompression.CompressedHQ;
            importer.SaveAndReimport();

            var array = AssetDatabase.LoadAssetAtPath<Texture2DArray>(path);
            if (array == null || array.depth < group.Slices.Count)
            {
                Debug.LogError($"[{nameof(ForestAtlasBuilder)}] {path} did not import as a {group.Slices.Count}-slice array (got {(array != null ? array.depth : 0)}).");
                return null;
            }
            return array;
        }

        /// <summary>Rows: 0 tint rgb + vertex color strength; 1 slice, snow, affine, alpha-as-AO; 2 wind trunk, stiffness, leaf, leaf speed; 3 leaf scale.</summary>
        private static Texture2D WritePalette(List<Entry> ordered)
        {
            var pixels = new Color[MaxEntries * PaletteRows];
            foreach (Entry e in ordered)
            {
                Material m = e.Source;
                bool vertexColor = m.GetFloat("_UseVertexColor") > 0.5f;
                bool wind = m.GetFloat("_WindEnabled") > 0.5f;
                Color tint = m.GetColor("_BaseColor").linear;
                pixels[e.Index] = new Color(tint.r, tint.g, tint.b, vertexColor ? m.GetFloat("_VertexColorStrength") : 0f);
                pixels[MaxEntries + e.Index] = new Color(e.Slice, m.GetFloat("_SnowEnabled") > 0.5f ? m.GetFloat("_SnowAmount") : 0f,
                    m.GetFloat("_AffineStrength"), vertexColor && m.GetFloat("_VertexColorAlphaAO") > 0.5f ? 1f : 0f);
                // No wind: amplitude 0 (weights from default-white vertex color then move nothing).
                pixels[2 * MaxEntries + e.Index] = wind
                    ? new Color(m.GetFloat("_WindTrunk"), m.GetFloat("_WindTrunkStiffness"), m.GetFloat("_WindLeaf"), m.GetFloat("_WindLeafSpeed"))
                    : new Color(0f, 1f, 0f, 1f);
                pixels[3 * MaxEntries + e.Index] = new Color(wind ? m.GetFloat("_WindLeafScale") : 1f, 0f, 0f, 0f);
            }
            var palette = new Texture2D(MaxEntries, PaletteRows, TextureFormat.RGBAHalf, false, true)
            {
                name = "T_ForestAtlasPalette", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
            };
            palette.SetPixels(pixels);
            palette.Apply(false, false);
            return SaveAsset(palette, PalettePath);
        }

        private static Material WriteMaterial(Group group, Texture2DArray array)
        {
            string path = $"{Folder}/{group.Name}.mat";
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(group.Template) { name = group.Name };
                AssetDatabase.CreateAsset(mat, path);
            }
            else
            {
                mat.CopyPropertiesFromMaterial(group.Template);
                mat.shader = group.Template.shader;
            }
            mat.SetTexture("_BaseMap", group.Slices[0]); // texel grid (light steps, shadow snap, affine clamp): same size as the slices
            mat.SetTextureScale("_BaseMap", Vector2.one);
            mat.SetTextureOffset("_BaseMap", Vector2.zero);
            mat.SetTexture("_AtlasArray", array);
            mat.SetFloat("_AtlasEnabled", 0f);
            mat.SetFloat("_AtlasUV2", 1f);
            mat.SetFloat("_UseVertexColor", 1f);
            mat.SetFloat("_VertexColorAlphaAO", 0f); // per entry in the palette
            mat.SetFloat("_WindEnabled", 1f);
            mat.SetFloat("_SnowEnabled", 1f);
            // Clip atlases hold the foliage: Ink Edges keeps only their contour (PSX Lit _InkFoliage).
            mat.SetFloat("_InkFoliage", group.Clip ? 1f : 0f);
            mat.enableInstancing = true; // drawn by ChunkScatterRenderer (RenderMeshInstanced)
            PSXMaterialConverter.SyncKeywords(mat);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        /// <summary>Creates the asset or overwrites it in place (GUID kept).</summary>
        private static T SaveAsset<T>(T fresh, string path) where T : UnityEngine.Object
        {
            var existing = AssetDatabase.LoadAssetAtPath<T>(path);
            if (existing == null)
            {
                AssetDatabase.CreateAsset(fresh, path);
                return fresh;
            }
            EditorUtility.CopySerialized(fresh, existing);
            UnityEngine.Object.DestroyImmediate(fresh);
            EditorUtility.SetDirty(existing);
            return existing;
        }

        // Meshes and prefabs

        private sealed class MeshCopies
        {
            private readonly Dictionary<string, Mesh> _byKey = new();
            private readonly HashSet<string> _names = new();
            public int Count => _byKey.Count;

            public Mesh Get(Mesh source, int[] entryPerSubmesh)
            {
                string key = $"{AssetDatabase.GetAssetPath(source)}|{source.name}|{string.Join(",", entryPerSubmesh)}";
                if (_byKey.TryGetValue(key, out Mesh copy)) return copy;
                string name = source.name;
                for (int n = 2; !_names.Add(name); n++) name = $"{source.name}_{n}";
                copy = SaveAsset(Copy(source, entryPerSubmesh, name), $"{MeshFolder}/{name}.asset");
                _byKey.Add(key, copy);
                return copy;
            }

            /// <summary>Same geometry, uv3.x = palette entry per vertex, vertex color always present (default white).</summary>
            private static Mesh Copy(Mesh src, int[] entryPerSubmesh, string name)
            {
                var vertices = new List<Vector3>();
                src.GetVertices(vertices);
                var normals = new List<Vector3>();
                src.GetNormals(normals);
                var tangents = new List<Vector4>();
                src.GetTangents(tangents);
                var uv0 = new List<Vector2>();
                src.GetUVs(0, uv0);
                var uv1 = new List<Vector2>();
                src.GetUVs(1, uv1);
                var colors = new List<Color32>();
                src.GetColors(colors);
                if (colors.Count != vertices.Count) colors = Enumerable.Repeat(new Color32(255, 255, 255, 255), vertices.Count).ToList();

                var entry = new Vector2[vertices.Count];
                var assigned = new bool[vertices.Count];
                var mesh = new Mesh { name = name, indexFormat = src.indexFormat };
                mesh.SetVertices(vertices);
                if (normals.Count == vertices.Count) mesh.SetNormals(normals);
                if (tangents.Count == vertices.Count) mesh.SetTangents(tangents);
                if (uv0.Count == vertices.Count) mesh.SetUVs(0, uv0);
                if (uv1.Count == vertices.Count) mesh.SetUVs(1, uv1);
                mesh.SetColors(colors);
                mesh.subMeshCount = src.subMeshCount;
                for (int s = 0; s < src.subMeshCount; s++)
                {
                    int[] indices = src.GetIndices(s);
                    foreach (int i in indices)
                    {
                        if (assigned[i] && entry[i].x != entryPerSubmesh[s])
                            throw new InvalidOperationException($"Mesh {src.name}: vertex {i} is shared by submeshes with different atlas entries.");
                        entry[i] = new Vector2(entryPerSubmesh[s], 0f);
                        assigned[i] = true;
                    }
                    mesh.SetIndices(indices, src.GetTopology(s), s, false);
                }
                mesh.SetUVs(2, entry);
                mesh.bounds = src.bounds;
                mesh.UploadMeshData(true);
                return mesh;
            }
        }

        private static GameObject WriteVariant(GameObject source, Dictionary<Material, Entry> entries, Dictionary<string, Material> materials, MeshCopies meshes)
        {
            string path = $"{PrefabFolder}/{source.name}.prefab";
            try
            {
                if (AssetDatabase.LoadAssetAtPath<GameObject>(path) == null)
                {
                    var instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
                    try { PrefabUtility.SaveAsPrefabAsset(instance, path); }
                    finally { UnityEngine.Object.DestroyImmediate(instance); }
                }
                MeshRenderer[] sourceRenderers = source.GetComponentsInChildren<MeshRenderer>(true);
                using (var scope = new PrefabUtility.EditPrefabContentsScope(path))
                {
                    MeshRenderer[] renderers = scope.prefabContentsRoot.GetComponentsInChildren<MeshRenderer>(true);
                    if (renderers.Length != sourceRenderers.Length)
                        throw new InvalidOperationException($"variant has {renderers.Length} renderers, source {sourceRenderers.Length}");
                    for (int i = 0; i < renderers.Length; i++)
                    {
                        Mesh mesh = sourceRenderers[i].GetComponent<MeshFilter>().sharedMesh;
                        Material[] original = sourceRenderers[i].sharedMaterials;
                        int[] perSubmesh = Enumerable.Range(0, mesh.subMeshCount).Select(s => entries[original[s]].Index).ToArray();
                        renderers[i].GetComponent<MeshFilter>().sharedMesh = meshes.Get(mesh, perSubmesh);
                        // Slots beyond the submeshes draw nothing; they get the first slot's material to stay valid.
                        renderers[i].sharedMaterials = original
                            .Select((_, s) => materials[entries[original[Mathf.Min(s, perSubmesh.Length - 1)]].Group]).ToArray();
                    }
                }
                return AssetDatabase.LoadAssetAtPath<GameObject>(path);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[{nameof(ForestAtlasBuilder)}] Atlas variant of {source.name} failed, the original stays in the kit: {ex}", source);
                return null;
            }
        }
    }
}
