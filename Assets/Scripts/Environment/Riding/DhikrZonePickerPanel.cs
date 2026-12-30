using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The Dhikr zone picker: one card per zone in <see cref="DhikrZoneCatalog.All"/>, each with a preview
/// picture, the zone's name, a line about it and a "Fly here" button marked with the ad icon.
///
/// The cards sit in a row that centres itself when they fit and scrolls sideways when they don't, so
/// zones can be added to the catalog without touching this panel.
///
/// Built at runtime next to <see cref="RidePromptPanel"/> and dressed in its sprites and font (cream
/// panel, gold ribbon, dark inset, sage button, clay close button), so the two popups match.
/// </summary>
public class DhikrZonePickerPanel : MonoBehaviour
{
    private static DhikrZonePickerPanel _instance;

    /// <summary>The picker, created on first use. Null if the scene has no <see cref="RidePromptPanel"/> to style it from.</summary>
    public static DhikrZonePickerPanel Instance
    {
        get
        {
            if (_instance == null) _instance = FindFirstObjectByType<DhikrZonePickerPanel>(FindObjectsInactive.Include);
            if (_instance == null) _instance = Create();
            return _instance;
        }
    }

    public bool IsOpen { get; private set; }

    // Layout, in canvas units (reference 1920 wide).
    private const float MaxWindowW = 1560f, MaxWindowH = 900f;
    private const float ScreenMarginX = 110f, ScreenMarginY = 70f;
    private const float HeaderH = 205f, FooterPad = 46f, SidePad = 56f;
    private const float CardGap = 34f, CardAspect = 0.74f; // width / height
    private const float ButtonH = 92f, AdIconSize = 46f;

    private static readonly Color DimColor = new Color(0.085f, 0.085f, 0.085f, 0.745f);
    private static readonly Color LightText = new Color(0.98f, 0.965f, 0.933f, 1f);
    private static readonly Color GoldText = new Color(0.831f, 0.647f, 0.314f, 1f);
    private static readonly Color DarkText = new Color(0.36f, 0.27f, 0.18f, 1f);

    private Sprite _panelSprite, _ribbonSprite, _insetSprite, _buttonSprite, _buttonOffSprite, _closeSprite, _closeIcon, _adIcon;
    private TMP_FontAsset _font;

    private GameObject _dim;
    private RectTransform _window, _viewport, _content;
    private ScrollRect _scroll;
    private TMP_Text _title, _subtitle;
    private UIPanelMotion _motion;
    private readonly List<GameObject> _cards = new List<GameObject>();

    private Action<CloudIslandTravel.Zone> _onPick;
    private Action _onClose;
    private Action _onReturnHome;
    private CloudIslandTravel.Zone? _currentZone;

    // ─── Public API ───────────────────────────────────────────────────────────

    /// <summary>
    /// Opens the picker. Pressing a card's button closes it and passes that card's zone to <paramref name="onPick"/>.
    /// Opened from inside a Dhikr zone, pass that zone as <paramref name="currentZone"/> (its card shows but
    /// can't be picked) and <paramref name="onReturnHome"/>, which adds a Return to Garden card first in the row.
    /// </summary>
    public void Show(Action<CloudIslandTravel.Zone> onPick, Action onClose = null,
                     CloudIslandTravel.Zone? currentZone = null, Action onReturnHome = null)
    {
        _onPick = onPick;
        _onClose = onClose;
        _currentZone = currentZone;
        _onReturnHome = onReturnHome;
        transform.SetAsLastSibling();

        SetText(_title, LocalizationManager.Tr("dhikr_zone.choose_title", "Dhikr Zones"));
        SetText(_subtitle, currentZone.HasValue
            ? LocalizationManager.Tr("dhikr_zone.choose_subtitle_in_zone", "Fly to another zone, or return to Jannah Garden.")
            : LocalizationManager.Tr("dhikr_zone.choose_subtitle", "Choose a zone. Watch an ad to fly your Pegasus there."));

        Vector2 cardSize = FitWindow();
        BuildCards(cardSize);
        CentreOrScroll();

        GameSfx.Play(SoundEffect.PanelOpen);
        SetVisible(true, animate: true);
    }

    public void Hide()
    {
        _onPick = null;
        _onClose = null;
        _onReturnHome = null;
        if (IsOpen) SetVisible(false, animate: true);
    }

    // ─── Construction ─────────────────────────────────────────────────────────

    private static DhikrZonePickerPanel Create()
    {
        RidePromptPanel style = RidePromptPanel.Instance;
        if (style == null) return null;

        var go = new GameObject("Dhikr Zone Picker Panel", typeof(RectTransform));
        go.transform.SetParent(style.transform.parent, false);
        Stretch((RectTransform)go.transform);
        var panel = go.AddComponent<DhikrZonePickerPanel>();
        panel.Build(style);
        return panel;
    }

    private void Awake()
    {
        if (_instance != null && _instance != this) { Destroy(gameObject); return; }
        _instance = this;
        PremiumMembership.OnChanged += RedrawIfOpen;
    }

    private void OnDestroy() => PremiumMembership.OnChanged -= RedrawIfOpen;

    /// <summary>Membership changed while the picker is up: redraw it with or without the ad wording and icons.</summary>
    private void RedrawIfOpen()
    {
        if (IsOpen) Show(_onPick, _onClose, _currentZone, _onReturnHome);
    }

    private void Build(RidePromptPanel style)
    {
        BorrowStyle(style);

        // Backdrop.
        _dim = NewUI("Dim", transform);
        Stretch((RectTransform)_dim.transform);
        var dimImage = _dim.AddComponent<Image>();
        dimImage.color = DimColor;

        // Window.
        GameObject window = NewUI("Window", transform);
        _window = (RectTransform)window.transform;
        _window.anchorMin = _window.anchorMax = _window.pivot = new Vector2(0.5f, 0.5f);
        AddImage(window, _panelSprite, Color.white);

        // Title ribbon.
        GameObject ribbon = NewUI("Title Ribbon", _window);
        var rr = (RectTransform)ribbon.transform;
        rr.anchorMin = rr.anchorMax = new Vector2(0.5f, 1f);
        rr.pivot = new Vector2(0.5f, 0.5f);
        rr.anchoredPosition = new Vector2(0f, -62f);
        rr.sizeDelta = new Vector2(660f, 132f);
        AddImage(ribbon, _ribbonSprite, Color.white);
        _title = AddText(ribbon.transform, "Title", 52f, LightText, FontStyles.Bold);
        Inset((RectTransform)_title.transform, 60f, 18f, 60f, 26f);

        // Subtitle.
        _subtitle = AddText(_window, "Subtitle", 30f, DarkText, FontStyles.Normal);
        var sr = (RectTransform)_subtitle.transform;
        sr.anchorMin = new Vector2(0f, 1f);
        sr.anchorMax = new Vector2(1f, 1f);
        sr.pivot = new Vector2(0.5f, 1f);
        sr.anchoredPosition = new Vector2(0f, -140f);
        sr.sizeDelta = new Vector2(-2f * SidePad, 52f);

        // Card row: a horizontal scroll view.
        GameObject scrollGo = NewUI("Zone Cards", _window);
        var scrollRt = (RectTransform)scrollGo.transform;
        scrollRt.anchorMin = Vector2.zero;
        scrollRt.anchorMax = Vector2.one;
        scrollRt.offsetMin = new Vector2(SidePad, FooterPad);
        scrollRt.offsetMax = new Vector2(-SidePad, -HeaderH);
        _scroll = scrollGo.AddComponent<ScrollRect>();
        _scroll.horizontal = true;
        _scroll.vertical = false;
        _scroll.movementType = ScrollRect.MovementType.Elastic;
        _scroll.scrollSensitivity = 30f;

        GameObject viewport = NewUI("Viewport", scrollRt);
        _viewport = (RectTransform)viewport.transform;
        Stretch(_viewport);
        viewport.AddComponent<RectMask2D>();
        var vpImage = viewport.AddComponent<Image>(); // catches drags between cards
        vpImage.color = new Color(1f, 1f, 1f, 0f);
        _scroll.viewport = _viewport;

        GameObject content = NewUI("Content", _viewport);
        _content = (RectTransform)content.transform;
        var row = content.AddComponent<HorizontalLayoutGroup>();
        row.spacing = CardGap;
        row.padding = new RectOffset(8, 8, 0, 0);
        row.childAlignment = TextAnchor.MiddleLeft;
        row.childControlWidth = row.childControlHeight = false;
        row.childForceExpandWidth = row.childForceExpandHeight = false;
        var fitter = content.AddComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        _scroll.content = _content;

        // Close button, matching the prompt panel's corner button.
        GameObject close = NewUI("Close Button", _window);
        var cr = (RectTransform)close.transform;
        cr.anchorMin = cr.anchorMax = cr.pivot = Vector2.one;
        cr.anchoredPosition = new Vector2(41f, 37f);
        cr.sizeDelta = new Vector2(112f, 112f);
        Image closeImage = AddImage(close, _closeSprite, Color.white);
        closeImage.type = Image.Type.Simple;
        var closeButton = close.AddComponent<Button>();
        closeButton.targetGraphic = closeImage;
        closeButton.onClick.AddListener(() => Choose(null));
        GameObject x = NewUI("Icon", cr);
        Stretch((RectTransform)x.transform, 22f);
        AddImage(x, _closeIcon, Color.white).type = Image.Type.Simple;

        _dim.SetActive(false);
        window.SetActive(false);
    }

    private void BorrowStyle(RidePromptPanel style)
    {
        _panelSprite = SpriteOf(style.window);
        _ribbonSprite = style.titleText != null ? SpriteOf(style.titleText.transform.parent) : null;
        _insetSprite = style.bodyText != null ? SpriteOf(style.bodyText.transform.parent) : null;
        _buttonSprite = style.primaryButton != null ? style.primaryButton.image.sprite : null;
        _buttonOffSprite = style.secondaryButton != null ? style.secondaryButton.image.sprite : _buttonSprite;
        if (style.closeButton != null)
        {
            _closeSprite = style.closeButton.image.sprite;
            foreach (Image i in style.closeButton.GetComponentsInChildren<Image>(true))
                if (i.gameObject != style.closeButton.gameObject) { _closeIcon = i.sprite; break; }
        }
        _adIcon = style.primaryAdIcon != null ? SpriteOf(style.primaryAdIcon.transform) : null;
        _font = style.titleText != null ? style.titleText.font : TMP_Settings.defaultFontAsset;
    }

    // ─── Layout ───────────────────────────────────────────────────────────────

    /// <summary>Sizes the window to the screen and returns the card size that fills the row's height.</summary>
    private Vector2 FitWindow()
    {
        Vector2 avail = ((RectTransform)transform).rect.size;
        float w = Mathf.Min(MaxWindowW, avail.x - 2f * ScreenMarginX);
        float h = Mathf.Min(MaxWindowH, avail.y - 2f * ScreenMarginY);
        _window.sizeDelta = new Vector2(w, h);

        float cardH = Mathf.Max(360f, h - HeaderH - FooterPad);
        return new Vector2(cardH * CardAspect, cardH);
    }

    /// <summary>Centres the row when every card fits; otherwise pins it to the left and lets it scroll.</summary>
    private void CentreOrScroll()
    {
        LayoutRebuilder.ForceRebuildLayoutImmediate(_content);
        float rowW = LayoutUtility.GetPreferredWidth(_content);
        float viewW = _viewport.rect.width;
        bool fits = rowW <= viewW + 0.5f;

        _content.anchorMin = _content.anchorMax = new Vector2(fits ? 0.5f : 0f, 0.5f);
        _content.pivot = new Vector2(fits ? 0.5f : 0f, 0.5f);
        _content.sizeDelta = new Vector2(rowW, _viewport.rect.height);
        _content.anchoredPosition = Vector2.zero;
        _scroll.horizontal = !fits;
        _scroll.StopMovement();
    }

    private void BuildCards(Vector2 size)
    {
        foreach (GameObject c in _cards) Destroy(c);
        _cards.Clear();
        if (_onReturnHome != null) _cards.Add(BuildReturnCard(size));
        foreach (DhikrZoneCatalog.Entry entry in DhikrZoneCatalog.All) _cards.Add(BuildCard(entry, size));
    }

    private const string GardenPreview = DhikrZoneCatalog.PreviewFolder + "/Garden";

    /// <summary>The Return to Garden card: same shape as a zone card, no ad (going home is free).</summary>
    private GameObject BuildReturnCard(Vector2 size)
    {
        return BuildCardShell("Card Return To Garden", size,
            Resources.Load<Sprite>(GardenPreview), dimPreview: false,
            LocalizationManager.Tr("dhikr_zone.return_card_name", "Jannah Garden"),
            LocalizationManager.Tr("dhikr_zone.return_card_blurb", "Fly your Pegasus back home to your garden."),
            LocalizationManager.Tr("dhikr_zone.return_button", "Return to Garden"),
            interactable: true, showAdIcon: false, onClick: ChooseReturnHome);
    }

    private GameObject BuildCard(DhikrZoneCatalog.Entry entry, Vector2 size)
    {
        bool current = _currentZone.HasValue && _currentZone.Value == entry.Zone;
        bool available = entry.IsAvailable && !current;
        CloudIslandTravel.Zone zone = entry.Zone;
        string buttonText = current
            ? LocalizationManager.Tr("dhikr_zone.you_are_here", "You are here")
            : entry.IsAvailable
                ? LocalizationManager.Tr("dhikr_zone.fly_button", "Fly here")
                : LocalizationManager.Tr("dhikr_zone.coming_soon", "Coming soon");
        GameObject card = BuildCardShell("Card " + entry.Zone, size,
            Resources.Load<Sprite>(entry.Preview), dimPreview: !entry.IsAvailable,
            entry.Name, entry.Blurb, buttonText,
            interactable: available, showAdIcon: available, onClick: () => Choose(zone));

        // The zone the player is in: shown, but greyed and untouchable.
        if (current)
        {
            var group = card.AddComponent<CanvasGroup>();
            group.alpha = 0.55f;
            group.interactable = false;
        }
        return card;
    }

    private GameObject BuildCardShell(string cardName, Vector2 size, Sprite preview, bool dimPreview,
                                      string title, string blurbText, string buttonText,
                                      bool interactable, bool showAdIcon, Action onClick)
    {
        bool available = interactable;
        const float pad = 18f;

        GameObject card = NewUI(cardName, _content);
        var rt = (RectTransform)card.transform;
        rt.sizeDelta = size;
        AddImage(card, _insetSprite, Color.white);

        // Preview, clipped to a rounded frame.
        float previewH = (size.x - 2f * pad) * 0.64f; // a little wider than the 4:3 picture, which is cropped to fill
        GameObject frame = NewUI("Preview Frame", rt);
        var fr = (RectTransform)frame.transform;
        fr.anchorMin = new Vector2(0f, 1f);
        fr.anchorMax = new Vector2(1f, 1f);
        fr.pivot = new Vector2(0.5f, 1f);
        fr.anchoredPosition = new Vector2(0f, -pad);
        fr.sizeDelta = new Vector2(-2f * pad, previewH);
        AddImage(frame, _insetSprite, Color.white);
        frame.AddComponent<Mask>().showMaskGraphic = false;

        GameObject pic = NewUI("Preview", fr);
        Stretch((RectTransform)pic.transform);
        var picImage = pic.AddComponent<Image>();
        var fill = pic.AddComponent<AspectRatioFitter>();
        fill.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;
        fill.aspectRatio = 4f / 3f;
        picImage.sprite = preview;
        picImage.color = preview == null ? new Color(0.55f, 0.72f, 0.62f) : dimPreview ? new Color(0.55f, 0.55f, 0.55f) : Color.white;
        picImage.raycastTarget = false;

        // Name and blurb.
        float textTop = pad + previewH + 12f;
        TMP_Text name = AddText(rt, "Name", 40f, LightText, FontStyles.Bold);
        PinTop((RectTransform)name.transform, textTop, 52f, pad + 6f);
        SetText(name, title);

        TMP_Text blurb = AddText(rt, "Blurb", 26f, GoldText, FontStyles.Normal);
        blurb.enableWordWrapping = true;
        blurb.alignment = TextAlignmentOptions.Top;
        var br = (RectTransform)blurb.transform;
        br.anchorMin = Vector2.zero;
        br.anchorMax = Vector2.one;
        br.offsetMin = new Vector2(pad + 6f, pad + ButtonH + 14f);
        br.offsetMax = new Vector2(-(pad + 6f), -(textTop + 58f));
        SetText(blurb, blurbText);

        // Button: ad icon and label laid out as one centred group, so they always line up.
        GameObject buttonGo = NewUI("Fly Button", rt);
        var bRt = (RectTransform)buttonGo.transform;
        bRt.anchorMin = new Vector2(0f, 0f);
        bRt.anchorMax = new Vector2(1f, 0f);
        bRt.pivot = new Vector2(0.5f, 0f);
        bRt.anchoredPosition = new Vector2(0f, pad);
        bRt.sizeDelta = new Vector2(-2f * pad, ButtonH);
        Image bImage = AddImage(buttonGo, available ? _buttonSprite : _buttonOffSprite, Color.white);
        var button = buttonGo.AddComponent<Button>();
        button.targetGraphic = bImage;
        button.interactable = available;
        if (available && onClick != null) button.onClick.AddListener(() => onClick());

        var group = buttonGo.AddComponent<HorizontalLayoutGroup>();
        group.childAlignment = TextAnchor.MiddleCenter;
        group.spacing = 14f;
        group.padding = new RectOffset(24, 24, 10, 16); // the sage sprite's lip sits at the bottom
        group.childControlWidth = group.childControlHeight = true;
        group.childForceExpandWidth = group.childForceExpandHeight = false;

        if (showAdIcon && _adIcon != null && !PremiumMembership.IsPremium)
        {
            GameObject icon = NewUI("Ad Icon", bRt);
            var iconImage = AddImage(icon, _adIcon, Color.white);
            iconImage.type = Image.Type.Simple;
            iconImage.preserveAspect = true;
            iconImage.raycastTarget = false;
            var le = icon.AddComponent<LayoutElement>();
            le.preferredWidth = le.minWidth = AdIconSize;
            le.preferredHeight = le.minHeight = AdIconSize;
        }

        TMP_Text label = AddText(bRt, "Label", 34f, LightText, FontStyles.Bold);
        label.alignment = TextAlignmentOptions.Midline;
        label.enableAutoSizing = false;
        label.overflowMode = TextOverflowModes.Ellipsis;
        var labelLe = label.gameObject.AddComponent<LayoutElement>();
        labelLe.flexibleWidth = 0f;
        labelLe.preferredHeight = AdIconSize;
        SetText(label, buttonText);

        return card;
    }

    // ─── Showing and hiding ───────────────────────────────────────────────────

    private void ChooseReturnHome()
    {
        Action home = _onReturnHome;
        _onPick = null;
        _onClose = null;
        _onReturnHome = null;
        GameSfx.Play(SoundEffect.PanelClose);
        SetVisible(false, animate: true);
        home?.Invoke();
    }

    private void Choose(CloudIslandTravel.Zone? zone)
    {
        Action<CloudIslandTravel.Zone> pick = _onPick;
        Action close = _onClose;
        _onPick = null;
        _onClose = null;
        _onReturnHome = null;
        GameSfx.Play(SoundEffect.PanelClose);
        SetVisible(false, animate: true);
        if (zone.HasValue) pick?.Invoke(zone.Value);
        else close?.Invoke();
    }

    private void SetVisible(bool visible, bool animate)
    {
        IsOpen = visible;
        if (!animate || !Application.isPlaying)
        {
            if (_motion != null) _motion.SetVisibleImmediate(visible);
            else _window.gameObject.SetActive(visible);
            _dim.SetActive(visible);
            return;
        }

        EnsureMotion();
        if (visible)
        {
            _dim.SetActive(true);
            _motion.Show();
        }
        else if (_motion.IsVisible)
        {
            _motion.Hide(() => { if (!IsOpen) _dim.SetActive(false); });
        }
        else
        {
            _dim.SetActive(false);
        }
    }

    private void EnsureMotion()
    {
        if (_motion != null) return;
        GameObject window = _window.gameObject;
        if (!window.TryGetComponent(out _motion)) _motion = window.AddComponent<UIPanelMotion>();
        _motion.preset = UIPanelMotion.Preset.Pop;
        if (!_dim.TryGetComponent(out CanvasGroup group)) group = _dim.AddComponent<CanvasGroup>();
        _motion.backdrop = group;
        _motion.backdropAlphaOverride = 1f;
        _motion.CaptureRest();
    }

    // ─── Helpers ──────────────────────────────────────────────────────────────

    private static GameObject NewUI(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return go;
    }

    private static void Stretch(RectTransform rt, float inset = 0f)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.offsetMin = new Vector2(inset, inset);
        rt.offsetMax = new Vector2(-inset, -inset);
    }

    private static void Inset(RectTransform rt, float left, float bottom, float right, float top)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = new Vector2(left, bottom);
        rt.offsetMax = new Vector2(-right, -top);
    }

    private static void PinTop(RectTransform rt, float top, float height, float side)
    {
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(1f, 1f);
        rt.pivot = new Vector2(0.5f, 1f);
        rt.anchoredPosition = new Vector2(0f, -top);
        rt.sizeDelta = new Vector2(-2f * side, height);
    }

    private static Image AddImage(GameObject go, Sprite sprite, Color color)
    {
        var image = go.AddComponent<Image>();
        image.sprite = sprite;
        image.color = color;
        image.type = sprite != null && sprite.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;
        return image;
    }

    private TMP_Text AddText(Transform parent, string name, float size, Color color, FontStyles style)
    {
        GameObject go = NewUI(name, parent);
        Stretch((RectTransform)go.transform);
        var text = go.AddComponent<TextMeshProUGUI>();
        text.font = _font;
        text.fontSize = size;
        text.enableAutoSizing = true;
        text.fontSizeMin = size * 0.55f;
        text.fontSizeMax = size;
        text.color = color;
        text.fontStyle = style;
        text.alignment = TextAlignmentOptions.Center;
        text.enableWordWrapping = false;
        text.raycastTarget = false;
        return text;
    }

    private static Sprite SpriteOf(GameObject go) => go != null ? SpriteOf(go.transform) : null;

    private static Sprite SpriteOf(Transform t)
    {
        Image image = t != null ? t.GetComponent<Image>() : null;
        return image != null ? image.sprite : null;
    }

    private static void SetText(TMP_Text text, string value)
    {
        if (text != null) LocalizedRendering.SetText(text, value ?? string.Empty);
    }
}
