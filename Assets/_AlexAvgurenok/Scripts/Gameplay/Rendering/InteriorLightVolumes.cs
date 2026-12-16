using Unity.Scripting.LifecycleManagement;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Shadowless train interior lighting confined to boxes so it never leaks through the hull.
    /// Each lamp has a mask of boxes (Belly, aisle, cab); PSX Lit and Volumetric Fog zero its
    /// contribution outside them (see Shaders/Lighting/InteriorLightVolumes.hlsl). Lamp shadows were
    /// the main frame cost, so only guests that entered the interior (players, items, monsters) cast:
    /// every _scanInterval their renderers get the _casterLayer bit, which is the lamps' Custom Shadow
    /// Layers. The train itself is lit by baked TrainBakedLight. Boxes are local-space meters inflated
    /// by _margin; LocomotiveRigBuilder generates all of this, do not edit by hand.
    /// The shader identifies a lamp by position (+-5 cm), so two lamps closer than 5 cm are indistinguishable.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public partial class InteriorLightVolumes : MonoBehaviour
    {
        // Must match IM_MAX_* in InteriorLightVolumes.hlsl.
        private const int MaxVolumes = 8;
        private const int MaxLights = 8;

        [Serializable]
        public struct Volume
        {
            public string Name;
            public Vector3 Center;
            public Vector3 Size;
        }

        [Serializable]
        public struct ConfinedLight
        {
            public Light Light;
            [Tooltip("Bits are indices into _volumes where this lamp shines.")]
            public int VolumeMask;
        }

        [SerializeField] private Volume[] _volumes = Array.Empty<Volume>();
        [SerializeField] private ConfinedLight[] _lights = Array.Empty<ConfinedLight>();
        [SerializeField, Min(0f)] private float _margin = 0.05f;

        [Header("Shadows From Interior Guests")]
        [Tooltip("Bit given to renderers of objects inside the boxes. Shadowed lamps use it as " +
                 "Custom Shadow Layers.")]
        [SerializeField] private RenderingLayerMask _casterLayer;
        [Tooltip("Train root: its own colliders are not counted as guests.")]
        [SerializeField] private Transform _ownRoot;
        [SerializeField, Min(0.02f)] private float _scanInterval = 0.2f;

        [Header("Constant Fog Inside")]
        [Tooltip("Fog albedo inside the hull, whatever the active profile (street or station): the cabin always looks the same. " +
                 "The street's blue albedo turned warm lamp glow into flat white patches.")]
        [SerializeField] private Color _interiorFogAlbedo = new(0.2f, 0.146f, 0.068f, 1f);
        [Tooltip("Fog density inside the hull, whatever the active profile.")]
        [SerializeField, Min(0f)] private float _interiorFogDensity = 0.03f;
        [Tooltip("Sun/ambient fog lighting kept inside the hull: 0 = none (lamps only, like the sunless station), 1 = as outside.")]
        [SerializeField, Range(0f, 1f)] private float _interiorSunFog = 0f;
        [Tooltip("Meters each box shrinks per side (x, y, z, local), NEGATIVE grows it. Grown on all sides on purpose: the faded edge then sits outside the walls, so no street fog shows through them (a bit of interior fog on the street is fine).")]
        [SerializeField] private Vector3 _warmFogInset = new(-0.3f, -0.3f, -0.3f);
        [Tooltip("Fade width at the inset box faces, in normalized box units (0..1).")]
        [SerializeField, Range(0.02f, 1f)] private float _warmFogFade = 0.2f;

        // Global shader data, shared by all active trains.
        [AutoStaticsCleanup]
        private static readonly List<InteriorLightVolumes> Active = new();
        private static readonly Matrix4x4[] VolumeMatrices = new Matrix4x4[MaxVolumes];
        private static readonly Vector4[] LightData = new Vector4[MaxLights];
        private static readonly int VolumesId = Shader.PropertyToID("_IM_LightVolumes");
        private static readonly int LightsId = Shader.PropertyToID("_IM_ConfinedLights");
        private static readonly int LightCountId = Shader.PropertyToID("_IM_ConfinedLightCount");
        private static readonly Matrix4x4[] WarmMatrices = new Matrix4x4[MaxVolumes];
        private static readonly int WarmBoxesId = Shader.PropertyToID("_IM_WarmFogBoxes");
        private static readonly int WarmCountId = Shader.PropertyToID("_IM_WarmFogCount");
        private static readonly int WarmTintId = Shader.PropertyToID("_IM_WarmFogTint");
        private static readonly int WarmDensityId = Shader.PropertyToID("_IM_WarmFogDensity");
        private static readonly int InteriorSunFogId = Shader.PropertyToID("_IM_InteriorSunFog");

        // Empty slot: every point maps to (2, 2, 2), outside the box.
        private static readonly Matrix4x4 OutsideEverything = Matrix4x4.Translate(new Vector3(2f, 2f, 2f)) * Matrix4x4.Scale(Vector3.zero);

        private readonly Collider[] _overlaps = new Collider[64];
        private readonly Dictionary<Transform, List<Renderer>> _guests = new();
        private readonly HashSet<Transform> _seen = new();
        private readonly List<Transform> _gone = new();
        private readonly List<Renderer> _scratch = new();
        private readonly Stack<List<Renderer>> _listPool = new();
        private float _nextScan;

        private void OnEnable()
        {
            if (Active.Count == 0)
                RenderPipelineManager.beginContextRendering += Upload;
            Active.Add(this);
        }

        private void OnDisable()
        {
            Active.Remove(this);
            if (Active.Count == 0)
            {
                RenderPipelineManager.beginContextRendering -= Upload;
                Shader.SetGlobalFloat(LightCountId, 0f); // no train, no confinement
                Shader.SetGlobalFloat(WarmCountId, 0f);
            }
            ReleaseAllGuests();
        }

        private void Update()
        {
            if (!Application.isPlaying || _casterLayer.value == 0 || Time.time < _nextScan)
                return;
            _nextScan = Time.time + _scanInterval;
            ScanGuests();
        }

        // Runs each frame after transforms settle, since the boxes and lamps move with the train.
        private static void Upload(ScriptableRenderContext context, List<Camera> cameras)
        {
            int volumeCount = 0, lightCount = 0, warmCount = 0;
            Vector4 warmTint = new(1f, 1f, 1f, 0.2f);
            float warmDensity = 1f, sunFog = 1f;
            foreach (InteriorLightVolumes owner in Active)
            {
                owner.InteriorFogRatios(ref warmTint, ref warmDensity);
                sunFog = owner._interiorSunFog;
                foreach (Volume v in owner._volumes)
                    if (warmCount < MaxVolumes && owner.TryWarmBox(v, out Matrix4x4 m))
                        WarmMatrices[warmCount++] = m;

                int first = volumeCount;
                foreach (Volume v in owner._volumes)
                {
                    if (volumeCount == MaxVolumes) break;
                    VolumeMatrices[volumeCount++] = owner.WorldToBox(v);
                }

                foreach (ConfinedLight l in owner._lights)
                {
                    if (lightCount == MaxLights) break;
                    if (l.Light == null) continue;
                    // Shift the mask by this train's first box index in the shared array.
                    int mask = (l.VolumeMask << first) & ((1 << volumeCount) - 1);
                    Vector3 p = l.Light.transform.position;
                    LightData[lightCount++] = new Vector4(p.x, p.y, p.z, mask);
                }
            }

            for (int i = volumeCount; i < MaxVolumes; i++) VolumeMatrices[i] = OutsideEverything;
            for (int i = lightCount; i < MaxLights; i++) LightData[i] = Vector4.zero;

            Shader.SetGlobalMatrixArray(VolumesId, VolumeMatrices);
            Shader.SetGlobalVectorArray(LightsId, LightData);
            Shader.SetGlobalFloat(LightCountId, lightCount);

            for (int i = warmCount; i < MaxVolumes; i++) WarmMatrices[i] = OutsideEverything;
            Shader.SetGlobalMatrixArray(WarmBoxesId, WarmMatrices);
            Shader.SetGlobalFloat(WarmCountId, warmCount);
            Shader.SetGlobalVector(WarmTintId, warmTint);
            Shader.SetGlobalFloat(WarmDensityId, warmDensity);
            Shader.SetGlobalFloat(InteriorSunFogId, sunFog);
        }

        // The shader multiplies the active profile's fog by these ratios, so the result is the interior albedo and density.
        private void InteriorFogRatios(ref Vector4 tint, ref float density)
        {
            var fogs = VolumetricFogAndMist2.VolumetricFog.volumetricFogs;
            VolumetricFogAndMist2.VolumetricFogProfile p = fogs.Count > 0 && fogs[0] != null ? fogs[0].profile : null;
            if (p == null) return; // no fog yet: ratios stay neutral
            Color a = p.albedo, i = _interiorFogAlbedo;
            tint = new Vector4(i.r / Mathf.Max(a.r, 1e-3f), i.g / Mathf.Max(a.g, 1e-3f), i.b / Mathf.Max(a.b, 1e-3f), _warmFogFade);
            density = _interiorFogDensity / Mathf.Max(p.density, 1e-4f);
        }

        // Box shrunk by _warmFogInset; boxes too thin to survive the inset are skipped.
        private bool TryWarmBox(Volume v, out Matrix4x4 worldToBox)
        {
            Vector3 half = v.Size * 0.5f - _warmFogInset;
            half.y = Mathf.Max(half.y, v.Size.y * 0.25f); // a positive y inset never erases thin roof boxes
            if (half.x <= 0.05f || half.z <= 0.05f) { worldToBox = default; return false; }
            worldToBox = (transform.localToWorldMatrix * Matrix4x4.TRS(v.Center, Quaternion.identity, half)).inverse;
            return true;
        }

        private Matrix4x4 WorldToBox(Volume v)
        {
            Vector3 half = v.Size * 0.5f + Vector3.one * _margin;
            return (transform.localToWorldMatrix * Matrix4x4.TRS(v.Center, Quaternion.identity, half)).inverse;
        }

        private void ScanGuests()
        {
            _seen.Clear();
            Transform own = _ownRoot != null ? _ownRoot : transform.root;

            foreach (Volume v in _volumes)
            {
                Vector3 center = transform.TransformPoint(v.Center);
                Vector3 half = Vector3.Scale(v.Size * 0.5f, transform.lossyScale);
                int n = Physics.OverlapBoxNonAlloc(center, half, _overlaps, transform.rotation, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++)
                {
                    Collider c = _overlaps[i];
                    // Only self-moving bodies; static colliders inside are the train itself.
                    Transform body = c.attachedRigidbody != null ? c.attachedRigidbody.transform
                                   : c is CharacterController ? c.transform : null;
                    if (body == null || body.IsChildOf(own)) continue;
                    _seen.Add(body.root);
                }
            }

            foreach (Transform guest in _seen)
            {
                if (!_guests.TryGetValue(guest, out List<Renderer> tagged))
                {
                    tagged = _listPool.Count > 0 ? _listPool.Pop() : new List<Renderer>();
                    _guests.Add(guest, tagged);
                }

                // Rebuilt every scan: the player may have picked up or dropped an item.
                guest.GetComponentsInChildren(true, _scratch);
                foreach (Renderer r in tagged)
                    if (r != null && !_scratch.Contains(r)) Untag(r);
                tagged.Clear();
                foreach (Renderer r in _scratch)
                {
                    r.renderingLayerMask |= _casterLayer.value;
                    tagged.Add(r);
                }
            }

            _gone.Clear();
            foreach (KeyValuePair<Transform, List<Renderer>> pair in _guests)
                if (pair.Key == null || !_seen.Contains(pair.Key)) _gone.Add(pair.Key);
            foreach (Transform guest in _gone)
                Release(guest);
        }

        private void Release(Transform guest)
        {
            List<Renderer> tagged = _guests[guest];
            foreach (Renderer r in tagged)
                if (r != null) Untag(r);
            tagged.Clear();
            _listPool.Push(tagged);
            _guests.Remove(guest);
        }

        private void ReleaseAllGuests()
        {
            _gone.Clear();
            _gone.AddRange(_guests.Keys);
            foreach (Transform guest in _gone)
                Release(guest);
        }

        private void Untag(Renderer r) => r.renderingLayerMask &= ~_casterLayer.value;

        private void OnDrawGizmosSelected()
        {
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = new Color(1f, 0.8f, 0.3f, 0.6f);
            foreach (Volume v in _volumes)
                Gizmos.DrawWireCube(v.Center, v.Size + Vector3.one * (2f * _margin));
        }
    }
}
