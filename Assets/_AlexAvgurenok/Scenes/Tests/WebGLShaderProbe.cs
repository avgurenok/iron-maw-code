using UnityEngine;

// TEMP: WebGL PSX Lit investigation. Delete together with Scenes/Tests.
public class WebGLShaderProbe : MonoBehaviour
{
    private void Start()
    {
        foreach (var r in FindObjectsByType<Renderer>(FindObjectsInactive.Exclude))
        {
            var m = r.sharedMaterial;
            if (m == null)
            {
                continue;
            }

            var s = m.shader;
            Debug.Log($"[Probe] {r.name}: mat={m.name} shader={s.name} supported={s.isSupported} subshaders={s.subshaderCount} passes={m.passCount} " +
                      $"lod={s.maximumLOD}/{Shader.globalMaximumLOD} rq={m.renderQueue} kw=[{string.Join(",", m.shaderKeywords)}] " +
                      $"src={m.GetFloat("_SrcBlend")} dst={m.GetFloat("_DstBlend")} zw={(m.HasFloat("_ZWrite") ? m.GetFloat("_ZWrite") : -1)} visible={r.isVisible}");
        }
    }
}
