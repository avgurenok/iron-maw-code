using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Global knobs for "IRON MAW/PSX Lit" materials, written once per frame via _PSX_SnapParams
    /// (see PSXLitInput.hlsl). Optional: without it the shader uses defaults (160 lines, full jitter).
    /// </summary>
    [ExecuteAlways]
    public class PSXRenderSettings : MonoBehaviour
    {
        private static readonly int SnapParamsId = Shader.PropertyToID("_PSX_SnapParams");

        [SerializeField, Range(60, 1080), Tooltip("Vertices snap to a virtual screen grid of this height " +
                                                  "(PS1 is 240; shader default 160 = 1.69 px on 270p). " +
                                                  "Lower means stronger jitter. Width follows the camera aspect.")]
        private int _snapResolutionHeight = 160;

        [SerializeField, Range(0f, 1f), Tooltip("Global vertex jitter multiplier. 0 disables it.")]
        private float _snapStrength = 1f;

        private void OnEnable() => Apply();

        private void OnValidate() => Apply();

        // w = 0 makes the shader fall back to its defaults.
        private void OnDisable() => Shader.SetGlobalVector(SnapParamsId, Vector4.zero);

        private void Apply() =>
            Shader.SetGlobalVector(SnapParamsId, new Vector4(0f, _snapResolutionHeight, _snapStrength, 1f));
    }
}
