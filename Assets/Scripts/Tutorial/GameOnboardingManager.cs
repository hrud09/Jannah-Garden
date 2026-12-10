using UnityEngine;
using UnityEngine.UI;
using UnityEngine.SceneManagement;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using DG.Tweening;

/// <summary>
/// Drives the full first-time onboarding experience: every HUD button (Shop, Photo Mode, the
/// quick-action drawer and the three tools inside it, Show Treasure Box, Outer Garden) starts hidden
/// and is revealed one at a time as the player earns it, across four sequential flows (core
/// shop/placement/XP loop -> photo mode -> quick-action garden tools -> outer garden). Flow 1 opens
/// with a movement step that highlights the joystick until the player actually moves. Flow 3 first
/// makes the player pull the quick-action drawer open - every tool it then explains lives inside it,
/// and the drawer is invisible (CanvasGroup alpha 0) while closed.
///
/// Persists as a DontDestroyOnLoad singleton (via its TutorialCanvas root) so it survives the
/// Jannah Garden -> Outer Garden scene swap, which is a full LoadSceneMode.Single reload.
/// </summary>
public class GameOnboardingManager : MonoBehaviour
{
    public static GameOnboardingManager Instance { get; private set; }

    /// <summary>True whenever the tutorial's instruction panel is on screen. <see cref="ToastMessageManager"/>
    /// checks this to stay quiet while the tutorial is talking, since the two overlap near the bottom of
    /// the screen.</summary>
    public static bool IsInstructionPanelVisible { get; private set; }

    /// <summary>True while onboarding is actively guiding the player - either the one-time first-run
    /// flows or an on-demand replay. <see cref="TutorialReplayButton"/> hides itself while this is set
    /// so its own icon can't be tapped (or highlighted) mid-tutorial.</summary>
    public static bool IsTutorialActive { get; private set; }

    /// <summary>Raised whenever <see cref="IsTutorialActive"/> changes.</summary>
    public static event System.Action OnTutorialActiveChanged;

    /// <summary>Readable without a live instance (straight off PlayerPrefs) so buttons that gate on it can
    /// decide their visibility in Awake, before the singleton's Start has necessarily run.</summary>
    public static bool IsOnboardingCompleted =>
        PlayerPrefs.GetInt(StageKey, (int)OnboardingStage.NotStarted) >= (int)OnboardingStage.Completed;

    private enum OnboardingStage
    {
        NotStarted = 0,
        Flow1InProgress = 1,
        Flow2InProgress = 3,
        /// <summary>The quick-action drawer tour. Numbered below <see cref="Flow4InProgress"/> so that
        /// players already saved at 5 keep resuming straight at the Outer Garden step they were on.</summary>
        Flow3InProgress = 4,
        Flow4InProgress = 5,
        Completed = 6
    }

    private enum Flow1SubStep { None, AwaitingMovement, AwaitingShopOpen, AwaitingItemSelect, AwaitingDownload, AwaitingRotationDemo, ShowingZoneIntro, AwaitingPlace, ShowingZoneAesthetics, ShowingXPInfo }
    private enum Flow2SubStep { None, AwaitingPhoto, AwaitingPreviewClose }
    private enum Flow3SubStep { None, AwaitingDrawerOpen, ShowingInspectorMode, ShowingReturnToBase, ShowingMoveToArea, ShowingTreasureBox }

    private const string StageKey = "GameOnboarding_Stage";
    private const string LegacyTutorialKey = "TutorialCompleted_ShopPlacement";
    private const string LegacyGardenSaveKey = "PlacedItemsData";
    private const string OuterGardenSceneName = "Outer Garden";

    [Header("Tutorial UI (reused TutorialCanvas hierarchy)")]
    public CanvasGroup dimOverlay;
    public RectTransform instructionPanel;
    public TMP_Text instructionText;
    public Button primaryActionButton;
    [Tooltip("Lets the player skip the remainder of the current onboarding section (jumps ahead to the next flow, or finishes onboarding if already in the last one). Shown on every tutorial panel since it's a child of instructionPanel.")]
    public Button skipButton;

    [Header("Gated Buttons (no public accessor elsewhere - wired directly)")]
    [Tooltip("The handle that expands/collapses the quick-action row. Revealed when Flow 3 begins; the " +
             "tour waits for the player to pull it open before pointing at anything inside.")]
    public Button drawerToggleButton;
    [Tooltip("The drawer itself, so the tour can skip the 'open it' step when it's already expanded.")]
    public QuickActionDrawerController quickActionDrawer;
    public Button inspectorModeButton;
    [Tooltip("Quick-action tool: walks the player back to where they started, along the garden paths.")]
    public Button returnToBaseButton;
    [Tooltip("Quick-action tool: walks the player to the nearest unlocked area, along the garden paths.")]
    public Button moveToUnlockedAreaButton;
    public Button outerGardenButton;
    [Tooltip("Hidden until the whole onboarding flow is done, so first-time players can't back out into settings mid-tutorial.")]
    public Button settingsButton;

    [Header("Sorting")]
    public int overlaySortingOrder = 999;

    [Header("Pulse Animation")]
    public float pulseScale = 1.12f;
    public float pulseDuration = 0.5f;

    [Header("Panel Slide Animation")]
    [Tooltip("How far above its resting position the panel starts (appearing) / ends up (disappearing) - far enough to clear the top of the screen.")]
    public float panelSlideOffscreenOffset = 400f;
    public float panelSlideInDuration = 0.4f;
    public float panelSlideOutDuration = 0.3f;

    [Header("Hand Pointer Animation")]
    [Tooltip("Points at whichever UI element the current step is highlighting. Hidden whenever nothing is targeted.")]
    public RectTransform handUi;
    public Vector2 handOffset = new Vector2(0f, 60f);
    public float bounceSpeed = 6f;
    public float bounceAmplitude = 15f;

    [Header("Movement Step")]
    [Tooltip("World-space distance the player must cover with the joystick before the movement step is considered done.")]
    public float movementCompletionDistance = 1.5f;
    [Tooltip("Safety cap so a player who never touches the joystick isn't stuck - advances anyway once reached.")]
    public float movementStepTimeout = 30f;

    [Header("Rotation Demo Step")]
    [Tooltip("Safety cap so a player who never touches the rotation slider isn't stuck - advances anyway once reached.")]
    public float rotationDemoTimeout = 8f;

    private OnboardingStage stage;

    // The sub-step fields report each step the player reaches, which gives the tutorial funnel in
    // analytics: how far players get, and which step they stop at.
    private Flow1SubStep _flow1Sub = Flow1SubStep.None;
    private Flow2SubStep _flow2Sub = Flow2SubStep.None;
    private Flow3SubStep _flow3Sub = Flow3SubStep.None;

    private Flow1SubStep flow1Sub
    {
        get => _flow1Sub;
        set { if (value != _flow1Sub && value != Flow1SubStep.None) GameEvents.TutorialStep("Flow1", value.ToString(), replayMode); _flow1Sub = value; }
    }

    private Flow2SubStep flow2Sub
    {
        get => _flow2Sub;
        set { if (value != _flow2Sub && value != Flow2SubStep.None) GameEvents.TutorialStep("Flow2", value.ToString(), replayMode); _flow2Sub = value; }
    }

    private Flow3SubStep flow3Sub
    {
        get => _flow3Sub;
        set { if (value != _flow3Sub && value != Flow3SubStep.None) GameEvents.TutorialStep("Flow3", value.ToString(), replayMode); _flow3Sub = value; }
    }

    /// <summary>Set by <see cref="SkipCurrentSection"/> so the stage change it causes reports a skip.</summary>
    private bool _skippingSection;

    /// <summary>Set while an on-demand replay of the shop -> buy -> place walkthrough is running (see
    /// <see cref="ReplayShopTutorial"/>). The replay reuses every Flow 1 step verbatim but never touches
    /// <see cref="stage"/>, so a player who has already finished onboarding stays finished.</summary>
    private bool replayMode;

    /// <summary>Flow 1's steps run both during first-run onboarding and during a replay, so every step
    /// guard asks this rather than comparing <see cref="stage"/> directly.</summary>
    private bool Flow1Active => replayMode || stage == OnboardingStage.Flow1InProgress;

    private IdyllicFantasyNature.PlayerMovement playerMovementRef;

    private RectTransform highlightTarget;
    private Canvas highlightCanvas;
    private GraphicRaycaster highlightRaycaster;
    private bool addedHighlightCanvas;
    private bool addedHighlightRaycaster;

    // Joystick gets its own permanent highlight (rather than HighlightUIElement's single slot) since
    // its background is normally invisible until touched - ported from TutorialManager.
    private Canvas joystickHighlightCanvas;
    private GraphicRaycaster joystickHighlightRaycaster;
    private bool joystickAddedCanvas;
    private bool joystickAddedRaycaster;

    private Tween pulseTween;
    private RectTransform pulseTarget;

    private Coroutine handPointerCoroutine;

    private Tween panelSlideTween;

    // Motion state (UI motion plan, Phase 4).
    private Vector3 pulseRestScale = Vector3.one;
    private Tween dimTween;
    private float dimRestAlpha = -1f;
    private Sequence instructionTextTween;
    private Vector3 handRestScale = Vector3.zero;
    private bool buttonsApplied;
    private int revealIndex;
    private readonly Dictionary<Transform, (float at, Vector3 rest)> revealed = new Dictionary<Transform, (float at, Vector3 rest)>();
    private Vector2 instructionPanelShownPos;
    private bool instructionPanelShownPosCaptured;

    /// <summary>The last state actually requested, updated immediately (not deferred to the hide tween's
    /// completion) - see <see cref="SetInstructionPanelVisible"/>.</summary>
    private bool panelTargetShown;

    private bool photoTapListenerAdded;
    private bool outerGardenTapListenerAdded;

    /// <summary>True only while the "Welcome to the Outer Garden" panel is actually on screen *in* the
    /// Outer Garden. The tutorial canvas is DontDestroyOnLoad, so without this the panel rode the scene
    /// swap back into Jannah Garden and sat there as a stale Outer Garden message - see
    /// <see cref="HandleSceneLoaded"/>.</summary>
    private bool showingOuterGardenIntro;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            DeactivateStaleTutorialUi();
            Destroy(gameObject);
            return;
        }
        Instance = this;

        // Only TutorialCanvas (this object's direct parent) should survive the scene swap.
        // transform.root would resolve to "All Canvas", the shared organizational parent of every
        // HUD canvas in the scene - DontDestroyOnLoad-ing that dragged the whole Jannah Garden HUD
        // (currency, timer, action buttons, etc.) into Outer Garden along with the tutorial overlay.
        // DontDestroyOnLoad also requires a root object, so detach TutorialCanvas first.
        Transform tutorialCanvas = transform.parent != null ? transform.parent : transform;
        tutorialCanvas.SetParent(null, true);
        DontDestroyOnLoad(tutorialCanvas.gameObject);
    }

    private void Start()
    {
        if (dimOverlay != null) dimOverlay.gameObject.SetActive(false);
        SetInstructionPanelVisible(false);
        EnsureHandUiSetup();
        StopHandPointerAnimation();

        if (skipButton != null)
        {
            skipButton.onClick.RemoveAllListeners();
            skipButton.onClick.AddListener(SkipCurrentSection);
        }

        RunMigrationCheckIfNeeded();

        stage = (OnboardingStage)PlayerPrefs.GetInt(StageKey, (int)OnboardingStage.NotStarted);

        SubscribeEvents();
        ApplyButtonVisibilityForStage();
        ResumeFromStage();
        // Notify even when the flag itself didn't move: RunMigrationCheckIfNeeded may have just
        // grandfathered an existing player to Completed, and buttons that gate on that (whose own
        // Awake ran before it) have no other cue to re-check.
        RefreshTutorialActive(forceNotify: true);
    }

    private void OnDestroy()
    {
        if (Instance == this)
        {
            Instance = null;
            replayMode = false;
            SetTutorialActive(false);
        }
        UnsubscribeEvents();
        RestoreHighlightSorting();
        RestoreJoystickHighlight();
        StopPulse();
        StopHandPointerAnimation();
        panelSlideTween?.Kill();
    }

    /// <summary>Every scene ships its own authored-active copy of the TutorialCanvas hierarchy, since the
    /// singleton only survives scene loads by detaching and DontDestroyOnLoad-ing the *first* one. Each
    /// later scene's own GameOnboardingManager reaches here, sees the surviving Instance, and destroys only
    /// its own GameObject (not the whole hierarchy) - leaving that scene's own dimOverlay/instructionPanel
    /// sitting active with nothing left to ever hide them. Nothing ever drives this duplicate's copies -
    /// mid-tutorial included, since every step runs against the surviving instance's own panel - so hide
    /// them unconditionally (the references are still valid here, Destroy hasn't run yet). This runs in
    /// Awake, ahead of any Start/Update/render for the newly loaded scene.</summary>
    private void DeactivateStaleTutorialUi()
    {
        if (dimOverlay != null) dimOverlay.gameObject.SetActive(false);
        if (instructionPanel != null) instructionPanel.gameObject.SetActive(false);
    }

    // ═══════════════════════════════════════════════════════════════════════
    //  Migration / persistence
    // ═══════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Existing players (already carrying the old tutorial's completion flag, or already holding a
    /// placed garden) must never suddenly lose 5 HUD buttons - grandfather them straight to Completed.
    /// </summary>
    private void RunMigrationCheckIfNeeded()
    {
        if (PlayerPrefs.HasKey(StageKey)) return;

        bool legacyDone = PlayerPrefs.GetInt(LegacyTutorialKey, 0) == 1;
        bool hasExistingGarden = SaveSystem.Exists(LegacyGardenSaveKey);

        if (legacyDone || hasExistingGarden)
        {
            PlayerPrefs.SetInt(StageKey, (int)OnboardingStage.Completed);
            PlayerPrefs.Save();
        }
    }

#if UNITY_EDITOR
    /// <summary>Editor-only test helper - see the "Tools/Reset Onboarding Tutorial" menu item. Sets the
    /// stage directly (rather than deleting the key) so <see cref="RunMigrationCheckIfNeeded"/> doesn't
    /// immediately re-grandfather it back to Completed on next Play because a garden save already exists.</summary>
    public static void ResetForTesting()
    {
        PlayerPrefs.SetInt(StageKey, (int)OnboardingStage.NotStarted);
        PlayerPrefs.Save();
    }
#endif

    private void SetStage(OnboardingStage newStage)
    {
        ReportStageChange(stage, newStage);
        stage = newStage;
        PlayerPrefs.SetInt(StageKey, (int)stage);
        PlayerPrefs.Save();
        ApplyButtonVisibilityForStage();
        RefreshTutorialActive();
    }

    private void ReportStageChange(OnboardingStage from, OnboardingStage to)
    {
        if (from == to) return;

        string fromFlow = AnalyticsFlowName(from);
        string toFlow = AnalyticsFlowName(to);

        if (fromFlow != null) GameEvents.TutorialFlowCompleted(fromFlow, _skippingSection);
        if (toFlow != null) GameEvents.TutorialFlowStarted(toFlow);
        if (to == OnboardingStage.Completed) GameEvents.Design(new[] { "Tutorial", "Finished" });
    }

    private static string AnalyticsFlowName(OnboardingStage s)
    {
        switch (s)
        {
            case OnboardingStage.Flow1InProgress: return "Flow1_ShopAndPlace";
            case OnboardingStage.Flow2InProgress: return "Flow2_Photo";
            case OnboardingStage.Flow3InProgress: return "Flow3_QuickActions";
            case OnboardingStage.Flow4InProgress: return "Flow4_OuterGarden";
            default: return null;
        }
    }

    private void RefreshTutorialActive(bool forceNotify = false)
    {
        SetTutorialActive(replayMode || stage < OnboardingStage.Completed, forceNotify);
    }

    private static void SetTutorialActive(bool active, bool forceNotify = false)
    {
        bool changed = IsTutorialActive != active;
        IsTutorialActive = active;
        if (changed || forceNotify) OnTutorialActiveChanged?.Invoke();
    }

    /// <summary>A button becomes permanently visible once its own step has begun - derived purely from
    /// the coarse stage, so this alone reproduces the "hidden until earned" state on every resume.</summary>
    private void ApplyButtonVisibilityForStage()
    {
        revealIndex = 0;

        RevealButton(InGameShopManager.Instance != null ? InGameShopManager.Instance.openCloseButton : null,
            stage >= OnboardingStage.Flow1InProgress);

        RevealButton(PhotoModeManager.Instance != null ? PhotoModeManager.Instance.photoButton : null,
            stage >= OnboardingStage.Flow2InProgress);

        // The whole quick-action drawer - its handle and the three tools behind it - arrives together
        // with the Treasure Box button when Flow 3's tour starts, so the drawer is never opened onto an
        // empty row.
        bool flow2Done = stage >= OnboardingStage.Flow3InProgress;
        RevealButton(drawerToggleButton, flow2Done);
        RevealButton(inspectorModeButton, flow2Done);
        RevealButton(returnToBaseButton, flow2Done);
        RevealButton(moveToUnlockedAreaButton, flow2Done);
        RevealButton(GetTreasureBoxShowButton(), flow2Done);

        RevealButton(outerGardenButton, stage >= OnboardingStage.Flow4InProgress);

        RevealButton(settingsButton, stage >= OnboardingStage.Completed);

        // The first pass restores the saved state on load; only buttons earned after that get the reveal.
        buttonsApplied = true;
    }

    /// <summary>
    /// Shows or hides a stage-gated button. A button handed to the player mid-session arrives with the
    /// shared reveal (grow past full size, settle, ring ripple), staggered when several arrive at once.
    /// </summary>
    private void RevealButton(Component button, bool show)
    {
        if (button == null) return;
        GameObject go = button.gameObject;
        bool reveal = show && !go.activeSelf && buttonsApplied && Application.isPlaying;
        go.SetActive(show);
        if (!reveal) return;

        Transform t = go.transform;
        Vector3 rest = t.localScale == Vector3.zero ? Vector3.one : t.localScale;
        UIMotion.Reveal(t, revealIndex++ * 0.08f, rest);
        revealed[t] = (Time.unscaledTime, rest);
    }

    private void ResumeFromStage()
    {
        switch (stage)
        {
            case OnboardingStage.NotStarted:
                ShowIntroPanel();
                break;
            case OnboardingStage.Flow1InProgress:
                BeginShopOpenStep();
                break;
            case OnboardingStage.Flow2InProgress:
                BeginPhotoModeStep();
                break;
            case OnboardingStage.Flow3InProgress:
                BeginQuickActionsStep();
                break;
            case OnboardingStage.Flow4InProgress:
                BeginOuterGardenStep();
                break;
            default:
                break; // Completed - free play
        }
    }

    // ═══════════════════════════════════════════════════════════════════════
    //  Events
    // ═══════════════════════════════════════════════════════════════════════

    private void SubscribeEvents()
    {
        InGameShopManager.OnShopOpened += HandleShopOpened;
        InGameShopManager.OnShopClosed += HandleShopClosed;
        InGameShopManager.OnShopItemUsed += HandleShopItemUsed;
        ItemPlacementManager.OnItemPlaced += HandleItemPlaced;
        PhotoModeManager.OnPreviewClosed += HandlePhotoPreviewClosed;
        QuickActionDrawerController.OnDrawerToggled += HandleDrawerToggled;
        SceneManager.sceneLoaded += HandleSceneLoaded;
    }

    private void UnsubscribeEvents()
    {
        InGameShopManager.OnShopOpened -= HandleShopOpened;
        InGameShopManager.OnShopClosed -= HandleShopClosed;
        InGameShopManager.OnShopItemUsed -= HandleShopItemUsed;
        ItemPlacementManager.OnItemPlaced -= HandleItemPlaced;
        PhotoModeManager.OnPreviewClosed -= HandlePhotoPreviewClosed;
        QuickActionDrawerController.OnDrawerToggled -= HandleDrawerToggled;
        SceneManager.sceneLoaded -= HandleSceneLoaded;

        if (photoTapListenerAdded)
        {
            Button photo = PhotoModeManager.Instance != null ? PhotoModeManager.Instance.photoButton : null;
            if (photo != null) photo.onClick.RemoveListener(HandlePhotoButtonTapped);
        }
        if (outerGardenTapListenerAdded && outerGardenButton != null)
        {
            outerGardenButton.onClick.RemoveListener(HandleOuterGardenButtonTapped);
        }
    }

    private static Button GetTreasureBoxShowButton()
    {
        return TreasureBoxManager.Instance != null && TreasureBoxManager.Instance.treasureBoxStatusUi != null
            ? TreasureBoxManager.Instance.treasureBoxStatusUi.showBoxButton
            : null;
    }

    // ═══════════════════════════════════════════════════════════════════════
    //  Flow 1 - Core loop
    // ═══════════════════════════════════════════════════════════════════════

    private void ShowIntroPanel()
    {
        ShowDimAndPanel(true);
        LocalizationManager loc = LocalizationManager.Instance;
        SetInstructionText($"<color=#FFD35C><size=120%>{loc.Get("onboarding.welcome_title")}</size></color>\n\n"
            + loc.Get("onboarding.welcome_body"));
        ConfigurePrimaryButton(loc.Get("onboarding.start_button"), () =>
        {
            SetStage(OnboardingStage.Flow1InProgress);
            BeginMovementStep();
        });
    }

    private void BeginMovementStep()
    {
        flow1Sub = Flow1SubStep.AwaitingMovement;
        HidePrimaryButton();
        // Non-blocking: the player needs the joystick underneath to actually be usable.
        ShowDimAndPanel(true, blockRaycasts: false);
        SetInstructionText(LocalizationManager.Instance.Get("tutorial.step_basic_movement"));

        Joystick joystick = FindFirstObjectByType<Joystick>();
        if (joystick == null)
        {
            Debug.LogWarning("[GameOnboardingManager] Joystick not found; skipping movement step.");
            CompleteMovementStep();
            return;
        }

        RectTransform joystickRect = joystick.GetComponent<RectTransform>();
        HighlightJoystickPermanently(joystickRect);

        RectTransform pointerTarget = joystick.Handle != null ? joystick.Handle : joystickRect;
        StartHandPointerAnimation(pointerTarget);

        if (playerMovementRef == null)
        {
            playerMovementRef = FindFirstObjectByType<IdyllicFantasyNature.PlayerMovement>();
        }

        StartCoroutine(WaitForMovementRoutine(playerMovementRef != null ? playerMovementRef.transform : null));
    }

    private IEnumerator WaitForMovementRoutine(Transform playerTransform)
    {
        Vector3 startPos = playerTransform != null ? playerTransform.position : Vector3.zero;
        float elapsed = 0f;

        while (flow1Sub == Flow1SubStep.AwaitingMovement && elapsed < movementStepTimeout)
        {
            if (playerTransform != null
                && Vector3.Distance(playerTransform.position, startPos) >= movementCompletionDistance)
            {
                break;
            }
            elapsed += Time.deltaTime;
            yield return null;
        }

        if (flow1Sub != Flow1SubStep.AwaitingMovement) yield break; // superseded (e.g. skipped)

        CompleteMovementStep();
    }

    private void CompleteMovementStep()
    {
        if (stage != OnboardingStage.Flow1InProgress) return;

        RestoreJoystickHighlight();
        StopHandPointerAnimation();
        flow1Sub = Flow1SubStep.None;

        BeginShopOpenStep();
    }

    private void BeginShopOpenStep()
    {
        flow1Sub = Flow1SubStep.AwaitingShopOpen;
        HidePrimaryButton();
        ShowDimAndPanel(true);
        SetInstructionText(LocalizationManager.Instance.Get("onboarding.step_open_shop"));

        Button shopButton = InGameShopManager.Instance != null ? InGameShopManager.Instance.openCloseButton : null;
        SetActive(shopButton, true);
        if (shopButton != null)
        {
            RectTransform rect = shopButton.GetComponent<RectTransform>();
            HighlightUIElement(rect);
            PulseButton(rect);
            StartHandPointerAnimation(rect);
        }
    }

    private void HandleShopOpened()
    {
        if (!Flow1Active || flow1Sub != Flow1SubStep.AwaitingShopOpen) return;

        StopPulse();
        RestoreHighlightSorting();
        StopHandPointerAnimation();
        HideDimOverlayOnly();
        SetInstructionText(LocalizationManager.Instance.Get("onboarding.step_select_item"));
        StartCoroutine(SelectFirstShopItemRoutine());
    }

    private void HandleShopClosed()
    {
        if (!Flow1Active || flow1Sub != Flow1SubStep.AwaitingItemSelect) return;

        StopPulse();
        RestoreHighlightSorting();
        StopHandPointerAnimation();
        UnblockAllShopCards();
        BeginShopOpenStep();
    }

    private IEnumerator SelectFirstShopItemRoutine()
    {
        flow1Sub = Flow1SubStep.AwaitingItemSelect;

        List<ShopItemUI> spawned = null;
        float elapsed = 0f;
        while ((spawned == null || spawned.Count == 0) && elapsed < 5f)
        {
            if (InGameShopManager.Instance != null) spawned = InGameShopManager.Instance.GetSpawnedShopItemUIs();
            elapsed += Time.deltaTime;
            yield return null;
        }

        if (flow1Sub != Flow1SubStep.AwaitingItemSelect) yield break; // shop closed again before items were ready

        if (spawned == null || spawned.Count == 0)
        {
            Debug.LogWarning("[GameOnboardingManager] No shop items spawned; skipping item-selection lock.");
            yield break;
        }

        ShopItemUI chosen = spawned.FirstOrDefault(u => u != null && u.ItemData != null
            && u.ItemData.itemCategory == ShopItemCategory.PlantsAndGardens);
        if (chosen == null) chosen = spawned.FirstOrDefault(u => u != null);
        if (chosen == null) yield break;

        // First-time players are funnelled onto one card so the walkthrough can't go off-script. A replay
        // is for players who already own the loop, so it only points at a card and lets them buy any item.
        if (!replayMode)
        {
            foreach (var ui in spawned)
            {
                if (ui != null) ui.SetInteractionBlocked(ui != chosen);
            }
        }

        if (chosen.purchaseButton != null)
        {
            RectTransform rect = chosen.purchaseButton.GetComponent<RectTransform>();
            HighlightUIElement(rect);
            PulseButton(rect);
            StartHandPointerAnimation(rect);
        }
    }

    private void HandleShopItemUsed(ShopItemData data)
    {
        if (!Flow1Active || flow1Sub != Flow1SubStep.AwaitingItemSelect) return;

        StopPulse();
        RestoreHighlightSorting();
        StopHandPointerAnimation();
        UnblockAllShopCards();

        flow1Sub = Flow1SubStep.AwaitingDownload;
        SetInstructionText(LocalizationManager.Instance.Get("onboarding.step_downloading"));
        StartCoroutine(WaitForPlaceButtonReady());
    }

    private void UnblockAllShopCards()
    {
        if (InGameShopManager.Instance == null) return;
        foreach (var ui in InGameShopManager.Instance.GetSpawnedShopItemUIs())
        {
            if (ui != null) ui.SetInteractionBlocked(false);
        }
    }

    private IEnumerator WaitForPlaceButtonReady()
    {
        Button place = null;
        float elapsed = 0f;
        while (elapsed < 15f)
        {
            place = ItemPlacementManager.Instance != null ? ItemPlacementManager.Instance.placeButton : null;
            if (place != null && place.gameObject.activeInHierarchy) break;
            elapsed += Time.deltaTime;
            yield return null;
        }

        if (flow1Sub != Flow1SubStep.AwaitingDownload) yield break; // superseded

        if (place == null || !place.gameObject.activeInHierarchy)
        {
            Debug.LogWarning("[GameOnboardingManager] Place button never became ready; skipping placement highlight.");
            // Nothing left to guide towards (e.g. the player bought a coin pack, which has nothing to
            // place) - a replay would otherwise sit on the "downloading" panel forever.
            if (replayMode) EndReplay();
            yield break;
        }

        BeginRotationDemoStep(place);
    }

    /// <summary>Shown once between the item finishing download and the placement-highlight step, while the
    /// rotation slider (activated alongside the Place button by <see cref="ItemPlacementManager.FinishPreparingPlacement"/>)
    /// is already on screen. Pulses the slider's handle and explains it rotates the item, then falls through
    /// to <see cref="BeginPlaceHighlightStep"/> once the player actually drags it (or after a timeout).</summary>
    private void BeginRotationDemoStep(Button place)
    {
        Slider slider = ItemPlacementManager.Instance != null ? ItemPlacementManager.Instance.rotationSlider : null;
        if (slider == null)
        {
            BeginPlaceHighlightStep(place);
            return;
        }

        flow1Sub = Flow1SubStep.AwaitingRotationDemo;
        ShowDimAndPanel(true, blockRaycasts: false);
        SetInstructionText(LocalizationManager.Instance.Get("onboarding.step_rotate_item"));

        RectTransform handleRect = slider.handleRect;
        if (handleRect != null)
        {
            HighlightUIElement(handleRect);
            PulseButton(handleRect);
        }

        StartCoroutine(WaitForRotationDemoRoutine(place, slider, slider.value));
    }

    private IEnumerator WaitForRotationDemoRoutine(Button place, Slider slider, float startValue)
    {
        float elapsed = 0f;
        while (flow1Sub == Flow1SubStep.AwaitingRotationDemo && elapsed < rotationDemoTimeout)
        {
            if (slider == null || Mathf.Abs(slider.value - startValue) > 0.01f) break;
            elapsed += Time.deltaTime;
            yield return null;
        }

        if (flow1Sub != Flow1SubStep.AwaitingRotationDemo) yield break; // superseded (e.g. skipped)

        StopPulse();
        RestoreHighlightSorting();
        BeginZoneIntroStep(place);
    }

    /// <summary>
    /// Explains the garden's division, at the one moment the picture of it is already on screen.
    ///
    /// <para>Placed here on purpose: the placement is open, so the green over the player's own ground
    /// and the grey over everything they have not earned are both drawn and both fading at full
    /// strength. Explaining the rule while the player can see it costs one panel; explaining it in the
    /// welcome screen, before any of it is visible, costs a paragraph and teaches nothing.</para>
    ///
    /// <para>Non-blocking, so the player can swing the camera around and look at the two colours while
    /// they read — which is most of the point.</para>
    /// </summary>
    private void BeginZoneIntroStep(Button place)
    {
        flow1Sub = Flow1SubStep.ShowingZoneIntro;
        StopHandPointerAnimation();
        ShowDimAndPanel(true, blockRaycasts: false);

        // The one step whose subject is the ground itself, so the dim comes straight back off: a grey
        // sheet over the garden is the last thing to put between the player and two colours they are
        // being asked to tell apart. The panel stays; only the veil goes.
        HideDimOverlayOnly();

        LocalizationManager loc = LocalizationManager.Instance;
        SetInstructionText(loc.Get("onboarding.step_zone_intro", CurrentAreaName()));
        ConfigurePrimaryButton(loc.Get("onboarding.got_it_button"), () =>
        {
            if (flow1Sub != Flow1SubStep.ShowingZoneIntro) return;

            HidePrimaryButton();
            BeginPlaceHighlightStep(place);
        });
    }

    /// <summary>
    /// The name of the area the player is standing in, for the zone steps' copy.
    ///
    /// <para>Falls back to the generic phrase rather than to a blank or a raw key: a first-run garden
    /// with no baked area map must still produce a sentence, and "this part of your garden" is true in
    /// every garden whether or not it has been divided.</para>
    /// </summary>
    private string CurrentAreaName()
    {
        GardenAreaManager areas = GardenAreaManager.Instance;
        IdyllicFantasyNature.PlayerMovement player = playerMovementRef != null
            ? playerMovementRef
            : FindFirstObjectByType<IdyllicFantasyNature.PlayerMovement>();

        if (areas != null && areas.IsReady && areas.map != null && player != null)
        {
            GardenAreaDefinition area = areas.AreaAt(player.transform.position);
            if (area != null) return areas.map.DisplayName(area);
        }

        return LocalizationManager.Instance.Get("zone.this_area_fallback");
    }

    private void BeginPlaceHighlightStep(Button place)
    {
        if (place == null || !place.gameObject.activeInHierarchy)
        {
            Debug.LogWarning("[GameOnboardingManager] Place button no longer ready; skipping placement highlight.");
            return;
        }

        flow1Sub = Flow1SubStep.AwaitingPlace;
        ShowDimAndPanel(true, blockRaycasts: false);
        SetInstructionText(LocalizationManager.Instance.Get("onboarding.step_place_item"));

        RectTransform rect = place.GetComponent<RectTransform>();
        HighlightUIElement(rect);
        PulseButton(rect);
        StartHandPointerAnimation(rect);

        StartCoroutine(WatchForLockedGroundRoutine());
    }

    /// <summary>
    /// Swaps the placement prompt for a correction while the player is aiming at ground that is not
    /// theirs, and swaps it back when they aim away again.
    ///
    /// <para>A player who has just been told about the two colours will test them — that is what being
    /// told a rule does. Meeting that test with the reason, rather than with a red outline and silence,
    /// is what turns the rule into something understood rather than something bumped into. Nothing is
    /// blocked and nothing fails: the step still ends when they place the item, wherever they place
    /// it.</para>
    ///
    /// <para>Held for a moment before speaking, because the ghost crosses a road on the way to almost
    /// anywhere and a prompt that flickered on every pass would read as a fault.</para>
    /// </summary>
    private IEnumerator WatchForLockedGroundRoutine()
    {
        const float SpeakAfterSeconds = 0.4f;

        bool warning = false;
        float lockedFor = 0f;

        while (flow1Sub == Flow1SubStep.AwaitingPlace)
        {
            ItemPlacementManager placement = ItemPlacementManager.Instance;
            bool onLocked = placement != null
                            && (placement.CurrentValidity & PlacementValidity.AreaLocked) != 0;

            lockedFor = onLocked ? lockedFor + Time.deltaTime : 0f;

            if (onLocked && !warning && lockedFor >= SpeakAfterSeconds)
            {
                warning = true;
                SetInstructionText(LocalizationManager.Instance.Get("onboarding.step_zone_locked_hint"));
            }
            else if (!onLocked && warning)
            {
                warning = false;
                SetInstructionText(LocalizationManager.Instance.Get("onboarding.step_place_item"));
            }

            yield return null;
        }
    }

    private void HandleItemPlaced(PlaceableItem placedItem)
    {
        if (placedItem == null || placedItem.sourceKind != PlacedItemSource.ShopItem) return;
        if (ItemPlacementManager.Instance != null && ItemPlacementManager.Instance.IsRelocating) return;
        if (!Flow1Active || flow1Sub != Flow1SubStep.AwaitingPlace) return;

        StopPulse();
        RestoreHighlightSorting();
        StopHandPointerAnimation();

        BeginZoneAestheticsStep();
    }

    /// <summary>
    /// The lesson the whole division of the garden exists for: a zone is a composition, not a shelf.
    ///
    /// <para>Said after the first item is down rather than before, because it is only once there is
    /// something standing in the garden that "where does the next one go" is a question the player is
    /// actually holding. Before the first placement it would be advice about nothing.</para>
    ///
    /// <para>Points at the zone banner while it talks, so the meter the advice refers to is the thing
    /// on screen — and asks the banner to name the area first, since the player has just been looking
    /// at the ground rather than at the top of the screen.</para>
    /// </summary>
    private void BeginZoneAestheticsStep()
    {
        flow1Sub = Flow1SubStep.ShowingZoneAesthetics;

        GardenAreaBanner banner = FindFirstObjectByType<GardenAreaBanner>();

        if (banner != null)
        {
            GardenAreaManager areas = GardenAreaManager.Instance;
            IdyllicFantasyNature.PlayerMovement player = playerMovementRef;

            if (areas != null && areas.IsReady && player != null)
            {
                banner.Announce(areas.AreaAt(player.transform.position));
            }
        }

        ShowDimAndPanel(true, blockRaycasts: false);
        SetInstructionText(LocalizationManager.Instance.Get("onboarding.step_zone_aesthetics", CurrentAreaName()));

        if (banner != null && banner.group != null)
        {
            RectTransform rect = banner.group.GetComponent<RectTransform>();
            if (rect != null) HighlightUIElement(rect);
        }

        ConfigurePrimaryButton(LocalizationManager.Instance.Get("onboarding.got_it_button"),
            HandleZoneAestheticsContinue);
    }

    private void HandleZoneAestheticsContinue()
    {
        if (!Flow1Active || flow1Sub != Flow1SubStep.ShowingZoneAesthetics) return;

        RestoreHighlightSorting();
        flow1Sub = Flow1SubStep.ShowingXPInfo;

        Button xpButton = PlayerXPManager.Instance != null ? PlayerXPManager.Instance.xpGainChartToggleButton : null;
        ShowDimAndPanel(true);
        SetInstructionText(LocalizationManager.Instance.Get("onboarding.step_xp_info"));
        if (xpButton != null)
        {
            RectTransform rect = xpButton.GetComponent<RectTransform>();
            HighlightUIElement(rect);
            PulseButton(rect);
        }

        ConfigurePrimaryButton(LocalizationManager.Instance.Get("onboarding.got_it_button"), HandleXPInfoContinue);
    }

    private void HandleXPInfoContinue()
    {
        if (!Flow1Active || flow1Sub != Flow1SubStep.ShowingXPInfo) return;

        StopPulse();
        RestoreHighlightSorting();
        flow1Sub = Flow1SubStep.None;
        SetInstructionPanelVisible(false);

        if (replayMode)
        {
            EndReplay();
            return;
        }

        SetStage(OnboardingStage.Flow2InProgress);
        BeginPhotoModeStep();
    }

    // ═══════════════════════════════════════════════════════════════════════
    //  On-demand replay of Flow 1 (shop -> buy -> rotate -> place)
    // ═══════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Replays the shop / buying / placing walkthrough on demand - the info button in the Jannah Garden
    /// HUD (<see cref="TutorialReplayButton"/>) calls this. It re-runs Flow 1's steps from the "open the
    /// shop" prompt through to the XP explainer, but leaves the persisted stage untouched, so a player who
    /// has already finished onboarding is still finished afterwards and keeps every HUD button.
    ///
    /// Ignored while onboarding itself is still running - the first-run flow is already doing this, and
    /// restarting mid-flow would strand it in the wrong sub-step.
    /// </summary>
    public void ReplayShopTutorial()
    {
        if (replayMode || stage < OnboardingStage.Completed) return;

        replayMode = true;
        flow1Sub = Flow1SubStep.None;
        flow2Sub = Flow2SubStep.None;
        GameEvents.TutorialReplayStarted();
        RefreshTutorialActive();

        BeginShopOpenStep();
    }

    /// <summary>Tears the replay down and hands the HUD back to the player, whether it ran to completion
    /// (the XP explainer's "Got it") or was cut short by the skip button.</summary>
    private void EndReplay()
    {
        if (!replayMode) return;

        replayMode = false;
        flow1Sub = Flow1SubStep.None;

        StopPulse();
        RestoreHighlightSorting();
        RestoreJoystickHighlight();
        StopHandPointerAnimation();
        UnblockAllShopCards();
        HidePrimaryButton();
        ShowDimAndPanel(false);

        RefreshTutorialActive();
    }

    // ═══════════════════════════════════════════════════════════════════════
    //  Flow 2 - Photo Mode
    // ═══════════════════════════════════════════════════════════════════════

    private void BeginPhotoModeStep()
    {
        flow2Sub = Flow2SubStep.AwaitingPhoto;
        HidePrimaryButton();
        ShowDimAndPanel(true, blockRaycasts: false);
        SetInstructionText(LocalizationManager.Instance.Get("onboarding.step_take_photo"));

        Button photoButton = PhotoModeManager.Instance != null ? PhotoModeManager.Instance.photoButton : null;
        SetActive(photoButton, true);
        if (photoButton != null)
        {
            RectTransform rect = photoButton.GetComponent<RectTransform>();
            HighlightUIElement(rect);
            PulseButton(rect);
            StartHandPointerAnimation(rect);
            if (!photoTapListenerAdded)
            {
                photoButton.onClick.AddListener(HandlePhotoButtonTapped);
                photoTapListenerAdded = true;
            }
        }
    }

    private void HandlePhotoButtonTapped()
    {
        if (stage != OnboardingStage.Flow2InProgress || flow2Sub != Flow2SubStep.AwaitingPhoto) return;

        StopPulse();
        RestoreHighlightSorting();
        StopHandPointerAnimation();
        flow2Sub = Flow2SubStep.AwaitingPreviewClose;
        SetInstructionText(LocalizationManager.Instance.Get("onboarding.step_share_photo"));
        HideDimOverlayOnly();
    }

    private void HandlePhotoPreviewClosed()
    {
        if (stage != OnboardingStage.Flow2InProgress || flow2Sub != Flow2SubStep.AwaitingPreviewClose) return;

        CompleteFlow2();
    }

    private void CompleteFlow2()
    {
        flow2Sub = Flow2SubStep.None;
        SetInstructionPanelVisible(false);

        SetStage(OnboardingStage.Flow3InProgress);
        BeginQuickActionsStep();
    }

    // ═══════════════════════════════════════════════════════════════════════
    //  Flow 3 - Quick-action garden tools
    // ═══════════════════════════════════════════════════════════════════════

    /// <summary>Opens the tool tour. Reveals the drawer handle (and, behind it, the three quick-action
    /// buttons plus the Treasure Box button) and waits for the player to actually pull the drawer open -
    /// every step that follows points at a button living inside it, and the drawer's CanvasGroup is at
    /// alpha 0 while closed, so highlighting one before then would point at nothing.</summary>
    private void BeginQuickActionsStep()
    {
        StopPulse();
        RestoreHighlightSorting();
        StopHandPointerAnimation();

        flow3Sub = Flow3SubStep.AwaitingDrawerOpen;
        HidePrimaryButton();
        // Non-blocking: the drawer handle underneath has to stay tappable.
        ShowDimAndPanel(true, blockRaycasts: false);
        SetInstructionText(LocalizationManager.Instance.Get("onboarding.step_quick_actions"));

        SetActive(drawerToggleButton, true);

        // The drawer can be authored to start open - nothing left to wait for.
        if (quickActionDrawer != null && quickActionDrawer.IsOpen)
        {
            BeginInspectorModeStep();
            return;
        }

        if (drawerToggleButton != null)
        {
            RectTransform rect = drawerToggleButton.GetComponent<RectTransform>();
            HighlightUIElement(rect);
            PulseButton(rect);
            StartHandPointerAnimation(rect);
        }
    }

    private void HandleDrawerToggled(bool open)
    {
        if (stage != OnboardingStage.Flow3InProgress || flow3Sub == Flow3SubStep.None) return;

        if (open)
        {
            if (flow3Sub == Flow3SubStep.AwaitingDrawerOpen) BeginInspectorModeStep();
            return;
        }

        // Collapsed again part-way through the tour: whatever the current step was pointing at just
        // faded out with the drawer (the row's CanvasGroup drops to alpha 0), so back up to the "pull
        // it open" prompt rather than leave the player reading about a button they can't see. The
        // Treasure Box step is exempt - its button sits outside the drawer and is still on screen.
        if (flow3Sub == Flow3SubStep.ShowingInspectorMode
            || flow3Sub == Flow3SubStep.ShowingReturnToBase
            || flow3Sub == Flow3SubStep.ShowingMoveToArea)
        {
            BeginQuickActionsStep();
        }
    }

    /// <summary>Every tool explainer is the same shape - dim the garden, raise one quick-action button out
    /// of the dim, and wait for "Got it" - so they all route through here and differ only in which button
    /// they point at and which line of copy they show.</summary>
    private void ShowToolExplainer(Flow3SubStep step, Button target, string textKey, System.Action onContinue)
    {
        StopPulse();
        RestoreHighlightSorting();
        StopHandPointerAnimation();

        flow3Sub = step;
        ShowDimAndPanel(true);
        SetInstructionText(LocalizationManager.Instance.Get(textKey));

        SetActive(target, true);
        if (target != null)
        {
            RectTransform rect = target.GetComponent<RectTransform>();
            HighlightUIElement(rect);
            PulseButton(rect);
        }

        ConfigurePrimaryButton(LocalizationManager.Instance.Get("onboarding.got_it_button"), () =>
        {
            if (stage != OnboardingStage.Flow3InProgress || flow3Sub != step) return;
            onContinue?.Invoke();
        });
    }

    private void BeginInspectorModeStep()
    {
        ShowToolExplainer(Flow3SubStep.ShowingInspectorMode, inspectorModeButton,
            "onboarding.step_tool_inspector", BeginReturnToBaseStep);
    }

    private void BeginReturnToBaseStep()
    {
        ShowToolExplainer(Flow3SubStep.ShowingReturnToBase, returnToBaseButton,
            "onboarding.step_tool_return_base", BeginMoveToAreaStep);
    }

    private void BeginMoveToAreaStep()
    {
        ShowToolExplainer(Flow3SubStep.ShowingMoveToArea, moveToUnlockedAreaButton,
            "onboarding.step_tool_move_area", BeginTreasureBoxStep);
    }

    private void BeginTreasureBoxStep()
    {
        ShowToolExplainer(Flow3SubStep.ShowingTreasureBox, GetTreasureBoxShowButton(),
            "onboarding.step_tool_treasure_box", CompleteFlow3);
    }

    private void CompleteFlow3()
    {
        StopPulse();
        RestoreHighlightSorting();
        flow3Sub = Flow3SubStep.None;
        SetInstructionPanelVisible(false);

        SetStage(OnboardingStage.Flow4InProgress);
        BeginOuterGardenStep();
    }

    // ═══════════════════════════════════════════════════════════════════════
    //  Flow 4 - Outer Garden
    // ═══════════════════════════════════════════════════════════════════════

    private void BeginOuterGardenStep()
    {
        HidePrimaryButton();
        ShowDimAndPanel(true);
        SetInstructionText(LocalizationManager.Instance.Get("onboarding.step_outer_garden"));

        SetActive(outerGardenButton, true);
        if (outerGardenButton != null)
        {
            RectTransform rect = outerGardenButton.GetComponent<RectTransform>();
            HighlightUIElement(rect);
            PulseButton(rect);
            StartHandPointerAnimation(rect);
            if (!outerGardenTapListenerAdded)
            {
                outerGardenButton.onClick.AddListener(HandleOuterGardenButtonTapped);
                outerGardenTapListenerAdded = true;
            }
        }
    }

    private void HandleOuterGardenButtonTapped()
    {
        if (stage != OnboardingStage.Flow4InProgress) return;

        StopPulse();
        RestoreHighlightSorting();
        StopHandPointerAnimation();
        ShowDimAndPanel(false);

        if (JannahGardenManager.Instance != null) JannahGardenManager.Instance.LoadOuterGarden();
    }

    private void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (scene.name == OuterGardenSceneName)
        {
            if (stage == OnboardingStage.Flow4InProgress) ShowOuterGardenIntro();
            return;
        }

        // Left the Outer Garden (back to Jannah Garden) without tapping Finish. The panel belongs to the
        // DontDestroyOnLoad tutorial canvas, so it survives the swap - tear it down here instead of
        // letting an Outer Garden message greet the player in their own garden. They did reach the Outer
        // Garden, which is all Flow 4 ever asked for, so that counts as finishing onboarding.
        if (showingOuterGardenIntro)
        {
            HandleOuterGardenIntroFinished();
        }
    }

    private void ShowOuterGardenIntro()
    {
        showingOuterGardenIntro = true;
        ShowDimAndPanel(true);
        LocalizationManager loc = LocalizationManager.Instance;
        SetInstructionText($"<color=#FFD35C><size=120%>{loc.Get("onboarding.outer_garden_title")}</size></color>\n\n"
            + loc.Get("onboarding.outer_garden_body"));
        ConfigurePrimaryButton(loc.Get("tutorial.button_finish"), HandleOuterGardenIntroFinished);
    }

    private void HandleOuterGardenIntroFinished()
    {
        showingOuterGardenIntro = false;
        HidePrimaryButton();
        ShowDimAndPanel(false);
        SetStage(OnboardingStage.Completed);
    }

    // ═══════════════════════════════════════════════════════════════════════
    //  UI helpers
    // ═══════════════════════════════════════════════════════════════════════

    /// <param name="blockRaycasts">When false, the dim overlay still shows visually but lets touches/
    /// clicks pass through to the world underneath — needed for the placement step, where the player
    /// must be able to drag-look and use the joystick to find a spot. <see cref="CameraMovement"/> and
    /// the joystick both gate on <c>EventSystem.IsPointerOverGameObject</c>, which a raycast-blocking
    /// full-screen overlay would otherwise always satisfy.</param>
    private void ShowDimAndPanel(bool show, bool blockRaycasts = true)
    {
        if (dimOverlay != null)
        {
            dimOverlay.blocksRaycasts = show && blockRaycasts;
            FadeDim(show);
        }
        SetInstructionPanelVisible(show);
    }

    /// <summary>Fades the dim overlay in or out (deactivating it only once it is clear) instead of
    /// blinking it on and off.</summary>
    private void FadeDim(bool show)
    {
        if (dimRestAlpha < 0f) dimRestAlpha = dimOverlay.alpha > 0.01f ? dimOverlay.alpha : 1f;
        dimTween?.Kill();

        GameObject go = dimOverlay.gameObject;
        if (show)
        {
            if (!go.activeSelf)
            {
                go.SetActive(true);
                dimOverlay.alpha = 0f;
            }
            dimTween = dimOverlay.DOFade(dimRestAlpha, 0.28f).SetEase(Ease.OutQuad).SetUpdate(true).SetLink(go);
            return;
        }

        if (!go.activeSelf) return;
        CanvasGroup dim = dimOverlay;
        dimTween = dim.DOFade(0f, 0.18f).SetEase(Ease.InQuad).SetUpdate(true).SetLink(go)
            .OnComplete(() =>
            {
                if (dim == null) return;
                dim.gameObject.SetActive(false);
                dim.alpha = dimRestAlpha;
            });
    }

    /// <summary>The one place instructionPanel's active state is set, so <see cref="IsInstructionPanelVisible"/>
    /// can never drift out of sync with what's actually on screen. Slides the panel in from above its
    /// authored resting position when showing, and back up off-screen before deactivating when hiding.</summary>
    private void SetInstructionPanelVisible(bool show)
    {
        IsInstructionPanelVisible = show;
        // The panel sits across the bottom of the screen: while it is up, toasts arrive from the
        // top instead of landing behind it.
        BottomScreenUI.Set(this, show);
        if (instructionPanel == null) return;

        CaptureInstructionPanelShownPosIfNeeded();

        // Idempotent: a step that only needs to change the dim overlay (see HideDimOverlayOnly) leaves
        // the panel already at/heading to the requested state, and re-playing the slide would just
        // flicker it out and back in for no reason. Compared against the *requested* state rather than
        // gameObject.activeSelf, since activeSelf only flips once a hide tween finishes - a show request
        // arriving mid-hide would otherwise look like a no-op and let the in-flight hide keep going.
        if (show == panelTargetShown) return;
        panelTargetShown = show;

        panelSlideTween?.Kill();
        Vector2 offscreenPos = instructionPanelShownPos + new Vector2(0f, panelSlideOffscreenOffset);

        if (show)
        {
            instructionPanel.gameObject.SetActive(true);
            instructionPanel.anchoredPosition = offscreenPos;
            panelSlideTween = instructionPanel
                .DOAnchorPos(instructionPanelShownPos, panelSlideInDuration)
                .SetEase(Ease.OutBack)
                .SetUpdate(true);
            return;
        }

        RectTransform panel = instructionPanel;
        panelSlideTween = panel
            .DOAnchorPos(offscreenPos, panelSlideOutDuration)
            .SetEase(Ease.InBack)
            .SetUpdate(true)
            .OnComplete(() =>
            {
                if (panel != null) panel.gameObject.SetActive(false);
            });
    }

    /// <summary>Captures the panel's authored resting position and initial active state the first time
    /// it's touched, so the slide animation always returns to wherever it was actually placed in the
    /// scene and <see cref="panelTargetShown"/> starts from the truth rather than assuming hidden.</summary>
    private void CaptureInstructionPanelShownPosIfNeeded()
    {
        if (instructionPanelShownPosCaptured || instructionPanel == null) return;
        instructionPanelShownPos = instructionPanel.anchoredPosition;
        panelTargetShown = instructionPanel.gameObject.activeSelf;
        instructionPanelShownPosCaptured = true;
    }

    /// <summary>Stops the dim overlay from blocking touches/clicks, leaving the instruction panel (if any)
    /// up. The overlay itself is authored small enough that it no longer needs to be deactivated to make
    /// the rest of the screen interactable, so it stays visible and active while the tutorial panel is.</summary>
    private void HideDimOverlayOnly()
    {
        if (dimOverlay != null)
        {
            dimOverlay.blocksRaycasts = false;
        }
    }

    private void SetInstructionText(string text)
    {
        if (instructionText == null) return;

        instructionTextTween?.Kill();

        // Already reading the panel: the old line fades out and the new one fades in, rather than the
        // words swapping under the player's eyes. A panel that is just sliding in gets the text at once.
        bool crossFade = IsInstructionPanelVisible && instructionPanel != null
            && instructionPanel.gameObject.activeInHierarchy
            && (panelSlideTween == null || !panelSlideTween.IsActive());

        // Faded through a CanvasGroup so the Bengali shaped renderer (a child graphic) fades too.
        CanvasGroup group = instructionText.GetComponent<CanvasGroup>();
        if (!crossFade)
        {
            if (group != null) group.alpha = 1f;
            LocalizedRendering.SetText(instructionText, text);
            return;
        }

        if (group == null) group = instructionText.gameObject.AddComponent<CanvasGroup>();
        TMP_Text label = instructionText;
        instructionTextTween = DOTween.Sequence().SetUpdate(true).SetLink(label.gameObject)
            .Append(group.DOFade(0f, 0.1f).SetEase(Ease.InQuad))
            .AppendCallback(() => LocalizedRendering.SetText(label, text))
            .Append(group.DOFade(1f, 0.18f).SetEase(Ease.OutQuad))
            .OnKill(() => { if (group != null && group.alpha < 1f) LocalizedRendering.SetText(label, text); });
    }

    private void ConfigurePrimaryButton(string label, System.Action onClick)
    {
        if (primaryActionButton == null) return;

        primaryActionButton.gameObject.SetActive(true);
        TMP_Text label_ = primaryActionButton.GetComponentInChildren<TMP_Text>();
        if (label_ != null) LocalizedRendering.SetText(label_, label);

        primaryActionButton.onClick.RemoveAllListeners();
        primaryActionButton.onClick.AddListener(() =>
        {
            // The walkthrough's own forward step, distinct from a plain UI button so the tutorial
            // reads as a guided sequence rather than a stack of dialogs.
            GameSfx.Play(SoundEffect.TutorialAdvance);
            onClick?.Invoke();
        });
    }

    private void HidePrimaryButton()
    {
        if (primaryActionButton != null) primaryActionButton.gameObject.SetActive(false);
    }

    /// <summary>Jumps straight to the next flow (or finishes onboarding if already in the last one),
    /// bypassing whatever gameplay action the current section was waiting on. Mirrors the same
    /// stage transitions used when a section completes normally (see <see cref="HandleXPInfoContinue"/>
    /// and <see cref="CompleteFlow2"/>) so skipped players end up in an identical state to
    /// players who finished the section the intended way.</summary>
    private void SkipCurrentSection()
    {
        // A replay has no "next section" to jump to - skipping it just ends the walkthrough.
        if (replayMode)
        {
            EndReplay();
            return;
        }

        StopPulse();
        RestoreHighlightSorting();
        RestoreJoystickHighlight();
        StopHandPointerAnimation();

        _skippingSection = true;
        try { SkipCurrentSectionInternal(); }
        finally { _skippingSection = false; }
    }

    private void SkipCurrentSectionInternal()
    {
        switch (stage)
        {
            case OnboardingStage.NotStarted:
            case OnboardingStage.Flow1InProgress:
                flow1Sub = Flow1SubStep.None;
                UnblockAllShopCards();
                SetInstructionPanelVisible(false);
                SetStage(OnboardingStage.Flow2InProgress);
                BeginPhotoModeStep();
                break;

            case OnboardingStage.Flow2InProgress:
                flow2Sub = Flow2SubStep.None;
                SetInstructionPanelVisible(false);
                SetStage(OnboardingStage.Flow3InProgress);
                BeginQuickActionsStep();
                break;

            case OnboardingStage.Flow3InProgress:
                flow3Sub = Flow3SubStep.None;
                SetInstructionPanelVisible(false);
                SetStage(OnboardingStage.Flow4InProgress);
                BeginOuterGardenStep();
                break;

            default:
                ShowDimAndPanel(false);
                SetStage(OnboardingStage.Completed);
                break;
        }
    }

    private static void SetActive(Component component, bool active)
    {
        if (component == null) return;
        component.gameObject.SetActive(active);
    }

    // ═══════════════════════════════════════════════════════════════════════
    //  Highlight punch-through (raises the target above the dim overlay, ported from TutorialManager)
    // ═══════════════════════════════════════════════════════════════════════

    private void HighlightUIElement(RectTransform target)
    {
        RestoreHighlightSorting();
        if (target == null) return;

        highlightTarget = target;

        highlightCanvas = target.GetComponent<Canvas>();
        if (highlightCanvas == null)
        {
            highlightCanvas = target.gameObject.AddComponent<Canvas>();
            addedHighlightCanvas = true;
        }
        else
        {
            addedHighlightCanvas = false;
        }
        highlightCanvas.overrideSorting = true;
        highlightCanvas.sortingOrder = overlaySortingOrder + 1;

        highlightRaycaster = target.GetComponent<GraphicRaycaster>();
        if (highlightRaycaster == null)
        {
            highlightRaycaster = target.gameObject.AddComponent<GraphicRaycaster>();
            addedHighlightRaycaster = true;
        }
        else
        {
            addedHighlightRaycaster = false;
        }
    }

    private void RestoreHighlightSorting()
    {
        if (highlightTarget == null) return;

        if (addedHighlightRaycaster && highlightRaycaster != null) Destroy(highlightRaycaster);
        if (addedHighlightCanvas && highlightCanvas != null) Destroy(highlightCanvas);
        else if (highlightCanvas != null) highlightCanvas.overrideSorting = false;

        highlightTarget = null;
        highlightCanvas = null;
        highlightRaycaster = null;
        addedHighlightCanvas = false;
        addedHighlightRaycaster = false;
    }

    private void HighlightJoystickPermanently(RectTransform target)
    {
        if (target == null || joystickHighlightCanvas != null) return;

        Joystick joystick = target.GetComponentInParent<Joystick>();
        if (joystick != null)
        {
            joystick.KeepBackgroundVisible = true;
            if (joystick.Background != null)
            {
                joystick.Background.gameObject.SetActive(true);
            }
        }

        joystickHighlightCanvas = target.GetComponent<Canvas>();
        if (joystickHighlightCanvas == null)
        {
            joystickHighlightCanvas = target.gameObject.AddComponent<Canvas>();
            joystickAddedCanvas = true;
        }
        else
        {
            joystickAddedCanvas = false;
        }
        joystickHighlightCanvas.overrideSorting = true;
        joystickHighlightCanvas.sortingOrder = overlaySortingOrder + 1;

        joystickHighlightRaycaster = target.GetComponent<GraphicRaycaster>();
        if (joystickHighlightRaycaster == null)
        {
            joystickHighlightRaycaster = target.gameObject.AddComponent<GraphicRaycaster>();
            joystickAddedRaycaster = true;
        }
        else
        {
            joystickAddedRaycaster = false;
        }
    }

    private void RestoreJoystickHighlight()
    {
        if (joystickHighlightCanvas == null) return;

        Joystick joystick = joystickHighlightCanvas.GetComponentInParent<Joystick>();
        if (joystick != null)
        {
            joystick.KeepBackgroundVisible = false;
            if (joystick is FloatingJoystick || joystick is DynamicJoystick)
            {
                if (joystick.Background != null)
                {
                    joystick.Background.gameObject.SetActive(false);
                }
            }
            else if (joystick is VariableJoystick variableJoystick)
            {
                variableJoystick.SetMode(variableJoystick.Mode);
            }
        }

        if (joystickAddedRaycaster && joystickHighlightRaycaster != null) Destroy(joystickHighlightRaycaster);
        if (joystickAddedCanvas) Destroy(joystickHighlightCanvas);
        else joystickHighlightCanvas.overrideSorting = false;

        joystickHighlightCanvas = null;
        joystickHighlightRaycaster = null;
        joystickAddedCanvas = false;
        joystickAddedRaycaster = false;
    }

    // ═══════════════════════════════════════════════════════════════════════
    //  Pulse animation
    // ═══════════════════════════════════════════════════════════════════════

    private void PulseButton(RectTransform target)
    {
        StopPulse();
        if (target == null) return;

        pulseTarget = target;

        // Pulse around the button's own size (some HUD buttons are authored well above 1). A button
        // that is mid-reveal reads as zero, so it waits for the reveal and pulses around its rest size.
        bool known = revealed.TryGetValue(target, out var info);
        bool revealing = known && Time.unscaledTime - info.at < 0.6f;
        Vector3 current = target.localScale;
        pulseRestScale = known ? info.rest : (current == Vector3.zero ? Vector3.one : current);
        pulseTween = DOTween.To(() => 0f, v => { if (target != null) target.localScale = pulseRestScale * Mathf.Lerp(1f, pulseScale, v); }, 1f, pulseDuration)
            .SetLoops(-1, LoopType.Yoyo)
            .SetEase(Ease.InOutSine)
            .SetDelay(revealing ? 0.6f : 0f)
            .SetUpdate(true)
            .SetLink(target.gameObject);
    }

    private void StopPulse()
    {
        if (pulseTween != null)
        {
            pulseTween.Kill();
            pulseTween = null;
        }
        if (pulseTarget != null)
        {
            pulseTarget.localScale = pulseRestScale;
            pulseTarget = null;
        }
    }

    // ═══════════════════════════════════════════════════════════════════════
    //  Hand pointer (ported from TutorialManager, reuses the scene's TutorialHand)
    // ═══════════════════════════════════════════════════════════════════════

    /// <summary>One-time setup so the hand renders above whatever HighlightUIElement raises (overlaySortingOrder + 1)
    /// and never eats the tap meant for the button underneath it.</summary>
    private void EnsureHandUiSetup()
    {
        if (handUi == null) return;

        // Canvas.overrideSorting silently fails to take effect (and sortingOrder reads back as the
        // inherited/default value) while the GameObject is inactive - handUi starts disabled in the
        // scene, so the override has to be applied with it briefly active or it never actually applies,
        // leaving the hand stuck at TutorialCanvas's own sortingOrder (i.e. behind whatever's highlighted).
        bool wasActive = handUi.gameObject.activeSelf;
        if (!wasActive) handUi.gameObject.SetActive(true);

        Canvas handCanvas = handUi.GetComponent<Canvas>();
        if (handCanvas == null) handCanvas = handUi.gameObject.AddComponent<Canvas>();
        handCanvas.overrideSorting = true;
        handCanvas.sortingOrder = overlaySortingOrder + 2;

        foreach (var img in handUi.GetComponentsInChildren<Image>(true))
        {
            img.raycastTarget = false;
        }

        if (!wasActive) handUi.gameObject.SetActive(false);
    }

    private void StartHandPointerAnimation(RectTransform target)
    {
        StopHandPointerAnimation();
        if (handUi == null || target == null) return;

        handUi.gameObject.SetActive(true);
        if (handRestScale == Vector3.zero) handRestScale = handUi.localScale == Vector3.zero ? Vector3.one : handUi.localScale;
        handUi.localScale = handRestScale;
        // The hand pops in rather than appearing; the routine below takes over its scale for the taps.
        if (!UIMotion.ReduceMotion) UIMotion.PopIn(handUi, 0f, handRestScale);
        handPointerCoroutine = StartCoroutine(AnimateHandRoutine(target));
    }

    private void StopHandPointerAnimation()
    {
        if (handPointerCoroutine != null)
        {
            StopCoroutine(handPointerCoroutine);
            handPointerCoroutine = null;
        }
        if (handUi != null)
        {
            DOTween.Kill(handUi);
            if (handRestScale != Vector3.zero) handUi.localScale = handRestScale;
            handUi.gameObject.SetActive(false);
        }
    }

    private IEnumerator AnimateHandRoutine(RectTransform target)
    {
        float startTime = Time.unscaledTime;
        bool wasDown = false;
        while (target != null && handUi != null)
        {
            Vector3 targetWorldPos = target.position;
            Vector2 screenPoint = RectTransformUtility.WorldToScreenPoint(null, targetWorldPos);

            // Unscaled, so the hand keeps tapping while gameplay is paused under the tutorial.
            float phase = Mathf.Sin((Time.unscaledTime - startTime) * bounceSpeed);

            RectTransform parentRect = handUi.parent as RectTransform;
            if (parentRect != null && RectTransformUtility.ScreenPointToLocalPointInRectangle(parentRect, screenPoint, null, out Vector2 localPoint))
            {
                handUi.anchoredPosition = localPoint + handOffset + new Vector2(0f, phase * bounceAmplitude);
            }

            if (!UIMotion.ReduceMotion && Time.unscaledTime - startTime > 0.3f) // after the pop-in
            {
                // At the bottom of each bob the hand "presses": a small squash, and a ring on the target.
                float press = Mathf.Clamp01((-phase - 0.6f) / 0.4f);
                handUi.localScale = handRestScale * (1f - 0.12f * press);
                bool down = phase < -0.92f;
                if (down && !wasDown) UIMotion.Ripple(target, new Color(1f, 0.95f, 0.75f, 1f));
                wasDown = down;
            }

            yield return null;
        }

        if (handUi != null) handUi.gameObject.SetActive(false);
    }
}
