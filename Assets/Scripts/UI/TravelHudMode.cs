using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// The pared-down "travel screen": shown while a horse or Pegasus is on Auto Travel, while the
/// Pegasus is flying to or from the Dhikr zone, and for the whole time the player is in the Dhikr zone.
///
/// What stays on screen: Photo, Settings, a mute button (top right; the quick-action drawer is hidden),
/// the riding buttons (Land / Stop Travel, which PlayersInteractionManager shows and hides itself) and,
/// only while something is flying the player for them, an "AUTO TRAVELING..." banner at the top.
/// In the Dhikr zone the same banner shows the zone's title ("Dhikr Zone 1") instead.
/// In the Dhikr zone the movement controls (joystick, altitude stick) and the Dhikr panel also stay,
/// since the player is still steering there.
///
/// Everything else that is on screen when the mode starts (Noor Coin counter, XP bar, shop, minimap,
/// inspector button...) is hidden with a CanvasGroup rather than SetActive, so it never fights the
/// scripts that own those objects, and it is put back exactly as it was when the mode ends.
/// UI that opens later (toasts, settings panel, quiz, photo preview) is untouched.
/// </summary>
public class TravelHudMode : MonoBehaviour
{
    public static TravelHudMode Instance { get; private set; }

    /// <summary>True while the travel screen is up.</summary>
    public bool IsActive { get; private set; }

#if UNITY_EDITOR
    /// <summary>Editor only: holds the travel screen up without riding, for layout checks and screenshots.</summary>
    public static bool PreviewInEditor;
#endif

    /// <summary>True while the player is in the Dhikr experience zone (inspector mode is blocked there).</summary>
    public static bool InDhikrZone => AudioManager.Instance != null && AudioManager.Instance.IsInDhikrZone;

    private struct HiddenEntry { public CanvasGroup group; public bool added; public float alpha; public bool interactable; public bool blocks; }
    private readonly List<HiddenEntry> _hidden = new List<HiddenEntry>();

    private AnimalRider _rider;
    private RectTransform _banner;
    private TMP_Text _bannerText;
    private RectTransform _bannerIcon;
    private Vector2 _labelOffsetMin, _labelOffsetMax;
    private int _bannerMode = -1; // 0 = auto travel, 1 = Dhikr zone title
    private CloudIslandTravel.Zone _bannerZone; // the zone the title names
    private Button _muteButton;
    private Image _muteIcon;
    private Sprite _soundOnSprite, _soundOffSprite;
    private bool _dhikrLayout;

    // ─── Bootstrap ───────────────────────────────────────────────────

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Init()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
        Ensure();
    }

    private static void OnSceneLoaded(Scene s, LoadSceneMode m) => Ensure();

    private static void Ensure()
    {
        if (Instance != null) return;
        // Only scenes with the gameplay HUD need it.
        if (Object.FindObjectOfType<PlayersInteractionManager>() == null) return;
        new GameObject("Travel HUD Mode").AddComponent<TravelHudMode>();
    }

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    // ─── State ───────────────────────────────────────────────────────

    private void LateUpdate()
    {
        if (_rider == null) _rider = FindObjectOfType<AnimalRider>();

        bool autoFlown = IsAutoFlown();
        bool dhikr = InDhikrZone;
        bool want = autoFlown || dhikr;
#if UNITY_EDITOR
        if (PreviewInEditor) want = true;
#endif

        // Entering, or switching between the riding and Dhikr layouts (they keep different things).
        if (want && (!IsActive || dhikr != _dhikrLayout)) Enter(dhikr);
        else if (!want && IsActive) Exit();

        if (!IsActive) return;
        if (dhikr) HoldZoneButtonsHidden();

        bool showBanner = autoFlown || dhikr;
        if (_banner != null && _banner.gameObject.activeSelf != showBanner) _banner.gameObject.SetActive(showBanner);
        // Flying from zone to zone never leaves zone mode, so the title must also follow the active zone.
        if (showBanner && ((dhikr ? 1 : 0) != _bannerMode || (dhikr && _bannerZone != CloudIslandTravel.ActiveZone)))
            RefreshBannerText();
        RefreshMuteIcon();
    }

    /// <summary>Auto Travel on a horse/Pegasus, or the Pegasus flying itself to/from the Dhikr zone.</summary>
    private bool IsAutoFlown()
    {
        if (_rider == null || !_rider.IsRiding) return false;
        RideAutoTravel travel = _rider.GetComponent<RideAutoTravel>();
        if (travel != null && travel.IsTravelling) return true;
        CloudIslandTravel cloud = _rider.GetComponent<CloudIslandTravel>();
        return cloud != null && cloud.IsInTransit;
    }

    private void Enter(bool dhikr)
    {
        if (IsActive) { Restore(); RestoreMoved(); }
        IsActive = true;
        _dhikrLayout = dhikr;
        EnsureWidgets();
        HideOthers(dhikr);
        if (_muteButton != null) _muteButton.gameObject.SetActive(true);
        if (_frame != null) _frame.gameObject.SetActive(true);
        if (_matte != null) _matte.gameObject.SetActive(true);
        RefreshBannerText();
        FitControlsInsideFrame(dhikr);
    }

    private void Exit()
    {
        IsActive = false;
        Restore();
        RestoreMoved();
        if (_banner != null) _banner.gameObject.SetActive(false);
        if (_muteButton != null) _muteButton.gameObject.SetActive(false);
        if (_frame != null) _frame.gameObject.SetActive(false);
        if (_matte != null) _matte.gameObject.SetActive(false);
    }

    // ─── Hiding ──────────────────────────────────────────────────────

    private List<Transform> KeepTargets(bool dhikr)
    {
        var keep = new List<Transform>();
        void Add(Component c) { if (c != null) keep.Add(c.transform); }
        void AddGo(GameObject g) { if (g != null) keep.Add(g.transform); }

        if (PhotoModeManager.Instance != null)
        {
            Add(PhotoModeManager.Instance.photoButton);
            AddGo(PhotoModeManager.Instance.previewPanel);
        }

        GameSettingsManager settings = FindObjectOfType<GameSettingsManager>();
        if (settings != null) { Add(settings.settingsButton); AddGo(settings.settingsPanel); }

        // Follows the Settings button down the column, and hides itself whenever the ride is not the player's to steer.
        Add(FindFirstObjectByType<RideSpeedButton>());

        // The quick-action drawer (inspector, return home, return to unlocked zone) is hidden here.

        PlayersInteractionManager pim = PlayersInteractionManager.Instance;
        if (pim != null) { Add(pim.dismountButton); Add(pim.autoTravelButton); Add(pim.cloudTravelButton); Add(pim.gardenReturnButton); Add(pim.rideInteractButton); }

        if (ToastMessageManager.Instance != null) Add(ToastMessageManager.Instance);
        // Its root stays active (only the visuals toggle), so it must be kept or the Dhikr arrival info is hidden.
        if (RidePromptPanel.Instance != null) Add(RidePromptPanel.Instance);
        // The zone picker opens from inside the zone too (other zones + Return to Garden). Looked up without
        // creating it; one made later is never hidden, since it did not exist when this mode started.
        Add(FindFirstObjectByType<DhikrZonePickerPanel>(FindObjectsInactive.Include));
        Add(_banner);
        Add(_muteButton);
        Add(_frame);
        Add(_matte);

        // Debug FPS readout, if the build has one.
        foreach (var t in FindObjectsOfType<RectTransform>())
            if (t.name.StartsWith("FPS")) keep.Add(t);

        if (dhikr)
        {
            foreach (var j in FindObjectsOfType<Joystick>()) Add(j);
            RideFeatures features = FindObjectOfType<RideFeatures>();
            if (features != null) Add(features.altitudeStick);
            if (DhikrManager.Instance != null)
            {
                AddGo(DhikrManager.Instance.dhikrPanel);
                AddGo(DhikrManager.Instance.blurredBG);
                AddGo(DhikrManager.Instance.countTextBackground);
            }
        }
        // Outside the Dhikr zone the ride flies itself: no joystick or altitude stick, just Land / Stop Travel.
        return keep;
    }

    /// <summary>
    /// Hides every currently visible screen-space UI branch that does not lead to something we keep:
    /// for each kept object, its siblings (and its ancestors' siblings) up to the root canvas are hidden.
    /// Root canvases with nothing kept are hidden whole.
    /// </summary>
    private void HideOthers(bool dhikr)
    {
        var keepSet = new HashSet<Transform>();
        foreach (Transform t in KeepTargets(dhikr))
        {
            // A kept object keeps its whole path to the root, and everything under it.
            for (Transform p = t; p != null; p = p.parent) keepSet.Add(p);
        }
        var keepTargets = new HashSet<Transform>(KeepTargets(dhikr));

        foreach (Canvas canvas in FindObjectsOfType<Canvas>())
        {
            if (!canvas.isRootCanvas || canvas.renderMode == RenderMode.WorldSpace) continue;
            HideBranch(canvas.transform, keepSet, keepTargets);
        }
    }

    private void HideBranch(Transform node, HashSet<Transform> keepSet, HashSet<Transform> keepTargets)
    {
        if (keepTargets.Contains(node)) return; // Keep this whole subtree as it is.
        foreach (Transform child in node)
        {
            if (!child.gameObject.activeSelf) continue; // Opens later on its own; leave it alone.
            if (keepSet.Contains(child)) HideBranch(child, keepSet, keepTargets);
            else Hide(child.gameObject);
        }
    }

    private void Hide(GameObject go)
    {
        CanvasGroup g = go.GetComponent<CanvasGroup>();
        var e = new HiddenEntry { added = g == null };
        if (g == null) g = go.AddComponent<CanvasGroup>();
        e.group = g; e.alpha = g.alpha; e.interactable = g.interactable; e.blocks = g.blocksRaycasts;
        g.alpha = 0f; g.interactable = false; g.blocksRaycasts = false;
        _hidden.Add(e);
    }

    /// <summary>
    /// The shop, Outer Garden and drawer handle buttons are never available in a Dhikr zone. Onboarding can
    /// switch them on after this mode started (HideOthers skips inactive objects), so they are held hidden.
    /// </summary>
    private void HoldZoneButtonsHidden()
    {
        if (InGameShopManager.Instance != null) HoldHidden(InGameShopManager.Instance.openCloseButton);
        GameOnboardingManager onboarding = GameOnboardingManager.Instance;
        if (onboarding == null) return;
        HoldHidden(onboarding.outerGardenButton);
        HoldHidden(onboarding.drawerToggleButton);
    }

    private void HoldHidden(Button button)
    {
        if (button == null || !button.gameObject.activeInHierarchy) return;
        foreach (HiddenEntry e in _hidden)
        {
            if (e.group == null || !button.transform.IsChildOf(e.group.transform)) continue;
            e.group.alpha = 0f; e.group.interactable = false; e.group.blocksRaycasts = false;
            return;
        }
        Hide(button.gameObject);
    }

    private void Restore()
    {
        foreach (HiddenEntry e in _hidden)
        {
            if (e.group == null) continue;
            // Immediate: with a deferred Destroy, switching layouts (flight -> Dhikr zone) re-hides objects in
            // the same frame through the dying group, and they pop back on screen when it goes.
            // Switch the group back on first: a Button caches whether its groups allow interaction and is not told
            // when a group is destroyed, so removing it while off left the shop and Outer Garden buttons dead.
            if (e.added)
            {
                e.group.alpha = 1f; e.group.interactable = true; e.group.blocksRaycasts = true;
                DestroyImmediate(e.group);
                continue;
            }
            e.group.alpha = e.alpha; e.group.interactable = e.interactable; e.group.blocksRaycasts = e.blocks;
        }
        _hidden.Clear();
    }

    // ─── Banner, frame + mute button ────────────────────────────────
    // Art comes from Tools/ui_kit/generate.py ("python generate.py travel"), in Resources/TravelHud.

    private const string SpriteFolder = "TravelHud/";

    // Banner sprite layout, in its texture px: the plate is BannerPlatePx tall and the sprite has
    // transparent rows under it for the glow/sparkle; the sides taper in by BannerTaperPx.
    private const float BannerSpriteW = 744f, BannerSpriteH = 144f, BannerPlatePx = 128f, BannerTaperPx = 60f;

    // Plate height relative to the Settings button, as in the reference layout.
    private const float BannerHeightToButton = 0.88f;

    // Screen frame: inset from the canvas edges (fraction of width / height) and line thickness
    // (fraction of canvas height).
    // Everything outside the line is covered by a black matte.
    private const float FrameInsetX = 0.02f, FrameInsetY = 0.012f, FrameLine = 0.0035f;

    // Gap between the frame line and the right-hand button column, as a fraction of canvas height.
    private const float ColumnPad = 0.025f;

    // Gap between stacked buttons in the right column, as a fraction of a button's height.
    private const float ColumnGap = 0.2f;
    private const float FrameLinePx = 2.8f; // champagne line + halo in the frame sprite, texture px

    private RectTransform _frame;
    private RectTransform _matte;

    private static Sprite LoadSprite(string name)
    {
        Sprite s = Resources.Load<Sprite>(SpriteFolder + name);
        if (s == null) Debug.LogWarning("[TravelHudMode] Missing sprite Resources/" + SpriteFolder + name);
        return s;
    }

    private void EnsureWidgets()
    {
        if (_banner != null && _muteButton != null && _frame != null) return;

        GameSettingsManager settings = FindObjectOfType<GameSettingsManager>();
        Button template = settings != null ? settings.settingsButton : null;
        if (template == null) return;
        Canvas canvas = template.GetComponentInParent<Canvas>().rootCanvas;
        float buttonH = ((RectTransform)template.transform).rect.height;
        if (buttonH <= 1f) buttonH = 120f;

        if (_frame == null) BuildFrame(canvas);
        if (_muteButton == null) BuildMuteButton(template, canvas);
        if (_banner == null) BuildBanner(canvas, buttonH);
    }

    private static RectTransform NewRect(string name, Transform parent, params System.Type[] components)
    {
        var types = new System.Type[components.Length + 1];
        types[0] = typeof(RectTransform);
        components.CopyTo(types, 1);
        var go = new GameObject(name, types);
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        return rt;
    }

    /// <summary>The thin champagne line around the screen, behind every other control.</summary>
    private void BuildFrame(Canvas canvas)
    {
        _frame = NewRect("Travel Frame", canvas.transform, typeof(Image));
        _frame.SetAsFirstSibling();
        _frame.anchorMin = new Vector2(FrameInsetX, FrameInsetY);
        _frame.anchorMax = new Vector2(1f - FrameInsetX, 1f - FrameInsetY);
        _frame.offsetMin = _frame.offsetMax = Vector2.zero;

        Image img = _frame.GetComponent<Image>();
        img.sprite = LoadSprite("jg_travel_frame");
        img.type = Image.Type.Sliced;
        img.fillCenter = false;
        img.raycastTarget = false;

        // Line thickness follows the canvas height so it reads the same on every phone.
        var canvasRt = (RectTransform)canvas.transform;
        float canvasH = Mathf.Max(100f, canvasRt.rect.height);
        float ppuRatio = img.sprite != null ? img.sprite.pixelsPerUnit / canvas.referencePixelsPerUnit : 2f;
        float wantLine = canvasH * FrameLine;
        img.pixelsPerUnitMultiplier = Mathf.Max(0.05f, FrameLinePx / ppuRatio / wantLine);
        _frame.gameObject.SetActive(false);

        BuildMatte(canvas, img.pixelsPerUnitMultiplier);
    }

    /// <summary>
    /// Solid black over everything outside the frame line: four strips out to the canvas edges, plus a
    /// sliced sprite (same geometry and scale as the frame) that fills the frame's rounded corners.
    /// Sits just behind the frame, so every control is still drawn over it.
    /// </summary>
    private void BuildMatte(Canvas canvas, float ppuMultiplier)
    {
        _matte = NewRect("Travel Matte", canvas.transform);
        _matte.SetAsFirstSibling(); // behind the frame line, which is now second
        _matte.anchorMin = Vector2.zero;
        _matte.anchorMax = Vector2.one;
        _matte.offsetMin = _matte.offsetMax = Vector2.zero;

        void Strip(string name, Vector2 min, Vector2 max)
        {
            RectTransform s = NewRect(name, _matte, typeof(Image));
            s.anchorMin = min; s.anchorMax = max;
            s.offsetMin = s.offsetMax = Vector2.zero;
            Image si = s.GetComponent<Image>();
            si.color = Color.black;
            si.raycastTarget = false;
        }
        Strip("Left", new Vector2(0f, 0f), new Vector2(FrameInsetX, 1f));
        Strip("Right", new Vector2(1f - FrameInsetX, 0f), new Vector2(1f, 1f));
        Strip("Top", new Vector2(FrameInsetX, 1f - FrameInsetY), new Vector2(1f - FrameInsetX, 1f));
        Strip("Bottom", new Vector2(FrameInsetX, 0f), new Vector2(1f - FrameInsetX, FrameInsetY));

        RectTransform corners = NewRect("Corners", _matte, typeof(Image));
        corners.anchorMin = new Vector2(FrameInsetX, FrameInsetY);
        corners.anchorMax = new Vector2(1f - FrameInsetX, 1f - FrameInsetY);
        corners.offsetMin = corners.offsetMax = Vector2.zero;
        Image ci = corners.GetComponent<Image>();
        ci.sprite = LoadSprite("jg_travel_matte");
        ci.type = Image.Type.Sliced;
        ci.fillCenter = false;
        ci.pixelsPerUnitMultiplier = ppuMultiplier;
        ci.raycastTarget = false;

        _matte.gameObject.SetActive(false);
    }

    // ─── Keeping the buttons inside the frame ───────────────────────

    private struct MovedEntry { public RectTransform rt; public Vector2 pos; }
    private readonly List<MovedEntry> _moved = new List<MovedEntry>();

    /// <summary>
    /// The right-hand icon buttons (mute, photo, settings) are stacked evenly on one column just
    /// inside the frame's right line; any other kept control that pokes past the frame is nudged inside.
    /// Positions are put back on Exit.
    /// </summary>
    private void FitControlsInsideFrame(bool dhikr)
    {
        if (_frame == null) return;
        Canvas canvas = _frame.GetComponentInParent<Canvas>();
        if (canvas == null) return;
        Canvas.ForceUpdateCanvases();

        var canvasRt = (RectTransform)canvas.transform;
        Rect c = canvasRt.rect;
        float pad = c.height * ColumnPad;
        Rect inner = Rect.MinMaxRect(
            c.xMin + c.width * FrameInsetX + pad, c.yMin + c.height * FrameInsetY + pad,
            c.xMax - c.width * FrameInsetX - pad, c.yMax - c.height * FrameInsetY - pad);

        // Right column, centred on one x.
        var column = new List<RectTransform>();
        void Col(Component comp) { if (comp != null && comp.gameObject.activeInHierarchy) column.Add((RectTransform)comp.transform); }
        Col(_muteButton);
        if (PhotoModeManager.Instance != null) Col(PhotoModeManager.Instance.photoButton);
        GameSettingsManager settings = FindObjectOfType<GameSettingsManager>();
        if (settings != null) Col(settings.settingsButton);

        // Stacked from the top in this order, centred on one x, with the same small gap between each.
        float widest = 0f;
        foreach (RectTransform rt in column) widest = Mathf.Max(widest, CanvasRect(canvasRt, rt).width);
        float columnX = inner.xMax - widest * 0.5f;
        float top = inner.yMax;
        foreach (RectTransform rt in column)
        {
            Rect r = CanvasRect(canvasRt, rt);
            Shift(canvasRt, rt, new Vector2(columnX - r.center.x, top - r.yMax));
            top -= r.height + r.height * ColumnGap;
        }

        // Everything else that stays on screen: just keep it inside.
        var others = new List<Component>();
        PlayersInteractionManager pim = PlayersInteractionManager.Instance;
        if (pim != null) { others.Add(pim.dismountButton); others.Add(pim.autoTravelButton); others.Add(pim.cloudTravelButton); others.Add(pim.gardenReturnButton); }
        if (dhikr) foreach (var j in FindObjectsOfType<Joystick>()) others.Add(j);
        if (dhikr) { RideFeatures f = FindObjectOfType<RideFeatures>(); if (f != null) others.Add(f.altitudeStick); }
        foreach (Component comp in others)
        {
            if (comp == null || column.Contains((RectTransform)comp.transform)) continue;
            var rt = (RectTransform)comp.transform;
            Rect r = CanvasRect(canvasRt, rt);
            // Large invisible touch zones (the floating joystick's) are meant to reach the screen edge.
            if (r.width > inner.width * 0.5f || r.height > inner.height * 0.5f) continue;
            float dx = r.xMax > inner.xMax ? inner.xMax - r.xMax : (r.xMin < inner.xMin ? inner.xMin - r.xMin : 0f);
            float dy = r.yMax > inner.yMax ? inner.yMax - r.yMax : (r.yMin < inner.yMin ? inner.yMin - r.yMin : 0f);
            Shift(canvasRt, rt, new Vector2(dx, dy));
        }
    }

    /// <summary>A RectTransform's bounds in the root canvas's local space.</summary>
    private static Rect CanvasRect(RectTransform canvasRt, RectTransform rt)
    {
        var corners = new Vector3[4];
        rt.GetWorldCorners(corners);
        Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = new Vector2(float.MinValue, float.MinValue);
        foreach (Vector3 w in corners)
        {
            Vector2 p = canvasRt.InverseTransformPoint(w);
            min = Vector2.Min(min, p); max = Vector2.Max(max, p);
        }
        return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
    }

    private void Shift(RectTransform canvasRt, RectTransform rt, Vector2 canvasDelta)
    {
        if (canvasDelta.sqrMagnitude < 0.01f) return;
        bool known = false;
        foreach (MovedEntry e in _moved) if (e.rt == rt) { known = true; break; }
        if (!known) _moved.Add(new MovedEntry { rt = rt, pos = rt.anchoredPosition });
        Vector3 world = canvasRt.TransformVector(canvasDelta);
        Vector3 local = rt.parent != null ? rt.parent.InverseTransformVector(world) : world;
        rt.anchoredPosition += new Vector2(local.x, local.y);
    }

    private void RestoreMoved()
    {
        foreach (MovedEntry e in _moved) if (e.rt != null) e.rt.anchoredPosition = e.pos;
        _moved.Clear();
    }

    private void BuildMuteButton(Button template, Canvas canvas)
    {
        // Its own generated art (jade plate, champagne rim, speaker baked in); same size as Settings.
        RectTransform rt = NewRect("Travel Mute Button", canvas.transform, typeof(Image), typeof(Button));
        _muteIcon = rt.GetComponent<Image>();
        _muteIcon.preserveAspect = true;
        _soundOnSprite = LoadSprite("jg_travel_mute_on");
        _soundOffSprite = LoadSprite("jg_travel_mute_off");
        _muteIcon.sprite = IsMuted ? _soundOffSprite : _soundOnSprite;

        _muteButton = rt.GetComponent<Button>();
        _muteButton.targetGraphic = _muteIcon;
        ColorBlock colors = _muteButton.colors;
        colors.pressedColor = new Color(0.82f, 0.82f, 0.82f);
        _muteButton.colors = colors;
        _muteButton.onClick.AddListener(ToggleMute);

        // Top right, just inside the frame, where the coin and XP bars sit outside this mode.
        Vector2 size = ((RectTransform)template.transform).rect.size;
        if (size.x <= 1f) size = new Vector2(120f, 120f);
        rt.anchorMin = rt.anchorMax = new Vector2(1f - FrameInsetX, 1f);
        rt.pivot = new Vector2(1f, 1f);
        rt.sizeDelta = size;
        rt.anchoredPosition = new Vector2(-size.x * 0.25f, -size.y * 0.28f);
        rt.gameObject.SetActive(false);
    }

    private void BuildBanner(Canvas canvas, float buttonH)
    {
        float plateH = buttonH * BannerHeightToButton;
        float k = plateH / BannerPlatePx; // canvas units per banner texture px
        float h = BannerSpriteH * k, w = BannerSpriteW * k;

        _banner = NewRect("Travel Banner", canvas.transform, typeof(Image));
        _banner.anchorMin = _banner.anchorMax = new Vector2(0.5f, 1f);
        _banner.pivot = new Vector2(0.5f, 1f);
        _banner.sizeDelta = new Vector2(w, h);
        // Its top rule sits on the frame's top line.
        _banner.anchoredPosition = new Vector2(0f, -((RectTransform)canvas.transform).rect.height * FrameInsetY);
        Image img = _banner.GetComponent<Image>();
        img.sprite = LoadSprite("jg_travel_banner");
        img.raycastTarget = false;

        // Gold scrolls carrying the banner's top corners out into the frame line.
        Sprite wing = LoadSprite("jg_travel_wing");
        if (wing != null)
        {
            Vector2 wingSize = new Vector2(wing.rect.width, wing.rect.height) * k;
            for (int side = 0; side < 2; side++)
            {
                RectTransform wrt = NewRect(side == 0 ? "Wing L" : "Wing R", _banner, typeof(Image));
                wrt.anchorMin = wrt.anchorMax = new Vector2(side, 1f);
                wrt.pivot = new Vector2(1f, 1f); // the wing art's right edge meets the corner
                wrt.sizeDelta = wingSize;
                wrt.anchoredPosition = Vector2.zero;
                if (side == 1) wrt.localScale = new Vector3(-1f, 1f, 1f);
                Image wi = wrt.GetComponent<Image>();
                wi.sprite = wing;
                wi.raycastTarget = false;
            }
        }

        // Broadcast icon, then the label, both inside the plate (not the glow rows under it).
        float plateTop = 0f, plateBottom = -plateH;
        float inner = (BannerTaperPx + 26f) * k;
        float iconSize = plateH * 0.62f;
        RectTransform icon = NewRect("Icon", _banner, typeof(Image));
        icon.anchorMin = icon.anchorMax = new Vector2(0f, 1f);
        icon.pivot = new Vector2(0f, 0.5f);
        icon.sizeDelta = new Vector2(iconSize, iconSize);
        icon.anchoredPosition = new Vector2(inner, (plateTop + plateBottom) * 0.5f + plateH * 0.03f);
        _bannerIcon = icon;
        Image ii = icon.GetComponent<Image>();
        ii.sprite = LoadSprite("jg_icon_broadcast");
        ii.preserveAspect = true;
        ii.raycastTarget = false;

        Button styleSource = PlayersInteractionManager.Instance != null ? PlayersInteractionManager.Instance.autoTravelButton : null;
        TMP_Text styleText = styleSource != null ? styleSource.GetComponentInChildren<TMP_Text>(true) : null;

        RectTransform trt = NewRect("Label", _banner, typeof(TextMeshProUGUI));
        trt.anchorMin = new Vector2(0f, 1f); trt.anchorMax = new Vector2(1f, 1f);
        trt.pivot = new Vector2(0.5f, 1f);
        float textLeft = inner + iconSize + plateH * 0.16f;
        trt.offsetMin = new Vector2(textLeft, plateBottom + plateH * 0.16f);
        trt.offsetMax = new Vector2(-inner, plateTop - plateH * 0.12f);
        _labelOffsetMin = trt.offsetMin;
        _labelOffsetMax = trt.offsetMax;
        _bannerText = trt.GetComponent<TextMeshProUGUI>();
        if (styleText != null) { _bannerText.font = styleText.font; _bannerText.fontSharedMaterial = styleText.fontSharedMaterial; }
        _bannerText.color = new Color(0.97f, 0.98f, 0.97f);
        _bannerText.alignment = TextAlignmentOptions.MidlineLeft;
        _bannerText.enableWordWrapping = false;
        _bannerText.enableAutoSizing = true;
        _bannerText.fontSizeMin = plateH * 0.22f;
        _bannerText.fontSizeMax = plateH * 0.52f;
        _bannerText.fontStyle = FontStyles.Bold;
        _bannerText.raycastTarget = false;
        _banner.gameObject.SetActive(false);
    }

    private void RefreshBannerText()
    {
        if (_bannerText == null) return;
        bool dhikr = InDhikrZone;
        _bannerMode = dhikr ? 1 : 0;
        _bannerZone = CloudIslandTravel.ActiveZone;

        string text;
        if (dhikr) text = CloudIslandTravel.ZoneName;
        else
        {
            text = RideFeatures.Loc("auto_travel.banner");
            if (text == "auto_travel.banner") text = "AUTO TRAVELING...";
        }

        // The zone title has no broadcast icon: the label is centred across the plate instead.
        if (_bannerIcon != null) _bannerIcon.gameObject.SetActive(!dhikr);
        RectTransform trt = _bannerText.rectTransform;
        if (dhikr)
        {
            float right = -_labelOffsetMax.x;
            trt.offsetMin = new Vector2(right, _labelOffsetMin.y);
            trt.offsetMax = _labelOffsetMax;
            _bannerText.alignment = TextAlignmentOptions.Midline;
        }
        else
        {
            trt.offsetMin = _labelOffsetMin;
            trt.offsetMax = _labelOffsetMax;
            _bannerText.alignment = TextAlignmentOptions.MidlineLeft;
        }
        LocalizedRendering.SetText(_bannerText, text);
    }

    // ─── Mute ────────────────────────────────────────────────────────

    private static bool IsMuted => AudioManager.Instance != null && AudioManager.Instance.IsMusicMuted && AudioManager.Instance.IsSfxMuted;

    private void ToggleMute()
    {
        bool mute = !IsMuted;
        GameSettingsManager settings = FindObjectOfType<GameSettingsManager>();
        if (settings != null)
        {
            // Goes through Settings so its toggles stay in step.
            settings.SetMusic(!mute);
            settings.SetSFX(!mute);
        }
        else if (AudioManager.Instance != null)
        {
            AudioManager.Instance.IsMusicMuted = mute;
            AudioManager.Instance.IsSfxMuted = mute;
        }
        RefreshMuteIcon();
    }

    private void RefreshMuteIcon()
    {
        if (_muteIcon == null) return;
        Sprite want = IsMuted ? _soundOffSprite : _soundOnSprite;
        if (_muteIcon.sprite != want) _muteIcon.sprite = want;
    }
}
