using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// "Volumetric Fog Light": makes this Light glow in the Volumetric Fog 2 volume (native lights).
    /// OPT-IN: a Light without this component (or with Volumetric off) does not exist for the fog.
    /// Fog Intensity scales only the in-fog glow; lit surfaces are unaffected.
    /// Uploaded each frame and matched in the shader by position (Shaders/Lighting/FogLightResponse.hlsl,
    /// via the VF2 Raymarch2D.cginc patch, Docs/VF2_Patch.md), so two lights within 5 cm share one entry.
    /// With no volumetric light in the frame the fog skips its light walk entirely.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Light))]
    [AddComponentMenu("Rendering/Volumetric Fog Light")]
    public partial class FogLightResponse : MonoBehaviour
    {
        public const int MaxLights = 32; // = IM_MAX_FOG_LIGHTS

        [Tooltip("The light glows in the volumetric fog. Off = the fog ignores this light (no cost).")]
        [SerializeField] private bool _volumetric = true;
        [Tooltip("Strength of the light's glow in the fog (1 = as the fog's Native Lights Multiplier gives). " +
                 "Surfaces are unaffected.")]
        [SerializeField, Range(0f, 4f)] private float _fogMultiplier = 1f;
        [Tooltip("The fog glow is cut by this light's shadows (needs Shadows on the Light). Off = the fog skips the " +
                 "shadow sample (cheaper); lit surfaces keep their shadows.")]
        [SerializeField] private bool _fogShadows = true;

        [AutoStaticsCleanup]
        private static readonly List<FogLightResponse> Active = new();
        [AutoStaticsCleanup]
        private static bool _overflowWarned;
        [AutoStaticsCleanup]
        private static int _uploadedCount;
        private static readonly Vector4[] Data = new Vector4[MaxLights];
        private static readonly int LightsId = Shader.PropertyToID("_IM_FogLights");
        private static readonly int CountId = Shader.PropertyToID("_IM_FogLightCount");

        private Light _light;
        private bool _uploaded;

        public bool Volumetric { get => _volumetric; set => _volumetric = value; }
        public float FogIntensity { get => _fogMultiplier; set => _fogMultiplier = Mathf.Max(0f, value); }
        public bool FogShadows { get => _fogShadows; set => _fogShadows = value; }

        /// <summary>The fog saw this light in the last rendered frame (editor status).</summary>
        public bool IsUploaded => _uploaded && isActiveAndEnabled;
        /// <summary>Lights sent to the fog last frame, at most <see cref="MaxLights"/>.</summary>
        public static int UploadedCount => _uploadedCount;

        private void OnEnable()
        {
            _light = GetComponent<Light>();
            if (Active.Count == 0)
                RenderPipelineManager.beginContextRendering += Upload;
            Active.Add(this);
        }

        private void OnDisable()
        {
            _uploaded = false;
            Active.Remove(this);
            if (Active.Count == 0)
            {
                RenderPipelineManager.beginContextRendering -= Upload;
                _uploadedCount = 0;
                Shader.SetGlobalFloat(CountId, 0f);
            }
        }

        private static void Upload(ScriptableRenderContext context, List<Camera> cameras)
        {
            int n = 0;
            foreach (FogLightResponse r in Active)
            {
                r._uploaded = false;
                if (!r._volumetric || r._fogMultiplier <= 0f) continue;
                if (r._light == null || !r._light.isActiveAndEnabled || r._light.intensity <= 0f) continue;
                if (n == MaxLights)
                {
                    if (!_overflowWarned)
                        Debug.LogWarning($"[FogLightResponse] more than {MaxLights} volumetric fog lights, '{r.name}' and later ignored", r);
                    _overflowWarned = true;
                    continue;
                }
                Vector3 p = r.transform.position;
                Data[n++] = new Vector4(p.x, p.y, p.z, r._fogShadows ? r._fogMultiplier : -r._fogMultiplier);
                r._uploaded = true;
            }
            _uploadedCount = n;
            Shader.SetGlobalVectorArray(LightsId, Data);
            Shader.SetGlobalFloat(CountId, n);
        }
    }
}
