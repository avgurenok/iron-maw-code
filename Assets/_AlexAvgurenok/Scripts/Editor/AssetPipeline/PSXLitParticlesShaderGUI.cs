using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Inspector for "IRON MAW/PSX Lit Particles". Like <see cref="PSXLitShaderGUI"/>, it recomputes keywords,
    /// blend factors and queue after any edit. Shader output is always premultiplied, so Alpha and Additive
    /// differ only in DstBlend.
    /// </summary>
    internal class PSXLitParticlesShaderGUI : ShaderGUI
    {
        private enum BlendMode { Alpha, Additive, Multiply }

        /// <summary>LightMode of the FogSplitDepth pass; must match the tag in the VF2 DepthRenderPrePassFeature patch.</summary>
        internal const string FogSplitLightMode = "FogSplitDepth";

        public override void OnGUI(MaterialEditor materialEditor, MaterialProperty[] properties)
        {
            EditorGUI.BeginChangeCheck();
            base.OnGUI(materialEditor, properties);
            if (EditorGUI.EndChangeCheck())
                foreach (Object target in materialEditor.targets)
                    if (target is Material material)
                        SyncKeywords(material);
        }

        // Unity calls this on any material change, including Undo, import and shader swap.
        public override void ValidateMaterial(Material material) => SyncKeywords(material);

        public static void SyncKeywords(Material material)
        {
            SetKeyword(material, "_PSX_UNLIT", material.GetFloat("_Unlit") > 0.5f);
            SetKeyword(material, "_ALPHATEST_ON", material.GetFloat("_AlphaClip") > 0.5f);
            SetKeyword(material, "_SOFTPARTICLES_ON", material.GetFloat("_SoftParticlesEnabled") > 0.5f);

            var blend = (BlendMode)Mathf.RoundToInt(material.GetFloat("_Blend"));
            SetKeyword(material, "_PSX_ADDITIVE", blend == BlendMode.Additive);
            SetKeyword(material, "_ALPHAMODULATE_ON", blend == BlendMode.Multiply);

            var src = UnityEngine.Rendering.BlendMode.One;
            var dst = UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha;
            var srcA = UnityEngine.Rendering.BlendMode.One;
            var dstA = UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha;
            switch (blend)
            {
                case BlendMode.Additive:
                    dst = UnityEngine.Rendering.BlendMode.One;
                    dstA = UnityEngine.Rendering.BlendMode.One;
                    break;
                case BlendMode.Multiply:
                    src = UnityEngine.Rendering.BlendMode.DstColor; dst = UnityEngine.Rendering.BlendMode.Zero;
                    srcA = UnityEngine.Rendering.BlendMode.Zero; dstA = UnityEngine.Rendering.BlendMode.One;
                    break;
            }
            material.SetFloat("_SrcBlend", (float)src);
            material.SetFloat("_DstBlend", (float)dst);
            material.SetFloat("_SrcBlendAlpha", (float)srcA);
            material.SetFloat("_DstBlendAlpha", (float)dstA);

            // Volumetric fog split depth: only alpha-blended particles hide fog beams behind them (sparks, fire and
            // Multiply have no coverage to speak of). Disabled pass = zero draws in the VF2 depth prepass.
            material.SetShaderPassEnabled(FogSplitLightMode,
                blend == BlendMode.Alpha && material.GetFloat("_FogSplitCutoff") > 0f);

            material.renderQueue = (int)RenderQueue.Transparent + Mathf.RoundToInt(material.GetFloat("_QueueOffset"));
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
