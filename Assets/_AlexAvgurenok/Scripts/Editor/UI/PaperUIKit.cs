using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using Avgurenok.Gameplay;
using Avgurenok.UI;
using System.IO;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Building blocks for the paper menus: sheets, typed lines, form rows and controls in ink on paper.
/// Everything is laid out in 1920x1080 reference pixels; the font is monospace (VGA 8x16), so a character
/// is exactly half the font size wide and widths can be computed from label lengths.
/// </summary>
[NoAutoStaticsCleanup]
public static class PaperUIKit
{
    public const string FontPath = "Assets/TextMesh Pro/Resources/Fonts & Materials/PxPlus_IBM_VGA8 SDF.asset";
    public const string TextureFolder = "Assets/_AlexAvgurenok/Materials&Textures/_ui";
    public const string GrainPath = TextureFolder + "/PaperGrain.png";
    public const string DeskPath = TextureFolder + "/Desk.png";
    public const string CheckMarkPath = TextureFolder + "/CheckMark.png";
    public const string FullscreenIconPath = TextureFolder + "/FullscreenIcon.png";
    public const string HighlighterPath = TextureFolder + "/Highlighter.png";
    public const string TapePath = TextureFolder + "/Tape.png";
    public const string PortraitPath = TextureFolder + "/Portrait.png";
    public const string PortraitHairPath = TextureFolder + "/PortraitHair.png";
    public const string PortraitCoatPath = TextureFolder + "/PortraitCoat.png";
    public const string PortraitRespiratorPath = TextureFolder + "/PortraitRespirator.png";
    public const string PortraitButtonsPath = TextureFolder + "/PortraitButtons.png";
    public const string StampFramePath = TextureFolder + "/StampFrame.png";
    public const string DashPath = TextureFolder + "/Dash.png";
    /// <summary>Own material preset: the font's default one carries the old terminal's HDR face color.</summary>
    public const string InkMaterialPath = TextureFolder + "/PaperInk_VGA8.mat";

    public const float Title = 56f;
    public const float Heading = 36f;
    public const float Body = 28f;
    public const float Small = 22f;
    public const float Tiny = 18f;
    public const float LineHeight = 50f;

    public static readonly Vector2 A4 = new(720f, 960f); // 680 before the print-size bump
    public static readonly Vector2 Memo = new(820f, 500f);

    private static TMP_FontAsset _font;
    private static Texture2D _grain;
    private static Material _ink;

    public static TMP_FontAsset Font => _font != null ? _font : _font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(FontPath);
    public static Texture2D Grain => _grain != null ? _grain : _grain = AssetDatabase.LoadAssetAtPath<Texture2D>(GrainPath);
    public static Material InkMaterial => _ink != null ? _ink : _ink = AssetDatabase.LoadAssetAtPath<Material>(InkMaterialPath);

    /// <summary>
    /// Plain UI material for finished pixel art on a tilted card (the ID photo): the retro cell resampling turned its
    /// 4 px art pixels into dithered mush. RetroUILook leaves graphics with a non-default material alone.
    /// </summary>
    public const string CrispMaterialPath = TextureFolder + "/UI_Crisp.mat";

    public static Material CrispMaterial
    {
        get
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(CrispMaterialPath);
            if (mat != null) return mat;
            mat = new Material(Shader.Find("UI/Default")) { name = "UI_Crisp" };
            AssetDatabase.CreateAsset(mat, CrispMaterialPath);
            return mat;
        }
    }

    /// <summary>
    /// Printed size for a design size. The retro ink shader reads glyphs on 2 px cells at 1080p, so body sizes
    /// (VGA8 at 18-28 = 1.1-1.75 px per font pixel) broke up; everything up to 36 prints 4 larger, at least MinPrint. Headlines stay.
    /// Builders keep passing design sizes; widths (CharWidth) and auto line heights follow the printed size.
    /// </summary>
    public static float Print(float size) => size <= 36f ? Mathf.Max(size + 4f, MinPrint) : size;

    // Faded hints at 22 (1.4 px per VGA8 pixel) still broke up on the cells; 24 = 1.5 px reads.
    private const float MinPrint = 24f;

    /// <summary>
    /// TMP character spacing (em/100) on all paper print: VGA8's one-pixel gap vanished on the retro cells and
    /// words ran together. CharWidth includes it.
    /// </summary>
    public const float LetterSpacing = 10f;

    public static float CharWidth(float size) => Print(size) * (0.5f + LetterSpacing * 0.01f);

    // ─── Rects ────────────────────────────────────────────────────────────────

    public static RectTransform Node(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.layer = LayerMask.NameToLayer("UI");
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        return rt;
    }

    public static RectTransform Stretch(RectTransform rt, float left = 0, float right = 0, float top = 0, float bottom = 0)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.offsetMin = new Vector2(left, bottom);
        rt.offsetMax = new Vector2(-right, -top);
        return rt;
    }

    public static RectTransform Place(RectTransform rt, Vector2 anchor, Vector2 position, Vector2 size)
    {
        rt.anchorMin = rt.anchorMax = anchor;
        rt.pivot = anchor;
        rt.anchoredPosition = position;
        rt.sizeDelta = size;
        return rt;
    }

    public static LayoutElement Layout(Component c, float height = -1, float width = -1, float flexW = -1, float flexH = -1)
    {
        var le = c.GetComponent<LayoutElement>() ?? c.gameObject.AddComponent<LayoutElement>();
        if (height >= 0) { le.preferredHeight = height; le.minHeight = height; }
        if (width >= 0) { le.preferredWidth = width; le.minWidth = width; }
        if (flexW >= 0) le.flexibleWidth = flexW;
        if (flexH >= 0) le.flexibleHeight = flexH;
        return le;
    }

    public static VerticalLayoutGroup Column(RectTransform rt, float spacing = 0, RectOffset padding = null)
    {
        var v = rt.gameObject.AddComponent<VerticalLayoutGroup>();
        v.spacing = spacing;
        v.padding = padding ?? new RectOffset();
        v.childControlWidth = true;
        v.childControlHeight = true;
        v.childForceExpandWidth = true;
        v.childForceExpandHeight = false;
        return v;
    }

    public static HorizontalLayoutGroup RowGroup(RectTransform rt, float spacing = 16, TextAnchor align = TextAnchor.MiddleLeft)
    {
        var h = rt.gameObject.AddComponent<HorizontalLayoutGroup>();
        h.spacing = spacing;
        h.childAlignment = align;
        h.childControlWidth = true;
        h.childControlHeight = true;
        h.childForceExpandWidth = false;
        h.childForceExpandHeight = false;
        return h;
    }

    // ─── Ink ──────────────────────────────────────────────────────────────────

    public static TextMeshProUGUI Ink(Transform parent, string name, string text, float size, Color color,
        TextAlignmentOptions align = TextAlignmentOptions.Left, bool wrap = false)
    {
        var rt = Node(name, parent);
        var t = rt.gameObject.AddComponent<TextMeshProUGUI>();
        t.font = Font;
        t.fontSharedMaterial = InkMaterial;
        t.text = text;
        t.fontSize = Print(size);
        t.characterSpacing = LetterSpacing;
        t.color = color;
        t.alignment = align;
        t.textWrappingMode = wrap ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;
        t.overflowMode = TextOverflowModes.Overflow;
        t.raycastTarget = false;
        t.richText = true;
        if (IsWords(text)) t.gameObject.AddComponent<LocText>().SetKey(text);
        return t;
    }

    /// <summary>Printed words get a LocText; glyphs, numbers and blanks don't.</summary>
    private static bool IsWords(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (char ch in text)
            if (ch is >= 'A' and <= 'Z' or >= 'a' and <= 'z') return true;
        return false;
    }

    /// <summary>A line of print inside a vertical column: fixed height, full width.</summary>
    public static TextMeshProUGUI Line(Transform column, string text, float size, Color color,
        TextAlignmentOptions align = TextAlignmentOptions.Left, float height = -1, bool wrap = false, string name = null)
    {
        var t = Ink(column, name ?? Short(text), text, size, color, align, wrap);
        Layout(t, height >= 0 ? height : Mathf.Ceil(Print(size) * 1.35f));
        return t;
    }

    // A tilted sheet at half scale (small browser window) draws a 1-unit line under a pixel: it breaks into dashes.
    private const float MinRuleThickness = 2f;

    public static Image Rule(Transform column, float thickness = 2f, bool faded = false, float spaceAround = 10f)
    {
        thickness = Mathf.Max(thickness, MinRuleThickness);
        var holder = Node("Rule", column);
        Layout(holder, thickness + spaceAround * 2f);
        var line = Node("Ink", holder);
        line.anchorMin = new Vector2(0f, 0.5f);
        line.anchorMax = new Vector2(1f, 0.5f);
        line.sizeDelta = new Vector2(0f, thickness);
        var img = line.gameObject.AddComponent<Image>();
        img.color = faded ? (Color)PaperPalette.FadedInk : PaperPalette.Ink;
        img.raycastTarget = false;
        return img;
    }

    /// <summary>
    /// Section heading printed reversed: paper-colored letters on a solid ink band, like the black bars of a
    /// pre-printed form. Never reads as a clickable line.
    /// </summary>
    public static TextMeshProUGUI InkBand(Transform column, string text, float size = 18f, Color? band = null, Color? ink = null)
    {
        var rt = Node("Band", column);
        float height = Mathf.Ceil(Print(size) * 1.45f);
        Layout(rt, height);
        var img = rt.gameObject.AddComponent<Image>();
        img.color = band ?? PaperPalette.Ink;
        img.raycastTarget = false;
        var label = Ink(rt, "Label", text, size, ink ?? PaperPalette.BrightPaper);
        Stretch((RectTransform)label.transform, 12f, 12f, 0f, 0f);
        label.characterSpacing = LetterSpacing + 8f;
        label.alignment = TextAlignmentOptions.MidlineLeft;
        return label;
    }

    /// <summary>Empty vertical space; one gap per break, never stacked.</summary>
    public static RectTransform Gap(Transform column, float height, float flexible = -1)
    {
        var rt = Node(flexible > 0f ? "FlexGap" : "Gap", column);
        Layout(rt, height, flexH: flexible);
        return rt;
    }

    /// <summary>Two prints on one line: left-aligned and right-aligned.</summary>
    public static (TextMeshProUGUI left, TextMeshProUGUI right) Spread(Transform column, string left, string right, float size, Color color,
        string name = "Spread")
    {
        var row = Node(name, column);
        Layout(row, Mathf.Ceil(Print(size) * 1.35f));
        var l = Ink(row, "Left", left, size, color);
        Stretch((RectTransform)l.transform);
        var r = Ink(row, "Right", right, size, color, TextAlignmentOptions.Right);
        Stretch((RectTransform)r.transform);
        return (l, r);
    }

    // ─── Sheets ───────────────────────────────────────────────────────────────

    /// <summary>
    /// A panel root (full screen, CanvasGroup) holding one sheet of paper. Returns the root and the
    /// sheet's layout column. A dimmed backdrop goes under dialog slips.
    /// </summary>
    public static (RectTransform root, RectTransform column, RectTransform sheet) Sheet(Transform parent, string name,
        Vector2 size, bool dim = false, bool card = false, RectOffset padding = null, Vector2 offset = default)
    {
        var root = Stretch(Node(name, parent));
        root.gameObject.AddComponent<CanvasGroup>();

        if (dim)
        {
            var backdrop = Stretch(Node("Dim", root));
            var img = backdrop.gameObject.AddComponent<Image>();
            img.color = PaperPalette.Dim;
            img.raycastTarget = true;
        }

        // Sheets are never laid square: a stable per-name tilt and shove, so rebuilds don't reshuffle the desk.
        uint h = StableHash(name);
        float Unit(int shift) => ((h >> shift) & 0xFF) / 255f;
        float crooked = (0.9f + 0.8f * Unit(0)) * (Unit(8) < 0.5f ? -1f : 1f);
        RectTransform sheet = PaperPiece(root, "Sheet", size, card, crooked);
        sheet.anchoredPosition = offset + new Vector2((Unit(16) - 0.5f) * 32f, (Unit(24) - 0.5f) * 20f);

        var column = Stretch(Node("Content", sheet));
        Column(column, 0f, padding ?? new RectOffset(60, 60, 54, 44));

        // Taped to the desk: two strips on the corners of a full sheet, one strip on a dialog slip.
        float lean = 4f * (Unit(4) - 0.5f);
        if (dim)
            Tape(sheet, new Vector2(0.5f, 1f), new Vector2(40f * (Unit(12) - 0.5f), 2f), 150f, lean);
        else
        {
            Tape(sheet, new Vector2(0f, 1f), new Vector2(18f, -6f), 150f, 38f + lean);
            Tape(sheet, new Vector2(1f, 1f), new Vector2(-18f, -6f), 150f, -36f - lean);
        }
        return (root, column, sheet);
    }

    /// <summary>A strip of masking tape over a piece's edge, drawn above everything on it; outside any layout.</summary>
    public static RawImage Tape(RectTransform piece, Vector2 anchor, Vector2 offset, float length, float angle, float width = 46f)
    {
        var rt = Node("Tape", piece);
        Place(rt, anchor, offset, new Vector2(length, width));
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = offset;
        rt.localEulerAngles = new Vector3(0f, 0f, angle);
        rt.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        var raw = rt.gameObject.AddComponent<RawImage>();
        raw.texture = AssetDatabase.LoadAssetAtPath<Texture2D>(TapePath);
        raw.color = PaperPalette.Tape;
        raw.raycastTarget = false;
        return raw;
    }

    /// <summary>A tear line: a dashed faded rule, for "the rest of this sheet is something else".</summary>
    public static RawImage Perforation(Transform column, float spaceAround = 10f)
    {
        var holder = Node("Perforation", column);
        Layout(holder, 2f + spaceAround * 2f);
        var line = Node("Dashes", holder);
        line.anchorMin = new Vector2(0f, 0.5f);
        line.anchorMax = new Vector2(1f, 0.5f);
        line.sizeDelta = new Vector2(0f, 2f);
        var raw = line.gameObject.AddComponent<RawImage>();
        raw.texture = AssetDatabase.LoadAssetAtPath<Texture2D>(DashPath);
        raw.color = PaperPalette.FadedInk;
        raw.uvRect = new UnityEngine.Rect(0f, 0f, 60f, 1f); // ~10 px dashes on a 600 px sheet; good enough at any width
        raw.raycastTarget = false;
        return raw;
    }

    /// <summary>A highlighter-pen stroke behind a control: the hover graphic of every line and bracket.</summary>
    /// <summary>Press-and-hold squash (PaperPress) on a clickable: targets empty = the control itself.</summary>
    public static PaperPress Press(Component control, Vector2 scale, params Transform[] targets)
    {
        var press = control.gameObject.AddComponent<PaperPress>();
        press.Configure(scale, targets);
        return press;
    }

    public static RawImage Highlighter(RectTransform control, float inset = 0f)
    {
        var rt = Stretch(Node("Marker", control), -inset, -inset, 4f, 2f);
        rt.SetAsFirstSibling();
        var raw = rt.gameObject.AddComponent<RawImage>();
        raw.texture = AssetDatabase.LoadAssetAtPath<Texture2D>(HighlighterPath);
        raw.color = Clear(PaperPalette.Marker);
        raw.raycastTarget = false;
        return raw;
    }

    /// <summary>A clear graphic that only catches the pointer for a control.</summary>
    private static Image HitArea(RectTransform rt)
    {
        var img = rt.gameObject.AddComponent<Image>();
        img.color = Color.clear;
        return img;
    }

    private static uint StableHash(string text)
    {
        uint h = 2166136261u;
        foreach (char c in text) h = (h ^ c) * 16777619u;
        return h;
    }

    /// <summary>A loose piece of paper (shadow + grain) with PaperSheetView settling motion and PaperSway idle motion.</summary>
    public static RectTransform PaperPiece(Transform parent, string name, Vector2 size, bool card, float tilt)
    {
        var sheet = Node(name, parent);
        sheet.sizeDelta = size;
        sheet.gameObject.AddComponent<CanvasGroup>();
        var view = sheet.gameObject.AddComponent<PaperSheetView>();
        var so = new SerializedObject(view);
        so.FindProperty("_restTilt").floatValue = tilt;
        so.ApplyModifiedPropertiesWithoutUndo();
        sheet.gameObject.AddComponent<PaperSway>(); // idle tilt + drift, laid over PaperSheetView's pose

        var shadow = Stretch(Node("Shadow", sheet), -6f, 6f, 10f, -14f);
        var shadowImg = shadow.gameObject.AddComponent<Image>();
        shadowImg.color = PaperPalette.Shadow;
        shadowImg.raycastTarget = false;

        var paper = Stretch(Node("Paper", sheet));
        var raw = paper.gameObject.AddComponent<RawImage>();
        raw.texture = Grain;
        raw.color = card ? PaperPalette.Card : PaperPalette.BrightPaper;
        raw.uvRect = new UnityEngine.Rect(0f, 0f, size.x / 512f, size.y / 512f);
        raw.raycastTarget = true; // a click on blank paper must not fall through to whatever is behind
        return sheet;
    }

    // ─── Controls ─────────────────────────────────────────────────────────────

    /// <summary>A typed menu line: margin pointer, highlighter bar, label that steps right on hover.</summary>
    public static Button MenuLine(Transform column, string label, float size = 30f, float height = LineHeight)
    {
        var rt = Node(Short(label), column);
        Layout(rt, height);
        HitArea(rt);
        RawImage highlight = Highlighter(rt, 6f);
        var button = rt.gameObject.AddComponent<Button>();
        button.transition = Selectable.Transition.None;
        button.navigation = new Navigation { mode = Navigation.Mode.None };

        var pointer = Ink(rt, "Pointer", "►", size, PaperPalette.Ink);
        Place((RectTransform)pointer.transform, new Vector2(0f, 0.5f), new Vector2(4f, 0f), new Vector2(Print(size), height));
        pointer.alignment = TextAlignmentOptions.Left;

        // At rest: a small signal-orange block in the pointer's place, so every line reads as pressable.
        float block = Mathf.Round(Print(size) * 0.36f);
        var mark = Place(Node("Bullet", rt), new Vector2(0f, 0.5f), new Vector2(8f, 0f), new Vector2(block, block));
        mark.pivot = new Vector2(0f, 0.5f);
        mark.anchoredPosition = new Vector2(8f, 0f);
        var markImg = mark.gameObject.AddComponent<Image>();
        markImg.color = PaperPalette.Signal;
        markImg.raycastTarget = false;

        var text = Ink(rt, "Label", label, size, PaperPalette.Ink);
        var textRt = Stretch((RectTransform)text.transform, Print(size) + 14f);

        var feedback = rt.gameObject.AddComponent<PaperButton>();
        feedback.Configure(highlight, textRt, pointer, new Graphic[] { text, pointer, markImg });
        feedback.ConfigureIdleMark(markImg);
        Press(rt, new Vector2(1f, 0.8f), textRt, highlight.transform); // the line is pressed flat into the sheet
        return button;
    }

    /// <summary>
    /// The one main action of a sheet: a solid signal-orange block with a hard ink drop shadow, label in ink.
    /// Optional hint printed under it in faded ink.
    /// </summary>
    public static Button PrimaryLine(Transform column, string label, float size = 34f, float height = 76f)
    {
        var rt = Node(Short(label), column);
        Layout(rt, height);
        HitArea(rt);
        var shadow = Stretch(Node("Shadow", rt), 6f, -6f, 6f, -6f).gameObject.AddComponent<Image>();
        shadow.color = PaperPalette.Ink;
        shadow.raycastTarget = false;
        var face = Stretch(Node("Face", rt)).gameObject.AddComponent<Image>();
        face.color = PaperPalette.Signal;
        face.raycastTarget = false;
        var button = rt.gameObject.AddComponent<Button>();
        button.transition = Selectable.Transition.None;
        button.navigation = new Navigation { mode = Navigation.Mode.None };

        var pointer = Ink(rt, "Pointer", "►", size, PaperPalette.Ink);
        Place((RectTransform)pointer.transform, new Vector2(0f, 0.5f), new Vector2(18f, 0f), new Vector2(Print(size), height));
        pointer.alignment = TextAlignmentOptions.Left;
        var text = Ink(rt, "Label", label, size, PaperPalette.Ink);
        var textRt = Stretch((RectTransform)text.transform, Print(size) + 30f);

        var feedback = rt.gameObject.AddComponent<PaperButton>();
        feedback.Configure(face, textRt, null, new Graphic[] { text, pointer });
        feedback.ConfigureFace(PaperPalette.Signal, PaperPalette.SignalHover, PaperPalette.SignalPressed);
        SetFloat(feedback, "_hoverShift", 8f);
        Press(rt, new Vector2(0.96f, 0.9f));
        return button;
    }

    /// <summary>Turns a bracket button into the slip's main answer: a signal-orange face behind the print.</summary>
    public static Button MarkPrimary(Button bracket)
    {
        var feedback = bracket.GetComponent<PaperButton>();
        var face = bracket.transform.Find("Marker").GetComponent<RawImage>();
        face.texture = null; // solid block, not a pen stroke
        var rt = (RectTransform)face.transform;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        face.color = PaperPalette.Signal;
        feedback.ConfigureFace(PaperPalette.Signal, PaperPalette.SignalHover, PaperPalette.SignalPressed);
        return bracket;
    }

    /// <summary>A bracketed inline button sized to its text: [ CANCEL ].</summary>
    public static Button Bracket(Transform parent, string label, float size = 26f, Color? color = null)
    {
        string print = $"[ {label} ]";
        float width = print.Length * CharWidth(size) + 24f;
        var rt = Node(Short(label), parent);
        rt.sizeDelta = new Vector2(width, Print(size) * 1.7f);
        Layout(rt, Print(size) * 1.7f, width);
        HitArea(rt);
        RawImage highlight = Highlighter(rt, 2f);
        var button = rt.gameObject.AddComponent<Button>();
        button.transition = Selectable.Transition.None;
        button.navigation = new Navigation { mode = Navigation.Mode.None };

        var text = Ink(rt, "Label", print, size, color ?? PaperPalette.Ink, TextAlignmentOptions.Center);
        if (text.TryGetComponent(out LocText loc))
        {
            loc.SetKey(label, "[ {0} ]");
            loc.SetFit(CharWidth(size), 24f);
        }
        var textRt = Stretch((RectTransform)text.transform);

        var feedback = rt.gameObject.AddComponent<PaperButton>();
        feedback.Configure(highlight, textRt, null, new Graphic[] { text });
        SetFloat(feedback, "_hoverShift", 0f);
        Press(rt, new Vector2(0.92f, 0.86f));
        return button;
    }

    /// <summary>A right-aligned row of bracket buttons at the foot of a sheet.</summary>
    public static RectTransform ButtonRow(Transform column, TextAnchor align = TextAnchor.MiddleRight)
    {
        var row = Node("Buttons", column);
        Layout(row, 52f);
        RowGroup(row, 18f, align);
        return row;
    }

    /// <summary>LABEL ........ [control]. Returns the control slot (fixed width, right side).</summary>
    public static RectTransform FormRow(Transform column, string label, float controlWidth, out TextMeshProUGUI labelText,
        float height = 46f, float size = 24f)
    {
        var row = Node(Short(label), column);
        Layout(row, height);
        RowGroup(row, 14f);
        labelText = Ink(row, "Label", label, size, PaperPalette.Ink);
        Layout(labelText, height, flexW: 1f);
        var slot = Node("Control", row);
        Layout(slot, height, controlWidth);
        return slot;
    }

    public static TextMeshProUGUI Hint(Transform column, string text)
    {
        var t = Line(column, text, Tiny, PaperPalette.FadedInk, TextAlignmentOptions.Right, 26f);
        return t;
    }

    public static Slider InkSlider(RectTransform slot)
    {
        var rt = Stretch(Node("Slider", slot), 0, 0, 10, 10);
        var hit = rt.gameObject.AddComponent<Image>();
        hit.color = Clear(PaperPalette.Marker);

        var track = Node("Track", rt);
        track.anchorMin = new Vector2(0f, 0.5f);
        track.anchorMax = new Vector2(1f, 0.5f);
        track.sizeDelta = new Vector2(0f, 2f);
        var trackImg = track.gameObject.AddComponent<Image>();
        trackImg.color = PaperPalette.FadedInk;
        trackImg.raycastTarget = false;

        // Slider stretches the fill over the whole area height, so the area itself is the thin line.
        var fillArea = Node("Fill Area", rt);
        fillArea.anchorMin = new Vector2(0f, 0.5f);
        fillArea.anchorMax = new Vector2(1f, 0.5f);
        fillArea.offsetMin = new Vector2(0f, -2f);
        fillArea.offsetMax = new Vector2(-10f, 2f);
        var fill = Stretch(Node("Fill", fillArea));
        var fillImg = fill.gameObject.AddComponent<Image>();
        fillImg.color = PaperPalette.Ink;
        fillImg.raycastTarget = false;

        var handleArea = Stretch(Node("Handle Slide Area", rt), 6, 6, 0, 0);
        var handle = Node("Handle", handleArea);
        handle.sizeDelta = new Vector2(12f, 0f);
        handle.anchorMin = new Vector2(0f, 0f);
        handle.anchorMax = new Vector2(0f, 1f);
        var handleImg = handle.gameObject.AddComponent<Image>();
        handleImg.color = PaperPalette.Ink;

        var slider = rt.gameObject.AddComponent<UnityEngine.UI.Slider>();
        slider.fillRect = fill;
        slider.handleRect = handle;
        slider.targetGraphic = handleImg;
        slider.transition = Selectable.Transition.None;
        slider.navigation = new Navigation { mode = Navigation.Mode.None };
        slider.direction = UnityEngine.UI.Slider.Direction.LeftToRight;

        var feedback = rt.gameObject.AddComponent<PaperButton>();
        feedback.Configure(hit, null, null, new Graphic[] { fillImg, handleImg, trackImg });
        SetBool(feedback, "_clickSound", false);
        return slider;
    }

    /// <summary>
    /// Ink-framed box with a big hand-inked check that overflows it up and right: playtesters misread
    /// an X as "off". The check is the Toggle graphic; an empty box is plainly "off".
    /// </summary>
    public static Toggle Checkbox(RectTransform slot, string caption = null, float size = 26f)
    {
        var rt = Stretch(Node("Toggle", slot));
        var hit = rt.gameObject.AddComponent<Image>();
        hit.color = Clear(PaperPalette.Marker);

        float boxSide = Mathf.Round(size * 1.15f);
        var boxRt = Place(Node("Box", rt), new Vector2(0f, 0.5f), new Vector2(6f, 0f), new Vector2(boxSide, boxSide));
        var frame = boxRt.gameObject.AddComponent<Image>();
        frame.color = PaperPalette.Ink;
        frame.raycastTarget = false;
        var face = Stretch(Node("Face", boxRt), 3f, 3f, 3f, 3f).gameObject.AddComponent<Image>();
        face.color = PaperPalette.Paper;
        face.raycastTarget = false;

        // Larger than the box, its corner sits in the box and the long stroke leaves it at the top right.
        float checkSide = Mathf.Round(boxSide * 1.6f);
        var checkRt = Place(Node("Check", rt), new Vector2(0f, 0.5f), new Vector2(6f + boxSide * 0.05f, boxSide * 0.22f), new Vector2(checkSide, checkSide));
        var mark = checkRt.gameObject.AddComponent<RawImage>();
        mark.texture = AssetDatabase.LoadAssetAtPath<Texture2D>(CheckMarkPath);
        mark.color = PaperPalette.Ink;
        mark.raycastTarget = false;

        var graphics = new System.Collections.Generic.List<Graphic> { frame, mark };
        if (!string.IsNullOrEmpty(caption))
        {
            var c = Ink(rt, "Caption", caption, size, PaperPalette.Ink);
            Stretch((RectTransform)c.transform, 6f + checkSide + 8f);
            graphics.Add(c);
        }

        var toggle = rt.gameObject.AddComponent<Toggle>();
        toggle.graphic = mark;
        toggle.targetGraphic = hit;
        toggle.transition = Selectable.Transition.None;
        toggle.navigation = new Navigation { mode = Navigation.Mode.None };
        toggle.isOn = false;

        var feedback = rt.gameObject.AddComponent<PaperButton>();
        feedback.Configure(hit, null, null, graphics.ToArray());
        Press(rt, new Vector2(0.97f, 0.88f));
        return toggle;
    }

    public static TMP_Dropdown InkDropdown(RectTransform slot, float size = 22f)
    {
        GameObject go = TMP_DefaultControls.CreateDropdown(new TMP_DefaultControls.Resources());
        go.name = "Dropdown";
        var rt = Stretch((RectTransform)go.transform);
        rt.SetParent(slot, false);
        Stretch(rt, 0, 0, 4, 4);
        SetLayerRecursive(go);

        var dropdown = go.GetComponent<TMP_Dropdown>();
        dropdown.transition = Selectable.Transition.None;
        dropdown.navigation = new Navigation { mode = Navigation.Mode.None };
        var face = go.GetComponent<Image>();
        face.sprite = null;
        face.color = Clear(PaperPalette.Marker);

        // Underline under the current value, like a filled-in form field.
        var underline = Node("Underline", rt);
        underline.anchorMin = new Vector2(0f, 0f);
        underline.anchorMax = new Vector2(1f, 0f);
        underline.pivot = new Vector2(0.5f, 0f);
        underline.sizeDelta = new Vector2(0f, 2f);
        var underlineImg = underline.gameObject.AddComponent<Image>();
        underlineImg.color = PaperPalette.Ink;
        underlineImg.raycastTarget = false;

        var arrow = rt.Find("Arrow");
        if (arrow != null)
        {
            arrow.GetComponent<Image>().enabled = false;
            var mark = Ink(arrow, "Mark", "▼", size, PaperPalette.Ink, TextAlignmentOptions.Center);
            Stretch((RectTransform)mark.transform);
        }

        foreach (var t in go.GetComponentsInChildren<TMP_Text>(true))
        {
            t.font = Font;
            t.fontSharedMaterial = InkMaterial;
            t.fontSize = Print(size);
            t.characterSpacing = LetterSpacing;
            t.color = PaperPalette.Ink;
            t.raycastTarget = false;
        }

        var template = (RectTransform)rt.Find("Template");
        template.sizeDelta = new Vector2(0f, 220f);
        var templateImg = template.GetComponent<Image>();
        templateImg.sprite = null;
        templateImg.color = PaperPalette.Card;
        var viewportImg = template.Find("Viewport").GetComponent<Image>();
        viewportImg.sprite = null;
        var item = template.Find("Viewport/Content/Item");
        ((RectTransform)item).sizeDelta = new Vector2(0f, Print(size) * 1.6f);
        var itemBg = item.Find("Item Background").GetComponent<Image>();
        itemBg.sprite = null;
        itemBg.color = Clear(PaperPalette.Marker);
        var itemToggle = item.GetComponent<Toggle>();
        itemToggle.transition = Selectable.Transition.ColorTint;
        var colors = itemToggle.colors;
        colors.normalColor = Clear(PaperPalette.Marker);
        colors.highlightedColor = PaperPalette.Marker;
        colors.pressedColor = PaperPalette.MarkerPressed;
        colors.selectedColor = PaperPalette.Marker;
        colors.colorMultiplier = 1f;
        itemToggle.colors = colors;
        itemToggle.targetGraphic = itemBg;
        var check = item.Find("Item Checkmark").GetComponent<Image>();
        check.enabled = false;
        var checkMark = Ink(check.transform, "Mark", "►", size, PaperPalette.Ink, TextAlignmentOptions.Center);
        Stretch((RectTransform)checkMark.transform);
        itemToggle.graphic = checkMark;
        var scrollbar = template.Find("Scrollbar");
        if (scrollbar != null)
        {
            scrollbar.GetComponent<Image>().sprite = null;
            scrollbar.GetComponent<Image>().color = Clear(PaperPalette.Marker);
            var handle = scrollbar.Find("Sliding Area/Handle").GetComponent<Image>();
            handle.sprite = null;
            handle.color = PaperPalette.FadedInk;
        }

        var label = (RectTransform)rt.Find("Label");
        Stretch(label, 8, 34, 0, 4);

        var feedback = go.AddComponent<PaperButton>();
        feedback.Configure(face, null, null, new Graphic[] { label.GetComponent<TMP_Text>(), underlineImg });
        Press(go.transform, new Vector2(0.98f, 0.9f));
        return dropdown;
    }

    public static TMP_InputField InkInput(RectTransform slot, string placeholder, float size = 26f)
    {
        GameObject go = TMP_DefaultControls.CreateInputField(new TMP_DefaultControls.Resources());
        go.name = "Input";
        var rt = (RectTransform)go.transform;
        rt.SetParent(slot, false);
        Stretch(rt);
        SetLayerRecursive(go);

        var field = go.GetComponent<TMP_InputField>();
        field.transition = Selectable.Transition.None;
        field.navigation = new Navigation { mode = Navigation.Mode.None };
        field.caretColor = PaperPalette.Ink;
        field.customCaretColor = true;
        field.caretWidth = 3;
        field.selectionColor = PaperPalette.MarkerPressed;
        field.lineType = TMP_InputField.LineType.SingleLine;
        var bg = go.GetComponent<Image>();
        bg.sprite = null;
        bg.color = new Color(0f, 0f, 0f, 0.05f);

        var underline = Node("Underline", rt);
        underline.anchorMin = new Vector2(0f, 0f);
        underline.anchorMax = new Vector2(1f, 0f);
        underline.pivot = new Vector2(0.5f, 0f);
        underline.sizeDelta = new Vector2(0f, 2f);
        var underlineImg = underline.gameObject.AddComponent<Image>();
        underlineImg.color = PaperPalette.Ink;
        underlineImg.raycastTarget = false;

        foreach (var t in go.GetComponentsInChildren<TMP_Text>(true))
        {
            t.font = Font;
            t.fontSharedMaterial = InkMaterial;
            t.fontSize = Print(size);
            t.characterSpacing = LetterSpacing;
            t.color = PaperPalette.Ink;
            t.alignment = TextAlignmentOptions.Left;
        }
        var ph = field.placeholder as TMP_Text;
        if (ph != null)
        {
            ph.text = placeholder;
            ph.color = PaperPalette.FadedInk;
            ph.fontStyle = FontStyles.Normal;
        }
        var area = (RectTransform)rt.Find("Text Area");
        Stretch(area, 10, 10, 4, 6);
        return field;
    }

    /// <summary>A scrolling list area; returns the content transform rows are spawned into.</summary>
    /// <param name="padding">Inset of the rows inside the clip mask; text flush with the mask edge loses its first pixels when the canvas scales down.</param>
    public static (ScrollRect scroll, RectTransform content) ScrollList(Transform column, float height, float spacing = 2f,
        float flexibleHeight = -1, RectOffset padding = null)
    {
        var rt = Node("List", column);
        Layout(rt, height, flexH: flexibleHeight);
        var scroll = rt.gameObject.AddComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 30f;

        var viewport = Stretch(Node("Viewport", rt), 0, 14, 0, 0);
        var mask = viewport.gameObject.AddComponent<RectMask2D>();
        var vpImg = viewport.gameObject.AddComponent<Image>();
        vpImg.color = Clear(PaperPalette.Marker);

        var content = Node("Content", viewport);
        content.anchorMin = new Vector2(0f, 1f);
        content.anchorMax = new Vector2(1f, 1f);
        content.pivot = new Vector2(0.5f, 1f);
        content.sizeDelta = Vector2.zero;
        Column(content, spacing, padding);
        var fitter = content.gameObject.AddComponent<ContentSizeFitter>();
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        var bar = Node("Scrollbar", rt);
        bar.anchorMin = new Vector2(1f, 0f);
        bar.anchorMax = new Vector2(1f, 1f);
        bar.pivot = new Vector2(1f, 0.5f);
        bar.sizeDelta = new Vector2(6f, 0f);
        var barImg = bar.gameObject.AddComponent<Image>();
        barImg.color = Clear(PaperPalette.Marker);
        var sliding = Stretch(Node("Sliding Area", bar));
        var handle = Stretch(Node("Handle", sliding));
        var handleImg = handle.gameObject.AddComponent<Image>();
        handleImg.color = PaperPalette.FadedInk;
        var scrollbar = bar.gameObject.AddComponent<Scrollbar>();
        scrollbar.direction = Scrollbar.Direction.BottomToTop;
        scrollbar.handleRect = handle;
        scrollbar.targetGraphic = handleImg;
        scrollbar.transition = Selectable.Transition.None;

        scroll.viewport = viewport;
        scroll.content = content;
        scroll.verticalScrollbar = scrollbar;
        scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
        return (scroll, content);
    }

    // ─── Textures ─────────────────────────────────────────────────────────────

    /// <summary>Writes the paper grain and the desk light textures once; they are plain generated PNGs.</summary>
    public static void EnsureTextures()
    {
        Directory.CreateDirectory(TextureFolder);
        if (!File.Exists(GrainPath)) WritePng(GrainPath, BuildGrain(512), TextureWrapMode.Repeat);
        if (!File.Exists(DeskPath)) WritePng(DeskPath, BuildDesk(512), TextureWrapMode.Clamp);
        if (!File.Exists(CheckMarkPath)) WritePng(CheckMarkPath, BuildCheckMark(32), TextureWrapMode.Clamp, FilterMode.Point);
        if (!File.Exists(FullscreenIconPath)) WritePng(FullscreenIconPath, BuildFullscreenIcon(32), TextureWrapMode.Clamp, FilterMode.Point);
        if (!File.Exists(HighlighterPath)) WritePng(HighlighterPath, BuildHighlighter(256, 32), TextureWrapMode.Clamp, FilterMode.Bilinear, 256);
        if (!File.Exists(TapePath)) WritePng(TapePath, BuildTape(96, 32), TextureWrapMode.Clamp, FilterMode.Point, 96);
        if (!File.Exists(PortraitPath)) WritePng(PortraitPath, BuildPortrait(PortraitLayer.Body), TextureWrapMode.Clamp, FilterMode.Point);
        if (!File.Exists(PortraitHairPath)) WritePng(PortraitHairPath, BuildPortrait(PortraitLayer.Hair), TextureWrapMode.Clamp, FilterMode.Point);
        if (!File.Exists(PortraitCoatPath)) WritePng(PortraitCoatPath, BuildPortrait(PortraitLayer.Coat), TextureWrapMode.Clamp, FilterMode.Point);
        if (!File.Exists(PortraitRespiratorPath)) WritePng(PortraitRespiratorPath, BuildPortrait(PortraitLayer.Respirator), TextureWrapMode.Clamp, FilterMode.Point);
        if (!File.Exists(PortraitButtonsPath)) WritePng(PortraitButtonsPath, BuildPortrait(PortraitLayer.Buttons), TextureWrapMode.Clamp, FilterMode.Point);
        if (!File.Exists(StampFramePath)) WritePng(StampFramePath, BuildStampFrame(64, 40), TextureWrapMode.Clamp, FilterMode.Point, 64);
        if (!File.Exists(DashPath)) WritePng(DashPath, BuildDash(), TextureWrapMode.Repeat, FilterMode.Point, 8);
        _grain = null;
        EnsureInkMaterial();
    }

    /// <summary>Plain ink: white face (vertex color does the rest), no glow, outline or underlay.</summary>
    private static void EnsureInkMaterial()
    {
        var mat = AssetDatabase.LoadAssetAtPath<Material>(InkMaterialPath);
        if (mat == null)
        {
            mat = new Material(Font.material) { name = "PaperInk_VGA8" };
            AssetDatabase.CreateAsset(mat, InkMaterialPath);
        }
        // The font's own material is the URP unlit SDF shader, which takes the scene fog: in Game the menu
        // ink came out fog red. The classic UI shader has no fog.
        mat.shader = Shader.Find("TextMeshPro/Distance Field");
        mat.SetTexture(ShaderUtilities.ID_MainTex, Font.material.GetTexture(ShaderUtilities.ID_MainTex));
        mat.SetColor(ShaderUtilities.ID_FaceColor, Color.white);
        mat.SetFloat(ShaderUtilities.ID_FaceDilate, 0f);
        mat.SetFloat(ShaderUtilities.ID_OutlineWidth, 0f);
        mat.SetColor(ShaderUtilities.ID_UnderlayColor, Clear(Color.black));
        mat.SetColor(ShaderUtilities.ID_GlowColor, Clear(Color.black));
        foreach (string keyword in new[] { ShaderUtilities.Keyword_Outline, ShaderUtilities.Keyword_Underlay, ShaderUtilities.Keyword_Glow, "UNDERLAY_INNER" })
            mat.DisableKeyword(keyword);
        EditorUtility.SetDirty(mat);
        AssetDatabase.SaveAssetIfDirty(mat);
        _ink = mat;
    }

    private static Color32[] BuildGrain(int size)
    {
        var rng = new System.Random(1913);
        var px = new Color32[size * size];
        var fiber = new float[size * size];
        // Long faint fibers: the difference between paper and a flat color.
        for (int f = 0; f < 420; f++)
        {
            float x = (float)rng.NextDouble() * size, y = (float)rng.NextDouble() * size;
            float angle = (float)rng.NextDouble() * Mathf.PI;
            int length = 6 + rng.Next(26);
            float strength = 0.008f + (float)rng.NextDouble() * 0.014f;
            for (int i = 0; i < length; i++)
            {
                int ix = ((int)(x + Mathf.Cos(angle) * i) % size + size) % size;
                int iy = ((int)(y + Mathf.Sin(angle) * i) % size + size) % size;
                fiber[iy * size + ix] -= strength;
            }
        }
        for (int i = 0; i < px.Length; i++)
        {
            float v = 1f - (float)rng.NextDouble() * 0.045f + fiber[i];
            byte b = (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);
            px[i] = new Color32(b, b, b, 255);
        }
        return px;
    }

    /// <summary>
    /// Desk under the menu sheets: soft dark-grey clouds (sRGB 0.06-0.16) the retro dither breaks into a quiet
    /// grain. Neutral grey on purpose: a warm tint quantizes per channel into red/green specks. Stretched to the
    /// screen, so the noise is squashed vertically to read as a wide surface. Picked over flat, vertical gradient,
    /// felt and gradient+cloud (2026-11-21).
    /// </summary>
    private static Color32[] BuildDesk(int size)
    {
        var px = new Color32[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float v = 0.06f + 0.10f * Fbm(x / (float)size * 3.2f, y / (float)size * 1.8f);
            byte g = (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);
            px[y * size + x] = new Color32(g, g, g, 255);
        }
        return px;
    }

    private static float Fbm(float x, float y)
    {
        float sum = 0f, amp = 0.5f;
        for (int i = 0; i < 4; i++)
        {
            sum += amp * ValueNoise(x, y);
            x *= 2.03f;
            y *= 2.03f;
            amp *= 0.5f;
        }
        return sum / 0.9375f;
    }

    private static float ValueNoise(float x, float y)
    {
        int xi = Mathf.FloorToInt(x), yi = Mathf.FloorToInt(y);
        float fx = x - xi, fy = y - yi;
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);
        float a = Hash(xi, yi), b = Hash(xi + 1, yi), c = Hash(xi, yi + 1), d = Hash(xi + 1, yi + 1);
        return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
    }

    private static float Hash(int x, int y)
    {
        uint h = (uint)(x * 374761393 + y * 668265263);
        h = (h ^ (h >> 13)) * 1274126177u;
        return ((h ^ (h >> 16)) & 0xFFFF) / 65535f;
    }

    /// <summary>White pixel check (tinted by the graphic color): short stroke down, long stroke up to the top right corner.</summary>
    private static Color32[] BuildCheckMark(int size)
    {
        var px = new Color32[size * size];
        // Texture space, y up. The long stroke thins toward its tip like a pen lifting off.
        Vector2 a = new(3f, 15f), corner = new(11.5f, 5f), tip = new(29f, 29f);
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            var p = new Vector2(x + 0.5f, y + 0.5f);
            float shortStroke = SegmentDistance(p, a, corner, out _);
            float longStroke = SegmentDistance(p, corner, tip, out float along);
            bool ink = shortStroke < 2.6f || longStroke < Mathf.Lerp(2.8f, 1.6f, along);
            px[y * size + x] = ink ? new Color32(255, 255, 255, 255) : new Color32(255, 255, 255, 0);
        }
        return px;
    }

    /// <summary>Four arrows pointing out to the corners, pixel ink.</summary>
    private static Color32[] BuildFullscreenIcon(int size)
    {
        var px = new Color32[size * size];
        float c = size * 0.5f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            var p = new Vector2(x + 0.5f, y + 0.5f);
            bool ink = false;
            foreach (var d in new[] { new Vector2(1, 1), new Vector2(-1, 1), new Vector2(1, -1), new Vector2(-1, -1) })
            {
                var tip = new Vector2(c + d.x * 13f, c + d.y * 13f);
                var tail = new Vector2(c + d.x * 4f, c + d.y * 4f);
                ink |= SegmentDistance(p, tail, tip, out _) < 1.6f;
                // Arrowhead: two short legs back along the axes from the tip.
                ink |= SegmentDistance(p, tip, tip - new Vector2(d.x * 8f, 0f), out _) < 1.6f;
                ink |= SegmentDistance(p, tip, tip - new Vector2(0f, d.y * 8f), out _) < 1.6f;
            }
            px[y * size + x] = ink ? new Color32(255, 255, 255, 255) : new Color32(255, 255, 255, 0);
        }
        return px;
    }

    private static readonly Color32 White = new(255, 255, 255, 255);
    private static readonly Color32 Hole = new(255, 255, 255, 0);

    /// <summary>
    /// Chisel-tip marker stroke (white, tinted by the graphic): wobbly top and bottom edges, slanted ends,
    /// and faint lengthwise streaks where the felt ran dry.
    /// </summary>
    private static Color32[] BuildHighlighter(int w, int h)
    {
        var px = new Color32[w * h];
        var rng = new System.Random(77);
        var streak = new float[h];
        for (int y = 0; y < h; y++) streak[y] = 0.82f + 0.18f * (float)rng.NextDouble();
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            float u = x / (float)w;
            float top = h - 3f - 2.2f * Fbm(u * 9f, 1.3f);
            float bottom = 2f + 2.2f * Fbm(u * 9f, 7.9f);
            // Slanted chisel ends: the cut leans right, as a pen pulled left to right.
            float slant = (y / (float)h - 0.5f) * 10f;
            bool inside = y >= bottom && y <= top && x >= 4f + slant && x <= w - 5f + slant;
            float a = inside ? streak[y] * (0.9f + 0.1f * Fbm(u * 40f, y * 0.4f)) : 0f;
            px[y * w + x] = new Color32(255, 255, 255, (byte)(a * 255f));
        }
        return px;
    }

    /// <summary>Masking tape: flat, with torn zigzag ends.</summary>
    private static Color32[] BuildTape(int w, int h)
    {
        var px = new Color32[w * h];
        var rng = new System.Random(5);
        var tearL = new int[h];
        var tearR = new int[h];
        for (int y = 0; y < h; y++)
        {
            int zig = (y / 2) % 2 == 0 ? 0 : 2;
            tearL[y] = zig + rng.Next(2);
            tearR[y] = w - 1 - (2 - zig) - rng.Next(2);
        }
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            px[y * w + x] = x >= tearL[y] && x <= tearR[y] ? White : Hole;
        return px;
    }

    /// <summary>
    /// 36x36 ID-photo bust of the player model (2026-12-02, iterated in Temp/portrait/portrait.py): messy hair with a shine
    /// ring and a fringe over one eye, gas mask with a round filter, navy collar over a white shirt, double-breasted coat,
    /// ink outline like the HUD loadout doll. Body layer: fixed colors. Hair, coat, respirator and buttons layers: grey shades
    /// of a white mask, tinted at runtime (hair color; the worn uniform's OutfitPieceSO.PortraitCoat / Respirator / Buttons).
    /// The tint is the brightest shade: coat 'C' sits at 220 and respirator 'M' at 150, so ContributorCardUI scales the
    /// sampled color up by 255/220 and 255/150 to land the main shade on it.
    /// </summary>
    public enum PortraitLayer { Body, Hair, Coat, Respirator, Buttons }

    public const byte PortraitCoatShade = 220;
    public const byte PortraitRespiratorShade = 150;

    private static Color32[] BuildPortrait(PortraitLayer layer)
    {
        string[] rows =
        {
            ".............O....O....O............",
            "...........OOkOOOOhOOOOhO...........",
            "..........OhhOhHhOOhHhOhhO..........",
            "........OOhHHhHHHhhHHHhHHhOO........",
            ".......OhHHHHHLLLLLLLLHHHHHhO.......",
            "......OhHHHHLLHHHHHHHLLHHHHhO.......",
            "......OhHHHLHHHHhHHHHHHLHHHhO.......",
            "......OhHHHHHHhHHHHHHHhHHHHHhO......",
            ".....OhHHHHHHhHHHHHHHHHhHHHHHhO.....",
            ".....OhHHHHHHkHHHHkHHHHHkHHHHhO.....",
            ".....OhHHHHkHHHHHHHhHHkHkHHHHhO.....",
            ".....OhHHHkHHHHHHHHhSHkHHkHHHhO.....",
            ".....OhHHkHHHHHHHhSSSShSSHkHHhO.....",
            ".....OhHhHHHHHHHHhSSEPSSSHHhHhO.....",
            ".....OhHhHHhHHHHhSSSPPSSSHHhHhO.....",
            ".....OhHHHhSHHHhSSSSSSSSShHHHhO.....",
            ".....OhHHHhshSSMMMMMMSSSshHHHhO.....",
            ".....OhHHhOOSSMmmMMMMMSSOOhHHhO.....",
            "......OhHhO.OSSMfFFfMSSO.OhHhO......",
            "......OhOO...OsMfmFfMsO...OOhO......",
            ".......O......OsMffMsO......O.......",
            "............OOOnssssnOOO............",
            "..........OOnnNNssssNNnnOO..........",
            ".........OccnNNNWssWNNNnccO.........",
            ".......OOcCCcnNNNWWNNNncCCcOO.......",
            "......OcCCCCcnNNNWWNNNncCCCCcO......",
            ".....OcCCCCCCcnNNWWNNncCCCCCCcO.....",
            "....OcCCCCCCCCCnNNNNnCCCCCCCCCcO....",
            "...OcCCCCCCCCCBCnNNnCBCCCCCCCCCcO...",
            "...OcCCCCCCCCCCCCnnCCCCCCCCCCCCcO...",
            "..OcCCCCCCCCCCBCCCCCCBCCCCCCCCCCcO..",
            "..OcCCCCCCCCCCCCCCCCCCCCCCCCCCCCcO..",
            "..OcCCCCCCCCCCCCCCCCCCCCCCCCCCCCcO..",
            "..OcCCCCCCCCCCBCCCCCCBCCCCCCCCCCcO..",
            "..OcCCCCCCCCCCCCCCCCCCCCCCCCCCCCcO..",
            "..OcCCCCCCCCCCCCCCCCCCCCCCCCCCCCcO..",
        };
        const int size = 36;
        var px = new Color32[size * size];
        for (int r = 0; r < size; r++)
        for (int x = 0; x < size; x++)
        {
            char c = rows[r][x];
            Color32 color = layer switch
            {
                PortraitLayer.Hair => c switch
                {
                    'L' => Grey(255),
                    'H' => Grey(205),
                    'h' => Grey(150),
                    'k' => Grey(105),
                    _ => Hole,
                },
                PortraitLayer.Coat => c switch
                {
                    'C' => Grey(PortraitCoatShade),
                    'c' => Grey(163), // 0.74 of the main shade, as the old camel c/C
                    _ => Hole,
                },
                PortraitLayer.Buttons => c == 'B' ? Grey(255) : Hole,
                PortraitLayer.Respirator => c switch
                {
                    'M' => Grey(PortraitRespiratorShade),
                    'm' => Grey(255), // highlight
                    'F' => Grey(210), // filter face
                    'f' => Grey(80),  // filter holes
                    _ => Hole,
                },
                _ => c switch
                {
                    'S' => new Color32(232, 212, 196, 255),
                    's' => new Color32(190, 164, 152, 255),
                    'E' => new Color32(238, 238, 242, 255),
                    'P' => new Color32(34, 34, 44, 255),
                    'N' => new Color32(44, 48, 74, 255),
                    'n' => new Color32(28, 30, 48, 255),
                    'W' => new Color32(214, 216, 224, 255),
                    'O' => new Color32(18, 16, 22, 255),
                    _ => Hole, // coat (C c), buttons (B) and respirator (M m F f) come from their tinted layers
                },
            };
            px[(size - 1 - r) * size + x] = color; // texture rows run bottom-up
        }
        return px;

        static Color32 Grey(byte v) => new(v, v, v, 255);
    }

    /// <summary>Rubber stamp frame: thick outer border, thin inner one, worn spots where the rubber missed.</summary>
    private static Color32[] BuildStampFrame(int w, int h)
    {
        var px = new Color32[w * h];
        var rng = new System.Random(31);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int edge = Mathf.Min(Mathf.Min(x, w - 1 - x), Mathf.Min(y, h - 1 - y));
            bool ink = edge < 3 || edge == 5;
            if (ink && rng.NextDouble() < 0.08 + 0.25 * Fbm(x * 0.15f, y * 0.15f + 3f) * Fbm(x * 0.15f, y * 0.15f + 3f)) ink = false;
            px[y * w + x] = ink ? White : Hole;
        }
        return px;
    }

    /// <summary>One perforation dash, tiled along a tear line.</summary>
    private static Color32[] BuildDash()
    {
        var px = new Color32[8 * 2];
        for (int y = 0; y < 2; y++)
        for (int x = 0; x < 8; x++)
            px[y * 8 + x] = x < 5 ? White : Hole;
        return px;
    }

    private static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b, out float t)
    {
        Vector2 ab = b - a;
        t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
        return Vector2.Distance(p, a + ab * t);
    }

    /// <summary>Writes bottom-up pixels as an uncompressed, unscaled (npotScale None) PNG asset.</summary>
    public static void WritePng(string path, Color32[] pixels, TextureWrapMode wrap, FilterMode filter = FilterMode.Bilinear, int width = 0)
    {
        int w = width > 0 ? width : (int)Mathf.Sqrt(pixels.Length);
        var tex = new Texture2D(w, pixels.Length / w, TextureFormat.RGBA32, false);
        tex.SetPixels32(pixels);
        tex.Apply();
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.textureType = TextureImporterType.Default;
        importer.mipmapEnabled = false;
        importer.npotScale = TextureImporterNPOTScale.None; // the 36 px portrait was resampled to 32 and blurred
        importer.wrapMode = wrap;
        importer.filterMode = filter;
        importer.alphaIsTransparency = true;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.SaveAndReimport();
    }

    // ─── Misc ─────────────────────────────────────────────────────────────────

    public static Color Clear(Color c) => new(c.r, c.g, c.b, 0f);

    public static void SetLayerRecursive(GameObject go)
    {
        int layer = LayerMask.NameToLayer("UI");
        foreach (Transform t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
    }

    public static void Set(Object target, string field, Object value)
    {
        var so = new SerializedObject(target);
        var p = so.FindProperty(field) ?? throw new System.ArgumentException($"{target.GetType().Name} has no field {field}");
        p.objectReferenceValue = value;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    public static void SetString(Object target, string field, string value)
    {
        var so = new SerializedObject(target);
        var p = so.FindProperty(field) ?? throw new System.ArgumentException($"{target.GetType().Name} has no field {field}");
        p.stringValue = value;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    public static void SetFloat(Object target, string field, float value)
    {
        var so = new SerializedObject(target);
        so.FindProperty(field).floatValue = value;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    public static void SetBool(Object target, string field, bool value)
    {
        var so = new SerializedObject(target);
        so.FindProperty(field).boolValue = value;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    private static string Short(string s)
    {
        if (string.IsNullOrEmpty(s)) return "Text";
        s = s.Replace("\n", " ");
        return s.Length > 24 ? s.Substring(0, 24) : s;
    }
}
