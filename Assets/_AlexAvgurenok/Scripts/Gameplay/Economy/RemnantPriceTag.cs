using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The beige card tag on every Remnant: prints the parent Remnant's money value (up to 999) on both faces.
    /// The print is a tiny point-filtered texture made at runtime, ~1.3 cm of card per texel, with chunky 3x5 digits
    /// so the number stays readable in the 640x360 frame. One texture + material per distinct value, shared.
    /// UV layout comes from the RemnantTag model (E:\Programs\3d\Models\RemnantTag\remnant_tag.py): the full UV span is 40x10 cm,
    /// left half = one face (eyelet on the left), right half = the other face (eyelet on the right).
    /// Placed on the Remnant prefabs by IRON MAW/Economy/Attach Remnant Tags.
    /// </summary>
    [DisallowMultipleComponent]
    public partial class RemnantPriceTag : MonoBehaviour
    {
        public const int MaxValue = 999;

        // 30x8 texels on a 40x10 cm UV span: one texel ~1.3 cm, so a 3x5 digit is a 4x6 cm stamp with 1.3 cm strokes.
        private const int TexWidth = 30;
        private const int TexHeight = 8;
        private const int FaceWidth = TexWidth / 2;
        private const int PrintLeft = 3;          // texels kept clear around the eyelet
        private const int GlyphWidth = 3;
        private const int GlyphHeight = 5;
        private const int GlyphGap = 1;

        // 3x5 digits (the most legible at a few pixels), rows top to bottom, bit 2 = left column.
        [NoAutoStaticsCleanup]
        private static readonly byte[] Glyphs =
        {
            0b111, 0b101, 0b101, 0b101, 0b111, // 0
            0b010, 0b110, 0b010, 0b010, 0b111, // 1
            0b111, 0b001, 0b111, 0b100, 0b111, // 2
            0b111, 0b001, 0b011, 0b001, 0b111, // 3
            0b101, 0b101, 0b111, 0b001, 0b001, // 4
            0b111, 0b100, 0b111, 0b001, 0b111, // 5
            0b111, 0b100, 0b111, 0b101, 0b111, // 6
            0b111, 0b001, 0b001, 0b010, 0b010, // 7
            0b111, 0b101, 0b111, 0b101, 0b111, // 8
            0b111, 0b101, 0b111, 0b001, 0b111, // 9
        };

        [AutoStaticsCleanup]
        private static readonly Dictionary<int, Material> MaterialsByValue = new();

        [SerializeField] private Renderer _renderer;
        [Tooltip("PSX Lit material with vertex color on; cloned per value with the printed texture as Base Map.")]
        [SerializeField] private Material _template;
        [SerializeField] private Color32 _paper = new(208, 190, 150, 255);
        [SerializeField] private Color32 _ink = new(36, 28, 22, 255);

        private void Start()
        {
            if (_renderer == null || _template == null)
            {
                Debug.LogError($"[{nameof(RemnantPriceTag)}] Renderer or template material missing on '{name}': rerun IRON MAW/Economy/Attach Remnant Tags.", this);
                return;
            }
            var remnant = GetComponentInParent<Remnant>();
            if (remnant == null)
            {
                Debug.LogError($"[{nameof(RemnantPriceTag)}] No Remnant above '{name}'.", this);
                return;
            }
            _renderer.sharedMaterial = MaterialFor(remnant.Money);
        }

        private Material MaterialFor(int value)
        {
            value = Mathf.Clamp(value, 0, MaxValue);
            if (MaterialsByValue.TryGetValue(value, out Material cached) && cached != null) return cached;

            var material = new Material(_template) { name = $"{_template.name}_{value}" };
            material.mainTexture = Print(value);
            MaterialsByValue[value] = material;
            return material;
        }

        private Texture2D Print(int value)
        {
            var pixels = new Color32[TexWidth * TexHeight];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = _paper;

            string digits = value.ToString();
            int textWidth = digits.Length * (GlyphWidth + GlyphGap) - GlyphGap;
            int printWidth = FaceWidth - PrintLeft;
            int top = (TexHeight + GlyphHeight) / 2 - 1; // texture row of the glyph's first line (rows count up)
            for (int face = 0; face < 2; face++)
            {
                // Face 0: eyelet on the left, print to its right. Face 1 is seen from behind: eyelet on the right.
                int left = face * FaceWidth + (face == 0 ? PrintLeft : 0) + (printWidth - textWidth) / 2;
                for (int c = 0; c < digits.Length; c++)
                {
                    int glyph = (digits[c] - '0') * GlyphHeight;
                    int x0 = left + c * (GlyphWidth + GlyphGap);
                    for (int row = 0; row < GlyphHeight; row++)
                        for (int col = 0; col < GlyphWidth; col++)
                            if ((Glyphs[glyph + row] & (1 << (GlyphWidth - 1 - col))) != 0)
                                pixels[(top - row) * TexWidth + x0 + col] = _ink;
                }
            }

            var texture = new Texture2D(TexWidth, TexHeight, TextureFormat.RGBA32, mipChain: false)
            {
                name = $"RemnantPriceTag_{value}",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            texture.SetPixels32(pixels);
            texture.Apply(updateMipmaps: false,makeNoLongerReadable: true);
            return texture;
        }
    }
}
