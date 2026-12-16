using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// One wearable piece: a texture for its slot's shared material (M_Forgotten_Body / _Boots / _Face).
    /// A uniform also carries one texture per damage look; a missing one falls back to the clean texture.
    /// Sold in the outfit meta shop (Id + price on MetaShopItemSO). Built by IRON MAW/Player/Setup Outfits from the T_Body_&lt;Name&gt;_&lt;State&gt; / T_Boots_&lt;Name&gt; textures.
    /// </summary>
    [CreateAssetMenu(menuName = "IRON MAW/Player/Outfit Piece", fileName = "Outfit_")]
    public class OutfitPieceSO : MetaShopItemSO
    {
        [SerializeField] private OutfitSlot _slot;

        [Tooltip("Clean look of a uniform; the only texture of boots and faces.")]
        [SerializeField] private Texture2D _texture;

        [Header("Uniform damage looks (empty = clean texture)")]
        [SerializeField] private Texture2D _bloodied;
        [SerializeField] private Texture2D _torn;
        [SerializeField] private Texture2D _noArm;

        [Header("Menu ID photo (Setup Outfits samples them from the clean texture)")]
        [Tooltip("Main fabric color of the coat (mesh Coat_clean) on the clean texture. Uniforms only.")]
        [SerializeField] private Color32 _portraitCoat = new(156, 138, 108, 255);
        [Tooltip("Main color of the respirator (mesh Respirator) on the clean texture. Uniforms only.")]
        [SerializeField] private Color32 _portraitRespirator = new(36, 36, 44, 255);
        [Tooltip("Coat button color on the clean texture (the button cluster on the coat front). Uniforms only.")]
        [SerializeField] private Color32 _portraitButtons = new(222, 182, 62, 255);

        [Header("Menu wardrobe (IRON MAW/UI/Rebuild Wardrobe Art)")]
        [Tooltip("The piece as it hangs: coat on its hanger / boot pair by the laces. Pivot = top center (the hook or the knot).")]
        [SerializeField] private Texture2D _hangArt;
        [Tooltip("White silhouette of the hang art grown by 1 px on every side (selection outline), same pixel scale.")]
        [SerializeField] private Texture2D _hangOutline;

        [Header("Perks while worn (meta shop bonus; keep the receipt _pros/_cons in sync)")]
        [SerializeField] private OutfitPerks _perks = new();

        public OutfitPerks Perks => _perks;
        public Texture2D HangArt => _hangArt;
        public Texture2D HangOutline => _hangOutline;
        public Color32 PortraitCoat => _portraitCoat;
        public Color32 PortraitRespirator => _portraitRespirator;
        public Color32 PortraitButtons => _portraitButtons;
        public OutfitSlot Slot => _slot;
        public Texture2D Texture => _texture;

        /// <summary>Texture for a damage look. Dead = NoArm (the corpse is dressed like that).</summary>
        public Texture2D TextureFor(ForgottenDamageState state)
        {
            Texture2D look = state switch
            {
                ForgottenDamageState.Bloodied => _bloodied,
                ForgottenDamageState.Torn => _torn,
                ForgottenDamageState.NoArm or ForgottenDamageState.Dead => _noArm,
                _ => null,
            };
            return look != null ? look : _texture;
        }

#if UNITY_EDITOR
        public void EditorSetup(string id, OutfitSlot slot, Texture2D clean, Texture2D bloodied, Texture2D torn, Texture2D noArm)
        {
            EditorSetId(id);
            _slot = slot;
            _texture = clean;
            _bloodied = bloodied;
            _torn = torn;
            _noArm = noArm;
        }

        public void EditorSetHangArt(Texture2D art, Texture2D outline)
        {
            _hangArt = art;
            _hangOutline = outline;
        }

        public void EditorSetPortrait(Color32 coat, Color32 respirator, Color32 buttons)
        {
            _portraitButtons = buttons;
            _portraitCoat = coat;
            _portraitRespirator = respirator;
        }
#endif
    }
}
