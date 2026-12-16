using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// What one station's pedestals hold: per category, the prefab index (into ShopGoods.Prefabs) of each display spot.
    /// Pure and deterministic from the station's shop seed (StationPlan.ShopSeed), so every machine rolls the same stock
    /// with no traffic; only what was sold is replicated (StationShop).
    /// </summary>
    public sealed class ShopStock
    {
        /// <summary>
        /// Spots per pedestal the sold mask can address: 16 categories x 4 spots in a ulong (no stand has more than 4).
        /// Was 8 x 8 until the 9th category: 1UL << 64 wraps to bit 0 in C#, a cigarette sale marked the harpoon sold.
        /// </summary>
        public const int MaxSpots = 4;

        private readonly Dictionary<ShopCategory, int[]> _items = new();

        public static ShopStock Roll(StationShopSettingsSO settings, ulong shopSeed)
        {
            var stock = new ShopStock();
            if (settings == null) return stock;

            var rng = new DeterministicRNG(shopSeed);
            foreach (ShopGoods goods in settings.Pedestals)
            {
                // Drawn in asset order, one stream per station: the same settings give the same shop everywhere.
                if (goods == null || goods.Prefabs.Length == 0) continue;
                int min = Math.Clamp(goods.MinCount, 0, MaxSpots);
                int max = Math.Clamp(Math.Max(goods.MinCount, goods.MaxCount), 0, MaxSpots);
                int count = rng.Range(min, max + 1);
                if (goods.DistinctPrefabs) count = Math.Min(count, goods.Prefabs.Length);

                var picks = new List<int>(goods.Prefabs.Length);
                for (int i = 0; i < goods.Prefabs.Length; i++) picks.Add(i);
                if (goods.DistinctPrefabs) rng.Shuffle(picks);

                var items = new int[count];
                for (int i = 0; i < count; i++)
                    items[i] = goods.DistinctPrefabs ? picks[i] : rng.Range(0, goods.Prefabs.Length);
                stock._items[goods.Category] = items;
            }
            return stock;
        }

        /// <summary>Items on display for a pedestal category (empty if none).</summary>
        public IReadOnlyList<int> Get(ShopCategory category) =>
            _items.TryGetValue(category, out int[] items) ? items : Array.Empty<int>();

        public bool TryGetPrefab(StationShopSettingsSO settings, ShopCategory category, int spot, out HeldItemBase prefab)
        {
            prefab = null;
            ShopGoods goods = settings != null ? settings.GetPedestal(category) : null;
            IReadOnlyList<int> items = Get(category);
            if (goods == null || spot < 0 || spot >= items.Count) return false;
            int index = items[spot];
            if (index < 0 || index >= goods.Prefabs.Length) return false;
            prefab = goods.Prefabs[index];
            return prefab != null;
        }

        /// <summary>Bit of a pedestal spot in StationShop's sold mask.</summary>
        public static int SoldBit(ShopCategory category, int spot)
        {
            int bit = (int)category * MaxSpots + spot;
            if (spot < 0 || spot >= MaxSpots || bit >= 64)
                Debug.LogError($"[{nameof(ShopStock)}] {category} spot {spot} has no bit in the 64-bit sold mask.");
            return bit;
        }
    }
}
