using Avgurenok.API;
using Avgurenok.Gameplay;
using Avgurenok.UI;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using static PaperUIKit;

/// <summary>
/// The main-menu wardrobe (outfit meta shop, [[project_iron_maw_meta_shop]]): Sovereign balance sticker on the Worker
/// Profile, the hanger entry on the right, the clotheslines sheet and its receipt. Art from WardrobeArtBuilder.
/// </summary>
public static partial class PaperMenuBuilder
{
    private static readonly Color32 StringColor = new(214, 204, 180, 255);

    private static Texture2D WardrobeTex(string path)
    {
        var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        if (tex == null) throw new System.InvalidOperationException($"Wardrobe art missing: {path}. Run IRON MAW/UI/Rebuild Wardrobe Art.");
        return tex;
    }

    /// <summary>Finished pixel art: the soft wardrobe retro pass (or the given material), no raycast.</summary>
    private static RawImage Pixel(Transform parent, string name, string path, Vector2 anchor, Vector2 pivot, Vector2 position, float scale,
        Material material = null)
    {
        Texture2D tex = WardrobeTex(path);
        var rt = Node(name, parent);
        rt.anchorMin = rt.anchorMax = anchor;
        rt.pivot = pivot;
        rt.anchoredPosition = position;
        rt.sizeDelta = new Vector2(tex.width, tex.height) * scale;
        var img = rt.gameObject.AddComponent<RawImage>();
        img.texture = tex;
        img.material = material != null ? material : RetroUILook.WardrobeArtMaterial;
        img.raycastTarget = false;
        return img;
    }

    /// <summary>A string or rope: a solid strip, 3 px so it does not flicker on a swaying piece (native sampling).</summary>
    private static Image StringLine(Transform parent, string name, Vector2 from, float length, float angle, float width = 3f)
    {
        var rt = Node(name, parent);
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 1f);
        rt.pivot = new Vector2(0.5f, 1f);
        rt.anchoredPosition = from;
        rt.sizeDelta = new Vector2(width, length);
        rt.localEulerAngles = new Vector3(0f, 0f, angle);
        var img = rt.gameObject.AddComponent<Image>();
        img.color = StringColor;
        img.material = RetroUILook.WardrobeRopeMaterial;
        img.raycastTarget = false;
        return img;
    }

    /// <summary>Tag/receipt paper and its shadow: cell-clipped stairs on tilt, finer than the menu sheets.</summary>
    private static void CellPaper(params Graphic[] graphics)
    {
        foreach (Graphic g in graphics)
        {
            g.material = RetroUILook.WardrobePaperMaterial;
            g.gameObject.AddComponent<RetroCellQuad>();
        }
    }

    // ─── Balance sticker (Worker Profile) ─────────────────────────────────────

    private const float StickerScale = 3f;

    /// <summary>Cream rounded sticker under the ID photo: coin + number, slight tilt, hidden twinkle, floating +N / -N.</summary>
    private static SovereignSticker BuildBalanceSticker(RectTransform identity)
    {
        Vector2 size = (Vector2)WardrobeArtBuilder.StickerSize * StickerScale;
        var holder = Node("BalanceSticker", identity);
        holder.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        holder.anchorMin = holder.anchorMax = holder.pivot = Vector2.zero;
        holder.anchoredPosition = new Vector2(-4f, 2f);
        holder.sizeDelta = size;
        holder.localEulerAngles = new Vector3(0f, 0f, 3.5f);

        var body = Stretch(Node("Body", holder));
        Image Slice(string name, Color color)
        {
            var img = Stretch(Node(name, body)).gameObject.AddComponent<Image>();
            img.sprite = AssetDatabase.LoadAssetAtPath<Sprite>(WardrobeArtBuilder.StickerPath);
            img.type = Image.Type.Sliced;
            img.pixelsPerUnitMultiplier = 1f / StickerScale; // art pixels at 3 screen px
            img.color = color;
            img.material = CrispMaterial;
            return img;
        }
        Image shadow = Slice("Shadow", new Color(0f, 0f, 0f, 0.3f));
        Stretch(shadow.rectTransform, 3f, -3f, 4f, -4f);
        shadow.raycastTarget = false;
        Image face = Slice("Face", Color.white);
        face.raycastTarget = true; // hover twitch + click opens the wardrobe

        RawImage coin = Pixel(body, "Coin", WardrobeArtBuilder.CoinPath, new Vector2(0f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(34f, 0f), StickerScale, CrispMaterial); // the Worker Profile stays crisp like its portrait
        var amount = Ink(body, "Amount", "0", 30f, PaperPalette.Ink, TextAlignmentOptions.MidlineLeft);
        Stretch((RectTransform)amount.transform, 62f, 8f, 4f, 2f);
        amount.textWrappingMode = TextWrappingModes.NoWrap;
        amount.overflowMode = TextOverflowModes.Overflow;
        if (amount.TryGetComponent(out LocText loc)) Object.DestroyImmediate(loc); // a number, filled at runtime

        var sparkle = Pixel(holder, "Sparkle", WardrobeArtBuilder.SparklePath, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, 3f);
        var delta = Ink(holder, "Delta", "+0", Small, PaperPalette.GreenInk, TextAlignmentOptions.MidlineRight);
        var deltaRt = (RectTransform)delta.transform;
        deltaRt.anchorMin = deltaRt.anchorMax = deltaRt.pivot = new Vector2(1f, 1f);
        deltaRt.anchoredPosition = new Vector2(0f, 26f);
        deltaRt.sizeDelta = new Vector2(150f, 30f);
        delta.raycastTarget = false;
        if (delta.TryGetComponent(out LocText deltaLoc)) Object.DestroyImmediate(deltaLoc);

        var ui = holder.gameObject.AddComponent<SovereignSticker>();
        Press(holder, new Vector2(0.9f, 0.9f));
        Set(ui, "_body", body);
        Set(ui, "_coin", coin.rectTransform);
        Set(ui, "_amount", amount);
        Set(ui, "_delta", delta);
        Set(ui, "_sparkle", sparkle.rectTransform);
        return ui;
    }

    // ─── Entry (right column) ─────────────────────────────────────────────────

    private const float EntryCoatScale = 8f, EntryBootsScale = 5f, ShopCoatScale = 7.2f;

    /// <summary>
    /// Nail, the current coat on its hanger, the boot pair pegged to the hem, a kraft WARDROBE tag on a string from the
    /// hanger's end. Coat, boots and tag are nested pendulums: a brush sets the whole chain swinging.
    /// </summary>
    private static WardrobeEntry BuildWardrobeEntry(Transform parent)
    {
        Vector2 size = new(380f, 600f);
        var holder = Node("WardrobeEntry", parent);
        Place(holder, Vector2.one, new Vector2(-64f, -138f), size);
        var hit = holder.gameObject.AddComponent<Image>();
        hit.color = new Color(0f, 0f, 0f, 0f);
        var button = holder.gameObject.AddComponent<Button>();
        button.targetGraphic = hit;
        button.transition = Selectable.Transition.None;
        button.navigation = new Navigation { mode = Navigation.Mode.None };

        // Pieces hang from the nail at x = 150; the coat's hook curl sits on the nail head.
        Vector2 nail = new(150f - size.x * 0.5f, -16f);
        const float coatRows = 30f;
        var coatSwing = Node("CoatSwing", holder);
        coatSwing.anchorMin = coatSwing.anchorMax = new Vector2(0.5f, 1f);
        coatSwing.pivot = new Vector2(0.5f, 1f - WardrobeArtBuilder.CoatHookRow / coatRows); // swings about the nail
        coatSwing.anchoredPosition = nail + new Vector2(0f, -4f);
        coatSwing.sizeDelta = new Vector2(22f, coatRows) * EntryCoatScale;
        var coatPendulum = coatSwing.gameObject.AddComponent<PaperPendulum>();
        var coat = coatSwing.gameObject.AddComponent<RawImage>();
        coat.texture = WardrobeTex($"{WardrobeArtBuilder.Folder}/uniform.blue.hang.png");
        coat.material = RetroUILook.WardrobeArtMaterial;
        coat.raycastTarget = false;

        // Boots: their knot pegged to the coat's hem (art row 28 of 30), a pendulum of their own.
        var bootsSwing = Node("BootsSwing", coatSwing);
        bootsSwing.anchorMin = bootsSwing.anchorMax = new Vector2(0.5f, 1f);
        bootsSwing.pivot = new Vector2(0.5f, 1f);
        bootsSwing.anchoredPosition = new Vector2(0f, -28f * EntryCoatScale);
        bootsSwing.sizeDelta = new Vector2(39f, 33f) * EntryBootsScale;
        var bootsPendulum = bootsSwing.gameObject.AddComponent<PaperPendulum>();
        SetFloat(bootsPendulum, "_stiffness", 38f);
        SetFloat(bootsPendulum, "_damping", 2.4f);
        var boots = bootsSwing.gameObject.AddComponent<RawImage>();
        boots.texture = WardrobeTex($"{WardrobeArtBuilder.Folder}/boots.camel.hang.png");
        boots.material = RetroUILook.WardrobeArtMaterial;
        boots.raycastTarget = false;
        Pixel(coatSwing, "Peg", WardrobeArtBuilder.PegPath, new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f),
            new Vector2(0f, -28f * EntryCoatScale), 4f);

        // Tag (user 2026-12-08): tied at the hem peg, its string runs down behind the boots and the tag hangs
        // straight below them.
        var tagSwing = Node("TagSwing", coatSwing);
        tagSwing.SetSiblingIndex(bootsSwing.GetSiblingIndex());
        tagSwing.anchorMin = tagSwing.anchorMax = new Vector2(0.5f, 1f);
        tagSwing.pivot = new Vector2(0.5f, 1f);
        tagSwing.anchoredPosition = new Vector2(0f, -28f * EntryCoatScale);
        tagSwing.sizeDelta = new Vector2(8f, 8f);
        var tagPendulum = tagSwing.gameObject.AddComponent<PaperPendulum>();
        SetFloat(tagPendulum, "_stiffness", 26f);
        SetFloat(tagPendulum, "_damping", 1.8f);
        SetFloat(tagPendulum, "_idleAmplitude", 1.6f);
        const float stringLength = 250f; // boots are 165 tall: the tag clears them
        StringLine(tagSwing, "String", Vector2.zero, stringLength, 0f);
        Vector2 tagSize = new(256f, 100f);
        var tag = Node("Tag", tagSwing);
        tag.anchorMin = tag.anchorMax = new Vector2(0.5f, 1f);
        tag.pivot = new Vector2(0.5f, 0.86f); // the hole
        tag.anchoredPosition = new Vector2(0f, -stringLength);
        tag.sizeDelta = tagSize;
        var tagShadow = Stretch(Node("Shadow", tag), 4f, -4f, 6f, -6f).gameObject.AddComponent<Image>();
        tagShadow.color = PaperPalette.Shadow;
        tagShadow.raycastTarget = false;
        var tagPaper = Stretch(Node("Paper", tag)).gameObject.AddComponent<RawImage>();
        tagPaper.texture = Grain;
        tagPaper.color = PaperPalette.Kraft;
        tagPaper.uvRect = new UnityEngine.Rect(0f, 0f, tagSize.x / 512f, tagSize.y / 512f);
        tagPaper.raycastTarget = false;
        CellPaper(tagShadow, tagPaper);
        Pixel(tag, "Hole", WardrobeArtBuilder.TagHolePath, new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f), new Vector2(0f, -12f), 4f);
        var word = Ink(tag, "Label", "WARDROBE", 36f, PaperPalette.Ink, TextAlignmentOptions.Center);
        Stretch((RectTransform)word.transform, 10f, 10f, 30f, 8f);
        word.characterSpacing = LetterSpacing + 4f;
        var sparkle = Pixel(tag, "Sparkle", WardrobeArtBuilder.SparklePath, new Vector2(1f, 1f), new Vector2(0.5f, 0.5f), new Vector2(-6f, -4f), 3f);
        Pixel(holder, "Nail", WardrobeArtBuilder.NailPath, new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f), nail + new Vector2(0f, -4f), 5f);

        var ui = holder.gameObject.AddComponent<WardrobeEntry>();
        Press(holder, new Vector2(0.95f, 0.93f), coatSwing); // the whole hanger, pulled toward the nail
        Set(ui, "_outfits", AssetDatabase.LoadAssetAtPath<OutfitCatalogSO>(OutfitCatalogPath));
        Set(ui, "_button", button);
        Set(ui, "_coat", coat);
        Set(ui, "_coatSwing", coatPendulum);
        Set(ui, "_boots", boots);
        Set(ui, "_bootsSwing", bootsPendulum);
        Set(ui, "_tagSwing", tagPendulum);
        Set(ui, "_sparkle", sparkle.rectTransform);
        SetFloat(ui, "_coatScale", EntryCoatScale);
        SetFloat(ui, "_bootsScale", EntryBootsScale);
        SetBool(holder.gameObject.AddComponent<PaperCornerFit>(), "_rightSide", true);
        return ui;
    }


    // ─── Wardrobe sheet (clotheslines + receipt) ──────────────────────────────

    private static readonly Color32 ReceiptPaper = new(246, 244, 236, 255);

    /// <summary>Text set at runtime (through Loc in code): no LocText, it would rewrite it with the built English.</summary>
    private static TextMeshProUGUI RuntimeInk(Transform parent, string name, string text, float size, Color color,
        TextAlignmentOptions align = TextAlignmentOptions.Left, bool wrap = false)
    {
        var t = Ink(parent, name, text, size, color, align, wrap);
        if (t.TryGetComponent(out LocText loc)) Object.DestroyImmediate(loc);
        return t;
    }

    private static RectTransform TopCenter(RectTransform rt, Vector2 position, Vector2 size)
    {
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 1f);
        rt.pivot = new Vector2(0.5f, 1f);
        rt.anchoredPosition = position;
        rt.sizeDelta = size;
        return rt;
    }

    private static WardrobeUIPanel BuildWardrobeSheet(Transform parent, ContributorCardUI card, MainMenuUIPanel mainSheet,
        WardrobeEntry entry, LanguageCard languageCard)
    {
        var root = Stretch(Node("WardrobeSheet", parent));
        var panel = root.gameObject.AddComponent<WardrobeUIPanel>();

        var templates = Node("Templates", root);
        templates.gameObject.SetActive(false);
        Image segment = BuildLineSegment(templates);
        RawImage nail = Pixel(templates, "Nail", WardrobeArtBuilder.NailPath, new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f), Vector2.zero, 5f);
        RawImage peg = Pixel(templates, "Peg", WardrobeArtBuilder.PegPath, new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f), Vector2.zero, 4f);
        RectTransform spare = BuildSpareHanger(templates);

        var coats = TopCenter(Node("CoatLine", root), Vector2.zero, Vector2.zero);
        var boots = TopCenter(Node("BootLine", root), Vector2.zero, Vector2.zero);
        WardrobeItemView coatTemplate = BuildItemTemplate(coats, "CoatTemplate", premiumSparkles: new[] { new Vector2(-64f, -60f), new Vector2(70f, -110f), new Vector2(-50f, -170f) });
        WardrobeItemView bootTemplate = BuildItemTemplate(boots, "BootTemplate", premiumSparkles: new[] { new Vector2(-80f, -40f), new Vector2(84f, -70f), new Vector2(-30f, -140f) });

        // Lines run from the Worker Profile's edge to the receipt; 4 pieces each, coats with two spare hangers pushed aside.
        var so = new SerializedObject(panel);
        var rows = so.FindProperty("_rows");
        rows.arraySize = 2;
        void Row(int i, OutfitSlot slot, RectTransform container, WardrobeItemView template, float y, float sag, float scale, float tagDrop, float[] slots, float[] spares, bool pegs, float hookRow = 0f)
        {
            var r = rows.GetArrayElementAtIndex(i);
            r.FindPropertyRelative("slot").enumValueIndex = (int)slot;
            r.FindPropertyRelative("container").objectReferenceValue = container;
            r.FindPropertyRelative("template").objectReferenceValue = template;
            r.FindPropertyRelative("from").vector2Value = new Vector2(-350f, y);
            r.FindPropertyRelative("to").vector2Value = new Vector2(480f, y);
            r.FindPropertyRelative("sag").floatValue = sag;
            r.FindPropertyRelative("scale").floatValue = scale;
            r.FindPropertyRelative("tagDrop").floatValue = tagDrop;
            r.FindPropertyRelative("pegs").boolValue = pegs;
            r.FindPropertyRelative("hookRow").floatValue = hookRow;
            bool hooks = hookRow > 0f;
            r.FindPropertyRelative("hookBack").vector2Value = hooks ? WardrobeArtBuilder.CoatHookBack : Vector2.zero;
            r.FindPropertyRelative("spareHookBack").vector2Value = hooks ? WardrobeArtBuilder.HangerHookBack : Vector2.zero;
            var s = r.FindPropertyRelative("slots");
            s.arraySize = slots.Length;
            for (int k = 0; k < slots.Length; k++) s.GetArrayElementAtIndex(k).floatValue = slots[k];
            var h = r.FindPropertyRelative("spareHangers");
            h.arraySize = spares.Length;
            for (int k = 0; k < spares.Length; k++) h.GetArrayElementAtIndex(k).floatValue = spares[k];
        }
        // Coats (7.2 px/art px = 158 wide) a hand apart, the spare hangers pushed to the right end; boots spread over the
        // whole line. Premium pieces hang last (rightmost): WardrobeUIPanel orders them.
        Row(0, OutfitSlot.Uniform, coats, coatTemplate, 190f, 34f, ShopCoatScale, 10f, new[] { 0.09f, 0.285f, 0.48f, 0.675f },
            new[] { 0.865f, 0.93f }, pegs: false, hookRow: WardrobeArtBuilder.CoatHookRow);
        Row(1, OutfitSlot.Boots, boots, bootTemplate, 610f, 26f, 5.2f, 8f, new[] { 0.11f, 0.37f, 0.63f, 0.89f }, new float[0], pegs: true);
        so.ApplyModifiedPropertiesWithoutUndo();

        (WardrobeReceipt receipt, RectTransform receiptHolder) = BuildReceipt(root);

        Set(panel, "_outfits", AssetDatabase.LoadAssetAtPath<OutfitCatalogSO>(OutfitCatalogPath));
        Set(panel, "_segmentTemplate", segment);
        Set(panel, "_nailTemplate", nail.rectTransform);
        Set(panel, "_pegTemplate", peg.rectTransform);
        Set(panel, "_spareHangerTemplate", spare);
        Set(panel, "_receipt", receipt);
        Set(panel, "_receiptHolder", receiptHolder);
        Set(panel, "_card", card);
        var panelSo = new SerializedObject(panel);
        void Refs(string field, params RectTransform[] items)
        {
            var p = panelSo.FindProperty(field);
            p.arraySize = items.Length;
            for (int i = 0; i < items.Length; i++) p.GetArrayElementAtIndex(i).objectReferenceValue = items[i];
        }
        Refs("_takeDown", (RectTransform)mainSheet.transform);
        Refs("_slideAway", (RectTransform)entry.transform, (RectTransform)languageCard.transform);
        panelSo.ApplyModifiedPropertiesWithoutUndo();
        return panel;
    }

    private static Image BuildLineSegment(Transform parent)
    {
        var rt = Node("LineSegment", parent);
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 1f);
        rt.pivot = new Vector2(0f, 0.5f);
        rt.sizeDelta = new Vector2(10f, 4f);
        var img = rt.gameObject.AddComponent<Image>();
        img.color = StringColor;
        img.material = RetroUILook.WardrobeRopeMaterial;
        img.raycastTarget = false;
        return img;
    }

    private static RectTransform BuildSpareHanger(Transform parent)
    {
        Texture2D tex = WardrobeTex(WardrobeArtBuilder.HangerPath);
        var rt = TopCenter(Node("SpareHanger", parent), Vector2.zero, new Vector2(tex.width, tex.height) * ShopCoatScale);
        rt.pivot = new Vector2(0.5f, 1f - WardrobeArtBuilder.HangerHookRow / tex.height); // the hook curl on the rope
        var swing = rt.gameObject.AddComponent<PaperPendulum>();
        SetFloat(swing, "_stiffness", 70f);
        SetFloat(swing, "_damping", 1.4f);
        SetFloat(swing, "_idleAmplitude", 1.2f);
        var img = rt.gameObject.AddComponent<RawImage>();
        img.texture = tex;
        img.material = RetroUILook.WardrobeArtMaterial;
        img.raycastTarget = false;
        return rt;
    }

    /// <summary>One hanging piece: hit area, swinging art, a small tag on a string under it, premium sparkles.</summary>
    private static WardrobeItemView BuildItemTemplate(Transform parent, string name, Vector2[] premiumSparkles)
    {
        var item = TopCenter(Node(name, parent), Vector2.zero, new Vector2(10f, 10f));
        var hit = TopCenter(Node("Hit", item), Vector2.zero, new Vector2(160f, 260f));
        var hitImg = hit.gameObject.AddComponent<Image>();
        hitImg.color = new Color(0f, 0f, 0f, 0f);

        var swing = TopCenter(Node("Swing", item), Vector2.zero, Vector2.zero);
        var pendulum = swing.gameObject.AddComponent<PaperPendulum>();
        // Selection: a bold contour (the piece's grown silhouette) behind the art.
        var highlight = TopCenter(Node("Highlight", swing), Vector2.zero, new Vector2(160f, 180f)).gameObject.AddComponent<RawImage>();
        highlight.material = RetroUILook.WardrobeArtMaterial;
        highlight.color = PaperPalette.Paper;
        highlight.raycastTarget = false;
        var art = TopCenter(Node("Art", swing), Vector2.zero, new Vector2(160f, 180f)).gameObject.AddComponent<RawImage>();
        art.material = RetroUILook.WardrobeArtMaterial;
        art.raycastTarget = false;

        var tagSwing = TopCenter(Node("TagSwing", swing), new Vector2(0f, -180f), Vector2.zero);
        var tagPendulum = tagSwing.gameObject.AddComponent<PaperPendulum>();
        SetFloat(tagPendulum, "_stiffness", 40f);
        SetFloat(tagPendulum, "_damping", 2.2f);
        SetFloat(tagPendulum, "_idleAmplitude", 1.4f);
        StringLine(tagSwing, "String", Vector2.zero, 34f, 0f);
        Vector2 tagSize = new(112f, 50f);
        var tag = TopCenter(Node("Tag", tagSwing), new Vector2(0f, -28f), tagSize);
        var shadow = Stretch(Node("Shadow", tag), 3f, -3f, 5f, -5f).gameObject.AddComponent<Image>();
        shadow.color = PaperPalette.Shadow;
        shadow.raycastTarget = false;
        var paper = Stretch(Node("Paper", tag)).gameObject.AddComponent<RawImage>();
        paper.texture = Grain;
        paper.color = PaperPalette.Kraft;
        paper.uvRect = new UnityEngine.Rect(0f, 0f, tagSize.x / 512f, tagSize.y / 512f);
        paper.raycastTarget = false;
        CellPaper(shadow, paper);
        Pixel(tag, "Hole", WardrobeArtBuilder.TagHolePath, new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f), new Vector2(0f, -8f), 3f);

        var price = Node("Price", tag);
        Stretch(price, 8f, 8f, 14f, 2f);
        RowGroup(price, 6f, TextAnchor.MiddleCenter);
        var coin = Pixel(price, "Coin", WardrobeArtBuilder.CoinPath, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, 2f);
        Layout(coin, 24f, 26f);
        var amount = RuntimeInk(price, "Amount", "000", Small, PaperPalette.Ink, TextAlignmentOptions.MidlineLeft);
        amount.raycastTarget = false;
        var check = Place(Node("Check", tag), new Vector2(0.5f, 0.5f), new Vector2(0f, -6f), new Vector2(34f, 34f)).gameObject.AddComponent<RawImage>();
        check.rectTransform.pivot = new Vector2(0.5f, 0.5f);
        check.texture = AssetDatabase.LoadAssetAtPath<Texture2D>(CheckMarkPath);
        check.material = RetroUILook.WardrobeArtMaterial;
        check.color = PaperPalette.GreenInk;
        check.raycastTarget = false;

        var sparkles = new RectTransform[premiumSparkles.Length];
        for (int i = 0; i < premiumSparkles.Length; i++)
            sparkles[i] = Pixel(swing, "Sparkle" + i, i == 0 ? WardrobeArtBuilder.SparklePath : WardrobeArtBuilder.SparkleSmallPath,
                new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f), premiumSparkles[i], i == 0 ? 4f : 5f).rectTransform;

        var view = item.gameObject.AddComponent<WardrobeItemView>();
        Set(view, "_swingRoot", swing);
        Set(view, "_swing", pendulum);
        Set(view, "_art", art);
        Press(item, new Vector2(0.92f, 0.92f), art.transform);
        Set(view, "_highlight", highlight);
        Set(view, "_tagSwingRoot", tagSwing);
        Set(view, "_tagSwing", tagPendulum);
        Set(view, "_tag", tag);
        Set(view, "_tagPaper", paper);
        Set(view, "_priceGroup", price);
        Set(view, "_price", amount);
        Set(view, "_check", check);
        Set(view, "_hit", hit);
        var viewSo = new SerializedObject(view);
        var sp = viewSo.FindProperty("_sparkles");
        sp.arraySize = sparkles.Length;
        for (int i = 0; i < sparkles.Length; i++) sp.GetArrayElementAtIndex(i).objectReferenceValue = sparkles[i];
        viewSo.ApplyModifiedPropertiesWithoutUndo();
        return view;
    }

    /// <summary>Thermal receipt slip, taped at the top: header, +/- lines, action button with the price, PAID stamp, X.</summary>
    private static (WardrobeReceipt receipt, RectTransform holder) BuildReceipt(Transform parent)
    {
        Vector2 size = new(380f, 380f);
        var holder = TopCenter(Node("Receipt", parent), new Vector2(700f, -200f), size); // under the FULL SCREEN tab
        var slip = Stretch(Node("Slip", holder));
        slip.pivot = new Vector2(0.5f, 1f);
        slip.localEulerAngles = new Vector3(0f, 0f, 2f);
        var shadow = Stretch(Node("Shadow", slip), -6f, 6f, 10f, -14f).gameObject.AddComponent<Image>();
        shadow.color = PaperPalette.Shadow;
        shadow.raycastTarget = false;
        var paper = Stretch(Node("Paper", slip)).gameObject.AddComponent<RawImage>();
        paper.texture = Grain;
        paper.color = ReceiptPaper;
        paper.uvRect = new UnityEngine.Rect(0f, 0f, size.x / 512f, size.y / 512f);
        paper.raycastTarget = true; // clicks on the slip never fall through
        CellPaper(shadow, paper);
        // Torn bottom: a row of teeth under the paper.
        var edgeTex = WardrobeTex(WardrobeArtBuilder.ReceiptEdgePath);
        var edge = Node("TornEdge", slip);
        edge.anchorMin = new Vector2(0f, 0f);
        edge.anchorMax = new Vector2(1f, 0f);
        edge.pivot = new Vector2(0.5f, 1f);
        edge.anchoredPosition = Vector2.zero;
        edge.sizeDelta = new Vector2(0f, edgeTex.height * 3f);
        var edgeImg = edge.gameObject.AddComponent<RawImage>();
        edgeImg.texture = edgeTex;
        edgeImg.color = ReceiptPaper;
        edgeImg.material = RetroUILook.WardrobeArtMaterial;
        edgeImg.uvRect = new UnityEngine.Rect(0f, 0f, size.x / (edgeTex.width * 3f), 1f);
        edgeImg.raycastTarget = false;

        var c = Stretch(Node("Content", slip));
        Column(c, 0f, new RectOffset(24, 24, 22, 22));

        // Header: icon, name over kind.
        var header = Node("Header", c);
        Layout(header, 96f); // a long name (RU) takes two lines
        RowGroup(header, 14f, TextAnchor.MiddleLeft);
        var iconSlot = Node("IconSlot", header);
        Layout(iconSlot, 72f, 76f, flexW: 0f);
        var icon = Stretch(Node("Icon", iconSlot)).gameObject.AddComponent<RawImage>();
        icon.material = RetroUILook.WardrobeArtMaterial;
        icon.raycastTarget = false;
        var titles = Node("Titles", header);
        Layout(titles, 96f, flexW: 1f);
        Column(titles, 0f, new RectOffset(0, 46, 6, 0));
        var name = RuntimeInk(titles, "Name", "EXECUTIVE", Small, PaperPalette.Ink, wrap: true);
        var kind = RuntimeInk(titles, "Kind", "BOOTS", Tiny, PaperPalette.FadedInk);
        Layout(kind, 26f);
        Rule(c, 2f, faded: true, spaceAround: 8f);

        // + / - lines: sign column, wrapped plain text.
        var lines = Node("Lines", c);
        Column(lines, 6f, new RectOffset(0, 0, 4, 4));
        Layout(lines, flexH: 0f);
        const int lineCount = 4;
        var rows = new GameObject[lineCount];
        var signs = new TextMeshProUGUI[lineCount];
        var texts = new TextMeshProUGUI[lineCount];
        for (int i = 0; i < lineCount; i++)
        {
            var row = Node("Line" + i, lines);
            RowGroup(row, 8f, TextAnchor.UpperLeft);
            signs[i] = RuntimeInk(row, "Sign", "+", Small, PaperPalette.GreenInk);
            Layout(signs[i], -1f, 22f, flexW: 0f);
            texts[i] = RuntimeInk(row, "Text", "PLAIN LINE", Small, PaperPalette.GreenInk, wrap: true);
            Layout(texts[i], -1f, -1f, flexW: 1f);
            rows[i] = row.gameObject;
        }
        Gap(c, 0f, 1f);
        Rule(c, 2f, faded: true, spaceAround: 8f);

        // Action button: frame (ink outline when WEAR) under a face; label left, coin + price right.
        var buttonRt = Node("Action", c);
        Layout(buttonRt, 64f);
        var frame = Stretch(Node("Frame", buttonRt)).gameObject.AddComponent<Image>();
        frame.color = Color.clear;
        frame.raycastTarget = true;
        var face = Stretch(Node("Face", buttonRt), 4f, 4f, 4f, 4f).gameObject.AddComponent<Image>();
        face.color = PaperPalette.Signal;
        face.raycastTarget = false;
        var button = buttonRt.gameObject.AddComponent<Button>();
        Press(buttonRt, new Vector2(0.95f, 0.88f));
        button.targetGraphic = frame;
        button.transition = Selectable.Transition.None;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        buttonRt.gameObject.AddComponent<PaperShakeOnClick>();
        var label = RuntimeInk(buttonRt, "Label", "BUY", Body, PaperPalette.Ink, TextAlignmentOptions.Center);
        Stretch((RectTransform)label.transform, 16f, 150f, 0f, 0f);
        var priceGroup = Node("Price", buttonRt);
        priceGroup.anchorMin = new Vector2(1f, 0f);
        priceGroup.anchorMax = new Vector2(1f, 1f);
        priceGroup.pivot = new Vector2(1f, 0.5f);
        priceGroup.sizeDelta = new Vector2(150f, 0f);
        priceGroup.anchoredPosition = new Vector2(-12f, 0f);
        RowGroup(priceGroup, 8f, TextAnchor.MiddleRight);
        var coin = Pixel(priceGroup, "Coin", WardrobeArtBuilder.CoinPath, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, 3f);
        Layout(coin, 36f, 39f);
        var price = RuntimeInk(priceGroup, "Amount", "285", Body, PaperPalette.Ink, TextAlignmentOptions.MidlineLeft);

        // PAID: green rubber stamp over the lines, hidden until a purchase.
        var stamp = Place(Node("PaidStamp", slip), new Vector2(0.5f, 0.5f), new Vector2(10f, 10f), new Vector2(276f, 84f)); // RU ВЫПЛАЧЕНО
        stamp.pivot = new Vector2(0.5f, 0.5f);
        stamp.anchoredPosition = new Vector2(24f, -58f); // the blank band over the button: legible, not on the lines
        stamp.localEulerAngles = new Vector3(0f, 0f, 11f);
        stamp.gameObject.AddComponent<CanvasGroup>().blocksRaycasts = false;
        var stampFrame = Stretch(Node("Frame", stamp)).gameObject.AddComponent<RawImage>();
        stampFrame.texture = AssetDatabase.LoadAssetAtPath<Texture2D>(StampFramePath);
        stampFrame.color = PaperPalette.GreenInk;
        stampFrame.raycastTarget = false;
        var paid = Ink(stamp, "Label", "PAID", Heading, PaperPalette.GreenInk, TextAlignmentOptions.Center);
        Stretch((RectTransform)paid.transform, 8f, 8f, 6f, 6f);
        paid.characterSpacing = LetterSpacing + 6f;

        // X: closes the whole wardrobe.
        var close = Place(Node("Close", slip), Vector2.one, new Vector2(-14f, -14f), new Vector2(46f, 46f));
        var closeFrame = close.gameObject.AddComponent<Image>();
        closeFrame.color = PaperPalette.Ink;
        var closeFace = Stretch(Node("Face", close), 3f, 3f, 3f, 3f).gameObject.AddComponent<Image>();
        closeFace.color = ReceiptPaper;
        closeFace.raycastTarget = false;
        Pixel(close, "X", WardrobeArtBuilder.CloseXPath, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, 3f);
        var closeButton = close.gameObject.AddComponent<Button>();
        closeButton.targetGraphic = closeFrame;
        closeButton.transition = Selectable.Transition.None;
        closeButton.navigation = new Navigation { mode = Navigation.Mode.None };
        var closeHover = Stretch(Node("Hover", close), 3f, 3f, 3f, 3f).gameObject.AddComponent<Image>();
        closeHover.color = Clear(PaperPalette.Marker);
        closeHover.raycastTarget = false;
        close.gameObject.AddComponent<PaperButton>().Configure(closeHover, null, null, new Graphic[] { });
        Press(close, new Vector2(0.82f, 0.82f));

        Tape(holder, new Vector2(0.5f, 1f), new Vector2(-20f, 0f), 130f, -4f, 40f);

        var receipt = holder.gameObject.AddComponent<WardrobeReceipt>();
        Set(receipt, "_slip", slip);
        Set(receipt, "_icon", icon);
        Set(receipt, "_name", name);
        Set(receipt, "_kind", kind);
        var so = new SerializedObject(receipt);
        void Arr(string field, Object[] items)
        {
            var p = so.FindProperty(field);
            p.arraySize = items.Length;
            for (int i = 0; i < items.Length; i++) p.GetArrayElementAtIndex(i).objectReferenceValue = items[i];
        }
        Arr("_lineRows", rows);
        Arr("_lineSigns", signs);
        Arr("_lineTexts", texts);
        so.ApplyModifiedPropertiesWithoutUndo();
        Set(receipt, "_button", button);
        Set(receipt, "_buttonFace", face);
        Set(receipt, "_buttonFrame", frame);
        Set(receipt, "_buttonLabel", label);
        Set(receipt, "_priceGroup", priceGroup.gameObject);
        Set(receipt, "_price", price);
        Set(receipt, "_paidStamp", stamp);
        Set(receipt, "_close", closeButton);
        return (receipt, holder);
    }
}
