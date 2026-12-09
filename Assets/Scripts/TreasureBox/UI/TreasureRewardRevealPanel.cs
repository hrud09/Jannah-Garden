using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The reward reveal shown after every treasure box the player opens: the tier's reward drawn as a
/// dark silhouette that fills in with the real artwork from the bottom up, as far as the tier is
/// unlocked. One box of three fills it a third, two fills it two thirds, the third finishes it and
/// hands the reward over.
///
/// <para>This replaces the 3D puzzle-piece reveal that used to burst out of the box in the world. The
/// old one asked the player to read three ghosted thirds of a spinning model against bright sand; this
/// states the same progress as a percentage, in a panel, the way the genre does it - so the reason to
/// come back for the next box is legible at a glance.</para>
///
/// <para>Nothing is authored in the scene: <see cref="Show"/> builds the canvas and its contents the
/// first time it is called and reuses them afterwards. The artwork comes from the reward's baked
/// <c>revealSprite</c> (see Editor/TreasureRevealSpriteBaker), falling back to its shop
/// <c>itemIcon</c>.</para>
/// </summary>
public class TreasureRewardRevealPanel : MonoBehaviour
{
    // ─── Tuning ───────────────────────────────────────────────────────────────

    private const float FillDuration = 0.9f;
    private const float HoldDuration = 2.2f;
    private const float FadeDuration = 0.25f;
    private const int SortingOrder = 4000;

    /// <summary>Everything the panel builds goes on the UI layer, so UI-only cameras can see it.</summary>
    private static readonly int UILayer = LayerMask.NameToLayer("UI");

    /// <summary>Ink on the gold ribbon and the Claim button - the kit's dark bark brown.</summary>
    private static readonly Color InkOnGold = new Color(0.22f, 0.15f, 0.05f, 1f);

    /// <summary>Body text on the jade plate.</summary>
    private static readonly Color Cream = new Color(0.96f, 0.93f, 0.85f, 1f);

    private static readonly Color Gold = new Color(0.96f, 0.80f, 0.39f, 1f);

    /// <summary>Stand-ins used only when the skin asset has not been built.</summary>
    private static readonly Color PlainBackdrop = new Color(0.02f, 0.03f, 0.04f, 0.82f);
    private static readonly Color PlainPlate = new Color(0.09f, 0.13f, 0.12f, 0.98f);
    private static readonly Color PlainTrack = new Color(1f, 1f, 1f, 0.14f);

    // ─── Built parts ──────────────────────────────────────────────────────────

    private static TreasureRewardRevealPanel _instance;

    private CanvasGroup _group;
    private Image _silhouette;
    private Image _fill;
    private Image _edgeGlow;
    private RectTransform _artRect;
    private Image _barFill;
    private RectTransform _barFillRect;
    private Image _dismissPlate;
    private Image _divider;
    private TreasureRevealSkin _skin;
    private TMP_Text _titleText;
    private TMP_Text _counterText;
    private TMP_Text _nameText;
    private Button _dismissButton;
    private TMP_Text _dismissLabel;

    private Coroutine _running;

    /// <summary>Closed over by the dismiss button so a tap can end the hold early.</summary>
    private bool _dismissRequested;

    /// <summary>Run once the finished panel has closed - the manager hands the reward to placement.</summary>
    private System.Action _onClaimed;

    /// <summary>Set while the finished reward is on show, when only Claim may close the panel.</summary>
    private bool _awaitingClaim;

    // ─── Entry point ──────────────────────────────────────────────────────────

    /// <summary>
    /// Shows the reveal for one box being opened. <paramref name="fromCount"/> is how many boxes of the
    /// tier were open before it, <paramref name="toCount"/> how many are open now - the artwork fills
    /// between those two fractions of <paramref name="total"/>, so the player watches the step happen
    /// rather than finding the panel already part-filled. At <paramref name="toCount"/> ==
    /// <paramref name="total"/> the silhouette drops away entirely and the panel waits for a tap on
    /// Claim instead of closing itself.
    /// </summary>
    public static bool Show(TreasureBoxRewardItemData reward, TreasureBoxTier tier,
                            int fromCount, int toCount, int total, System.Action onClaimed = null)
    {
        if (reward == null || total <= 0) return false;

        Sprite art = TreasureRewardSilhouette.ArtFor(reward);
        if (art == null)
        {
            Debug.LogWarning("[TreasureRewardRevealPanel] Reward '" + reward.itemID +
                             "' has neither a revealSprite nor an itemIcon; nothing to reveal.");
            return false;
        }

        if (_instance == null)
        {
            var go = new GameObject("Treasure Reward Reveal");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<TreasureRewardRevealPanel>();
            _instance.Build();
        }

        _instance.Play(reward, art, tier, fromCount, toCount, total, onClaimed);
        return true;
    }

    // ─── Playback ─────────────────────────────────────────────────────────────

    private void Play(TreasureBoxRewardItemData reward, Sprite art, TreasureBoxTier tier,
                      int fromCount, int toCount, int total, System.Action onClaimed)
    {
        _onClaimed = onClaimed;
        fromCount = Mathf.Clamp(fromCount, 0, total);
        toCount = Mathf.Clamp(toCount, fromCount, total);
        bool complete = toCount >= total;

        ApplyState(reward, art, tier, fromCount, total, complete);

        gameObject.SetActive(true);
        if (_running != null) StopCoroutine(_running);
        _running = StartCoroutine(Run(fromCount, toCount, total, complete));
    }

    /// <summary>
    /// Dresses the panel for one progress step without animating it: the sprites, the strings, the
    /// button plate and the fill. <see cref="Play"/> calls it for the step it is about to animate away
    /// from, and the editor preview calls it to freeze a step for a screenshot.
    /// </summary>
    private void ApplyState(TreasureBoxRewardItemData reward, Sprite art, TreasureBoxTier tier,
                            int count, int total, bool complete)
    {
        _silhouette.sprite = art;
        _fill.sprite = art;
        _silhouette.color = TreasureRewardSilhouette.LockedColor;
        _fill.color = Color.white;
        FitArt(art);

        LocalizedRendering.SetText(_titleText, TreasureBoxData.GetLocalizedTierBoxFallback(tier));
        LocalizedRendering.SetText(_counterText, Loc("treasurebox.reveal_progress", "{0} of {1} unlocked",
                                                     count, total));
        LocalizedRendering.SetText(_nameText, complete ? reward.LocalizedName : string.Empty);
        LocalizedRendering.SetText(_dismissLabel, complete
            ? Loc("treasurebox.reveal_claim", "Claim")
            : Loc("treasurebox.reveal_continue", "Continue"));

        // The flourish and the reward's name share that line: one stands in for the other.
        _nameText.gameObject.SetActive(complete);
        if (_divider != null) _divider.gameObject.SetActive(!complete);
        _dismissButton.gameObject.SetActive(true);

        // Claim is the one action worth a gold plate; Continue is a way out of a panel that has
        // already said what it came to say.
        Sprite plate = complete ? Skin(x => x.buttonPrimary) : Skin(x => x.buttonSecondary);
        if (plate != null) _dismissPlate.sprite = plate;
        _dismissLabel.color = complete ? InkOnGold : Cream;

        SetFill(total > 0 ? (float)count / total : 0f);
    }

    private IEnumerator Run(int fromCount, int toCount, int total, bool complete)
    {
        _dismissRequested = false;
        _group.alpha = 0f;
        _group.blocksRaycasts = true;

        for (float t = 0f; t < FadeDuration; t += Time.unscaledDeltaTime)
        {
            _group.alpha = Mathf.Clamp01(t / FadeDuration);
            yield return null;
        }
        _group.alpha = 1f;

        float from = (float)fromCount / total;
        float to = (float)toCount / total;

        GameSfx.Play(SoundEffect.TreasureBoxRewardReveal);

        // The step itself is the moment worth watching, so it eases out with a small overshoot and
        // settles rather than sliding linearly into place.
        for (float t = 0f; t < FillDuration; t += Time.unscaledDeltaTime)
        {
            float k = Mathf.Clamp01(t / FillDuration);
            SetFill(Mathf.Lerp(from, to, BackOut(k)));
            SetCounter(Mathf.Lerp(fromCount, toCount, k), total);
            yield return null;
        }
        SetFill(to);
        SetCounter(toCount, total);

        if (complete)
        {
            // Nothing left to imply: the silhouette goes, the reward stands in full colour, and the
            // panel waits for the player to take it rather than timing out behind their back.
            _silhouette.enabled = false;
            _edgeGlow.enabled = false;
            GameSfx.Play(SoundEffect.TreasureBoxSetComplete);

            // The finished reward is the one screen the player must act on: a stray tap on the scrim
            // would hand it to placement without them ever reading what they won.
            _awaitingClaim = true;
            yield return Punch(1.12f, 0.35f);
            while (!_dismissRequested) yield return null;
            _awaitingClaim = false;
        }
        else
        {
            for (float t = 0f; t < HoldDuration && !_dismissRequested; t += Time.unscaledDeltaTime)
                yield return null;
        }

        for (float t = 0f; t < FadeDuration; t += Time.unscaledDeltaTime)
        {
            _group.alpha = 1f - Mathf.Clamp01(t / FadeDuration);
            yield return null;
        }

        _group.alpha = 0f;
        _group.blocksRaycasts = false;
        _silhouette.enabled = true;
        _edgeGlow.enabled = true;
        gameObject.SetActive(false);
        _running = null;

        // Last, and only once the panel is out of the way: placement needs the garden to itself.
        if (complete)
        {
            System.Action claimed = _onClaimed;
            _onClaimed = null;
            claimed?.Invoke();
        }
    }

    private IEnumerator Punch(float peak, float duration)
    {
        for (float t = 0f; t < duration; t += Time.unscaledDeltaTime)
        {
            float k = t / duration;
            _artRect.localScale = Vector3.one * Mathf.Lerp(peak, 1f, k * k);
            yield return null;
        }
        _artRect.localScale = Vector3.one;
    }

    /// <summary>Drives both readings of the reward - the clipped artwork and the bar - off one value.</summary>
    private void SetFill(float fraction)
    {
        fraction = Mathf.Clamp01(fraction);
        _fill.fillAmount = fraction;

        // The bar is a sliced sprite, so it is cut by width rather than by fillAmount; below the
        // width of its two end caps there is nothing honest to draw, so it is hidden instead.
        _barFillRect.anchorMax = new Vector2(fraction, 1f);
        _barFill.enabled = fraction > 0.001f;

        // The glow rides the fill's top edge, so the uncovering reads as something happening to the
        // reward rather than a crop moving.
        var edge = _edgeGlow.rectTransform;
        edge.anchorMin = new Vector2(0f, fraction);
        edge.anchorMax = new Vector2(1f, fraction);
        _edgeGlow.enabled = fraction > 0.001f && fraction < 0.999f;
    }

    private void SetCounter(float count, int total)
    {
        LocalizedRendering.SetText(_counterText,
            Loc("treasurebox.reveal_progress", "{0} of {1} unlocked", Mathf.RoundToInt(count), total));
    }

    /// <summary>Letterboxes the artwork into the art frame so a wide reward is not stretched tall.</summary>
    private void FitArt(Sprite art)
    {
        const float box = 330f;
        float aspect = art.rect.height > 0f ? art.rect.width / art.rect.height : 1f;
        Vector2 size = aspect >= 1f ? new Vector2(box, box / aspect) : new Vector2(box * aspect, box);
        // Only the frame is resized; both copies stretch to it, so they stay pixel-aligned and the
        // fill's clip cuts the silhouette exactly where the artwork says it should.
        _artRect.sizeDelta = size;
    }

    private static float BackOut(float x)
    {
        const float c1 = 1.7f, c3 = c1 + 1f;
        return 1f + c3 * Mathf.Pow(x - 1f, 3f) + c1 * Mathf.Pow(x - 1f, 2f);
    }

    private static string Loc(string key, string fallback, params object[] args)
    {
        var loc = LocalizationManager.Instance;
        string template = loc != null ? loc.GetOrDefault(key, fallback) : fallback;
        return args != null && args.Length > 0 ? string.Format(template, args) : template;
    }

    // ─── Construction ─────────────────────────────────────────────────────────

    private void Build()
    {
        // The game runs landscape, and everything the panel is measured against - the confirmation
        // panel, the shop - is authored to this.
        var canvasGo = new GameObject("Canvas", typeof(RectTransform));
        canvasGo.layer = UILayer;
        canvasGo.transform.SetParent(transform, false);

        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = SortingOrder;

        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;
        canvasGo.AddComponent<GraphicRaycaster>();

        _group = canvasGo.AddComponent<CanvasGroup>();
        _group.alpha = 0f;
        _group.blocksRaycasts = false;

        RectTransform root = canvasGo.GetComponent<RectTransform>();
        _skin = TreasureRevealSkin.Load();

        Image backdrop = MakePlate(root, "Backdrop", Skin(s => s.scrim), PlainBackdrop);
        Stretch(backdrop.rectTransform);
        backdrop.raycastTarget = true;

        RectTransform card = MakePlate(root, "Card", Skin(s => s.panel), PlainPlate).rectTransform;
        card.anchorMin = card.anchorMax = new Vector2(0.5f, 0.5f);
        card.pivot = new Vector2(0.5f, 0.5f);
        card.sizeDelta = new Vector2(760f, 880f);

        TMP_FontAsset font = HarfBuzzFontRegistry.GetFontAsset(AppLocale.en);

        // The rosette straddles the plate's top edge, the way JannahUIDecorate dresses the authored
        // popups - it is the kit's signature, and the panel reads as a stranger without it.
        Sprite medallion = Skin(s => s.medallion);
        if (medallion != null)
        {
            Image rosette = MakePlate(card, "Medallion", medallion, Color.white);
            Anchor(rosette.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, 10f), new Vector2(140f, 140f));
            rosette.type = Image.Type.Simple;
        }

        Image ribbon = MakePlate(card, "Title Ribbon", Skin(s => s.ribbon), Color.clear);
        Anchor(ribbon.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, -78f), new Vector2(560f, 92f));

        bool onGold = Skin(s => s.ribbon) != null;
        _titleText = MakeText(ribbon.rectTransform, "Title", font, 40f, FontWeight.Bold,
                              onGold ? InkOnGold : Gold);
        Stretch(_titleText.rectTransform);
        _titleText.margin = new Vector4(40f, 10f, 40f, 14f);

        // The reward sits in the kit's recessed window, so the silhouette reads as something held
        // inside the panel rather than printed on it.
        Image well = MakePlate(card, "Reward Well", Skin(s => s.inset), Color.clear);
        Anchor(well.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, -336f), new Vector2(560f, 390f));

        // The art frame is one rect holding the two copies of the reward, so the punch at completion
        // scales both together and the fill's clip stays aligned with the silhouette underneath.
        var artGo = new GameObject("Art", typeof(RectTransform));
        artGo.layer = UILayer;
        artGo.transform.SetParent(well.rectTransform, false);
        _artRect = artGo.GetComponent<RectTransform>();
        _artRect.anchorMin = _artRect.anchorMax = new Vector2(0.5f, 0.5f);
        _artRect.pivot = new Vector2(0.5f, 0.5f);
        _artRect.anchoredPosition = Vector2.zero;

        _silhouette = MakeImage(_artRect, "Silhouette", TreasureRewardSilhouette.LockedColor);
        Stretch(_silhouette.rectTransform);
        _silhouette.preserveAspect = true;

        _fill = MakeImage(_artRect, "Fill", Color.white);
        Stretch(_fill.rectTransform);
        _fill.preserveAspect = true;
        _fill.type = Image.Type.Filled;
        _fill.fillMethod = Image.FillMethod.Vertical;
        _fill.fillOrigin = (int)Image.OriginVertical.Bottom;

        _edgeGlow = MakeImage(_artRect, "Edge Glow", new Color(Gold.r, Gold.g, Gold.b, 0.55f));
        var edge = _edgeGlow.rectTransform;
        edge.pivot = new Vector2(0.5f, 0.5f);
        edge.anchorMin = new Vector2(0f, 0f);
        edge.anchorMax = new Vector2(1f, 0f);
        edge.sizeDelta = new Vector2(0f, 4f);
        edge.anchoredPosition = Vector2.zero;

        // The window frame goes over the reward, so its carved edge reads as something the reward
        // sits behind. Built last for that reason.
        Sprite frameSprite = Skin(x => x.frame);
        if (frameSprite != null)
        {
            Image frame = MakePlate(well.rectTransform, "Reward Frame", frameSprite, Color.white);
            Stretch(frame.rectTransform);
        }

        // The flourish fills the gap under the window while the set is unfinished, where the reward's
        // name will eventually sit.
        Sprite flourish = Skin(x => x.divider);
        if (flourish != null)
        {
            _divider = MakePlate(card, "Divider", flourish, Color.clear);
            Anchor(_divider.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, -570f), new Vector2(420f, 34f));
        }

        _nameText = MakeText(card, "Reward Name", font, 44f, FontWeight.Bold, Gold);
        Anchor(_nameText.rectTransform, new Vector2(0.5f, 0f), new Vector2(0f, 300f), new Vector2(600f, 60f));

        Image track = MakePlate(card, "Bar Track", Skin(x => x.sliderTrack), PlainTrack);
        Anchor(track.rectTransform, new Vector2(0.5f, 0f), new Vector2(0f, 232f), new Vector2(520f, 30f));

        // Width-driven rather than Image.Type.Filled: a filled image cannot 9-slice, and the kit's
        // fill has carved end caps that smear if it is stretched as one quad.
        _barFill = MakePlate(track.rectTransform, "Bar Fill", Skin(x => x.sliderFill), Gold);
        _barFillRect = _barFill.rectTransform;
        _barFillRect.anchorMin = Vector2.zero;
        _barFillRect.anchorMax = new Vector2(1f, 1f);
        _barFillRect.pivot = new Vector2(0f, 0.5f);
        _barFillRect.offsetMin = Vector2.zero;
        _barFillRect.offsetMax = Vector2.zero;

        _counterText = MakeText(card, "Counter", font, 30f, FontWeight.Medium, Cream);
        Anchor(_counterText.rectTransform, new Vector2(0.5f, 0f), new Vector2(0f, 178f), new Vector2(600f, 42f));

        _dismissPlate = MakePlate(card, "Dismiss", Skin(x => x.buttonSecondary), Gold);
        Anchor(_dismissPlate.rectTransform, new Vector2(0.5f, 0f), new Vector2(0f, 84f), new Vector2(400f, 110f));
        _dismissPlate.raycastTarget = true;
        _dismissButton = _dismissPlate.gameObject.AddComponent<Button>();
        _dismissButton.targetGraphic = _dismissPlate;
        _dismissButton.onClick.AddListener(() => _dismissRequested = true);

        _dismissLabel = MakeText(_dismissPlate.rectTransform, "Label", font, 36f, FontWeight.Bold, Cream);
        Stretch(_dismissLabel.rectTransform);
        _dismissLabel.margin = new Vector4(36f, 8f, 36f, 18f);
        _dismissLabel.alignment = TextAlignmentOptions.Center;

        // Tapping anywhere outside the button ends a mid-progress hold too, which is what players
        // reach for first when they have seen the step land.
        var backdropButton = backdrop.gameObject.AddComponent<Button>();
        backdropButton.transition = Selectable.Transition.None;
        backdropButton.onClick.AddListener(() => { if (!_awaitingClaim) _dismissRequested = true; });

        gameObject.SetActive(false);
    }

    /// <summary>
    /// One sprite off the skin, or null when the skin has not been built. Taken through a selector so
    /// a missing asset is one null check here instead of one at every call site.
    /// </summary>
    private Sprite Skin(System.Func<TreasureRevealSkin, Sprite> pick)
    {
        return _skin != null ? pick(_skin) : null;
    }

    /// <summary>
    /// A kit plate: the sprite 9-sliced at its authored borders, or <paramref name="fallback"/> as a
    /// plain rect when the kit sprite is missing. A fallback of <see cref="Color.clear"/> means the
    /// element is decoration the panel can do without.
    /// </summary>
    private static Image MakePlate(RectTransform parent, string name, Sprite sprite, Color fallback)
    {
        Image image = MakeImage(parent, name, sprite != null ? Color.white : fallback);
        if (sprite == null) return image;

        image.sprite = sprite;
        image.type = sprite.border == Vector4.zero ? Image.Type.Simple : Image.Type.Sliced;
        return image;
    }

    private static Image MakeImage(RectTransform parent, string name, Color color)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.layer = UILayer;
        go.transform.SetParent(parent, false);
        var image = go.AddComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    private static TMP_Text MakeText(RectTransform parent, string name, TMP_FontAsset font,
                                     float size, FontWeight weight, Color color)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.layer = UILayer;
        go.transform.SetParent(parent, false);
        var text = go.AddComponent<TextMeshProUGUI>();
        if (font != null) text.font = font;
        text.fontSize = size;
        text.fontWeight = weight;
        text.color = color;
        text.alignment = TextAlignmentOptions.Center;
        text.textWrappingMode = TextWrappingModes.Normal;
        text.overflowMode = TextOverflowModes.Ellipsis;
        text.enableAutoSizing = true;
        text.fontSizeMin = size * 0.6f;
        text.fontSizeMax = size;
        text.raycastTarget = false;
        return text;
    }

    private static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }

    private static void Anchor(RectTransform rect, Vector2 anchor, Vector2 position, Vector2 size)
    {
        rect.anchorMin = rect.anchorMax = anchor;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
    }

#if UNITY_EDITOR
    /// <summary>
    /// Editor-only: builds a throwaway copy of the panel, frozen at <paramref name="count"/> of
    /// <paramref name="total"/> boxes, for Editor/TreasureRevealPanelPreview to photograph. It is not
    /// the shared instance and does not survive the capture.
    /// </summary>
    public static GameObject CreatePreview(TreasureBoxRewardItemData reward, TreasureBoxTier tier,
                                           int count, int total)
    {
        Sprite art = TreasureRewardSilhouette.ArtFor(reward);
        if (art == null) return null;

        var go = new GameObject("Treasure Reward Reveal (Preview)");
        var panel = go.AddComponent<TreasureRewardRevealPanel>();
        panel.Build();
        panel.ApplyState(reward, art, tier, count, total, count >= total);

        if (count >= total)
        {
            panel._silhouette.enabled = false;
            panel._edgeGlow.enabled = false;
        }

        panel._group.alpha = 1f;
        go.SetActive(true);
        return go;
    }
#endif
}
