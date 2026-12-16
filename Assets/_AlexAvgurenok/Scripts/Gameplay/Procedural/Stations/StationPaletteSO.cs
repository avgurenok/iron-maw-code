using System;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>How a kit atlas entry reacts to a station color scheme.</summary>
    public enum StationPaletteRole : byte
    {
        /// <summary>Outer facade and megastructure: tint multiplied by the scheme Shell color.</summary>
        Shell,
        /// <summary>Hall walls, floors, concrete: tint multiplied by the scheme Wall color.</summary>
        Wall,
        /// <summary>Paint, enamel, fabric: tint replaced by the scheme Accent color.</summary>
        Accent,
        /// <summary>Doors and painted steel: tint multiplied by the scheme Metal color.</summary>
        Metal,
    }

    [Serializable]
    public struct StationPaletteEntryRole
    {
        [Tooltip("Kit atlas palette entry (KitAtlas.asset order).")]
        public int Entry;
        public StationPaletteRole Role;
        [Tooltip("Material name, for humans only.")]
        public string Note;
    }

    /// <summary>One curated look. Shell/Wall/Metal are multipliers (keep them light), Accent is the final paint color. sRGB.</summary>
    [Serializable]
    public struct StationColorScheme
    {
        public string Name;
        [Tooltip("Relative pick chance; common = 1, rare = 0.2.")]
        [Min(0f)] public float Weight;
        public Color Shell;
        public Color Wall;
        public Color Accent;
        public Color Metal;
        [Tooltip("Ceiling lamp color of the station (sRGB, saturated enough to survive the LUT). Alpha 0 = keep the kit lamp color.")]
        public Color Lamp;
    }

    /// <summary>A scheme resolved for one station seed (hue/saturation jitter applied): everything a station needs to look consistent.</summary>
    public readonly struct StationLook
    {
        public readonly string Name;
        /// <summary>Linear multipliers / paint, see <see cref="StationPaletteRole"/>.</summary>
        public readonly Color Shell, Wall, Accent, Metal;
        /// <summary>Lamp color, sRGB (Light.color). Alpha 0 = keep the kit color.</summary>
        public readonly Color Lamp;
        public readonly float Hue, Saturation;

        public StationLook(string name, Color shell, Color wall, Color accent, Color metal, Color lamp, float hue, float sat)
        {
            Name = name; Shell = shell; Wall = wall; Accent = accent; Metal = metal; Lamp = lamp; Hue = hue; Saturation = sat;
        }

        public bool HasLamp => Lamp.a > 0f;
    }

    /// <summary>
    /// Per-station recolor of the kit atlas: a station gets a clone of the atlas material with its own 256 x 2 palette
    /// (a few KB, built once per station). No MaterialPropertyBlock (SRP Batcher stays on), one extra material per
    /// visible station, zero per-frame cost. Entries not listed (lamps, darkness, rubber, brass, paper) stay as baked.
    /// </summary>
    [CreateAssetMenu(menuName = "IRON MAW/Station Palette", fileName = "StationPalette")]
    public sealed class StationPaletteSO : ScriptableObject
    {
        private static readonly int PaletteId = Shader.PropertyToID("_AtlasPalette");

        [SerializeField] private Material _sourceMaterial;
        [SerializeField] private StationPaletteEntryRole[] _roles = Array.Empty<StationPaletteEntryRole>();
        [SerializeField] private StationColorScheme[] _schemes = Array.Empty<StationColorScheme>();
        [Tooltip("Random hue shift of the whole scheme, degrees.")]
        [SerializeField, Range(0f, 30f)] private float _hueJitter = 6f;
        [Tooltip("Random saturation scale range of the whole scheme.")]
        [SerializeField] private Vector2 _saturationScale = new(0.9f, 1.2f);
        [Tooltip("How far the station interior fog albedo moves toward the lamp color (0 = the profile's own fog, 1 = lamp hue). Brightness stays the profile's.")]
        [SerializeField, Range(0f, 1f)] private float _fogTint = 0.55f;

        public Material SourceMaterial => _sourceMaterial;

        /// <summary>A new material + palette for this seed (caller owns both), null when misconfigured.</summary>
        public Material Create(ulong seed, string label, out Texture2D palette)
        {
            palette = null;
            if (_sourceMaterial == null || _schemes.Length == 0)
            {
                Debug.LogError($"[{nameof(StationPaletteSO)}] {name}: no source material or schemes.", this);
                return null;
            }
            if (_sourceMaterial.GetTexture(PaletteId) is not Texture2D source || !source.isReadable)
            {
                Debug.LogError($"[{nameof(StationPaletteSO)}] {name}: {_sourceMaterial.name} has no readable _AtlasPalette.", this);
                return null;
            }

            StationLook look = Resolve(seed);
            Color shell = look.Shell, wall = look.Wall, accent = look.Accent, metal = look.Metal;

            Color[] pixels = source.GetPixels(); // row 0 = tint (linear) + vertex color strength
            int width = source.width;
            foreach (StationPaletteEntryRole r in _roles)
            {
                if (r.Entry < 0 || r.Entry >= width) continue;
                Color c = pixels[r.Entry];
                Color rgb = r.Role switch
                {
                    StationPaletteRole.Shell => c * shell,
                    StationPaletteRole.Wall => c * wall,
                    StationPaletteRole.Accent => accent,
                    _ => c * metal,
                };
                pixels[r.Entry] = new Color(rgb.r, rgb.g, rgb.b, c.a);
            }

            palette = new Texture2D(width, source.height, source.format, false, true)
            {
                name = $"T_StationPalette_{label}", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
            };
            palette.SetPixels(pixels);
            palette.Apply(false, true); // GPU only
            var material = new Material(_sourceMaterial) { name = $"{_sourceMaterial.name}_{label}" };
            material.SetTexture(PaletteId, palette);
            Debug.Log($"[{nameof(StationPaletteSO)}] {label}: scheme {look.Name}, hue {look.Hue * 360f:+0;-0}, sat x{look.Saturation:0.00}");
            return material;
        }

        /// <summary>The look of a station seed; deterministic, same on every machine. Needs at least one scheme.</summary>
        public StationLook Resolve(ulong seed)
        {
            var rng = new DeterministicRNG(seed);
            StationColorScheme scheme = Pick(rng.NextFloat());
            float hue = rng.Range(-_hueJitter, _hueJitter) / 360f;
            float sat = rng.Range(_saturationScale.x, _saturationScale.y);
            Color lamp = scheme.Lamp.a > 0f ? ShiftSrgb(scheme.Lamp, hue, sat) : default;
            return new StationLook(scheme.Name, Shift(scheme.Shell, hue, sat), Shift(scheme.Wall, hue, sat),
                Shift(scheme.Accent, hue, sat), Shift(scheme.Metal, hue, sat), lamp, hue, sat);
        }

        /// <summary>Interior fog albedo for a look: the profile's albedo pulled toward the lamp hue at the same brightness.</summary>
        public Color FogAlbedo(Color baseline, in StationLook look)
        {
            if (!look.HasLamp) return baseline;
            float baseLum = Luma(baseline);
            float lampLum = Mathf.Max(Luma(look.Lamp), 0.01f);
            Color target = look.Lamp * (baseLum / lampLum);
            Color c = Color.Lerp(baseline, target, _fogTint);
            c.a = baseline.a;
            return c;
        }

        private static float Luma(Color c) => 0.299f * c.r + 0.587f * c.g + 0.114f * c.b;

        private StationColorScheme Pick(float t)
        {
            float total = 0f;
            foreach (StationColorScheme s in _schemes) total += s.Weight;
            if (total <= 0f) return _schemes[Mathf.Min((int)(t * _schemes.Length), _schemes.Length - 1)];
            float x = t * total;
            foreach (StationColorScheme s in _schemes)
            {
                x -= s.Weight;
                if (x < 0f) return s;
            }
            return _schemes[^1];
        }

        /// <summary>sRGB color shifted in HSV, returned linear.</summary>
        private static Color Shift(Color srgb, float hue, float satScale) => ShiftSrgb(srgb, hue, satScale).linear;

        private static Color ShiftSrgb(Color srgb, float hue, float satScale)
        {
            Color.RGBToHSV(srgb, out float h, out float s, out float v);
            return Color.HSVToRGB(Mathf.Repeat(h + hue, 1f), Mathf.Clamp01(s * satScale), v, true);
        }
    }
}
