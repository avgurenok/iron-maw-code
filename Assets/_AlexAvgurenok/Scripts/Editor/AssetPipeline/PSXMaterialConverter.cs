using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Converts URP Lit / Simple Lit materials to "IRON MAW/PSX Lit".
    /// Shared property names (_BaseMap, _BaseColor, _Cutoff, _Emission*, _Cull, _AlphaClip, _ReceiveShadows)
    /// carry over on shader swap; this only syncs state URP stores as keywords and sets the PSX keywords the
    /// inspector would normally set. Normal maps carry over (Pixel mode only); metallic/smoothness/AO are
    /// dropped on purpose since the night scene has black ambient.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal static class PSXMaterialConverter
    {
        public const string PSXShaderName = "IRON MAW/PSX Lit";

        // The original shader name lives in the material so revert doesn't depend on git checkout
        // (which would wipe uncommitted material edits).
        private const string OriginalShaderTag = "PSXOriginalShader";
        private const string MenuRoot = "IRON MAW/Asset Pipeline/PSX Materials/";

        // "Coarse" triangle area and the area fraction above which vertex lighting breaks down. Measured in the
        // train car: walls/floor 40-46 m cubes (fraction 1.0), pack props 0.0-0.1; a ~1.4 m quad still holds Gouraud.
        private const float CoarseTriangleArea = 1.0f;
        private const float CoarseAreaFractionForPixel = 0.3f;

        // Properties that define this specific asset rather than PSX style; reset to defaults keeps them
        // (cutouts, lamp emission, two-sidedness, vertex colors). Textures are never reset.
        private static readonly HashSet<string> SurfaceIdentityProperties = new()
        {
            "_BaseColor", "_AlphaClip", "_Cutoff", "_Cull",
            "_Surface", "_Blend", "_QueueOffset",
            "_UseVertexColor", "_VertexColorStrength",
            "_UseNormalMap", "_BumpScale",
            "_EmissionEnabled", "_EmissionColor",
            // Black hole lens exclusion is a per-object decision, not a style setting.
            "_BlackHoleStencil",
            // Altar well holes: only ground/ice materials are cut (EconomySetupBuilder).
            "_GroundHoleComp",
        };

        private const string UrpUnlitShaderName = "Universal Render Pipeline/Unlit";

        private static readonly HashSet<string> ConvertibleShaders = new()
        {
            "Universal Render Pipeline/Lit",
            "Universal Render Pipeline/Simple Lit",
            "Universal Render Pipeline/Complex Lit",
            // -> PSX Unlit without shadow casting (URP Unlit has no ShadowCaster pass). Keeps stock URP shaders out of
            // the build: each one is an extra shader + Web compile for a handful of materials.
            UrpUnlitShaderName,
        };

        [MenuItem(MenuRoot + "Convert Selected To PSX Lit", false, 200)]
        private static void ConvertSelected()
        {
            Material[] materials = CollectSelectedMaterials();
            Material[] converted = materials.Where(Convert).ToArray();
            AutoPickLightingMode(converted);
            AssetDatabase.SaveAssets();
            Debug.Log($"[PSXMaterialConverter] Converted {converted.Length} of {materials.Length} selected material(s).");
        }

        [MenuItem(MenuRoot + "Convert Selected To PSX Lit (Reset To Defaults)", false, 200)]
        private static void ConvertSelectedWithDefaults()
        {
            Material[] materials = CollectSelectedMaterials();
            foreach (Material material in materials)
                Convert(material);

            Material[] psx = materials.Where(m => m != null && m.shader.name == PSXShaderName).ToArray();
            foreach (Material material in psx)
                ResetToShaderDefaults(material);

            // Reset put _PSXLighting back to Vertex; re-pick it from mesh density.
            AutoPickLightingMode(psx);
            AssetDatabase.SaveAssets();
            Debug.Log($"[PSXMaterialConverter] {psx.Length} of {materials.Length} selected material(s) are PSX Lit with default settings.");
        }

        [MenuItem(MenuRoot + "Convert Selected To PSX Lit (Reset To Defaults)", true)]
        private static bool ConvertSelectedWithDefaultsValidate() => CollectSelectedMaterials().Length > 0;

        [MenuItem(MenuRoot + "Auto-Pick PSX Lighting Mode For Selected", false, 202)]
        private static void AutoPickSelected()
        {
            AutoPickLightingMode(CollectSelectedMaterials());
            AssetDatabase.SaveAssets();
        }

        [MenuItem(MenuRoot + "Auto-Pick PSX Lighting Mode For Selected", true)]
        private static bool AutoPickSelectedValidate() => CollectSelectedMaterials().Length > 0;

        /// <summary>
        /// Picks Vertex or Pixel lighting from mesh density: the fraction of the material's surface area in loaded
        /// scenes covered by triangles larger than <see cref="CoarseTriangleArea"/> m². Gouraud smears lamps across
        /// big faces. Materials not used in loaded scenes are left untouched.
        /// </summary>
        public static void AutoPickLightingMode(IEnumerable<Material> materials)
        {
            var targets = new HashSet<Material>(materials.Where(m => m != null && m.shader.name == PSXShaderName));
            if (targets.Count == 0)
                return;

            var coarseArea = new Dictionary<Material, double>();
            var totalArea = new Dictionary<Material, double>();
            var vertexCache = new Dictionary<Mesh, Vector3[]>();

            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                Scene scene = SceneManager.GetSceneAt(s);
                if (!scene.isLoaded)
                    continue;

                foreach (GameObject root in scene.GetRootGameObjects())
                foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
                    AccumulateTriangleAreas(renderer, targets, vertexCache, coarseArea, totalArea);
            }

            foreach (Material material in targets)
            {
                if (!totalArea.TryGetValue(material, out double total) || total <= 0.0)
                {
                    Debug.Log($"[PSXMaterialConverter] '{material.name}': not used in loaded scenes, mode left as is.", material);
                    continue;
                }

                float fraction = (float)(coarseArea.GetValueOrDefault(material) / total);
                bool pixel = fraction > CoarseAreaFractionForPixel;
                Undo.RecordObject(material, "Auto-Pick PSX Lighting Mode");
                material.SetFloat("_PSXLighting", pixel ? 1f : 0f);
                SyncKeywords(material);
                EditorUtility.SetDirty(material);
                Debug.Log($"[PSXMaterialConverter] '{material.name}': {fraction:P0} of area in triangles > " +
                          $"{CoarseTriangleArea} m² -> {(pixel ? "Pixel" : "Vertex")}.", material);
            }
        }

        private static void AccumulateTriangleAreas(Renderer renderer, HashSet<Material> targets,
                                                    Dictionary<Mesh, Vector3[]> vertexCache,
                                                    Dictionary<Material, double> coarseArea,
                                                    Dictionary<Material, double> totalArea)
        {
            Mesh mesh = renderer switch
            {
                MeshRenderer => renderer.GetComponent<MeshFilter>()?.sharedMesh,
                SkinnedMeshRenderer skinned => skinned.sharedMesh,
                _ => null,
            };
            if (mesh == null)
                return;

            Material[] shared = renderer.sharedMaterials;
            Matrix4x4 toWorld = renderer.transform.localToWorldMatrix;
            if (!vertexCache.TryGetValue(mesh, out Vector3[] vertices))
                vertexCache[mesh] = vertices = mesh.vertices;

            for (int sub = 0; sub < mesh.subMeshCount && sub < shared.Length; sub++)
            {
                Material material = shared[sub];
                if (material == null || !targets.Contains(material))
                    continue;

                int[] triangles = mesh.GetTriangles(sub);
                double coarse = 0.0, total = 0.0;
                for (int t = 0; t < triangles.Length; t += 3)
                {
                    Vector3 a = toWorld.MultiplyPoint3x4(vertices[triangles[t]]);
                    Vector3 b = toWorld.MultiplyPoint3x4(vertices[triangles[t + 1]]);
                    Vector3 c = toWorld.MultiplyPoint3x4(vertices[triangles[t + 2]]);
                    float area = 0.5f * Vector3.Cross(b - a, c - a).magnitude;
                    total += area;
                    if (area > CoarseTriangleArea)
                        coarse += area;
                }

                coarseArea[material] = coarseArea.GetValueOrDefault(material) + coarse;
                totalArea[material] = totalArea.GetValueOrDefault(material) + total;
            }
        }

        [MenuItem(MenuRoot + "Convert Selected To PSX Lit", true)]
        private static bool ConvertSelectedValidate() => CollectSelectedMaterials().Length > 0;

        [MenuItem(MenuRoot + "Revert Selected From PSX Lit", false, 201)]
        private static void RevertSelected()
        {
            Material[] materials = CollectSelectedMaterials();
            int reverted = materials.Count(m => Revert(m));
            AssetDatabase.SaveAssets();
            Debug.Log($"[PSXMaterialConverter] Reverted {reverted} of {materials.Length} selected material(s).");
        }

        [MenuItem(MenuRoot + "Revert Selected From PSX Lit", true)]
        private static bool RevertSelectedValidate() => CollectSelectedMaterials().Length > 0;

        /// <summary>
        /// Selected material assets plus materials of renderers on selected objects and their children.
        /// </summary>
        private static Material[] CollectSelectedMaterials()
        {
            var result = new HashSet<Material>();
            foreach (Object obj in Selection.objects)
            {
                if (obj is Material material)
                    result.Add(material);
                else if (obj is GameObject go)
                    foreach (Renderer renderer in go.GetComponentsInChildren<Renderer>(true))
                        foreach (Material shared in renderer.sharedMaterials)
                            if (shared != null)
                                result.Add(shared);
            }
            return result.ToArray();
        }

        /// <returns>True if the material was converted.</returns>
        public static bool Convert(Material material)
        {
            if (material == null || !ConvertibleShaders.Contains(material.shader.name))
                return false;

            Shader psx = Shader.Find(PSXShaderName);
            if (psx == null)
            {
                Debug.LogError($"[PSXMaterialConverter] Shader '{PSXShaderName}' not found.");
                return false;
            }

            // Read URP keywords before the shader swap; Unity clears keywords the new shader doesn't declare.
            bool alphaClip = material.IsKeywordEnabled("_ALPHATEST_ON");
            bool emission = material.IsKeywordEnabled("_EMISSION")
                            && material.HasColor("_EmissionColor")
                            && material.GetColor("_EmissionColor").maxColorComponent > 0f;
            bool receiveShadows = !material.IsKeywordEnabled("_RECEIVE_SHADOWS_OFF");
            bool normalMap = material.IsKeywordEnabled("_NORMALMAP")
                             && material.HasTexture("_BumpMap") && material.GetTexture("_BumpMap") != null;
            string originalShader = material.shader.name;

            Undo.RecordObject(material, "Convert To PSX Lit");
            material.shader = psx;
            material.SetOverrideTag(OriginalShaderTag, originalShader);

            material.SetFloat("_AlphaClip", alphaClip ? 1f : 0f);
            material.SetFloat("_EmissionEnabled", emission ? 1f : 0f);
            material.SetFloat("_ReceiveShadows", receiveShadows ? 1f : 0f);
            material.SetFloat("_UseNormalMap", normalMap ? 1f : 0f);
            if (originalShader == UrpUnlitShaderName)
            {
                material.SetFloat("_Unlit", 1f);
                material.SetFloat("_CastShadows", 0f);
            }
            // _Surface/_Blend match URP Lit by name and value; SyncKeywords derives blending and queue from them.
            SyncKeywords(material);
            EditorUtility.SetDirty(material);
            return true;
        }

        /// <summary>
        /// Restores the original shader. Lossless: Unity keeps URP properties after a shader swap and their
        /// keywords in m_InvalidKeywords become valid again.
        /// </summary>
        /// <param name="fallbackShaderName">Shader for materials converted before the tag existed.</param>
        public static bool Revert(Material material, string fallbackShaderName = null)
        {
            if (material == null || material.shader.name != PSXShaderName)
                return false;

            string shaderName = material.GetTag(OriginalShaderTag, false, fallbackShaderName ?? string.Empty);
            Shader original = string.IsNullOrEmpty(shaderName) ? null : Shader.Find(shaderName);
            if (original == null)
            {
                Debug.LogWarning($"[PSXMaterialConverter] '{material.name}': original shader unknown, skipped.", material);
                return false;
            }

            Undo.RecordObject(material, "Revert From PSX Lit");
            material.SetOverrideTag(OriginalShaderTag, string.Empty);
            material.shader = original;
            bool alphaClip = material.IsKeywordEnabled("_ALPHATEST_ON");
            bool transparent = material.HasFloat("_Surface") && material.GetFloat("_Surface") > 0.5f;
            // The URP inspector sets this tag, but a code shader swap loses it; restore for a byte-identical .mat.
            material.SetOverrideTag("RenderType", transparent ? "Transparent" : alphaClip ? "TransparentCutout" : "Opaque");
            material.renderQueue = transparent ? (int)RenderQueue.Transparent : alphaClip ? (int)RenderQueue.AlphaTest : -1;
            material.SetShaderPassEnabled("DepthOnly", !transparent);
            material.SetShaderPassEnabled("DepthNormals", !transparent);
            EditorUtility.SetDirty(material);
            return true;
        }

        /// <summary>
        /// Resets all PSX Lit settings to shader defaults except <see cref="SurfaceIdentityProperties"/> and textures.
        /// Needed when shader defaults change, since saved .mat files keep the old values.
        /// </summary>
        public static bool ResetToShaderDefaults(Material material)
        {
            if (material == null || material.shader.name != PSXShaderName)
                return false;

            Shader shader = material.shader;
            Undo.RecordObject(material, "Reset PSX Lit To Defaults");
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                string name = shader.GetPropertyName(i);
                if (SurfaceIdentityProperties.Contains(name))
                    continue;

                switch (shader.GetPropertyType(i))
                {
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range:
                        material.SetFloat(name, shader.GetPropertyDefaultFloatValue(i));
                        break;
                    case ShaderPropertyType.Int:
                        material.SetInteger(name, shader.GetPropertyDefaultIntValue(i));
                        break;
                    case ShaderPropertyType.Color:
                    case ShaderPropertyType.Vector:
                        material.SetVector(name, shader.GetPropertyDefaultVectorValue(i));
                        break;
                    // Textures are asset content, not style settings: leave them.
                }
            }

            SyncKeywords(material);
            EditorUtility.SetDirty(material);
            return true;
        }

        /// <summary>
        /// Sets keywords from property values, as the inspector's Toggle/KeywordEnum drawers would.
        /// Call after any code-side material edit.
        /// </summary>
        public static void SyncKeywords(Material material)
        {
            SetKeyword(material, "_ALPHATEST_ON", material.GetFloat("_AlphaClip") > 0.5f);
            SetKeyword(material, "_EMISSION", material.GetFloat("_EmissionEnabled") > 0.5f);
            // Keywords a mode ignores stay off: each one would only fork identical variants.
            bool unlit = material.GetFloat("_Unlit") > 0.5f;
            bool pixel = Mathf.RoundToInt(material.GetFloat("_PSXLighting")) == 1;
            SetKeyword(material, "_RECEIVE_SHADOWS_OFF", !unlit && material.GetFloat("_ReceiveShadows") < 0.5f);
            SetKeyword(material, "_PSX_SPECULAR", !unlit && material.GetFloat("_SpecularEnabled") > 0.5f);
            SetKeyword(material, "_VERTEXCOLOR_ON", material.GetFloat("_UseVertexColor") > 0.5f);
            SetKeyword(material, "_NORMALMAP", pixel && !unlit && material.GetFloat("_UseNormalMap") > 0.5f);
            SetKeyword(material, "_PSX_DECAL", material.GetFloat("_DecalMode") > 0.5f);
            SetKeyword(material, "_PSX_SNOW", material.GetFloat("_SnowEnabled") > 0.5f);
            SetKeyword(material, "_PSX_WIND", material.GetFloat("_WindEnabled") > 0.5f);
            SetKeyword(material, "_PSX_UNLIT", unlit);
            // Skipping the pass drops the renderer from every shadow map: no draw calls, no shadow.
            bool castShadows = (!material.HasProperty("_CastShadows") || material.GetFloat("_CastShadows") > 0.5f)
                               && !unlit;
            material.SetShaderPassEnabled("ShadowCaster", castShadows);
            SetKeyword(material, "_PSX_ATLAS", material.HasProperty("_AtlasEnabled") && material.GetFloat("_AtlasEnabled") > 0.5f);
            SetKeyword(material, "_PSX_ATLAS_UV2", material.HasProperty("_AtlasUV2") && material.GetFloat("_AtlasUV2") > 0.5f);

            SetKeyword(material, "_PSXLIGHTING_VERTEX", !pixel);
            SetKeyword(material, "_PSXLIGHTING_PIXEL", pixel);

            SetupSurface(material);

            // As in URP Lit: emission feeds baked GI if it's ever added.
            material.globalIlluminationFlags = material.IsKeywordEnabled("_EMISSION")
                ? MaterialGlobalIlluminationFlags.RealtimeIndirectEmission
                : MaterialGlobalIlluminationFlags.EmissiveIsBlack;
        }

        private enum BlendMode { Alpha, Premultiply, Additive, Multiply }

        /// <summary>
        /// Blending, depth write and queue from _Surface/_Blend, matching URP Lit's BaseShaderGUI factors.
        /// </summary>
        private static void SetupSurface(Material material)
        {
            bool transparent = material.GetFloat("_Surface") > 0.5f;
            bool alphaClip = material.GetFloat("_AlphaClip") > 0.5f;
            var blend = (BlendMode)Mathf.RoundToInt(material.GetFloat("_Blend"));

            var src = UnityEngine.Rendering.BlendMode.One;
            var dst = UnityEngine.Rendering.BlendMode.Zero;
            var srcA = UnityEngine.Rendering.BlendMode.One;
            var dstA = UnityEngine.Rendering.BlendMode.Zero;
            int queue;

            if (transparent)
            {
                switch (blend)
                {
                    // Alpha/Additive use Preserve Specular like URP Lit: src = One, diffuse premultiplied in the shader.
                    case BlendMode.Alpha:
                        src = UnityEngine.Rendering.BlendMode.One; dst = UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha;
                        srcA = UnityEngine.Rendering.BlendMode.One; dstA = UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha;
                        break;
                    case BlendMode.Premultiply:
                        src = UnityEngine.Rendering.BlendMode.One; dst = UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha;
                        srcA = UnityEngine.Rendering.BlendMode.One; dstA = UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha;
                        break;
                    case BlendMode.Additive:
                        src = UnityEngine.Rendering.BlendMode.One; dst = UnityEngine.Rendering.BlendMode.One;
                        srcA = UnityEngine.Rendering.BlendMode.One; dstA = UnityEngine.Rendering.BlendMode.One;
                        break;
                    case BlendMode.Multiply:
                        src = UnityEngine.Rendering.BlendMode.DstColor; dst = UnityEngine.Rendering.BlendMode.Zero;
                        srcA = UnityEngine.Rendering.BlendMode.Zero; dstA = UnityEngine.Rendering.BlendMode.One;
                        break;
                }
                queue = (int)RenderQueue.Transparent;
                material.SetOverrideTag("RenderType", "Transparent");
            }
            else
            {
                queue = alphaClip ? (int)RenderQueue.AlphaTest : (int)RenderQueue.Geometry;
                // The shader declares Opaque itself; empty tag avoids a needless .mat diff.
                material.SetOverrideTag("RenderType", alphaClip ? "TransparentCutout" : "");
            }

            material.SetFloat("_SrcBlend", (float)src);
            material.SetFloat("_DstBlend", (float)dst);
            material.SetFloat("_SrcBlendAlpha", (float)srcA);
            material.SetFloat("_DstBlendAlpha", (float)dstA);
            material.SetFloat("_ZWrite", transparent ? 0f : 1f);
            SetKeyword(material, "_SURFACE_TYPE_TRANSPARENT", transparent);
            SetKeyword(material, "_ALPHAPREMULTIPLY_ON", transparent && (blend == BlendMode.Alpha || blend == BlendMode.Additive));
            SetKeyword(material, "_ALPHAMODULATE_ON", transparent && blend == BlendMode.Multiply);

            // Transparent stays out of the depth prepass, or SSAO and fog would see glass as a solid wall.
            material.SetShaderPassEnabled("DepthOnly", !transparent);
            material.SetShaderPassEnabled("DepthNormals", !transparent);

            // Plain opaque with no offset uses "From Shader" (-1) so existing .mat files don't get an explicit 2000.
            int offset = Mathf.RoundToInt(material.GetFloat("_QueueOffset"));
            material.renderQueue = queue == (int)RenderQueue.Geometry && offset == 0 ? -1 : queue + offset;
        }

        private static void SetKeyword(Material material, string keyword, bool enabled)
        {
            if (enabled)
                material.EnableKeyword(keyword);
            else
                material.DisableKeyword(keyword);
        }
    }
}
