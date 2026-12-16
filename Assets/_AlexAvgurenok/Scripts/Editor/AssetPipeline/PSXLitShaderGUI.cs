using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Inspector for "IRON MAW/PSX Lit". Draws properties with the shader's drawers, then after any edit
    /// recomputes blend factors, depth write, queue and keywords via <see cref="PSXMaterialConverter.SyncKeywords"/>
    /// so the rules live in one place (like URP's BaseShaderGUI).
    /// </summary>
    internal class PSXLitShaderGUI : ShaderGUI
    {
        public override void OnGUI(MaterialEditor materialEditor, MaterialProperty[] properties)
        {
            EditorGUI.BeginChangeCheck();
            base.OnGUI(materialEditor, properties);
            if (EditorGUI.EndChangeCheck())
                foreach (Object target in materialEditor.targets)
                    if (target is Material material)
                        PSXMaterialConverter.SyncKeywords(material);
        }

        // Unity calls this on any material change, including Undo, import and shader swap.
        public override void ValidateMaterial(Material material) => PSXMaterialConverter.SyncKeywords(material);
    }
}
