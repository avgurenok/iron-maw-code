using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Single source of truth for what an item gives the furnace. Shared by the furnace (server classifies the real
    /// item, the owner classifies for instant FX) and the Fuel Catalog editor, so balance numbers and the game agree.
    /// </summary>
    public static class FuelRules
    {
        [NoAutoStaticsCleanup]
        private static readonly List<HeldItemBase> PouchContentsBuffer = new();

        /// <summary>
        /// False if the furnace refuses the item: NonCombustible, or a pouch holding anything NonCombustible
        /// (one protected item keeps the whole pouch out, or the furnace would eat a story key).
        /// A pouch's own pressure excludes its contents; the furnace feeds each content separately.
        /// </summary>
        public static bool TryGetFuel(HeldItemBase item, out FuelCategory category, out float pressure)
        {
            category = item.FuelCategory;
            pressure = 0f;

            if (category == FuelCategory.NonCombustible) return false;
            if (item is Pouch pouch && !CanBurnContents(pouch)) return false;

            pressure = PressureOf(item);
            return true;
        }

        /// <summary>Pressure the item feeds, ignoring refusal. A body pays all of its pieces: butchering is no multiplier.</summary>
        public static float PressureOf(HeldItemBase item)
        {
            int pieces = item is IMeatSource meat ? Mathf.Max(1, meat.MeatPieces) : 1;
            return item.FuelPressure * pieces;
        }

        // Category only, no recursion: pouches don't nest, and recursing would reuse the shared buffer mid-loop.
        private static bool CanBurnContents(Pouch pouch)
        {
            pouch.GetContents(PouchContentsBuffer);
            foreach (HeldItemBase content in PouchContentsBuffer)
                if (content != null && content.FuelCategory == FuelCategory.NonCombustible) return false;
            return true;
        }
    }
}
