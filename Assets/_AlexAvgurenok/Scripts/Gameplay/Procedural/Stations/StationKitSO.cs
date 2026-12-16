using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    public enum StationModuleCategory : byte
    {
        Hall, HallSeam, HallDecor, Gate, Tunnel, TunnelSeam,
        Facade, FacadeCorner, FacadeReturn, Decor, Exterior, Light,
    }

    /// <summary>Module socket: a *_Socket empty from the FBX. Tag is the name without module prefix, number, and "_Socket".</summary>
    [Serializable]
    public struct StationSocket
    {
        public string Name;
        public string Tag;
        public Vector3 Position;
        public float Yaw;
    }

    /// <summary>Decor floor footprint (module-local XZ) used to keep props from overlapping.</summary>
    [Serializable]
    public struct StationFootprint
    {
        public Vector2 Center;
        public float Radius;
    }

    [Serializable]
    public class StationModuleEntry
    {
        public string Name;
        public GameObject Prefab;
        public StationModuleCategory Category;
        [Tooltip("Sockets by name. The generator walks them strictly in this order (determinism across clients).")]
        public StationSocket[] Sockets = Array.Empty<StationSocket>();
        public StationFootprint[] Footprint = Array.Empty<StationFootprint>();
    }

    public enum StationLampKind { Coal, Shop, Well }

    /// <summary>Hand-tuned values of one lamp kind.</summary>
    [Serializable]
    public struct StationLampSettings
    {
        public Color Color;
        [Min(0f)] public float Intensity;
        [Min(1f)] public float Range;
        [Tooltip("Full cone angle, degrees.")]
        [Range(1f, 179f)] public float SpotAngle;
        [Tooltip("Inner cone as a fraction of the full angle (edge softness).")]
        [Range(0f, 1f)] public float InnerFraction;

        public static StationLampSettings Ceiling => new()
            { Color = new Color(0.80f, 0.88f, 1.0f), Intensity = 1200f, Range = 60f, SpotAngle = 56f, InnerFraction = 0.6f };

        public static StationLampSettings Well => new()
            { Color = new Color(0.80f, 0.88f, 1.0f), Intensity = 4800f, Range = 45f, SpotAngle = 40f, InnerFraction = 0.8f };
    }

    /// <summary>
    /// Station kit v2: module prefabs (with colliders) and their sockets. Built by IRON MAW/Stations/Rebuild Station Kit
    /// from the FBX and station_kit_manifest.json; only light settings are edited by hand.
    /// Kit axes: Z along travel, X right, track at x = 0, platform on the left (-X); 8 m grid along track, 32 m at facades.
    /// </summary>
    [CreateAssetMenu(fileName = "StationKit", menuName = "Scriptable Objects/Procedural/Station Kit")]
    public class StationKitSO : ScriptableObject
    {
        [SerializeField] private StationModuleEntry[] _modules = Array.Empty<StationModuleEntry>();

        [Header("Lamps (one block per kind; the builder applies nothing else)")]
        [Tooltip("Ceiling lamp over the coal box bay.")]
        [SerializeField] private StationLampSettings _coalLamp = StationLampSettings.Ceiling;
        [Tooltip("The two ceiling lamps over the shop end bays.")]
        [SerializeField] private StationLampSettings _shopLamp = StationLampSettings.Ceiling;
        [Tooltip("Narrow beam from Hall_AltarLamp over the altar platform and the well. Angle: wide enough to light the whole platform, not just the well mouth.")]
        [SerializeField] private StationLampSettings _wellLamp = StationLampSettings.Well;
        [Tooltip("How many ceiling lamps cast shadows (gates first). Shadows are the main frame cost on iGPUs.")]
        [SerializeField, Min(0)] private int _shadowedLights = 0;
        [Tooltip("Shadow strength of the shadowed ceiling lamps: below 1 so a shadow stays very dark but never pitch black.")]
        [SerializeField, Range(0f, 1f)] private float _shadowStrength = 0.85f;
        [Tooltip("The altar beam (Hall_AltarLamp) casts hard shadows too, at Shadow Strength.")]
        [SerializeField] private bool _shadowedBeam;

        [Header("Culling")]
        [Tooltip("Module is culled when its bounds take less than this fraction of the screen height (one-level LODGroup).")]
        [SerializeField, Range(0f, 0.5f)] private float _cullScreenHeight = 0.015f;

        [Header("Endless facade (far tier; draw distance itself = SphericalFarClip Far Tier Radius on the player camera)")]
        [Tooltip("Facade continuation: full columns (and Pilaster towers) within this distance of the camera (m), a flat slab beyond. The main triangle lever. Read live.")]
        [SerializeField, Min(0f)] private float _facadeDetailRange = 200f;
        [Tooltip("Facade continuation columns cast shadows only within this distance of the camera (m); shadow casters are the GPU cost. Read live.")]
        [SerializeField, Min(0f)] private float _facadeShadowRange = 160f;

        [Header("Beacon")]
        [Tooltip("Mast with a PoiBeacon, placed outside every tunnel portal (StationLayout.BeaconMount). Empty = no beacons.")]
        [SerializeField] private GameObject _beaconPrefab;

        [Header("Light Prefab")]
        [Tooltip("Inactive prefab with a spot Light and a Volumetric Fog Light (FogLightResponse). The builder sets the " +
                 "Light, then activates it. Empty = bare Light (invisible to the fog).")]
        [SerializeField] private GameObject _spotLightPrefab;

        // Gate sounds: AudioTuning -> Station.gate*.

        private Dictionary<string, StationModuleEntry> _byName;

        [Header("Color")]
        [Tooltip("Per-station atlas recolor; null = every station keeps the baked palette. The start station never recolors.")]
        [SerializeField] private StationPaletteSO _palette;

        public StationPaletteSO Palette => _palette;
        public IReadOnlyList<StationModuleEntry> Modules => _modules;
        public int ShadowedLights => _shadowedLights;
        public float ShadowStrength => _shadowStrength;
        public bool ShadowedBeam => _shadowedBeam;

        public StationLampSettings LampSettings(StationLampKind kind) => kind switch
        {
            StationLampKind.Coal => _coalLamp,
            StationLampKind.Shop => _shopLamp,
            _ => _wellLamp,
        };
        public float CullScreenHeight => _cullScreenHeight;
        public float FacadeDetailRange => _facadeDetailRange;
        public float FacadeShadowRange => _facadeShadowRange;
        public GameObject BeaconPrefab => _beaconPrefab;
        public GameObject SpotLightPrefab => _spotLightPrefab;

        public bool TryGet(string moduleName, out StationModuleEntry entry)
        {
            if (_byName == null || _byName.Count != _modules.Length)
            {
                _byName = new Dictionary<string, StationModuleEntry>(_modules.Length);
                foreach (StationModuleEntry m in _modules)
                    if (m != null && !string.IsNullOrEmpty(m.Name)) _byName[m.Name] = m;
            }
            return _byName.TryGetValue(moduleName, out entry);
        }

        public StationModuleEntry Get(string moduleName)
        {
            if (TryGet(moduleName, out StationModuleEntry entry)) return entry;
            throw new KeyNotFoundException($"[{nameof(StationKitSO)}] Module '{moduleName}' is not in the kit — rerun IRON MAW/Stations/Rebuild Station Kit.");
        }

#if UNITY_EDITOR
        public void EditorSetModules(StationModuleEntry[] modules)
        {
            _modules = modules;
            _byName = null;
        }
#endif
    }
}
