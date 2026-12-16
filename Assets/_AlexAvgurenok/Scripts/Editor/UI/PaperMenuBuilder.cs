using Avgurenok.API;
using Avgurenok.Gameplay;
using Avgurenok.UI;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using static PaperUIKit;

/// <summary>
/// Builds the paper main menu (MainMenu scene), the paper pause menu (Game scene) and the list-row
/// prefabs from code. Rerun after changing any layout here; hand edits to the built objects are lost.
/// One sheet is active at a time; dialog slips dim whatever sheet lies under them.
/// </summary>
public static partial class PaperMenuBuilder
{
    private const string MainMenuScenePath = "Assets/_AlexAvgurenok/Scenes/MainMenu.unity";
    private const string GameScenePath = "Assets/_AlexAvgurenok/Scenes/Game.unity";
    private const string PersistentScenePath = "Assets/_AlexAvgurenok/Scenes/Persistent.unity";
    private const string PrefabFolder = "Assets/_AlexAvgurenok/Prefabs/UI/";
    private const string PlayerRowPath = PrefabFolder + "PlayerRowUI.prefab";
    private const string VoiceRowPath = PrefabFolder + "InGamePlayerRowUI.prefab";
    private const string LobbyItemPath = PrefabFolder + "LobbyListItem.prefab";
    private const string MessagePath = PrefabFolder + "MessagePrefab.prefab";

    private const string MenuCanvasName = "MainMenuCanvas";
    private const string OldMenuCanvasName = "EntranceTerminalCanvas";
    // Tall enough for the career statistics and the account block; the flexible gap between them takes the slack.
    private static readonly Vector2 CardSize = new(540f, 940f); // +40 (2026-12-08): the Sovereign sticker under the ID photo

    [MenuItem("IRON MAW/UI/Rebuild Paper Menus (all)")]
    public static void BuildAll()
    {
        BuildPrefabs();
        BuildMainMenu();
        BuildPauseMenu();
        StripBriefing();
        WireLoadingScreenRetroLook();
    }

    /// <summary>Retro materials on the menus as they are now (no relayout), the row prefabs and the loading screen.</summary>
    [MenuItem("IRON MAW/UI/Apply Retro Look (no rebuild)")]
    public static void ApplyRetroLookAll()
    {
        EnsureTextures();
        RetroUILook.EnsureMaterials();
        foreach (string path in new[] { PlayerRowPath, VoiceRowPath, LobbyItemPath, MessagePath })
        {
            GameObject contents = PrefabUtility.LoadPrefabContents(path);
            try
            {
                ApplyRetroLook(contents.transform);
                PrefabUtility.SaveAsPrefabAsset(contents, path);
            }
            finally { PrefabUtility.UnloadPrefabContents(contents); }
        }

        Scene menuScene = OpenScene(MainMenuScenePath, out bool menuOpened);
        try
        {
            GameObject canvas = FindRoot(menuScene, MenuCanvasName) ?? throw new System.InvalidOperationException($"MainMenu has no {MenuCanvasName}.");
            ApplyRetroLook(canvas.transform);
            EditorSceneManager.MarkSceneDirty(menuScene);
            EditorSceneManager.SaveScene(menuScene);
        }
        finally { CloseScene(menuScene, menuOpened); }

        Scene gameScene = OpenScene(GameScenePath, out bool gameOpened);
        try
        {
            ApplyRetroLook(FindPausePanel(gameScene));
            EditorSceneManager.MarkSceneDirty(gameScene);
            EditorSceneManager.SaveScene(gameScene);
        }
        finally { CloseScene(gameScene, gameOpened); }

        WireLoadingScreenRetroLook();
        AssetDatabase.SaveAssets();
    }

    private static void ApplyRetroLook(Transform root)
    {
        int changed = RetroUILook.Apply(root, RetroUILook.ImageMaterial, RetroUILook.InkMaterial, RetroUILook.IconMaterial);
        Debug.Log($"[PaperMenuBuilder] Retro look on '{root.name}': {changed} graphics.");
    }

    private static Transform FindPausePanel(Scene scene)
    {
        GameObject canvas = FindInScene(scene, "PauseMenuCanvas") ?? throw new System.InvalidOperationException("Game scene has no PauseMenuCanvas.");
        var controller = canvas.GetComponentInChildren<PauseMenuController>(true) ?? throw new System.InvalidOperationException("No PauseMenuController.");
        return controller.transform.Find("PauseMenuPanel") ?? throw new System.InvalidOperationException("No PauseMenuPanel: rebuild the pause menu.");
    }

    /// <summary>The loading view is built at runtime from these two materials.</summary>
    [MenuItem("IRON MAW/UI/Wire Loading Screen Retro Look")]
    public static void WireLoadingScreenRetroLook()
    {
        EnsureTextures();
        RetroUILook.EnsureMaterials();
        Scene scene = OpenScene(PersistentScenePath, out bool opened);
        try
        {
            GameObject canvas = FindRoot(scene, "LoadingController&Canvas") ?? throw new System.InvalidOperationException("Persistent has no LoadingController&Canvas.");
            var loading = canvas.GetComponent<LoadingScreenController>() ?? throw new System.InvalidOperationException("No LoadingScreenController.");
            Set(loading, "_fontMaterial", RetroUILook.LoadingInkMaterial);
            Set(loading, "_imageMaterial", RetroUILook.LoadingImageMaterial);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log("[PaperMenuBuilder] Loading screen retro materials wired.");
        }
        finally { CloseScene(scene, opened); }
    }

    // ─── Row prefabs ──────────────────────────────────────────────────────────

    [MenuItem("IRON MAW/UI/Rebuild Paper Row Prefabs")]
    public static void BuildPrefabs()
    {
        EnsureTextures();
        RetroUILook.EnsureMaterials();
        SavePrefab(BuildPlayerRow(), PlayerRowPath);
        SavePrefab(BuildVoiceRow(), VoiceRowPath);
        SavePrefab(BuildLobbyItem(), LobbyItemPath);
        SavePrefab(BuildMessage(), MessagePath);
        AssetDatabase.SaveAssets();
    }

    private static void SavePrefab(GameObject go, string path)
    {
        ApplyRetroLook(go.transform);
        PrefabUtility.SaveAsPrefabAsset(go, path);
        Object.DestroyImmediate(go);
    }

    // Column at the right end of every crew row (and its header): the longest distance, "999.9 KM" (longer ones overflow left).
    private static float RecordColumnWidth => CharWidth(Small) * 8f + 4f;

    private static GameObject BuildPlayerRow()
    {
        var root = Node("PlayerRowUI", null);
        root.sizeDelta = new Vector2(560f, 48f);
        Layout(root, 48f);
        RowGroup(root, 10f);

        var host = Ink(root, "Host", "HOST", Tiny, PaperPalette.Stamp, TextAlignmentOptions.Center);
        Layout(host, 48f, 58f);
        var name = Ink(root, "Name", "NAME", 24f, PaperPalette.Ink);
        Layout(name, 48f, flexW: 1f);
        name.overflowMode = TextOverflowModes.Ellipsis;
        var status = Ink(root, "Status", "NOT READY", Small, PaperPalette.FadedInk, TextAlignmentOptions.Right);
        Layout(status, 48f, CharWidth(Small) * 9f + 6f);
        var volLabel = Ink(root, "VolumeLabel", "VOL", Tiny, PaperPalette.FadedInk, TextAlignmentOptions.Right);
        Layout(volLabel, 48f, CharWidth(Tiny) * 4f + 4f); // RU ЗВУК
        var volSlot = Node("Volume", root);
        Layout(volSlot, 48f, 96f);
        var volume = InkSlider(volSlot);
        volume.minValue = 0f;
        volume.maxValue = 1f;
        var kick = Bracket(root, "REMOVE", Tiny, PaperPalette.Stamp);
        // Last in the row on purpose: later columns hide (volume, kick), the last one always ends at the same edge.
        var record = Ink(root, "Record", "0.0 KM", Small, PaperPalette.GreenInk, TextAlignmentOptions.Right);
        Layout(record, 48f, RecordColumnWidth);
        if (record.TryGetComponent(out LocText recordLoc)) Object.DestroyImmediate(recordLoc); // filled at runtime

        var row = root.gameObject.AddComponent<PlayerRowUI>();
        Set(row, "_nicknameText", name);
        Set(row, "_statusText", status);
        Set(row, "_recordText", record);
        Set(row, "_hostIcon", host.gameObject);
        Set(row, "_kickButton", kick);
        Set(row, "_volumeSlider", volume);
        Set(row, "_volumeSliderLabel", volLabel);
        return root.gameObject;
    }

    private static GameObject BuildVoiceRow()
    {
        var root = Node("InGamePlayerRowUI", null);
        root.sizeDelta = new Vector2(560f, 44f);
        Layout(root, 44f);
        RowGroup(root, 14f);
        var name = Ink(root, "Name", "NAME", 24f, PaperPalette.Ink);
        Layout(name, 44f, flexW: 1f);
        name.overflowMode = TextOverflowModes.Ellipsis;
        var slot = Node("Volume", root);
        Layout(slot, 44f, 220f);
        var volume = InkSlider(slot);
        volume.minValue = 0f;
        volume.maxValue = 1f;

        var row = root.gameObject.AddComponent<VoiceRowUI>();
        Set(row, "_nicknameText", name);
        Set(row, "_volumeSlider", volume);
        return root.gameObject;
    }

    // Crew list columns, shared by the row prefab and the header line above the list.
    private const float LobbyPlayersWidth = 70f;
    private const float LobbyKindWidth = 120f;
    private const float LobbyLinkWidth = 70f;
    private const float LobbyJoinWidth = 84f; // RU ВОЙТИ

    private static GameObject BuildLobbyItem()
    {
        var root = Node("LobbyListItem", null);
        root.sizeDelta = new Vector2(540f, 48f);
        Layout(root, 48f);
        var highlight = root.gameObject.AddComponent<Image>();
        highlight.color = Clear(PaperPalette.Marker);
        var button = root.gameObject.AddComponent<Button>();
        button.transition = Selectable.Transition.None;
        button.navigation = new Navigation { mode = Navigation.Mode.None };

        var pointer = Ink(root, "Pointer", "►", 24f, PaperPalette.Ink);
        Place((RectTransform)pointer.transform, new Vector2(0f, 0.5f), new Vector2(4f, 0f), new Vector2(24f, 48f));
        var line = Stretch(Node("Line", root), 34f, 8f);
        RowGroup(line, 12f);
        var name = Ink(line, "Name", "A-000", 24f, PaperPalette.Ink);
        Layout(name, 48f, flexW: 1f);
        var players = Ink(line, "Players", "0/4", 24f, PaperPalette.Ink, TextAlignmentOptions.Right);
        Layout(players, 48f, LobbyPlayersWidth);
        var kind = Ink(line, "Kind", "OPEN", Small, PaperPalette.FadedInk, TextAlignmentOptions.Right);
        Layout(kind, 48f, LobbyKindWidth);
        var link = Ink(line, "Link", "?", Small, PaperPalette.Ink, TextAlignmentOptions.Right);
        Layout(link, 48f, LobbyLinkWidth);
        var join = Ink(line, "Join", "JOIN", Small, PaperPalette.Ink, TextAlignmentOptions.Right);
        Layout(join, 48f, LobbyJoinWidth);

        var feedback = root.gameObject.AddComponent<PaperButton>();
        feedback.Configure(highlight, line, pointer, new Graphic[] { name, players, kind, join, pointer });
        Press(root, new Vector2(1f, 0.84f), line);

        var item = root.gameObject.AddComponent<LobbyListItemUI>();
        Set(item, "_name", name);
        Set(item, "_publicOrPrivate", kind);
        Set(item, "_players", players);
        Set(item, "_link", link);
        Set(item, "_joinButton", button);
        return root.gameObject;
    }

    private static GameObject BuildMessage()
    {
        var root = Node("MessagePrefab", null);
        root.sizeDelta = new Vector2(440f, 30f);
        var column = Column(root, 0f, new RectOffset(0, 0, 2, 2));
        var text = Ink(root, "Text", "00:00 NAME: TEXT", Small, PaperPalette.Ink, TextAlignmentOptions.TopLeft, wrap: true);
        var fitter = root.gameObject.AddComponent<ContentSizeFitter>();
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        return root.gameObject;
    }

    // ─── Main menu ────────────────────────────────────────────────────────────

    [MenuItem("IRON MAW/UI/Rebuild Paper Main Menu")]
    public static void BuildMainMenu()
    {
        EnsureTextures();
        Scene scene = OpenScene(MainMenuScenePath, out bool opened);
        try
        {
            GameObject old = FindRoot(scene, OldMenuCanvasName);
            GameObject previous = FindRoot(scene, MenuCanvasName);
            LobbyRoomUIAdviser oldAdviser = (old != null ? old : previous)?.GetComponent<LobbyRoomUIAdviser>();
            if (oldAdviser == null) throw new System.InvalidOperationException("No LobbyRoomUIAdviser to take the lobby settings from.");
            var adviserSo = new SerializedObject(oldAdviser);
            Object privateSettings = adviserSo.FindProperty("_privateLobbySettings").objectReferenceValue;
            Object publicSettings = adviserSo.FindProperty("_publicLobbySettings").objectReferenceValue;
            Canvas oldCanvas = (old != null ? old : previous).GetComponent<Canvas>();
            RenderMode renderMode = oldCanvas.renderMode;
            Camera worldCamera = oldCanvas.worldCamera;
            float planeDistance = oldCanvas.planeDistance;
            int sortingOrder = oldCanvas.sortingOrder;

            var canvasGo = new GameObject(MenuCanvasName, typeof(RectTransform));
            SceneManager.MoveGameObjectToScene(canvasGo, scene);
            canvasGo.layer = LayerMask.NameToLayer("UI");
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = renderMode;
            canvas.worldCamera = worldCamera;
            canvas.planeDistance = planeDistance;
            canvas.sortingOrder = sortingOrder;
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            SetPaperScaling(scaler);
            canvasGo.AddComponent<GraphicRaycaster>();

            Transform root = canvasGo.transform;
            BuildDesk(root);

            var panels = canvasGo.AddComponent<MainMenuPanels>();
            var adviser = canvasGo.AddComponent<LobbyRoomUIAdviser>();
            Set(adviser, "_privateLobbySettings", privateSettings);
            Set(adviser, "_publicLobbySettings", publicSettings);

            // The worker profile lies under the main sheet (the focus); a click raises it over the sheet (PaperCardInspector).
            ContributorCardUI card = BuildContributorCard(root);
            MainMenuUIPanel menu = BuildRootSheet(root);
            Set(card.GetComponent<PaperCardInspector>(), "_coverSheet", menu.transform);
            LanguageCard languageCard = BuildLanguageCard(root);
            WardrobeEntry wardrobeEntry = BuildWardrobeEntry(root);
            WardrobeUIPanel wardrobe = BuildWardrobeSheet(root, card, menu, wardrobeEntry, languageCard);
            { // raised over the wardrobe too (it is built after the main sheet)
                var so = new SerializedObject(card.GetComponent<PaperCardInspector>());
                var covers = so.FindProperty("_moreCovers");
                covers.arraySize = 1;
                covers.GetArrayElementAtIndex(0).objectReferenceValue = wardrobe.transform;
                so.ApplyModifiedPropertiesWithoutUndo();
            }
            LobbyListUIPanel list = BuildLobbyList(root);
            LobbyRoomUIPanel room = BuildLobbyRoom(root, adviser);
            SettingsUIPanel settings = BuildSettings(root, "SettingsSheet", out SettingsHost settingsHost, dim: false, statsReset: true);
            var hostPassword = BuildPasswordSlip(root, "HostPasswordSlip",
                "OPEN CREW WITH PASSWORD", "CHOOSE A PASSWORD AND GIVE IT TO YOUR FRIENDS.", "PASSWORD", "OPEN CREW");
            var clientPassword = BuildPasswordSlip(root, "ClientPasswordSlip",
                "THIS CREW HAS A PASSWORD", "ASK THE CREW FOR IT.", "PASSWORD", "JOIN");
            var joinCode = BuildPasswordSlip(root, "JoinCodeSlip",
                "JOIN WITH A CODE", "THE CREW HOST SEES THE CODE ON THE CREW FORM.", "CODE", "JOIN");
            NameEntryUIPanel nameEntry = BuildNameSlip(root);
            HairColorUIPanel hairColor = BuildHairSlip(root);
            AccountFormUIPanel signInForm = BuildAccountForm(root, "SignInSlip", "SIGN IN TO YOUR ACCOUNT",
                "YOUR RECORD (NAME NOW, STATISTICS LATER) LOADS FROM THE ACCOUNT ON ANY DEVICE.", "SIGN IN", signUp: false);
            AccountFormUIPanel signUpForm = BuildAccountForm(root, "SignUpSlip", "CREATE AN ACCOUNT",
                "YOUR CURRENT NAME MOVES INTO THE NEW ACCOUNT. THE ACCOUNT NAME IS ONLY FOR SIGNING IN: YOUR CREW SEES YOUR NAME.",
                "CREATE", signUp: true);
            LobbyLoadingUIPanel loading = BuildLoadingSlip(root);
            MessageUIPanel message = BuildMessageSlip(root, "MessageSlip", "NOTICE");
            MessageUIPanel error = BuildErrorSlip(root);
            ConfirmationUIPanel confirmation = BuildConfirmSlip(root, "ConfirmSlip", "PLEASE CONFIRM", "CANCEL", "CONFIRM", out _);
            MessageUIPanel accountRefusal = BuildSmallSlip(root, "AccountRefusalSlip", "NOT ACCEPTED", PaperPalette.Stamp, "BACK", errorBeep: true);
            MessageUIPanel accountNotice = BuildSmallSlip(root, "AccountNoticeSlip", "ACCOUNT", PaperPalette.Ink, "OK", errorBeep: false);
            // Sibling order is draw order: the mic notice sits under the reports notice.
            MicNoticeUIPanel micNotice = BuildMicSlip(root);
            AnalyticsConsentUIPanel reports = BuildReportsSlip(root);
            ShiftReportUIPanel shiftReport = BuildShiftReportSheet(root);
            BuildFullscreenTab(root, null); // last sibling: above the lobby sheets and slips

            Set(panels, "_micNoticePanel", micNotice);
            Set(panels, "_shiftReportPanel", shiftReport);
            Set(panels, "_rootPanel", menu);
            Set(panels, "_settingsPanel", settings);
            Set(panels, "_settingsHost", settingsHost);
            Set(panels, "_lobbyRoomPanel", room);
            Set(panels, "_lobbyLoadingPanel", loading);
            Set(panels, "_lobbyListPanel", list);
            Set(panels, "_hostPasswordEntryPanel", hostPassword);
            Set(panels, "_clientPasswordEntryPanel", clientPassword);
            Set(panels, "_joinCodeEntryPanel", joinCode);
            Set(panels, "_errorPanel", error);
            Set(panels, "_messagePanel", message);
            Set(panels, "_confirmationPanel", confirmation);
            Set(panels, "_nameEntryPanel", nameEntry);
            Set(panels, "_hairColorPanel", hairColor);
            Set(panels, "_contributorCard", card);
            Set(panels, "_languageCard", languageCard);
            Set(panels, "_wardrobeEntry", wardrobeEntry);
            Set(panels, "_wardrobePanel", wardrobe);
            Set(panels, "_balanceSticker", card.GetComponentInChildren<SovereignSticker>(true));
            Set(panels, "_analyticsConsentPanel", reports);
            Set(panels, "_signInPanel", signInForm);
            Set(panels, "_signUpPanel", signUpForm);
            Set(panels, "_accountRefusalPanel", accountRefusal);
            Set(panels, "_accountNoticePanel", accountNotice);

            var host = canvasGo.AddComponent<MainMenuUIHost>();
            Set(host, "_panels", panels);
            Set(host, "_lobbyRoomUIAdviser", adviser);

            // Every sheet but the first starts closed; the host opens the root on Start.
            foreach (UIPanel p in panels.AllUIPanels) p.gameObject.SetActive(p == menu);

            if (old != null) Object.DestroyImmediate(old);
            if (previous != null) Object.DestroyImmediate(previous);
            RetroUILook.EnsureMaterials();
            ApplyRetroLook(root);

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log("[PaperMenuBuilder] Main menu rebuilt.");
        }
        finally { CloseScene(scene, opened); }
    }

    /// <summary>
    /// Shrink = the larger of the width and height scales, so a sheet is as big as the window allows;
    /// PaperSheetView then shrinks one that would overflow. Match-width made the pause sheet tiny in a
    /// tall narrow browser window (scale 0.41 at 790 px wide); 16:9 looks the same either way.
    /// </summary>
    private static void SetPaperScaling(CanvasScaler scaler)
    {
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Shrink;
    }

    private static void BuildDesk(Transform root)
    {
        var desk = Stretch(Node("Desk", root));
        var bg = desk.gameObject.AddComponent<RawImage>();
        bg.texture = AssetDatabase.LoadAssetAtPath<Texture2D>(DeskPath);
        bg.color = Color.white; // the texture carries the grey
        bg.raycastTarget = false;
        // No DeskLight pool: dithered, its radial gradient read as a dotted circle behind the sheets.
    }

    /// <summary>Corner card, bottom right, on pale blue paper: a Russian heading and two big real buttons.</summary>
    private static LanguageCard BuildLanguageCard(Transform parent)
    {
        Vector2 size = new(380f, 232f);
        var holder = Node("LanguageCard", parent);
        Place(holder, new Vector2(1f, 0f), new Vector2(-64f, 60f), size);
        RectTransform card = PaperPiece(holder, "Card", size, card: true, tilt: 1.2f);
        Stretch(card);
        card.Find("Paper").GetComponent<RawImage>().color = PaperPalette.Tag;
        var c = Stretch(Node("Content", card));
        Column(c, 0f, new RectOffset(26, 26, 26, 20));

        var title = Line(c, "LANGUAGE", 40f, PaperPalette.Ink, TextAlignmentOptions.Center, 56f);
        title.characterSpacing = LetterSpacing + 10f;
        Rule(c, 2f, spaceAround: 6f);
        Tape(card, new Vector2(0.5f, 1f), new Vector2(-30f, 0f), 120f, 3f);

        var row = Node("Buttons", c);
        Layout(row, 100f);
        RowGroup(row, 18f, TextAnchor.MiddleCenter);
        (Button english, Image englishFill, TextMeshProUGUI englishLabel) = BigButton(row, "EN");
        (Button russian, Image russianFill, TextMeshProUGUI russianLabel) = BigButton(row, "RU");

        var ui = holder.gameObject.AddComponent<LanguageCard>();
        Set(ui, "_card", card);
        Set(ui, "_english", english);
        Set(ui, "_englishFill", englishFill);
        Set(ui, "_englishLabel", englishLabel);
        Set(ui, "_russian", russian);
        Set(ui, "_russianFill", russianFill);
        Set(ui, "_russianLabel", russianLabel);
        var fit = holder.gameObject.AddComponent<PaperCornerFit>();
        SetBool(fit, "_rightSide", true);
        return ui;
    }

    /// <summary>Top-right paper tab: four-arrow icon + one word; asks the browser/OS for full screen.</summary>
    private static void BuildFullscreenTab(Transform parent, PauseMenuController pauseMenu)
    {
        Vector2 size = new(370f, 76f); // RU НА ВЕСЬ ЭКРАН
        var holder = Node("FullscreenTab", parent);
        Place(holder, Vector2.one, new Vector2(-64f, -48f), size);
        holder.gameObject.AddComponent<CanvasGroup>();
        RectTransform card = PaperPiece(holder, "Card", size, card: true, tilt: -1.5f);
        Stretch(card);
        card.Find("Paper").GetComponent<RawImage>().color = PaperPalette.Tag;
        var hover = Stretch(Node("Hover", card), 4f, 4f, 4f, 4f).gameObject.AddComponent<Image>();
        hover.color = Clear(PaperPalette.Marker);
        hover.raycastTarget = false;

        var icon = Place(Node("Icon", card), new Vector2(0f, 0.5f), new Vector2(20f, 0f), new Vector2(44f, 44f));
        var iconImg = icon.gameObject.AddComponent<RawImage>();
        iconImg.texture = AssetDatabase.LoadAssetAtPath<Texture2D>(FullscreenIconPath);
        iconImg.color = PaperPalette.Ink;
        iconImg.raycastTarget = false;
        var label = Ink(card, "Label", "FULL SCREEN", 30f, PaperPalette.Ink, TextAlignmentOptions.Left);
        Stretch((RectTransform)label.transform, 80f, 12f, 0f, 0f);
        Tape(card, new Vector2(0.5f, 1f), new Vector2(70f, 8f), 96f, -4f, 30f);
        label.characterSpacing = LetterSpacing;

        var hit = card.Find("Paper").GetComponent<RawImage>();
        hit.raycastTarget = true;
        var button = card.gameObject.AddComponent<Button>();
        button.targetGraphic = hit;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        button.transition = Selectable.Transition.None;
        card.gameObject.AddComponent<PaperButton>().Configure(hover, null, null, new Graphic[] { });
        Press(card, new Vector2(0.95f, 0.9f), holder); // the card's own scale belongs to FullscreenTab

        var tab = holder.gameObject.AddComponent<FullscreenTab>();
        Set(tab, "_button", button);
        Set(tab, "_card", card);
        if (pauseMenu != null) Set(tab, "_pauseMenu", pauseMenu);
        var fit = holder.gameObject.AddComponent<PaperCornerFit>();
        SetBool(fit, "_rightSide", true);
    }

    /// <summary>A solid framed button (not a bracket print): ink frame, filled face, big label. Language names are never translated.</summary>
    private static (Button button, Image fill, TextMeshProUGUI label) BigButton(Transform row, string text)
    {
        var rt = Node(text, row);
        Layout(rt, 100f, 150f);
        var frame = rt.gameObject.AddComponent<Image>();
        frame.color = PaperPalette.Ink;
        var fill = Stretch(Node("Face", rt), 5f, 5f, 5f, 5f).gameObject.AddComponent<Image>();
        fill.color = PaperPalette.Paper;
        fill.raycastTarget = false;
        var hover = Stretch(Node("Hover", rt), 5f, 5f, 5f, 5f).gameObject.AddComponent<Image>();
        hover.color = Clear(PaperPalette.Marker);
        hover.raycastTarget = false;
        var label = Ink(rt, "Label", text, 56f, PaperPalette.Ink, TextAlignmentOptions.Center);
        Stretch((RectTransform)label.transform);
        if (label.TryGetComponent(out LocText loc)) Object.DestroyImmediate(loc);
        label.characterSpacing = LetterSpacing;

        var button = rt.gameObject.AddComponent<Button>();
        button.targetGraphic = frame;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        button.transition = Selectable.Transition.None;
        var feedback = rt.gameObject.AddComponent<PaperButton>();
        feedback.Configure(hover, null, null, new Graphic[] { }); // hover/press darkening + sounds
        Press(rt, new Vector2(0.96f, 0.9f));
        return (button, fill, label);
    }

    /// <summary>
    /// Title double rule (8 thick, 2 gap, 4 thin) on one invisible hit plate, so a click toy moves both lines together.
    /// The plate is a stretched child of the layout slot: layout never fights the shake.
    /// </summary>
    private static Image DoubleRule(Transform column)
    {
        var slot = Node("DoubleRule", column);
        Layout(slot, 16f);
        var plate = Node("Lines", slot);
        plate.anchorMin = Vector2.zero;
        plate.anchorMax = Vector2.one;
        plate.sizeDelta = Vector2.zero;
        var hit = plate.gameObject.AddComponent<Image>();
        hit.color = Color.clear;
        hit.raycastPadding = new Vector4(0f, -6f, 0f, -6f); // thin lines are hard targets
        foreach ((string name, float top, float thickness) in new[] { ("Thick", 1f, 8f), ("Thin", 11f, 4f) })
        {
            var line = Node(name, plate);
            line.anchorMin = new Vector2(0f, 1f);
            line.anchorMax = new Vector2(1f, 1f);
            line.pivot = new Vector2(0.5f, 1f);
            line.anchoredPosition = new Vector2(0f, -top);
            line.sizeDelta = new Vector2(0f, thickness);
            var img = line.gameObject.AddComponent<Image>();
            img.color = PaperPalette.Ink;
            img.raycastTarget = false;
            // Retro edge snap rounds each corner on its own: on a swaying sheet the thin line's two ends snap to
            // different rows, so for a frame it halves or drops out (flicker). Plain UI raster keeps it steady;
            // sizes are the old 6/2 plus the cell the snap used to add, so the look matches the retro lines.
            img.material = CrispMaterial;
        }
        return hit;
    }

    private static MainMenuUIPanel BuildRootSheet(Transform parent)
    {
        // Title, then three untitled groups of lines split by faded rules. No form header, no footnotes.
        // Compact (2026-12-02): the old A4 left a third of the sheet blank under the last line.
        var (root, c, _) = Sheet(parent, "MainSheet", MainSheetSize, padding: new RectOffset(60, 60, 40, 30));
        Gap(c, 34f);
        var title = Line(c, "IRON MAW", 100f, PaperPalette.Ink, TextAlignmentOptions.Center, 112f, name: "Title");
        title.characterSpacing = 18f;
        // Byline in faded ink, tracked wide like a letterhead; MainMenuUIPanel fills it from Application.companyName.
        var byline = Line(c, "A GAME BY {0}", Tiny, PaperPalette.FadedInk, TextAlignmentOptions.Center, 30f, name: "Byline");
        byline.characterSpacing = LetterSpacing + 10f;
        if (byline.TryGetComponent(out LocText bylineLoc)) UnityEngine.Object.DestroyImmediate(bylineLoc); // code-driven text
        // Form-header double rule under the title: thick over thin.
        Image doubleRule = DoubleRule(c);
        // Red rubber-stamp build tag hanging off the rule, a little crooked; text filled at runtime by MainMenuUIPanel.
        var build = Line(c, "BUILD", 18f, PaperPalette.Stamp, TextAlignmentOptions.Right, 30f, name: "Build");
        build.characterSpacing = LetterSpacing + 6f;
        build.rectTransform.localEulerAngles = new Vector3(0f, 0f, -3f);
        // Click toys: a short damped jitter.
        title.raycastTarget = true;
        title.gameObject.AddComponent<PaperShakeOnClick>();
        build.raycastTarget = true;
        build.gameObject.AddComponent<PaperShakeOnClick>();
        byline.raycastTarget = true;
        byline.gameObject.AddComponent<PaperShakeOnClick>();
        doubleRule.gameObject.AddComponent<PaperShakeOnClick>();
        Gap(c, 44f);
        Button quick = PrimaryLine(c, "QUICK RUN (AUTO)");
        // Playtesters could not guess the line without it.
        Gap(c, 8f);
        var quickHint = Line(c, "JOINS AN OPEN CREW, OR STARTS A RUN ALONE.", Tiny, PaperPalette.FadedInk,
            height: 62f, wrap: true, name: "QuickRunHint");
        quickHint.margin = new Vector4(14f, 0f, 0f, 0f);
        // Joining a friend's crew is the newcomer's other first move: its own block, in an ink frame, right under QUICK RUN.
        Gap(c, 6f);
        Button find = FramedLine(c, "FIND CREW TO JOIN");
        GroupBreak(c);
        Button newCrew = MenuLine(c, "OPEN NEW CREW");
        Button passwordCrew = MenuLine(c, "OPEN CREW WITH PASSWORD");
        GroupBreak(c);
        Button settings = MenuLine(c, "SETTINGS");
        Button quit = MenuLine(c, "LEAVE THE GAME");
        quit.gameObject.AddComponent<HideInBrowser>();
        Gap(c, 8f, 1f);

        var panel = root.gameObject.AddComponent<MainMenuUIPanel>();
        Set(panel, "_quickDispatchButton", quick);
        Set(panel, "_newCrewButton", newCrew);
        Set(panel, "_newPasswordCrewButton", passwordCrew);
        Set(panel, "_findCrewButton", find);
        Set(panel, "_settingsButton", settings);
        Set(panel, "_quitButton", quit);
        Set(panel, "_buildLabel", build);
        Set(panel, "_bylineLabel", byline);
        return panel;
    }


    private static readonly Vector2 MainSheetSize = new(720f, 856f);

    /// <summary>A menu line in a heavy ink frame: second in rank after the orange primary, above plain lines.</summary>
    private static Button FramedLine(Transform column, string label)
    {
        Button button = MenuLine(column, label, 30f, 62f);
        var rt = (RectTransform)button.transform;
        var face = Stretch(Node("Face", rt), 3f, 3f, 3f, 3f).gameObject.AddComponent<Image>();
        face.color = PaperPalette.BrightPaper;
        face.raycastTarget = false;
        face.transform.SetAsFirstSibling();
        var frame = Stretch(Node("Frame", rt)).gameObject.AddComponent<Image>();
        frame.color = PaperPalette.Ink;
        frame.raycastTarget = false;
        frame.transform.SetAsFirstSibling();
        // The pen stroke stays inside the frame.
        Stretch((RectTransform)rt.Find("Marker"), 5f, 5f, 7f, 5f);
        return button;
    }

    /// <summary>Untitled split between groups of menu lines: a perforation, as if the groups could be torn apart.</summary>
    private static void GroupBreak(Transform column)
    {
        Gap(column, 12f);
        Perforation(column, 6f);
        Gap(column, 6f);
    }

    /// <summary>
    /// Section heading: smaller, faded and spaced out, with a rule under it, so the eye reads it as a label
    /// over the lines below and never as one more clickable line.
    /// </summary>
    private static void SectionTitle(Transform column, string text, float gapAbove, bool browserlessOnly = false)
    {
        int firstChild = column.childCount;
        if (gapAbove > 0f) Gap(column, gapAbove);
        InkBand(column, text);
        Gap(column, 6f);

        // A section with only desktop rows must not leave an empty title in the browser.
        if (!browserlessOnly) return;
        for (int i = firstChild; i < column.childCount; i++)
            column.GetChild(i).gameObject.AddComponent<HideInBrowser>();
    }

    private static ContributorCardUI BuildContributorCard(Transform parent)
    {
        // Behind the card, over the first sheet: dims the desk while the card is raised; a click on it lays the card back.
        var dim = Stretch(Node("CardDim", parent));
        var dimImage = dim.gameObject.AddComponent<Image>();
        dimImage.color = PaperPalette.Dim;
        var dimGroup = dim.gameObject.AddComponent<CanvasGroup>();
        dimGroup.alpha = 0f;
        dimGroup.blocksRaycasts = false;
        var dimButton = dim.gameObject.AddComponent<Button>();
        dimButton.transition = Selectable.Transition.None;
        dimButton.navigation = new Navigation { mode = Navigation.Mode.None };

        var holder = Node("ContributorCard", parent);
        Place(holder, Vector2.zero, new Vector2(64f, 60f), CardSize);
        // A manila personnel file (2026-12-02): kraft stock, a folder tab with the title, an ID photo, a MAX stamp, a ledger.
        RectTransform card = PaperPiece(holder, "Card", CardSize, card: true, tilt: -1.4f);
        Stretch(card);
        card.Find("Paper").GetComponent<RawImage>().color = PaperPalette.Kraft;
        BuildFolderTab(card, "WORKER PROFILE");
        var c = Stretch(Node("Content", card));
        Column(c, 0f, new RectOffset(26, 24, 22, 18));

        // ── Identity: photo left (click = hair color), name + MAX (longest distance) stamp right ──
        // 256 = 192 photo + caption, plus the Sovereign balance sticker's band under them.
        var top = Node("Identity", c);
        Layout(top, 256f);
        RowGroup(top, 18f, TextAnchor.UpperLeft);
        var (hairSwatch, hairFill, coatFill, respiratorFill, buttonsFill, hairButton) = BuildIdPhoto(top);

        var side = Node("Side", top);
        Layout(side, 256f, flexW: 1f);
        Column(side, 0f, new RectOffset(0, 0, 4, 0));
        var nameSlot = Node("Name", side);
        Layout(nameSlot, 44f);
        var nameText = Ink(nameSlot, "NameText", "NAME", 28f, PaperPalette.Ink);
        Stretch((RectTransform)nameText.transform);
        nameText.overflowMode = TextOverflowModes.Ellipsis;
        var nameInput = InkInput(nameSlot, "YOUR NAME", 26f);
        nameInput.gameObject.SetActive(false);
        Button change = Bracket(ButtonRow(side, TextAnchor.MiddleLeft), "CHANGE", Tiny);
        var record = BuildRecordStamp(side);
        Gap(side, 64f); // the sticker band: the stamp stays level with the photo
        SovereignSticker sticker = BuildBalanceSticker(top);

        var note = Line(c, "", Tiny, PaperPalette.Stamp, wrap: true, height: 40f, name: "NameNote");

        // ── Work statistics: reversed band, then two ledger blocks, each led by its headline number in red ──
        SectionBand(c, "WORK STATISTICS");
        var average = LedgerRow(c, "AVERAGE", "0.0 KM PER SHIFT", "AverageRow", false, 26f, PaperPalette.Stamp);
        int row = 0;
        var total = LedgerRow(c, "TOTAL DISTANCE", "0.0 KM", "TotalDistanceRow", row++ % 2 == 0);
        var runs = LedgerRow(c, "SHIFTS WORKED", "0 SHIFTS", "ShiftsRow", row++ % 2 == 0);
        var days = LedgerRow(c, "DAYS WORKED", "0 DAYS", "DaysRow", row++ % 2 == 0);
        var longest = LedgerRow(c, "LONGEST SHIFT", "1 DAY", "LongestShiftRow", row++ % 2 == 0);
        var best = LedgerRow(c, "LONGEST DISTANCE", "0.0 KM", "FurthestShiftRow", row % 2 == 0);

        Gap(c, 14f);
        var efficiency = LedgerRow(c, "PRODUCTIVITY", "$0 PER DAY", "ProductivityRow", false, 26f, PaperPalette.Stamp);
        var money = LedgerRow(c, "TOTAL PAID", "$0", "MoneyRow", true);
        var bestShiftMoney = LedgerRow(c, "MAX PER SHIFT", "$0", "BestShiftMoneyRow", false);

        Gap(c, 0f, 1f);
        Perforation(c, 6f);

        // Where the record is kept: the first thing a player must understand about the account lines.
        var storage = Line(c, "LOCAL RECORD: THIS BROWSER ONLY", Small, PaperPalette.Stamp, height: 64f, wrap: true, name: "Storage");
        var accountRow = ButtonRow(c, TextAnchor.MiddleLeft);
        Button signIn = Bracket(accountRow, "SIGN IN", Tiny);
        Button signUp = Bracket(accountRow, "NEW ACCOUNT", Tiny);
        // Own line: three brackets at print size are wider than the card.
        Button signOut = Bracket(ButtonRow(c, TextAnchor.MiddleLeft), "SIGN OUT", Tiny);

        holder.gameObject.AddComponent<PaperCornerFit>();
        var inspector = holder.gameObject.AddComponent<PaperCardInspector>();
        Set(inspector, "_card", card);
        Set(inspector, "_dim", dimGroup);
        Set(inspector, "_dimButton", dimButton);
        SetFloat(inspector, "_raisedMargin", 60f); // room for the folder tab above the raised card
        var inspectorSo = new SerializedObject(inspector);
        var controls = inspectorSo.FindProperty("_controls");
        Transform[] controlList = { change.transform, nameInput.transform, hairSwatch, signIn.transform, signUp.transform, signOut.transform, sticker.transform };
        controls.arraySize = controlList.Length;
        for (int i = 0; i < controlList.Length; i++)
            controls.GetArrayElementAtIndex(i).objectReferenceValue = controlList[i];
        inspectorSo.ApplyModifiedPropertiesWithoutUndo();

        var ui = holder.gameObject.AddComponent<ContributorCardUI>();
        Set(ui, "_nameText", nameText);
        Set(ui, "_changeButton", change);
        Set(ui, "_changeLabel", change.GetComponentInChildren<TMP_Text>());
        Set(ui, "_nameInput", nameInput);
        Set(ui, "_noteText", note);
        Set(ui, "_recordText", record);
        Set(ui, "_hairButton", hairButton);
        Set(ui, "_hairFill", hairFill);
        Set(ui, "_coatFill", coatFill);
        Set(ui, "_respiratorFill", respiratorFill);
        Set(ui, "_buttonsFill", buttonsFill);
        Set(ui, "_outfits", AssetDatabase.LoadAssetAtPath<OutfitCatalogSO>(OutfitCatalogPath));
        var cardSo = new SerializedObject(ui);
        cardSo.FindProperty("_coatShade").intValue = PortraitCoatShade;
        cardSo.FindProperty("_respiratorShade").intValue = PortraitRespiratorShade;
        cardSo.ApplyModifiedPropertiesWithoutUndo();
        Set(ui, "_averageText", average);
        Set(ui, "_totalText", total);
        Set(ui, "_runsText", runs);
        Set(ui, "_daysText", days);
        Set(ui, "_bestText", best);
        Set(ui, "_efficiencyText", efficiency);
        Set(ui, "_moneyText", money);
        Set(ui, "_bestShiftMoneyText", bestShiftMoney);
        Set(ui, "_longestText", longest);
        Set(ui, "_storageText", storage);
        Set(ui, "_signInButton", signIn);
        Set(ui, "_signUpButton", signUp);
        Set(ui, "_signOutButton", signOut);
        return ui;
    }

    /// <summary>The folder tab sticking up from the profile's top edge, carrying its title.</summary>
    private static void BuildFolderTab(RectTransform card, string title)
    {
        var tab = Node("FolderTab", card);
        tab.anchorMin = tab.anchorMax = new Vector2(0f, 1f);
        tab.pivot = new Vector2(0f, 0f);
        tab.anchoredPosition = new Vector2(20f, -6f); // sinks 6 px into the card: one piece of stock
        tab.sizeDelta = new Vector2(350f, 50f);
        tab.SetSiblingIndex(card.Find("Paper").GetSiblingIndex()); // behind the card face, over its shadow
        var raw = tab.gameObject.AddComponent<RawImage>();
        raw.texture = Grain;
        raw.color = PaperPalette.Kraft;
        raw.uvRect = new UnityEngine.Rect(0f, 0f, 350f / 512f, 50f / 512f);
        raw.raycastTarget = false;
        var label = Ink(tab, "Label", title, 22f, PaperPalette.Ink, TextAlignmentOptions.Center);
        Stretch((RectTransform)label.transform, 8f, 8f, 4f, 6f);
        label.characterSpacing = LetterSpacing + 8f;
    }

    /// <summary>
    /// Clipped-on ID photo: faceless bust whose hair layer wears the player's hair color. A click opens the hair slip,
    /// so the color is shown as part of the person, not as a loose swatch.
    /// </summary>
    private const string OutfitCatalogPath = "Assets/_AlexAvgurenok/Settings/Player/Outfits/OutfitCatalog.asset";

    // Same lift as ContributorCardUI.Lift: the mask's main shade prints the color.
    private static Color Lifted(Color32 c, byte shade) =>
        new(Mathf.Min(1f, c.r / (float)shade), Mathf.Min(1f, c.g / (float)shade), Mathf.Min(1f, c.b / (float)shade), 1f);

    private static (RectTransform swatch, Graphic hair, Graphic coat, Graphic respirator, Graphic buttons, Button button) BuildIdPhoto(Transform parent)
    {
        var col = Node("Photo", parent);
        Layout(col, 192f, 160f, flexW: 0f); // flexW 0: the row handed spare width to it and the 160 px photo came out 232 wide
        Column(col, 2f);
        var frame = Node("HairSwatch", col);
        Layout(frame, 160f);
        var frameImg = frame.gameObject.AddComponent<Image>();
        frameImg.color = new Color32(232, 228, 216, 255); // photo paper border
        var back = Stretch(Node("Backdrop", frame), 8f, 8f, 8f, 8f).gameObject.AddComponent<Image>();
        back.color = new Color32(58, 80, 104, 255); // the photo booth's blue-grey sheet
        back.raycastTarget = false;
        back.material = CrispMaterial;
        RawImage Layer(string name, string path, Color color)
        {
            var img = Stretch(Node(name, frame), 8f, 8f, 8f, 8f).gameObject.AddComponent<RawImage>();
            img.texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            img.material = CrispMaterial; // finished pixel art: no retro resampling
            img.color = color;
            img.raycastTarget = false;
            return img;
        }
        Layer("Body", PortraitPath, Color.white);
        // Tinted at runtime by the worn uniform (ContributorCardUI); built with the starting colors, pre-lifted.
        RawImage coat = Layer("Coat", PortraitCoatPath, Lifted(new Color32(56, 90, 134, 255), PortraitCoatShade));
        RawImage buttons = Layer("Buttons", PortraitButtonsPath, new Color32(222, 140, 40, 255));
        RawImage respirator = Layer("Respirator", PortraitRespiratorPath, Lifted(new Color32(74, 82, 92, 255), PortraitRespiratorShade));
        RawImage hair = Layer("Hair", PortraitHairPath, Color.gray);
        Tape(frame, new Vector2(0f, 1f), new Vector2(4f, -2f), 70f, 40f, 24f);

        var button = frame.gameObject.AddComponent<Button>();
        button.targetGraphic = frameImg;
        button.transition = Selectable.Transition.None;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        SetBool(frame.gameObject.AddComponent<PaperShakeOnClick>(), "_shakeOnHover", true);
        Press(frame, new Vector2(0.94f, 0.94f));

        Line(col, "HAIR COLOR", Tiny, PaperPalette.FadedInk, TextAlignmentOptions.Center, 28f, name: "HairCaption");
        return (frame, hair, coat, respirator, buttons, button);
    }

    /// <summary>The public number (MAX = longest distance of one run) as a crooked green rubber stamp: small word on top, big km under it.</summary>
    private static TextMeshProUGUI BuildRecordStamp(Transform side)
    {
        var holder = Node("RecordStamp", side);
        Layout(holder, 0f, flexH: 1f);
        var stamp = Place(Node("Stamp", holder), new Vector2(0f, 0.5f), new Vector2(6f, 0f), new Vector2(220f, 100f));
        stamp.localEulerAngles = new Vector3(0f, 0f, 5f);
        Color green = PaperPalette.GreenInk;
        var frame = Stretch(Node("Frame", stamp)).gameObject.AddComponent<RawImage>();
        frame.texture = AssetDatabase.LoadAssetAtPath<Texture2D>(StampFramePath);
        frame.color = green;
        frame.raycastTarget = false;
        var word = Ink(stamp, "Label", "MAX", Tiny, green, TextAlignmentOptions.Center);
        Stretch((RectTransform)word.transform, 12f, 12f, 9f, 63f);
        word.characterSpacing = LetterSpacing + 8f;
        var value = Ink(stamp, "Value", "0.0 KM", 36f, green, TextAlignmentOptions.Center);
        Stretch((RectTransform)value.transform, 12f, 12f, 40f, 4f);
        value.alignment = TextAlignmentOptions.Midline;
        if (value.TryGetComponent(out LocText loc)) Object.DestroyImmediate(loc); // a number, filled at runtime
        return value;
    }

    /// <summary>Form-header double rule (thick over thin) under a sheet title: same header grammar as the main sheet.</summary>
    private static void TitleRule(Transform column)
    {
        Rule(column, 4f, spaceAround: 2f);
        Rule(column, 2f, spaceAround: 1f);
        Gap(column, 12f);
    }

    /// <summary>Reversed ink band heading a block, with a little air under it.</summary>
    private static void SectionBand(Transform column, string text)
    {
        InkBand(column, text);
        Gap(column, 4f);
    }

    /// <summary>A label/value ledger line indented off the edges; every other line sits on a faint band to guide the eye across.</summary>
    private static TextMeshProUGUI LedgerRow(Transform column, string label, string value, string name, bool banded,
        float size = Small, Color? color = null)
    {
        var (l, r) = Spread(column, label, value, size, color ?? PaperPalette.Ink, name);
        Stretch(l.rectTransform, 8f, 8f, 0f, 0f);
        Stretch(r.rectTransform, 8f, 8f, 0f, 0f);
        l.alignment = TextAlignmentOptions.MidlineLeft;
        r.alignment = TextAlignmentOptions.MidlineRight;
        if (banded)
        {
            var band = l.transform.parent.gameObject.AddComponent<Image>();
            band.color = PaperPalette.LedgerBand;
            band.raycastTarget = false;
        }
        return r;
    }

    // Mirrors the row prefab's line: pointer gutter, name, then the fixed columns.
    private static void BuildLobbyListHeader(Transform parent)
    {
        var header = Node("Header", parent);
        Layout(header, 30f);
        var line = Stretch(Node("Line", header), 34f, 8f);
        RowGroup(line, 12f);
        void Column(string name, string text, float width, TextAlignmentOptions align)
        {
            var label = Ink(line, name, text, Tiny, PaperPalette.FadedInk, align);
            if (width > 0f) Layout(label, 30f, width);
            else Layout(label, 30f, flexW: 1f);
        }
        Column("Crew", "CREW", 0f, TextAlignmentOptions.Left);
        Column("Seats", "SEATS", LobbyPlayersWidth, TextAlignmentOptions.Right);
        Column("Access", "ACCESS", LobbyKindWidth, TextAlignmentOptions.Right);
        Column("Link", "LINK", LobbyLinkWidth, TextAlignmentOptions.Right);
        Column("Join", "", LobbyJoinWidth, TextAlignmentOptions.Right);
    }

    private static LobbyListUIPanel BuildLobbyList(Transform parent)
    {
        // Wider than A4: five crew columns plus a full-length crew name at print size.
        var (root, c, _) = Sheet(parent, "FindCrewSheet", new Vector2(860f, 960f));
        Line(c, "FIND A CREW", Heading, PaperPalette.Ink, height: 56f, name: "Title");
        TitleRule(c);

        var countRow = Node("CountRow", c);
        Layout(countRow, 52f);
        RowGroup(countRow, 12f);
        var countLabel = Ink(countRow, "Label", "CREWS FOUND:", 24f, PaperPalette.Ink);
        Layout(countLabel, 52f, CharWidth(24f) * 13f);
        var count = Ink(countRow, "Count", "0", 24f, PaperPalette.Ink);
        Layout(count, 52f, flexW: 1f);
        Button refresh = Bracket(countRow, "REFRESH", Small);

        Rule(c, 1f, faded: true, spaceAround: 4f);
        BuildLobbyListHeader(c);
        var (_, content) = ScrollList(c, 400f, flexibleHeight: 1f);
        Rule(c, 1f, faded: true, spaceAround: 6f);
        Button byCode = MenuLine(c, "JOIN WITH A CODE");
        Button back = MenuLine(c, "BACK");

        var panel = root.gameObject.AddComponent<LobbyListUIPanel>();
        Set(panel, "_container", content);
        Set(panel, "_itemPrefab", AssetDatabase.LoadAssetAtPath<GameObject>(LobbyItemPath).GetComponent<LobbyListItemUI>());
        Set(panel, "_joinByCodeButton", byCode);
        Set(panel, "_refreshButton", refresh);
        Set(panel, "_cancelButton", back);
        Set(panel, "_lobbyCounterText", count);
        return panel;
    }

    // Same width in every state; the ready check is an image over the brackets (VGA8's ✓ glyph scaled up looked smooth).
    private const string ReadyText = "[ ] READY";
    private const string ReadyPendingText = "[.] READY";

    private static LobbyRoomUIPanel BuildLobbyRoom(Transform parent, LobbyRoomUIAdviser adviser)
    {
        var (root, c, _) = Sheet(parent, "CrewFormSheet", new Vector2(1420f, 960f), padding: new RectOffset(56, 56, 50, 40));
        Gap(c, 23f);

        var columns = Node("Columns", c);
        Layout(columns, 0f, flexH: 1f);
        var h = RowGroup(columns, 44f, TextAnchor.UpperLeft);
        h.childForceExpandHeight = true;

        // Left: the crew.
        var left = Node("Crew", columns);
        Layout(left, -1, 780f, flexW: 0f); // LEAVE / READY / START THE RUN at print size
        Column(left, 0f);
        Line(left, "CREW FORM", Heading, PaperPalette.Ink, height: 56f);
        TitleRule(left);
        var nameSlot = FormRow(left, "CREW", 300f, out _, 40f);
        var crewName = Ink(nameSlot, "Name", "—", 24f, PaperPalette.Ink, TextAlignmentOptions.Right);
        Stretch((RectTransform)crewName.transform);
        var codeSlot = FormRow(left, "CODE (CLICK TO SHOW)", 300f, out _, 40f);
        var code = Ink(codeSlot, "Code", "", 24f, PaperPalette.Ink, TextAlignmentOptions.Right);
        Stretch((RectTransform)code.transform);
        code.raycastTarget = true;
        code.gameObject.AddComponent<LobbyCodeObscureToggle>();
        var countSlot = FormRow(left, "CONTRIBUTORS", 300f, out _, 40f);
        var count = Ink(countSlot, "Count", "0 / 4", 24f, PaperPalette.Ink, TextAlignmentOptions.Right);
        Stretch((RectTransform)count.transform);

        Rule(left, 1f, faded: true, spaceAround: 8f);
        var rosterHeader = Spread(left, "      NAME", "MAX", Tiny, PaperPalette.FadedInk);
        rosterHeader.right.color = PaperPalette.GreenInk;
        var roster = Node("Roster", left);
        Layout(roster, 4f * 50f + 6f);
        Column(roster, 2f);
        Rule(left, 1f, faded: true, spaceAround: 8f);

        var micSlot = FormRow(left, "MICROPHONE (V)", 260f, out _, 44f);
        Toggle mute = Checkbox(micSlot, "MUTED");
        var voiceSlot = FormRow(left, "VOICE VOLUME, EVERYONE", 260f, out _, 44f);
        Slider voice = InkSlider(voiceSlot);
        voice.minValue = 0f;
        voice.maxValue = 1f;
        var voiceUi = voiceSlot.parent.gameObject.AddComponent<VoiceChatVolumeSliderUI>();
        Set(voiceUi, "_volumeSlider", voice);

        Gap(left, 0f, 1f);
        Rule(left, 1f, faded: true, spaceAround: 8f);
        var buttons = ButtonRow(left, TextAnchor.MiddleLeft);
        const float LobbyButtonSize = 24f; // three brackets in the 780 column with letter spacing
        Button leave = Bracket(buttons, "LEAVE", LobbyButtonSize);
        Button ready = Bracket(buttons, "[ ] READY", LobbyButtonSize);
        var readyLabel = ready.GetComponentInChildren<TMP_Text>();
        readyLabel.text = ReadyText;
        Button start = MarkPrimary(Bracket(buttons, "START THE RUN", LobbyButtonSize));
        // Corner in the space of "[ ]" (2nd of 9 centered chars), the long stroke leaves the brackets up and right.
        float charW = CharWidth(LobbyButtonSize);
        float markSide = Mathf.Round(LobbyButtonSize * 1.6f);
        var markRt = Place(Node("ReadyCheck", readyLabel.transform), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(markSide, markSide));
        markRt.pivot = Vector2.zero;
        markRt.anchoredPosition = new Vector2(-4.13f * charW, -LobbyButtonSize * 0.4f); // tuned by eye
        var readyMark = markRt.gameObject.AddComponent<RawImage>();
        readyMark.texture = AssetDatabase.LoadAssetAtPath<Texture2D>(CheckMarkPath);
        readyMark.color = PaperPalette.Ink;
        readyMark.raycastTarget = false;
        readyMark.enabled = false;

        // Right: notes between contributors.
        var right = Node("Notes", columns);
        Layout(right, -1, -1, flexW: 1f);
        Column(right, 0f);
        Line(right, "NOTES", 28f, PaperPalette.Ink, height: 56f);
        Line(right, "MESSAGES TO THE CREW.", Tiny, PaperPalette.FadedInk);
        Rule(right, 1f, faded: true, spaceAround: 8f);
        var (scroll, messages) = ScrollList(right, 300f, 4f, flexibleHeight: 1f, padding: new RectOffset(18, 8, 4, 4));
        Rule(right, 1f, faded: true, spaceAround: 8f);
        var inputRow = Node("InputRow", right);
        Layout(inputRow, 48f);
        RowGroup(inputRow, 12f);
        var inputSlot = Node("Field", inputRow);
        Layout(inputSlot, 44f, flexW: 1f);
        TMP_InputField chatInput = InkInput(inputSlot, "TYPE A MESSAGE", Small);
        Button send = Bracket(inputRow, "SEND", Small);

        var chat = right.gameObject.AddComponent<ChatUI>();
        Set(chat, "_scrollRect", scroll);
        Set(chat, "_messagesContainer", messages);
        Set(chat, "_messagePrefab", AssetDatabase.LoadAssetAtPath<GameObject>(MessagePath));
        Set(chat, "_inputField", chatInput);
        Set(chat, "_sendButton", send);

        var panel = root.gameObject.AddComponent<LobbyRoomUIPanel>();
        var so = new SerializedObject(panel);
        so.FindProperty("_lazyController").FindPropertyRelative("underlyingValue").objectReferenceValue = adviser;
        so.FindProperty("_lobbyNameText").objectReferenceValue = crewName;
        so.FindProperty("_lobbyCodeText").objectReferenceValue = code;
        so.FindProperty("_playersCountText").objectReferenceValue = count;
        so.FindProperty("_playerListContainer").objectReferenceValue = roster;
        so.FindProperty("_playerRowPrefab").objectReferenceValue = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerRowPath).GetComponent<PlayerRowUI>();
        so.FindProperty("_readyButton").objectReferenceValue = ready;
        so.FindProperty("_startButton").objectReferenceValue = start;
        so.FindProperty("_leaveButton").objectReferenceValue = leave;
        so.FindProperty("_readyButtonText").objectReferenceValue = ready.GetComponentInChildren<TMP_Text>();
        so.FindProperty("_readyTextOnButton").stringValue = ReadyText;
        so.FindProperty("_unreadyTextOnButton").stringValue = ReadyText;
        so.FindProperty("_readyMark").objectReferenceValue = readyMark;
        so.FindProperty("_pendingTextOnButton").stringValue = ReadyPendingText;
        so.FindProperty("_micMuteToggle").objectReferenceValue = mute;
        so.ApplyModifiedPropertiesWithoutUndo();
        return panel;
    }

    // ─── Settings (both scenes) ───────────────────────────────────────────────

    /// <summary>The settings form (both menus). dim: the pause menu lays it over the game, the main menu over the desk.</summary>
    public static SettingsUIPanel BuildSettings(Transform parent, string name, out SettingsHost host, bool dim, bool statsReset = false)
    {
        // The main menu copy is taller by the RESET PROGRESS / DELETE ACCOUNT line.
        var size = new Vector2(780f, statsReset ? 1030f : 940f);
        var (root, c, _) = Sheet(parent, name, size, dim: dim, padding: new RectOffset(56, 56, 46, 36));
        Gap(c, 23f);
        Line(c, "SETTINGS", Heading, PaperPalette.Ink, height: 54f, name: "Title");
        TitleRule(c);

        // The browser owns the window and frame pacing: those lines are dropped in the web player.
        static void BrowserlessOnly(Component rowPart) => rowPart.gameObject.AddComponent<HideInBrowser>();

        // Every SCREEN row is desktop-only, so the title goes with them in the browser.
        SectionTitle(c, "SCREEN", 0f, browserlessOnly: true);
        RectTransform modeSlot = FormRow(c, "WINDOW MODE", 300f, out _);
        InkDropdown(modeSlot).gameObject.AddComponent<WindowedModeDropdown>();
        BrowserlessOnly(modeSlot.parent);
        RectTransform resolutionSlot = FormRow(c, "SCREEN RESOLUTION", 300f, out _);
        var resolutionUi = InkDropdown(resolutionSlot).gameObject.AddComponent<ResolutionDropdown>();
        BrowserlessOnly(resolutionSlot.parent);
        var resolutionHint = Hint(c, "");
        resolutionHint.name = "ResolutionHint";
        BrowserlessOnly(resolutionHint);
        Set(resolutionUi, "_lockedHint", resolutionHint);
        RectTransform vsyncSlot = FormRow(c, "VSYNC", 300f, out _);
        Checkbox(vsyncSlot).gameObject.AddComponent<VsyncToggle>();
        BrowserlessOnly(vsyncSlot.parent);
        RectTransform fpsLimitSlot = FormRow(c, "FRAME RATE LIMIT", 300f, out _);
        InkSlider(fpsLimitSlot).gameObject.AddComponent<MaxFPSSlider>();
        BrowserlessOnly(fpsLimitSlot.parent);
        var fpsSlot = FormRow(c, "LIMIT NOW", 300f, out _, 34f, Small);
        BrowserlessOnly(fpsSlot.parent);
        var fpsText = Ink(fpsSlot, "Indicator", "60", Small, PaperPalette.Ink, TextAlignmentOptions.Right);
        Stretch((RectTransform)fpsText.transform);
        fpsText.gameObject.AddComponent<MaxFPSIndicator>();

        SectionTitle(c, "CONTROLS", 12f);
        InkSlider(FormRow(c, "MOUSE SENSITIVITY", 300f, out _)).gameObject.AddComponent<MouseSensitivitySlider>();

        SectionTitle(c, "SOUND", 12f);
        InkSlider(FormRow(c, "MASTER VOLUME", 300f, out _)).gameObject.AddComponent<MasterVolumeSlider>();
        InkSlider(FormRow(c, "MUSIC VOLUME", 300f, out _)).gameObject.AddComponent<MusicVolumeSlider>();

        SectionTitle(c, "RECORDS", 12f);
        Checkbox(FormRow(c, "SEND REPORTS", 300f, out _)).gameObject.AddComponent<AnalyticsToggle>();
        Line(c, "FAULT REPORTS (SENTRY) AND PLAY STATISTICS (GAMEANALYTICS). OFF STOPS BOTH.", Tiny, PaperPalette.FadedInk,
            TextAlignmentOptions.Right, 56f, wrap: true, name: "ReportsHint");
        // Main menu only: wipe the progress (statistics, Sovereigns, bought items; sign-in, name and hair stay) and
        // delete the account everywhere. One row: the desktop sheet has no height to spare (web hides the display rows).
        Button resetProgress = null, deleteAccount = null;
        if (statsReset)
        {
            var resetRow = ButtonRow(c, TextAnchor.MiddleLeft);
            resetProgress = Bracket(resetRow, "RESET PROGRESS", Small, PaperPalette.Stamp);
            deleteAccount = Bracket(resetRow, "DELETE ACCOUNT", Small, PaperPalette.Stamp);
        }

        Gap(c, 0f, 1f);
        var row = ButtonRow(c);
        Button cancel = Bracket(row, "CANCEL");
        Button apply = MarkPrimary(Bracket(row, "APPLY"));

        host = root.gameObject.AddComponent<SettingsHost>();
        var panel = root.gameObject.AddComponent<SettingsUIPanel>();
        Set(panel, "_cancelButton", cancel);
        Set(panel, "_applyAndExitButton", apply);
        if (resetProgress != null) Set(panel, "_resetProgressButton", resetProgress);
        if (deleteAccount != null) Set(panel, "_deleteAccountButton", deleteAccount);
        return panel;
    }

    // ─── Slips ────────────────────────────────────────────────────────────────

    private static PasswordEntryUIPanel BuildPasswordSlip(Transform parent, string name, string title, string hint, string field, string confirmLabel)
    {
        var (root, c, _) = Sheet(parent, name, new Vector2(760f, 420f), dim: true);
        Line(c, title, 30f, PaperPalette.Ink, height: 46f);
        Rule(c, 2f, spaceAround: 6f);
        Line(c, hint, Small, PaperPalette.FadedInk, wrap: true, height: 84f);
        var slot = FormRow(c, field, 420f, out _, 56f, 26f);
        TMP_InputField input = InkInput(slot, "TYPE HERE");
        Gap(c, 0f, 1f);
        var row = ButtonRow(c);
        Button cancel = Bracket(row, "CANCEL");
        Button confirm = MarkPrimary(Bracket(row, confirmLabel));

        var panel = root.gameObject.AddComponent<PasswordEntryUIPanel>();
        Set(panel, "_confirmButton", confirm);
        Set(panel, "_cancelButton", cancel);
        Set(panel, "_passwordInputField", input);
        return panel;
    }

    // No cancel line: the host keeps this slip up until a valid name is saved.
    private static NameEntryUIPanel BuildNameSlip(Transform parent)
    {
        var (root, c, _) = Sheet(parent, "NameSlip", new Vector2(760f, 460f), dim: true);
        Line(c, "YOUR NAME", 30f, PaperPalette.Ink, height: 46f, name: "Title");
        Line(c, "EVERY CONTRIBUTOR IS KEPT ON FILE BY NAME. YOUR CREW SEES IT. YOU CAN CHANGE IT LATER ON YOUR CARD.",
            Small, PaperPalette.FadedInk, wrap: true, height: 84f, name: "Hint");
        Gap(c, 14f);
        var slot = FormRow(c, "NAME", 460f, out _, 56f, 26f);
        TMP_InputField input = InkInput(slot, "TYPE YOUR NAME");
        var note = Line(c, "", Tiny, PaperPalette.FadedInk, wrap: true, height: 30f, name: "Note");
        Gap(c, 0f, 1f);
        var row = ButtonRow(c);
        Button save = MarkPrimary(Bracket(row, "SAVE"));

        var panel = root.gameObject.AddComponent<NameEntryUIPanel>();
        Set(panel, "_nameInput", input);
        Set(panel, "_saveButton", save);
        Set(panel, "_noteText", note);
        return panel;
    }

    /// <summary>The whole 8-bit palette as 16 x 16 swatches; the picked one wears a frame. CLOSE leaves, SAVE keeps.</summary>
    private static HairColorUIPanel BuildHairSlip(Transform parent)
    {
        const int Columns = 16;
        const float Cell = 30f;
        const float CellGap = 6f;
        float side = Columns * Cell + (Columns - 1) * CellGap;

        var (root, c, _) = Sheet(parent, "HairColorSlip", new Vector2(780f, 960f), dim: true);
        Line(c, "HAIR COLOR", 30f, PaperPalette.Ink, height: 46f, name: "Title");
        Line(c, "ANY OF THE 256 INKS. YOUR CREW SEES IT ON YOUR NAME AND ON YOUR HEAD.", Small, PaperPalette.FadedInk, wrap: true, height: 56f, name: "Hint");

        var holder = Node("Palette", c);
        Layout(holder, side + 20f);
        var grid = Node("Grid", holder);
        grid.anchorMin = grid.anchorMax = grid.pivot = new Vector2(0.5f, 0.5f);
        grid.sizeDelta = new Vector2(side, side);
        var layout = grid.gameObject.AddComponent<GridLayoutGroup>();
        layout.cellSize = new Vector2(Cell, Cell);
        layout.spacing = new Vector2(CellGap, CellGap);
        layout.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        layout.constraintCount = Columns;
        layout.startCorner = GridLayoutGroup.Corner.UpperLeft;
        layout.startAxis = GridLayoutGroup.Axis.Horizontal;

        var fills = new Image[HairPalette.Count];
        var frames = new Image[HairPalette.Count];
        var buttons = new Button[HairPalette.Count];
        for (int i = 0; i < HairPalette.Count; i++)
        {
            var cell = Node($"Swatch{i:000}", grid);
            // The frame is drawn first (behind), larger than the swatch, and only the picked one shows it.
            var frame = Stretch(Node("Frame", cell), -4f, -4f, -4f, -4f).gameObject.AddComponent<Image>();
            frame.color = PaperPalette.Ink;
            frame.raycastTarget = false;
            frame.enabled = false;
            var fill = Stretch(Node("Fill", cell)).gameObject.AddComponent<Image>();
            var button = cell.gameObject.AddComponent<Button>();
            button.targetGraphic = fill;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            Press(cell, new Vector2(0.8f, 0.8f));
            var colors = button.colors;
            colors.highlightedColor = new Color(0.82f, 0.82f, 0.82f, 1f);
            colors.pressedColor = new Color(0.65f, 0.65f, 0.65f, 1f);
            colors.selectedColor = Color.white;
            colors.fadeDuration = 0.05f;
            button.colors = colors;
            fills[i] = fill;
            frames[i] = frame;
            buttons[i] = button;
        }

        Gap(c, 8f);
        var previewRow = Node("PreviewRow", c);
        Layout(previewRow, 44f);
        RowGroup(previewRow, 14f);
        var previewLabel = Ink(previewRow, "Label", "SELECTED", Small, PaperPalette.Ink);
        Layout(previewLabel, 44f, 140f);
        var previewSwatch = Node("Swatch", previewRow);
        Layout(previewSwatch, 40f, 104f);
        previewSwatch.gameObject.AddComponent<Image>().color = PaperPalette.Ink;
        var previewFill = Stretch(Node("Fill", previewSwatch), 4f, 4f, 4f, 4f).gameObject.AddComponent<Image>();
        previewFill.raycastTarget = false;
        var previewHex = Ink(previewRow, "Hex", "#000000", Small, PaperPalette.FadedInk);
        Layout(previewHex, 44f, flexW: 1f);

        Gap(c, 0f, 1f);
        var row = ButtonRow(c);
        Button close = Bracket(row, "CLOSE");
        Button save = MarkPrimary(Bracket(row, "SAVE"));

        var panel = root.gameObject.AddComponent<HairColorUIPanel>();
        SetArray(panel, "_cellFills", fills);
        SetArray(panel, "_cellFrames", frames);
        SetArray(panel, "_cellButtons", buttons);
        Set(panel, "_previewFill", previewFill);
        Set(panel, "_previewLabel", previewHex);
        Set(panel, "_saveButton", save);
        Set(panel, "_closeButton", close);
        return panel;
    }

    private static void SetArray(Object target, string field, Object[] values)
    {
        var so = new SerializedObject(target);
        var prop = so.FindProperty(field);
        prop.arraySize = values.Length;
        for (int i = 0; i < values.Length; i++) prop.GetArrayElementAtIndex(i).objectReferenceValue = values[i];
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    /// <summary>Account name + password (+ repeat for a new account); CANCEL always closes it.</summary>
    private static AccountFormUIPanel BuildAccountForm(Transform parent, string name, string title, string hint,
        string confirmLabel, bool signUp)
    {
        var (root, c, _) = Sheet(parent, name, new Vector2(800f, signUp ? 640f : 580f), dim: true);
        Line(c, title, 30f, PaperPalette.Ink, height: 46f, name: "Title");
        Line(c, hint, Small, PaperPalette.FadedInk, wrap: true, height: 84f, name: "Hint");
        Gap(c, 14f);
        TMP_InputField username = InkInput(FormRow(c, "ACCOUNT NAME", 400f, out _, 56f, 24f), "TYPE HERE");
        TMP_InputField password = InkInput(FormRow(c, "PASSWORD", 400f, out _, 56f, 24f), "TYPE HERE");
        password.contentType = TMP_InputField.ContentType.Password;
        TMP_InputField repeat = null;
        if (signUp)
        {
            repeat = InkInput(FormRow(c, "REPEAT PASSWORD", 400f, out _, 56f, 24f), "TYPE IT AGAIN");
            repeat.contentType = TMP_InputField.ContentType.Password;
        }
        var note = Line(c, "", Tiny, PaperPalette.FadedInk, wrap: true, height: 52f, name: "Note");
        Gap(c, 0f, 1f);
        var row = ButtonRow(c);
        Button cancel = Bracket(row, "CANCEL");
        Button confirm = MarkPrimary(Bracket(row, confirmLabel));

        var panel = root.gameObject.AddComponent<AccountFormUIPanel>();
        Set(panel, "_usernameInput", username);
        Set(panel, "_passwordInput", password);
        if (repeat != null) Set(panel, "_repeatInput", repeat);
        Set(panel, "_noteText", note);
        Set(panel, "_submitButton", confirm);
        Set(panel, "_cancelButton", cancel);
        SetBool(panel, "_isSignUp", signUp);
        SetString(panel, "_idleNote", signUp
            ? $"NAME: {AccountCredentialRules.UsernameHint}. PASSWORD: {AccountCredentialRules.PasswordHint}."
            : "ENTER GOES TO THE NEXT LINE, THEN SENDS. TAB CANCELS.");
        return panel;
    }

    /// <summary>A small notice: title, text, one closing line.</summary>
    private static MessageUIPanel BuildSmallSlip(Transform parent, string name, string title, Color titleColor, string closeLabel, bool errorBeep)
    {
        var (root, c, _) = Sheet(parent, name, new Vector2(640f, 380f), dim: true, card: true);
        Line(c, title, 30f, titleColor, height: 46f);
        Rule(c, 2f, spaceAround: 6f);
        var text = Line(c, "", Small, PaperPalette.Ink, TextAlignmentOptions.TopLeft, 0f, wrap: true);
        Layout(text, 120f, flexH: 1f);
        var row = ButtonRow(c);
        Button close = Bracket(row, closeLabel);
        var panel = root.gameObject.AddComponent<MessageUIPanel>();
        Set(panel, "_messageText", text);
        Set(panel, "_closeButton", close);
        SetBool(panel, "_errorBeep", errorBeep);
        return panel;
    }

    /// <summary>Incident report after a lost run: crew outcome, own cause, shift figures, crew manifest, longest-distance record.</summary>
    private static ShiftReportUIPanel BuildShiftReportSheet(Transform parent)
    {
        var (root, c, _) = Sheet(parent, "ShiftReportSheet", new Vector2(1000f, 1010f), dim: true, padding: new RectOffset(48, 48, 44, 34));
        Spread(c, "INSTITUTE FOR HUMAN CONTINUITY", "FORM IHC-07", Small, PaperPalette.FadedInk);
        Rule(c, 2f, spaceAround: 6f);
        Line(c, "INCIDENT REPORT", 30f, PaperPalette.Ink, height: 46f);
        var (_, number) = Spread(c, "DISCONTINUED SHIFT", "NO. 0000", Small, PaperPalette.Stamp);
        Rule(c, 1f, faded: true, spaceAround: 8f);
        var body = Line(c, "", 20f, PaperPalette.Ink, TextAlignmentOptions.TopLeft, 0f, wrap: true);
        body.richText = true;
        body.lineSpacing = 4f;
        Layout(body, 440f, flexH: 1f);
        Rule(c, 2f, spaceAround: 8f);
        var record = Line(c, "LONGEST DISTANCE", Body, PaperPalette.Ink, height: 44f);
        record.richText = true;
        if (record.TryGetComponent(out LocText recordLoc)) Object.DestroyImmediate(recordLoc); // filled at runtime
        var row = ButtonRow(c);
        Button close = MarkPrimary(Bracket(row, "FILE AND CLOSE"));

        var panel = root.gameObject.AddComponent<ShiftReportUIPanel>();
        Set(panel, "_numberText", number);
        Set(panel, "_bodyText", body);
        Set(panel, "_sovereignsText", record);
        Set(panel, "_closeButton", close);
        return panel;
    }

    /// <summary>
    /// Reports notice. Agreeing is the big first line (and Enter); declining is a small faded bracket under
    /// it, still plainly readable. No cancel line: the host keeps it up until one of the two is chosen.
    /// </summary>
    private static AnalyticsConsentUIPanel BuildReportsSlip(Transform parent)
    {
        var (root, c, _) = Sheet(parent, "ReportsSlip", new Vector2(780f, 600f), dim: true);
        Line(c, "NOTICE ON RECORDS", 30f, PaperPalette.Ink, height: 46f, name: "Title");
        Rule(c, 2f, spaceAround: 6f);
        Line(c, "TO FIX FAULTS AND TUNE THE ROUTE, THE INSTITUTE KEEPS TWO KINDS OF RECORDS:",
            Small, PaperPalette.Ink, wrap: true, height: 84f, name: "Intro");
        Line(c, "- FAULT REPORTS: THE GAME LOG, YOUR CONTRIBUTOR NAME AND YOUR COMPUTER'S SPECS (SENTRY).",
            Small, PaperPalette.Ink, wrap: true, height: 84f, name: "FaultReports");
        Line(c, "- PLAY STATISTICS, ANONYMOUS (GAMEANALYTICS).",
            Small, PaperPalette.Ink, wrap: true, height: 56f, name: "PlayStatistics");
        Line(c, "NOTHING ELSE. YOU CAN CHANGE THIS ANY TIME IN SETTINGS.",
            Small, PaperPalette.FadedInk, wrap: true, height: 64f, name: "Outro");
        Gap(c, 0f, 1f);
        Button agree = MenuLine(c, "AGREE AND CONTINUE", 34f);
        var declineRow = ButtonRow(c, TextAnchor.MiddleLeft);
        Button decline = Bracket(declineRow, "CONTINUE WITHOUT RECORDS", Tiny, PaperPalette.FadedInk);

        var panel = root.gameObject.AddComponent<AnalyticsConsentUIPanel>();
        Set(panel, "_agreeButton", agree);
        Set(panel, "_declineButton", decline);
        return panel;
    }

    /// <summary>Info-only slip about the microphone; the browser owns the device and the permission.</summary>
    private static MicNoticeUIPanel BuildMicSlip(Transform parent)
    {
        var (root, c, _) = Sheet(parent, "MicSlip", new Vector2(780f, 540f), dim: true);
        Line(c, "NOTICE ON THE MICROPHONE", 30f, PaperPalette.Ink, height: 46f, name: "Title");
        Rule(c, 2f, spaceAround: 6f);
        Line(c, "CREW VOICE CHAT USES YOUR MICROPHONE.", Small, PaperPalette.Ink, wrap: true, height: 40f, name: "Intro");
        Line(c, "THE GAME DOES NOT CHOOSE THE DEVICE OR ASK FOR PERMISSION ITSELF. THE BROWSER DOES: IT WILL ASK WHEN YOU ENTER A CREW LOBBY.",
            Small, PaperPalette.Ink, wrap: true, height: 112f, name: "BrowserAsks");
        Line(c, "TO PICK ANOTHER MICROPHONE OR CHANGE THE PERMISSION, USE THE BROWSER'S SITE SETTINGS (THE ICON LEFT OF THE ADDRESS).",
            Small, PaperPalette.FadedInk, wrap: true, height: 112f, name: "SiteSettings");
        Gap(c, 14f, 1f);
        Button ok = MenuLine(c, "UNDERSTOOD", 34f);

        var panel = root.gameObject.AddComponent<MicNoticeUIPanel>();
        Set(panel, "_okButton", ok);
        return panel;
    }

    private static LobbyLoadingUIPanel BuildLoadingSlip(Transform parent)
    {
        var (root, c, _) = Sheet(parent, "WaitSlip", new Vector2(620f, 240f), dim: true, card: true, padding: new RectOffset(40, 40, 40, 30));
        var wait = Line(c, "PLEASE WAIT", 32f, PaperPalette.Ink, TextAlignmentOptions.Center, 52f);
        wait.gameObject.AddComponent<PaperEllipsis>();
        var status = Line(c, "", Small, PaperPalette.Ink, TextAlignmentOptions.Center, 40f);
        Line(c, "TAB CANCELS", Tiny, PaperPalette.FadedInk, TextAlignmentOptions.Center);
        var panel = root.gameObject.AddComponent<LobbyLoadingUIPanel>();
        Set(panel, "_statusText", status);
        return panel;
    }

    private static MessageUIPanel BuildMessageSlip(Transform parent, string name, string title)
    {
        var (root, c, _) = Sheet(parent, name, Memo, dim: true);
        Line(c, title, 30f, PaperPalette.Ink, height: 46f);
        Rule(c, 2f, spaceAround: 6f);
        var text = Line(c, "", 24f, PaperPalette.Ink, TextAlignmentOptions.TopLeft, 0f, wrap: true);
        Layout(text, 120f, flexH: 1f);
        var row = ButtonRow(c);
        Button ok = MarkPrimary(Bracket(row, "OK"));
        var panel = root.gameObject.AddComponent<MessageUIPanel>();
        Set(panel, "_messageText", text);
        Set(panel, "_closeButton", ok);
        return panel;
    }

    private static MessageUIPanel BuildErrorSlip(Transform parent)
    {
        var (root, c, _) = Sheet(parent, "ErrorSlip", Memo, dim: true);
        Line(c, "SOMETHING WENT WRONG", 30f, PaperPalette.Stamp, height: 46f);
        Rule(c, 2f, spaceAround: 6f);
        var text = Line(c, "", Small, PaperPalette.Ink, TextAlignmentOptions.TopLeft, 0f, wrap: true);
        Layout(text, 120f, flexH: 1f);
        var row = ButtonRow(c);
        Button ok = MarkPrimary(Bracket(row, "OK"));
        var panel = root.gameObject.AddComponent<MessageUIPanel>();
        Set(panel, "_messageText", text);
        Set(panel, "_closeButton", ok);
        SetBool(panel, "_errorBeep", true);
        return panel;
    }

    /// <summary>Title, message, cancel + confirm lines.</summary>
    private static ConfirmationUIPanel BuildConfirmSlip(Transform parent, string name, string title, string cancelLabel,
        string confirmLabel, out TMP_Text message)
    {
        var (root, c, _) = Sheet(parent, name, Memo, dim: true);
        Line(c, title, 30f, PaperPalette.Ink, height: 46f);
        Rule(c, 2f, spaceAround: 6f);
        var text = Line(c, "", 24f, PaperPalette.Ink, TextAlignmentOptions.TopLeft, 0f, wrap: true);
        Layout(text, 120f, flexH: 1f);
        message = text;
        var row = ButtonRow(c);
        Button cancel = Bracket(row, cancelLabel);
        Button confirm = MarkPrimary(Bracket(row, confirmLabel));
        var panel = root.gameObject.AddComponent<ConfirmationUIPanel>();
        Set(panel, "_messageText", text);
        Set(panel, "_confirmButton", confirm);
        Set(panel, "_cancelButton", cancel);
        return panel;
    }

    // ─── Pause menu ───────────────────────────────────────────────────────────

    [MenuItem("IRON MAW/UI/Rebuild Paper Pause Menu")]
    public static void BuildPauseMenu()
    {
        EnsureTextures();
        Scene scene = OpenScene(GameScenePath, out bool opened);
        try
        {
            GameObject canvas = FindInScene(scene, "PauseMenuCanvas") ?? throw new System.InvalidOperationException("Game scene has no PauseMenuCanvas.");
            SetPaperScaling(canvas.GetComponent<CanvasScaler>() ?? canvas.AddComponent<CanvasScaler>());
            var controller = canvas.GetComponentInChildren<PauseMenuController>(true) ?? throw new System.InvalidOperationException("No PauseMenuController.");
            Transform oldPanel = controller.transform.Find("PauseMenuPanel");
            if (oldPanel != null) Object.DestroyImmediate(oldPanel.gameObject);

            var controllerRt = (RectTransform)controller.transform;
            Stretch(controllerRt);
            var panelRt = Stretch(Node("PauseMenuPanel", controllerRt));

            // Root: resume / settings / leave + voice.
            // No title or footnotes: the three lines first, the voice block under them.
            var (rootView, c, _) = Sheet(panelRt, "RootView", new Vector2(700f, 700f), dim: true, padding: new RectOffset(56, 56, 48, 38));
            // Same grammar as the main sheet: one orange primary, bulleted lines, a tear line, reversed section band.
            Gap(c, 18f);
            Button resume = PrimaryLine(c, "BACK TO THE GAME");
            Gap(c, 14f);
            Button settingsButton = MenuLine(c, "SETTINGS");
            Button leave = MenuLine(c, "LEAVE THE CREW");
            Gap(c, 18f);
            Perforation(c, 6f);
            Gap(c, 14f);
            SectionBand(c, "VOICE");
            var voice = Node("Voice", c);
            Layout(voice, 0f, flexH: 1f);
            Column(voice, 2f);
            Toggle mute = Checkbox(FormRow(voice, "MICROPHONE (V)", 260f, out _), "MUTED");
            var everyoneSlot = FormRow(voice, "EVERYONE", 260f, out _);
            Slider everyone = InkSlider(everyoneSlot);
            everyone.minValue = 0f;
            everyone.maxValue = 1f;
            var everyoneUi = everyoneSlot.parent.gameObject.AddComponent<VoiceChatVolumeSliderUI>();
            Set(everyoneUi, "_volumeSlider", everyone);
            Line(voice, "EACH CONTRIBUTOR", Tiny, PaperPalette.FadedInk, name: "EachContributor");
            var rows = Node("Rows", voice);
            Layout(rows, 4f * 46f);
            Column(rows, 2f);
            var mixer = voice.gameObject.AddComponent<InGameVoiceMixerUIPanel>();
            Set(mixer, "_micMuteToggle", mute);
            Set(mixer, "_rowsContainer", rows);
            Set(mixer, "_rowPrefab", AssetDatabase.LoadAssetAtPath<GameObject>(VoiceRowPath).GetComponent<VoiceRowUI>());

            var root = rootView.gameObject.AddComponent<PauseMenuUIPanel>();
            Set(root, "_resumeButton", resume);
            Set(root, "_settingsButton", settingsButton);
            Set(root, "_leaveButton", leave);

            ConfirmationUIPanel leaveConfirm = BuildConfirmSlip(panelRt, "LeaveConfirmView", "LEAVE THE CREW?", "STAY", "LEAVE", out TMP_Text leaveText);
            const string leaveMessage = "YOU GO BACK TO THE MAIN MENU. THE OTHERS KEEP GOING WITHOUT YOU.";
            leaveText.text = leaveMessage;
            (leaveText.GetComponent<LocText>() ?? leaveText.gameObject.AddComponent<LocText>()).SetKey(leaveMessage);

            // The forced-end notice has no OK line: the session is already going away under it.
            var (forcedView, fc, _) = Sheet(panelRt, "ForcedEndView", Memo);
            Line(fc, "NOTICE", 30f, PaperPalette.Ink, height: 46f);
            Rule(fc, 2f, spaceAround: 6f);
            var forcedText = Line(fc, "", 24f, PaperPalette.Ink, TextAlignmentOptions.TopLeft, 0f, wrap: true);
            Layout(forcedText, 120f, flexH: 1f);
            var forcedEnd = forcedView.gameObject.AddComponent<MessageUIPanel>();
            Set(forcedEnd, "_messageText", forcedText);

            SettingsUIPanel settings = BuildSettings(panelRt, "SettingsView", out SettingsHost settingsHost, dim: true);
            ConfirmationUIPanel displayConfirm = BuildConfirmSlip(panelRt, "SettingsConfirmView", "PLEASE CONFIRM", "GO BACK", "KEEP", out _);

            var panels = panelRt.gameObject.AddComponent<PauseMenuPanels>();
            Set(panels, "_rootPanel", root);
            Set(panels, "_settingsPanel", settings);
            Set(panels, "_settingsHost", settingsHost);
            Set(panels, "_leaveConfirmPanel", leaveConfirm);
            Set(panels, "_displayConfirmPanel", displayConfirm);
            Set(panels, "_forcedEndPanel", forcedEnd);
            Set(controller, "_panels", panels);

            foreach (Transform view in panelRt) view.gameObject.SetActive(false);
            BuildFullscreenTab(panelRt, controller);
            RetroUILook.EnsureMaterials();
            ApplyRetroLook(panelRt);

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log("[PaperMenuBuilder] Pause menu rebuilt.");
        }
        finally { CloseScene(scene, opened); }
    }

    // ─── Loading screen ───────────────────────────────────────────────────────

    /// <summary>Removes the old briefing page from the loading canvas (its script no longer exists).</summary>
    [MenuItem("IRON MAW/UI/Remove Briefing Page")]
    public static void StripBriefing()
    {
        Scene scene = OpenScene(PersistentScenePath, out bool opened);
        try
        {
            GameObject canvas = FindRoot(scene, "LoadingController&Canvas");
            Transform page = canvas != null ? canvas.transform.Find("Content") : null;
            if (page != null) Object.DestroyImmediate(page.gameObject);

            // The page had its own black backing in the overlay list; a dead entry breaks the fades.
            var loading = canvas != null ? canvas.GetComponent<Avgurenok.Gameplay.LoadingScreenController>() : null;
            if (loading != null)
            {
                var so = new SerializedObject(loading);
                // Gone in later LoadingScreenController versions: then there is nothing to clean.
                var overlays = so.FindProperty("_overlays");
                for (int i = (overlays?.arraySize ?? 0) - 1; i >= 0; i--)
                    if (overlays.GetArrayElementAtIndex(i).objectReferenceValue == null) overlays.DeleteArrayElementAtIndex(i);
                so.ApplyModifiedPropertiesWithoutUndo();
            }
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log("[PaperMenuBuilder] Briefing page removed.");
        }
        finally { CloseScene(scene, opened); }
    }

    // ─── Scenes ───────────────────────────────────────────────────────────────

    private static Scene OpenScene(string path, out bool opened)
    {
        Scene scene = SceneManager.GetSceneByPath(path);
        opened = !scene.isLoaded;
        if (opened) scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
        return scene;
    }

    private static void CloseScene(Scene scene, bool opened)
    {
        if (opened && SceneManager.sceneCount > 1) EditorSceneManager.CloseScene(scene, true);
    }

    private static GameObject FindRoot(Scene scene, string name)
    {
        foreach (GameObject go in scene.GetRootGameObjects())
            if (go.name == name) return go;
        return null;
    }

    /// <summary>Any depth: scene layout groups move canvases under folder objects.</summary>
    private static GameObject FindInScene(Scene scene, string name)
    {
        foreach (GameObject root in scene.GetRootGameObjects())
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t.gameObject;
        return null;
    }
}
