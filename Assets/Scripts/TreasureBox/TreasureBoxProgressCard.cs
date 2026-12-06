using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Card under the Zone Card naming the reward the player is working towards in the current,
/// unfinished treasure box tier ("Willow Tree — 1/3") and which tier it comes from.
///
/// <para>Shown only while a tier is partly opened (1 or 2 of 3). The spine takes the tier colour and
/// the card's background warms towards it with every box opened, so progress reads before the text.</para>
///
/// <para>Like <see cref="GardenAreaBanner"/>, the card is built once in edit mode
/// ("Build Treasure Box Card" on the context menu) and saved with the scene; nothing is spawned at
/// runtime.</para>
/// </summary>
public class TreasureBoxProgressCard : MonoBehaviour
{
    [Header("Placement")]
    [Tooltip("Kept directly beneath this — the Zone Caption, so the card follows it as the minimap resizes.")]
    public RectTransform anchorUnder;
    public float gapUnderAnchor = 8f;

    [Header("Card")]
    public Sprite cardSprite;
    [Tooltip("Background tint with no boxes opened. It moves towards the tier colour as boxes open.")]
    public Color cardColor = Color.white;
    [Tooltip("How far the background moves towards the tier colour once the tier is complete (0–1).")]
    [Range(0f, 1f)] public float tierTintStrength = 0.6f;
    public float cardHeight = 72f;
    public float cardPadding = 12f;
    public float accentWidth = 6f;
    public Color nameColor = new Color(0.98f, 0.96f, 0.93f, 1f);
    public float nameFontSize = 23f;
    public float statusFontSize = 15f;

    [Header("Card parts (built in edit mode)")]
    [SerializeField] private RectTransform _card;
    [SerializeField] private Image _background;
    [SerializeField] private Image _accent;
    [SerializeField] private TMP_Text _nameText;
    [SerializeField] private TMP_Text _statusText;

    private bool _laidOutRtl;
    private bool _hasLayout;
    private bool _dirty = true;

    private static readonly Vector3[] s_corners = new Vector3[4];

    private void OnEnable()
    {
        TreasureBoxManager.OnStateChanged += MarkDirty;
        TreasureBoxManager.OnBoxOpened += HandleBoxOpened;
        TreasureBoxManager.OnSetCompleted += HandleSetCompleted;
        LocalizationManager.OnLocaleChanged += MarkDirty;
        _dirty = true;
    }

    private void OnDisable()
    {
        TreasureBoxManager.OnStateChanged -= MarkDirty;
        TreasureBoxManager.OnBoxOpened -= HandleBoxOpened;
        TreasureBoxManager.OnSetCompleted -= HandleSetCompleted;
        LocalizationManager.OnLocaleChanged -= MarkDirty;
    }

    private void Start()
    {
        if (_card != null) _card.gameObject.SetActive(false);
    }

    private void MarkDirty() => _dirty = true;
    private void HandleBoxOpened(TreasureBoxTier t, int s, TreasureBoxData d) => _dirty = true;
    private void HandleSetCompleted(TreasureBoxTier t, TreasureBoxData d) => _dirty = true;

    private void Update()
    {
        // The manager may finish loading after us without raising an event; recheck until it is up.
        if (_dirty) Refresh();
        FollowAnchor();
    }

    private void Refresh()
    {
        if (_card == null) return;

        TreasureBoxManager manager = TreasureBoxManager.Instance;
        LocalizationManager loc = LocalizationManager.Instance;
        if (manager == null || loc == null) { _card.gameObject.SetActive(false); return; }

        _dirty = false;

        TreasureBoxTierState state;
        if (!manager.TryGetActiveTier(out TreasureBoxTier tier) ||
            (state = SafeState(manager, tier)) == null ||
            state.openedCount <= 0 || state.IsSetComplete)
        {
            _card.gameObject.SetActive(false);
            return;
        }

        TreasureBoxRewardItemData reward = manager.GetCurrentCycleReward(tier);
        TreasureBoxData data = manager.GetBoxData(tier);

        int total = TreasureBoxManager.SLOTS_PER_TIER;
        int opened = Mathf.Clamp(state.openedCount, 0, total);

        string tierName = data != null ? data.LocalizedTierDisplayName : TreasureBoxData.GetLocalizedTierBoxFallback(tier);
        string rewardName = reward != null ? reward.LocalizedName : tierName;

        string name = string.Format(
            loc.GetOrDefault("treasurebox.card.progress_format", "{0} - {1}/{2}"), rewardName, opened, total);
        string status = string.Format(
            loc.GetOrDefault("treasurebox.card.status_format", "{0} · {1} of {2} opened"), tierName, opened, total);

        Color tierColor = manager.GetTierColor(tier);
        float t = tierTintStrength * opened / total;

        if (_background != null) _background.color = Color.Lerp(cardColor, tierColor * cardColor, t);
        if (_accent != null) _accent.color = tierColor;
        _nameText.color = nameColor;
        _statusText.color = tierColor;

        ApplyDirection(loc.IsRightToLeft);
        LocalizedRendering.SetText(_nameText, name);
        LocalizedRendering.SetText(_statusText, status);

        if (!_card.gameObject.activeSelf) _card.gameObject.SetActive(true);
    }

    private static TreasureBoxTierState SafeState(TreasureBoxManager manager, TreasureBoxTier tier)
    {
        try { return manager.GetTierState(tier); }
        catch (System.NullReferenceException) { return null; }
    }

    // ═══ Layout ════════════════════════════════════════════════════════════

    private void ApplyDirection(bool rtl)
    {
        if (_card == null || _accent == null) return;
        if (_hasLayout && _laidOutRtl == rtl) return;
        _laidOutRtl = rtl;
        _hasLayout = true;

        RectTransform accent = _accent.rectTransform;
        accent.anchorMin = new Vector2(rtl ? 1f : 0f, 0f);
        accent.anchorMax = new Vector2(rtl ? 1f : 0f, 1f);
        accent.pivot = new Vector2(rtl ? 1f : 0f, 0.5f);
        accent.sizeDelta = new Vector2(accentWidth, -cardPadding * 2f);
        accent.anchoredPosition = new Vector2(rtl ? -cardPadding : cardPadding, 0f);

        float lead = cardPadding * 1.5f + accentWidth;
        float trail = cardPadding;

        Layout(_nameText.rectTransform, rtl, lead, trail, new Vector2(0f, 0.5f), new Vector2(1f, 1f), -cardPadding * 0.5f, 0f);
        Layout(_statusText.rectTransform, rtl, lead, trail, new Vector2(0f, 0f), new Vector2(1f, 0.5f), 0f, cardPadding * 0.5f);

        _nameText.alignment = rtl ? TextAlignmentOptions.BottomRight : TextAlignmentOptions.BottomLeft;
        _statusText.alignment = rtl ? TextAlignmentOptions.TopRight : TextAlignmentOptions.TopLeft;
    }

    private static void Layout(RectTransform rect, bool rtl, float lead, float trail,
                               Vector2 anchorMin, Vector2 anchorMax, float top, float bottom)
    {
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        float left = rtl ? trail : lead;
        float right = rtl ? lead : trail;
        rect.offsetMin = new Vector2(left, bottom);
        rect.offsetMax = new Vector2(-right, top);
    }

    private float MinimumCardHeight() => nameFontSize * 1.3f + statusFontSize * 1.35f + cardPadding * 2f;

    /// <summary>Keeps this rect's top edge just under <see cref="anchorUnder"/>, same width.</summary>
    private void FollowAnchor()
    {
        if (anchorUnder == null) return;
        var self = transform as RectTransform;
        var parent = self != null ? self.parent as RectTransform : null;
        if (self == null || parent == null) return;

        anchorUnder.GetWorldCorners(s_corners);
        Vector3 bottomLeft = parent.InverseTransformPoint(s_corners[0]);
        Vector3 bottomRight = parent.InverseTransformPoint(s_corners[3]);

        var size = new Vector2(Mathf.Abs(bottomRight.x - bottomLeft.x), Mathf.Max(cardHeight, MinimumCardHeight()));
        if (self.sizeDelta != size) self.sizeDelta = size;

        Vector2 topLeft = new Vector2(Mathf.Min(bottomLeft.x, bottomRight.x), bottomLeft.y - gapUnderAnchor);
        Vector2 pivotOffset = new Vector2(self.rect.width * self.pivot.x, -self.rect.height * (1f - self.pivot.y));
        Vector2 anchorReference = new Vector2(
            Mathf.Lerp(-parent.rect.width * parent.pivot.x, parent.rect.width * (1f - parent.pivot.x),
                (self.anchorMin.x + self.anchorMax.x) * 0.5f),
            Mathf.Lerp(-parent.rect.height * parent.pivot.y, parent.rect.height * (1f - parent.pivot.y),
                (self.anchorMin.y + self.anchorMax.y) * 0.5f));

        Vector2 anchored = topLeft + pivotOffset - anchorReference;
        if (self.anchoredPosition != anchored) self.anchoredPosition = anchored;
    }

#if UNITY_EDITOR
    /// <summary>Builds (or rebuilds) the card under this object in edit mode and wires the references.</summary>
    public void BuildCardInEditor(TMP_FontAsset font)
    {
        var self = transform as RectTransform;
        if (self == null) return;

        if (_card != null) UnityEditor.Undo.DestroyObjectImmediate(_card.gameObject);
        Transform stale = self.Find("Treasure Box Card");
        if (stale != null) UnityEditor.Undo.DestroyObjectImmediate(stale.gameObject);

        var go = new GameObject("Treasure Box Card", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        UnityEditor.Undo.RegisterCreatedObjectUndo(go, "Build Treasure Box Card");
        go.layer = gameObject.layer;
        go.transform.SetParent(self, false);

        var card = go.GetComponent<RectTransform>();
        card.anchorMin = Vector2.zero;
        card.anchorMax = Vector2.one;
        card.offsetMin = Vector2.zero;
        card.offsetMax = Vector2.zero;

        var background = go.GetComponent<Image>();
        background.sprite = cardSprite;
        background.type = cardSprite != null ? Image.Type.Sliced : Image.Type.Simple;
        background.color = cardColor;
        background.raycastTarget = false;

        var accentGo = new GameObject("Accent", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        accentGo.layer = gameObject.layer;
        accentGo.transform.SetParent(card, false);
        var accent = accentGo.GetComponent<Image>();
        accent.raycastTarget = false;

        UnityEditor.Undo.RecordObject(this, "Build Treasure Box Card");
        _card = card;
        _background = background;
        _accent = accent;
        _nameText = BuildLine(card, "Name", font, nameFontSize, FontWeight.Bold);
        _statusText = BuildLine(card, "Status", font, statusFontSize, FontWeight.Medium);

        // Sample content so the card can be seen and laid out in the scene; Start() hides it.
        Color silver = new Color(0.9f, 0.9f, 0.9f);
        accent.color = silver;
        background.color = Color.Lerp(cardColor, silver * cardColor, tierTintStrength / 3f);
        _nameText.text = "Willow Tree - 1/3";
        _nameText.color = nameColor;
        _statusText.text = "Silver Box · 1 of 3 opened";
        _statusText.color = silver;

        _hasLayout = false;
        ApplyDirection(false);

        UnityEditor.Undo.RecordObject(self, "Build Treasure Box Card");
        self.sizeDelta = new Vector2(self.sizeDelta.x, Mathf.Max(cardHeight, MinimumCardHeight()));
        FollowAnchor();

        UnityEditor.EditorUtility.SetDirty(this);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
    }

    [ContextMenu("Build Treasure Box Card")]
    private void BuildCardFromMenu() => BuildCardInEditor(_nameText != null ? _nameText.font : null);

    private static TMP_Text BuildLine(RectTransform parent, string objectName, TMP_FontAsset font,
                                      float size, FontWeight weight)
    {
        var go = new GameObject(objectName, typeof(RectTransform));
        go.layer = parent.gameObject.layer;
        go.transform.SetParent(parent, false);

        var text = go.AddComponent<TextMeshProUGUI>();
        if (font != null) text.font = font;
        text.fontSize = size;
        text.fontWeight = weight;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.overflowMode = TextOverflowModes.Ellipsis;
        text.raycastTarget = false;
        return text;
    }
#endif
}
