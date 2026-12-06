using UnityEngine;
using UnityEngine.UI;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using DG.Tweening;



[System.Serializable]
public class CategoryTab
{
    public ShopItemCategory category;
    public Button tabButton;
    public GameObject categoryPanel; // Enabled when active, disabled when inactive
    public Transform contentParent;  // Parent where item prefabs of this category are spawned
}

/// <summary>
/// Optional art for one quality band. Every field can be left empty — a tier with no entry still
/// gets its label and colour from <see cref="ShopTaxonomy"/>, this is only for swapping in bespoke
/// card art as the tiers climb.
/// </summary>
[System.Serializable]
public class ShopTierVisuals
{
    public ShopItemTier tier = ShopItemTier.Tier1;

    [Header("Card Art")]
    public Sprite cardBackground;
    public Sprite iconBackground;
    public Sprite tierBadge;
}

public enum ShopPanelView
{
    Shop,
    TreasureInventory
}

public class InGameShopManager : MonoBehaviour
{
    public static InGameShopManager Instance { get; private set; }

    // Tutorial Hooks
    public static event System.Action OnShopOpened;
    public static event System.Action OnShopClosed;
    public static event System.Action<ShopItemData> OnShopItemUsed;

    public List<ShopItemUI> GetSpawnedShopItemUIs() => spawnedShopItemUIs;

    private void Awake()
    {
        Instance = this;
    }
    [Header("Dynamic Spawning References")]
    [SerializeField] private GameObject shopItemUIPrefab; // The ShopItemUI prefab to instantiate

    /// <summary>The card prefab the shop spawns, so a second storefront (the Noor Coin popup) can use
    /// the same card art without being handed its own copy of the reference.</summary>
    public GameObject ShopItemUIPrefab => shopItemUIPrefab;

    [SerializeField] private GameObject inventoryItemUIPrefab; // The InventoryItemUI prefab to instantiate
    private List<ShopItemUI> spawnedShopItemUIs = new List<ShopItemUI>();
    private List<InventoryItemUI> spawnedInventoryItemUIs = new List<InventoryItemUI>();
    private bool hasSpawnedItems;

    [Header("Selection Status")]
    public ShopItemUI selectedShopItem;

    [Header("Shop Panel Navigation")]
    public RectTransform shopPanel;
    public Button openCloseButton;
    public GameObject openArrow;
    public GameObject closeArrow;
    public float panelTransitionDuration = 0.5f;
    public AnimationCurve scrollCurve = AnimationCurve.EaseInOut(0, 0, 1, 1);

    [Header("Juicy Animation References")]

    public RectTransform mainBg;
    public RectTransform insideBg;
    public RectTransform shopItemPanel;
    public RectTransform inventoryItemPanel;
    public TMP_Text shopText;
    public TMP_Text inventoryText;
    public RectTransform shopCategoryTabsParent;
    public RectTransform inventoryCategoryTabsParent;

    [Header("Shop / Treasure View Layout")]
    [SerializeField] private RectTransform shopViewRoot;
    [SerializeField] private RectTransform treasureViewRoot;
    [SerializeField] private Sprite shopViewIcon;
    [SerializeField] private Sprite treasureViewIcon;
    [SerializeField] private Sprite emptyTreasureSprite;
    [SerializeField] private Sprite viewButtonSprite;
    [SerializeField] private Sprite selectedViewButtonSprite;

    private ShopPanelView currentView = ShopPanelView.Shop;
    private ShopItemCategory selectedShopCategory = ShopItemCategory.PlantsAndGardens;
    private ShopItemCategory selectedInventoryCategory = ShopItemCategory.Silver;
    private ShopPanelViewUI viewUI;

    [Header("Juicy Animation Curves")]
    public AnimationCurve openCurve = new AnimationCurve(
        new Keyframe(0f, 0f, 0f, 4f),
        new Keyframe(0.45f, 1.15f, 0.5f, -0.5f),
        new Keyframe(0.7f, 0.95f, -0.5f, 0.5f),
        new Keyframe(0.88f, 1.02f, 0.2f, -0.2f),
        new Keyframe(1f, 1f, 0f, 0f)
    );
    public AnimationCurve closeCurve = new AnimationCurve(
        new Keyframe(0f, 1f, 0f, 0f),
        new Keyframe(0.2f, 1.05f, 0.5f, -0.5f),
        new Keyframe(0.6f, -0.08f, -2f, 2f),
        new Keyframe(0.85f, 0.03f, 0.5f, -0.5f),
        new Keyframe(1f, 0f, 0f, 0f)
    );



    [Header("Category Navigation")]
    public List<CategoryTab> categoryTabs;

    [Tooltip("Category shown when the shop first opens.")]
    public ShopItemCategory defaultCategory = ShopItemCategory.PlantsAndGardens;

    private ShopItemCategory currentCategory;

    // There is no longer an "All" pseudo-category to park on, so the first FilterByCategory call has
    // nothing to compare against — without this the "already selected" guard would swallow it.
    private bool hasSelectedCategory;

    [Header("Category Sizing Options")]
    [SerializeField] private float selectedTabWidth = 150f;
    [SerializeField] private float unselectedTabWidth = 100f;
    [SerializeField] private Color selectedTabColor = Color.white;
    [SerializeField] private Color unselectedTabColor = new Color(0.7f, 0.7f, 0.7f, 0.8f);

    [Tooltip("Tint the active tab with its collection's accent colour (leaf green for Plants & Gardens, "
           + "water blue for Water of Garden, and so on) instead of the flat Selected Tab Color.")]
    [SerializeField] private bool useCategoryAccentColors = true;

    [Header("Tier Visual Overrides")]
    [Tooltip("Optional per-tier card art. Tiers left out of this list still get their badge label and "
           + "colour from ShopTaxonomy.")]
    public List<ShopTierVisuals> tierVisuals = new List<ShopTierVisuals>();

    private Coroutine categoryTransitionCoroutine;
    private Dictionary<CategoryTab, float> defaultWidths = new Dictionary<CategoryTab, float>();
    private RectTransform tabsParentRect;
    private ShopItemCategory lastCategory;

    private float closedPositionX;
    private bool isOpen = false;
    private Coroutine panelTransitionCoroutine;

    [Header("Shop Item Data Source")]
    [Tooltip("The single database asset holding every shop item. Replaces the old one-asset-per-item setup.")]
    public ShopItemsData shopItemsDatabase;

    /// <summary>Every shop item, flattened from <see cref="shopItemsDatabase"/>'s per-category groups.
    /// Kept as a property so existing call sites reading <c>shopItemDatas</c> did not need to change.</summary>
    public List<ShopItemData> shopItemDatas =>
        shopItemsDatabase != null && shopItemsDatabase.categories != null
            ? shopItemsDatabase.categories.SelectMany(g => g.items).ToList()
            : null;

    [Header("Inventory Item Data Source")]
    [Tooltip("The single database asset holding every treasure box reward item. Replaces the old one-asset-per-item setup.")]
    public TreasureBoxRewardItemsData inventoryItemsDatabase;

    /// <summary>Every reward item, flattened from <see cref="inventoryItemsDatabase"/>'s per-category
    /// groups. Kept as a property so existing call sites reading <c>inventoryItemDatas</c> did not need
    /// to change.</summary>
    public List<TreasureBoxRewardItemData> inventoryItemDatas =>
        inventoryItemsDatabase != null && inventoryItemsDatabase.categories != null
            ? inventoryItemsDatabase.categories.SelectMany(g => g.items).ToList()
            : null;

    [Header("Placement Reference")]
    public ItemPlacementManager placementManager;

    [Header("Noor Coin Store Popup")]
    [Tooltip("Opened when the player taps an item they cannot afford, so the answer to \"not enough "
           + "coins\" is the screen that sells coins rather than a toast. Leave empty to fall back to "
           + "whichever NoorCoinStorePopup is in the scene, and to a plain toast if there is none. "
           + "Run Tools/Shop/Build Noor Coin Popup to author one.")]
    public NoorCoinStorePopup noorCoinStorePopup;

    private IdyllicFantasyNature.PlayerMovement playerMovement;

    private void Start()
    {
        DailyOfferManager.OnOffersChanged += RefreshOpenButtonIdle;
        InventoryManager.OnItemQuantityChanged += HandleInventoryQuantityChanged;
        InventoryManager.OnInventoryReloaded += RefreshInventoryCards;
        LocalizationManager.OnLocaleChanged += RefreshCategoryLabels;
        // Offers come back on a clock, not only on an event, so look again now and then.
        InvokeRepeating(nameof(RefreshOpenButtonIdle), 1f, 30f);

        // Save initial X position as the closed state position
        if (shopPanel != null)
        {
            closedPositionX = shopPanel.anchoredPosition.x;
        }

        // Hook up open/close button click listener
        if (openCloseButton != null)
        {
            openCloseButton.onClick.AddListener(ToggleShop);
        }

        EnsureViewUI();

        // Disable the shop button while Inspector Mode is active — inspecting isn't the time to shop.
        playerMovement = FindObjectOfType<IdyllicFantasyNature.PlayerMovement>();
        if (playerMovement != null)
        {
            playerMovement.OnInspectorModeChanged += OnInspectorModeChanged;
            OnInspectorModeChanged(playerMovement.IsInspectorMode);
        }

        // Initialize default arrow state and panel position (Closed by default)
        SetShopOpen(false, smooth: false);

        // Initialize Category Tabs
        if (categoryTabs != null)
        {
            if (categoryTabs.Count > 0 && categoryTabs[0] != null && categoryTabs[0].tabButton != null)
            {
                tabsParentRect = categoryTabs[0].tabButton.transform.parent as RectTransform;
            }

            foreach (var tab in categoryTabs)
            {
                if (tab != null && tab.tabButton != null)
                {
                    ShopItemCategory cat = tab.category;
                    tab.tabButton.onClick.AddListener(() => FilterByCategory(cat));

                    // Dynamically set button text label from category name. Guarded because the
                    // non-English path runs script shaping (HarfBuzz / ShapedTextGraphic) — a throw
                    // here would abandon the rest of this loop, leaving every LATER tab without its
                    // onClick listener and without a measured default width, i.e. a shop whose tabs
                    // silently do nothing. A tab stuck showing its English label is far cheaper.
                    TMP_Text txt = tab.tabButton.GetComponentInChildren<TMP_Text>(true);
                    if (txt != null)
                    {
                        try
                        {
                            LocalizedRendering.SetText(txt, ShopTaxonomy.GetCategoryName(cat));
                        }
                        catch (System.Exception e)
                        {
                            Debug.LogError($"[InGameShopManager] Failed to localize the '{cat}' tab label: {e}");
                        }
                    }

                    RectTransform rect = tab.tabButton.GetComponent<RectTransform>();
                    if (rect != null)
                    {
                        defaultWidths[tab] = rect.sizeDelta.x;
                    }
                    else
                    {
                        defaultWidths[tab] = unselectedTabWidth;
                    }
                }
            }
        }

        // Default to showing the Plants & Gardens collection initially
        FilterByCategory(defaultCategory);
        selectedShopCategory = defaultCategory;
    }

    /// <summary>
    /// Instantiates every shop/inventory item card. Deferred out of <see cref="Start"/> and run once,
    /// the first time the shop panel actually opens — scene load shouldn't pay for ~80+ Instantiate
    /// calls (one per <see cref="ShopItemData"/>/<see cref="TreasureBoxRewardItemData"/>) for a panel
    /// the player may never open this session.
    /// </summary>
    private void EnsureItemsSpawned()
    {
        if (hasSpawnedItems) return;
        hasSpawnedItems = true;

        // Dynamic Spawning of Shop Items based on Categories
        if (shopItemDatas != null && shopItemUIPrefab != null)
        {
            int currentXPLevel = PlayerXPManager.Instance != null ? PlayerXPManager.Instance.xpLevel : 1;

            // Unlocked first, then cheapest to most expensive so every collection climbs in price,
            // then by tier and the authored sort order for items that cost the same (coin packs and
            // ad offers all cost nothing, so they fall through to their authored order).
            var sortedShopItems = shopItemDatas
                .OrderBy(d => d != null && currentXPLevel >= d.requiredXPLevel ? 0 : 1)
                .ThenBy(d => d != null ? d.noorCoinCost : 0)
                .ThenBy(d => d != null ? (int)d.itemTier : 0)
                .ThenBy(d => d != null ? d.sortOrder : 0);

            // Per-category visible cap from ShopItemsData (0 there = unlimited). Counted per tab after
            // sorting, so each tab shows its first N items in the order above.
            var spawnedPerCategory = new Dictionary<ShopItemCategory, int>();

            foreach (var data in sortedShopItems)
            {
                if (data == null) continue;

                CategoryTab matchingTab = FindTabForCategory(data.itemCategory);
                if (matchingTab != null)
                {
                    spawnedPerCategory.TryGetValue(data.itemCategory, out int shownSoFar);
                    if (shownSoFar >= shopItemsDatabase.GetMaxVisibleItems(data.itemCategory)) continue;
                    spawnedPerCategory[data.itemCategory] = shownSoFar + 1;

                    // Per-item guard: this method runs exactly once per session (hasSpawnedItems is
                    // latched above), so an exception escaping a single card would abandon every
                    // remaining item and leave the shop permanently empty — with no way to retry,
                    // because reopening the panel returns early. Losing one card is recoverable;
                    // losing the catalogue is not.
                    try
                    {
                        SpawnShopItemUI(data, matchingTab.contentParent);
                    }
                    catch (System.Exception e)
                    {
                        Debug.LogError($"[InGameShopManager] Failed to spawn shop card for '{data.itemName}' "
                            + $"({data.itemID}); skipping it and continuing: {e}");
                    }
                }
                else
                {
                    Debug.LogWarning($"[InGameShopManager] No category tab setup found for category: "
                        + $"{ShopTaxonomy.GetCategoryLongName(data.itemCategory)} on item: {data.itemName}. "
                        + "Run Tools/Shop/Rebuild Category Tabs to add the missing tab.");
                }
            }
        }

        // Dynamic Spawning of Inventory Items based on Categories
        if (inventoryItemDatas != null && inventoryItemUIPrefab != null)
        {
            int currentXPLevel = PlayerXPManager.Instance != null ? PlayerXPManager.Instance.xpLevel : 1;
            var sortedInventoryItems = inventoryItemDatas.OrderBy(d => d != null && currentXPLevel >= d.unlockXPLevel ? 0 : 1);

            foreach (var data in sortedInventoryItems)
            {
                if (data == null) continue;

                CategoryTab matchingTab = FindTabForCategory(data.itemCategory);
                if (matchingTab != null)
                {
                    // Same one-shot latch as the shop loop above — see the comment there.
                    try
                    {
                        SpawnInventoryItemUI(data, matchingTab.contentParent);
                    }
                    catch (System.Exception e)
                    {
                        Debug.LogError($"[InGameShopManager] Failed to spawn inventory card for "
                            + $"'{data.itemName}' ({data.itemID}); skipping it and continuing: {e}");
                    }
                }
                else
                {
                    Debug.LogWarning($"[InGameShopManager] No category tab setup found for category: {data.itemCategory} on inventory item: {data.itemName}");
                }
            }
        }

        // Select the default selected item or first spawned item (set selection only)
        if (selectedShopItem != null)
        {
            selectedShopItem = selectedShopItem;
        }
        else if (spawnedShopItemUIs.Count > 0 && spawnedShopItemUIs[0] != null)
        {
            selectedShopItem = spawnedShopItemUIs[0];
        }

        RefreshInventoryCards();
    }

    private void OnDisable()
    {
        if (categoryTransitionCoroutine != null)
        {
            StopCoroutine(categoryTransitionCoroutine);
            categoryTransitionCoroutine = null;
        }
    }

    /// <summary>
    /// The shop button wiggles every few seconds while a daily offer is waiting to be claimed (and the
    /// shop is closed), so a free reward never sits unnoticed.
    /// </summary>
    private void RefreshOpenButtonIdle()
    {
        if (openCloseButton == null) return;
        UIIdle idle = UIIdle.Ensure(openCloseButton.gameObject, UIIdle.Effect.Wiggle);
        idle.Playing = !isOpen && AnyDailyOfferWaiting();
    }

    private bool AnyDailyOfferWaiting()
    {
        DailyOfferManager offers = DailyOfferManager.Instance;
        if (offers == null || shopItemDatas == null) return false;
        foreach (ShopItemData d in shopItemDatas)
            if (d != null && d.isDailyOffer && offers.IsOfferAvailable(d)) return true;
        return false;
    }

    private void OnDestroy()
    {
        DailyOfferManager.OnOffersChanged -= RefreshOpenButtonIdle;
        InventoryManager.OnItemQuantityChanged -= HandleInventoryQuantityChanged;
        InventoryManager.OnInventoryReloaded -= RefreshInventoryCards;
        LocalizationManager.OnLocaleChanged -= RefreshCategoryLabels;
        if (openCloseButton != null)
        {
            openCloseButton.onClick.RemoveListener(ToggleShop);
        }

        if (playerMovement != null)
        {
            playerMovement.OnInspectorModeChanged -= OnInspectorModeChanged;
        }

        if (categoryTabs != null)
        {
            foreach (var tab in categoryTabs)
            {
                if (tab != null && tab.tabButton != null)
                {
                    tab.tabButton.onClick.RemoveAllListeners();
                }
            }
        }
    }

    /// <summary>
    /// Public method to toggle the open/closed state of the shop.
    /// </summary>
    public void ToggleShop()
    {
        if (playerMovement != null && playerMovement.IsInspectorMode) return;

        GameSfx.Play(isOpen ? SoundEffect.PanelClose : SoundEffect.PanelOpen);
        GameSfx.Play(SoundEffect.ShopOpenClose);
        SetShopOpen(!isOpen, smooth: true);
    }

    /// <summary>
    /// Keeps the shop button uninteractable while Inspector Mode is active.
    /// </summary>
    private void OnInspectorModeChanged(bool isInspectorMode)
    {
        if (openCloseButton != null)
        {
            openCloseButton.interactable = !isInspectorMode;
        }
    }

    /// <summary>
    /// Explicitly sets the shop open/closed state, updates the arrow UI states, and handles scaling.
    /// </summary>
    public void SetShopOpen(bool open, bool smooth)
    {
        EnsureViewUI();
        if (open)
        {
            EnsureItemsSpawned();
            if (!isOpen)
            {
                if (categoryTransitionCoroutine != null)
                {
                    StopCoroutine(categoryTransitionCoroutine);
                    categoryTransitionCoroutine = null;
                }
                currentView = ShopPanelView.Shop;
                currentCategory = selectedShopCategory;
                hasSelectedCategory = true;
                ApplyImmediateState(currentCategory);
            }
        }

        bool wasOpen = isOpen;
        isOpen = open;
        RefreshOpenButtonIdle();
        if (open) HookRoadRefresh();
        if (open && !wasOpen) RefreshShopItemVisuals();

        if (isOpen != wasOpen)
        {
            if (isOpen) OnShopOpened?.Invoke();
            else OnShopClosed?.Invoke();
        }

        // Toggle visibility of the arrows
        if (openArrow != null) openArrow.SetActive(!isOpen);
        if (closeArrow != null) closeArrow.SetActive(isOpen);

        if (panelTransitionCoroutine != null)
        {
            StopCoroutine(panelTransitionCoroutine);
        }

        if (smooth && gameObject.activeInHierarchy)
        {
            panelTransitionCoroutine = StartCoroutine(TransitionPanelJuicy(isOpen));
        }
        else
        {
            // Immediate state setting without transition
            float scaleY = isOpen ? 1f : 0f;
            
            if (shopPanel != null)
            {
                shopPanel.gameObject.SetActive(isOpen);
            }

            Transform targetBg = mainBg != null ? mainBg : shopPanel;
            if (targetBg != null)
            {
                targetBg.localScale = new Vector3(1f, scaleY, 1f);
            }

            Vector3 innerScale = isOpen ? Vector3.one : Vector3.zero;
            if (insideBg != null) insideBg.localScale = innerScale;
            if (shopText != null) shopText.transform.localScale = innerScale;
            if (inventoryText != null) inventoryText.transform.localScale = innerScale;

            viewUI?.SetOpen(isOpen, currentView);
        }
    }

    private IEnumerator TransitionPanelJuicy(bool open)
    {
        float duration = panelTransitionDuration;
        float elapsed = 0f;

        Transform targetBg = mainBg != null ? mainBg : shopPanel;

        if (open)
        {
            if (shopPanel != null) shopPanel.gameObject.SetActive(true);
            if (targetBg != null) targetBg.localScale = new Vector3(1f, 0f, 1f);
            if (insideBg != null) insideBg.localScale = Vector3.zero;
            if (shopText != null) shopText.transform.localScale = Vector3.zero;
            if (inventoryText != null) inventoryText.transform.localScale = Vector3.zero;

            viewUI?.SetOpen(false, currentView);
        }
        else
        {
            viewUI?.SetOpen(false, currentView);
        }

        AnimationCurve curve = open ? openCurve : closeCurve;

        while (elapsed < duration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            float scaleY = curve.Evaluate(t);

            if (targetBg != null)
            {
                targetBg.localScale = new Vector3(1f, scaleY, 1f);
            }

            if (open)
            {
                // Scale up insideBg
                float insideT = Mathf.Clamp01((t - 0.15f) / 0.85f);
                float insideScale = openCurve.Evaluate(insideT);

                if (insideBg != null) insideBg.localScale = new Vector3(insideScale, insideScale, 1f);

                float textT = Mathf.Clamp01((t - 0.3f) / 0.7f);
                float textScale = openCurve.Evaluate(textT);

                if (shopText != null) shopText.transform.localScale = new Vector3(textScale, textScale, 1f);
                if (inventoryText != null) inventoryText.transform.localScale = new Vector3(textScale, textScale, 1f);
            }
            else
            {
                // Scale down insideBg
                float shrinkScale = Mathf.Lerp(1f, 0f, t * 1.5f);
                if (insideBg != null) insideBg.localScale = new Vector3(shrinkScale, shrinkScale, 1f);
                if (shopText != null) shopText.transform.localScale = new Vector3(shrinkScale, shrinkScale, 1f);
                if (inventoryText != null) inventoryText.transform.localScale = new Vector3(shrinkScale, shrinkScale, 1f);
            }

            yield return null;
        }

        float finalScaleY = open ? 1f : 0f;
        if (targetBg != null)
        {
            targetBg.localScale = new Vector3(1f, finalScaleY, 1f);
        }

        Vector3 finalInnerScale = open ? Vector3.one : Vector3.zero;
        if (insideBg != null) insideBg.localScale = finalInnerScale;
        if (shopText != null) shopText.transform.localScale = finalInnerScale;
        if (inventoryText != null) inventoryText.transform.localScale = finalInnerScale;

        // Activate item panels at the end of opening
        if (open)
        {
            viewUI?.SetOpen(true, currentView);

            // The panel has landed: the tabs drop in one after another, then the visible cards cascade.
            int tabCount = CascadeTabs();
            if (hasSelectedCategory)
                CascadeCards(FindTabForCategory(currentCategory), 0.05f + UIMotion.StaggerDelay(tabCount));
        }
        else
        {
            if (shopPanel != null)
            {
                shopPanel.gameObject.SetActive(false);
            }
        }

        panelTransitionCoroutine = null;
    }

    /// <summary>
    /// Entry point for every shop item click. Enforces the level gate, then routes to the flow for the
    /// item's <see cref="ShopAcquisitionType"/>: spend Noor Coins, watch a rewarded ad, or pay real money.
    /// Each flow converges on <see cref="CompleteAcquisition"/> once the player has paid.
    /// </summary>
    public void SelectAndUseItem(ShopItemUI item)
    {
        if (item == null) return;

        ShopItemData data = item.ItemData;
        if (data == null) return;

        // ── Placement Gate — one download/placement in flight at a time ────────
        if (ItemPlacementManager.Instance != null && ItemPlacementManager.Instance.IsPlacing)
        {
            GameEvents.ShopBlocked("Busy", data.itemID);
            GameSfx.Play(SoundEffect.ButtonDisabled);
            if (ToastMessageManager.Instance != null)
            {
                ToastMessageManager.Instance.ShowToast(
                    LocalizationManager.Instance.Get("shop.finish_placing_first"), ToastTone.Warning);
            }
            return;
        }

        GameSfx.Play(SoundEffect.ItemSelect);

        // ── Road Gate — paved once, and only while standing on/near that road ─
        if (data.IsRoadSection)
        {
            RoadDecorationManager roads = RoadDecorationManager.Instance;
            RoadDecorationManager.PurchaseState state = roads != null
                ? roads.GetPurchaseState(data.roadSectionId)
                : RoadDecorationManager.PurchaseState.NotNearby;
            if (state != RoadDecorationManager.PurchaseState.Available)
            {
                bool paved = state == RoadDecorationManager.PurchaseState.AlreadyPaved;
                GameEvents.ShopBlocked(paved ? "AlreadyOwned" : "NotOnRoad", data.itemID);
                item.PlayDenied();
                if (ToastMessageManager.Instance != null)
                {
                    ToastMessageManager.Instance.ShowToast(paved
                        ? LocalizationManager.Instance.Get("shop.road_already_paved")
                        : LocalizationManager.Instance.Get("shop.road_go_there", data.LocalizedName), ToastTone.Silent);
                }
                return;
            }
        }

        // ── Level Gate (applies to every acquisition type) ─────────────────────
        if (PlayerXPManager.Instance != null && PlayerXPManager.Instance.xpLevel < data.requiredXPLevel)
        {
            Debug.Log($"[InGameShopManager] Cannot purchase '{data.itemName}': requires level {data.requiredXPLevel}.");
            GameEvents.ShopBlocked("LevelLocked", data.itemID);
            GameSfx.Play(SoundEffect.ButtonDisabled);
            item.PlayDenied();
            if (ToastMessageManager.Instance != null)
            {
                ToastMessageManager.Instance.ShowToast(
                    LocalizationManager.Instance.Get("shop.requires_level", data.requiredXPLevel), ToastTone.Warning);
            }
            return; // Abort — player doesn't have the required level
        }

        switch (data.acquisitionType)
        {
            case ShopAcquisitionType.RewardedAd:
                AcquireByWatchingAd(item, data);
                break;

            case ShopAcquisitionType.InAppPurchase:
                AcquireByRealMoney(item, data);
                break;

            default:
                AcquireWithNoorCoins(item, data);
                break;
        }
    }

    /// <summary>
    /// Standard flow: deduct <see cref="ShopItemData.noorCoinCost"/> and hand the item over.
    /// </summary>
    private void AcquireWithNoorCoins(ShopItemUI item, ShopItemData data)
    {
        // ── Economy Gate ──────────────────────────────────────────────────────
        if (data.noorCoinCost > 0)
        {
            if (NoorCoinManager.Instance == null)
            {
                Debug.LogError("[InGameShopManager] NoorCoinManager not found in scene. "
                    + "Add a NoorCoinManager GameObject.");
                return;
            }

            if (!NoorCoinManager.Instance.TrySpend(data.noorCoinCost, GameEvents.CoinSink.ShopPurchase, data.itemID))
            {
                GameEvents.ShopBlocked("NotEnoughCoins", data.itemID);
                item.PlayDenied();
                Debug.Log($"[InGameShopManager] Cannot purchase '{data.itemName}': "
                    + $"insufficient Noor Coins (need {data.noorCoinCost}, "
                    + $"have {NoorCoinManager.Instance.Balance}).");

                // Being short of coins is a thing the player can fix in two taps, so offer the fix:
                // the Noor Coin storefront, where an ad pays out. The toast is the fallback for a
                // scene with no popup authored yet.
                if (!TryOpenNoorCoinStore(data) && ToastMessageManager.Instance != null)
                {
                    ToastMessageManager.Instance.ShowToast(
                        LocalizationManager.Instance.Get("shop.not_enough_coins"), ToastTone.Silent);
                }

                return; // Abort — player can't afford it
            }

            Debug.Log($"[InGameShopManager] Purchased '{data.itemName}' for "
                + $"{data.noorCoinCost} Noor Coins.");
        }

        CompleteAcquisition(item, data);
    }

    /// <summary>
    /// Rewarded-ad flow. For a daily offer the cooldown is checked first, and only started once the ad
    /// has actually been watched — a player who bails out of the ad loses nothing.
    /// </summary>
    private void AcquireByWatchingAd(ShopItemUI item, ShopItemData data)
    {
        // ── Daily Offer Gate ──────────────────────────────────────────────────
        if (data.isDailyOffer)
        {
            // DailyOfferManager creates itself on demand, so this is null only while the app is quitting.
            if (DailyOfferManager.Instance == null) return;

            if (!DailyOfferManager.Instance.IsOfferAvailable(data))
            {
                System.TimeSpan remaining = DailyOfferManager.Instance.GetTimeUntilAvailable(data);
                GameEvents.ShopBlocked("OnCooldown", data.itemID);
                Debug.Log($"[InGameShopManager] '{data.itemName}' is on cooldown for another "
                    + $"{DailyOfferManager.FormatCooldown(remaining)}.");

                if (ToastMessageManager.Instance != null)
                {
                    ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("shop.come_back_in", DailyOfferManager.FormatCooldown(remaining)));
                }

                return; // Abort — already claimed this cycle
            }
        }

        // Mediation has nothing loaded. Unlike the old path there is no fake-ad fallback to wait out, so
        // the honest answer is to tell the player to try again rather than hand over the item for free.
        if (!AdServiceBootstrap.Service.IsAdReady)
        {
            Debug.Log($"[InGameShopManager] No rewarded ad ready for '{data.itemName}'.");
            GameEvents.ShopBlocked("AdUnavailable", data.itemID);
            GameEvents.AdFailedToShow(GameEvents.AdSdk.LevelPlay, GameAnalyticsSDK.GAAdError.NoFill, "shop_not_ready");
            if (ToastMessageManager.Instance != null)
            {
                ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("shop.ads_unavailable"));
            }
            return;
        }

        Debug.Log($"[InGameShopManager] Showing rewarded ad for '{data.itemName}'.");
        GameEvents.AdRequested(GameEvents.AdPlacement.ShopItem);

        // This callback runs however the ad ends, so the reward is granted only when earned is true — a
        // player who closes the ad early gets nothing, and the daily offer stays unclaimed for them.
        AdServiceBootstrap.Service.ShowRewardedAd(earned =>
        {
            if (!earned)
            {
                Debug.Log($"[InGameShopManager] Rewarded ad not completed — '{data.itemName}' not granted.");
                return;
            }

            if (item == null || item.ItemData != data) return; // Shop was torn down mid-ad

            Debug.Log($"[InGameShopManager] Rewarded ad watched — granting '{data.itemName}'.");

            if (data.isDailyOffer && DailyOfferManager.Instance != null)
            {
                DailyOfferManager.Instance.MarkOfferClaimed(data);
            }

            CompleteAcquisition(item, data);
        });
    }

    /// <summary>
    /// Real-money flow. Delegates to <see cref="IAPManager"/>, which currently fakes the transaction —
    /// see that class for the storefront seam.
    /// </summary>
    private void AcquireByRealMoney(ShopItemUI item, ShopItemData data)
    {
        if (IAPManager.Instance == null)
        {
            Debug.LogError("[InGameShopManager] IAPManager not found in scene — cannot start a purchase. "
                + "Add an IAPManager GameObject.");
            if (ToastMessageManager.Instance != null)
            {
                ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("shop.store_unavailable"));
            }
            return;
        }

        if (IAPManager.Instance.IsPurchasePending)
        {
            if (ToastMessageManager.Instance != null)
            {
                ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("shop.purchase_in_progress"));
            }
            return;
        }

        item.SetPurchasePending(true);

        GameEvents.IapStarted(data.iapProductId);
        IAPManager.Instance.PurchaseProduct(data, success =>
        {
            if (item == null || item.ItemData != data) return; // Shop was torn down mid-purchase

            item.SetPurchasePending(false);

            if (!success)
            {
                GameSfx.Play(SoundEffect.PurchaseFailed);
                if (ToastMessageManager.Instance != null)
                {
                    ToastMessageManager.Instance.ShowToast(
                        LocalizationManager.Instance.Get("shop.purchase_not_completed"), ToastTone.Silent);
                }
                return;
            }

            CompleteAcquisition(item, data);
        });
    }

    /// <summary>
    /// Opens the Noor Coin storefront for an item the player cannot afford. Returns false when there
    /// is no popup to open — a scene that predates it, or one where the panel was removed — so the
    /// caller can fall back to the old toast instead of silently doing nothing.
    /// </summary>
    private bool TryOpenNoorCoinStore(ShopItemData unaffordable)
    {
        if (noorCoinStorePopup == null)
        {
            noorCoinStorePopup = NoorCoinStorePopup.Instance != null
                ? NoorCoinStorePopup.Instance
                : FindObjectOfType<NoorCoinStorePopup>(true);
        }

        if (noorCoinStorePopup == null) return false;

        noorCoinStorePopup.Open(unaffordable);
        return true;
    }

    /// <summary>
    /// The player has paid (coins, an ad, or real money) — hand over what they bought.
    /// Grants any Noor Coin reward, then prepares placement if the item is something to put in the garden.
    /// Coin packs and coin-paying ad offers have no prefab, so they stop at the reward and leave the shop open.
    /// </summary>
    private void CompleteAcquisition(ShopItemUI item, ShopItemData data)
    {
        GameSfx.Play(SoundEffect.ItemPurchase);
        item.PlayPurchased();

        string method = data.acquisitionType == ShopAcquisitionType.RewardedAd ? "Ad"
            : data.acquisitionType == ShopAcquisitionType.InAppPurchase ? "IAP"
            : data.noorCoinCost > 0 ? "Coins" : "Free";
        GameEvents.ShopItemAcquired(method, data.itemID, data.itemCategory.ToString(),
            method == "Coins" ? data.noorCoinCost : 0);

        selectedShopItem = item;

        // ── Grant coins (coin packs, ad offers) ───────────────────────────────
        if (data.noorCoinReward > 0)
        {
            if (NoorCoinManager.Instance == null)
            {
                Debug.LogError($"[InGameShopManager] '{data.itemName}' grants {data.noorCoinReward} Noor Coins "
                    + "but there is no NoorCoinManager in the scene — the reward is lost.");
            }
            else
            {
                // The coins burst out of the card and stream into the HUD counter, which waits for them.
                RectTransform from = item.itemIcon != null ? item.itemIcon.rectTransform : item.transform as RectTransform;
                UIFlyToTarget.Coins(data.noorCoinReward, UIFlyToTarget.ScreenPoint(from), 0.05f);
                NoorCoinManager.Instance.Earn(data.noorCoinReward, true, GameEvents.CoinSource.ShopReward, data.itemID);
                Debug.Log($"[InGameShopManager] Granted {data.noorCoinReward} Noor Coins from '{data.itemName}'. "
                    + $"New balance: {NoorCoinManager.Instance.Balance}.");
            }
        }

        OnShopItemUsed?.Invoke(data);

        // ── Road section: pave it, nothing to place ──────────────────────────
        if (data.IsRoadSection)
        {
            if (RoadDecorationManager.Instance == null)
            {
                Debug.LogError($"[InGameShopManager] '{data.itemName}' paves a road section but there is no "
                    + "RoadDecorationManager in the scene.");
                return;
            }

            RoadDecorationManager.Instance.Unlock(data.roadSectionId);
            if (ToastMessageManager.Instance != null)
            {
                ToastMessageManager.Instance.ShowToast(
                    LocalizationManager.Instance.Get("shop.road_paved", data.LocalizedName));
            }
            // Close the shop so the player sees the tiles rise into place.
            SetShopOpen(false, smooth: true);
            return;
        }

        // ── Grant the item itself ─────────────────────────────────────────────
        if (!data.IsPlaceable)
        {
            // Nothing to place (coin pack / coin-only ad offer). Keep the shop open so the player can
            // spend what they just earned, and refresh the cards so the new balance is reflected.
            RefreshShopItemVisuals();
            Debug.Log($"[InGameShopManager] '{data.itemName}' has no prefab — reward granted, nothing to place.");
            return;
        }

        if (placementManager == null)
        {
            placementManager = ItemPlacementManager.Instance != null
                ? ItemPlacementManager.Instance
                : FindObjectOfType<ItemPlacementManager>();
        }

        if (placementManager == null)
        {
            Debug.LogError("[InGameShopManager] Item selected but ItemPlacementManager not found in scene.");
            return;
        }

        // The item is paid for but its prefab may still need to download. Keep the shop open (with a
        // "Downloading..." indicator on the card) so the player isn't dropped into an empty scene waiting
        // on a network request — only close the shop and hand off to placement mode once the prefab is
        // actually ready to place.
        item.SetDownloadPending(true);

        placementManager.PreparePlacement(data,
            onReady: () =>
            {
                item.SetDownloadPending(false);
                SetShopOpen(false, smooth: true);
            },
            onFailed: () =>
            {
                item.SetDownloadPending(false);
            },
            onProgress: item.SetDownloadProgress);

        Debug.Log($"Selected and used item: {item.itemNameText?.text}");
    }

    private RoadDecorationManager hookedRoads;

    /// <summary>Road cards change state as the player walks on/off a road or paves one; follow both.</summary>
    private void HookRoadRefresh()
    {
        RoadDecorationManager roads = RoadDecorationManager.Instance;
        if (roads == null || roads == hookedRoads) return;
        hookedRoads = roads;
        roads.NearbySectionChanged += _ => RefreshShopItemVisuals();
        roads.SectionUnlocked += _ => RefreshShopItemVisuals();
    }

    /// <summary>Re-runs the price/affordability pass on every spawned card.</summary>
    private void RefreshShopItemVisuals()
    {
        foreach (var itemUI in spawnedShopItemUIs)
        {
            if (itemUI != null) itemUI.RefreshAffordabilityVisual();
        }
    }

    /// <summary>
    /// Selects the given inventory item, checks if it is unlocked, 
    /// closes the shop, prepares placement.
    /// </summary>
    public void SelectAndUseInventoryItem(ShopItemUI item)
    {
        if (item == null) return;

        TreasureBoxRewardItemData data = item.RewardItemData;
        if (data == null) return;

        // ── Placement Gate — one download/placement in flight at a time ────────
        if (ItemPlacementManager.Instance != null && ItemPlacementManager.Instance.IsPlacing)
        {
            if (ToastMessageManager.Instance != null)
            {
                ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("shop.finish_placing_first"));
            }
            return;
        }

        selectedShopItem = item;

        if (placementManager == null)
        {
            placementManager = ItemPlacementManager.Instance != null
                ? ItemPlacementManager.Instance
                : FindObjectOfType<ItemPlacementManager>();
        }

        if (placementManager == null)
        {
            Debug.LogError("[InGameShopManager] Item selected but ItemPlacementManager not found in scene.");
            return;
        }

        if (!data.IsPlaceable)
        {
            // Nothing to download — fall back to the old immediate-close behaviour.
            SetShopOpen(false, smooth: true);
            placementManager.PreparePlacement(data);
            Debug.Log($"Selected and used inventory item: {item.itemNameText?.text}");
            return;
        }

        // As in CompleteAcquisition: keep the shop open with a "Downloading..." indicator on the card
        // until the prefab is actually ready, then close the shop and hand off to placement mode.
        item.SetDownloadPending(true);

        placementManager.PreparePlacement(data,
            onReady: () =>
            {
                item.SetDownloadPending(false);
                SetShopOpen(false, smooth: true);
            },
            onFailed: () =>
            {
                item.SetDownloadPending(false);
            },
            onProgress: item.SetDownloadProgress);

        Debug.Log($"Selected and used inventory item: {item.itemNameText?.text}");
    }



    private void UpdateHeaderTextColors(ShopItemCategory category)
    {
        bool isShop = ShopTaxonomy.IsShopCategory(category);

        Color activeColor = Color.white;
        Color inactiveColor = new Color(0.5f, 0.5f, 0.5f, 1f);

        if (shopText != null)
        {
            shopText.color = isShop ? activeColor : inactiveColor;
        }

        if (inventoryText != null)
        {
            inventoryText.color = isShop ? inactiveColor : activeColor;
        }
    }

    private void RefreshCategoryLabels()
    {
        if (categoryTabs == null) return;
        foreach (CategoryTab tab in categoryTabs)
        {
            if (tab?.tabButton == null) continue;
            TMP_Text label = tab.tabButton.GetComponentInChildren<TMP_Text>(true);
            if (label == null) continue;
            try { LocalizedRendering.SetText(label, ShopTaxonomy.GetCategoryName(tab.category)); }
            catch (System.Exception e) { Debug.LogError($"[InGameShopManager] Category label refresh failed: {e}"); }
        }
    }

    private void EnsureViewUI()
    {
        if (viewUI != null || shopPanel == null) return;
        viewUI = GetComponent<ShopPanelViewUI>();
        if (viewUI == null) viewUI = gameObject.AddComponent<ShopPanelViewUI>();
        viewUI.Initialize(this, shopPanel,
            shopViewRoot != null ? shopViewRoot : shopItemPanel,
            treasureViewRoot != null ? treasureViewRoot : inventoryItemPanel,
            shopCategoryTabsParent, inventoryCategoryTabsParent,
            shopText, inventoryText, shopViewIcon, treasureViewIcon,
            emptyTreasureSprite, viewButtonSprite, selectedViewButtonSprite);
    }

    public void ShowShopView() => SelectView(ShopPanelView.Shop);
    public void ShowTreasureInventoryView() => SelectView(ShopPanelView.TreasureInventory);

    public void SelectView(ShopPanelView view)
    {
        if (currentView == view) return;
        if (categoryTransitionCoroutine != null)
        {
            StopCoroutine(categoryTransitionCoroutine);
            categoryTransitionCoroutine = null;
        }

        GameSfx.Play(SoundEffect.TabSwitch);
        currentView = view;
        currentCategory = view == ShopPanelView.Shop ? selectedShopCategory : selectedInventoryCategory;
        lastCategory = currentCategory;
        hasSelectedCategory = true;
        ApplyImmediateState(currentCategory);
        UpdateHeaderTextColors(currentCategory);
        if (view == ShopPanelView.TreasureInventory) RefreshInventoryCards();
        viewUI?.SetView(currentView, isOpen);
    }

    /// <summary>
    /// Filters the shop UI items by the specified category and triggers smooth transitions.
    /// </summary>
    public void FilterByCategory(ShopItemCategory category)
    {
        ShopPanelView categoryView = ShopTaxonomy.IsShopCategory(category)
            ? ShopPanelView.Shop : ShopPanelView.TreasureInventory;
        if (categoryView == ShopPanelView.Shop) selectedShopCategory = category;
        else selectedInventoryCategory = category;

        if (categoryView != currentView)
        {
            SelectView(categoryView);
            return;
        }

        GameSfx.Play(SoundEffect.TabSwitch);
        if (hasSelectedCategory && currentCategory == category) return; // Already selected
        if (hasSelectedCategory) GameEvents.ShopCategorySelected(category.ToString());

        lastCategory = hasSelectedCategory ? currentCategory : category;
        currentCategory = category;
        hasSelectedCategory = true;

        if (categoryView == ShopPanelView.TreasureInventory) RefreshInventoryCards();

        UpdateHeaderTextColors(category);

        if (categoryTransitionCoroutine != null)
        {
            StopCoroutine(categoryTransitionCoroutine);
        }

        if (gameObject.activeInHierarchy && Application.isPlaying)
        {
            categoryTransitionCoroutine = StartCoroutine(CategoryTransitionRoutine(lastCategory, currentCategory));
        }
        else
        {
            ApplyImmediateState(category);
        }
    }

    private void ApplyImmediateState(ShopItemCategory selectedCategory)
    {
        UpdateHeaderTextColors(selectedCategory);
        if (categoryTabs != null)
        {
            foreach (var tab in categoryTabs)
            {
                if (tab == null) continue;

                bool isActive = (tab.category == selectedCategory);

                // Set panel active state and opacity
                if (tab.categoryPanel != null)
                {
                    tab.categoryPanel.SetActive(isActive);
                    CanvasGroup cg = GetOrAddCanvasGroup(tab.categoryPanel);
                    if (cg != null)
                    {
                        cg.alpha = isActive ? 1f : 0f;
                    }
                    tab.categoryPanel.transform.localScale = Vector3.one;
                    // An interrupted swipe must never leave a panel parked off its spot.
                    RectTransform panelRect = CanSlide(tab.categoryPanel);
                    if (panelRect != null) panelRect.anchoredPosition = PanelRestPosition(panelRect);
                }

                // Set button size and color
                if (tab.tabButton != null)
                {
                    RectTransform rect = tab.tabButton.GetComponent<RectTransform>();
                    if (rect != null)
                    {
                        float defaultWidth = defaultWidths.ContainsKey(tab) ? defaultWidths[tab] : unselectedTabWidth;
                        rect.sizeDelta = new Vector2(isActive ? selectedTabWidth : defaultWidth, rect.sizeDelta.y);
                    }
                    if (tab.tabButton.image != null)
                    {
                        tab.tabButton.image.color = GetTabColor(tab.category, isActive);
                    }
                }
            }
            if (tabsParentRect != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(tabsParentRect);
            }
        }
    }

    private IEnumerator CategoryTransitionRoutine(ShopItemCategory oldCategory, ShopItemCategory newCategory)
    {
        float duration = 0.25f;
        float elapsed = 0f;

        CategoryTab oldTab = FindTabForCategory(oldCategory);
        CategoryTab newTab = FindTabForCategory(newCategory);

        // Prep starting states for buttons
        Dictionary<CategoryTab, float> startWidths = new Dictionary<CategoryTab, float>();
        Dictionary<CategoryTab, Color> startColors = new Dictionary<CategoryTab, Color>();
        
        if (categoryTabs != null)
        {
            foreach (var tab in categoryTabs)
            {
                if (tab != null && tab.tabButton != null)
                {
                    RectTransform rect = tab.tabButton.GetComponent<RectTransform>();
                    if (rect != null)
                    {
                        startWidths[tab] = rect.sizeDelta.x;
                    }
                    if (tab.tabButton.image != null)
                    {
                        startColors[tab] = tab.tabButton.image.color;
                    }
                }
            }
        }

        // Prep panels
        CanvasGroup oldPanelCG = oldTab != null ? GetOrAddCanvasGroup(oldTab.categoryPanel) : null;
        CanvasGroup newPanelCG = newTab != null ? GetOrAddCanvasGroup(newTab.categoryPanel) : null;

        // The content swipes in the direction of travel along the tab row: a tab further along slides
        // its content in from the far side, mirrored for right-to-left languages.
        int direction = TabIndex(newCategory) >= TabIndex(oldCategory) ? 1 : -1;
        if (UIMotion.IsRightToLeft) direction = -direction;
        bool slide = !UIMotion.ReduceMotion && oldTab != newTab;
        RectTransform oldPanelRect = oldTab != null && oldTab.categoryPanel != null ? CanSlide(oldTab.categoryPanel) : null;
        RectTransform newPanelRect = newTab != null && newTab.categoryPanel != null ? CanSlide(newTab.categoryPanel) : null;
        Vector2 oldRest = oldPanelRect != null ? PanelRestPosition(oldPanelRect) : Vector2.zero;
        Vector2 newRest = newPanelRect != null ? PanelRestPosition(newPanelRect) : Vector2.zero;

        // A switch that interrupts another leaves that one's panels half-faded; only the two panels in
        // this transition may be on screen, so everything else goes straight back to hidden and at rest.
        if (categoryTabs != null)
        {
            foreach (var tab in categoryTabs)
            {
                if (tab == null || tab == oldTab || tab == newTab || tab.categoryPanel == null) continue;
                if (!tab.categoryPanel.activeSelf) continue;
                tab.categoryPanel.SetActive(false);
                RectTransform r = CanSlide(tab.categoryPanel);
                if (r != null) r.anchoredPosition = PanelRestPosition(r);
            }
        }

        if (newTab != null && newTab.categoryPanel != null)
        {
            newTab.categoryPanel.SetActive(true);
            newTab.categoryPanel.transform.localScale = Vector3.one;
            if (newPanelCG != null) newPanelCG.alpha = 0f;
            if (slide && newPanelRect != null) newPanelRect.anchoredPosition = newRest + new Vector2(direction * CategorySlideDistance, 0f);
            if (oldTab != newTab) CascadeCards(newTab, 0.06f);
        }

        while (elapsed < duration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / duration);

            // 1. Interpolate buttons (Sizing and Color)
            if (categoryTabs != null)
            {
                foreach (var tab in categoryTabs)
                {
                    if (tab != null && tab.tabButton != null)
                    {
                        bool isTarget = (tab.category == newCategory);
                        float defaultWidth = defaultWidths.ContainsKey(tab) ? defaultWidths[tab] : unselectedTabWidth;
                        float targetWidth = isTarget ? selectedTabWidth : defaultWidth;
                        Color targetColor = GetTabColor(tab.category, isTarget);

                        // Lerp width
                        if (startWidths.ContainsKey(tab))
                        {
                            RectTransform rect = tab.tabButton.GetComponent<RectTransform>();
                            if (rect != null)
                            {
                                rect.sizeDelta = new Vector2(Mathf.Lerp(startWidths[tab], targetWidth, t), rect.sizeDelta.y);
                            }
                        }

                        // Lerp color
                        if (tab.tabButton.image != null && startColors.ContainsKey(tab))
                        {
                            tab.tabButton.image.color = Color.Lerp(startColors[tab], targetColor, t);
                        }
                    }
                }
            }

            // Force layout rebuild immediately
            if (tabsParentRect != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(tabsParentRect);
            }

            // 2. Cross-fade the panels while they swipe: the old one leaves the way the new one arrives.
            float easeOut = 1f - (1f - t) * (1f - t) * (1f - t); // OutCubic

            if (oldPanelCG != null && oldTab != newTab)
            {
                oldPanelCG.alpha = Mathf.Lerp(1f, 0f, Mathf.Clamp01(t * 1.6f));
                if (slide && oldPanelRect != null)
                    oldPanelRect.anchoredPosition = oldRest - new Vector2(direction * CategorySlideDistance * 0.6f * easeOut, 0f);
            }

            if (newTab != null && newTab.categoryPanel != null)
            {
                if (newPanelCG != null) newPanelCG.alpha = Mathf.Lerp(0f, 1f, easeOut);
                if (slide && newPanelRect != null)
                    newPanelRect.anchoredPosition = newRest + new Vector2(direction * CategorySlideDistance * (1f - easeOut), 0f);
            }

            yield return null;
        }

        // Ensure final states are set
        ApplyImmediateState(newCategory);

        // Turn off the old panel fully
        if (oldTab != null && oldTab.categoryPanel != null && oldTab.category != newCategory)
        {
            oldTab.categoryPanel.SetActive(false);
        }

        categoryTransitionCoroutine = null;
    }

    // ── Motion helpers ────────────────────────────────────────────────────────

    private const float CategorySlideDistance = 40f;
    private readonly Dictionary<RectTransform, Vector2> panelRestPositions = new Dictionary<RectTransform, Vector2>();

    private int TabIndex(ShopItemCategory category)
    {
        if (categoryTabs == null) return 0;
        for (int i = 0; i < categoryTabs.Count; i++)
            if (categoryTabs[i] != null && categoryTabs[i].category == category) return i;
        return 0;
    }

    /// <summary>The panel's RectTransform when it is free to move (a layout group would fight the slide).</summary>
    private static RectTransform CanSlide(GameObject panel)
    {
        var rect = panel.transform as RectTransform;
        if (rect == null) return null;
        if (rect.parent != null && rect.parent.GetComponent<LayoutGroup>() != null) return null;
        return rect;
    }

    /// <summary>The panel's authored position, recorded the first time it is seen at rest.</summary>
    private Vector2 PanelRestPosition(RectTransform rect)
    {
        if (!panelRestPositions.TryGetValue(rect, out Vector2 rest))
        {
            rest = rect.anchoredPosition;
            panelRestPositions[rect] = rest;
        }
        return rest;
    }

    /// <summary>Pops the visible category tabs in one after another. Returns how many it animated.</summary>
    private int CascadeTabs()
    {
        if (categoryTabs == null || UIMotion.ReduceMotion) return 0;
        int index = 0;
        foreach (var tab in categoryTabs)
        {
            if (tab == null || tab.tabButton == null || !tab.tabButton.gameObject.activeInHierarchy) continue;
            UIMotion.PopIn(tab.tabButton.transform, UIMotion.StaggerDelay(index++));
        }
        return index;
    }

    /// <summary>
    /// Cascades the cards of <paramref name="tab"/> that are inside the scroll viewport, row by row (they
    /// are already in reading order). Cards scrolled out of view are left alone: nobody sees them, and
    /// animating them would only cost frames.
    /// </summary>
    private void CascadeCards(CategoryTab tab, float delay)
    {
        if (tab == null || tab.contentParent == null || UIMotion.ReduceMotion) return;
        if (!tab.contentParent.gameObject.activeInHierarchy) return;

        var content = tab.contentParent as RectTransform;
        if (content != null) LayoutRebuilder.ForceRebuildLayoutImmediate(content);

        ScrollRect scroll = tab.contentParent.GetComponentInParent<ScrollRect>(true);
        RectTransform viewport = scroll != null ? (scroll.viewport != null ? scroll.viewport : scroll.transform as RectTransform) : null;
        Rect viewRect = viewport != null ? WorldRect(viewport) : default;

        int index = 0;
        foreach (Transform child in tab.contentParent)
        {
            if (!child.gameObject.activeSelf) continue;
            if (viewport != null && child is RectTransform cr && !viewRect.Overlaps(WorldRect(cr))) continue;
            UIMotion.PopIn(child, delay + UIMotion.StaggerDelay(index++));
        }
    }

    private static Rect WorldRect(RectTransform rect)
    {
        var corners = new Vector3[4];
        rect.GetWorldCorners(corners);
        return Rect.MinMaxRect(corners[0].x, corners[0].y, corners[2].x, corners[2].y);
    }

    /// <summary>
    /// Overload helper to filter categories by integer index (useful for Inspector UnityEvents).
    /// </summary>
    public void FilterByCategoryInt(int categoryIndex)
    {
        FilterByCategory((ShopItemCategory)categoryIndex);
    }

    /// <summary>
    /// Overload helper to filter categories by string name (useful for Inspector UnityEvents).
    /// </summary>
    public void FilterByCategoryString(string categoryName)
    {
        if (System.Enum.TryParse(categoryName, true, out ShopItemCategory result))
        {
            FilterByCategory(result);
        }
        else
        {
            Debug.LogWarning($"[InGameShopManager] Unknown category name: {categoryName}");
        }
    }

    /// <summary>
    /// Fill colour for a tab. The active tab picks up its collection's accent colour so the five
    /// shop sections stay distinguishable at a glance; inactive tabs share one muted tint.
    /// </summary>
    private Color GetTabColor(ShopItemCategory category, bool isActive)
    {
        if (!isActive) return unselectedTabColor;
        if (!useCategoryAccentColors) return selectedTabColor;

        // Keep the authored alpha so a translucent tab stays translucent.
        Color accent = ShopTaxonomy.GetCategoryColor(category);
        accent.a = selectedTabColor.a;
        return accent;
    }

    private CategoryTab FindTabForCategory(ShopItemCategory category)
    {
        if (categoryTabs != null)
        {
            foreach (var tab in categoryTabs)
            {
                if (tab != null && tab.category == category)
                {
                    return tab;
                }
            }
        }
        return null;
    }

    /// <summary>The card art configured for a quality band, or null when the tier has no entry.</summary>
    public ShopTierVisuals GetVisualsForTier(ShopItemTier tier)
    {
        if (tierVisuals != null)
        {
            foreach (var visuals in tierVisuals)
            {
                if (visuals != null && visuals.tier == tier)
                {
                    return visuals;
                }
            }
        }
        return null;
    }

    private void SpawnShopItemUI(ShopItemData data, Transform parent)
    {
        if (parent == null || shopItemUIPrefab == null) return;

        GameObject spawnedObj = Instantiate(shopItemUIPrefab, parent);
        ShopItemUI itemUI = spawnedObj.GetComponent<ShopItemUI>();
        if (itemUI != null)
        {
            itemUI.Initialize(data, GetVisualsForTier(data.itemTier));

            // Hook up click listener to purchase/select item
            if (itemUI.purchaseButton != null)
            {
                ShopItemUI currentItem = itemUI;
                itemUI.purchaseButton.onClick.AddListener(() => SelectAndUseItem(currentItem));
            }

            spawnedShopItemUIs.Add(itemUI);
        }
    }

    private void SpawnInventoryItemUI(TreasureBoxRewardItemData data, Transform parent)
    {
        if (parent == null || inventoryItemUIPrefab == null) return;

        GameObject spawnedObj = Instantiate(inventoryItemUIPrefab, parent);
        InventoryItemUI itemUI = spawnedObj.GetComponent<InventoryItemUI>();
        if (itemUI != null)
        {
            int qty = InventoryManager.Instance != null ? InventoryManager.Instance.GetItemQuantity(data.itemID) : data.quantity;
            itemUI.Initialize(data, qty);
            spawnedInventoryItemUIs.Add(itemUI);
            // Note: Select button / placing logic is excluded as requested
        }
    }

    public void UpdateInventoryUI(TreasureBoxRewardItemData data)
    {
        RefreshInventoryCards();
    }

    private void HandleInventoryQuantityChanged(string itemID)
    {
        RefreshInventoryCards();
    }

    private void RefreshInventoryCards()
    {
        int totalOwned = 0;
        int activeTierItems = 0;
        foreach (InventoryItemUI itemUI in spawnedInventoryItemUIs)
        {
            if (itemUI == null || itemUI.RewardItemData == null) continue;
            TreasureBoxRewardItemData data = itemUI.RewardItemData;
            int quantity = InventoryManager.Instance != null
                ? InventoryManager.Instance.GetItemQuantity(data.itemID) : data.quantity;
            itemUI.Initialize(data, quantity);
            // The inventory also serves as the treasure reward catalogue: keep unowned
            // rewards visible with their original locked/quantity-zero card state.
            if (!itemUI.gameObject.activeSelf) itemUI.gameObject.SetActive(true);
            if (quantity > 0) totalOwned++;
            if (data.itemCategory == selectedInventoryCategory) activeTierItems++;
        }

        viewUI?.SetInventoryState(totalOwned, activeTierItems,
            inventoryItemsDatabase != null && inventoryItemDatas != null, selectedInventoryCategory);
    }

    private CanvasGroup GetOrAddCanvasGroup(GameObject go)
    {
        if (go == null) return null;
        CanvasGroup cg = go.GetComponent<CanvasGroup>();
        if (cg == null)
        {
            cg = go.AddComponent<CanvasGroup>();
        }
        return cg;
    }
}
