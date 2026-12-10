using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

/// <summary>
/// Builds the hand-paving feature into the open scene, in the game's existing UI style: the button
/// that opens it, the panel with its stone tray and laying controls, and the ghost material.
///
/// <para>Also puts <see cref="RoadPavingStore"/> on the same scene object as
/// <see cref="RoadDecorationManager"/>, so the tiles the player lays and the roads they bought share
/// a layout, a material and a place in the hierarchy.</para>
///
/// <para>Safe to re-run: everything it made before is replaced. Save the scene afterwards.</para>
/// </summary>
public static class RoadPavingBuilder
{
    private const string KitFolder = "Assets/2D Assets/UI/Jannah UI Kit";
    private const string NoorCoinSpritePath = "Assets/2D Assets/UI/UI Elements/jg_noor_coin_fly.png";
    private const string TileFolder = "Assets/3D Assets/Garden Tiles";
    private const string ShaderName = "Jannah/Road Paving Overlay";
    private const string GhostMaterialPath = TileFolder + "/M_RoadTileGhost.mat";
    private const string FontPath = "Assets/Packs and Plugins/GUI-CasualFantasy/ResourcesData/Fonts/TMP_LINESeedSans.asset";

    /// <summary>Panel size, and where its rows start below the title, hint and status line.</summary>
    private const float PanelWidth = 840f;
    private const float PanelHeight = 452f;
    private const float ContentTop = 164f;

    /// <summary>
    /// The laying bar: full width, pinned to the bottom. Tall enough for a thumb-sized Lay button and
    /// no taller — every pixel of it is ground the player cannot see while they pave.
    /// </summary>
    private const float BarHeight = 150f;

    /// <summary>One stone's card in the tray. Tall enough for a picture, a name, a colour and a price.</summary>
    private static readonly Vector2 CardSize = new Vector2(168f, 236f);

    /// <summary>
    /// Where the button that opens paving goes: beside the shop button, on its left. It is parented
    /// to the shop button's own parent and copies its anchor, pivot and size, so it sits level with
    /// it however the canvas is scaled; only the x shifts, by one button width plus <see cref="OpenButtonGap"/>.
    /// </summary>
    private const string ShopButtonName = "Shop Open Button";
    private const float OpenButtonGap = 20f;
    private static readonly Vector2 OpenButtonFallbackSlot = new Vector2(-235f, 104f);
    private static readonly Vector2 OpenButtonSize = new Vector2(130f, 130f);

    private static readonly Color Cream = new Color32(0xFA, 0xF6, 0xEE, 0xFF);
    private static readonly Color Gold = new Color32(0xD4, 0xA5, 0x50, 0xFF);
    private static readonly Color Muted = new Color32(0xC9, 0xC2, 0xB2, 0xFF);
    private static readonly Color Ink = new Color32(0x2B, 0x3A, 0x33, 0xFF);

    private static TMP_FontAsset _font;

    [MenuItem("Jannah/Roads/Build Hand Paving")]
    public static void Build()
    {
        GameObject allCanvas = GameObject.Find("All Canvas");
        if (allCanvas == null)
        {
            Debug.LogError("[Roads] 'All Canvas' not found — open the Jannah Garden scene first.");
            return;
        }

        RoadDecorationManager roads = Object.FindFirstObjectByType<RoadDecorationManager>(FindObjectsInactive.Include);
        if (roads == null)
        {
            Debug.LogError("[Roads] No RoadDecorationManager in the scene. Run Jannah/Roads/Build Road Tiles first.");
            return;
        }

        RoadTileLayout layout = roads.Layout;
        if (layout == null)
        {
            Debug.LogError("[Roads] The RoadDecorationManager has no layout assigned.");
            return;
        }
        if (layout.footprints == null || layout.footprints.Length == 0)
        {
            RoadTileFootprintBaker.Bake(layout);
            EditorUtility.SetDirty(layout);
        }

        // The cards are pictures of the stones, so a layout with no icons has nothing to show. Bake
        // them here rather than leaving the first run looking broken until someone finds the menu item.
        if (layout.tileIcons == null || layout.tileIcons.Length < layout.TileTypeCount)
            RoadTileIconBaker.Bake(layout);

        _font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(FontPath);

        Material ghostMat = EnsureMaterial(GhostMaterialPath);

        Transform popUp = allCanvas.transform.Find("Pop Up Canvas") ?? allCanvas.transform;
        Transform buttons = allCanvas.transform.Find("Interactable Button Canvas") ?? allCanvas.transform;

        // Left over from the version that had the player trace a stretch of road first. Removed here
        // rather than by hand, so re-running this leaves no orphans behind in an older scene.
        DestroyChild(popUp, "Road Trace Surface");
        DestroyChild(roads.transform, "Road Section Ribbon");

        RoadPavingStore store = EnsureStore(roads, layout);
        RoadPavingController controller = EnsureController(roads.gameObject, ghostMat);

        GameObject paving = BuildPanel(popUp, out RoadPavingUI ui);
        Button open = BuildOpenButton(buttons);

        WireUI(ui, controller, paving, open);

        EditorUtility.SetDirty(store);
        EditorUtility.SetDirty(controller);
        EditorUtility.SetDirty(ui);
        EditorSceneManager.MarkSceneDirty(roads.gameObject.scene);
        AssetDatabase.SaveAssets();

        Debug.Log("[Roads] Hand paving built. Save the scene to keep it.");
    }

    // ─── Scene pieces ──────────────────────────────────────────────────────────

    private static RoadPavingStore EnsureStore(RoadDecorationManager roads, RoadTileLayout layout)
    {
        RoadPavingStore store = roads.GetComponent<RoadPavingStore>();
        if (store == null) store = Undo.AddComponent<RoadPavingStore>(roads.gameObject);
        var so = new SerializedObject(store);
        so.FindProperty("layout").objectReferenceValue = layout;
        so.ApplyModifiedProperties();
        return store;
    }

    private static RoadPavingController EnsureController(GameObject host, Material ghostMaterial)
    {
        RoadPavingController c = host.GetComponent<RoadPavingController>();
        if (c == null) c = Undo.AddComponent<RoadPavingController>(host);

        Terrain terrain = Terrain.activeTerrain;
        var placement = Object.FindFirstObjectByType<ItemPlacementManager>(FindObjectsInactive.Include);

        var so = new SerializedObject(c);
        so.FindProperty("terrain").objectReferenceValue = terrain;
        so.FindProperty("terrainCollider").objectReferenceValue =
            terrain != null ? terrain.GetComponent<TerrainCollider>() : null;
        so.FindProperty("crosshairRect").objectReferenceValue = placement != null ? placement.crosshairRect : null;
        so.FindProperty("ghostMaterial").objectReferenceValue = ghostMaterial;
        so.ApplyModifiedProperties();

        if (placement == null || placement.crosshairRect == null)
            Debug.LogWarning("[Roads] No crosshair found on ItemPlacementManager — set RoadPavingController.crosshairRect by hand.");

        return c;
    }

    // ─── Panel ─────────────────────────────────────────────────────────────────

    private static GameObject BuildPanel(Transform popUp, out RoadPavingUI ui)
    {
        DestroyChild(popUp, "Road Paving");

        // The component lives on an always-active host rather than on the panel itself: Awake is where
        // it hooks up the button that opens the panel, and a component on a hidden object never gets
        // one, so the button would do nothing until something else showed the panel first.
        var host = new GameObject("Road Paving", typeof(RectTransform), typeof(RoadPavingUI));
        var hostRt = (RectTransform)host.transform;
        hostRt.SetParent(popUp, false);
        Stretch(hostRt);

        // Panel and bar hang off a container of their own, which is what gets switched off when the
        // feature closes. The host above it stays on so its coroutines — the slides — can still run.
        var paving = new GameObject("Paving", typeof(RectTransform));
        var pavingRt = (RectTransform)paving.transform;
        pavingRt.SetParent(hostRt, false);
        Stretch(pavingRt);

        var root = new GameObject("Road Paving Panel", typeof(RectTransform), typeof(CanvasRenderer),
                                  typeof(Image));
        var rt = (RectTransform)root.transform;
        rt.SetParent(pavingRt, false);
        rt.anchorMin = new Vector2(0.5f, 0f);
        rt.anchorMax = new Vector2(0.5f, 0f);
        rt.pivot = new Vector2(0.5f, 0f);
        rt.anchoredPosition = new Vector2(0f, 24f);
        rt.sizeDelta = new Vector2(PanelWidth, PanelHeight);

        var bg = root.GetComponent<Image>();
        bg.sprite = Kit("jg_panel");
        bg.type = Image.Type.Sliced;
        bg.color = Color.white;

        ui = host.GetComponent<RoadPavingUI>();

        // Everything below is placed by its distance from the panel's top edge, so a row can never
        // land on the row above it. Earlier this measured from the panel's centre, with each piece
        // nudged by hand, and the steps ended up stacked on top of the title.
        TMP_Text title = Text(rt, "Title", 30f, 0f, 24f, new Vector2(560f, 40f), Gold);
        // Narrower than the rows below it so its top corner stays clear of the close button.
        TMP_Text hint = Text(rt, "Hint", 20f, 0f, 70f, new Vector2(600f, 52f), Cream);
        hint.textWrappingMode = TextWrappingModes.Normal;


        // Tucked into the top-right corner, clear of the title (280 either side of centre) and of the
        // hint below it (300 either side).
        Button close = CircleButton(rt, "Close", "jg_btn_circle_clay", 345f, 18f, 50f, "X");

        // Step 1 — the tray. One scrolling row of cards: a picture of the stone, its name, the colour
        // it will be laid in, and its price. The tray scrolls because five stones at a size worth
        // tapping are wider than the panel, and a row that shrinks to fit is a row of thumbnails.
        RectTransform tray = CardTray(rt, ContentTop - 4f, new Vector2(772f, CardSize.y + 18f));
        RoadTileCard cardTemplate = TileCard(tray);

        // The colour picker. Built after the tray so it draws over it, and parented to the panel rather
        // than to a card: one picker moved to the card that asked for it, instead of five that have to
        // be kept in step with each other.
        Button scrim = PopoverScrim(rt);
        RectTransform popover = ColorPopover(rt, out TMP_Text popoverTitle, out RectTransform grid);
        Button swatchTemplate = ColorSwatchTemplate(grid);

        // Step 2 — the laying bar. The panel above slides away the moment a stone is chosen and this
        // takes its place: everything the player needs while laying, in 150 pixels along the bottom,
        // leaving the rest of the screen for the thing they are actually doing.
        RectTransform bar = LayBar(pavingRt, out TMP_Text status);

        Button change = TileChip(bar, -560f, 20f, out Image chipIcon, out TMP_Text tileName,
                                 out TMP_Text changeHint);
        Button rotL = CircleButton(bar, "Rotate Left", "jg_btn_circle_sage", -250f, 37f, 76f, "<");
        Button layBtn = WideButton(bar, "Lay", "jg_btn_green", 0f, 32f, new Vector2(300f, 86f), "Lay");
        Button rotR = CircleButton(bar, "Rotate Right", "jg_btn_circle_sage", 250f, 37f, 76f, ">");
        Button undo = WideButton(bar, "Undo", "jg_btn_sage", 470f, 42f, new Vector2(190f, 66f), "Undo");
        TMP_Text cost = CostRow(bar, "Cost", 26f, 28f, 700f, 56f, new Vector2(170f, 36f));

        var so = new SerializedObject(ui);
        Set(so, "pavingRoot", paving);
        Set(so, "panelRect", rt);
        Set(so, "layBar", bar);
        Set(so, "closeButton", close);
        Set(so, "stepTitle", title);
        Set(so, "stepHint", hint);
        Set(so, "statusText", status);

        Set(so, "tileTray", tray);
        Set(so, "tileCardTemplate", cardTemplate);

        Set(so, "colorPopover", popover);
        Set(so, "popoverScrim", scrim);
        Set(so, "popoverTitle", popoverTitle);
        Set(so, "swatchGrid", grid);
        Set(so, "swatchTemplate", swatchTemplate);

        Set(so, "layButton", layBtn);
        Set(so, "undoButton", undo);
        Set(so, "rotateLeftButton", rotL);
        Set(so, "rotateRightButton", rotR);
        Set(so, "changeTileButton", change);
        Set(so, "chipIcon", chipIcon);
        Set(so, "changeHint", changeHint);
        Set(so, "tileReadout", tileName);
        Set(so, "costReadout", cost);
        so.ApplyModifiedProperties();

        // Saved where they are designed to sit, not parked off the bottom edge: the UI drops both below
        // the screen in Awake before anything can see them, so the saved pose costs nothing at runtime
        // and is what a design capture needs in order to show the layout at all.
        rt.anchoredPosition = new Vector2(0f, 24f);
        bar.anchoredPosition = Vector2.zero;

        // Left switched on and in place in the saved scene. The UI switches it off and drops both
        // pieces below the screen in Awake, before the first frame is drawn, so this costs the player
        // nothing — and it is the difference between a design capture that shows the panel and one
        // that shows an empty HUD.
        paving.SetActive(true);

        Undo.RegisterCreatedObjectUndo(host, "Add Road Paving");
        return paving;
    }

    private static Button BuildOpenButton(Transform buttons)
    {
        // Older builds put this loose in the canvas corner and then in the right-hand action column;
        // clear both out before placing the current one.
        DestroyChild(buttons, "Pave Path Button");
        Transform column = buttons.Find("Gameplay Action Buttons");
        if (column != null) DestroyChild(column, "Pave Path Button");

        RectTransform shop = FindShopButton();
        RectTransform parent = shop != null ? (RectTransform)shop.parent : (RectTransform)buttons;
        DestroyChild(parent, "Pave Path Button");

        Button b = CircleButton(parent, "Pave Path Button", "jg_btn_circle_deep",
                                0f, 0f, OpenButtonSize.x, string.Empty);
        Icon((RectTransform)b.transform, "Icon", "jg_cat_roads", OpenButtonSize.x * 0.56f);

        // No caption — the shop button beside it is icon-only, and a caption ran across whatever sat
        // underneath it.
        var rt = (RectTransform)b.transform;
        if (shop != null)
        {
            Vector2 shopSize = shop.rect.size;
            rt.anchorMin = shop.anchorMin;
            rt.anchorMax = shop.anchorMax;
            rt.pivot = shop.pivot;
            rt.sizeDelta = shopSize;
            rt.anchoredPosition = shop.anchoredPosition
                                  - new Vector2(shopSize.x + OpenButtonGap, 0f);
            rt.SetSiblingIndex(shop.GetSiblingIndex());
        }
        else
        {
            Debug.LogWarning($"[Roads] No '{ShopButtonName}' in the scene — the paving button may need placing by hand.");
            rt.anchorMin = rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = OpenButtonSize;
            rt.anchoredPosition = OpenButtonFallbackSlot;
        }

        Undo.RegisterCreatedObjectUndo(b.gameObject, "Add Pave Path Button");
        return b;
    }

    /// <summary>The shop's own open button, wherever in the scene it lives (it is not in the HUD's
    /// action column — it hangs off the In-Game Shop popup root).</summary>
    private static RectTransform FindShopButton()
    {
        foreach (GameObject root in UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetRootGameObjects())
        {
            foreach (RectTransform rt in root.GetComponentsInChildren<RectTransform>(true))
            {
                if (rt.name == ShopButtonName) return rt;
            }
        }
        return null;
    }

    private static void WireUI(RoadPavingUI ui, RoadPavingController controller, GameObject paving, Button open)
    {
        var so = new SerializedObject(ui);
        Set(so, "controller", controller);
        Set(so, "pavingRoot", paving);
        Set(so, "openButton", open);
        so.ApplyModifiedProperties();
    }

    // ─── Widgets ───────────────────────────────────────────────────────────────

    /// <summary>
    /// A step of the panel. It covers the whole panel rather than a box of its own, so a row inside it
    /// is placed from the same top edge as the title above it - one origin for the whole panel instead
    /// of one per group.
    /// </summary>
    private static RectTransform Group(RectTransform parent, string name)
    {
        var go = new GameObject(name, typeof(RectTransform));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        Stretch(rt);
        return rt;
    }

    /// <summary>
    /// The scrolling row the stone cards sit in. Scrolls sideways only: a tray that could also drift
    /// up and down would fight the panel it lives in every time a thumb slipped.
    /// </summary>
    private static RectTransform CardTray(RectTransform parent, float fromTop, Vector2 size)
    {
        var viewGo = new GameObject("Tile Tray Viewport", typeof(RectTransform), typeof(CanvasRenderer),
                                    typeof(Image), typeof(RectMask2D), typeof(ScrollRect));
        var viewRt = (RectTransform)viewGo.transform;
        viewRt.SetParent(parent, false);
        PlaceFromTop(viewRt, 0f, fromTop, size);

        // Invisible, but a raycast target: without one the drag never reaches the scroll rect in the
        // gaps between cards, and the tray only scrolls when the thumb starts on a card.
        var backing = viewGo.GetComponent<Image>();
        backing.color = new Color(1f, 1f, 1f, 0f);

        var contentGo = new GameObject("Tile Tray", typeof(RectTransform), typeof(HorizontalLayoutGroup),
                                       typeof(ContentSizeFitter));
        var contentRt = (RectTransform)contentGo.transform;
        contentRt.SetParent(viewRt, false);
        contentRt.anchorMin = new Vector2(0f, 0.5f);
        contentRt.anchorMax = new Vector2(0f, 0.5f);
        contentRt.pivot = new Vector2(0f, 0.5f);
        contentRt.anchoredPosition = Vector2.zero;
        contentRt.sizeDelta = new Vector2(0f, size.y);

        var hlg = contentGo.GetComponent<HorizontalLayoutGroup>();
        hlg.spacing = 16f;
        hlg.padding = new RectOffset(14, 14, 0, 0);
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = false;
        hlg.childControlWidth = false;
        hlg.childControlHeight = false;

        var fitter = contentGo.GetComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        fitter.verticalFit = ContentSizeFitter.FitMode.Unconstrained;

        var scroll = viewGo.GetComponent<ScrollRect>();
        scroll.content = contentRt;
        scroll.viewport = viewRt;
        scroll.horizontal = true;
        scroll.vertical = false;
        scroll.movementType = ScrollRect.MovementType.Elastic;
        scroll.elasticity = 0.1f;
        scroll.inertia = true;
        scroll.decelerationRate = 0.12f;
        scroll.scrollSensitivity = 24f;

        return contentRt;
    }

    /// <summary>
    /// The template one tile card is cloned from: a picture of the stone, its name, the colour it is
    /// laid in, and its price. Left inactive; the UI clones it per tile.
    /// </summary>
    private static RoadTileCard TileCard(RectTransform tray)
    {
        var go = new GameObject("Tile Card Template", typeof(RectTransform), typeof(CanvasRenderer),
                                typeof(Image), typeof(Button), typeof(RoadTileCard));
        var rt = (RectTransform)go.transform;
        rt.SetParent(tray, false);
        rt.sizeDelta = CardSize;

        var img = go.GetComponent<Image>();
        img.sprite = Kit("jg_card_sage");
        img.type = Image.Type.Sliced;

        var button = go.GetComponent<Button>();
        button.targetGraphic = img;

        // A sunken well for the picture, so the stone reads as something sitting in the card rather
        // than printed on it — the same trick the shop's item cards use.
        var well = Panel(rt, "Icon Well", "jg_inset", 0f, 12f, new Vector2(140f, 104f));
        var icon = new GameObject("Icon", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var iconRt = (RectTransform)icon.transform;
        iconRt.SetParent(well, false);
        iconRt.anchorMin = iconRt.anchorMax = iconRt.pivot = new Vector2(0.5f, 0.5f);
        iconRt.anchoredPosition = Vector2.zero;
        iconRt.sizeDelta = new Vector2(92f, 92f);
        var iconImg = icon.GetComponent<Image>();
        iconImg.preserveAspect = true;
        iconImg.raycastTarget = false;

        TMP_Text name = Text(rt, "Name", 20f, 0f, 124f, new Vector2(156f, 32f), Cream);
        name.textWrappingMode = TextWrappingModes.Normal;
        name.alignment = TextAlignmentOptions.Top;

        // The colour control: a chip the size of a thumb, not a dot the size of a full stop. It opens
        // the picker rather than cycling, so a colour is never changed by a tap meant for the card.
        var chipGo = new GameObject("Color Chip", typeof(RectTransform), typeof(CanvasRenderer),
                                    typeof(Image), typeof(Button));
        var chipRt = (RectTransform)chipGo.transform;
        chipRt.SetParent(rt, false);
        PlaceFromTop(chipRt, 0f, 158f, new Vector2(144f, 44f));
        var chipImg = chipGo.GetComponent<Image>();
        chipImg.sprite = Kit("jg_btn_cream");
        chipImg.type = Image.Type.Sliced;
        var chipButton = chipGo.GetComponent<Button>();
        chipButton.targetGraphic = chipImg;

        Image dot = Dot(chipRt, "Dot", -48f, 26f);
        TMP_Text colorName = Text(chipRt, "Color Name", 16f, 14f, 11f, new Vector2(94f, 24f), Ink);

        TMP_Text cost = CostRow(rt, "Cost", 22f, 24f, 0f, 200f, new Vector2(144f, 30f));

        // Selected state: a gold rim and a check, both at once. Either alone fails somebody — the rim
        // on a dim phone outdoors, the colour on a colourblind player.
        var frame = Panel(rt, "Selected Frame", "jg_frame_window_thick", 0f, -6f, CardSize + new Vector2(12f, 12f));
        frame.GetComponent<Image>().color = Gold;
        frame.GetComponent<Image>().raycastTarget = false;
        var check = new GameObject("Selected Check", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var checkRt = (RectTransform)check.transform;
        checkRt.SetParent(rt, false);
        PlaceFromTop(checkRt, 58f, 6f, new Vector2(38f, 38f));
        var checkImg = check.GetComponent<Image>();
        checkImg.sprite = Kit("jg_toggle_check");
        checkImg.color = Gold;
        checkImg.raycastTarget = false;
        checkImg.preserveAspect = true;

        frame.gameObject.SetActive(false);
        check.SetActive(false);

        var card = go.GetComponent<RoadTileCard>();
        card.icon = iconImg;
        card.nameLabel = name;
        card.costLabel = cost;
        card.selectedFrame = frame.gameObject;
        card.selectedCheck = check;
        card.colorChip = chipButton;
        card.colorDot = dot;
        card.colorLabel = colorName;

        go.SetActive(false);
        return card;
    }

    /// <summary>
    /// The full-panel catcher behind the colour picker. A tap anywhere off the picker closes it, which
    /// is what every player already expects of a popover and saves a close button in the corner.
    /// </summary>
    private static Button PopoverScrim(RectTransform parent)
    {
        var go = new GameObject("Color Scrim", typeof(RectTransform), typeof(CanvasRenderer),
                                typeof(Image), typeof(Button));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        Stretch(rt);

        var img = go.GetComponent<Image>();
        img.sprite = Kit("jg_scrim");
        img.type = Image.Type.Sliced;
        img.color = new Color(0f, 0f, 0f, 0.42f);

        var b = go.GetComponent<Button>();
        b.targetGraphic = img;
        b.transition = Selectable.Transition.None;

        go.SetActive(false);
        return b;
    }

    /// <summary>The colour picker itself: a title naming the stone, and the swatches under it.</summary>
    private static RectTransform ColorPopover(RectTransform parent, out TMP_Text title, out RectTransform grid)
    {
        var go = new GameObject("Color Popover", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        PlaceFromTop(rt, 0f, ContentTop + 2f, new Vector2(468f, 212f));

        var img = go.GetComponent<Image>();
        img.sprite = Kit("jg_panel_cream");
        img.type = Image.Type.Sliced;

        title = Text(rt, "Title", 20f, 0f, 14f, new Vector2(420f, 28f), Ink);

        var gridGo = new GameObject("Swatch Grid", typeof(RectTransform), typeof(GridLayoutGroup));
        var gridRt = (RectTransform)gridGo.transform;
        gridRt.SetParent(rt, false);
        PlaceFromTop(gridRt, 0f, 50f, new Vector2(424f, 146f));

        var glg = gridGo.GetComponent<GridLayoutGroup>();
        // 56px cells: comfortably over the 44px a thumb needs, in two rows of seven for fourteen
        // choices — Mix plus the thirteen stones.
        glg.cellSize = new Vector2(52f, 52f);
        glg.spacing = new Vector2(8f, 8f);
        glg.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        glg.constraintCount = 7;
        glg.childAlignment = TextAnchor.UpperCenter;

        grid = gridRt;
        go.SetActive(false);
        return rt;
    }

    /// <summary>Template for one colour swatch. Left inactive; cloned per swatch by the UI.</summary>
    private static Button ColorSwatchTemplate(RectTransform grid)
    {
        var go = new GameObject("Color Swatch Template", typeof(RectTransform), typeof(CanvasRenderer),
                                typeof(Image), typeof(Button));
        var rt = (RectTransform)go.transform;
        rt.SetParent(grid, false);
        rt.sizeDelta = new Vector2(52f, 52f);

        // Rim, fill, check — three layers so the chosen swatch can wear a mark without the mark taking
        // on the colour underneath it and disappearing into a pale one.
        var rim = go.GetComponent<Image>();
        rim.sprite = Kit("jg_btn_circle_deep");

        var b = go.GetComponent<Button>();
        b.targetGraphic = rim;

        Image fill = Dot(rt, "Fill", 0f, 40f);

        var ringGo = new GameObject("Ring", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var ringRt = (RectTransform)ringGo.transform;
        ringRt.SetParent(rt, false);
        ringRt.anchorMin = ringRt.anchorMax = ringRt.pivot = new Vector2(0.5f, 0.5f);
        ringRt.anchoredPosition = Vector2.zero;
        ringRt.sizeDelta = new Vector2(30f, 30f);
        var ringImg = ringGo.GetComponent<Image>();
        ringImg.sprite = Kit("jg_toggle_check");
        ringImg.color = Cream;
        ringImg.raycastTarget = false;
        ringImg.preserveAspect = true;
        ringGo.SetActive(false);

        TMP_Text label = Centred(rt, "Label", 15f, new Vector2(52f, 52f), Ink);
        label.text = string.Empty;

        go.SetActive(false);
        return b;
    }

    /// <summary>
    /// The laying bar: a full-width strip along the bottom edge, with the status line floating just
    /// above it over the world rather than inside a box of its own.
    /// </summary>
    private static RectTransform LayBar(RectTransform parent, out TMP_Text status)
    {
        var go = new GameObject("Lay Bar", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        rt.anchorMin = new Vector2(0f, 0f);
        rt.anchorMax = new Vector2(1f, 0f);
        rt.pivot = new Vector2(0.5f, 0f);
        rt.sizeDelta = new Vector2(0f, BarHeight);
        rt.anchoredPosition = Vector2.zero;

        var bg = go.GetComponent<Image>();
        bg.sprite = Kit("jg_panel");
        bg.type = Image.Type.Sliced;

        // Above the bar's own top edge, so a refusal reads next to the stone it refused rather than
        // down among the buttons.
        status = Text(rt, "Status", 21f, 0f, -44f, new Vector2(900f, 32f), Cream);
        status.alignment = TextAlignmentOptions.Center;
        return rt;
    }

    /// <summary>
    /// The stone in hand, on the bar: its picture in its colour, its name, and the way back to the
    /// tray. The chip is the only route back, so it says so underneath rather than relying on the
    /// player trying it.
    /// </summary>
    private static Button TileChip(RectTransform parent, float x, float fromTop, out Image icon,
                                   out TMP_Text name, out TMP_Text changeHint)
    {
        var go = new GameObject("Change Tile", typeof(RectTransform), typeof(CanvasRenderer),
                                typeof(Image), typeof(Button));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        PlaceFromTop(rt, x, fromTop, new Vector2(330f, 110f));

        var img = go.GetComponent<Image>();
        img.sprite = Kit("jg_card_cream");
        img.type = Image.Type.Sliced;

        var b = go.GetComponent<Button>();
        b.targetGraphic = img;

        var well = Panel(rt, "Icon Well", "jg_inset", -112f, 12f, new Vector2(86f, 86f));
        var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var iconRt = (RectTransform)iconGo.transform;
        iconRt.SetParent(well, false);
        iconRt.anchorMin = iconRt.anchorMax = iconRt.pivot = new Vector2(0.5f, 0.5f);
        iconRt.anchoredPosition = Vector2.zero;
        iconRt.sizeDelta = new Vector2(72f, 72f);
        icon = iconGo.GetComponent<Image>();
        icon.preserveAspect = true;
        icon.raycastTarget = false;

        name = Text(rt, "Tile Name", 21f, 50f, 24f, new Vector2(192f, 30f), Ink);
        name.alignment = TextAlignmentOptions.Left;
        name.textWrappingMode = TextWrappingModes.Normal;

        changeHint = Text(rt, "Change Hint", 15f, 50f, 58f, new Vector2(192f, 40f), Ink);
        changeHint.alignment = TextAlignmentOptions.TopLeft;
        changeHint.textWrappingMode = TextWrappingModes.Normal;
        changeHint.color = new Color(Ink.r, Ink.g, Ink.b, 0.62f);
        changeHint.text = "Tap to change stone";
        return b;
    }

    /// <summary>A plain sliced box, placed from its parent's top edge.</summary>
    private static RectTransform Panel(RectTransform parent, string name, string sprite, float x,
                                       float fromTop, Vector2 size)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        PlaceFromTop(rt, x, fromTop, size);
        var img = go.GetComponent<Image>();
        img.sprite = Kit(sprite);
        img.type = Image.Type.Sliced;
        img.raycastTarget = false;
        return rt;
    }

    /// <summary>A filled circle, centred vertically on its parent — a colour, shown as a colour.</summary>
    private static Image Dot(RectTransform parent, string name, float x, float size)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = new Vector2(x, 0f);
        rt.sizeDelta = new Vector2(size, size);
        var img = go.GetComponent<Image>();
        img.sprite = Kit("jg_btn_circle_cream");
        img.raycastTarget = false;
        img.preserveAspect = true;
        return img;
    }

    private static TMP_Text CostRow(RectTransform parent, string name, float fontSize, float iconSize,
                                    float x, float fromTop, Vector2 box)
    {
        var rowGo = new GameObject(name + " Row", typeof(RectTransform), typeof(HorizontalLayoutGroup));
        var rowRt = (RectTransform)rowGo.transform;
        rowRt.SetParent(parent, false);
        PlaceFromTop(rowRt, x, fromTop, box);

        var hlg = rowGo.GetComponent<HorizontalLayoutGroup>();
        hlg.spacing = 6f;
        hlg.childAlignment = TextAnchor.MiddleCenter;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = false;
        hlg.childControlWidth = false;
        hlg.childControlHeight = false;

        var iconGo = new GameObject("Noor Coin Icon", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var iconRt = (RectTransform)iconGo.transform;
        iconRt.SetParent(rowRt, false);
        iconRt.sizeDelta = new Vector2(iconSize, iconSize);
        var img = iconGo.GetComponent<Image>();
        img.sprite = AssetDatabase.LoadAssetAtPath<Sprite>(NoorCoinSpritePath);
        img.raycastTarget = false;
        img.preserveAspect = true;

        var textGo = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI),
                                    typeof(ContentSizeFitter));
        var textRt = (RectTransform)textGo.transform;
        textRt.SetParent(rowRt, false);
        textRt.sizeDelta = new Vector2(0f, box.y);

        var fitter = textGo.GetComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        fitter.verticalFit = ContentSizeFitter.FitMode.Unconstrained;

        var t = textGo.GetComponent<TextMeshProUGUI>();
        if (_font != null) t.font = _font;
        t.fontSize = fontSize;
        t.color = Gold;
        t.alignment = TextAlignmentOptions.MidlineLeft;
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.raycastTarget = false;
        return t;
    }

    private static Button WideButton(RectTransform parent, string name, string sprite, float x, float fromTop,
                                     Vector2 size, string label)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        PlaceFromTop(rt, x, fromTop, size);

        var img = go.GetComponent<Image>();
        img.sprite = Kit(sprite);
        img.type = Image.Type.Sliced;

        var b = go.GetComponent<Button>();
        b.targetGraphic = img;

        TMP_Text t = Centred(rt, "Label", 22f, size - new Vector2(24f, 10f), Cream);
        t.text = label;
        t.textWrappingMode = TextWrappingModes.Normal;
        return b;
    }

    private static Button CircleButton(RectTransform parent, string name, string sprite, float x, float fromTop,
                                       float diameter, string glyph)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        PlaceFromTop(rt, x, fromTop, new Vector2(diameter, diameter));

        var img = go.GetComponent<Image>();
        img.sprite = Kit(sprite);

        var b = go.GetComponent<Button>();
        b.targetGraphic = img;

        TMP_Text t = Centred(rt, "Glyph", diameter * 0.42f, new Vector2(diameter, diameter), Cream);
        t.text = glyph;
        return b;
    }

    private static void Icon(RectTransform parent, string name, string sprite, float size)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = Vector2.zero;
        rt.sizeDelta = new Vector2(size, size);
        var img = go.GetComponent<Image>();
        img.sprite = Kit(sprite);
        img.raycastTarget = false;
        img.preserveAspect = true;
    }

    private static TMP_Text Text(RectTransform parent, string name, float size, float x, float fromTop,
                                 Vector2 box, Color color)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        PlaceFromTop(rt, x, fromTop, box);

        var t = go.GetComponent<TextMeshProUGUI>();
        if (_font != null) t.font = _font;
        t.fontSize = size;
        t.color = color;
        t.alignment = TextAlignmentOptions.Center;
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.raycastTarget = false;
        return t;
    }

    // ─── Assets ────────────────────────────────────────────────────────────────

    private static Material EnsureMaterial(string path)
    {
        Shader shader = Shader.Find(ShaderName);
        if (shader == null)
        {
            Debug.LogError($"[Roads] Shader '{ShaderName}' not found. It should be at {TileFolder}/RoadPavingOverlay.shader.");
            return null;
        }

        Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(shader);
            AssetDatabase.CreateAsset(mat, path);
        }
        mat.shader = shader;
        mat.SetColor("_BaseColor", Color.white);
        mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        EditorUtility.SetDirty(mat);
        return mat;
    }

    private static Sprite Kit(string file) =>
        AssetDatabase.LoadAssetAtPath<Sprite>($"{KitFolder}/{file}.png");

    private static void Set(SerializedObject so, string field, Object value)
    {
        SerializedProperty p = so.FindProperty(field);
        if (p != null) p.objectReferenceValue = value;
        else Debug.LogWarning($"[Roads] No serialized field '{field}' on {so.targetObject.GetType().Name}.");
    }

    /// <summary>
    /// Puts a box <paramref name="fromTop"/> pixels below its parent's top edge, centred on
    /// <paramref name="x"/>. Anchoring to the top means a row's position is the one number that
    /// matters, and stays right whatever the parent's height becomes.
    /// </summary>
    private static void PlaceFromTop(RectTransform rt, float x, float fromTop, Vector2 size)
    {
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 1f);
        rt.pivot = new Vector2(0.5f, 1f);
        rt.sizeDelta = size;
        rt.anchoredPosition = new Vector2(x, -fromTop);
    }

    /// <summary>A label centred on its parent - a button's own caption, rather than a panel row.</summary>
    private static TMP_Text Centred(RectTransform parent, string name, float size, Vector2 box, Color color)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = Vector2.zero;
        rt.sizeDelta = box;

        var t = go.GetComponent<TextMeshProUGUI>();
        if (_font != null) t.font = _font;
        t.fontSize = size;
        t.color = color;
        t.alignment = TextAlignmentOptions.Center;
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.raycastTarget = false;
        return t;
    }

    private static void Stretch(RectTransform rt)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
    }

    private static void DestroyChild(Transform parent, string name)
    {
        Transform t = parent.Find(name);
        if (t != null) Undo.DestroyObjectImmediate(t.gameObject);
    }
}
