using System.IO;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

/// <summary>
/// Builds the riding extras into the open scene, in the game's existing UI style:
/// <list type="bullet">
/// <item><b>Altitude Stick</b> — the pegasus's up/down control: the movement joystick's dial with only
/// its up and down arrows, and its teal knob, in the bottom-right corner as the joystick's mirror.</item>
/// <item><b>Ride Prompt Panel</b> — the popup for ride ads, Auto Travel and the Orb Run, copied from the
/// treasure-box confirmation panel so it matches the other popups.</item>
/// <item><b>Orb Run HUD</b> — the prize on offer, orbs collected and time left, top centre, on a deep
/// ribbon.</item>
/// <item><b>Orb Collect Burst</b> — the firework an orb bursts into: motes, a ring and a flash.</item>
/// <item><b>Orb Run Edge Glow</b> — the full-screen edge gradient that flashes on every pick-up.</item>
/// <item><b>Orb Run Start Button</b> — the corner button beside Pave Path that starts a run.</item>
/// <item><b>Jungle Orb</b> prefab — the question-mark orb's glow without the question mark.</item>
/// <item>Portrait icons of the camel, pegasus and orb, rendered from their prefabs.</item>
/// <item><b>Ride Features</b> — the scene object holding <see cref="RideFeatures"/> and
/// <see cref="JungleOrbRun"/>, wired to all of the above.</item>
/// </list>
/// Safe to re-run: everything it made before is replaced. Save the scene afterwards.
/// </summary>
public static class RideFeaturesBuilder
{
    private const string UiFolder = "Assets/2D Assets/UI/UI Elements";
    private const string KitFolder = "Assets/2D Assets/UI/Jannah UI Kit";
    private const string IconFolder = "Assets/2D Assets/UI/Ride Icons";
    private const string OrbPrefabPath = "Assets/Prefabs/Jungle Orb.prefab";
    private const string QuestionOrbPath = "Assets/Prefabs/Question Mark Orb.prefab";
    private const string TreasurePanelPath = "Assets/Prefabs/UI/Tresure Box Open Confirmation Panel.prefab";
    private const string CamelPrefabPath = "Assets/3D Assets/Camel ypdate/Camel.prefab";
    private const string PegasusPrefabPath = "Assets/3D Assets/Unity_Export_Pegasus/Pegasus.prefab";
    private const string VfxFolder = "Assets/2D Assets/VFX";
    private const string MaterialFolder = "Assets/Materials";
    private const string FontPath = "Assets/Packs and Plugins/GUI-CasualFantasy/ResourcesData/Fonts/TMP_LINESeedSans.asset";

    private static readonly Color Cream = new Color32(0xFA, 0xF6, 0xEE, 0xFF);
    private static readonly Color Gold = new Color32(0xD4, 0xA5, 0x50, 0xFF);

    [MenuItem("Jannah/Animals/Build Ride Features")]
    public static void Build()
    {
        GameObject allCanvas = GameObject.Find("All Canvas");
        if (allCanvas == null)
        {
            Debug.LogError("[RideFeaturesBuilder] 'All Canvas' not found — open the Jannah Garden scene first.");
            return;
        }

        ConfigureSprite(UiFolder + "/VerticalAxis_Outline.png", UiFolder + "/AllAxis_Outline.png");

        GameObject orbPrefab = BuildOrbPrefab();
        Sprite camelIcon = RenderIcon(CamelPrefabPath, "Ride_Camel", "Idle_01", 0.3f, 35f);
        Sprite pegasusIcon = RenderIcon(PegasusPrefabPath, "Ride_Pegasus", null, 0f, 35f); // rest pose: the spread-wing idle clipped off the frame
        Sprite orbIcon = RenderIcon(OrbPrefabPath, "Ride_Orb", null, 0f, 10f);
        Sprite coinIcon = AssetDatabase.LoadAssetAtPath<Sprite>(UiFolder + "/jg_noor_coin_fly.png");

        Transform popUp = allCanvas.transform.Find("Pop Up Canvas");
        Transform buttons = allCanvas.transform.Find("Interactable Button Canvas");
        Transform hud = allCanvas.transform.Find("The Dynamic HUD Canvas");

        RidePromptPanel panel = BuildPromptPanel(popUp);
        AltitudeStick stick = BuildAltitudeStick(buttons);
        OrbHud orbHud = BuildOrbHud(hud, orbIcon, coinIcon);
        BuildEdgeGlow(hud);
        Button startButton = BuildStartButton(buttons, orbIcon);

        GameObject managers = GameObject.Find("All Managing Scripts");
        Transform parent = managers != null ? managers.transform : null;
        GameObject hub = FindOrCreate(parent, "Ride Features");

        RideFeatures features = GetOrAdd<RideFeatures>(hub);
        features.promptPanel = panel;
        features.altitudeStick = stick;
        features.camelIcon = camelIcon;
        features.pegasusIcon = pegasusIcon;
        features.orbIcon = orbIcon;
        features.coinIcon = coinIcon;

        JungleOrbRun run = GetOrAdd<JungleOrbRun>(hub);
        run.orbPrefab = orbPrefab;
        run.hud = orbHud.Root;
        run.countText = orbHud.Count;
        run.timerText = orbHud.Timer;
        run.rewardText = orbHud.Reward;
        run.rewardNote = orbHud.RewardNote;

        BuildBurst(hub);

        // The watcher lives here, not on the button: the button is off most of the game, and an object
        // that is off runs no code, so it could never switch itself back on.
        OrbRunStartButton starter = GetOrAdd<OrbRunStartButton>(hub);
        starter.button = startButton;
        EditorUtility.SetDirty(starter);

        EditorUtility.SetDirty(features);
        EditorUtility.SetDirty(run);
        EditorSceneManager.MarkSceneDirty(hub.scene);
        AssetDatabase.SaveAssets();
        Debug.Log("[RideFeaturesBuilder] Built the altitude stick, ride prompt panel, Orb Run HUD and start button, the collect burst and edge glow, the Jungle Orb and the icons. Save the scene.");
    }

    // ─── Altitude stick ─────────────────────────────────────────────────────────

    private static AltitudeStick BuildAltitudeStick(Transform canvas)
    {
        DestroyChild(canvas, "Altitude Stick");

        var root = new GameObject("Altitude Stick", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var rt = (RectTransform)root.transform;
        rt.SetParent(canvas, false);
        // The joystick's dial rests 256 in from the bottom-left corner; this mirrors it on the right,
        // nudged in and up to keep clear of the action buttons' column.
        rt.anchorMin = rt.anchorMax = new Vector2(1f, 0f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(240f, 240f);
        rt.anchoredPosition = new Vector2(-300f, 250f);

        var bg = root.GetComponent<Image>();
        bg.sprite = AssetDatabase.LoadAssetAtPath<Sprite>(UiFolder + "/VerticalAxis_Outline.png");
        bg.raycastTarget = true;

        var handle = new GameObject("Handle", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var hrt = (RectTransform)handle.transform;
        hrt.SetParent(rt, false);
        hrt.anchorMin = hrt.anchorMax = hrt.pivot = new Vector2(0.5f, 0.5f);
        hrt.sizeDelta = new Vector2(116f, 116f);
        var himg = handle.GetComponent<Image>();
        himg.sprite = AssetDatabase.LoadAssetAtPath<Sprite>(UiFolder + "/Handle_Plain.png");
        himg.raycastTarget = false;

        var stick = root.AddComponent<AltitudeStick>();
        stick.background = rt;
        stick.handle = hrt;

        root.SetActive(false);
        return stick;
    }

    // ─── Prompt panel ───────────────────────────────────────────────────────────

    private static RidePromptPanel BuildPromptPanel(Transform popUpCanvas)
    {
        DestroyChild(popUpCanvas, "Ride Prompt Panel");

        var source = AssetDatabase.LoadAssetAtPath<GameObject>(TreasurePanelPath);
        var root = (GameObject)PrefabUtility.InstantiatePrefab(source, popUpCanvas);
        PrefabUtility.UnpackPrefabInstance(root, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        root.name = "Ride Prompt Panel";
        root.transform.SetAsLastSibling();

        Object.DestroyImmediate(root.GetComponent<TreasureBoxConfirmationPanel>());

        Transform window = root.transform.Find("BG Image");
        Transform content = window.Find("Content");

        Transform rarity = window.Find("Rarity BG");
        if (rarity != null) Object.DestroyImmediate(rarity.gameObject);

        TMP_Text title = window.Find("Name BG").GetComponentInChildren<TMP_Text>(true);
        Transform description = window.Find("Descriptiopn BG");
        TMP_Text[] texts = description.GetComponentsInChildren<TMP_Text>(true);
        TMP_Text body = texts.First(t => !t.name.StartsWith("Ads"));
        TMP_Text note = texts.First(t => t.name.StartsWith("Ads"));

        // Room under the title ribbon, which overlaps the top of the description box.
        var column = description.GetComponent<VerticalLayoutGroup>();
        if (column != null) column.padding.top = Mathf.Max(column.padding.top, 34);

        body.fontStyle = FontStyles.Normal;
        body.fontSize = 30f;
        body.textWrappingMode = TextWrappingModes.Normal;
        note.textWrappingMode = TextWrappingModes.Normal;

        Button primary = content.Find("Buttons/Watch Ad Button").GetComponent<Button>();
        Button secondary = content.Find("Buttons/Subscribe Button").GetComponent<Button>();
        Button close = content.GetComponentsInChildren<Button>(true).First(b => b.name.StartsWith("Close"));
        primary.name = "Primary Button";
        secondary.name = "Secondary Button";
        TMP_Text primaryLabel = primary.GetComponentInChildren<TMP_Text>(true);
        TMP_Text secondaryLabel = secondary.GetComponentInChildren<TMP_Text>(true);

        // Texts are filled in per use; leftover keys would overwrite them on a language change.
        foreach (TMP_Text t in new[] { title, body, note, primaryLabel, secondaryLabel })
        {
            var localized = t.GetComponent<LocalizedText>();
            if (localized != null) Object.DestroyImmediate(localized);
        }

        foreach (Button b in new[] { primary, secondary, close }) ClearPersistent(b);

        // The TV on the primary button, as on the Open button, when it plays an ad.
        var adIcon = new GameObject("Ad Icon", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var art = (RectTransform)adIcon.transform;
        art.SetParent(primary.transform, false);
        art.anchorMin = art.anchorMax = new Vector2(0f, 0.5f);
        art.pivot = new Vector2(0.5f, 0.5f);
        art.anchoredPosition = new Vector2(38f, 4f);
        art.sizeDelta = new Vector2(46f, 46f);
        var adImage = adIcon.GetComponent<Image>();
        adImage.sprite = AssetDatabase.LoadAssetAtPath<Sprite>(UiFolder + "/icon_tv.png");
        adImage.preserveAspect = true;
        adImage.raycastTarget = false;
        var plr = (RectTransform)primaryLabel.transform;
        plr.offsetMin = new Vector2(plr.offsetMin.x + 34f, plr.offsetMin.y);

        // A little more room for the two buttons' longer labels ("Ride Now", "Collect 100").
        foreach (Button b in new[] { primary, secondary })
        {
            var brt = (RectTransform)b.transform;
            brt.sizeDelta = new Vector2(280f, brt.sizeDelta.y);
            var le = b.GetComponent<LayoutElement>();
            if (le != null) { le.preferredWidth = 280f; le.minWidth = 280f; }
        }

        Image icon = content.Find("Item Icon Image BG/Item Icon Image").GetComponent<Image>();
        icon.preserveAspect = true;

        var panel = root.AddComponent<RidePromptPanel>();
        panel.dim = root.transform.Find("Dark BG Image").gameObject;
        panel.window = window.gameObject;
        panel.titleText = title;
        panel.bodyText = body;
        panel.noteText = note;
        panel.icon = icon;
        panel.primaryButton = primary;
        panel.primaryLabel = primaryLabel;
        panel.primaryAdIcon = adIcon;
        panel.secondaryButton = secondary;
        panel.secondaryLabel = secondaryLabel;
        panel.closeButton = close;

        panel.dim.SetActive(false);
        window.gameObject.SetActive(false);
        return panel;
    }

    private static void ClearPersistent(Button button)
    {
        for (int i = button.onClick.GetPersistentEventCount() - 1; i >= 0; i--)
        {
            UnityEventTools.RemovePersistentListener(button.onClick, i);
        }
    }

    // ─── Orb Run HUD ────────────────────────────────────────────────────────────

    /// <summary>The pieces of the Orb Run HUD the run drives.</summary>
    private readonly struct OrbHud
    {
        public readonly GameObject Root;
        public readonly TMP_Text Count, Timer, Reward, RewardNote;

        public OrbHud(GameObject root, TMP_Text count, TMP_Text timer, TMP_Text reward, TMP_Text rewardNote)
        {
            Root = root; Count = count; Timer = timer; Reward = reward; RewardNote = rewardNote;
        }
    }

    /// <summary>
    /// The HUD along the top of the screen while a run is on: the prize on a ribbon of its own, with the
    /// orbs collected and the time left under it.
    ///
    /// <para>The prize sits above rather than beside the count because it is the one line that never
    /// changes during a run — it is the reason the player is running, and it stays legible while the two
    /// numbers under it tick.</para>
    /// </summary>
    private static OrbHud BuildOrbHud(Transform canvas, Sprite orbIcon, Sprite coinIcon)
    {
        DestroyChild(canvas, "Orb Run HUD");
        var font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(FontPath);

        var root = new GameObject("Orb Run HUD", typeof(RectTransform));
        var rt = (RectTransform)root.transform;
        rt.SetParent(canvas, false);
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 1f);
        rt.pivot = new Vector2(0.5f, 1f);
        rt.anchoredPosition = new Vector2(0f, -28f);
        rt.sizeDelta = new Vector2(460f, 206f);

        // ── Prize ribbon ──
        var prize = new GameObject("Prize", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var prt = (RectTransform)prize.transform;
        prt.SetParent(rt, false);
        prt.anchorMin = prt.anchorMax = new Vector2(0.5f, 1f);
        prt.pivot = new Vector2(0.5f, 1f);
        prt.anchoredPosition = Vector2.zero;
        prt.sizeDelta = new Vector2(400f, 96f);
        var pbg = prize.GetComponent<Image>();
        pbg.sprite = AssetDatabase.LoadAssetAtPath<Sprite>(KitFolder + "/jg_ribbon_deep.png");
        pbg.type = Image.Type.Sliced;
        pbg.raycastTarget = false;

        var coin = new GameObject("Coin Icon", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var crt = (RectTransform)coin.transform;
        crt.SetParent(prt, false);
        crt.anchorMin = crt.anchorMax = crt.pivot = new Vector2(0.5f, 0.5f);
        crt.anchoredPosition = new Vector2(-70f, 14f);
        crt.sizeDelta = new Vector2(60f, 60f);
        var cimg = coin.GetComponent<Image>();
        cimg.sprite = coinIcon;
        cimg.preserveAspect = true;
        cimg.raycastTarget = false;

        // Coin then figure, as a centred pair: the icon ends at -40 and the figure starts at -25.
        TMP_Text reward = MakeText(prt, "Reward Text", font, 40f, new Vector2(75f, 14f), new Vector2(200f, 56f), Gold);
        reward.alignment = TextAlignmentOptions.Left;
        TMP_Text rewardNote = MakeText(prt, "Reward Note", font, 24f, new Vector2(0f, -28f), new Vector2(380f, 34f),
                                       new Color(Cream.r, Cream.g, Cream.b, 0.75f));

        // ── Count and clock ──
        var bar = new GameObject("Progress", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var brt = (RectTransform)bar.transform;
        brt.SetParent(rt, false);
        brt.anchorMin = brt.anchorMax = new Vector2(0.5f, 1f);
        brt.pivot = new Vector2(0.5f, 1f);
        brt.anchoredPosition = new Vector2(0f, -106f);
        brt.sizeDelta = new Vector2(460f, 100f);
        var bg = bar.GetComponent<Image>();
        bg.sprite = AssetDatabase.LoadAssetAtPath<Sprite>(KitFolder + "/jg_ribbon_deep.png");
        bg.type = Image.Type.Sliced;
        bg.raycastTarget = false;

        var icon = new GameObject("Orb Icon", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var irt = (RectTransform)icon.transform;
        irt.SetParent(brt, false);
        irt.anchorMin = irt.anchorMax = irt.pivot = new Vector2(0.5f, 0.5f);
        irt.anchoredPosition = new Vector2(-165f, 2f);
        irt.sizeDelta = new Vector2(78f, 78f);
        var iimg = icon.GetComponent<Image>();
        iimg.sprite = orbIcon;
        iimg.preserveAspect = true;
        iimg.raycastTarget = false;

        TMP_Text count = MakeText(brt, "Count Text", font, 44f, new Vector2(-45f, 4f), new Vector2(170f, 70f), Cream);
        var divider = new GameObject("Divider", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var drt = (RectTransform)divider.transform;
        drt.SetParent(brt, false);
        drt.anchorMin = drt.anchorMax = drt.pivot = new Vector2(0.5f, 0.5f);
        drt.anchoredPosition = new Vector2(50f, 2f);
        drt.sizeDelta = new Vector2(3f, 50f);
        divider.GetComponent<Image>().color = new Color(Gold.r, Gold.g, Gold.b, 0.8f);
        divider.GetComponent<Image>().raycastTarget = false;
        TMP_Text timer = MakeText(brt, "Timer Text", font, 40f, new Vector2(135f, 4f), new Vector2(150f, 70f), Cream);

        LocalizedRendering.SetPlainText(count, "0 / 10");
        LocalizedRendering.SetPlainText(timer, "4:00");
        LocalizedRendering.SetPlainText(reward, "50");
        LocalizedRendering.SetPlainText(rewardNote, "Double it with an ad");

        root.SetActive(false);
        return new OrbHud(root, count, timer, reward, rewardNote);
    }

    private static TMP_Text MakeText(RectTransform parent, string name, TMP_FontAsset font, float size,
                                     Vector2 pos, Vector2 box, Color color)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = pos;
        rt.sizeDelta = box;
        var t = go.GetComponent<TextMeshProUGUI>();
        if (font != null) t.font = font;
        t.fontSize = size;
        t.color = color;
        t.alignment = TextAlignmentOptions.Center;
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.raycastTarget = false;
        return t;
    }

    // ─── Edge glow ──────────────────────────────────────────────────────────────

    /// <summary>
    /// The full-screen edge gradient an Orb Run flashes. It is drawn last in the HUD canvas so it sits
    /// over the numbers, and never hit-tested, so it cannot swallow a tap.
    /// </summary>
    private static void BuildEdgeGlow(Transform canvas)
    {
        DestroyChild(canvas, "Orb Run Edge Glow");

        var go = new GameObject("Orb Run Edge Glow", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        var rt = (RectTransform)go.transform;
        rt.SetParent(canvas, false);
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = rt.offsetMax = Vector2.zero;
        rt.SetAsLastSibling();

        var img = go.GetComponent<Image>();
        img.sprite = EdgeGradientSprite();
        img.type = Image.Type.Simple;
        img.raycastTarget = false;
        img.color = new Color(1f, 1f, 1f, 0f);
        img.enabled = false;

        var glow = go.AddComponent<OrbRunEdgeGlow>();
        glow.image = img;
    }

    /// <summary>
    /// A white square that is opaque at the frame and clear in the middle, so tinting the image tints
    /// the edge of the screen. Written once and reused.
    /// </summary>
    private static Sprite EdgeGradientSprite()
    {
        string path = VfxFolder + "/jg_edge_glow.png";
        var existing = AssetDatabase.LoadAssetAtPath<Sprite>(path);
        if (existing != null) return existing;

        EnsureFolder(VfxFolder);

        const int size = 256;
        // How far in from the edge the glow reaches, as a fraction of the shorter side.
        const float reach = 0.3f;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float u = (x + 0.5f) / size, v = (y + 0.5f) / size;
                // Distance to the nearest edge, 0 at the frame and 0.5 in the middle.
                float edge = Mathf.Min(Mathf.Min(u, 1f - u), Mathf.Min(v, 1f - v));
                float t = Mathf.Clamp01(1f - edge / reach);
                // Squared so the glow hugs the frame instead of washing across the screen.
                byte a = (byte)Mathf.RoundToInt(t * t * 255f);
                pixels[y * size + x] = new Color32(255, 255, 255, a);
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply();
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);

        AssetDatabase.ImportAsset(path);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.textureType = TextureImporterType.Sprite;
        importer.spriteImportMode = SpriteImportMode.Single;
        importer.alphaIsTransparency = true;
        importer.mipmapEnabled = false;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.maxTextureSize = 256;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Sprite>(path);
    }

    // ─── Start button ───────────────────────────────────────────────────────────

    /// <summary>
    /// The Orb Run button, placed in the corner beside Pave Path by copying that button, so it carries
    /// the same art, size and anchoring however the canvas is scaled — only its x shifts, by one button
    /// width plus the gap the paving button itself leaves against the shop.
    /// </summary>
    private static Button BuildStartButton(Transform buttons, Sprite orbIcon)
    {
        RectTransform pave = FindInScene("Pave Path Button");
        Transform parent = pave != null ? pave.parent : buttons;
        DestroyChild(parent, "Orb Run Start Button");
        DestroyChild(buttons, "Orb Run Start Button");

        if (pave == null)
        {
            Debug.LogWarning("[RideFeaturesBuilder] No 'Pave Path Button' in the scene — run " +
                             "Jannah > Roads > Build Road Paving first, then this again, so the Orb Run " +
                             "button can be placed beside it.");
            return null;
        }

        var clone = (GameObject)Object.Instantiate(pave.gameObject, parent);
        clone.name = "Orb Run Start Button";
        var rt = (RectTransform)clone.transform;
        Vector2 size = pave.rect.size;
        rt.anchoredPosition = pave.anchoredPosition - new Vector2(size.x + 20f, 0f);
        rt.SetSiblingIndex(pave.GetSiblingIndex());

        // The copy must not inherit the paving panel's wiring, or opening the Orb Run would also open
        // the stone tray.
        var button = clone.GetComponent<Button>();
        if (button != null) ClearPersistent(button);

        Transform icon = clone.transform.Find("Icon");
        if (icon != null && icon.TryGetComponent(out Image iconImage) && orbIcon != null)
        {
            iconImage.sprite = orbIcon;
            iconImage.preserveAspect = true;
        }

        clone.SetActive(false);
        return button;
    }

    // ─── Collect burst ──────────────────────────────────────────────────────────

    /// <summary>
    /// The firework an orb bursts into. Two world-space systems that never play on their own — the run
    /// moves them to the burst point and emits — plus a light that flashes with them. Nothing here is
    /// instantiated per burst, so a full field costs no allocation.
    /// </summary>
    private static void BuildBurst(GameObject hub)
    {
        DestroyChild(hub.transform, "Orb Collect Burst");

        var root = new GameObject("Orb Collect Burst");
        root.transform.SetParent(hub.transform, false);

        Material moteMaterial = BurstMaterial("Orb Burst Mote", DotSprite());
        Material ringMaterial = BurstMaterial("Orb Burst Ring", RingSprite());

        ParticleSystem motes = BurstSystem(root.transform, "Motes", moteMaterial);
        ParticleSystem.MainModule m = motes.main;
        m.startLifetime = new ParticleSystem.MinMaxCurve(0.45f, 0.75f);
        m.startSpeed = new ParticleSystem.MinMaxCurve(3.5f, 7f);
        m.startSize = new ParticleSystem.MinMaxCurve(0.14f, 0.3f);
        m.gravityModifier = 0.35f;
        m.startColor = new ParticleSystem.MinMaxGradient(
            new Color(1f, 0.87f, 0.48f), new Color(0.47f, 0.93f, 0.74f));
        m.maxParticles = 400;

        // Thrown out as a cone along the blast, so the burst reads as the orb carrying on forward.
        ParticleSystem.ShapeModule shape = motes.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 55f;
        shape.radius = 0.12f;

        ParticleSystem.LimitVelocityOverLifetimeModule drag = motes.limitVelocityOverLifetime;
        drag.enabled = true;
        drag.dampen = 0.22f;

        ParticleSystem.SizeOverLifetimeModule moteSize = motes.sizeOverLifetime;
        moteSize.enabled = true;
        moteSize.size = new ParticleSystem.MinMaxCurve(1f, Shrink());

        ParticleSystem.ColorOverLifetimeModule moteFade = motes.colorOverLifetime;
        moteFade.enabled = true;
        moteFade.color = new ParticleSystem.MinMaxGradient(FadeOut());

        ParticleSystem ring = BurstSystem(root.transform, "Ring", ringMaterial);
        ParticleSystem.MainModule rm = ring.main;
        rm.startLifetime = 0.4f;
        rm.startSpeed = 0f;
        rm.startSize = 0.6f;
        rm.gravityModifier = 0f;
        rm.startColor = new Color(0.86f, 0.98f, 0.88f);
        rm.maxParticles = 16;

        ParticleSystem.SizeOverLifetimeModule ringSize = ring.sizeOverLifetime;
        ringSize.enabled = true;
        ringSize.size = new ParticleSystem.MinMaxCurve(5f, Grow());

        ParticleSystem.ColorOverLifetimeModule ringFade = ring.colorOverLifetime;
        ringFade.enabled = true;
        ringFade.color = new ParticleSystem.MinMaxGradient(FadeOut());

        var lightGo = new GameObject("Flash");
        lightGo.transform.SetParent(root.transform, false);
        var light = lightGo.AddComponent<Light>();
        light.type = LightType.Point;
        light.range = 9f;
        light.color = new Color(1f, 0.9f, 0.6f);
        light.shadows = LightShadows.None;
        light.enabled = false;

        var burst = root.AddComponent<OrbCollectBurst>();
        burst.motes = motes;
        burst.ring = ring;
        burst.flash = light;
    }

    /// <summary>A system that sits still and waits to be emitted from.</summary>
    private static ParticleSystem BurstSystem(Transform parent, string name, Material material)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var ps = go.AddComponent<ParticleSystem>();

        ParticleSystem.MainModule main = ps.main;
        main.loop = false;
        main.playOnAwake = false;
        // World space: a burst that has gone off stays where it went off, even though the system itself
        // is moved to the next orb straight afterwards.
        main.simulationSpace = ParticleSystemSimulationSpace.World;

        ParticleSystem.EmissionModule emission = ps.emission;
        emission.enabled = false;

        var renderer = go.GetComponent<ParticleSystemRenderer>();
        renderer.renderMode = ParticleSystemRenderMode.Billboard;
        renderer.sharedMaterial = material;
        renderer.alignment = ParticleSystemRenderSpace.View;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.sortingOrder = 10;
        return ps;
    }

    private static AnimationCurve Shrink() =>
        new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(0.35f, 0.9f), new Keyframe(1f, 0f));

    private static AnimationCurve Grow() =>
        new AnimationCurve(new Keyframe(0f, 0.15f), new Keyframe(1f, 1f));

    private static Gradient FadeOut()
    {
        var g = new Gradient();
        g.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.85f, 0.45f), new GradientAlphaKey(0f, 1f) });
        return g;
    }

    /// <summary>
    /// An additive unlit particle material. Additive and unlit on purpose: the garden's phone render
    /// path has no depth texture, so soft particles are off and nothing here may want one.
    /// </summary>
    private static Material BurstMaterial(string name, Sprite sprite)
    {
        EnsureFolder(MaterialFolder);
        string path = MaterialFolder + "/" + name + ".mat";

        Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
        if (shader == null) shader = Shader.Find("Sprites/Default");

        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            material = new Material(shader);
            AssetDatabase.CreateAsset(material, path);
        }
        material.shader = shader;

        if (sprite != null) material.mainTexture = sprite.texture;
        if (material.HasProperty("_BaseMap") && sprite != null) material.SetTexture("_BaseMap", sprite.texture);
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", Color.white);

        // Transparent + additive, depth-write off, soft particles off.
        if (material.HasProperty("_Surface")) material.SetFloat("_Surface", 1f);
        if (material.HasProperty("_Blend")) material.SetFloat("_Blend", 1f);
        if (material.HasProperty("_SrcBlend")) material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        if (material.HasProperty("_DstBlend")) material.SetFloat("_DstBlend", (float)BlendMode.One);
        if (material.HasProperty("_ZWrite")) material.SetFloat("_ZWrite", 0f);
        if (material.HasProperty("_SoftParticlesEnabled")) material.SetFloat("_SoftParticlesEnabled", 0f);
        material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        material.DisableKeyword("_SOFTPARTICLES_ON");
        material.renderQueue = (int)RenderQueue.Transparent;

        EditorUtility.SetDirty(material);
        return material;
    }

    /// <summary>A soft round mote: white, falling off to nothing at its rim.</summary>
    private static Sprite DotSprite() => RadialSprite("jg_burst_dot", 0f);

    /// <summary>A soft ring: brightest part-way out, clear at the centre and at the rim.</summary>
    private static Sprite RingSprite() => RadialSprite("jg_burst_ring", 0.72f);

    /// <summary>
    /// A white radial sprite. <paramref name="peak"/> 0 makes a filled dot brightest at its centre;
    /// above 0 it makes a ring brightest at that fraction of the radius.
    /// </summary>
    private static Sprite RadialSprite(string fileName, float peak)
    {
        string path = VfxFolder + "/" + fileName + ".png";
        var existing = AssetDatabase.LoadAssetAtPath<Sprite>(path);
        if (existing != null) return existing;

        EnsureFolder(VfxFolder);

        const int size = 128;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f) / size * 2f - 1f;
                float dy = (y + 0.5f) / size * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);

                float a;
                if (peak <= 0f)
                {
                    a = Mathf.Clamp01(1f - r);
                    a *= a;
                }
                else
                {
                    // Falls away on both sides of the peak, and is clipped flat outside the circle.
                    float width = Mathf.Min(peak, 1f - peak);
                    a = r > 1f ? 0f : Mathf.Clamp01(1f - Mathf.Abs(r - peak) / width);
                    a *= a;
                }
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply();
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);

        AssetDatabase.ImportAsset(path);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.textureType = TextureImporterType.Sprite;
        importer.spriteImportMode = SpriteImportMode.Single;
        importer.alphaIsTransparency = true;
        importer.mipmapEnabled = true;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.maxTextureSize = 128;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Sprite>(path);
    }

    // ─── Orb prefab ─────────────────────────────────────────────────────────────

    /// <summary>
    /// The jungle orb (blue glow + stone sphere). Built once from the question-mark orb; that orb has
    /// since become a gold scroll, so an existing jungle orb is kept rather than rebuilt from it.
    /// </summary>
    private static GameObject BuildOrbPrefab()
    {
        var existing = AssetDatabase.LoadAssetAtPath<GameObject>(OrbPrefabPath);
        if (existing != null) return existing;

        var source = AssetDatabase.LoadAssetAtPath<GameObject>(QuestionOrbPath);
        GameObject orb = Object.Instantiate(source);
        orb.name = "Jungle Orb";
        try
        {
            foreach (QuestionMarkOrb q in orb.GetComponentsInChildren<QuestionMarkOrb>(true)) Object.DestroyImmediate(q);
            foreach (Collider c in orb.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(c);
            Transform mark = orb.transform.Find("Questionmark");
            if (mark != null) Object.DestroyImmediate(mark.gameObject);
            if (orb.GetComponent<JungleOrb>() == null) orb.AddComponent<JungleOrb>();
            return PrefabUtility.SaveAsPrefabAsset(orb, OrbPrefabPath);
        }
        finally
        {
            Object.DestroyImmediate(orb);
        }
    }

    // ─── Icons ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// Renders <paramref name="prefabPath"/> in a three-quarter view on a transparent background and
    /// saves it as a UI sprite. <paramref name="clip"/> (if any) is sampled at
    /// <paramref name="clipTime"/> (fraction of its length) for the pose.
    /// </summary>
    private static Sprite RenderIcon(string prefabPath, string fileName, string clip, float clipTime, float yaw)
    {
        if (!AssetDatabase.IsValidFolder(IconFolder)) AssetDatabase.CreateFolder("Assets/2D Assets/UI", "Ride Icons");

        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
        if (prefab == null) return null;

        const int size = 512;
        var stage = new GameObject("~IconStage");
        stage.transform.position = new Vector3(0f, 900f, 0f);
        GameObject subject = Object.Instantiate(prefab, stage.transform);
        subject.transform.localPosition = Vector3.zero;
        subject.transform.localRotation = Quaternion.Euler(0f, 180f + yaw, 0f);

        RenderTexture rt = null;
        try
        {
            if (!string.IsNullOrEmpty(clip))
            {
                var animator = subject.GetComponentInChildren<Animator>();
                var controller = animator != null ? animator.runtimeAnimatorController : null;
                AnimationClip c = controller != null ? controller.animationClips.FirstOrDefault(a => a.name == clip) : null;
                if (c != null) c.SampleAnimation(animator.gameObject, c.length * clipTime);
            }

            // Minimap markers and particle glows don't belong in a portrait.
            foreach (Renderer r in subject.GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer || r is SpriteRenderer) r.enabled = false;
            }

            // Frame on the posed mesh itself: renderer bounds are padded (and lag the pose).
            Bounds b = default;
            bool any = false;
            foreach (Renderer r in subject.GetComponentsInChildren<Renderer>())
            {
                if (!r.enabled) continue;
                Mesh mesh = null;
                bool baked = false;
                Matrix4x4 toWorld = r.transform.localToWorldMatrix;
                if (r is SkinnedMeshRenderer skinned)
                {
                    // A bake comes out at world size but in the renderer's frame: the skinning already
                    // carries the scale, so only its position and rotation are left to apply.
                    mesh = new Mesh();
                    skinned.BakeMesh(mesh, false);
                    baked = true;
                    toWorld = Matrix4x4.TRS(r.transform.position, r.transform.rotation, Vector3.one);
                }
                else if (r.TryGetComponent(out MeshFilter filter)) mesh = filter.sharedMesh;
                if (mesh == null) continue;

                foreach (Vector3 v in mesh.vertices)
                {
                    Vector3 w = toWorld.MultiplyPoint3x4(v);
                    if (!any) { b = new Bounds(w, Vector3.zero); any = true; } else b.Encapsulate(w);
                }
                if (baked) Object.DestroyImmediate(mesh);
            }
            if (!any) b = new Bounds(subject.transform.position, Vector3.one);

            var camGo = new GameObject("~IconCam");
            camGo.transform.SetParent(stage.transform);
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
            cam.fieldOfView = 28f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 200f;
            cam.allowHDR = false;
            var data = camGo.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = false;
            data.renderShadows = false;

            float radius = b.extents.magnitude;
            float distance = radius / Mathf.Sin(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * 0.8f;
            Vector3 dir = new Vector3(0f, 0.28f, -1f).normalized;
            cam.transform.position = b.center + dir * distance;
            cam.transform.LookAt(b.center);

            // A soft key light so the icon doesn't depend on the scene's time of day.
            var lightGo = new GameObject("~IconLight");
            lightGo.transform.SetParent(stage.transform);
            lightGo.transform.rotation = Quaternion.Euler(40f, -30f, 0f);
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.2f;

            rt = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            cam.targetTexture = rt;
            cam.Render();

            RenderTexture.active = rt;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, size, size), 0, 0);
            tex.Apply();
            RenderTexture.active = null;
            cam.targetTexture = null;

            string path = IconFolder + "/" + fileName + ".png";
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(path);

            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.alphaIsTransparency = true;
            importer.mipmapEnabled = false;
            importer.maxTextureSize = 512;
            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Sprite>(path);
        }
        finally
        {
            if (rt != null) Object.DestroyImmediate(rt);
            Object.DestroyImmediate(stage);
        }
    }

    // ─── Helpers ────────────────────────────────────────────────────────────────

    /// <summary>Gives <paramref name="path"/> the same import settings as the sprite it was made from.</summary>
    private static void ConfigureSprite(string path, string likePath)
    {
        AssetDatabase.ImportAsset(path);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        var like = (TextureImporter)AssetImporter.GetAtPath(likePath);
        if (importer == null || like == null) return;

        var settings = new TextureImporterSettings();
        like.ReadTextureSettings(settings);
        importer.SetTextureSettings(settings);
        importer.textureType = TextureImporterType.Sprite;
        importer.spriteImportMode = SpriteImportMode.Single;
        importer.SaveAndReimport();
    }

    /// <summary>Creates <paramref name="folder"/> (one level under an existing one) if it isn't there.</summary>
    private static void EnsureFolder(string folder)
    {
        if (AssetDatabase.IsValidFolder(folder)) return;
        int cut = folder.LastIndexOf('/');
        AssetDatabase.CreateFolder(folder.Substring(0, cut), folder.Substring(cut + 1));
    }

    /// <summary>The first rect transform called <paramref name="name"/> anywhere in the open scene.</summary>
    private static RectTransform FindInScene(string name)
    {
        foreach (GameObject root in UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetRootGameObjects())
        {
            foreach (RectTransform rt in root.GetComponentsInChildren<RectTransform>(true))
            {
                if (rt.name == name) return rt;
            }
        }
        return null;
    }

    private static void DestroyChild(Transform parent, string name)
    {
        if (parent == null) return;
        for (int i = parent.childCount - 1; i >= 0; i--)
        {
            if (parent.GetChild(i).name == name) Object.DestroyImmediate(parent.GetChild(i).gameObject);
        }
    }

    private static GameObject FindOrCreate(Transform parent, string name)
    {
        Transform existing = parent != null ? parent.Find(name) : GameObject.Find(name)?.transform;
        if (existing != null) return existing.gameObject;
        var go = new GameObject(name);
        if (parent != null) go.transform.SetParent(parent, false);
        return go;
    }

    private static T GetOrAdd<T>(GameObject go) where T : Component
    {
        T c = go.GetComponent<T>();
        return c != null ? c : go.AddComponent<T>();
    }
}
