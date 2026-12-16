using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Carrier beacon lamp colors: every beacon on sale gets one (seeded by station, stand and spot, so the vitrine shows
    /// the color the buyer gets), it rides the item and the mount as a byte. Bright, saturated, hue-spaced; no dark tones.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class BeaconPalette
    {
        // ~30 degrees apart on the hue wheel, a few nudged toward the more legible side (cyan, violet).
        private static readonly Color[] Colors =
        {
            new(1.00f, 0.18f, 0.12f), // red
            new(1.00f, 0.45f, 0.05f), // orange
            new(1.00f, 0.75f, 0.20f), // tungsten amber
            new(0.95f, 1.00f, 0.15f), // yellow
            new(0.50f, 1.00f, 0.10f), // lime
            new(0.10f, 1.00f, 0.35f), // green
            new(0.10f, 1.00f, 0.85f), // aqua
            new(0.15f, 0.70f, 1.00f), // sky blue
            new(0.25f, 0.35f, 1.00f), // blue
            new(0.60f, 0.25f, 1.00f), // violet
            new(1.00f, 0.20f, 0.95f), // magenta
            new(1.00f, 0.35f, 0.60f), // pink
        };

        /// <summary>Index of the default (headlight-like) amber, for a beacon spawned outside the shop (cheats).</summary>
        public const byte Default = 2;

        public static int Count => Colors.Length;

        public static Color Get(byte index) => Colors[index % Colors.Length];

        /// <summary>A purer version for the distant glow: the weakest channel pulled toward 0, brightest back to 1
        /// (the HDR core clips toward white, so the halo needs all the hue it can get).</summary>
        public static Color Vivid(Color c)
        {
            float min = Mathf.Min(c.r, Mathf.Min(c.g, c.b)) * 0.85f;
            var v = new Color(c.r - min, c.g - min, c.b - min, 1f);
            float max = Mathf.Max(v.r, Mathf.Max(v.g, v.b));
            return max > 0.001f ? v / max : c;
        }

        /// <summary>Same on every client (the shop's display and the server's sale agree), different every run: keyed
        /// by the station's shop seed (StationPlan.ShopSeed, from the run seed), not its index (was always red at S1).</summary>
        public static byte ForShopSpot(ulong shopSeed, ShopCategory category, int spot)
        {
            unchecked
            {
                ulong x = shopSeed ^ ((ulong)(int)category * 0x9E3779B97F4A7C15UL) ^ ((ulong)(spot + 1) * 0xC2B2AE3D27D4EB4FUL);
                x ^= x >> 33;
                x *= 0xFF51AFD7ED558CCDUL;
                x ^= x >> 33;
                x *= 0xC4CEB9FE1A85EC53UL;
                x ^= x >> 33;
                return (byte)(x % (ulong)Colors.Length);
            }
        }

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private const float GlassWhiten = 0.25f;

        /// <summary>Tints the lamp glass submesh (material named *Lamp*, PSX Lit Unlit: shows Base Color as is) of each
        /// renderer: Base Color = color x brightness.</summary>
        public static void ApplyToLamp(Renderer[] renderers, Color color, float brightness, MaterialPropertyBlock block)
        {
            foreach (Renderer r in renderers)
            {
                if (r == null) continue;
                Material[] materials = r.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    if (materials[i] == null || !materials[i].name.Contains("Lamp")) continue;
                    r.GetPropertyBlock(block, i);
                    // Hot glass: a quarter of the way to white, so dark hues (blue, violet) still read as a lit lamp.
                    Color c = Color.Lerp(color, Color.white, GlassWhiten) * brightness;
                    c.a = 1f;
                    block.SetColor(BaseColorId, c);
                    r.SetPropertyBlock(block, i);
                }
            }
        }
    }
}
