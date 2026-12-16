using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// The 256 hair colors, one byte per choice (profile, cloud record, lobby data, synced registry). Laid out as a
    /// 16 x 16 table so the picker reads like a swatch card:
    ///   row 0        16 greys, black to white;
    ///   rows 1-2     32 natural hair tones (blacks, browns, auburn, ginger, blondes, silvers);
    ///   rows 3-15    13 rows of 16 evenly spaced hues, from deep and dark through pure to pale and muted.
    /// The index order is part of the save format: never reorder or recolor existing entries; changing a color only
    /// changes how an old choice looks, but moving one changes who has it.
    /// </summary>
    public static class HairPalette
    {
        public const int Count = 256;
        public const int Columns = 16;

        // Below this relative luminance a nickname is printed as is; above it the color is darkened (hue kept) so
        // pale hair stays readable on the paper.
        private const float PaperMaxLuminance = 0.55f;

        private const int Hues = 16;

        // Saturation / value of each hue row (rows 3-15 of the table), dark to light.
        [NoAutoStaticsCleanup]
        private static readonly (float s, float v)[] HueRows =
        {
            (1.00f, 0.22f), (1.00f, 0.38f), (1.00f, 0.55f), (1.00f, 0.72f), (1.00f, 0.90f),
            (0.78f, 1.00f), (0.55f, 1.00f), (0.34f, 1.00f),
            (0.62f, 0.78f), (0.46f, 0.62f), (0.34f, 0.46f), (0.24f, 0.34f), (0.18f, 0.74f),
        };

        [NoAutoStaticsCleanup]
        private static readonly uint[] Natural =
        {
            0x0B0B0B, 0x1C1410, 0x2B1D14, 0x3B2A1E, 0x4A3322, 0x5C4033, 0x6E4B33, 0x7A5538,
            0x8B5A2B, 0x9C6B3E, 0xA87444, 0xB8864E, 0xC99A5E, 0xD6AE72, 0xE2C288, 0xEED69F,
            0xF5E6BC, 0xA5381D, 0xB8451F, 0xC9582A, 0xD96B2F, 0xE58A44, 0x8F2D1B, 0x6E1F14,
            0xF2EFE6, 0xD8D4CC, 0xB5B1A8, 0x8C887F, 0x6A665F, 0x4A4742, 0x3A2A2A, 0x5A3A3A,
        };

        [NoAutoStaticsCleanup]
        private static readonly Color32[] Table = Build();

        public static Color32 ColorOf(byte index) => Table[index];

        public static byte RandomIndex() => (byte)Random.Range(0, Count);

        /// <summary>The hair color adjusted for text on the paper (light colors darkened, the rest untouched).</summary>
        public static Color32 ForPaper(Color32 color)
        {
            float luminance = (0.2126f * color.r + 0.7152f * color.g + 0.0722f * color.b) / 255f;
            if (luminance <= PaperMaxLuminance) return color;
            float k = PaperMaxLuminance / luminance;
            return new Color32((byte)(color.r * k), (byte)(color.g * k), (byte)(color.b * k), 255);
        }

        public static string ToHex(Color32 color) => ColorUtility.ToHtmlStringRGB(color);

        private static Color32[] Build()
        {
            var table = new Color32[Count];
            int i = 0;
            for (int g = 0; g < Columns; g++)
            {
                byte level = (byte)Mathf.RoundToInt(g * 255f / (Columns - 1));
                table[i++] = new Color32(level, level, level, 255);
            }
            foreach (uint rgb in Natural)
                table[i++] = new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
            foreach ((float s, float v) in HueRows)
            {
                for (int h = 0; h < Hues; h++)
                    table[i++] = Color.HSVToRGB(h / (float)Hues, s, v);
            }
            return table;
        }
    }
}
