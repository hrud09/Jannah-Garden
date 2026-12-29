using UnityEngine;
using UnityEngine.UI;
using UnityEngine.AddressableAssets;
using System.Collections;
using System.Collections.Generic;
using FlutterIntegration;

[System.Serializable]
public class PlacedItemSaveData
{
    public string uniqueId;
    public string prefabName;
    public SerializableVector3 position;
    public SerializableQuaternion rotation;
    public float remainingDuration;
    public float totalDuration;

    // sourceItemId/sourceKind are the authoritative key used to resolve this item's prefab back to a
    // ShopItemData/TreasureBoxRewardItemData asset on load (see ResolveItemPrefabRef). prefabName is
    // kept for display/debugging only — it is no longer used for lookup.
    public string sourceItemId;
    public PlacedItemSource sourceKind;
}

[System.Serializable]
public class SaveStateCollection
{
    public double gameClosedTimeUnix;

    /// <summary>
    /// Bumped on every save. Used only to break ties when two devices report the same save second —
    /// see <see cref="ItemPlacementManager.IsCloudStateNewer"/>.
    /// </summary>
    public int revision;

    public List<PlacedItemSaveData> items = new List<PlacedItemSaveData>();
}

public class ItemPlacementManager : MonoBehaviour
{
    public static ItemPlacementManager Instance { get; private set; }

    public static event System.Action<PlaceableItem> OnItemPlaced;

    /// <summary>Fired when an item is taken out of the garden, whether returned to the store or picked up to be moved.</summary>
    public static event System.Action<PlaceableItem> OnItemRemoved;

    /// <summary>
    /// Fired when a placement's prefabs start downloading (true) and again when they finish, fail or are
    /// cancelled (false). Shop cards listen so they can lock themselves for the duration: only one
    /// placement can be in flight at a time, so a second tap supersedes the download the player is
    /// already waiting on and strands it (see <see cref="InternalPreparePlacement"/>). Fires only on an
    /// actual change of state — but note a cache hit still fires true then false within the same frame,
    /// because the load resolves synchronously.
    /// </summary>
    public static event System.Action<bool> OnDownloadStateChanged;

    public RectTransform crosshairRect;
    public TerrainCollider terrainCollider;
    public Button placeButton;

    [Header("Timer Area Placement")]
    [Tooltip("Local offset from an item's ground position (rotated by its facing) applied when pinning " +
             "its PlaceableItem.timerHolder signboard to the ground - lets it sit forward/aside/embedded " +
             "rather than exactly at the root.")]
    public Vector3 timerHolderGroundOffset;

    /// <summary>Cached in <see cref="UpdatePlacementPosition"/> instead of resolving Camera.main every call.</summary>
    private Camera _cachedMainCamera;

    [Header("Placement Radius")]
    [Tooltip("Max horizontal distance from the player the ghost can be positioned. Looking further than " +
             "this clamps the ghost to the radius edge along the same look direction, so an item can't " +
             "be dropped somewhere unreachable (across a lake, through a mountain, etc). Looking inside " +
             "the radius has no effect - the ghost tracks the crosshair/terrain intersection directly.")]
    public float placementRadius = 15f;

    [Header("Grid Placement")]
    [Tooltip("The lattice items snap to. Left empty, one is created on this object at startup and " +
             "anchored to the placement terrain.")]
    public GardenGrid grid;

    [Tooltip("Draws the lattice and the footprint highlight on the ground. Left empty, one is created " +
             "as a child at startup.")]
    public PlacementGridView gridView;

    [Tooltip("Optional. Freely rotates the item being placed - the slider's 0-1 range maps to a full " +
             "0-360 degree turn. Hidden and inert while nothing is being placed.")]
    public Slider rotationSlider;

    [Tooltip("Snap placements to the grid and show the overlay. Turning this off restores the old " +
             "free-form behaviour wholesale — an escape hatch, not a gameplay option.")]
    public bool useGrid = true;

    [Tooltip("Refuse to confirm a placement that overlaps another item, runs off the terrain or sits " +
             "on ground too steep for it. Turned off, the highlight still turns red but the player " +
             "can place anyway.")]
    public bool blockInvalidPlacements = true;

    [Tooltip("Optional. Abandons the placement in progress. For a relocation the item goes back where " +
             "it was; for a fresh purchase the item is handed back the same way a return would.")]
    public Button cancelPlacementButton;

    [Header("Shop/Prefab References")]
    public InGameShopManager shopManager;

    [Header("Animals")]
    [Tooltip("One-shot effect played where a shop animal appears. Animals skip the placement timer and " +
             "the fence barrier: they arrive at once, ready to ride.")]
    public GameObject animalSpawnVfx;

    [Tooltip("Seconds before the animal spawn effect is returned to the pool.")]
    public float animalSpawnVfxLifetime = 3f;

    [Header("Fences")]
    [Tooltip("How close (metres) the aim point must come to where a new fence section would join an " +
             "existing one before it snaps there.")]
    public float fenceSnapDistance = 1.0f;

    [Tooltip("Snap reach (metres) for the section placed just before, so a run of fence keeps going " +
             "without the player having to aim precisely at its open end.")]
    public float fenceChainSnapReach = 2.2f;

    [Tooltip("How far a fence section is sunk below the lowest ground under it, so neither end floats.")]
    public float fenceGroundSink = 0.02f;

    [Header("Memory")]
    [Tooltip("How many distinct downloaded item prefabs AddressableItemLoader keeps cached beyond " +
             "what the garden/current placement actually needs. Item meshes run tens of MB each, and " +
             "this process also carries the Flutter engine embedding it — a low cap trades a brief " +
             "reload toast for a bounded memory footprint instead of an OS-level OOM kill after a few " +
             "minutes of browsing the shop. Items already placed in the garden are never evicted.")]
    [Range(0, 20)]
    public int maxCachedUnusedItemPrefabs = 6;

    [Header("Return To Asset Store")]
    [Tooltip("Share of the Noor Coin price refunded when a shop item is returned to the store. " +
             "1 = the full price back, 0.5 = half. Treasure box rewards always come back as one whole item.")]
    [Range(0f, 1f)]
    public float storeRefundRate = 1f;

    private GameObject currentPlacedObject;
    private GameObject _pendingItemPrefab;
    private float _pendingDuration;
    private int _pendingRequiredXPLevel;
    private TreasureBoxRewardItemData _pendingRewardItemData;
    private PlacedItemSource _pendingSourceKind = PlacedItemSource.Unknown;
    private string _pendingSourceItemId;

    // ── Async prefab loading (Addressables) ──────────────────────────────────────
    // True while a placement's real/preview prefabs are downloading, i.e. between InternalPreparePlacement
    // starting and FinishPreparingPlacement/HandlePlacementLoadFailure ending it. currentPlacedObject alone
    // can no longer stand in for "a placement is in progress" — the ghost doesn't exist yet during the load.
    private bool _isPreparingPlacement;
    // Bumped every time a new placement starts or the pending one is cleared, so a load callback from a
    // superseded request (the player picked a different item before the first one finished downloading)
    // can recognize it's stale and no-op instead of resurrecting an abandoned ghost.
    private int _placementRequestVersion;
    // True while RebuildGardenAsync is reconstructing the garden from a save (cold start or a cloud
    // adopt) — guards SaveEverything from persisting a partially-populated garden mid-rebuild.
    private bool _isRebuildingGarden;

    // Saved items whose Addressable bundle failed to download during the last RebuildGardenAsync (no
    // network / not cached yet on a new device). Kept here and re-merged into every snapshot by
    // BuildCurrentState/ToPayload so they aren't dropped from the save for good — the next successful
    // load gets another chance to resolve them. Items whose reference is genuinely invalid (the source
    // ShopItemData/TreasureBoxRewardItemData asset no longer exists) are not kept here and stay dropped.
    private readonly List<PlacedItemSaveData> _unresolvedItems = new List<PlacedItemSaveData>();

    // Caller-supplied hooks for the placement request currently in flight (typically the shop), so it
    // can find out when to stop waiting: onReady once the ghost is actually up, onFailed if the download
    // failed or this request got superseded by a newer one before it could finish. See InternalPreparePlacement.
    private System.Action _pendingPlacementReadyCallback;
    private System.Action _pendingPlacementFailedCallback;

    // Live download progress reporting for the request in flight — polled once a frame in Update() rather
    // than pushed, since AddressableItemLoader/Addressables only expose PercentComplete as a snapshot, not
    // an event. The two refs are whatever InternalPreparePlacement is currently downloading; progress is
    // the average of both since the real and preview prefabs download concurrently.
    private System.Action<float> _pendingPlacementProgressCallback;
    private AssetReferenceGameObject _pendingProgressPrefabRef;
    private AssetReferenceGameObject _pendingProgressPreviewRef;
    private float _lastReportedPlacementProgress = -1f;

    // ── Grid placement state ──────────────────────────────────────────────────
    // The footprint is measured from the *real* prefab, never the ghost: the ghost is spawned at 0.2x
    // and items keep growing for as long as their timer runs, so a footprint taken from what is on
    // screen would have a sapling claim a fifth of the ground the grown tree needs.
    private Vector2Int _pendingFootprint = Vector2Int.one;
    private Vector2Int _pendingFootprintOverride;
    private float _pendingFootprintScale = 1f;

    // Continuous yaw offset applied on top of _ghostBaseRotation, in degrees. The slider's centre (0.5)
    // is 0 degrees - the model's authored facing - so dragging left/right turns it either way from
    // there; see OnRotationSliderChanged for the (sliderValue - 0.5) * 360 mapping. Grid occupancy still
    // needs an axis-aligned rectangle, so footprint claims are derived by rounding this to the nearest
    // quarter-turn - see RefreshPendingFootprint.
    private float _pendingRotationDegrees;

    // The preview prefab's authored rotation. Placement yaw is applied on top of it rather than
    // replacing it, because several models are authored pre-rotated.
    private Quaternion _ghostBaseRotation = Quaternion.identity;

    // When true, the preview tilts to match the terrain normal beneath it (e.g. path tiles).
    private bool _pendingAlignToTerrain;

    // Last grid cell the ghost snapped to, so the step tick fires on a crossing rather than every
    // frame the player holds the camera still.
    private Vector2Int _lastGhostCell;
    private bool _hasGhostCell;

    private Vector2Int _snapAnchor;
    private bool _hasSnapAnchor;
    private RectInt _pendingArea;
    private PlacementValidity _pendingValidity = PlacementValidity.Valid;

    // ── Fence placement state ─────────────────────────────────────────────────
    // Set while the item being placed is a fence section. Fences snap to the joints of sections already
    // standing (FenceNetwork), turn only in quarter-turns, and after a purchase keep coming one after
    // another — each paid for separately — until the player cancels.
    private FenceSegment _pendingFence;
    private bool _isFenceChainContinuation;
    private FenceSegment _chainLastPlaced;
    private bool _hasFenceSnap;
    private FenceNetwork.Candidate _fenceSnap;
    private readonly List<FenceNetwork.Candidate> _fenceCandidates = new List<FenceNetwork.Candidate>();
    private readonly List<RectInt> _fenceJointCells = new List<RectInt>(2);
    private readonly List<string> _fenceJointOwners = new List<string>(4);
    private System.Func<RectInt, bool> _fenceOccupancyTest;

    // ── Relocation state ──────────────────────────────────────────────────────
    // A relocation is a placement that reuses an existing item's identity and growth progress instead
    // of minting a new one, and that must not charge the player or award XP a second time.
    private bool _isRelocating;
    private string _relocateUniqueId;
    private float _relocateRemainingDuration;
    private Vector3 _relocateOriginalPosition;
    private Quaternion _relocateOriginalRotation;
    private RectInt _relocateOriginalArea;
    private bool _relocateHadArea;

    private List<PlaceableItem> activePlacedItems = new List<PlaceableItem>();
    private const string SAVE_KEY = "PlacedItemsData";

    // ── Save state ────────────────────────────────────────────────────────────
    private int _revision;
    private double _lastSavedAtUnix;

    /// <summary>A garden from the cloud that arrived mid-placement, waiting for the player to finish.</summary>
    private SaveStateCollection _deferredCloudState;

    // Ref-counted: while above zero a cloud garden is held back like it is mid-placement. Taken around a
    // rewarded "move" ad, because the ad backgrounds the app and the resume sync can rebuild the garden
    // under the item the player paid to move (QA v1.12.8 #3).
    private int _cloudAdoptHolds;

    //Fencing Management
    public FenceBarrier fenceBarrierPrefab;

    // One barrier per item still growing, keyed by its uniqueId - spawned when the item is placed,
    // despawned the moment its placement timer finishes (or the item leaves the garden early via
    // relocate/return). See SpawnFenceBarrierFor/DespawnFenceBarrierFor.
    private readonly Dictionary<string, FenceBarrierEntry> _activeFenceBarriers = new Dictionary<string, FenceBarrierEntry>();

    private struct FenceBarrierEntry
    {
        public FenceBarrier barrier;
        public System.Action unsubscribe;
    }

    /// <summary>
    /// True while an item is following the crosshair and waiting to be confirmed, or while its prefab is
    /// still downloading (before the ghost even exists).
    /// </summary>
    public bool IsPlacing => currentPlacedObject != null || _isPreparingPlacement;

    /// <summary>True while a save is being rebuilt into the scene; items may be re-pooled under new ids.</summary>
    public bool IsRebuildingGarden => _isRebuildingGarden;

    /// <summary>Holds any incoming cloud garden until <see cref="ReleaseCloudAdopt"/>.</summary>
    public void HoldCloudAdopt() => _cloudAdoptHolds++;

    /// <summary>Releases one <see cref="HoldCloudAdopt"/>; adopts a held cloud garden once none remain.</summary>
    public void ReleaseCloudAdopt()
    {
        if (_cloudAdoptHolds > 0) _cloudAdoptHolds--;
        ApplyDeferredCloudState();
    }

    /// <summary>The placed item with this id, or null.</summary>
    public PlaceableItem FindPlacedItem(string uniqueId)
    {
        if (string.IsNullOrEmpty(uniqueId)) return null;
        foreach (var p in activePlacedItems)
            if (p != null && p.uniqueId == uniqueId) return p;
        return null;
    }

    /// <summary>
    /// True only for the download half of <see cref="IsPlacing"/> — a placement's prefabs are on the wire
    /// and the ghost does not exist yet. Lets a card that spawns or re-enables mid-download catch up on a
    /// state change it wasn't around to hear; see <see cref="OnDownloadStateChanged"/>.
    /// </summary>
    public bool IsDownloadingItem => _isPreparingPlacement;

#if UNITY_EDITOR
    /// <summary>Editor-only: when set, placement aims here instead of where the crosshair meets the terrain.</summary>
    [System.NonSerialized] public Vector3? DebugAimOverride;
#endif

    /// <summary>True when the placement in progress is moving an item that is already in the garden.</summary>
    public bool IsRelocating => _isRelocating;

    /// <summary>True once the grid is anchored and snapping is switched on.</summary>
    private bool UseGrid => useGrid && grid != null && grid.IsReady;

    /// <summary>Everything currently wrong with where the ghost is standing.</summary>
    public PlacementValidity CurrentValidity => _pendingValidity;

    /// <summary>
    /// Whether the Place button should do anything. Distinct from <see cref="CurrentValidity"/>: the
    /// highlight always shows the truth, but only <see cref="blockInvalidPlacements"/> makes it binding.
    /// </summary>
    public bool CanConfirmPlacement =>
        !UseGrid || !blockInvalidPlacements || _pendingValidity == PlacementValidity.Valid;

    /// <summary>
    /// Whether the item currently being placed may stand in a garden area the player has not unlocked
    /// yet. True for treasure-box rewards: the player never chose which item a box would hand them, so
    /// a reward that can only go in the one zone they happen to have open would sit in the inventory
    /// until the garden caught up. The ground between areas (road, sand, water) still refuses them -
    /// see <see cref="GardenAreaManager.IsPlaceableAt"/>.
    /// </summary>
    private bool PendingIgnoresAreaLocks => _pendingSourceKind == PlacedItemSource.InventoryItem;

    /// <summary>Every item currently standing in the garden.</summary>
    public IReadOnlyList<PlaceableItem> ActivePlacedItems => activePlacedItems;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
    }

    private void Start()
    {
        if (placeButton != null)
        {
            placeButton.onClick.AddListener(HandlePlaceButtonClick);
            placeButton.gameObject.SetActive(false); // Hide the place button by default
        }

        if (cancelPlacementButton != null)
        {
            cancelPlacementButton.onClick.AddListener(CancelPlacement);
            cancelPlacementButton.gameObject.SetActive(false);
        }

        // Before LoadPlacedItems: the rebuild claims cells as it goes, so the lattice has to exist first.
        SetupGrid();

        // Before loading, so a cloud copy that lands from here on is handed to us rather than missed.
        CloudSave.Register(SAVE_KEY, HandleCloudGarden);

        // Checked before loading: a fresh install / new device has no local garden yet.
        bool hasLocalGarden = SaveSystem.Exists(SAVE_KEY);

        // Load previously placed items on startup
        LoadPlacedItems();

        HoldLoadingScreenUntilGardenReady(hasLocalGarden);
    }

    /// <summary>Longest the garden keeps the loading screen up waiting on the cloud / rebuild.</summary>
    private const float GardenReadyHoldSeconds = 20f;

    /// <summary>
    /// Keeps the loading screen up until the placed items are in the scene. After a reinstall there is no
    /// local save, so the garden used to appear empty and items popped in seconds later once the cloud
    /// copy arrived and its bundles downloaded (QA v1.12.8 #8). With a local save only the local rebuild
    /// is waited on, so a normal launch doesn't wait on the network.
    /// </summary>
    private void HoldLoadingScreenUntilGardenReady(bool hasLocalGarden)
    {
        LoadingScreenManager screen = LoadingScreenManager.Instance;
        if (screen == null || !screen.IsLoading) return;
        if (hasLocalGarden && !_isRebuildingGarden) return;

        screen.AddLoadHold(this);
        StartCoroutine(ReleaseLoadHoldWhenGardenReady(screen, hasLocalGarden));
    }

    private IEnumerator ReleaseLoadHoldWhenGardenReady(LoadingScreenManager screen, bool hasLocalGarden)
    {
        float until = Time.realtimeSinceStartup + GardenReadyHoldSeconds;
        // A frame first so CloudSave's own Start has begun its sync if it runs after us.
        yield return null;

        while (Time.realtimeSinceStartup < until &&
               (_isRebuildingGarden || (!hasLocalGarden && CloudSave.IsSyncing)))
        {
            yield return null;
        }

        if (Time.realtimeSinceStartup >= until)
            Debug.LogWarning("[ItemPlacementManager] Garden not ready in time — revealing it anyway; items will finish loading in place.");

        if (screen != null) screen.RemoveLoadHold(this);
    }

    private void OnDestroy()
    {
        if (Instance == this) CloudSave.Unregister(SAVE_KEY, HandleCloudGarden);
        if (LoadingScreenManager.Instance != null) LoadingScreenManager.Instance.RemoveLoadHold(this);

        if (placeButton != null) placeButton.onClick.RemoveListener(HandlePlaceButtonClick);
        if (cancelPlacementButton != null) cancelPlacementButton.onClick.RemoveListener(CancelPlacement);
        if (rotationSlider != null) rotationSlider.onValueChanged.RemoveListener(OnRotationSliderChanged);

        if (Instance == this) Instance = null;
    }

    // The OS low-memory response used to live here. It now sits on MemoryPressureResponder, a
    // DontDestroyOnLoad singleton, because this manager only exists in the Jannah Garden scene: once
    // the player walked into Outer Garden — the heaviest scene in the game — the handler went with it
    // and nothing answered the OS at all. See MemoryPressureResponder and oom_crash_fix_guide.md.

    private void Update()
    {
        if (currentPlacedObject != null)
        {
            UpdatePlacementPosition();

            // Keeps the overlay centred as the player walks. Cheap: it only re-samples terrain heights
            // once the player has actually moved a metre.
            if (gridView != null && UseGrid) gridView.SetCenter(transform.position, placementRadius);
        }

        if (_isPreparingPlacement && _pendingPlacementProgressCallback != null)
        {
            float progress = (AddressableItemLoader.GetProgress(_pendingProgressPrefabRef)
                + AddressableItemLoader.GetProgress(_pendingProgressPreviewRef)) * 0.5f;

            // PercentComplete jitters slightly frame to frame; only push an update when it actually moves,
            // so the UI isn't rebuilding its label text every single frame for no visible change.
            if (!Mathf.Approximately(progress, _lastReportedPlacementProgress))
            {
                _lastReportedPlacementProgress = progress;
                _pendingPlacementProgressCallback.Invoke(progress);
            }
        }
    }

    private void OnApplicationQuit()
    {
        SaveEverything();
    }

    private void OnApplicationPause(bool pauseStatus)
    {
        if (pauseStatus)
        {
            SaveEverything();
        }
    }

    /// <summary>
    /// Writes the garden out both locally and to Firebase. An item being moved is not in the garden
    /// right now — it is a ghost following the crosshair — so put it back first, or leaving the game
    /// mid-move would save a garden without it and lose it for good.
    /// </summary>
    private void SaveEverything()
    {
        // The garden is mid-reconstruction (cold start / cloud adopt) — activePlacedItems is only
        // partially populated right now. Writing it out would overwrite the save file (and the cloud
        // mirror) with an incomplete garden; the on-disk/cloud copy this is rebuilding from is already
        // the correct source of truth, so there is nothing to gain by saving mid-rebuild.
        if (_isRebuildingGarden) return;

        if (_isRelocating)
        {
            CancelPlacement();
        }
        else if (currentPlacedObject != null)
        {
            // A new item mid-placement: it was already paid for when it was picked in the shop (coins,
            // an ad or real money), but it only joins the save once it is put down. Leaving the game with
            // the ghost still following the crosshair used to drop it silently — paid for and gone.
            // Put it down where it stands if that spot is legal; otherwise cancel, which refunds coins.
            FinalizeOrCancelPendingPlacement();
        }

        SavePlacedItems();
    }

    /// <summary>
    /// Settles an unconfirmed first-time placement when the game is closing or going to the background:
    /// places it at the ghost's current spot when that spot is valid, or cancels it (refunding a coin
    /// purchase) when it is not.
    /// </summary>
    private void FinalizeOrCancelPendingPlacement()
    {
        if (currentPlacedObject == null || _isRelocating) return;

        // A fence section the run started on its own after the last one went down: the player never
        // chose to put this one anywhere, so hand its coins back instead of planting it.
        if (_isFenceChainContinuation)
        {
            CancelPlacement();
            return;
        }

        if (_pendingItemPrefab != null && CanConfirmPlacement)
        {
            Debug.Log("[ItemPlacementManager] Game closing mid-placement — placing the item where it stands.");
            PlaceItem();
        }
        else
        {
            Debug.Log("[ItemPlacementManager] Game closing mid-placement on an invalid spot — cancelling it.");
            CancelPlacement();
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    //  PLACEMENT
    // ═══════════════════════════════════════════════════════════════════════════

    /// <param name="onReady">Called once the ghost preview is actually up — a cache hit resolves this
    /// synchronously, before <see cref="PreparePlacement(ShopItemData, System.Action, System.Action, System.Action{float})"/> even returns.</param>
    /// <param name="onFailed">Called if the download fails, or if this request is superseded by a newer
    /// one before it can finish (never both — exactly one of onReady/onFailed fires per call).</param>
    /// <param name="onProgress">Called roughly once a frame with a 0–1 estimate while downloading. Never
    /// called at all for a cache hit, since there is nothing to wait on.</param>
    public void PreparePlacement(ShopItemData itemData, System.Action onReady = null, System.Action onFailed = null,
        System.Action<float> onProgress = null)
    {
        if (itemData == null || itemData.itemPrefabRef == null || !itemData.itemPrefabRef.RuntimeKeyIsValid())
        {
            onFailed?.Invoke();
            return;
        }

        // Buying something in the middle of a move would overwrite the relocation state and lose the
        // item being carried. Put it back first.
        if (_isRelocating) CancelPlacement();

        _pendingRequiredXPLevel = itemData.requiredXPLevel;
        _pendingRewardItemData = null;
        _pendingSourceKind = PlacedItemSource.ShopItem;
        _pendingSourceItemId = itemData.itemID;

        GameEvents.PlacementStarted("Shop", itemData.itemID, itemData.itemCategory.ToString());
        onFailed = ReportDownloadFailure(onFailed, itemData.itemID);

        InternalPreparePlacement(itemData.itemPrefabRef, itemData.itemPlacementModelPrefabRef, itemData.placementTimerDuration, onReady, onFailed, onProgress);
    }

    /// <param name="onReady">Called once the ghost preview is actually up — a cache hit resolves this
    /// synchronously, before <see cref="PreparePlacement(TreasureBoxRewardItemData, System.Action, System.Action, System.Action{float})"/> even returns.</param>
    /// <param name="onFailed">Called if the download fails, or if this request is superseded by a newer
    /// one before it can finish (never both — exactly one of onReady/onFailed fires per call).</param>
    /// <param name="onProgress">Called roughly once a frame with a 0–1 estimate while downloading. Never
    /// called at all for a cache hit, since there is nothing to wait on.</param>
    public void PreparePlacement(TreasureBoxRewardItemData itemData, System.Action onReady = null, System.Action onFailed = null,
        System.Action<float> onProgress = null)
    {
        if (itemData == null || itemData.itemPrefabRef == null || !itemData.itemPrefabRef.RuntimeKeyIsValid())
        {
            onFailed?.Invoke();
            return;
        }

        // As above: never let a new placement swallow the item currently being moved.
        if (_isRelocating) CancelPlacement();

        _pendingRequiredXPLevel = 0; // No XP reward for treasure box items
        _pendingRewardItemData = itemData;
        _pendingSourceKind = PlacedItemSource.InventoryItem;
        _pendingSourceItemId = itemData.itemID;

        GameEvents.PlacementStarted("Inventory", itemData.itemID, itemData.itemCategory.ToString());
        onFailed = ReportDownloadFailure(onFailed, itemData.itemID);

        InternalPreparePlacement(itemData.itemPrefabRef, itemData.itemPlacementModelPrefabRef, itemData.placementTimerDuration, onReady, onFailed, onProgress);
    }

    /// <summary>
    /// The single write point for <see cref="_isPreparingPlacement"/>, so <see cref="OnDownloadStateChanged"/>
    /// cannot drift out of sync with it — every path that starts, finishes, fails or cancels a load goes
    /// through here. Idempotent, so the paths that unwind through more than one of those (a failure that
    /// then clears the pending placement) still announce the state change exactly once.
    /// </summary>
    // True once this request has told the player a download is running, so the matching "100%" toast is
    // only shown to a player who actually saw the "Downloading..." one — a cache hit stays silent.
    private bool _downloadToastShown;

    private void SetPreparingPlacement(bool preparing)
    {
        if (_isPreparingPlacement == preparing) return;

        _isPreparingPlacement = preparing;
        OnDownloadStateChanged?.Invoke(preparing);
    }

    /// <summary>
    /// Starts (or restarts) a placement: downloads the real and preview prefabs — a no-op if both are
    /// already cached from a previous download this session — then hands off to
    /// <see cref="FinishPreparingPlacement"/> once both resolve, or <see cref="HandlePlacementLoadFailure"/>
    /// if either fails. <paramref name="previewRef"/> may be an unassigned reference; it falls back to
    /// <paramref name="prefabRef"/>.
    /// </summary>
    private void InternalPreparePlacement(AssetReferenceGameObject prefabRef, AssetReferenceGameObject previewRef, float duration,
        System.Action onReady = null, System.Action onFailed = null, System.Action<float> onProgress = null)
    {
        // If there's an existing preview being placed, destroy it
        if (currentPlacedObject != null)
        {
            Objectpool.Instance.Despawn(currentPlacedObject);
            currentPlacedObject = null;
        }

        // This request supersedes whatever was in flight (e.g. BeginRelocate interrupting a shop
        // download). That old request's loaded-callbacks will now see a stale requestVersion and quietly
        // no-op instead of calling FinishPreparingPlacement/HandlePlacementLoadFailure — so its caller
        // would otherwise be stuck waiting forever. Tell it to give up.
        System.Action supersededFailed = _pendingPlacementFailedCallback;
        _pendingPlacementReadyCallback = onReady;
        _pendingPlacementFailedCallback = onFailed;
        _pendingPlacementProgressCallback = onProgress;
        _pendingProgressPrefabRef = prefabRef;
        _lastReportedPlacementProgress = -1f;
        _downloadToastShown = false;
        supersededFailed?.Invoke();

        _pendingItemPrefab = null;
        _pendingDuration = duration;
        SetPreparingPlacement(true);
        int requestVersion = ++_placementRequestVersion;

        AssetReferenceGameObject effectivePreviewRef =
            previewRef != null && previewRef.RuntimeKeyIsValid() ? previewRef : prefabRef;
        _pendingProgressPreviewRef = effectivePreviewRef;

        GameObject resolvedReal = null;
        GameObject resolvedPreview = null;
        bool realReady = false;
        bool previewReady = false;

        StartCoroutine(ShowSlowLoadToastAfterDelay(requestVersion));

        void TryFinish()
        {
            if (requestVersion != _placementRequestVersion) return; // superseded by a newer request
            if (!realReady || !previewReady) return;

            if (resolvedReal == null || resolvedPreview == null)
            {
                HandlePlacementLoadFailure();
                return;
            }

            FinishPreparingPlacement(resolvedReal, resolvedPreview, duration);
        }

        AddressableItemLoader.LoadAsync(prefabRef, loaded =>
        {
            if (requestVersion != _placementRequestVersion) return;
            resolvedReal = loaded;
            realReady = true;
            TryFinish();
        });

        AddressableItemLoader.LoadAsync(effectivePreviewRef, loaded =>
        {
            if (requestVersion != _placementRequestVersion) return;
            resolvedPreview = loaded;
            previewReady = true;
            TryFinish();
        });
    }

    /// <summary>Shows a "downloading" toast if a placement is still loading after a short delay — never
    /// fires for a cache hit, since those resolve synchronously before this coroutine's first yield.</summary>
    private IEnumerator ShowSlowLoadToastAfterDelay(int requestVersion)
    {
        yield return new WaitForSecondsRealtime(0.3f);

        if (requestVersion == _placementRequestVersion && _isPreparingPlacement && ToastMessageManager.Instance != null)
        {
            _downloadToastShown = true;
            GameSfx.Play(SoundEffect.AssetDownloadStart);
            ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("placement.downloading_item"));
        }
    }

    /// <summary>The tail of the old synchronous InternalPreparePlacement — spawns the ghost once both
    /// the real and preview prefabs have actually been resolved.</summary>
    private void FinishPreparingPlacement(GameObject prefab, GameObject previewPrefab, float duration)
    {
        SetPreparingPlacement(false);

        // Close the loop on the "Downloading..." toast: the player was told to wait, so tell them the
        // wait is over. Skipped when no download toast was shown (a cache hit resolves instantly and a
        // "100%" toast out of nowhere would just be noise).
        if (_downloadToastShown)
        {
            _downloadToastShown = false;
            GameSfx.Play(SoundEffect.AssetDownloadComplete);
            if (ToastMessageManager.Instance != null)
            {
                ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("placement.download_complete"));
            }
        }
        _pendingItemPrefab = prefab;
        _pendingFence = prefab.GetComponent<FenceSegment>();
        _hasFenceSnap = false;
        // Animals and fence sections arrive at once - no growing timer, no barrier (see IsInstantItem).
        _pendingDuration = IsInstantItem(prefab) ? 0f : duration;
        duration = _pendingDuration;

        currentPlacedObject = Objectpool.Instance.Spawn(previewPrefab);

        // Placement yaw sits on top of whatever rotation the model was authored with, so the authored
        // one has to be captured before any yaw is applied.
        _ghostBaseRotation = currentPlacedObject.transform.rotation;
        _pendingFootprintOverride = ResolveFootprintOverride(_pendingSourceKind, _pendingSourceItemId);
        _pendingFootprintScale = ResolveFootprintScale(_pendingSourceKind, _pendingSourceItemId);
        _pendingAlignToTerrain = ResolveAlignToTerrain(_pendingSourceKind, _pendingSourceItemId);

        // A relocated item keeps the facing it already had; a fresh one starts unrotated.
        _pendingRotationDegrees = _isRelocating
            ? ItemFootprint.YawDegreesFromRotation(_relocateOriginalRotation, _ghostBaseRotation)
            : 0f;

        RefreshPendingFootprint();

        // Disable PlaceableItem on the ghost so the countdown doesn't start yet
        PlaceableItem placeable = currentPlacedObject.GetComponent<PlaceableItem>();
        if (placeable != null)
        {
            placeable.enabled = false;

            // Make sure the preview starts unsaturated
            placeable.UpdateSaturation(0f, -1);
            // The ghost shows the item at its full grown size, so the player positions it against the
            // space it will actually take up once it finishes growing (the placed item still grows in
            // from 0.2x — that is the timer's animation, not the size it ends at).
            placeable.SetScaleMultiplier(1f);

            // Show the timer label immediately so the player can see the
            // duration before confirming placement.
            placeable.PreviewTimer(_isRelocating ? _relocateRemainingDuration : duration);
        }

        if (UseGrid && gridView != null) gridView.Show(transform.position, placementRadius);

        if (rotationSlider != null)
        {
            rotationSlider.gameObject.SetActive(true);
            rotationSlider.SetValueWithoutNotify(0.5f + _pendingRotationDegrees / 360f);
        }

        UpdatePlacementPosition();

        // Activate the placement button
        if (placeButton != null)
        {
            placeButton.gameObject.SetActive(true);
            var btnText = placeButton.GetComponentInChildren<TMPro.TMP_Text>();
            // Via LocalizedRendering, not a raw .text assign: "স্থাপন করুন" needs HarfBuzz shaping for its
            // স্থ conjunct, and the Arabic/Urdu strings need their joined forms.
            if (btnText != null) LocalizedRendering.SetText(btnText, LocalizationManager.Instance.Get(_isRelocating ? "placement.button_move_here" : "placement.button_place"));
        }

        if (cancelPlacementButton != null)
        {
            cancelPlacementButton.gameObject.SetActive(true);
        }

        System.Action readyCallback = _pendingPlacementReadyCallback;
        _pendingPlacementReadyCallback = null;
        _pendingPlacementFailedCallback = null;
        _pendingPlacementProgressCallback = null;
        readyCallback?.Invoke();
    }

    /// <summary>
    /// The real or preview prefab failed to download. Unwinds exactly like a cancelled placement — refund
    /// a fresh purchase, or (in the unreachable-in-v1 case a relocate's already-cached prefab somehow
    /// fails to reload) log it, since the live instance is already gone by this point.
    /// </summary>
    private void HandlePlacementLoadFailure()
    {
        SetPreparingPlacement(false);

        GameSfx.Play(SoundEffect.AssetDownloadFailed);

        if (ToastMessageManager.Instance != null)
        {
            ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("placement.download_failed"));
        }

        if (_isRelocating)
        {
            Debug.LogError("[ItemPlacementManager] Relocate failed to reload an already-cached prefab — item lost.");
        }
        else
        {
            RefundPendingPurchase();
        }

        ClearPendingPlacement();
        ApplyDeferredCloudState();

        System.Action failedCallback = _pendingPlacementFailedCallback;
        _pendingPlacementReadyCallback = null;
        _pendingPlacementFailedCallback = null;
        _pendingPlacementProgressCallback = null;
        failedCallback?.Invoke();
    }

    /// <summary>
    /// Handles the placeButton click.
    /// Immediately confirms and finalizes placement.
    /// </summary>
    public void HandlePlaceButtonClick()
    {
        if (currentPlacedObject == null) return;

        if (!CanConfirmPlacement)
        {
            GameSfx.Play(SoundEffect.ItemPlaceBlocked);
            ShowBlockedToast();
            return;
        }

        GameSfx.PlayAt(SoundEffect.ItemPlace, currentPlacedObject.transform);

        // Finalize placement immediately
        PlaceItem();
    }

    /// <summary>
    /// Projects a ray from the camera through the crosshair onto the terrain collider, snaps the
    /// result to the grid and updates the preview object, the footprint highlight and the Place
    /// button's enabled state.
    /// </summary>
    private void UpdatePlacementPosition()
    {
        if (currentPlacedObject == null || terrainCollider == null || crosshairRect == null) return;

        if (_cachedMainCamera == null) _cachedMainCamera = Camera.main;
        if (_cachedMainCamera == null) return;

        // Cast a ray from camera through crosshair screen space position
        Ray ray = _cachedMainCamera.ScreenPointToRay(crosshairRect.position);
        RaycastHit hit;

#if UNITY_EDITOR
        // Lets an editor test aim the placement at an exact spot without steering the camera.
        if (DebugAimOverride.HasValue)
        {
            hit = default;
            hit.point = DebugAimOverride.Value;
            hit.normal = Vector3.up;
        }
        else
#endif
        // Raycast specifically against the TerrainCollider
        if (!terrainCollider.Raycast(ray, out hit, 1000f)) return;

        if (!UseGrid)
        {
            Vector3 clamped = ClampToPlacementRadius(hit.point, placementRadius);
            currentPlacedObject.transform.position = clamped;
            currentPlacedObject.transform.rotation = ComputePlacementRotation(hit.normal);
            return;
        }

        if (_pendingFence != null)
        {
            UpdateFencePlacementPosition(hit.point);
            return;
        }

        // An item has to fit inside the reachable bubble whole, not just have its pivot inside it, so
        // the clamp works against a radius shrunk by the block's half-diagonal. Doing it here rather
        // than only in the validity check means looking into the distance slides the ghost to the
        // furthest spot it can legally stand, instead of stranding it somewhere permanently red.
        float halfDiagonal = new Vector2(_pendingFootprint.x, _pendingFootprint.y).magnitude * grid.CellSize * 0.5f;
        Vector3 target = ClampToPlacementRadius(hit.point, Mathf.Max(0f, placementRadius - halfDiagonal));

        Vector3 snapped = grid.Snap(target, _pendingFootprint, ref _snapAnchor, ref _hasSnapAnchor);

        // Ground height has to come from the snapped spot, not the raw hit: snapping moves the point
        // by up to a cell diagonally, and on any slope that is the difference between an item standing
        // on the ground and one hovering above or buried in it.
        snapped.y = grid.SampleHeight(snapped);

        currentPlacedObject.transform.rotation = ComputePlacementRotation(grid.SampleNormal(snapped));

        if (_hasGhostCell && _lastGhostCell != _snapAnchor) GameSfx.Play(SoundEffect.ItemGhostStep);
        _lastGhostCell = _snapAnchor;
        _hasGhostCell = true;

        _pendingArea = new RectInt(_snapAnchor, _pendingFootprint);

        // Occupancy is always evaluated, even when blockInvalidPlacements is off, so the highlight
        // tells the truth about the spot regardless of whether the rule is being enforced.
        _pendingValidity = grid.Evaluate(_pendingArea, transform.position, placementRadius, checkOccupancy: true,
            ignoreAreaLocks: PendingIgnoresAreaLocks);

        currentPlacedObject.transform.position = snapped;

        if (gridView != null) gridView.SetFootprint(_pendingArea, _pendingValidity == PlacementValidity.Valid);
        if (placeButton != null) placeButton.interactable = CanConfirmPlacement;
    }

    /// <summary>
    /// The fence version of <see cref="UpdatePlacementPosition"/>. Near a fence already standing, the
    /// section snaps to one of its joints — post onto a free open end, or open end onto a post — either
    /// straight on or turning a right angle, whichever lands closest to where the player is aiming.
    /// Elsewhere it snaps to the grid like any item, but only in quarter-turns, because the cells it
    /// claims are axis-aligned and a 1.5 m section at 45° would claim the wrong ground.
    /// </summary>
    private void UpdateFencePlacementPosition(Vector3 hitPoint)
    {
        float half = _pendingFence.halfLength;
        Vector3 target = ClampToPlacementRadius(hitPoint, Mathf.Max(0f, placementRadius - half));

        // A move never chains, and a fence carried away from its run should snap wherever it is aimed.
        FenceSegment preferred = _isRelocating ? null : _chainLastPlaced;
        FenceNetwork.GetSnapCandidates(target, half, fenceSnapDistance, preferred, fenceChainSnapReach, _fenceCandidates);

        bool found = false;
        float bestScore = float.MaxValue;
        FenceNetwork.Candidate best = default;
        RectInt bestArea = default;
        Vector2Int bestFootprint = Vector2Int.one;
        PlacementValidity bestValidity = PlacementValidity.Valid;

        for (int i = 0; i < _fenceCandidates.Count; i++)
        {
            FenceNetwork.Candidate c = _fenceCandidates[i];
            Vector2Int footprint = FenceFootprintFor(c.yaw);
            var area = new RectInt(grid.NearestAnchor(c.centre, footprint), footprint);
            PlacementValidity validity = EvaluateFenceArea(area, c.centre, c.yaw);

            float dx = c.centre.x - target.x;
            float dz = c.centre.z - target.z;
            float score = Mathf.Sqrt(dx * dx + dz * dz);

            // Carrying a run straight on is what a player laying fence wants most of the time. Big enough
            // that with the crosshair still on the section just placed, straight on beats both corners
            // (1.5 m away less this, against ~1.05 m for a corner).
            if (c.anchor == preferred && c.straight && !c.ontoPost) score -= 0.6f;
            // A little stickiness, so the ghost doesn't flicker between two joints the aim sits between.
            if (_hasFenceSnap && c.anchor == _fenceSnap.anchor && c.joint == _fenceSnap.joint
                && Mathf.Approximately(c.yaw, _fenceSnap.yaw)) score -= 0.15f;
            // A spot that works always beats one that doesn't.
            if (validity != PlacementValidity.Valid) score += 100f;

            if (score < bestScore)
            {
                found = true;
                bestScore = score;
                best = c;
                bestArea = area;
                bestFootprint = footprint;
                bestValidity = validity;
            }
        }

        Vector3 centre;
        float yaw;

        if (found)
        {
            bool changed = !_hasFenceSnap || best.anchor != _fenceSnap.anchor || best.joint != _fenceSnap.joint
                || !Mathf.Approximately(best.yaw, _fenceSnap.yaw);
            if (changed) GameSfx.Play(SoundEffect.ItemRotate);

            _hasFenceSnap = true;
            _fenceSnap = best;
            _hasSnapAnchor = false; // Free grid snapping re-centres on the aim when the snap lets go.

            centre = best.centre;
            yaw = best.yaw;
            _pendingFootprint = bestFootprint;
            _pendingArea = bestArea;
            _pendingValidity = bestValidity;
            _hasGhostCell = false;
        }
        else
        {
            _hasFenceSnap = false;

            yaw = FenceSegment.QuantizeYaw(_pendingRotationDegrees);
            Vector2Int footprint = FenceFootprintFor(yaw);
            if (footprint != _pendingFootprint) _hasSnapAnchor = false;
            _pendingFootprint = footprint;

            centre = grid.Snap(target, footprint, ref _snapAnchor, ref _hasSnapAnchor);

            if (_hasGhostCell && _lastGhostCell != _snapAnchor) GameSfx.Play(SoundEffect.ItemGhostStep);
            _lastGhostCell = _snapAnchor;
            _hasGhostCell = true;

            _pendingArea = new RectInt(_snapAnchor, footprint);
            _pendingValidity = EvaluateFenceArea(_pendingArea, centre, yaw);
        }

        centre.y = FenceGroundHeight(centre, yaw, half);

        currentPlacedObject.transform.SetPositionAndRotation(centre, Quaternion.Euler(0f, yaw, 0f) * _ghostBaseRotation);

        if (gridView != null) gridView.SetFootprint(_pendingArea, _pendingValidity == PlacementValidity.Valid);
        if (placeButton != null) placeButton.interactable = CanConfirmPlacement;
    }

    /// <summary>Cells a fence section claims at <paramref name="yaw"/>.</summary>
    private Vector2Int FenceFootprintFor(float yaw)
    {
        int steps = Mathf.RoundToInt(FenceSegment.QuantizeYaw(yaw) / 90f) % 4;
        return ItemFootprint.Compute(_pendingItemPrefab, steps, grid.CellSize, _pendingFootprintOverride, _pendingFootprintScale);
    }

    /// <summary>
    /// Placement rules for a fence section standing on <paramref name="area"/>: the usual ones, except
    /// that the sections it joins at either end may share the cells right at those joints, and it does
    /// not count towards (or get stopped by) a zone's item limit.
    /// </summary>
    private PlacementValidity EvaluateFenceArea(RectInt area, Vector3 centre, float yaw)
    {
        Vector3 axis = FenceSegment.AxisFor(yaw) * _pendingFence.halfLength;

        _fenceJointCells.Clear();
        _fenceJointOwners.Clear();
        AddFenceJoint(centre + axis);
        AddFenceJoint(centre - axis);

        if (_fenceOccupancyTest == null)
        {
            _fenceOccupancyTest = a => grid.IsAreaFreeAtJoints(a, _fenceJointCells, _fenceJointOwners);
        }

        return grid.Evaluate(area, transform.position, placementRadius, checkOccupancy: true,
            ignoreAreaLocks: PendingIgnoresAreaLocks, occupancyTest: _fenceOccupancyTest, ignoreZoneCap: true);
    }

    /// <summary>Records the 2x2 cells around the joint at <paramref name="end"/> and who stands at it.</summary>
    private void AddFenceJoint(Vector3 end)
    {
        Vector2Int corner = grid.WorldToCorner(end);
        _fenceJointCells.Add(new RectInt(corner.x - 1, corner.y - 1, 2, 2));
        FenceNetwork.OwnersAt(corner, _fenceJointOwners);
    }

    /// <summary>
    /// After a fence section bought from the shop goes down, starts the next one straight away — paid
    /// for now, snapped to the end of the one just placed — so a run of fence is laid tap after tap
    /// instead of a trip to the shop per section. Cancel ends the run and refunds the section still in
    /// hand. Only the first section of a run earns placement XP.
    /// </summary>
    private void TryContinueFenceChain(string itemId, FenceSegment lastPlaced)
    {
        ShopItemData data = FindShopItemData(itemId);
        if (data == null || data.acquisitionType != ShopAcquisitionType.NoorCoins) return;

        if (data.noorCoinCost > 0)
        {
            if (NoorCoinManager.Instance == null || NoorCoinManager.Instance.Balance < data.noorCoinCost
                || !NoorCoinManager.Instance.TrySpend(data.noorCoinCost, GameEvents.CoinSink.ShopPurchase, data.itemID))
            {
                if (ToastMessageManager.Instance != null && LocalizationManager.Instance != null)
                {
                    ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("placement.fence_out_of_coins"));
                }
                return;
            }
        }

        _chainLastPlaced = lastPlaced;
        _isFenceChainContinuation = true;
        PreparePlacement(data);
        // PreparePlacement reads the XP reward off the item; the run already earned it once.
        _pendingRequiredXPLevel = 0;
    }

    /// <summary>
    /// Spawns the barrier that surrounds a newly-placed item while it grows - a no-op if no
    /// <see cref="fenceBarrierPrefab"/> is assigned or the item is already fully grown (e.g. relocating
    /// an item whose timer already finished). Removes itself the moment <paramref name="uniqueId"/>'s
    /// item finishes growing, or earlier if the item leaves the garden first (see <see cref="RemoveFromGarden"/>).
    ///
    /// Must run before <see cref="PlaceableItem.Initialize"/> on <paramref name="placeable"/>: it hands the
    /// barrier's <see cref="FenceBarrier.ClosestTimerSignBoardReferenceTransform"/> X/Z over to the item so its
    /// plant-in animation targets the right spot from its very first frame instead of the old offset-based
    /// one and then snapping. <paramref name="uniqueId"/> and <paramref name="alreadyFullyGrown"/> are
    /// therefore taken as parameters rather than read off <paramref name="placeable"/>, which hasn't been
    /// (re)initialized yet at call time.
    /// </summary>
    private void SpawnFenceBarrierFor(PlaceableItem placeable, string uniqueId, bool alreadyFullyGrown)
    {
        if (fenceBarrierPrefab == null || placeable == null || alreadyFullyGrown) return;

        DespawnFenceBarrierFor(uniqueId); // safety net against a stale leftover entry

        GameObject barrierObject = Objectpool.Instance.Spawn(
            fenceBarrierPrefab.gameObject, placeable.transform.position, placeable.transform.rotation);
        FenceBarrier barrier = barrierObject.GetComponent<FenceBarrier>();
        if (barrier == null)
        {
            Objectpool.Instance.Despawn(barrierObject);
            return;
        }

        placeable.SetTimerAreaXZFromFenceBarrier(barrier.ClosestTimerSignBoardReferenceTransform);

        void HandleFullyPlaced() => DespawnFenceBarrierFor(uniqueId);
        placeable.OnFullyPlaced += HandleFullyPlaced;

        _activeFenceBarriers[uniqueId] = new FenceBarrierEntry
        {
            barrier = barrier,
            unsubscribe = () => placeable.OnFullyPlaced -= HandleFullyPlaced,
        };

        barrier.PlayDropInAnimation();
    }

    /// <summary>
    /// Removes the barrier standing around <paramref name="uniqueId"/>'s item, if any - lets its fences
    /// tumble away under physics (see <see cref="FenceBarrier.PlayDespawnAnimation"/>) before the barrier
    /// is returned to the pool.
    /// </summary>
    private void DespawnFenceBarrierFor(string uniqueId)
    {
        if (uniqueId == null) return;
        if (!_activeFenceBarriers.TryGetValue(uniqueId, out FenceBarrierEntry entry)) return;

        _activeFenceBarriers.Remove(uniqueId);
        entry.unsubscribe?.Invoke();

        FenceBarrier barrier = entry.barrier;
        if (barrier == null) return;

        barrier.PlayDespawnAnimation(() => Objectpool.Instance.Despawn(barrier.gameObject));
    }

    /// <summary>The yaw applied on top of the model's authored rotation, in degrees.</summary>
    private static Quaternion YawFor(float degrees) => Quaternion.Euler(0f, degrees, 0f);

    /// <summary>
    /// Live callback for rotationSlider - centred at 0.5 (the authored facing), dragging out to either
    /// end turns the item a full 180 degrees that way. Rectangular footprints only swap axes at
    /// quarter-turns, so the snap anchor is dropped and re-derived on the next frame whenever that
    /// snapped footprint changes - keeping the old anchor would swing the block away from the crosshair
    /// instead of turning it in place.
    /// </summary>
    public void OnRotationSliderChanged(float sliderValue)
    {
        if (currentPlacedObject == null) return;

        float previous = _pendingRotationDegrees;
        _pendingRotationDegrees = (sliderValue - 0.5f) * 360f;

        // One tick per quarter-turn boundary crossed. A drag sweeps through hundreds of values, so
        // sounding every change would be a continuous buzz; the quarter-turns are also the only
        // steps that actually change the footprint the grid measures.
        if (Mathf.FloorToInt(previous / 90f) != Mathf.FloorToInt(_pendingRotationDegrees / 90f))
        {
            GameSfx.Play(SoundEffect.ItemRotate);
        }

        RefreshPendingFootprint();
        UpdatePlacementPosition();
    }

    /// <summary>Re-measures the cells the pending item claims at its current rotation. Grid occupancy
    /// is axis-aligned, so the free rotation is rounded to the nearest quarter-turn for this purpose.</summary>
    private void RefreshPendingFootprint()
    {
        if (grid == null || _pendingItemPrefab == null) return;

        int footprintSteps = (((Mathf.RoundToInt(_pendingRotationDegrees / 90f)) % 4) + 4) % 4;
        _pendingFootprint = ItemFootprint.Compute(
            _pendingItemPrefab, footprintSteps, grid.CellSize, _pendingFootprintOverride, _pendingFootprintScale);

        _hasSnapAnchor = false;
    }

    /// <summary>The designer-authored footprint override for an item, if its source asset carries one.</summary>
    private Vector2Int ResolveFootprintOverride(PlacedItemSource kind, string itemId)
    {
        if (kind == PlacedItemSource.InventoryItem)
        {
            TreasureBoxRewardItemData reward = FindInventoryItemData(itemId);
            return reward != null ? reward.gridFootprintOverride : Vector2Int.zero;
        }

        ShopItemData shopData = FindShopItemData(itemId);
        return shopData != null ? shopData.gridFootprintOverride : Vector2Int.zero;
    }

    /// <summary>The designer-authored footprint scale for an item. Treasure-box rewards have no such
    /// field, so they always use the default (1).</summary>
    private float ResolveFootprintScale(PlacedItemSource kind, string itemId)
    {
        if (kind == PlacedItemSource.InventoryItem) return 1f;

        ShopItemData shopData = FindShopItemData(itemId);
        return shopData != null ? shopData.footprintScale : 1f;
    }

    /// <summary>Whether the item should tilt to match the terrain surface normal while placing.</summary>
    private bool ResolveAlignToTerrain(PlacedItemSource kind, string itemId)
    {
        if (kind == PlacedItemSource.InventoryItem) return false;

        ShopItemData shopData = FindShopItemData(itemId);
        return shopData != null && shopData.alignToTerrain;
    }

    /// <summary>
    /// Computes the preview rotation from the pending yaw and authored base rotation, tilting to
    /// match <paramref name="surfaceNormal"/> when <see cref="_pendingAlignToTerrain"/> is enabled.
    /// </summary>
    private Quaternion ComputePlacementRotation(Vector3 surfaceNormal)
    {
        Quaternion baseYaw = YawFor(_pendingRotationDegrees) * _ghostBaseRotation;
        if (!_pendingAlignToTerrain) return baseYaw;

        Vector3 normal = surfaceNormal.sqrMagnitude > 0.0001f ? surfaceNormal.normalized : Vector3.up;
        return Quaternion.FromToRotation(Vector3.up, normal) * baseYaw;
    }

    /// <summary>Explains the first real reason the current spot was refused.</summary>
    private void ShowBlockedToast()
    {
        if (ToastMessageManager.Instance == null || LocalizationManager.Instance == null) return;

        // Area lock is checked first because it is the only reason that is about the player's
        // progression rather than the spot: "you haven't unlocked this part of the garden yet" is
        // what they need to hear, even if the ground also happens to be steep or taken.
        // "This zone is full" comes next for the same reason: it is a fact about the zone the player
        // chose, not about the patch of grass under the ghost, and moving a step sideways will not
        // fix it the way it would for a taken or steep spot.
        if ((_pendingValidity & PlacementValidity.AreaLocked) == 0
            && (_pendingValidity & PlacementValidity.ZoneFull) != 0)
        {
            GardenAreaManager areas = GardenAreaManager.Instance;

            // The zone the block is actually standing in, which is the one the rule measured - not
            // the one the player happens to be standing in, which can be the other side of a road.
            Vector3 blockCentre = grid != null && grid.IsReady
                ? grid.CellAreaCenter(_pendingArea.min, _pendingArea.size)
                : transform.position;

            GardenAreaDefinition here = areas != null ? areas.AreaAt(blockCentre) : null;

            ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get(
                "placement.blocked_zone_full",
                areas != null && areas.map != null ? areas.map.DisplayName(here) : string.Empty,
                areas != null ? areas.LimitFor(here) : 0));
            return;
        }

        string key =
            (_pendingValidity & PlacementValidity.AreaLocked) != 0 ? "placement.blocked_area_locked" :
            (_pendingValidity & PlacementValidity.Occupied) != 0 ? "placement.blocked_occupied" :
            (_pendingValidity & PlacementValidity.TooSteep) != 0 ? "placement.blocked_steep" :
            (_pendingValidity & PlacementValidity.OutOfRadius) != 0 ? "placement.blocked_too_far" :
            "placement.blocked_off_terrain";

        ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get(key));
    }

    /// <summary>
    /// Creates the lattice and its overlay if the scene does not already provide them, and anchors the
    /// lattice to the placement terrain.
    ///
    /// The anchor is deliberately the Terrain's own transform rather than anything computed at runtime:
    /// placements travel to the player's other devices through Firebase as raw world positions, and a
    /// lattice that could land differently per device would let a garden that was flush on a phone come
    /// back a cell out on a tablet.
    /// </summary>
    private void SetupGrid()
    {
        Terrain resolved = terrainCollider != null ? terrainCollider.GetComponent<Terrain>() : null;
        if (resolved == null) resolved = Terrain.activeTerrain;

        if (grid == null)
        {
            grid = GardenGrid.Instance != null ? GardenGrid.Instance : gameObject.AddComponent<GardenGrid>();
        }

        grid.Bind(resolved);

        if (!grid.IsReady)
        {
            Debug.LogWarning("[ItemPlacementManager] No terrain to anchor the placement grid to - "
                + "falling back to free-form placement.");
        }

        if (gridView == null)
        {
            var viewObject = new GameObject("PlacementGridView");
            viewObject.transform.SetParent(transform, false);
            gridView = viewObject.AddComponent<PlacementGridView>();
        }

        gridView.Bind(grid);
        gridView.Hide();

        if (rotationSlider != null)
        {
            rotationSlider.onValueChanged.AddListener(OnRotationSliderChanged);
            // Dragging the slider must not also turn the camera (QA v1.12.8 #9).
            if (rotationSlider.GetComponent<CameraLockWhilePressed>() == null)
                rotationSlider.gameObject.AddComponent<CameraLockWhilePressed>();
            rotationSlider.gameObject.SetActive(false);
        }
    }

    /// <summary>Claims the cells a newly confirmed item stands on.</summary>
    private void RegisterGridArea(PlaceableItem placeable, Vector3 worldPosition)
    {
        if (grid == null || !grid.IsReady || placeable == null) return;

        RectInt area = UseGrid ? _pendingArea : grid.AreaCovering(worldPosition, _pendingFootprint);
        placeable.SetGridArea(area);
        grid.Occupy(area, placeable.uniqueId);
    }

    /// <summary>
    /// Keeps the ghost within <paramref name="radius"/> of the player. A hit point inside the radius
    /// is used as-is (the ghost tracks the crosshair/terrain intersection directly); a hit point beyond
    /// it is pulled back along the same look direction to the radius edge, then re-sampled against the
    /// terrain so it still sits on the ground at that clamped spot rather than at the original (likely
    /// very different) hit height.
    /// </summary>
    private Vector3 ClampToPlacementRadius(Vector3 hitPoint, float radius)
    {
        Vector3 playerPos = transform.position;
        Vector3 flatOffset = hitPoint - playerPos;
        flatOffset.y = 0f;

        float flatDistance = flatOffset.magnitude;
        if (flatDistance <= radius || flatDistance < 0.0001f)
        {
            return hitPoint;
        }

        Vector3 direction = flatOffset / flatDistance;
        Vector3 clampedXZ = playerPos + direction * radius;

        Terrain terrain = terrainCollider != null ? terrainCollider.GetComponent<Terrain>() : null;
        if (terrain != null)
        {
            float terrainY = terrain.SampleHeight(clampedXZ) + terrain.transform.position.y;
            return new Vector3(clampedXZ.x, terrainY, clampedXZ.z);
        }

        // No Terrain component to resample height from - fall back to the original hit height rather
        // than leaving the ghost floating or buried at the wrong elevation.
        return new Vector3(clampedXZ.x, hitPoint.y, clampedXZ.z);
    }

    /// <summary>
    /// Confirms placement of the current item, sets up placement time tracking, and saves the game state.
    /// </summary>
    public void PlaceItem()
    {
        if (currentPlacedObject == null) return;

        // Guarded here as well as on the button: relocation and tutorial flows can drive placement
        // without going through the HUD.
        if (!CanConfirmPlacement)
        {
            ShowBlockedToast();
            return;
        }

        // ── Swap ghost → real prefab ──────────────────────────────────────────
        // Record where the ghost ended up, then destroy it.
        Vector3 confirmedPosition = currentPlacedObject.transform.position;
        Quaternion confirmedRotation = currentPlacedObject.transform.rotation;
        Objectpool.Instance.Despawn(currentPlacedObject);
        currentPlacedObject = null;

        // Spawn the real item prefab at the confirmed position.
        if (_pendingItemPrefab == null)
        {
            Debug.LogWarning("[ItemPlacementManager] PlaceItem: no pending item prefab available.");
            ClearPendingPlacement();
            return;
        }

        GameObject realObject = Objectpool.Instance.Spawn(_pendingItemPrefab, confirmedPosition, confirmedRotation);
        // ─────────────────────────────────────────────────────────────────────

        // Enable and initialize the PlaceableItem component on the real object
        PlaceableItem placeable = realObject.GetComponent<PlaceableItem>();
        if (placeable == null)
        {
            placeable = realObject.AddComponent<PlaceableItem>();
        }

        placeable.enabled = true;

        // Use the duration defined in the data asset as the authoritative source.
        float totalDuration = _pendingDuration;

        // A relocation keeps the item's identity and its growth progress — moving a half-grown tree
        // must not restart its timer, and must not mint a second item in the save file.
        string uniqueId = _isRelocating ? _relocateUniqueId : System.Guid.NewGuid().ToString();
        float remainingDuration = _isRelocating ? _relocateRemainingDuration : totalDuration;

        bool instant = IsInstantItem(_pendingItemPrefab);
        if (instant)
        {
            totalDuration = 0f;
            remainingDuration = 0f;
            if (_pendingItemPrefab.GetComponent<PlacedAnimal>() != null) PlayAnimalSpawnVfx(confirmedPosition);
        }

        // Must happen before Initialize: it feeds the fence barrier's signboard reference X/Z into the
        // item so its plant-in animation (which Initialize can trigger immediately on a pooled instance)
        // targets the right spot from the start. See SpawnFenceBarrierFor.
        SpawnFenceBarrierFor(placeable, uniqueId, remainingDuration <= 0f);

        placeable.Initialize(uniqueId, totalDuration, remainingDuration);
        placeable.SetSource(_pendingSourceKind, _pendingSourceItemId);

        // Strip "(Clone)" suffix so we can find the prefab by name when loading
        string prefabName = realObject.name.Replace("(Clone)", "").Trim();
        placeable.prefabName = prefabName;

        // Add to tracking list and save state
        activePlacedItems.Add(placeable);
        RegisterGridArea(placeable, confirmedPosition);
        TerrainFoliageClearer.ClearFor(grid, placeable.uniqueId); // QA #13
        FenceSegment placedFence = realObject.GetComponent<FenceSegment>();
        if (placedFence != null) FenceNetwork.Register(placedFence);
        SavePlacedItems();

        OnItemPlaced?.Invoke(placeable);
        ReportPlacement(placeable);

        if (_isRelocating)
        {
            // The player already paid for this item the first time round: no XP, no stock consumed.
            if (ToastMessageManager.Instance != null)
            {
                ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("placement.moved"));
            }
        }
        else
        {
            // Award XP if applicable
            if (_pendingRequiredXPLevel > 0 && PlayerXPManager.Instance != null)
            {
                PlayerXPManager.Instance.AddXPForPlacingShopItem(_pendingRequiredXPLevel);
            }

            if (_pendingRewardItemData != null)
            {
                if (InventoryManager.Instance != null)
                {
                    InventoryManager.Instance.ConsumeInventoryItem(_pendingRewardItemData.itemID, 1);
                    _pendingRewardItemData.quantity = InventoryManager.Instance.GetItemQuantity(_pendingRewardItemData.itemID);
                }
                else
                {
                    if (_pendingRewardItemData.quantity > 0) _pendingRewardItemData.quantity--;
                }

                if (shopManager != null)
                {
                    shopManager.UpdateInventoryUI(_pendingRewardItemData);
                }
            }
        }

        bool continueFenceRun = placedFence != null && !_isRelocating && _pendingSourceKind == PlacedItemSource.ShopItem;
        string fenceItemId = _pendingSourceItemId;

        ClearPendingPlacement();
        ApplyDeferredCloudState();
        TrimAddressableCache();

        if (continueFenceRun) TryContinueFenceChain(fenceItemId, placedFence);
    }

    /// <summary>
    /// Abandons the placement in progress. A relocated item goes back exactly where it stood; a freshly
    /// bought one is handed back through the same route a return uses, so the player is never charged
    /// for an item that never made it into the garden.
    /// </summary>
    public void CancelPlacement()
    {
        if (currentPlacedObject == null) return;

        GameEvents.PlacementCancelled(_isRelocating, _pendingSourceItemId);

        Objectpool.Instance.Despawn(currentPlacedObject);
        currentPlacedObject = null;

        if (_isRelocating && _pendingItemPrefab != null)
        {
            RestoreRelocatedItem();
        }
        else
        {
            RefundPendingPurchase();
        }

        ClearPendingPlacement();
        ApplyDeferredCloudState();
        TrimAddressableCache();
    }

    /// <summary>Puts a relocated item back at the position it was picked up from.</summary>
    private void RestoreRelocatedItem()
    {
        GameObject restored = Objectpool.Instance.Spawn(
            _pendingItemPrefab, _relocateOriginalPosition, _relocateOriginalRotation);

        PlaceableItem placeable = restored.GetComponent<PlaceableItem>();
        if (placeable == null)
        {
            placeable = restored.AddComponent<PlaceableItem>();
        }

        placeable.enabled = true;
        placeable.prefabName = restored.name.Replace("(Clone)", "").Trim();

        // See PlaceItem: must happen before Initialize so the item's plant-in animation already knows
        // the fence barrier's signboard reference X/Z.
        SpawnFenceBarrierFor(placeable, _relocateUniqueId, _relocateRemainingDuration <= 0f);

        placeable.Initialize(_relocateUniqueId, _pendingDuration, _relocateRemainingDuration);
        placeable.SetSource(_pendingSourceKind, _pendingSourceItemId);

        activePlacedItems.Add(placeable);
        RestoreRelocatedGridArea(placeable);
        TerrainFoliageClearer.ClearFor(grid, placeable.uniqueId);
        FenceSegment fence = restored.GetComponent<FenceSegment>();
        if (fence != null) FenceNetwork.Register(fence);
        SavePlacedItems();

        if (ToastMessageManager.Instance != null)
        {
            ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("placement.move_cancelled"));
        }
    }

    /// <summary>
    /// Re-claims the cells a relocated item held before it was picked up. Items placed before the grid
    /// existed have no recorded area, so theirs is derived from where they stood.
    /// </summary>
    private void RestoreRelocatedGridArea(PlaceableItem placeable)
    {
        if (grid == null || !grid.IsReady || placeable == null) return;

        RectInt area = _relocateHadArea
            ? _relocateOriginalArea
            : grid.AreaCovering(_relocateOriginalPosition, _pendingFootprint);

        placeable.SetGridArea(area);
        grid.Occupy(area, placeable.uniqueId);
    }

    /// <summary>Gives back whatever a cancelled first-time placement was bought with.</summary>
    private void RefundPendingPurchase()
    {
        if (_pendingSourceKind == PlacedItemSource.InventoryItem && _pendingRewardItemData != null)
        {
            // Stock was not consumed yet — PlaceItem does that — so there is nothing to give back.
            if (ToastMessageManager.Instance != null)
            {
                ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("placement.placement_cancelled"));
            }
            return;
        }

        ShopItemData shopData = FindShopItemData(_pendingSourceItemId);
        int refund = CalculateCoinRefund(shopData);

        if (refund > 0 && NoorCoinManager.Instance != null)
        {
            NoorCoinManager.Instance.Earn(refund, true, GameEvents.CoinSource.Refund, _pendingSourceItemId);
        }
        else if (ToastMessageManager.Instance != null)
        {
            ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("placement.placement_cancelled"));
        }
    }

    /// <summary>
    /// Items that skip the placement timer and fence barrier and are usable the moment they are placed:
    /// the shop animals (anything carrying a <see cref="PlacedAnimal"/>).
    /// </summary>
    public static bool IsInstantItem(GameObject prefab) =>
        prefab != null && (prefab.GetComponent<PlacedAnimal>() != null || prefab.GetComponent<FenceSegment>() != null);

    private void PlayAnimalSpawnVfx(Vector3 position)
    {
        if (animalSpawnVfx == null || Objectpool.Instance == null) return;
        GameObject vfx = Objectpool.Instance.Spawn(animalSpawnVfx, position, Quaternion.identity);
        if (vfx == null) return;
        foreach (ParticleSystem ps in vfx.GetComponentsInChildren<ParticleSystem>(true))
        {
            ps.Clear(true);
            ps.Play(true); // A pooled instance has already played through once.
        }
        Objectpool.Instance.Despawn(vfx, animalSpawnVfxLifetime);
    }

    private void ClearPendingPlacement()
    {
        currentPlacedObject = null;
        _pendingItemPrefab = null;
        _pendingRequiredXPLevel = 0;
        _pendingRewardItemData = null;
        _pendingSourceKind = PlacedItemSource.Unknown;
        _pendingSourceItemId = null;
        _isRelocating = false;
        _relocateUniqueId = null;
        _relocateRemainingDuration = 0f;
        _relocateHadArea = false;

        _pendingRotationDegrees = 0f;
        _hasGhostCell = false;
        _pendingFootprint = Vector2Int.one;
        _pendingFootprintOverride = Vector2Int.zero;
        _pendingFootprintScale = 1f;
        _pendingAlignToTerrain = false;
        _pendingValidity = PlacementValidity.Valid;
        _hasSnapAnchor = false;
        _ghostBaseRotation = Quaternion.identity;

        _pendingFence = null;
        _isFenceChainContinuation = false;
        _chainLastPlaced = null;
        _hasFenceSnap = false;

        SetPreparingPlacement(false);
        _placementRequestVersion++; // invalidate any in-flight load callbacks tied to the placement just cleared

        if (placeButton != null)
        {
            placeButton.gameObject.SetActive(false);
            placeButton.interactable = true;
        }

        if (cancelPlacementButton != null) cancelPlacementButton.gameObject.SetActive(false);
        if (rotationSlider != null)
        {
            rotationSlider.gameObject.SetActive(false);
            rotationSlider.SetValueWithoutNotify(0.5f);
        }
        if (gridView != null) gridView.Hide();
    }

    // ═══════════════════════════════════════════════════════════════════════════
    //  RELOCATE / RETURN
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Picks an already-placed item back up and puts it under the crosshair, so the player can set it
    /// down somewhere else. Its growth timer, identity and source carry over untouched.
    /// </summary>
    /// <returns>False when the item cannot be moved (its prefab is missing, or a placement is already running).</returns>
    public bool BeginRelocate(PlaceableItem item)
    {
        if (!CanRelocate(item, showToast: true)) return false;

        AssetReferenceGameObject prefabRef = ResolveItemPrefabRef(item.sourceKind, item.sourceItemId);

        // Remember everything needed to put it back before the object goes away.
        _isRelocating = true;
        _relocateUniqueId = item.uniqueId;
        _relocateRemainingDuration = item.remainingDuration;
        _relocateOriginalPosition = item.transform.position;
        _relocateOriginalRotation = item.transform.rotation;
        _relocateHadArea = item.hasGridArea;
        _relocateOriginalArea = item.gridArea;

        _pendingRequiredXPLevel = 0;
        _pendingRewardItemData = null;
        _pendingSourceKind = item.sourceKind;
        _pendingSourceItemId = item.sourceItemId;

        float totalDuration = item.placementDuration;
        AssetReferenceGameObject previewRef = ResolvePreviewPrefabRef(item.sourceKind, item.sourceItemId);

        // Take the real item out of the world — the ghost under the crosshair stands in for it until the
        // player puts it down. Nothing is saved yet on purpose: if the app dies mid-move, the last save
        // still has the item where it was, and pause/quit restores it (see OnApplicationPause).
        RemoveFromGarden(item);
        Objectpool.Instance.Despawn(item.gameObject);

        InternalPreparePlacement(prefabRef, previewRef, totalDuration);

        GameSfx.Play(SoundEffect.ItemInteract);
        if (ToastMessageManager.Instance != null)
        {
            ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("placement.aim_move_here"));
        }

        return true;
    }

    /// <summary>
    /// Whether <paramref name="item"/> could be picked up and moved right now. Asked before the
    /// relocate rewarded ad is shown, so a player never watches an ad only to be told the move is
    /// impossible — and asked again by <see cref="BeginRelocate"/>, because the world can change while
    /// the ad plays (the item returned to the store, a garden rebuild, another placement started).
    /// </summary>
    public bool CanRelocate(PlaceableItem item, bool showToast)
    {
        // Membership, not activeInHierarchy: occlusion culling deactivates placed items that are out of view.
        if (item == null || !activePlacedItems.Contains(item)) return false;

        if (IsPlacing)
        {
            if (showToast && ToastMessageManager.Instance != null)
            {
                ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("shop.finish_placing_first"));
            }
            return false;
        }

        AssetReferenceGameObject prefabRef = ResolveItemPrefabRef(item.sourceKind, item.sourceItemId);

        // The prefab standing in as `item` right now was already downloaded to spawn it, so this is
        // always a cache hit in v1 (nothing evicts AddressableItemLoader's cache) — checked rather than
        // assumed so a hypothetical miss fails safely, leaving the live item exactly where it is instead
        // of despawning it ahead of a load that might not succeed.
        if (prefabRef == null || !prefabRef.RuntimeKeyIsValid() || !AddressableItemLoader.TryGetCached(prefabRef, out _))
        {
            Debug.LogWarning($"[ItemPlacementManager] Cannot relocate item (sourceItemId='{item.sourceItemId}') — its prefab is not reachable.");
            if (showToast && ToastMessageManager.Instance != null)
            {
                ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("placement.cannot_move"));
            }
            return false;
        }

        return true;
    }

    /// <summary>
    /// Takes an item out of the garden and hands it back to the Asset Store: a treasure box reward
    /// returns to the inventory as one item, a shop purchase refunds
    /// <see cref="storeRefundRate"/> of its Noor Coin price.
    /// </summary>
    /// <returns>False when the item could not be returned.</returns>
    public bool ReturnToStore(PlaceableItem item)
    {
        if (item == null) return false;

        if (IsPlacing)
        {
            if (ToastMessageManager.Instance != null)
            {
                ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("shop.finish_placing_first"));
            }
            return false;
        }

        PlacedItemSource kind = item.sourceKind;
        string sourceItemId = item.sourceItemId;

        RemoveFromGarden(item);
        Objectpool.Instance.Despawn(item.gameObject);
        SavePlacedItems();
        TrimAddressableCache();

        GameEvents.ItemReturnedToStore(kind.ToString(), sourceItemId,
            kind == PlacedItemSource.InventoryItem ? 0 : CalculateCoinRefund(FindShopItemData(sourceItemId)),
            activePlacedItems.Count);

        GameSfx.Play(SoundEffect.ItemStore);

        // ── Treasure box reward → back on the shelf as one item ───────────────
        TreasureBoxRewardItemData rewardData = kind == PlacedItemSource.ShopItem
            ? null
            : FindInventoryItemData(sourceItemId);

        if (rewardData != null)
        {
            if (InventoryManager.Instance != null)
            {
                InventoryManager.Instance.AddInventoryItem(rewardData.itemID, 1);
                rewardData.quantity = InventoryManager.Instance.GetItemQuantity(rewardData.itemID);
            }
            else
            {
                rewardData.quantity++;
            }

            if (shopManager != null) shopManager.UpdateInventoryUI(rewardData);

            if (ToastMessageManager.Instance != null)
            {
                ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("placement.returned_to_inventory", rewardData.LocalizedName));
            }

            return true;
        }

        // ── Shop purchase → Noor Coins back ───────────────────────────────────
        ShopItemData shopData = FindShopItemData(sourceItemId);
        int refund = CalculateCoinRefund(shopData);

        if (refund > 0 && NoorCoinManager.Instance != null)
        {
            NoorCoinManager.Instance.Earn(refund, true, GameEvents.CoinSource.Refund, sourceItemId);
            return true;
        }

        // Items bought with an ad or with real money have no coin price to give back. They still leave
        // the garden — the player asked for that — but say so rather than pretending they were paid.
        if (ToastMessageManager.Instance != null)
        {
            ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("placement.returned_to_store"));
        }

        return true;
    }

    // ─── Analytics ────────────────────────────────────────────────────────────

    private const string LifetimePlacedKey = "analytics.lifetime_placed";

    /// <summary>Reports a confirmed placement — a move for a relocation, a new garden item otherwise.</summary>
    private void ReportPlacement(PlaceableItem placeable)
    {
        if (_isRelocating)
        {
            GameEvents.ItemMoved(_pendingSourceItemId);
            return;
        }

        string category = _pendingRewardItemData != null
            ? _pendingRewardItemData.itemCategory.ToString()
            : FindShopItemData(_pendingSourceItemId)?.itemCategory.ToString();

        int lifetime = PlayerPrefs.GetInt(LifetimePlacedKey, 0) + 1;
        PlayerPrefs.SetInt(LifetimePlacedKey, lifetime);

        GameEvents.ItemPlaced(_pendingSourceKind == PlacedItemSource.InventoryItem ? "Inventory" : "Shop",
            _pendingSourceItemId, category, activePlacedItems.Count, lifetime);
    }

    private static System.Action ReportDownloadFailure(System.Action onFailed, string itemId)
    {
        return () =>
        {
            GameEvents.PlacementDownloadFailed(itemId);
            onFailed?.Invoke();
        };
    }

    /// <summary>What returning <paramref name="shopData"/> pays out, rounded to a whole coin.</summary>
    private int CalculateCoinRefund(ShopItemData shopData)
    {
        if (shopData == null || shopData.noorCoinCost <= 0) return 0;
        return Mathf.RoundToInt(shopData.noorCoinCost * storeRefundRate);
    }

    /// <summary>Drops an item from the tracking list without touching the object itself.</summary>
    private void RemoveFromGarden(PlaceableItem item)
    {
        // Before the object is despawned: its end cap hangs off it and has to go back to the pool first.
        FenceSegment fence = item.GetComponent<FenceSegment>();
        if (fence != null) FenceNetwork.Unregister(fence);

        activePlacedItems.Remove(item);
        TerrainFoliageClearer.RestoreFor(grid, item.uniqueId); // before the grid forgets the area
        if (grid != null) grid.Release(item.uniqueId);
        item.SetHighlight(false);
        DespawnFenceBarrierFor(item.uniqueId);
        OnItemRemoved?.Invoke(item);
    }

    /// <summary>The real item prefab an already-placed item came from, resolved by source id — used to
    /// re-download it for a relocate or a garden rebuild.</summary>
    private AssetReferenceGameObject ResolveItemPrefabRef(PlacedItemSource kind, string itemId)
    {
        if (kind != PlacedItemSource.InventoryItem)
        {
            ShopItemData shopData = FindShopItemData(itemId);
            if (shopData != null && shopData.itemPrefabRef != null && shopData.itemPrefabRef.RuntimeKeyIsValid())
            {
                return shopData.itemPrefabRef;
            }
        }

        if (kind != PlacedItemSource.ShopItem)
        {
            TreasureBoxRewardItemData rewardData = FindInventoryItemData(itemId);
            if (rewardData != null && rewardData.itemPrefabRef != null && rewardData.itemPrefabRef.RuntimeKeyIsValid())
            {
                return rewardData.itemPrefabRef;
            }
        }

        return null;
    }

    /// <summary>The lightweight ghost model for an item. May return null/invalid — InternalPreparePlacement
    /// falls back to the real prefab ref in that case.</summary>
    private AssetReferenceGameObject ResolvePreviewPrefabRef(PlacedItemSource kind, string itemId)
    {
        if (kind != PlacedItemSource.InventoryItem)
        {
            ShopItemData shopData = FindShopItemData(itemId);
            if (shopData != null) return shopData.itemPlacementModelPrefabRef;
        }

        if (kind != PlacedItemSource.ShopItem)
        {
            TreasureBoxRewardItemData rewardData = FindInventoryItemData(itemId);
            if (rewardData != null) return rewardData.itemPlacementModelPrefabRef;
        }

        return null;
    }

    /// <summary>
    /// Releases whatever <see cref="AddressableItemLoader"/> is holding for items the garden no longer
    /// needs, down to <see cref="maxCachedUnusedItemPrefabs"/> beyond what is actually in use. Call this
    /// after any change that could leave a previously-downloaded prefab unused: a placement finalized,
    /// cancelled or returned, or the garden freshly rebuilt.
    /// </summary>
    private void TrimAddressableCache()
    {
        AddressableItemLoader.TrimCache(maxCachedUnusedItemPrefabs, ComputeInUseAddressableKeys());
    }

    /// <summary>The AssetGUIDs <see cref="AddressableItemLoader"/> must not evict right now: every item
    /// standing in the garden (real + preview model), plus whatever the current placement is mid-load
    /// or mid-carry with.</summary>
    public HashSet<string> ComputeInUseAddressableKeys()
    {
        var keys = new HashSet<string>();

        void AddKey(AssetReferenceGameObject reference)
        {
            if (reference != null && reference.RuntimeKeyIsValid()) keys.Add(reference.AssetGUID);
        }

        foreach (PlaceableItem item in activePlacedItems)
        {
            if (item == null) continue;
            AddKey(ResolveItemPrefabRef(item.sourceKind, item.sourceItemId));
            AddKey(ResolvePreviewPrefabRef(item.sourceKind, item.sourceItemId));
        }

        AddKey(_pendingProgressPrefabRef);
        AddKey(_pendingProgressPreviewRef);

        return keys;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    //  LOCAL SAVE / LOAD
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Saves the current list of placed items and the shutdown timestamp locally, and (through
    /// <see cref="CloudSave"/>) to the player's account in Firebase.
    /// </summary>
    public void SavePlacedItems()
    {
        SaveStateCollection state = BuildCurrentState();

        // The player has just changed the garden, so it is now newer than anything held back from the
        // cloud — keep their edit rather than overwrite it when the placement ends.
        _deferredCloudState = null;

        CloudSave.Save(SAVE_KEY, state);
        Debug.Log($"[ItemPlacementManager] Garden saved — {state.items.Count} item(s).");
    }

    /// <summary>Snapshots the garden as it stands right now.</summary>
    private SaveStateCollection BuildCurrentState()
    {
        // Remove any deleted items from active tracking list
        activePlacedItems.RemoveAll(item => item == null);

        _revision++;
        _lastSavedAtUnix = System.DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        SaveStateCollection state = new SaveStateCollection
        {
            gameClosedTimeUnix = _lastSavedAtUnix,
            revision = _revision
        };

        foreach (var item in activePlacedItems)
        {
            state.items.Add(new PlacedItemSaveData
            {
                uniqueId = item.uniqueId,
                prefabName = item.prefabName,
                position = item.transform.position,
                rotation = item.transform.rotation,
                remainingDuration = item.remainingDuration,
                totalDuration = item.placementDuration,
                sourceItemId = item.sourceItemId,
                sourceKind = item.sourceKind
            });
        }

        // Items whose bundle failed to download during the last rebuild — preserve them in the save too,
        // instead of letting this snapshot (built only from activePlacedItems) quietly erase them for
        // good; see RebuildGardenAsync.
        state.items.AddRange(_unresolvedItems);

        return state;
    }

    /// <summary>
    /// Loads placed items from binary save file and offsets remaining times by offline elapsed duration.
    /// </summary>
    private void LoadPlacedItems()
    {
        if (!SaveSystem.Exists(SAVE_KEY)) return;

        SaveStateCollection state = SaveSystem.Load<SaveStateCollection>(SAVE_KEY);
        if (state == null || state.items == null) return;

        _revision = state.revision;
        _lastSavedAtUnix = state.gameClosedTimeUnix;

        StartCoroutine(RebuildGardenAsync(state));
    }

    /// <summary>
    /// Clears the garden and rebuilds it from <paramref name="state"/>, deducting the time that passed
    /// since the snapshot was taken from every growth timer. Every saved item's prefab is resolved by
    /// <see cref="ResolveItemPrefabRef"/> (source id, not the legacy prefab-name lookup) and downloaded
    /// if it isn't already cached; all downloads for the batch fire concurrently rather than one at a
    /// time, so a garden full of items doesn't serialize into a chain of sequential round trips at cold
    /// start (Addressables' own request-concurrency cap still throttles the actual network use).
    /// </summary>
    private IEnumerator RebuildGardenAsync(SaveStateCollection state)
    {
        _isRebuildingGarden = true;
        _unresolvedItems.Clear();

        double currentUnix = System.DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        double elapsedOffline = state.gameClosedTimeUnix > 0
            ? System.Math.Max(0, currentUnix - state.gameClosedTimeUnix)
            : 0;

        // Take down whatever is standing, so a cloud state that removed an item removes it here too.
        // Fence caps first: they hang off the sections about to go back to the pool.
        FenceNetwork.Clear();
        foreach (var existing in activePlacedItems)
        {
            if (existing == null) continue;
            existing.SetHighlight(false);
            Objectpool.Instance.Despawn(existing.gameObject);
        }
        activePlacedItems.Clear();
        TerrainFoliageClearer.RestoreAll(grid);
        if (grid != null) grid.ClearAll();

        int count = state.items.Count;
        GameObject[] resolvedPrefabs = new GameObject[count];
        bool[] done = new bool[count];
        bool[] hadValidRef = new bool[count];

        for (int i = 0; i < count; i++)
        {
            PlacedItemSaveData itemData = state.items[i];
            AssetReferenceGameObject prefabRef = ResolveItemPrefabRef(itemData.sourceKind, itemData.sourceItemId);

            if (prefabRef == null || !prefabRef.RuntimeKeyIsValid())
            {
                Debug.LogWarning($"[ItemPlacementManager] Failed to resolve a prefab for saved item "
                    + $"(sourceItemId='{itemData.sourceItemId}', sourceKind={itemData.sourceKind}).");
                done[i] = true;
                continue;
            }

            hadValidRef[i] = true;
            int index = i; // capture by value for the closure — `i` itself keeps incrementing
            AddressableItemLoader.LoadAsync(prefabRef, loaded =>
            {
                resolvedPrefabs[index] = loaded;
                done[index] = true;
            });
        }

        while (System.Array.IndexOf(done, false) >= 0)
        {
            yield return null;
        }

        foreach (int i in RebuildOrder(state, resolvedPrefabs))
        {
            GameObject prefab = resolvedPrefabs[i];
            if (prefab == null)
            {
                // A validly-referenced item whose bundle failed to download (offline, first sync on a
                // new device, not cached yet) — keep it pending instead of dropping it for good.
                if (hadValidRef[i]) _unresolvedItems.Add(state.items[i]);
                continue;
            }

            PlacedItemSaveData itemData = state.items[i];
            if (IsTrappedInStructure(itemData, prefab)) MoveOutOfStructure(itemData, prefab);
            SeatOnGround(itemData, prefab);
            GameObject spawned = Objectpool.Instance.Spawn(prefab, itemData.position, itemData.rotation);

            PlaceableItem placeable = spawned.GetComponent<PlaceableItem>();
            if (placeable == null)
            {
                placeable = spawned.AddComponent<PlaceableItem>();
            }

            placeable.enabled = true;
            placeable.prefabName = itemData.prefabName;

            // Deduct the elapsed offline time from the remaining duration
            float newRemaining = itemData.remainingDuration - (float)elapsedOffline;
            if (newRemaining < 0 || IsInstantItem(prefab)) newRemaining = 0; // Animals saved mid-timer by older builds.

            placeable.Initialize(itemData.uniqueId, itemData.totalDuration, newRemaining);
            placeable.SetSource(itemData.sourceKind, itemData.sourceItemId);
            activePlacedItems.Add(placeable);
            RegisterLoadedGridArea(placeable, prefab, itemData);
            TerrainFoliageClearer.ClearFor(grid, placeable.uniqueId);

            FenceSegment fence = spawned.GetComponent<FenceSegment>();
            if (fence != null) FenceNetwork.Register(fence);
        }

        _isRebuildingGarden = false;
        TrimAddressableCache();
    }

    /// <summary>
    /// The order to rebuild saved items in: everything that keeps its spot first, then the items a
    /// structure was built on top of, so those look for free ground with every neighbour already in place.
    /// </summary>
    private List<int> RebuildOrder(SaveStateCollection state, GameObject[] prefabs)
    {
        var order = new List<int>(state.items.Count);
        var trapped = new List<int>();
        for (int i = 0; i < state.items.Count; i++)
        {
            if (prefabs[i] != null && IsTrappedInStructure(state.items[i], prefabs[i])) trapped.Add(i);
            else order.Add(i);
        }
        order.AddRange(trapped);
        return order;
    }

    /// <summary>
    /// True when a fixed structure added after this item was placed (the Public Space) now stands on it.
    /// Only the middle half of the footprint counts: a tree whose canopy brushes a wall is where the
    /// player put it and stays there. Fences stay too, since moving one section would break its run.
    /// </summary>
    private bool IsTrappedInStructure(PlacedItemSaveData itemData, GameObject prefab)
    {
        if (grid == null || !grid.IsReady || prefab.GetComponent<FenceSegment>() != null) return false;

        Vector2 core = (Vector2)LoadedFootprint(prefab, itemData) * (grid.CellSize * 0.5f);
        Vector3 position = itemData.position;
        return PlacementBlocker.IsInsideAny(new Rect(position.x - core.x * 0.5f, position.z - core.y * 0.5f, core.x, core.y));
    }

    /// <summary>Furthest a trapped item is moved. The Public Space is 42 m across, so this clears it from anywhere inside.</summary>
    private const float MaxRescueDistance = 40f;

    /// <summary>
    /// Moves a trapped item to the nearest ground it could be placed on today. The zone item limit is
    /// waived because the player already owns the item. With nowhere free in reach it stays put.
    /// </summary>
    private void MoveOutOfStructure(PlacedItemSaveData itemData, GameObject prefab)
    {
        Vector2Int footprint = LoadedFootprint(prefab, itemData);
        Vector3 from = itemData.position;
        GardenAreaManager areas = GardenAreaManager.Instance;

        for (float radius = 1f; radius <= MaxRescueDistance; radius += 1f)
        {
            int steps = Mathf.CeilToInt(2f * Mathf.PI * radius);
            for (int s = 0; s < steps; s++)
            {
                float angle = 2f * Mathf.PI * s / steps;
                Vector3 probe = from + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                if (areas != null && !areas.IsPlaceableAt(probe, true)) continue; // Cheap test before the full one.

                var area = new RectInt(grid.NearestAnchor(probe, footprint), footprint);
                if (grid.Evaluate(area, Vector3.zero, -1f, checkOccupancy: true, ignoreAreaLocks: true,
                        ignoreZoneCap: true) != PlacementValidity.Valid) continue;

                itemData.position = grid.CellAreaCenter(area.min, footprint);
                Debug.Log($"[ItemPlacementManager] '{itemData.prefabName}' was inside a structure - moved {radius:0} m to free ground.");
                return;
            }
        }

        Debug.LogWarning($"[ItemPlacementManager] '{itemData.prefabName}' is inside a structure and no free ground was found nearby.");
    }

    /// <summary>Cells a saved item covers at the facing it was saved with.</summary>
    private Vector2Int LoadedFootprint(GameObject prefab, PlacedItemSaveData itemData)
    {
        int steps = ItemFootprint.StepsFromRotation(itemData.rotation, prefab.transform.rotation);
        return ItemFootprint.Compute(
            prefab, steps, grid.CellSize,
            ResolveFootprintOverride(itemData.sourceKind, itemData.sourceItemId),
            ResolveFootprintScale(itemData.sourceKind, itemData.sourceItemId));
    }

    /// <summary>
    /// Puts a saved item back on the ground it stands over. Saves hold a world height, so an item placed
    /// before the terrain was reshaped would float above today's ground or be buried in it. Items can only
    /// ever be placed on the terrain, so its height is always the right one and this is safe on every load.
    /// </summary>
    private void SeatOnGround(PlacedItemSaveData itemData, GameObject prefab)
    {
        if (grid == null || !grid.IsReady) return;

        Vector3 position = itemData.position;
        Quaternion rotation = itemData.rotation;

        FenceSegment fence = prefab.GetComponent<FenceSegment>();
        if (fence != null)
        {
            position.y = FenceGroundHeight(position, FenceSegment.QuantizeYaw(rotation.eulerAngles.y), fence.halfLength);
        }
        else
        {
            position.y = grid.SampleHeight(position);

            if (ResolveAlignToTerrain(itemData.sourceKind, itemData.sourceItemId))
            {
                // Swap the tilt of the old ground for today's, keeping the facing the player chose.
                Quaternion authored = prefab.transform.rotation;
                Quaternion placed = rotation * Quaternion.Inverse(authored);
                Quaternion facing = Quaternion.Inverse(Quaternion.FromToRotation(Vector3.up, placed * Vector3.up)) * placed;
                rotation = Quaternion.FromToRotation(Vector3.up, grid.SampleNormal(position)) * facing * authored;
            }
        }

        itemData.position = position;
        itemData.rotation = rotation;
    }

    /// <summary>
    /// Height for a fence section: upright on the lowest ground under it, so neither end ever floats. On a
    /// slope that steps the run down post by post, the way a real fence on a hillside is built.
    /// </summary>
    private float FenceGroundHeight(Vector3 centre, float yaw, float half)
    {
        Vector3 axis = FenceSegment.AxisFor(yaw);
        float ground = Mathf.Min(grid.SampleHeight(centre),
            Mathf.Min(grid.SampleHeight(centre + axis * half), grid.SampleHeight(centre - axis * half)));
        return ground - fenceGroundSink;
    }

    /// <summary>
    /// Claims the cells an item restored from a save is standing on.
    ///
    /// Saved X/Z positions are used exactly as they are, never re-snapped (the height follows the
    /// ground, see <see cref="SeatOnGround"/>, and only an item a structure now stands on is moved, see
    /// <see cref="MoveOutOfStructure"/>). Gardens built before the grid
    /// existed sit at arbitrary offsets, and silently nudging every decoration on the next launch -
    /// then pushing that rewritten layout to Firebase for every player at once - is neither something
    /// anyone asked for nor something that could be undone afterwards. The lattice governs what
    /// happens next instead: as players rearrange, their gardens come into alignment on their own.
    /// </summary>
    private void RegisterLoadedGridArea(PlaceableItem placeable, GameObject prefab, PlacedItemSaveData itemData)
    {
        if (grid == null || !grid.IsReady || placeable == null || prefab == null) return;

        Vector2Int footprint = LoadedFootprint(prefab, itemData);

        // Fence sections are only ever placed on the lattice, centred on a grid line — exactly where
        // AreaCovering's floor could tip either way on a float. Rounding to the nearest anchor is exact.
        RectInt area = prefab.GetComponent<FenceSegment>() != null
            ? new RectInt(grid.NearestAnchor(itemData.position, footprint), footprint)
            : grid.AreaCovering(itemData.position, footprint);
        placeable.SetGridArea(area);
        grid.Occupy(area, placeable.uniqueId);
    }

    /// <summary>Finds the shop entry an item came from by its stable id.</summary>
    /// <summary>
    /// The player-facing, localized name of the shop or inventory asset a placed item came from, or null
    /// when the source is unknown (older saves, scene-authored items).
    /// </summary>
    public string GetLocalizedItemName(PlacedItemSource kind, string itemId)
    {
        if (string.IsNullOrEmpty(itemId)) return null;
        if (kind == PlacedItemSource.InventoryItem)
        {
            TreasureBoxRewardItemData reward = FindInventoryItemData(itemId);
            return reward != null ? reward.LocalizedName : null;
        }
        ShopItemData shopData = FindShopItemData(itemId);
        return shopData != null ? shopData.LocalizedName : null;
    }

    private ShopItemData FindShopItemData(string itemId)
    {
        if (shopManager == null || shopManager.shopItemDatas == null || string.IsNullOrEmpty(itemId)) return null;

        foreach (var data in shopManager.shopItemDatas)
        {
            if (data != null && data.itemID == itemId) return data;
        }

        return null;
    }

    /// <summary>The inventory (treasure box reward) equivalent of <see cref="FindShopItemData"/>.</summary>
    private TreasureBoxRewardItemData FindInventoryItemData(string itemId)
    {
        if (shopManager == null || shopManager.inventoryItemDatas == null || string.IsNullOrEmpty(itemId)) return null;

        foreach (var data in shopManager.inventoryItemDatas)
        {
            if (data != null && data.itemID == itemId) return data;
        }

        return null;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    //  CLOUD SAVE
    //
    //  CloudSave carries the garden to and from Firebase (through Flutter) and decides which copy is
    //  newer. The local save stays the fast path so the garden appears on the first frame; when a newer
    //  copy arrives from the account — another device, a reinstall — it is handed here to rebuild from.
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// A newer garden arrived from Firebase — or null, meaning the account that just signed in has no
    /// garden, so this one is emptied.
    /// </summary>
    private void HandleCloudGarden(string json)
    {
        SaveStateCollection state = json != null ? SaveSystem.FromJson<SaveStateCollection>(json, SAVE_KEY) : null;
        if (state == null) state = new SaveStateCollection();
        if (state.items == null) state.items = new List<PlacedItemSaveData>();

        // Rebuilding mid-placement would yank the preview out from under the player. Hold it until they
        // have finished putting the current item down.
        if (IsPlacing || _cloudAdoptHolds > 0)
        {
            Debug.Log("[ItemPlacementManager] Cloud garden held back until the current placement / move ad finishes.");
            _deferredCloudState = state;
            return;
        }

        AdoptCloudState(state);
    }

    private void AdoptCloudState(SaveStateCollection state)
    {
        _revision = state.revision;
        _lastSavedAtUnix = state.gameClosedTimeUnix;

        // CloudSave has already written this state to the local file, so the next cold start shows it
        // before the cloud answers.
        StartCoroutine(RebuildGardenAsync(state));

        Debug.Log($"[ItemPlacementManager] Restoring garden from the cloud — {state.items.Count} item(s).");
    }

    /// <summary>
    /// Called when a placement ends. Adopts a cloud garden that arrived mid-placement — unless the
    /// placement was confirmed, in which case <see cref="SavePlacedItems"/> already discarded it in
    /// favour of the player's newer edit.
    /// </summary>
    private void ApplyDeferredCloudState()
    {
        if (_deferredCloudState == null || IsPlacing || _cloudAdoptHolds > 0) return;

        SaveStateCollection state = _deferredCloudState;
        _deferredCloudState = null;
        AdoptCloudState(state);
    }
}
