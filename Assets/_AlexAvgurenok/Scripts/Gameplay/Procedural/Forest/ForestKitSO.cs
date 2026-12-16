using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>What a scattered object is, for recipes and track clearance rules. Serialized: append only.</summary>
    public enum ForestPiece : byte
    {
        Spruce, YoungSpruce, TallSpruce, Birch, YoungBirch,
        Bush, BushTall, Grass, Rock, Pebble, Log, Root, Stump, SnowFence, Fence, Planks, Debris, Mountain,
    }

    [Serializable]
    public struct ForestPrefab
    {
        public GameObject Prefab;
        [Tooltip("Footprint radius (crown or body) in m, measured by the kit builder.")]
        public float Radius;
        public float Height;
    }

    [Serializable]
    public sealed class ForestPieceSet
    {
        public ForestPiece Piece;
        public ForestPrefab[] Prefabs = Array.Empty<ForestPrefab>();
    }

    /// <summary>Distance bands from the track centerline (signed: + = left of travel, the land side).</summary>
    [Serializable]
    public struct ForestZones
    {
        [Tooltip("Hook band: cheap loot grabbed on the move. Only low dressing and rare young trees.")]
        public float NearEnd;
        [Tooltip("Short-stop band (bodies, crates, MeatDog carcasses): forest edge.")]
        public float MidEnd;
        [Tooltip("Hard cap on scatter distance. Large = the whole land strip is forest, out to the far shore.")]
        public float MaxDistance;
        [Tooltip("Grass may start this close to the centerline (ballast edge).")]
        public float GrassFrom;
        [Tooltip("Bushes, rocks and props keep their footprint this far from the centerline (train half width + margin).")]
        public float PropClearance;
        [Tooltip("Trees keep their crown this far from the centerline.")]
        public float TreeClearance;
        [Tooltip("Half width of the cut under the power line (pylons stand PowerLineSettings.LateralOffset to the left).")]
        public float PowerLineClearing;
        [Tooltip("No scatter this close to a station facade line (beyond half the station depth).")]
        public float FacadeMargin;
        [Tooltip("Side of one scatter patch, m. A 200 m tile holds (200/PatchSize)^2 patches, each with its own recipe.")]
        public float PatchSize;
        [Tooltip("Far band (edge of the map): the forest gets openly wrong here; undergrowth thins out.")]
        public float FarFrom;

        public static ForestZones Default => new()
        {
            NearEnd = 25f,
            MidEnd = 90f,
            MaxDistance = 1000f,
            FarFrom = 220f,
            GrassFrom = 3.4f,
            PropClearance = 4.5f,
            TreeClearance = 9f,
            PowerLineClearing = 11f,
            FacadeMargin = 14f,
            PatchSize = 50f,
        };
    }

    /// <summary>How often the forest is wrong. Normal patches get a quiet oddity; deep patches may be anomalies.</summary>
    [Serializable]
    public struct ForestStrangeness
    {
        [Range(0f, 1f)] public float OddityNear;
        [Range(0f, 1f)] public float OddityMid;
        [Range(0f, 1f)] public float OddityDeep;
        [Tooltip("Chance a deep patch is replaced by an anomaly (rows, square glade, ring...).")]
        [Range(0f, 1f)] public float AnomalyDeep;
        [Tooltip("Chance a far-band patch is an anomaly (half of them from the openly impossible far set).")]
        [Range(0f, 1f)] public float AnomalyFar;
        [Tooltip("Chance a leg gets one snow hill at the far edge of the land.")]
        [Range(0f, 1f)] public float MountainPerLeg;
        [Tooltip("Hill scale range (the pack mountains are 300-400 m wide at 1).")]
        public Vector2 MountainScale;
        [Tooltip("Hill center distance from the track, m (deep band only, never seen from the train).")]
        public Vector2 MountainDistance;

        public static ForestStrangeness Default => new()
        {
            OddityNear = 0.08f,
            OddityMid = 0.18f,
            OddityDeep = 0.3f,
            AnomalyDeep = 0.2f,
            AnomalyFar = 0.45f,
            MountainPerLeg = 0.3f,
            MountainScale = new Vector2(0.28f, 0.4f),
            MountainDistance = new Vector2(175f, 215f),
        };
    }

    /// <summary>
    /// Forest dressing of the land left of the track: Winter_pack prefabs by piece, distance bands and strangeness.
    /// Built by IRON MAW/Railroad/Rebuild Forest Kit (prefab lists and sizes); numbers are edited by hand.
    /// RailroadGenerator scatters one forest per leg (ForestBuilder).
    /// </summary>
    [CreateAssetMenu(fileName = "ForestKit", menuName = "Scriptable Objects/Procedural/Forest Kit")]
    public class ForestKitSO : ScriptableObject
    {
        [SerializeField] private ForestPieceSet[] _pieces = Array.Empty<ForestPieceSet>();
        [SerializeField] private ForestZones _zones = ForestZones.Default;
        [SerializeField] private ForestStrangeness _strangeness = ForestStrangeness.Default;
        [Tooltip("Global density multiplier for trees and undergrowth (WebGL / iGPU budget knob).")]
        [SerializeField, Range(0.25f, 2f)] private float _density = 1f;
        [Tooltip("Loose loot by distance from the track (null = none).")]
        [SerializeField] private FieldLootSO _fieldLoot;

        [NonSerialized] private ForestPrefab[][] _byPiece;

        public FieldLootSO FieldLoot => _fieldLoot;
        public ForestZones Zones => _zones;
        public ForestStrangeness Strangeness => _strangeness;
        public float Density => _density;

        public ForestPrefab[] Get(ForestPiece piece)
        {
            if (_byPiece == null)
            {
                _byPiece = new ForestPrefab[Enum.GetValues(typeof(ForestPiece)).Length][];
                foreach (ForestPieceSet set in _pieces)
                    if (set != null) _byPiece[(int)set.Piece] = set.Prefabs;
            }
            return _byPiece[(int)piece] ?? Array.Empty<ForestPrefab>();
        }

#if UNITY_EDITOR
        public void EditorSetPieces(ForestPieceSet[] pieces)
        {
            _pieces = pieces;
            _byPiece = null;
        }

        private void OnValidate() => _byPiece = null;
#endif
    }
}
