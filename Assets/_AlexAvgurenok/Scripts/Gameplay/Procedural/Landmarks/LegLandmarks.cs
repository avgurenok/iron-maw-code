using System.Collections.Generic;
using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>What a landmark point may hold.</summary>
    public enum LandmarkLootKind : byte
    {
        /// <summary>Candidate for a Remnant or coal; only a random few are filled.</summary>
        Loot = 0,
        /// <summary>Always spawned with its own prefab (meat of the cross, junk of a trail).</summary>
        Fixed = 1,
    }

    public struct LandmarkLootSpot
    {
        public LandmarkLootKind Kind;
        public int Landmark;
        public Vector3 Position;
        public float Yaw;
        public HeldItemBase Prefab; // Fixed only
        /// <summary>Fixed items laid flat with random roll (paper, branches); false = upright, yaw only.</summary>
        public bool Tumble;
        /// <summary>Fixed PaperSheet only: the printed text (null = blank sheet).</summary>
        public string Note;
        /// <summary>Requisition tag of the spawned item (trail notes are tagged by Note instead).</summary>
        public ItemOrigin Origin;
        /// <summary>
        /// Field loot only: 0 = always spawns; (0, 1] = leg-condition bonus spot, spawns when the condition's bonus share
        /// over FieldLootSO.ConditionBonusCapacity reaches it.
        /// </summary>
        public float BonusRank;
        /// <summary>Field loot only: the spot is in a FlatAlongLeg (hook) band.</summary>
        public bool HookBand;
    }

    /// <summary>
    /// Root of a leg's landmarks (also their instanced scatter layer). Holds the candidate loot spots in world space;
    /// LandmarkLootSpawner (server) picks and spawns from them. Built the same on every machine.
    /// </summary>
    public sealed partial class LegLandmarks : MonoBehaviour
    {
        [AutoStaticsCleanup] private static List<LegLandmarks> _all = new();

        private readonly List<LandmarkLootSpot> _spots = new();

        public static IReadOnlyList<LegLandmarks> All => _all;
        public int Leg { get; private set; }
        public int LandmarkCount { get; private set; }
        public IReadOnlyList<LandmarkLootSpot> Spots => _spots;

        /// <summary>Seeded stream for the server's pick of filled spots (same on every run of the seed).</summary>
        public DeterministicRNG LootRng { get; private set; }

        public LandmarkKitSO Kit { get; private set; }

        public void Init(LandmarkKitSO kit, int leg, DeterministicRNG lootRng)
        {
            Kit = kit;
            Leg = leg;
            LootRng = lootRng;
        }
        public void AddSpot(LandmarkLootSpot spot) => _spots.Add(spot);
        public void SetLandmarkCount(int count) => LandmarkCount = count;

        private readonly List<LandmarkSite> _sites = new();
        /// <summary>The planned sites of this leg (route space), for checks and balance reports.</summary>
        public IReadOnlyList<LandmarkSite> Sites => _sites;

        public void SetSites(List<LandmarkSite> sites)
        {
            _sites.Clear();
            _sites.AddRange(sites);
            LandmarkCount = sites.Count;
        }

        /// <summary>True once the builder finished every landmark (the spawner snapshots spots only then).</summary>
        public bool IsReady { get; private set; }
        public void MarkReady() => IsReady = true;

        private void Awake() => WorldOrigin.Subscribe(this, delta => ShiftSpots(_spots, delta));

        /// <summary>World-space spot lists follow a rebase (WorldOrigin.Subscribe).</summary>
        public static void ShiftSpots(List<LandmarkLootSpot> spots, Vector3 delta)
        {
            for (int i = 0; i < spots.Count; i++)
            {
                LandmarkLootSpot s = spots[i];
                s.Position += delta;
                spots[i] = s;
            }
        }

        private void OnEnable()
        {
            if (Application.isPlaying) _all.Add(this);
        }

        private void OnDisable() => _all.Remove(this);
    }
}
