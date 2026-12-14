using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// The pared-down "travel screen": shown while a horse or Pegasus is on Auto Travel, while the
/// Pegasus is flying to or from the Zikir zone, and for the whole time the player is in the Zikir zone.
///
/// What stays on screen: Photo, Settings, the quick-action drawer arrow, a mute button (top right),
/// the riding buttons (Land / Stop Travel, which PlayersInteractionManager shows and hides itself) and,
/// only while something is flying the player for them, an "AUTO TRAVELING..." banner at the top.
/// In the Zikir zone the movement controls (joystick, altitude stick) and the Dhikr panel also stay,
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

    /// <summary>True while the player is in the Zikir experience zone (inspector mode is blocked there).</summary>
    public static bool InZikirZone => AudioManager.Instance != null && AudioManager.Instance.IsInZikirZone;

    private struct HiddenEntry { public CanvasGroup group; public bool added; public float alpha; public bool interactable; public bool blocks; }
    private readonly List<HiddenEntry> _hidden = new List<HiddenEntry>();

    private AnimalRider _rider;
    private RectTransform _banner;
    private TMP_Text _bannerText;
    private Button _muteButton;
    private Image _muteIcon;
    private Sprite _soundOnSprite, _soundOffSprite;
    private bool _zikirLayout;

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
        bool zikir = InZikirZone;
        bool want = autoFlown || zikir;

        // Entering, or switching between the riding and Zikir layouts (they keep different things).
        if (want && (!IsActive || zikir != _zikirLayout)) Enter(zikir);
        else if (!want && IsActive) Exit();

        if (!IsActive) return;

        if (_banner != null && _banner.gameObject.activeSelf != autoFlown) _banner.gameObject.SetActive(autoFlown);
        RefreshMuteIcon();
    }

    /// <summary>Auto Travel on a horse/Pegasus, or the Pegasus flying itself to/from the Zikir zone.</summary>
    private bool IsAutoFlown()
    {
        if (_rider == null || !_rider.IsRiding) return false;
        RideAutoTravel travel = _rider.GetComponent<RideAutoTravel>();
        if (travel != null && travel.IsTravelling) return true;
        CloudIslandTravel cloud = _rider.GetComponent<CloudIslandTravel>();
        return cloud != null && cloud.IsInTransit;
    }

    private void Enter(bool zikir)
    {
        if (IsActive) Restore();
        IsActive = true;
        _zikirLayout = zikir;
        EnsureWidgets();
        HideOthers(zikir);
        if (_muteButton != null) _muteButton.gameObject.SetActive(true);
        if (_frame != null) _frame.gameObject.SetActive(true);
        RefreshBannerText();
    }

    private void Exit()
    {
        IsActive = false;
        Restore();
        if (_banner != null) _banner.gameObject.SetActive(false);
        if (_muteButton != null) _muteButton.gameObject.SetActive(false);
        if (_frame != null) _frame.gameObject.SetActive(false);
    }

    // ─── Hiding ──────────────────────────────────────────────────────

    private List<Transform> KeepTargets(bool zikir)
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

        foreach (var drawer in FindObjectsOfType<QuickActionDrawerController>()) AddGo(drawer.toggleArrowObject);

        PlayersInteractionManager pim = PlayersInteractionManager.Instance;
        if (pim != null) { Add(pim.dismountButton); Add(pim.autoTravelButton); Add(pim.cloudTravelButton); }

        if (ToastMessageManager.Instance != null) Add(ToastMessageManager.Instance);
        Add(_banner);
        Add(_muteButton);
        Add(_frame);

        // Debug FPS readout, if the build has one.
        foreach (var t in FindObjectsOfType<RectTransform>())
            if (t.name.StartsWith("FPS")) keep.Add(t);

        if (zikir)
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
        // Outside the Zikir zone the ride flies itself: no joystick or altitude stick, just Land / Stop Travel.
        return keep;
    }

    /// <summary>
    /// Hides every currently visible screen-space UI branch that does not lead to something we keep:
    /// for each kept object, its siblings (and its ancestors' siblings) up to the root canvas are hidden.
    /// Root canvases with nothing kept are hidden whole.
    /// </summary>
    private void HideOthers(bool zikir)
    {
        var keepSet = new HashSet<Transform>();
        foreach (Transform t in KeepTargets(zikir))
        {
            // A kept object keeps its whole path to the root, and everything under it.
            for (Transform p = t; p != null; p = p.parent) keepSet.Add(p);
        }
        var keepTargets = new HashSet<Transform>(KeepTargets(zikir));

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

    private void Restore()
    {
        foreach (HiddenEntry e in _hidden)
        {
            if (e.group == null) continue;
            if (e.added) { Destroy(e.group); continue; }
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
    private const float FrameInsetX = 0.055f, FrameInsetY = 0.004f, FrameLine = 0.0035f;
    private const float FrameLinePx = 2.8f; // champagne line + halo in the frame sprite, texture px

    private RectTransform _frame;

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
        string text = RideFeatures.Loc("auto_travel.banner");
        if (text == "auto_travel.banner") text = "AUTO TRAVELING...";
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
