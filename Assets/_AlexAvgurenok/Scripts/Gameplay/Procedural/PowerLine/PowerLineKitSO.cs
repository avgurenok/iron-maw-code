using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Wire attachment point of the pylon (an *_Wire_* empty of PowerLine_Pylon.fbx), in pylon space.</summary>
    [Serializable]
    public struct PowerLineSocket
    {
        public string Name;
        public Vector3 Position;
        [Tooltip("Earth (shield) wire on the peak: hangs tighter and thinner than a phase conductor.")]
        public bool Earth;
    }

    /// <summary>Line shape. Defaults mirror powerline_v1.py (the Blender checks ran with exactly these numbers).</summary>
    [Serializable]
    public struct PowerLineSettings
    {
        [Tooltip("Line axis distance to the LEFT of the track centerline, m (the lake is on the right). " +
                 "The Blender checks passed at 45: phase wires >= 1.8 m from steel on every tile sequence.")]
        [Range(25f, 90f)] public float LateralOffset;
        [Tooltip("Wires end this far behind the station facade plane, m (facade modules are thin shells, so the end is hidden).")]
        [Range(1f, 10f)] public float FacadeInset;
        [Tooltip("Midspan sag of a phase conductor as a fraction of the span (0.035 = 7 m on a 200 m span).")]
        [Range(0.005f, 0.1f)] public float SagPhase;
        [Tooltip("Midspan sag of an earth wire as a fraction of the span. Keep below SagPhase: earth wires stay above the phases.")]
        [Range(0.005f, 0.1f)] public float SagEarth;
        [Tooltip("Straight segments per wire per span.")]
        [Range(4, 64)] public int Segments;
        [Tooltip("Wire radius, m. Real conductors are ~0.02-0.04; thicker so they survive the low render resolution.")]
        [Range(0.01f, 0.5f)] public float RadiusPhase;
        [Range(0.01f, 0.5f)] public float RadiusEarth;

        public static PowerLineSettings Default => new()
        {
            LateralOffset = 45f,
            FacadeInset = 4f,
            SagPhase = 0.035f,
            SagEarth = 0.028f,
            Segments = 16,
            RadiusPhase = 0.11f,
            RadiusEarth = 0.08f,
        };
    }

    /// <summary>
    /// LOD distances, m, the RailTileBaker way: distances converted to screen height for the player camera (FOV 60,
    /// Web lodBias 1), culled past the last one. The player camera's far clip is 115 m, so nothing past ~180 m is ever
    /// visible; culling there also saves the CPU work of frustum-testing it.
    /// </summary>
    [Serializable]
    public struct PowerLineLodSettings
    {
        [Tooltip("Vertical FOV the distances below are converted for (~63 = _walkFOV 95 horizontal at 16:9).")]
        [Range(20f, 120f)] public float ReferenceFov;
        [Header("Pylon (distance to the LODGroup centre, ~32 m up the tower; applied by Rebuild Power Line Kit)")]
        [Tooltip("Full lattice, insulator strings with sheds (6.6k tris).")]
        public float PylonLod0;
        [Tooltip("Zigzag bracing, plain insulator rods (3.4k tris).")]
        public float PylonLod1;
        [Tooltip("Silhouette: legs, zigzags, arm chords, one stick per string (1.3k tris). Culled past this.")]
        public float PylonLod2;
        [Header("Wires (each span is cut into chunks with their own LODGroup)")]
        [Tooltip("Chunk length along the span, m. A 200 m span as one object would be 'far' even right under a pylon.")]
        [Range(10f, 200f)] public float ChunkLength;
        [Tooltip("Segments per SPAN at LOD1 and LOD2 (LOD0 uses PowerLineSettings.Segments). At least 1 per chunk.")]
        [Range(1, 64)] public int SegmentsLod1;
        [Range(1, 64)] public int SegmentsLod2;
        public float WireLod0;
        public float WireLod1;
        [Tooltip("Culled past this.")]
        public float WireLod2;

        public static PowerLineLodSettings Default => new()
        {
            ReferenceFov = 60f,
            PylonLod0 = 60f,
            PylonLod1 = 110f,
            PylonLod2 = 180f,
            ChunkLength = 50f,
            SegmentsLod1 = 8,
            SegmentsLod2 = 4,
            WireLod0 = 40f,
            WireLod1 = 90f,
            WireLod2 = 170f,
        };

        /// <summary>Fraction of screen height a group of the given size covers at the given distance.</summary>
        public float ScreenHeightAt(float size, float distance) =>
            size / (2f * distance * Mathf.Tan(ReferenceFov * 0.5f * Mathf.Deg2Rad));
    }

    /// <summary>
    /// Power line along the railroad: pylon prefab with its wire sockets, wire material and line shape.
    /// Built by IRON MAW/Railroad/Rebuild Power Line Kit from PowerLine_Pylon.fbx; settings are edited by hand.
    /// RailroadGenerator builds one line per leg, facade to facade (PowerLineBuilder).
    /// </summary>
    [CreateAssetMenu(fileName = "PowerLineKit", menuName = "Scriptable Objects/Procedural/Power Line Kit")]
    public class PowerLineKitSO : ScriptableObject
    {
        [SerializeField, RequiredValue] private GameObject _pylon;
        [SerializeField, RequiredValue] private Material _wireMaterial;
        [Tooltip("Sockets by name; wire i runs from socket i of one pylon to socket i of the next.")]
        [SerializeField] private PowerLineSocket[] _sockets = Array.Empty<PowerLineSocket>();
        [SerializeField] private PowerLineSettings _settings = PowerLineSettings.Default;
        [Tooltip("Off: wires cast no shadows (thin, many triangles; the shadow is a sub-pixel line anyway).")]
        [SerializeField] private bool _wireShadows;
        [SerializeField] private PowerLineLodSettings _lod = PowerLineLodSettings.Default;

        public GameObject Pylon => _pylon;
        public Material WireMaterial => _wireMaterial;
        public PowerLineSocket[] Sockets => _sockets;
        public PowerLineSettings Settings => _settings;
        public bool WireShadows => _wireShadows;
        public PowerLineLodSettings Lod => _lod;

#if UNITY_EDITOR
        public void EditorSetup(GameObject pylon, Material wireMaterial, PowerLineSocket[] sockets)
        {
            _pylon = pylon;
            _wireMaterial = wireMaterial;
            _sockets = sockets;
        }
#endif
    }
}
