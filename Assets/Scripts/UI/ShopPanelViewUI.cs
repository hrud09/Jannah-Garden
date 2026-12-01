using DG.Tweening;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Shared navigation and empty state for the two views inside the Shop panel.</summary>
public sealed class ShopPanelViewUI : MonoBehaviour
{
    private InGameShopManager owner;
    private RectTransform shopRoot;
    private RectTransform treasureRoot;
    private RectTransform navigationRoot;
    private RectTransform closeRoot;
    private RectTransform emptyRoot;
    private CanvasGroup shopGroup;
    private CanvasGroup treasureGroup;
    private Button shopButton;
    private Button treasureButton;
    private Button closeButton;
    private Image shopButtonImage;
    private Image treasureButtonImage;
    private TextMeshProUGUI shopLabel;
    private TextMeshProUGUI treasureLabel;
    private TextMeshProUGUI ownedLabel;
    private TextMeshProUGUI emptyTitle;
    private TextMeshProUGUI emptyHint;
    private Sprite normalButtonSprite;
    private Sprite activeButtonSprite;
    private Tween viewTween;
    private ShopPanelView currentView;
    private ShopItemCategory currentTier = ShopItemCategory.Silver;
    private int ownedCount;
    private int tierItemCount;
    private bool hasInventoryData = true;
    private bool initialized;

    public void Initialize(InGameShopManager shopManager, RectTransform panel,
        RectTransform shopView, RectTransform treasureView,
        RectTransform shopCategories, RectTransform treasureCategories,
        TMP_Text oldShopTitle, TMP_Text oldTreasureTitle,
        Sprite shopIcon, Sprite treasureIcon, Sprite emptySprite,
        Sprite normalSprite, Sprite selectedSprite)
    {
        if (initialized || panel == null || shopView == null || treasureView == null) return;
        initialized = true;
        owner = shopManager;
        shopRoot = shopView;
        treasureRoot = treasureView;
        normalButtonSprite = normalSprite;
        activeButtonSprite = selectedSprite != null ? selectedSprite : normalSprite;
        shopGroup = GetOrAddGroup(shopRoot.gameObject);
        treasureGroup = GetOrAddGroup(treasureRoot.gameObject);

        if (oldShopTitle != null) oldShopTitle.gameObject.SetActive(false);
        if (oldTreasureTitle != null) oldTreasureTitle.gameObject.SetActive(false);
        ConfigureCategoryRow(shopCategories);
        ConfigureCategoryRow(treasureCategories);
        ConfigureTreasureTabs();

        navigationRoot = NewRect("Shop View Navigation", panel);
        navigationRoot.anchorMin = new Vector2(0.22f, 1f);
        navigationRoot.anchorMax = new Vector2(0.78f, 1f);
        navigationRoot.pivot = new Vector2(0.5f, 1f);
        navigationRoot.sizeDelta = new Vector2(0f, 88f);
        navigationRoot.anchoredPosition = new Vector2(0f, -32f);
        var row = navigationRoot.gameObject.AddComponent<HorizontalLayoutGroup>();
        row.spacing = 16f;
        row.childAlignment = TextAnchor.MiddleCenter;
        row.childControlWidth = true;
        row.childControlHeight = true;
        row.childForceExpandWidth = true;
        row.childForceExpandHeight = true;

        TMP_Text fontSource = oldShopTitle != null ? oldShopTitle : oldTreasureTitle;
        shopButton = CreateViewButton("Shop View Button", navigationRoot, shopIcon, fontSource,
            out shopButtonImage, out shopLabel);
        treasureButton = CreateViewButton("Treasure View Button", navigationRoot, treasureIcon, fontSource,
            out treasureButtonImage, out treasureLabel);
        shopButton.onClick.AddListener(owner.ShowShopView);
        treasureButton.onClick.AddListener(owner.ShowTreasureInventoryView);

        CreateCloseButton(panel, fontSource);
        CreateInventorySummary(fontSource);
        CreateEmptyState(emptySprite, fontSource);
        navigationRoot.SetAsLastSibling();
        LocalizationManager.OnLocaleChanged += RefreshLabels;
        RefreshLabels();
    }

    private void OnDestroy()
    {
        LocalizationManager.OnLocaleChanged -= RefreshLabels;
        viewTween?.Kill();
        if (owner == null) return;
        if (shopButton != null) shopButton.onClick.RemoveListener(owner.ShowShopView);
        if (treasureButton != null) treasureButton.onClick.RemoveListener(owner.ShowTreasureInventoryView);
        if (closeButton != null) closeButton.onClick.RemoveListener(owner.ToggleShop);
    }

    public void SetOpen(bool open, ShopPanelView view)
    {
        if (!initialized) return;
        viewTween?.Kill();
        currentView = view;
        navigationRoot.gameObject.SetActive(open);
        if (closeRoot != null) closeRoot.gameObject.SetActive(open);
        SetRoot(shopRoot, shopGroup, open && view == ShopPanelView.Shop);
        SetRoot(treasureRoot, treasureGroup, open && view == ShopPanelView.TreasureInventory);
        UpdateNavigation();
    }

    public void SetView(ShopPanelView view, bool animate)
    {
        if (!initialized) return;
        viewTween?.Kill();
        currentView = view;
        UpdateNavigation();
        if (!navigationRoot.gameObject.activeSelf) return;

        bool shopActive = view == ShopPanelView.Shop;
        SetRoot(shopRoot, shopGroup, shopActive);
        SetRoot(treasureRoot, treasureGroup, !shopActive);
        CanvasGroup targetGroup = shopActive ? shopGroup : treasureGroup;
        RectTransform targetRect = shopActive ? shopRoot : treasureRoot;
        if (!animate || UIMotion.ReduceMotion) return;

        Vector2 rest = targetRect.anchoredPosition;
        float direction = shopActive ? -1f : 1f;
        if (UIMotion.IsRightToLeft) direction = -direction;
        targetRect.anchoredPosition = rest + new Vector2(direction * 28f, 0f);
        targetGroup.alpha = 0f;
        viewTween = DOTween.Sequence().SetUpdate(true)
            .Join(targetGroup.DOFade(1f, 0.22f))
            .Join(targetRect.DOAnchorPos(rest, 0.22f).SetEase(Ease.OutCubic))
            .OnComplete(() => { targetGroup.alpha = 1f; targetRect.anchoredPosition = rest; });
    }

    public void SetInventoryState(int totalOwned, int activeTierItems, bool dataAvailable,
        ShopItemCategory tier)
    {
        ownedCount = totalOwned;
        tierItemCount = activeTierItems;
        hasInventoryData = dataAvailable;
        currentTier = tier;
        if (emptyRoot != null) emptyRoot.gameObject.SetActive(!dataAvailable || tierItemCount == 0);
        RefreshLabels();
    }

    private void UpdateNavigation()
    {
        bool shopActive = currentView == ShopPanelView.Shop;
        if (shopButtonImage != null)
        {
            shopButtonImage.sprite = shopActive ? activeButtonSprite : normalButtonSprite;
            shopButtonImage.color = shopActive ? Color.white : new Color(0.79f, 0.86f, 0.83f, 1f);
        }
        if (treasureButtonImage != null)
        {
            treasureButtonImage.sprite = shopActive ? normalButtonSprite : activeButtonSprite;
            treasureButtonImage.color = shopActive ? new Color(0.79f, 0.86f, 0.83f, 1f) : Color.white;
        }
        if (shopLabel != null) shopLabel.color = shopActive ? new Color(1f, 0.97f, 0.85f) : Color.white;
        if (treasureLabel != null) treasureLabel.color = shopActive ? Color.white : new Color(1f, 0.97f, 0.85f);
    }

    private void RefreshLabels()
    {
        if (!initialized) return;
        SetText(shopLabel, Localized("shop.tab_shop_label", "Shop"));
        SetText(treasureLabel, Localized("shop.view_treasure_inventory", "Treasure Inventory"));
        SetText(ownedLabel, string.Format(Localized("shop.inventory_owned_count", "Owned: {0}"), ownedCount));
        if (hasInventoryData)
        {
            SetText(emptyTitle, string.Format(Localized("shop.inventory_empty_tier", "No {0} treasure yet"),
                ShopTaxonomy.GetCategoryName(currentTier)));
            SetText(emptyHint, Localized("shop.inventory_empty_hint", "Earn rewards from treasure boxes"));
        }
        else
        {
            SetText(emptyTitle, Localized("shop.inventory_unavailable", "Treasure inventory unavailable"));
            SetText(emptyHint, Localized("shop.inventory_try_again", "Please try again later"));
        }
    }

    private static string Localized(string key, string fallback)
    {
        return LocalizationManager.Instance != null
            ? LocalizationManager.Instance.GetOrDefault(key, fallback) : fallback;
    }

    private static void SetText(TMP_Text label, string value)
    {
        if (label != null) LocalizedRendering.SetText(label, value);
    }

    private static void SetRoot(RectTransform root, CanvasGroup group, bool visible)
    {
        if (root == null) return;
        root.gameObject.SetActive(visible);
        root.anchoredPosition = Vector2.zero;
        if (group == null) return;
        group.alpha = 1f;
        group.interactable = visible;
        group.blocksRaycasts = visible;
    }

    private static CanvasGroup GetOrAddGroup(GameObject go)
    {
        var group = go.GetComponent<CanvasGroup>();
        return group != null ? group : go.AddComponent<CanvasGroup>();
    }

    private static RectTransform NewRect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.layer = 5;
        var rect = go.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        return rect;
    }

    private static void ConfigureCategoryRow(RectTransform row)
    {
        if (row == null) return;
        row.anchorMin = new Vector2(0.045f, 1f);
        row.anchorMax = new Vector2(0.955f, 1f);
        row.pivot = new Vector2(0.5f, 1f);
        row.anchoredPosition = new Vector2(0f, -153f);
        row.sizeDelta = new Vector2(0f, 86f);
    }

    private void ConfigureTreasureTabs()
    {
        if (owner.categoryTabs == null) return;
        foreach (CategoryTab tab in owner.categoryTabs)
        {
            if (tab?.tabButton == null || ShopTaxonomy.IsShopCategory(tab.category)) continue;

            // The original rarity buttons contain labels, but their prefab leaves them hidden.
            TMP_Text label = tab.tabButton.GetComponentInChildren<TMP_Text>(true);
            if (label != null)
            {
                label.gameObject.SetActive(true);
                label.raycastTarget = false;
            }

            foreach (Image image in tab.tabButton.GetComponentsInChildren<Image>(true))
            {
                if (image.transform.parent != tab.tabButton.transform) continue;
                RectTransform icon = image.rectTransform;
                icon.anchoredPosition = new Vector2(0f, 15f);
                icon.sizeDelta = new Vector2(44f, 44f);
                image.raycastTarget = false;
            }
        }
    }

    private Button CreateViewButton(string name, RectTransform parent, Sprite icon, TMP_Text fontSource,
        out Image background, out TextMeshProUGUI label)
    {
        RectTransform rect = NewRect(name, parent);
        rect.sizeDelta = new Vector2(440f, 84f);
        background = rect.gameObject.AddComponent<Image>();
        background.sprite = normalButtonSprite;
        background.type = normalButtonSprite != null ? Image.Type.Sliced : Image.Type.Simple;
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = background;

        RectTransform iconRect = NewRect("Icon", rect);
        iconRect.anchorMin = new Vector2(0f, 0.5f);
        iconRect.anchorMax = new Vector2(0f, 0.5f);
        iconRect.pivot = new Vector2(0.5f, 0.5f);
        iconRect.anchoredPosition = new Vector2(54f, 0f);
        iconRect.sizeDelta = new Vector2(62f, 62f);
        var iconImage = iconRect.gameObject.AddComponent<Image>();
        iconImage.sprite = icon;
        iconImage.preserveAspect = true;
        iconImage.raycastTarget = false;

        label = CreateLabel("Label", rect, fontSource, 45f);
        label.rectTransform.anchorMin = new Vector2(0f, 0f);
        label.rectTransform.anchorMax = new Vector2(1f, 1f);
        label.rectTransform.offsetMin = new Vector2(95f, 4f);
        label.rectTransform.offsetMax = new Vector2(-20f, -4f);
        return button;
    }

    private void CreateCloseButton(RectTransform panel, TMP_Text fontSource)
    {
        RectTransform rect = NewRect("Shop Panel Close", panel);
        closeRoot = rect;
        rect.anchorMin = new Vector2(1f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(1f, 1f);
        rect.anchoredPosition = new Vector2(-28f, -30f);
        rect.sizeDelta = new Vector2(84f, 84f);
        Image image = rect.gameObject.AddComponent<Image>();
        image.sprite = normalButtonSprite;
        image.type = normalButtonSprite != null ? Image.Type.Sliced : Image.Type.Simple;
        closeButton = rect.gameObject.AddComponent<Button>();
        closeButton.targetGraphic = image;
        closeButton.onClick.AddListener(owner.ToggleShop);
        TextMeshProUGUI label = CreateLabel("Close Symbol", rect, fontSource, 66f);
        label.text = "×";
        label.rectTransform.anchorMin = Vector2.zero;
        label.rectTransform.anchorMax = Vector2.one;
        label.rectTransform.offsetMin = Vector2.zero;
        label.rectTransform.offsetMax = Vector2.zero;
    }

    private void CreateInventorySummary(TMP_Text fontSource)
    {
        ownedLabel = CreateLabel("Owned Count", treasureRoot, fontSource, 34f);
        RectTransform rect = ownedLabel.rectTransform;
        rect.anchorMin = new Vector2(0.78f, 1f);
        rect.anchorMax = new Vector2(0.92f, 1f);
        rect.pivot = new Vector2(1f, 1f);
        rect.anchoredPosition = new Vector2(0f, -50f);
        rect.sizeDelta = new Vector2(0f, 48f);
        ownedLabel.alignment = TextAlignmentOptions.Right;
    }

    private void CreateEmptyState(Sprite chest, TMP_Text fontSource)
    {
        emptyRoot = NewRect("Treasure Inventory Empty State", treasureRoot);
        emptyRoot.anchorMin = new Vector2(0.1f, 0.1f);
        emptyRoot.anchorMax = new Vector2(0.9f, 0.73f);
        emptyRoot.offsetMin = Vector2.zero;
        emptyRoot.offsetMax = Vector2.zero;
        if (chest != null)
        {
            RectTransform chestRect = NewRect("Treasure Chest Illustration", emptyRoot);
            chestRect.anchorMin = new Vector2(0.5f, 0.5f);
            chestRect.anchorMax = new Vector2(0.5f, 0.5f);
            chestRect.anchoredPosition = new Vector2(0f, 88f);
            chestRect.sizeDelta = new Vector2(330f, 270f);
            Image chestImage = chestRect.gameObject.AddComponent<Image>();
            chestImage.sprite = chest;
            chestImage.preserveAspect = true;
            chestImage.raycastTarget = false;
        }
        emptyTitle = CreateLabel("Empty Title", emptyRoot, fontSource, 52f);
        SetCenteredRect(emptyTitle.rectTransform, -106f, 840f, 72f);
        emptyHint = CreateLabel("Empty Guidance", emptyRoot, fontSource, 36f);
        SetCenteredRect(emptyHint.rectTransform, -184f, 980f, 58f);
    }

    private static void SetCenteredRect(RectTransform rect, float y, float width, float height)
    {
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = new Vector2(0f, y);
        rect.sizeDelta = new Vector2(width, height);
    }

    private static TextMeshProUGUI CreateLabel(string name, Transform parent, TMP_Text source, float size)
    {
        RectTransform rect = NewRect(name, parent);
        var label = rect.gameObject.AddComponent<TextMeshProUGUI>();
        if (source != null)
        {
            label.font = source.font;
            label.fontSharedMaterial = source.fontSharedMaterial;
        }
        label.color = new Color(0.98f, 0.96f, 0.91f);
        label.fontSize = size;
        label.enableAutoSizing = true;
        label.fontSizeMin = size * 0.58f;
        label.fontSizeMax = size;
        label.alignment = TextAlignmentOptions.Center;
        label.raycastTarget = false;
        label.textWrappingMode = TextWrappingModes.Normal;
        return label;
    }
}
