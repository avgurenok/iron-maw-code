using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Random meat-fall sound that never repeats the previous pick (shared by landing and the furnace).</summary>
    public static partial class MeatFallSfx
    {
        private static readonly SFXType[] Variants =
        {
            SFXType.MeatFall0, SFXType.MeatFall1, SFXType.MeatFall2, SFXType.MeatFall3,
        };

        [AutoStaticsCleanup]
        private static int _last = -1;

        public static SFXType Next()
        {
            int i = Random.Range(0, Variants.Length);
            if (i == _last) i = (i + 1 + Random.Range(0, Variants.Length - 1)) % Variants.Length;
            _last = i;
            return Variants[i];
        }
    }
}
