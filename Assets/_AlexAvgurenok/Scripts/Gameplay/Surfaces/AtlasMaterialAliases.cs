using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Runtime clones of atlas materials (station palettes) -> their source, so footsteps still resolve per entry.</summary>
    public static partial class AtlasMaterialAliases
    {
        [AutoStaticsCleanup]
        private static readonly Dictionary<Material, Material> Sources = new();

        public static void Register(Material clone, Material source) => Sources[clone] = source;
        public static void Unregister(Material clone) => Sources.Remove(clone);

        public static Material Resolve(Material material) =>
            material != null && Sources.TryGetValue(material, out Material source) ? source : material;
    }
}
