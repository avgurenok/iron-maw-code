using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Custom cursor art. Import its textures as Sprite (2D and UI), Point filter, no compression,
    /// no mipmaps, Alpha Is Transparency. Drawn at a whole number of screen pixels per sprite pixel.
    /// </summary>
    [CreateAssetMenu(fileName = "CursorSkinSO", menuName = "Scriptable Objects/CursorSkinSO")]
    public class CursorSkinSO : ScriptableObject
    {
        [Tooltip("Cursor image (pixel art, its drop shadow included).")]
        [SerializeField, RequiredValue] private Sprite _sprite;

        [Tooltip("Point in the image that tracks the real mouse position, normalized 0-1 — " +
                 "same convention as RectTransform.pivot: (0,1) = top-left corner, " +
                 "(0,0) = bottom-left, (0.5,0.5) = center. Keep it on a sprite pixel edge " +
                 "(x / width) so the art stays crisp.")]
        [SerializeField] private Vector2 _pivot = new(0f, 1f);

        [Tooltip("Screen pixels per sprite pixel on a 1080 px tall screen. Scales with the screen height and " +
                 "rounds to a whole number (1080p 2, 1440p 3, 4K 4), so the pixel art never gets uneven pixels.")]
        [SerializeField, Min(0.25f)] private float _pixelScaleAt1080 = 2f;

        [Header("Tint layer")]
        [Tooltip("Optional grey mask drawn over the sprite and colored at runtime (ICustomCursorService.SetTintColor): " +
                 "the coat sleeve of the hand cursor. Same size as the sprite.")]
        [SerializeField] private Sprite _tintMask;

        [Tooltip("Mask grey that prints exactly the tint color; darker greys shade it (the cuff).")]
        [SerializeField, Range(1, 255)] private byte _tintMainShade = 220;

        [Tooltip("Tint until SetTintColor is called: the default Blue uniform's portrait coat.")]
        [SerializeField] private Color32 _defaultTint = new(56, 90, 134, 255);

        [Header("Pressed frame")]
        [Tooltip("Shown while the left mouse button is held. Same canvas size as the sprite, so it shares Pivot. " +
                 "Empty = no pressed frame.")]
        [SerializeField] private Sprite _pressedSprite;
        [Tooltip("Tint mask of the pressed frame (same canvas).")]
        [SerializeField] private Sprite _pressedTintMask;

        [Header("Over text inputs")]
        [Tooltip("Shown while the pointer is over an interactable TMP_InputField (the pencil). Empty = no text frame.")]
        [SerializeField] private Sprite _textSprite;
        [Tooltip("Hotspot of the text sprite (the pencil lead), same convention as Pivot.")]
        [SerializeField] private Vector2 _textPivot = new(0f, 1f);

        public Sprite Sprite => _sprite;
        public Vector2 Pivot => _pivot;
        public Sprite TintMask => _tintMask;
        public Sprite PressedSprite => _pressedSprite;
        public Sprite PressedTintMask => _pressedTintMask;
        public Sprite TextSprite => _textSprite;
        public Vector2 TextPivot => _textPivot;
        public byte TintMainShade => _tintMainShade;
        public Color32 DefaultTint => _defaultTint;

        /// <summary>Whole screen pixels per sprite pixel for this screen height (at least 1).</summary>
        public int PixelScaleFor(int screenHeight) =>
            Mathf.Max(1, Mathf.RoundToInt(_pixelScaleAt1080 * screenHeight / 1080f));
    }
}
