using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Field loot of one leg's forest (on its Forest layer): items already rolled, in world space, waiting for
    /// LandmarkLootSpawner (server) to spawn them near a player or the train. Built the same on every machine.
    /// </summary>
    public sealed partial class LegFieldLoot : MonoBehaviour
    {
        [AutoStaticsCleanup] private static List<LegFieldLoot> _all = new();

        private readonly List<LandmarkLootSpot> _items = new();

        public static IReadOnlyList<LegFieldLoot> All => _all;
        public int Leg { get; private set; }
        /// <summary>Fixed spots: each carries its prefab.</summary>
        public IReadOnlyList<LandmarkLootSpot> Items => _items;

        public void Init(int leg) => Leg = leg;
        public void Add(LandmarkLootSpot spot) => _items.Add(spot);

        /// <summary>FieldLootSO.ConditionBonusCapacity the bonus layer was rolled with (0 = no bonus spots).</summary>
        public float BonusCapacity { get; set; }

        /// <summary>True once the forest of the leg is fully built (the spawner snapshots items only then).</summary>
        public bool IsReady { get; private set; }
        public void MarkReady() => IsReady = true;

        private void Awake() => WorldOrigin.Subscribe(this, delta => LegLandmarks.ShiftSpots(_items, delta));

        private void OnEnable()
        {
            if (Application.isPlaying) _all.Add(this);
        }

        private void OnDisable() => _all.Remove(this);
    }
}
