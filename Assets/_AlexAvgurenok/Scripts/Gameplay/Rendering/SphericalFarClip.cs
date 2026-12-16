using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Draw distance as a sphere around the camera instead of the flat far plane, so turning the view never pops
    /// geometry in or out at the screen edges. The far plane is pushed out to the frustum corner of the sphere
    /// (just a culling bound), and PSX Lit discards pixels beyond Radius (PSXSphereClip).
    /// Far tier: renderers marked by <see cref="MarkFarTier"/> (station facades) draw up to FarTierRadius and dissolve
    /// out over its last share. The far plane then reaches the far tier; every layer except FarTier is culled where
    /// the near-tier plane was, so the rest of the world costs the same. Sky pixels keep their VF2 distant fog: the
    /// patched DistantFog shader scales their ray back to the near-tier plane (_IronMaw_SkyFogScale).
    /// Shaders without PSXSphereClip draw up to the far plane, but only objects whose layer passes its cull distance.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public partial class SphericalFarClip : MonoBehaviour
    {
        /// <summary>GameObject layer culled at the far tier distance instead of the near-tier one.</summary>
        public const string FarTierLayerName = "FarTier";
        /// <summary>Bit of the renderer shader user value read by PSX Lit (PSX_FAR_TIER_BIT in PSXCommon.hlsl).</summary>
        public const uint FarTierUserBit = 1u;

        private static readonly int RadiusId = Shader.PropertyToID("_IronMaw_SphereClipRadius");
        private static readonly int FarId = Shader.PropertyToID("_IronMaw_SphereClipFar");
        private static readonly int FadeStartId = Shader.PropertyToID("_IronMaw_SphereClipFadeStart");
        private static readonly int SkyFogScaleId = Shader.PropertyToID("_IronMaw_SkyFogScale");
        [AutoStaticsCleanup]
        private static readonly Dictionary<Camera, SphericalFarClip> Active = new();

        [Tooltip("Draw distance from the camera (m), same in every view direction.")]
        [SerializeField, Min(1f)] private float _radius = 115f;
        [Tooltip("Layers of items (held, dropped, world loot): culled per object at Item Cull Distance, spherical.")]
        [SerializeField] private LayerMask _itemLayers = (1 << 7) | (1 << 11) | (1 << 15);
        [Tooltip("Share of Radius over which ordinary renderers dissolve out before it (screen-door dither, PSX Lit) instead of a hard cut through the object. 0 = hard edge.")]
        [SerializeField, Range(0f, 0.5f)] private float _radiusFade = 0.15f;
        [Tooltip("Hard cull distance for item layers (m). Items are many: none may draw past it.")]
        [SerializeField, Min(1f)] private float _itemCullDistance = 200f;
        [Tooltip("Far tier draw distance (m): renderers marked by SphericalFarClip.MarkFarTier (station facades) draw up to here, the rest stops at Radius. At or below Radius = off. Keep under ~4000: VF2 takes depth past that for sky.")]
        [SerializeField, Min(0f)] private float _farTierRadius = 1500f;
        [Tooltip("Share of the far tier radius over which far tier renderers dissolve out (screen-door dither).")]
        [SerializeField, Range(0.01f, 1f)] private float _farTierFade = 0.2f;

        private Camera _camera;
        private int _farTierLayer = -1;
        private readonly float[] _layerDistances = new float[32];
        private float _appliedNearFar = -1f;
        private bool _appliedFarTier;

        public float Radius => _radius;

        private bool FarTierOn => _farTierLayer >= 0 && _farTierRadius > _radius;

        /// <summary>
        /// View-axis distance where every layer but FarTier is culled: the far plane a camera without a far tier would
        /// have. Use it instead of farClipPlane to ask "is this ordinary renderer still drawn".
        /// </summary>
        public static float NearTierFarPlane(Camera camera) =>
            Active.TryGetValue(camera, out SphericalFarClip clip) ? clip._radius * CornerFactor(camera) : camera.farClipPlane;

        /// <summary>
        /// Puts a renderer into the far tier: its GameObject moves to the FarTier layer (keep colliders elsewhere) and
        /// PSX Lit clips it at the far tier radius instead of Radius.
        /// </summary>
        public static void MarkFarTier(MeshRenderer renderer)
        {
            int layer = LayerMask.NameToLayer(FarTierLayerName);
            if (layer < 0)
            {
                Debug.LogError($"[SphericalFarClip] Layer '{FarTierLayerName}' is missing (Tags and Layers): {renderer.name} stays in the near tier.", renderer);
                return;
            }
            renderer.gameObject.layer = layer;
            renderer.SetShaderUserValue(renderer.GetShaderUserValue() | FarTierUserBit);
        }

        /// <summary>
        /// How far a camera with the component shows far-tier renderers: the far tier radius, or Radius while the tier
        /// is off (PSX Lit then clips them there like the rest). False for any other camera.
        /// </summary>
        public static bool TryGetFarTierReach(Camera camera, out float reach)
        {
            bool found = Active.TryGetValue(camera, out SphericalFarClip clip);
            reach = !found ? 0f : clip.FarTierOn ? clip._farTierRadius : clip._radius;
            return found;
        }

        /// <summary>Draw radius of a camera that has the component; false for any other camera.</summary>
        public static bool TryGetRadius(Camera camera, out float radius)
        {
            bool found = Active.TryGetValue(camera, out SphericalFarClip clip);
            radius = found ? clip._radius : 0f;
            return found;
        }

        private void Awake()
        {
            _camera = GetComponent<Camera>();
            _farTierLayer = LayerMask.NameToLayer(FarTierLayerName);
            if (_farTierLayer < 0)
                Debug.LogError($"[SphericalFarClip] Layer '{FarTierLayerName}' is missing (Tags and Layers): far tier off on {name}.", this);
            else
                _camera.cullingMask |= 1 << _farTierLayer;
        }

        private void OnEnable()
        {
            if (Active.Count == 0) RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            Active[_camera] = this;
        }

        private void OnDisable()
        {
            Active.Remove(_camera);
            if (Active.Count == 0)
            {
                RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
                SetGlobalsOff();
            }
        }

        private static void SetGlobalsOff()
        {
            Shader.SetGlobalFloat(RadiusId, 0f);
            Shader.SetGlobalFloat(FadeStartId, 0f);
            Shader.SetGlobalVector(FarId, Vector4.zero);
            Shader.SetGlobalFloat(SkyFogScaleId, 1f);
        }

        // Runs before URP culls this camera, after the FOV for the frame is final.
        private static void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (!Active.TryGetValue(camera, out SphericalFarClip clip))
            {
                SetGlobalsOff();
                return;
            }
            clip.Apply(CornerFactor(camera));
        }

        private void Apply(float corner)
        {
            bool farTier = FarTierOn;
            float nearFar = _radius * corner;
            float far = farTier ? _farTierRadius * corner : nearFar;
            _camera.farClipPlane = far;
            Shader.SetGlobalFloat(RadiusId, _radius);
            Shader.SetGlobalFloat(FadeStartId, _radius * (1f - _radiusFade));
            Shader.SetGlobalVector(FarId, farTier
                ? new Vector4(_farTierRadius, _farTierRadius * (1f - _farTierFade), 0f, 0f)
                : Vector4.zero);
            Shader.SetGlobalFloat(SkyFogScaleId, nearFar / far);

            // FOV changes (binoculars, gun camera) move the corner; the array is copied by the setter, so only on change.
            if (Mathf.Approximately(nearFar, _appliedNearFar) && farTier == _appliedFarTier) return;
            _appliedNearFar = nearFar;
            _appliedFarTier = farTier;
            // URP culls these per layer along the view axis (0 = far plane); layerCullSpherical is built-in only
            // (errors under SRP). Every layer but FarTier stops where the near-tier far plane would be.
            for (int layer = 0; layer < 32; layer++)
            {
                if (farTier && layer == _farTierLayer) _layerDistances[layer] = 0f;
                else if ((_itemLayers.value & (1 << layer)) != 0) _layerDistances[layer] = Mathf.Min(_itemCullDistance, nearFar);
                else _layerDistances[layer] = farTier ? nearFar : 0f;
            }
            _camera.layerCullDistances = _layerDistances;
        }

        /// <summary>1 / cos of the angle between the view axis and a frustum corner ray.</summary>
        private static float CornerFactor(Camera camera)
        {
            float tanV = Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float tanH = tanV * camera.aspect;
            return Mathf.Sqrt(1f + tanV * tanV + tanH * tanH);
        }
    }
}
