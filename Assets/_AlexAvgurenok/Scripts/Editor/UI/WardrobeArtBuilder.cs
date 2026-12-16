using Avgurenok.API;
using Avgurenok.Gameplay;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Generated pixel art of the main-menu wardrobe (outfit meta shop), ported from AgentScripts/ShopArt (draw.py coat,
/// iter6.py boot J, icons2.py coin, mockB2.py sparkle). One coat and one boot are drawn once and recolored per piece:
/// coats from OutfitPieceSO portrait colors, boots from three zones of their 64 px texture. No hand art per piece:
/// a new outfit texture + IRON MAW/Player/Setup Outfits (which ends with this builder) gives it its shop art.
/// Also fills each piece's shop text (name, premium, + / - lines) once, from <see cref="DefaultText"/>.
/// </summary>
[Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
public static class WardrobeArtBuilder
{
    public const string Folder = PaperUIKit.TextureFolder + "/Wardrobe";
    public const string CoinPath = Folder + "/Coin.png";
    public const string SparklePath = Folder + "/Sparkle.png";
    public const string SparkleSmallPath = Folder + "/SparkleSmall.png";
    public const string PegPath = Folder + "/Peg.png";
    public const string NailPath = Folder + "/Nail.png";
    public const string ReceiptEdgePath = Folder + "/ReceiptEdge.png";
    public const string CloseXPath = Folder + "/CloseX.png";
    public const string TagHolePath = Folder + "/TagHole.png";
    public const string StickerPath = Folder + "/Sticker.png";
    public const string HangerPath = Folder + "/Hanger.png";
    /// <summary>Sticker art size in pixels; shown at 3 screen px per art px (1080p reference).</summary>
    public static readonly Vector2Int StickerSize = new(64, 20);
    private const string CatalogPath = "Assets/_AlexAvgurenok/Settings/Player/Outfits/OutfitCatalog.asset";
    private const string OutfitTextureDir = "Assets/_AlexAvgurenok/Materials&Textures/PLAYER_(forgotten)/Textures";

    [MenuItem("IRON MAW/UI/Rebuild Wardrobe Art")]
    private static void Menu() => Debug.Log("[WardrobeArtBuilder] " + Build());

    public static string Build()
    {
        Directory.CreateDirectory(Folder);
        var catalog = AssetDatabase.LoadAssetAtPath<OutfitCatalogSO>(CatalogPath);
        if (catalog == null) return "no OutfitCatalog at " + CatalogPath;

        Write(CoinPath, Paint(Coin, CoinPalette, 0));
        Write(SparklePath, Paint(Sparkle, SparklePalette, 0));
        Write(SparkleSmallPath, Paint(SparkleSmall, SparklePalette, 0));
        Write(PegPath, Outlined(Paint(Peg, PegPalette, 1)));
        Write(NailPath, Paint(Nail, NailPalette, 0));
        Write(CloseXPath, Paint(CloseX, new() { ['O'] = Ink }, 0));
        Write(TagHolePath, Paint(TagHole, new() { ['O'] = Ink, ['R'] = new Color32(120, 110, 96, 255) }, 0));
        WriteReceiptEdge();
        WriteSticker();
        Write(HangerPath, EmptyHanger());

        int pieces = 0;
        foreach (OutfitSlot slot in new[] { OutfitSlot.Uniform, OutfitSlot.Boots })
            foreach (OutfitPieceSO piece in catalog.Of(slot).Where(p => p != null))
            {
                FillText(piece);
                Pixels icon, hang;
                if (slot == OutfitSlot.Uniform)
                {
                    Dictionary<char, Color32> pal = CoatPalette(piece);
                    icon = Paint(Coat, pal, 1);
                    hang = HangingCoat(pal);
                }
                else
                {
                    Dictionary<char, Color32> pal = BootPalette(piece);
                    icon = Paint(Boot, pal, 1);
                    hang = HangingPair(pal);
                }
                string stem = $"{Folder}/{piece.Id}";
                Write(stem + ".icon.png", icon);
                Write(stem + ".hang.png", hang);
                Write(stem + ".outline.png", Grown(hang, slot == OutfitSlot.Uniform ? CoatHookRows : 0));
                piece.EditorSetIcon(AssetDatabase.LoadAssetAtPath<Texture2D>(stem + ".icon.png"));
                piece.EditorSetHangArt(AssetDatabase.LoadAssetAtPath<Texture2D>(stem + ".hang.png"),
                    AssetDatabase.LoadAssetAtPath<Texture2D>(stem + ".outline.png"));
                EditorUtility.SetDirty(piece);
                pieces++;
            }
        AssetDatabase.SaveAssets();
        return $"{pieces} pieces + shared art in {Folder}.";
    }

    // ─── Shop text (design 2026-12-07; bonuses land in phases 3-5) ───────────

    private static void FillText(OutfitPieceSO piece)
    {
        if (piece.EditorHasShopText) return; // hand-tuned assets win
        (string name, bool premium, string[] pros, string[] cons) = DefaultText(piece.Id);
        piece.EditorSetShopText(name, premium, pros, cons);
    }

    public static (string name, bool premium, string[] pros, string[] cons) DefaultText(string id) => id switch
    {
        "uniform.blue" => ("BLUE", false, new[] { "STANDARD ISSUE" }, null),
        "boots.camel" => ("CAMEL", false, new[] { "STANDARD ISSUE" }, null),
        "uniform.brickred" => ("BRICK RED", false, new[] { "CIGARETTES AT EVERY SHIFT START", "CIGARETTES HEAL MORE" }, null),
        "uniform.signalyellow" => ("SIGNAL YELLOW", false, new[] { "THE CREW SEES YOUR COAT IN FOG" }, null),
        "uniform.royalpurple" => ("POLAR GUARD", true, new[] { "ONE MORE BELT SLOT FOR A SMALL ITEM" },
            new[] { "YOU TAKE MORE DAMAGE" }),
        "boots.safetyorange" => ("SAFETY ORANGE", false, new[] { "MORE HEALTH" }, null),
        "boots.oxblood" => ("OXBLOOD", false, new[] { "SPRINTING TIRES YOU LESS" }, null),
        "boots.executive" => ("POLAR GUARD", true, new[] { "HEAVY ITEMS SLOW YOU LESS" },
            new[] { "MONSTERS SEE YOU SOONER AND ATTACK MORE" }),
        _ => (Spaced(id[(id.IndexOf('.') + 1)..]), false, null, null),
    };

    private static string Spaced(string s) => s.ToUpperInvariant();

    // ─── Shapes (rows top-down; '.' = clear) ──────────────────────────────

    private static readonly Color32 Ink = new(24, 20, 22, 255);
    private static readonly Color32 Wood = new(150, 104, 60, 255);
    private static readonly Color32 WoodDark = new(96, 64, 36, 255);
    private static readonly Color32 Steel = new(176, 176, 172, 255);
    private static readonly Color32 SteelDark = new(112, 112, 110, 255);
    private static readonly Color32 Lace = new(184, 164, 128, 255); // tan: dark laces vanished on the desk

    // Coat 20x23 (user 2026-12-08: narrow, sloping shoulders, sleeves close to the body, never a bodybuilder's):
    // O outline, M main, D dark, L light, T trim, B button, S collar lining. Placket on column 10.
    private static readonly string[] Coat =
    {
        "........OOOO........",
        "......OOSSSSOO......",
        ".....OLTSSSSTMO.....",
        "...OOLMMTSSTMMDOO...",
        "..OLLMMMMTTMMMMDDO..",
        ".OLMMMMMMMTMMMMMMDO.",
        ".OLMMMMBMMTMBMMMMDO.",
        ".OLMOMMMMMTMMMMOMDO.",
        ".OLMOMMMMMTMMMMOMDO.",
        ".OLMOMMBMMTMBMMOMDO.",
        ".OMMOMMMMMTMMMMOMDO.",
        ".OMMOLMMMMTMMMDOMDO.",
        ".OMMOLMBMMTMBMDOMDO.",
        ".OMMOLMMMMTMMMDOMDO.",
        ".OMMOLMMMMTMMMDOMDO.",
        ".OTTOLMMMMTMMMDOTTO.",
        ".OTTOLMMMMTMMMDOTTO.",
        "..OOOLMMMMTMMMDOOO..",
        "....OLMMMMTMMMDO....",
        "....OLMMMMTMMMDO....",
        "....OTTTTTTTTTTO....",
        "....OTTTTTTTTTTO....",
        ".....OOOOOOOOOO.....",
    };

    // Boot J 22x21 (user's pick, model-faithful): C/c cuff band (2 rows), M upper, P toe cap, X cap highlight, Q/q sole.
    private static readonly string[] Boot =
    {
        "..OOOOOOOOOOOOO.......",
        "..OCCCCCCCCCCcO.......",
        "..OCCCCCCCCCccO.......",
        "..OLMMMMMMMMDDO.......",
        "..OLMMMMMMMMDDO.......",
        "...OLMMMMMMMDDO.......",
        "...OLMMMMMMMDO........",
        "...OLMMMMMMMDO........",
        "...OLMMMMMMMDO........",
        "...OLMMMMMMMDO........",
        "...OLMMMMMMMMDO.......",
        "..OLMMMMMMMMMMDO......",
        "..OLMMMMMMMMMMMDOO....",
        "..OLMMMMMMMMMMMMXXOO..",
        "..OLMMMMMMMMMMMXXPPPO.",
        "..OLMMMMMMMMMMMXPPPPPO",
        "..OLMMMMMMMMMMMPPPPPpO",
        "..OQQQQQQQQQQQQQQQQQQO",
        "..OQQQQQQQQQQQQQQQQQQO",
        "..OqqqOqOqqqqqqqqqqqqO",
        "..OOOO.O.OOOOOOOOOOOOO",
    };

    private static readonly string[] Coin =
    {
        "....OOOOO....",
        "..OOYYYYYOO..",
        ".OYYHHHHHYyO.",
        ".OYHYOOOYyyO.",
        "OYHYOYYYOYyyO",
        "OYHYYOOYYYyyO",
        "OYHYYYYOYYyyO",
        "OYHYOYYYOYyyO",
        ".OYYyOOOyyyO.",
        ".OYyyyyyyyyO.",
        "..OOyyyyyOO..",
        "....OOOOO....",
    };

    private static readonly string[] Sparkle =
    {
        ".....O.....",
        ".....W.....",
        "....OWO....",
        "....WWW....",
        "..OWWWWWO..",
        "OWWWWWWWWWO",
        "..OWWWWWO..",
        "....WWW....",
        "....OWO....",
        ".....W.....",
        ".....O.....",
    };

    private static readonly string[] SparkleSmall = { "..O..", "..W..", "OWWWO", "..W..", "..O.." };

    // Clothes peg 5x10: two wooden jaws and a steel spring.
    private static readonly string[] Peg =
    {
        "WWDWW",
        "WWDWW",
        "WWDWW",
        "SSSSS",
        "WWDWW",
        "WWDWW",
        "WWDWW",
        "WWDWW",
        ".WDW.",
        ".WDW.",
    };

    private static readonly string[] Nail = { ".OOO.", "OHSSO", "OSSdO", "OSddO", ".OOO." };

    private static readonly string[] CloseX =
    {
        "OO......OO",
        "OOO....OOO",
        ".OOO..OOO.",
        "..OOOOOO..",
        "...OOOO...",
        "...OOOO...",
        "..OOOOOO..",
        ".OOO..OOO.",
        "OOO....OOO",
        "OO......OO",
    };

    private static readonly string[] TagHole = { ".RRR.", "ROOOR", "ROOOR", "ROOOR", ".RRR." };

    private static readonly Dictionary<char, Color32> CoinPalette = new()
    {
        ['O'] = Ink, ['Y'] = new Color32(232, 184, 64, 255), ['y'] = new Color32(176, 124, 40, 255), ['H'] = new Color32(252, 236, 150, 255),
    };

    private static readonly Dictionary<char, Color32> SparklePalette = new()
    {
        ['W'] = new Color32(255, 236, 160, 255), ['O'] = new Color32(200, 150, 60, 255),
    };

    private static readonly Dictionary<char, Color32> PegPalette = new()
    {
        ['W'] = Wood, ['D'] = WoodDark, ['S'] = Steel,
    };

    private static readonly Dictionary<char, Color32> NailPalette = new()
    {
        ['O'] = Ink, ['H'] = new Color32(230, 230, 226, 255), ['S'] = Steel, ['d'] = SteelDark,
    };

    private static Color32 Shade(Color32 c, float k) =>
        new((byte)Mathf.Clamp(c.r * k, 0, 255), (byte)Mathf.Clamp(c.g * k, 0, 255), (byte)Mathf.Clamp(c.b * k, 0, 255), 255);

    // A 64 px dark navy upper read as a black hole at icon size; lift dark zones to a readable minimum.
    private static Color32 Readable(Color32 c, float minLuma = 64f)
    {
        float luma = 0.3f * c.r + 0.59f * c.g + 0.11f * c.b;
        return luma >= minLuma || luma < 1f ? c : Shade(c, minLuma / luma);
    }

    // Hem / cuff trim strip of the 256 px T_Body_*_Clean layout (pixels, top-down): navy on Blue, black on PolarGuard.
    private static readonly RectInt TrimZone = new(41, 195, 6, 50);

    /// <summary>Coat colors: main + buttons from the piece portrait, trim sampled from the Clean texture
    /// (a light coat with black trim must not get a gray main-color shade).</summary>
    private static Dictionary<char, Color32> CoatPalette(OutfitPieceSO piece)
    {
        Color32 main = piece.PortraitCoat;
        Color32[] px = LoadPixels(piece, 256);
        // Floor just under the Blue navy (luma ~37) so a black trim stays apart from the Ink outline.
        Color32 trim = px != null ? Readable(Zone(px, 256, TrimZone), 34f) : Shade(main, 0.45f);
        return new()
        {
            ['O'] = Ink, ['M'] = main, ['D'] = Shade(main, 0.72f), ['L'] = Shade(main, 1.22f), ['T'] = trim,
            ['B'] = piece.PortraitButtons, ['S'] = new Color32(200, 186, 170, 255),
        };
    }

    /// <summary>Raw pixels of the piece's Clean texture read from disk (import settings ignored); null + error if
    /// it is missing, outside the outfit texture folder or not <paramref name="size"/> square.</summary>
    private static Color32[] LoadPixels(OutfitPieceSO piece, int size)
    {
        string path = piece.Texture != null ? AssetDatabase.GetAssetPath(piece.Texture) : null;
        var tex = new Texture2D(2, 2);
        try
        {
            if (path != null && path.StartsWith(OutfitTextureDir) && tex.LoadImage(File.ReadAllBytes(path))
                && tex.width == size && tex.height == size)
                return tex.GetPixels32();
            Debug.LogError($"[WardrobeArtBuilder] {piece.Id}: texture missing or not {size}x{size} ({path}); default colors.", piece);
            return null;
        }
        finally { Object.DestroyImmediate(tex); }
    }

    // ─── Boot colors from the texture zones ───────────────────────────────

    // Zones of the 64 px boot texture layout (pixels, top-down), shared by every T_Boots_*: the star-shaped
    // upper in the middle, the toe cap / welt as the background on the right, the sole as the strip on the left.
    private static readonly RectInt UpperZone = new(18, 24, 20, 28);
    private static readonly RectInt CapZone = new(46, 29, 12, 11);
    private static readonly RectInt SoleZone = new(2, 24, 4, 12);
    // Cuff band at the shaft top: the narrow vertical strip right of the upper (x 38-41, y 22-55).
    private static readonly RectInt CuffZone = new(38, 23, 4, 32);

    private static Dictionary<char, Color32> BootPalette(OutfitPieceSO piece)
    {
        Color32 upper = new(128, 122, 112, 255), cap = new(110, 88, 70, 255), sole = new(81, 77, 72, 255),
            cuff = new(215, 204, 179, 255);
        Color32[] px = LoadPixels(piece, 64);
        if (px != null)
        {
            upper = Zone(px, 64, UpperZone);
            cap = Zone(px, 64, CapZone);
            sole = Zone(px, 64, SoleZone);
            cuff = Zone(px, 64, CuffZone);
        }
        upper = Readable(upper);
        cap = Readable(cap, 72f);
        sole = Readable(sole, 40f);
        cuff = Readable(cuff, 44f); // a black cuff stays dark, just apart from the Ink outline
        return new Dictionary<char, Color32>
        {
            ['O'] = Ink, ['M'] = upper, ['D'] = Shade(upper, 0.72f), ['L'] = Shade(upper, 1.2f),
            ['C'] = cuff, ['c'] = Shade(cuff, 0.78f),
            ['P'] = cap, ['p'] = Shade(cap, 0.75f), ['X'] = Shade(cap, 1.3f), ['Q'] = sole, ['q'] = Shade(sole, 0.7f),
        };
    }

    // Mean of the fullest 4-bit bucket inside the zone.
    private static Color32 Zone(Color32[] px, int size, RectInt zone)
    {
        var area = new List<Color32>();
        for (int y = zone.yMin; y < zone.yMax; y++)
        for (int x = zone.xMin; x < zone.xMax; x++)
            area.Add(px[(size - 1 - y) * size + x]);
        var best = area.GroupBy(p => (p.r >> 4) << 8 | (p.g >> 4) << 4 | p.b >> 4).OrderByDescending(g => g.Count()).First();
        return new Color32((byte)best.Average(p => p.r), (byte)best.Average(p => p.g), (byte)best.Average(p => p.b), 255);
    }

    // ─── Composites ───────────────────────────────────────────────────────

    /// <summary>
    /// A wooden coat hanger: steel '?' hook over a short neck, arms sloping 1:2 down to rounded tips, and (empty only)
    /// the steel trouser bar between the tips. <paramref name="apexY"/> = top of the arms; the hook needs 6 rows above.
    /// </summary>
    private static void DrawHanger(Pixels img, int cx, int apexY, int half, bool bar)
    {
        // Hook: top arc, right side down, tip curling back on the left.
        // Neck and arms: wood over a dark underside.
        for (int dx = 0; dx <= half; dx++)
        {
            int y = apexY + dx / 2;
            img.Set(cx - dx, y, Wood); img.Set(cx - dx, y + 1, WoodDark);
            img.Set(cx + dx, y, Wood); img.Set(cx + dx, y + 1, WoodDark);
        }
        img.Set(cx - 1, apexY - 1, Wood); img.Set(cx, apexY - 1, Wood); img.Set(cx + 1, apexY - 1, Wood); // the neck
        int tipY = apexY + half / 2;
        img.Set(cx - half, tipY + 2, WoodDark); img.Set(cx + half, tipY + 2, WoodDark); // rounded tips
        if (!bar) return;
        int barY = tipY + 4;
        for (int x = cx - half + 1; x <= cx + half - 1; x++) img.Set(x, barY, Steel);
        img.Set(cx - half + 1, barY - 1, SteelDark); img.Set(cx + half - 1, barY - 1, SteelDark);
    }

    /// <summary>
    /// Bare steel wire hook (no ink ring: outlined it read as a '?'): the stem rises from the neck, arcs over to the
    /// right and curls down on the left. <paramref name="neckY"/> = the wooden neck's row; the hook takes 4 rows above.
    /// </summary>
    private static void DrawHook(Pixels img, int cx, int neckY)
    {
        img.Set(cx, neckY - 1, SteelDark);               // stem
        img.Set(cx + 1, neckY - 2, Steel);                 // rising right
        img.Set(cx + 1, neckY - 3, Steel);
        img.Set(cx, neckY - 4, Steel); img.Set(cx - 1, neckY - 4, Steel); // arc top
        img.Set(cx - 2, neckY - 3, SteelDark);             // curling down on the left
        img.Set(cx - 2, neckY - 2, SteelDark);
    }

    // Narrower than the coat's shoulders: a coat on it hides the arms completely.
    private const int HangerHalf = 9;

    /// <summary>Art row (from the top of a .hang.png coat) inside the hook's curl: where the rope or nail passes.</summary>
    public const float CoatHookRow = 2.5f;

    /// <summary>The same for the empty Hanger.png (its hook starts a row lower).</summary>
    public const float HangerHookRow = 3.5f;

    /// <summary>Hook pixels that pass BEHIND the rope, art px from the image center (x from..to): the rising right
    /// side of the hook. A short rope piece is drawn over them, so the hook reads as hung on the line.</summary>
    public static readonly Vector2 CoatHookBack = new(0.8f, 2.2f);
    public static readonly Vector2 HangerHookBack = new(0.3f, 1.7f);

    /// <summary>An empty hanger (shop clotheslines: tells the eye what holds the coats). Pivot = top center (hook).</summary>
    private static Pixels EmptyHanger()
    {
        var img = new Pixels(HangerHalf * 2 + 3, 7 + HangerHalf / 2 + 7);
        DrawHanger(img, HangerHalf + 1, 7, HangerHalf, bar: true);
        img = Outlined(img);
        DrawHook(img, HangerHalf + 1, 6);
        return img;
    }

    /// <summary>
    /// Coat on its hanger (user 2026-12-08: the arms are INSIDE the coat): only a small hook and the wooden neck show
    /// above the collar, and the bar is glimpsed across the inner neckline. Top center = the hook = the swing pivot.
    /// </summary>
    private static Pixels HangingCoat(Dictionary<char, Color32> pal)
    {
        const int margin = 1, coatY = 6;
        int cx = 10 + margin; // the placket column = the image center
        var img = new Pixels(20 + margin * 2, coatY + 23 + 1);
        // A 3 px wooden neck right over the collar, then the bare steel hook on it.
        img.Set(cx - 1, 5, Wood); img.Set(cx, 5, Wood); img.Set(cx + 1, 5, Wood);
        img = Outlined(img);
        DrawHook(img, cx, 5);
        img.Stamp(Paint(Coat, pal, 0), margin, coatY);
        // The hanger bar seen through the neck opening, over the collar lining.
        for (int x = 8; x <= 11; x++) img.Set(x + margin, coatY + 1, Wood);
        img.Set(cx, coatY + 2, WoodDark);
        return img;
    }

    /// <summary>A boot pair hung by its laces: the back boot a shade darker, the laces meet in a knot at the top center.</summary>
    private static Pixels HangingPair(Dictionary<char, Color32> pal)
    {
        const int laceRows = 9, offset = 13, margin = 1;
        Pixels boot = Paint(Boot, pal, 1);
        var darker = pal.ToDictionary(kv => kv.Key, kv => kv.Key == 'O' ? kv.Value : Shade(kv.Value, 0.78f));
        Pixels back = Paint(Boot, darker, 1);
        var img = new Pixels(boot.Width + offset + margin * 2, boot.Height + laceRows + margin);
        int knotX = img.Width / 2, knotY = margin;
        // Laces from each shaft top (about a third in) up to the knot.
        int shaftA = margin + 1 + 8, shaftB = shaftA + offset, shaftTop = laceRows + margin;
        img.Line(shaftA, shaftTop, knotX, knotY + 1, Lace);
        img.Line(shaftB, shaftTop, knotX, knotY + 1, Lace);
        img.Set(knotX - 1, knotY, Lace); img.Set(knotX, knotY, Lace); img.Set(knotX + 1, knotY, Lace);
        img.Stamp(back, margin + offset, laceRows);
        img.Stamp(boot, margin, laceRows);
        return img;
    }

    /// <summary>Cream vinyl sticker: rounded corners, a darker die-cut edge, a gloss line under the top edge.</summary>
    private static void WriteSticker()
    {
        int w = StickerSize.x, h = StickerSize.y;
        const int r = 4;
        var fill = new Color32(244, 232, 196, 255);
        var edge = new Color32(150, 120, 60, 255);
        var gloss = new Color32(255, 250, 232, 255);
        var img = new Pixels(w, h);
        bool Inside(int x, int y)
        {
            if (x < 0 || y < 0 || x >= w || y >= h) return false;
            int cx = Mathf.Clamp(x, r, w - 1 - r), cy = Mathf.Clamp(y, r, h - 1 - r);
            float dx = x - cx, dy = y - cy;
            return dx * dx + dy * dy <= r * r + 1;
        }
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (!Inside(x, y)) continue;
            bool border = !Inside(x - 1, y) || !Inside(x + 1, y) || !Inside(x, y - 1) || !Inside(x, y + 1);
            img.Set(x, y, border ? edge : y == 2 && x > r && x < w - r - 8 ? gloss : fill);
        }
        Write(StickerPath, img);
        // A 9-sliced sprite: the sticker is cut to the balance's width without stretching its corners.
        var importer = (TextureImporter)AssetImporter.GetAtPath(StickerPath);
        importer.textureType = TextureImporterType.Sprite;
        importer.spriteImportMode = SpriteImportMode.Single;
        importer.spriteBorder = new Vector4(r + 1, r + 1, r + 1, r + 1);
        importer.filterMode = FilterMode.Point;
        importer.mipmapEnabled = false;
        importer.SaveAndReimport();
    }

    private static void WriteReceiptEdge()
    {
        // One tooth of the torn receipt bottom: white paper down to a point, clear around; tiled by uvRect.
        const int w = 12, h = 8;
        var img = new Pixels(w, h);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            float half = (h - y) * (w / 2f) / h; // the tooth narrows downward
            if (Mathf.Abs(x + 0.5f - w / 2f) <= half) img.Set(x, y, new Color32(255, 255, 255, 255));
        }
        Write(ReceiptEdgePath, img, TextureWrapMode.Repeat);
    }

    // ─── Pixel canvas ─────────────────────────────────────────────────────

    private sealed class Pixels
    {
        public readonly int Width, Height;
        public readonly Color32[] Data; // top-down

        public Pixels(int width, int height)
        {
            Width = width;
            Height = height;
            Data = new Color32[width * height];
        }

        public Color32 Get(int x, int y) => x < 0 || y < 0 || x >= Width || y >= Height ? default : Data[y * Width + x];

        public void Set(int x, int y, Color32 c)
        {
            if (x >= 0 && y >= 0 && x < Width && y < Height) Data[y * Width + x] = c;
        }

        public void Stamp(Pixels src, int ox, int oy)
        {
            for (int y = 0; y < src.Height; y++)
            for (int x = 0; x < src.Width; x++)
            {
                Color32 c = src.Data[y * src.Width + x];
                if (c.a > 0) Set(ox + x, oy + y, c);
            }
        }

        public void Line(int x0, int y0, int x1, int y1, Color32 c)
        {
            int dx = Mathf.Abs(x1 - x0), dy = -Mathf.Abs(y1 - y0), sx = x0 < x1 ? 1 : -1, sy = y0 < y1 ? 1 : -1, err = dx + dy;
            while (true)
            {
                Set(x0, y0, c);
                if (x0 == x1 && y0 == y1) return;
                int e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }

        public Color32[] BottomUp()
        {
            var result = new Color32[Data.Length];
            for (int y = 0; y < Height; y++)
                System.Array.Copy(Data, y * Width, result, (Height - 1 - y) * Width, Width);
            return result;
        }
    }

    private static Pixels Paint(string[] rows, Dictionary<char, Color32> pal, int margin)
    {
        int w = rows.Max(r => r.Length);
        var img = new Pixels(w + margin * 2, rows.Length + margin * 2);
        for (int y = 0; y < rows.Length; y++)
        for (int x = 0; x < rows[y].Length; x++)
            if (pal.TryGetValue(rows[y][x], out Color32 c))
                img.Set(x + margin, y + margin, c);
        return img;
    }

    /// <summary>Ink ring (4-neighbors) around every opaque pixel that is not ink already; needs a 1 px margin.</summary>
    private const int CoatHookRows = 5; // rows 0..4 of a .hang.png coat = the steel hook (no outline around it)

    /// <summary>
    /// White silhouette grown by 1 px (8 neighbours) on a canvas 1 px larger on every side: the selection outline.
    /// The top <paramref name="skipRows"/> source rows (a coat's hook) are left out.
    /// </summary>
    private static Pixels Grown(Pixels src, int skipRows)
    {
        var img = new Pixels(src.Width + 2, src.Height + 2);
        var white = new Color32(255, 255, 255, 255);
        for (int y = 0; y < img.Height; y++)
        for (int x = 0; x < img.Width; x++)
        {
            bool hit = false;
            for (int dy = -1; dy <= 1 && !hit; dy++)
            for (int dx = -1; dx <= 1 && !hit; dx++)
                hit = y - 1 + dy >= skipRows && src.Get(x - 1 + dx, y - 1 + dy).a > 0;
            if (hit) img.Set(x, y, white);
        }
        return img;
    }

    private static Pixels Outlined(Pixels src)
    {
        var img = new Pixels(src.Width, src.Height);
        System.Array.Copy(src.Data, img.Data, src.Data.Length);
        for (int y = 0; y < src.Height; y++)
        for (int x = 0; x < src.Width; x++)
        {
            if (src.Get(x, y).a > 0) continue;
            if (src.Get(x - 1, y).a > 0 || src.Get(x + 1, y).a > 0 || src.Get(x, y - 1).a > 0 || src.Get(x, y + 1).a > 0)
                img.Set(x, y, Ink);
        }
        return img;
    }

    private static void Write(string path, Pixels img, TextureWrapMode wrap = TextureWrapMode.Clamp) =>
        PaperUIKit.WritePng(path, img.BottomUp(), wrap, FilterMode.Point, img.Width);
}
