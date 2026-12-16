using System;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.Gameplay
{
    [Serializable]
    public class LoadoutHudStyle
    {
        [Tooltip("Screen anchor of the doll (0,0 = bottom-left).")]
        public Vector2 Anchor = new(0f, 0f);
        [Tooltip("Bottom-left corner of the doll sprite, 270p pixels from the anchor.")]
        public Vector2 Offset = new(3f, 3f);
        // Palette taken from the health heart (HealthIndicator), so the doll and the heart read as one set.
        [Tooltip("Body outline.")]
        public Color32 EdgeColor = new(152, 34, 37, 255);
        [Tooltip("Outline facing up/right: the heart is lit from the same side.")]
        public Color32 LitEdgeColor = new(204, 56, 52, 255);
        [Tooltip("Inner seams: sweater hem, boot tops.")]
        public Color32 SeamColor = new(48, 8, 12, 255);
        public Color32 HairColor = new(40, 7, 11, 235);
        public Color32 HairShineColor = new(92, 18, 22, 235);
        public Color32 SweaterColor = new(104, 20, 23, 235);
        [Tooltip("A shade darker than the sweater, so the sleeve reads as its own shape at the shoulder.")]
        public Color32 SleeveColor = new(84, 15, 18, 235);
        public Color32 PantsColor = new(72, 12, 15, 235);
        public Color32 BootColor = new(40, 7, 11, 235);
        [Tooltip("Slot rings; an occupied slot is filled with it.")]
        public Color32 SlotColor = new(186, 170, 126, 255);
        [Tooltip("1 px shadow around the doll and slots so they read on snow.")]
        public Color32 HaloColor = new(12, 2, 4, 170);
    }

    /// <summary>
    /// Loadout doll: a back-view pixel figure (its right side = the player's right hand) with hollow slots that fill
    /// when occupied. Mirrors HeldItemSlots: hand (under the right palm), pockets Left/Right on the hips, Back on the
    /// upper back, hat on the head; the ear slot replaces the pocket whose item rides on the ear; a Big item in hand
    /// adds an occupied fake slot under the left palm. Owner only, on the HUD canvas (1 unit = 1 frame pixel).
    /// Polls the owner's slot state each frame and redraws the sprite only when it changes. Hidden for a ghost.
    /// </summary>
    public class LoadoutIndicator : MonoBehaviour
    {
        // 37x40 back view, slim cartoon A-pose: big round head with drooping side locks, narrow shoulders, thick sleeves growing out of the torso sides with an angled cut end (no hands); top row first.
        // Zones: h hair, s hair shine, # sweater, a sleeve, p pants, b boots, + inner seam, e armhole line (outline color), . empty.
        private static readonly string[] DollGlyph =
        {
            "..............hhhhhhhhh..............",
            ".............hhhhhhhhhhh.............",
            "............hhhshhhhsshhh............",
            "............hhshhhhhhhshh............",
            "...........hhhhhhhhhhhshhh...........",
            "..........hhhhhhhhhhhhhhhhh..........",
            "..........hhhhhhhhhhhhhhhhh..........",
            ".........hh.hhhhhhhhhhhhh.hh.........",
            ".........h..hhhhhhhhhhhhh..h.........",
            "..............hhhhhhhhh..............",
            "................#####................",
            ".............###########.............",
            "............#############............",
            "...........aaae#######eaaa...........",
            "..........aaaae#######eaaaa..........",
            "..........aaaae#######eaaaa..........",
            ".........aaaa.#########.aaaa.........",
            "........aaaa..#########..aaaa........",
            ".......aaaa...#########...aaaa.......",
            ".......aaaa...#########...aaaa.......",
            "......aaaa....#########....aaaa......",
            "......++++....#########....++++......",
            ".....aaaa.....#########.....aaaa.....",
            ".....aa......###########......aa.....",
            ".............+++++++++++.............",
            "..............pppp.pppp..............",
            "..............pppp.pppp..............",
            "..............pppp.pppp..............",
            "..............pppp.pppp..............",
            "..............pppp.pppp..............",
            "..............pppp.pppp..............",
            "..............pppp.pppp..............",
            "..............pppp.pppp..............",
            "..............pppp.pppp..............",
            "..............pppp.pppp..............",
            "..............++++.++++..............",
            "..............bbbb.bbbb..............",
            "..............bbbb.bbbb..............",
            "..............bbbb.bbbb..............",
            ".............bbbbb.bbbbb.............",
        };

        private static readonly string[] CircleGlyph = { ".###.", "#...#", "#...#", "#...#", ".###." };
        private static readonly string[] SquareGlyph = { "#####", "#...#", "#...#", "#...#", "#####" };
        // Belt pouch: a flat box on the waistline, so a filled belt never merges with the filled back square above it.
        private static readonly string[] BeltGlyph = { "#####", "#...#", "#####" };
        private const int Pad = 1; // halo border around the glyph

        private enum Slot { Hat, Ear, Back, PocketLeft, PocketRight, Hand, OffHand, Belt }

        // Slot center in glyph cells (column, row from the top); index = Slot.
        private static readonly Vector2Int[] SlotCenters =
        {
            new(18, 5), new(30, 4), new(18, 18), new(13, 28), new(23, 28), new(32, 27), new(4, 27), new(18, 23),
        };

        private static readonly bool[] SlotIsSquare = { false, false, true, true, true, false, false, true };

        private HeldItemController _items;
        private PlayerHatWearer _hat;
        private LoadoutHudStyle _style;
        private Image _image;
        private Texture2D _texture;
        private Color32[] _pixels;
        private int _width, _height;
        private int _drawnState = -1;

        public static LoadoutIndicator Create(Camera camera, HeldItemController items, PlayerHatWearer hat, LoadoutHudStyle style)
        {
            GameObject root = HudCanvas.CreateLayer(camera, nameof(LoadoutIndicator), HudOrder.Gauges).gameObject;
            var indicator = root.AddComponent<LoadoutIndicator>();
            indicator.Build(items, hat, style);
            return indicator;
        }

        private void Build(HeldItemController items, PlayerHatWearer hat, LoadoutHudStyle style)
        {
            _items = items;
            _hat = hat;
            _style = style;
            _width = DollGlyph[0].Length + Pad * 2;
            _height = DollGlyph.Length + Pad * 2;
            _pixels = new Color32[_width * _height];
            _texture = new Texture2D(_width, _height, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                name = "LoadoutDoll",
            };

            var go = new GameObject("Doll", typeof(RectTransform));
            go.layer = gameObject.layer;
            go.transform.SetParent(transform, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = style.Anchor;
            rect.pivot = Vector2.zero;
            rect.anchoredPosition = style.Offset;
            rect.sizeDelta = new Vector2(_width, _height);
            _image = go.AddComponent<Image>();
            _image.raycastTarget = false;
            _image.sprite = Sprite.Create(_texture, new Rect(0, 0, _width, _height), Vector2.zero, 100f);
            Redraw(ReadState());
        }

        private void OnDestroy()
        {
            if (_image != null && _image.sprite != null) Destroy(_image.sprite);
            if (_texture != null) Destroy(_texture);
        }

        private void Update()
        {
            if (_items == null) return;
            bool visible = !PlayerGhost.LocalIsGhost;
            if (_image.enabled != visible) _image.enabled = visible;
            if (!visible) return;

            int state = ReadState();
            if (state != _drawnState) Redraw(state);
        }

        // Bits per slot: shown (2 * slot) and filled (2 * slot + 1).
        private int ReadState()
        {
            int state = 0;
            HeldItemBase hand = _items.HandItem;
            bool big = hand != null && hand.Size == ItemSize.Big;
            bool anyOnEar = false;

            Set(ref state, Slot.Hat, shown: true, filled: _hat != null && _hat.WornHat != null);
            Set(ref state, Slot.Hand, shown: true, filled: hand != null);
            Set(ref state, Slot.OffHand, shown: big, filled: big);
            SetPocket(ref state, Slot.PocketLeft, PocketSide.Left, ref anyOnEar);
            SetPocket(ref state, Slot.PocketRight, PocketSide.Right, ref anyOnEar);
            SetPocket(ref state, Slot.Back, PocketSide.Back, ref anyOnEar);
            if (_items.BeltEnabled) SetPocket(ref state, Slot.Belt, PocketSide.Belt, ref anyOnEar);
            Set(ref state, Slot.Ear, shown: anyOnEar, filled: anyOnEar);
            return state;
        }

        private void SetPocket(ref int state, Slot slot, PocketSide side, ref bool anyOnEar)
        {
            bool onEar = _items.IsPocketOnEar(side);
            anyOnEar |= onEar;
            Set(ref state, slot, shown: !onEar, filled: _items.PocketItem(side) != null);
        }

        private static void Set(ref int state, Slot slot, bool shown, bool filled)
        {
            int bit = (int)slot * 2;
            if (shown) state |= 1 << bit;
            if (shown && filled) state |= 1 << (bit + 1);
        }

        private void Redraw(int state)
        {
            _drawnState = state;
            Array.Clear(_pixels, 0, _pixels.Length);
            for (int row = 0; row < DollGlyph.Length; row++)
            for (int col = 0; col < DollGlyph[row].Length; col++)
            {
                char c = DollGlyph[row][col];
                if (c == '.') continue;
                bool below = IsBody(row + 1, col), above = IsBody(row - 1, col);
                bool right = IsBody(row, col + 1), left = IsBody(row, col - 1);
                if (below && above && right && left && c != 'e')
                {
                    Put(row, col, ZoneColor(c));
                    continue;
                }
                // Lit rim: open to the top or right, but not a thin tip open on the other side as well.
                bool lit = (!above || !right) && below && left;
                Put(row, col, lit ? _style.LitEdgeColor : _style.EdgeColor);
            }

            // Shadow around the outline only: the translucent interior stays clean.
            AddHalo(minAlpha: 200);

            for (int i = 0; i < SlotCenters.Length; i++)
            {
                if ((state & (1 << (i * 2))) == 0) continue;
                string[] shape = i == (int)Slot.Belt ? BeltGlyph : SlotIsSquare[i] ? SquareGlyph : CircleGlyph;
                DrawSlot(SlotCenters[i], shape, (state & (1 << (i * 2 + 1))) != 0);
            }

            _texture.SetPixels32(_pixels);
            _texture.Apply(false, false);
        }

        private void DrawSlot(Vector2Int center, string[] shape, bool filled)
        {
            int rows = shape.Length, cols = shape[0].Length;
            int top = center.y - rows / 2, left = center.x - cols / 2;
            // Dark ring hugging the slot shape, then the shape: separates it from the body under it.
            for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                if (shape[r][c] != '#') continue;
                PutShadowIfFree(shape, r + 1, c, top, left);
                PutShadowIfFree(shape, r - 1, c, top, left);
                PutShadowIfFree(shape, r, c + 1, top, left);
                PutShadowIfFree(shape, r, c - 1, top, left);
            }
            for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                if (shape[r][c] == '#') Put(top + r, left + c, _style.SlotColor);
                else if (IsSlotInterior(shape, r, c)) Put(top + r, left + c, filled ? _style.SlotColor : _style.HaloColor);
            }
        }

        private void PutShadowIfFree(string[] shape, int r, int c, int top, int left)
        {
            bool inShape = r >= 0 && r < shape.Length && c >= 0 && c < shape[0].Length && (shape[r][c] == '#' || IsSlotInterior(shape, r, c));
            if (!inShape) Put(top + r, left + c, _style.HaloColor);
        }

        private Color32 ZoneColor(char zone) => zone switch
        {
            'h' => _style.HairColor,
            's' => _style.HairShineColor,
            'a' => _style.SleeveColor,
            'p' => _style.PantsColor,
            'b' => _style.BootColor,
            '+' => _style.SeamColor,
            _ => _style.SweaterColor,
        };

        private static bool IsSlotInterior(string[] shape, int r, int c) => r >= 1 && r <= shape.Length - 2 && c >= 1 && c <= shape[0].Length - 2;

        private static bool IsBody(int row, int col) =>
            row >= 0 && row < DollGlyph.Length && col >= 0 && col < DollGlyph[row].Length && DollGlyph[row][col] != '.';

        /// <summary>Glyph cell (row from the top) to the padded texture, bottom row first.</summary>
        private void Put(int row, int col, Color32 color)
        {
            int x = col + Pad, y = _height - 1 - (row + Pad);
            if (x < 0 || x >= _width || y < 0 || y >= _height) return;
            _pixels[y * _width + x] = color;
        }

        private void AddHalo(byte minAlpha)
        {
            var source = (Color32[])_pixels.Clone();
            for (int y = 0; y < _height; y++)
            for (int x = 0; x < _width; x++)
            {
                if (source[y * _width + x].a != 0) continue;
                if (Opaque(source, x + 1, y, minAlpha) || Opaque(source, x - 1, y, minAlpha) ||
                    Opaque(source, x, y + 1, minAlpha) || Opaque(source, x, y - 1, minAlpha))
                    _pixels[y * _width + x] = _style.HaloColor;
            }
        }

        private bool Opaque(Color32[] source, int x, int y, byte minAlpha) =>
            x >= 0 && x < _width && y >= 0 && y < _height && source[y * _width + x].a >= minAlpha;
    }
}
