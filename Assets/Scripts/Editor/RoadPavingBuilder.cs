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
    private const float PanelWidth = 780f;
    private const float PanelHeight = 435f;
    private const float ContentTop = 164f;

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

        GameObject panel = BuildPanel(popUp, out RoadPavingUI ui);
        Button open = BuildOpenButton(buttons);

        WireUI(ui, controller, panel, open);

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

        var root = new GameObject("Road Paving Panel", typeof(RectTransform), typeof(CanvasRenderer),
                                  typeof(Image));
        var rt = (RectTransform)root.transform;
        rt.SetParent(hostRt, false);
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
        TMP_Text status = Text(rt, "Status", 19f, 0f, 126f, new Vector2(660f, 28f), Muted);

        // Tucked into the top-right corner, clear of the title (280 either side of centre) and of the
        // hint below it (300 either side).
        Button close = CircleButton(rt, "Close", "jg_btn_circle_clay", 345f, 18f, 50f, "X");

        // Step 1 — choose a stone
        var choose = Group(rt, "Choose Step");
        // Sat in the middle of the space below the hint, rather than against the top of it: this step
        // has one row where the laying step has three, and hugging the top left the panel bottom-heavy.
        var tray = Row(choose, "Tile Tray", ContentTop + 26f, new Vector2(720f, 130f));
        Button tileTemplate = TileCard(tray);

        // Step 2 — lay it. Four rows: stone/cost, color swatches, Lay/Undo, and Change stone.
        var lay = Group(rt, "Lay Step");
        Button rotL = CircleButton(lay, "Rotate Left", "jg_btn_circle_sage", -300f, ContentTop, 54f, "<");
        TMP_Text tileName = Text(lay, "Tile Name", 24f, -60f, ContentTop + 8f, new Vector2(340f, 36f), Cream);
        TMP_Text cost = CostRow(lay, "Cost", 26f, 28f, 175f, ContentTop + 8f, new Vector2(140f, 36f));
        Button rotR = CircleButton(lay, "Rotate Right", "jg_btn_circle_sage", 300f, ContentTop, 54f, ">");

        var colorTray = Row(lay, "Color Tray", ContentTop + 60f, new Vector2(720f, 44f));
        colorTray.GetComponent<HorizontalLayoutGroup>().spacing = 8f;
        Button colorTemplate = ColorSwatchTemplate(colorTray);

        Button layBtn = WideButton(lay, "Lay", "jg_btn_green", -107f, ContentTop + 114f, new Vector2(224f, 68f), "Lay");
        Button undo = WideButton(lay, "Undo", "jg_btn_sage", 124f, ContentTop + 118f, new Vector2(190f, 60f), "Undo");

        Button change = WideButton(lay, "Change Tile", "jg_btn_sage", 0f, ContentTop + 196f,
                                   new Vector2(300f, 50f), "Change stone");

        var so = new SerializedObject(ui);
        Set(so, "panelRoot", root);
        Set(so, "closeButton", close);
        Set(so, "stepTitle", title);
        Set(so, "stepHint", hint);
        Set(so, "statusText", status);

        Set(so, "chooseGroup", choose.gameObject);
        Set(so, "tileTray", tray);
        Set(so, "tileButtonTemplate", tileTemplate);

        Set(so, "layGroup", lay.gameObject);
        Set(so, "colorTray", colorTray);
        Set(so, "colorButtonTemplate", colorTemplate);
        Set(so, "layButton", layBtn);
        Set(so, "undoButton", undo);
        Set(so, "rotateLeftButton", rotL);
        Set(so, "rotateRightButton", rotR);
        Set(so, "changeTileButton", change);
        Set(so, "tileReadout", tileName);
        Set(so, "costReadout", cost);
        so.ApplyModifiedProperties();

        // The panel opens on the stone tray, so that is the step left switched on. Without this both
        // steps sit active in the saved scene and anything that shows the panel without running the
        // UI's refresh first — a design capture, say — draws them on top of each other.
        choose.gameObject.SetActive(true);
        lay.gameObject.SetActive(false);

        root.SetActive(false);
        Undo.RegisterCreatedObjectUndo(host, "Add Road Paving");
        return root;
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

    private static void WireUI(RoadPavingUI ui, RoadPavingController controller, GameObject panel, Button open)
    {
        var so = new SerializedObject(ui);
        Set(so, "controller", controller);
        Set(so, "panelRoot", panel);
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

    private static RectTransform Row(RectTransform parent, string name, float fromTop, Vector2 size)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(HorizontalLayoutGroup));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        PlaceFromTop(rt, 0f, fromTop, size);

        var layout = go.GetComponent<HorizontalLayoutGroup>();
        layout.spacing = 12f;
        layout.childAlignment = TextAnchor.MiddleCenter;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;
        layout.childControlWidth = false;
        layout.childControlHeight = false;
        return rt;
    }

    /// <summary>The template one tile card is cloned from. Left inactive; the UI clones it per tile.</summary>
    private static Button TileCard(RectTransform tray)
    {
        var go = new GameObject("Tile Card Template", typeof(RectTransform), typeof(CanvasRenderer),
                                typeof(Image), typeof(Button));
        var rt = (RectTransform)go.transform;
        rt.SetParent(tray, false);
        rt.sizeDelta = new Vector2(132f, 118f);

        var img = go.GetComponent<Image>();
        img.sprite = Kit("jg_card_sage");
        img.type = Image.Type.Sliced;

        var button = go.GetComponent<Button>();
        button.targetGraphic = img;

        // The UI fills these in order: the first label is the stone's name, the second its price.
        TMP_Text name = Text(rt, "Name", 19f, 0f, 10f, new Vector2(124f, 48f), Cream);
        name.textWrappingMode = TextWrappingModes.Normal;
        // Grows downward into the gap above the price rather than spilling over the card's top edge,
        // which is what a centred two-line name did to the longest of them.
        name.alignment = TextAlignmentOptions.Top;
        CostRow(rt, "Cost", 22f, 24f, 0f, 74f, new Vector2(124f, 30f));

        go.SetActive(false);
        return button;
    }

    /// <summary>Template for one color swatch button in the lay step. Left inactive; cloned per swatch.</summary>
    private static Button ColorSwatchTemplate(RectTransform tray)
    {
        var go = new GameObject("Color Swatch Template", typeof(RectTransform), typeof(CanvasRenderer),
                                typeof(Image), typeof(Button));
        var rt = (RectTransform)go.transform;
        rt.SetParent(tray, false);
        rt.sizeDelta = new Vector2(38f, 38f);

        var img = go.GetComponent<Image>();
        img.sprite = Kit("jg_btn_circle_sage");

        var button = go.GetComponent<Button>();
        button.targetGraphic = img;

        TMP_Text label = Centred(rt, "Label", 12f, new Vector2(38f, 38f), Cream);
        label.text = string.Empty;

        go.SetActive(false);
        return button;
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
