using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Every enabled coal piece (CoalSmall/CoalBig) in the scene. Dormant items have their colliders off, so a physics
    /// query cannot answer "is there coal in this crate"; this list can, with no scene search.
    /// </summary>
    public static partial class CoalItemRegistry
    {
        [AutoStaticsCleanup]
        private static readonly List<HeldItemBase> Items = new();

        public static IReadOnlyList<HeldItemBase> All => Items;

        public static void Add(HeldItemBase item)
        {
            if (!Items.Contains(item)) Items.Add(item);
        }

        public static void Remove(HeldItemBase item)
        {
            int last = Items.Count - 1;
            int index = Items.IndexOf(item);
            if (index < 0) return;
            Items[index] = Items[last];
            Items.RemoveAt(last);
        }
    }
}
