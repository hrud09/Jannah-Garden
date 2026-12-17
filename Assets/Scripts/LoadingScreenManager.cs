using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;
using UnityEngine.Serialization;
using UnityEngine.UI;
using TMPro;
using DG.Tweening;

/// <summary>
/// A persistent, self-contained loading screen system.
/// Place this on a GameObject in the Init Scene (or any first scene).
/// It uses DontDestroyOnLoad to survive across all scene transitions.
///
/// Usage:
///   LoadingScreenManager.Instance.LoadScene("Scene Name");
///
/// The UI is built entirely at runtime — no manual prefab wiring needed.
/// Customise colours, sprites, and tips via the Inspector.
/// </summary>
public class LoadingScreenManager : MonoBehaviour
{
    // ─────────────────────────────────────────────
    //  Singleton
    // ─────────────────────────────────────────────
    public static LoadingScreenManager Instance { get; private set; }

    // ─────────────────────────────────────────────
    //  Inspector — Init Scene Bootstrap
    // ─────────────────────────────────────────────
    [Header("Init Scene Bootstrap")]
    [Tooltip("Enable this ONLY on the instance that lives in the Init Scene. " +
             "It will automatically start loading the target scene on Start().")]
    public bool isInitScene = false;

    [Tooltip("The scene to auto-load when isInitScene is true.")]
    public string sceneToLoadOnInit = "Jannah Garden";

    // ─────────────────────────────────────────────
    //  Inspector — Visual Settings
    // ─────────────────────────────────────────────
    [Header("Visual Settings")]
    [Tooltip("Background colour of the loading screen.")]
    public Color backgroundColor = new Color(0.04f, 0.06f, 0.10f, 1f);

    [Tooltip("Accent colour used for the progress bar fallback fill, percentage text and spinner dots. " +
             "Defaults to the gold used for stat counters elsewhere in the game's UI.")]
    public Color accentColor = new Color(1f, 0.9435f, 0.4481f, 1f);

    [Tooltip("Secondary text colour (status label, tips).")]
    public Color secondaryTextColor = new Color(1f, 1f, 1f, 1f);

    [Header("Progress Bar & Text Style (matches game's UI)")]
    [Tooltip("9-sliced sprite for the progress bar track/background, e.g. \"BaseFrame_Border_Rectangle_H50_Bg\". " +
             "If null, a plain translucent-white bar is used instead.")]
    public Sprite progressBarTrackSprite;

    [Tooltip("9-sliced sprite for the progress bar fill, e.g. \"Slider_Basic01_Fill_Yellow\". " +
             "If null, a plain accentColor-tinted bar is used instead.")]
    public Sprite progressBarFillSprite;

    [Tooltip("Font asset used for all loading-screen text, matching the game's UI font (e.g. Lilita One). " +
             "If null, TMP's default font asset is used.")]
    public TMP_FontAsset uiFont;

    [FormerlySerializedAs("backgroundSprite")]
    [Tooltip("Background sprite shown while the Jannah Garden scene loads. If null a solid colour is used.")]
    public Sprite jannahGardenBackgroundSprite;

    [Tooltip("Background sprite shown while the Outer Garden scene loads. If null a solid colour is used.")]
    public Sprite outerGardenBackgroundSprite;

    [FormerlySerializedAs("logoSprite")]
    [Tooltip("Logo shown above the progress bar while the Jannah Garden scene loads.")]
    public Sprite jannahGardenLogoSprite;

    [Tooltip("Logo shown above the progress bar while the Outer Garden scene loads.")]
    public Sprite outerGardenLogoSprite;

    [Tooltip("Scene name treated as 'Outer Garden' when choosing which logo to show.")]
    public string outerGardenSceneName = "Outer Garden";

    [Tooltip("Scene name treated as 'Jannah Garden' when choosing which logo to show.")]
    public string jannahGardenSceneName = "Jannah Garden";

    [Header("Addressables")]
    [Tooltip("Scene names loaded via Addressables instead of SceneManager. Must exactly match " +
             "the Address configured for the scene in the Addressables Groups window (e.g. \"Outer Garden\").")]
    public string[] addressableSceneNames;

    [Tooltip("Logo display size in pixels.")]
    public Vector2 logoSize = new Vector2(180f, 180f);

    // ─────────────────────────────────────────────
    //  Inspector — Company / Publisher Logo (splash)
    // ─────────────────────────────────────────────
    [Header("Company Logo (Splash)")]
    [Tooltip("RectTransform of the company/publisher logo shown before the loading screen appears. " +
             "If assigned, it is enabled and faded in, held, then faded out before the loading " +
             "screen shows and the scene starts loading. Leave null to skip this step.")]
    public RectTransform companyLogoRect;

    [Tooltip("Duration of the company logo's fade in / fade out animation.")]
    public float companyLogoFadeDuration = 0.6f;

    [Tooltip("Seconds the company logo stays fully visible before fading out.")]
    public float companyLogoHoldTime = 1.2f;

    private CanvasGroup _companyLogoCanvasGroup;

    // ─────────────────────────────────────────────
    //  Inspector — Timing
    // ─────────────────────────────────────────────
    [Header("Timing")]
    [Tooltip("Minimum seconds the loading screen stays visible (prevents flash-loads).")]
    public float minDisplayTime = 1.5f;

    [Tooltip("Duration of the fade-in / fade-out animations.")]
    public float fadeDuration = 0.4f;

    [Tooltip("Seconds to wait after the scene is loaded before fading out, " +
             "so the new scene has time to render its first frames.")]
    public float hideDelay = 0.3f;

    [Tooltip("How fast the displayed progress catches up to the real progress. " +
             "Higher = snappier, lower = smoother.")]
    public float progressLerpSpeed = 3f;

    [Tooltip("Safety cap (seconds) on how long external hold-requests may keep the " +
             "loading screen up after loading finishes (e.g. progressive mesh activation). " +
             "The panel fades out anyway once this elapses.")]
    public float maxHoldTime = 30f;

    // ─────────────────────────────────────────────
    //  Inspector — Loading Tips
    // ─────────────────────────────────────────────
    [Header("Loading Tips (optional)")]
    [Tooltip("Random tips / messages shown while loading. Leave empty to hide the tips text.")]
    [TextArea(2, 4)]
    public string[] loadingTips;

    // ─────────────────────────────────────────────
    //  Public State
    // ─────────────────────────────────────────────
    /// <summary>True while a scene load is in progress.</summary>
    public bool IsLoading { get; private set; }

    /// <summary>
    /// Raised when a finished load starts fading the loading screen out, so the new scene's HUD can
    /// make its entrance as it is revealed rather than already sitting there.
    /// </summary>
    public static event System.Action Revealing;

    // ─────────────────────────────────────────────
    //  Inspector — Canvas Setup
    // ─────────────────────────────────────────────
    [Header("Canvas Settings")]
    [Tooltip("If assigned, the loading screen UI will be built inside this Canvas. " +
             "If left empty, a new canvas will be generated at runtime.")]
    public Canvas targetCanvas;

    // ─────────────────────────────────────────────
    //  Inspector — UI References
    // ─────────────────────────────────────────────
    [Header("UI References (Assigned Automatically or Manually)")]
    public Canvas loadingCanvas;
    public CanvasGroup canvasGroup;
    public GameObject loadingPanel;
    public Image backgroundImage;
    public Image logoImage;
    public Slider progressBar;
    public Image progressBarFill;
    public Image progressBarBackground;
    public TMP_Text percentText;
    public TMP_Text statusText;
    public TMP_Text tipsText;
    public RectTransform spinnerRoot;
    public Image[] spinnerDots;

    // Spinner dot count
    private const int SPINNER_DOT_COUNT = 3;

    // Progress smoothing
    private float _displayedProgress;
    private float _targetProgress;

    /// <summary>Whole percent last written to <see cref="percentText"/>; -1 when it holds anything else.</summary>
    private int _displayedPercent = -1;

    // Coroutine handle so we can stop it if LoadScene is called mid-load
    private Coroutine _loadRoutine;

    // Tracks the AsyncOperationHandle for the currently active Addressable scene (if any),
    // so its ref-count/bundle memory can be released once the next scene finishes loading.
    private AsyncOperationHandle<SceneInstance> _activeAddressableSceneHandle;
    private bool _hasActiveAddressableSceneHandle;

    // External systems can hold the loading screen open until they finish work
    // behind the panel (e.g. OcclusionCullingManager's progressive mesh activation).
    private readonly HashSet<object> _loadHolds = new HashSet<object>();

    /// <summary>
    /// Registers a hold that keeps the loading screen visible after loading completes.
    /// The panel will not fade out until every registered hold has been released
    /// (or <see cref="maxHoldTime"/> elapses). Safe to call while a load is in progress.
    /// </summary>
    public void AddLoadHold(object token)
    {
        if (token != null) _loadHolds.Add(token);
    }

    /// <summary>
    /// Releases a hold previously registered with <see cref="AddLoadHold"/>.
    /// The loading screen fades out once all holds are cleared.
    /// </summary>
    public void RemoveLoadHold(object token)
    {
        if (token != null) _loadHolds.Remove(token);
    }

    // ─────────────────────────────────────────────
    //  Lifecycle
    // ─────────────────────────────────────────────

    private void Awake()
    {
        // ── Singleton guard ──
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        DontDestroyOnLoad(gameObject);

        // Find existing loading panel reference if already built in editor
        FindUIReferences();

        // If not found, build it dynamically
        if (loadingPanel == null)
        {
            BuildUI();
        }

        // Start hidden (alpha 0, panel inactive)
        HideImmediate();

        // Company logo starts hidden too — it is only shown by PlayCompanyLogoThenLoad().
        if (companyLogoRect != null)
        {
            _companyLogoCanvasGroup = GetOrAddCanvasGroup(companyLogoRect);
            _companyLogoCanvasGroup.alpha = 0f;
            companyLogoRect.gameObject.SetActive(false);
        }
    }

    private void FindUIReferences()
    {
        Transform panelTrans = null;
        if (targetCanvas != null)
        {
            panelTrans = targetCanvas.transform.Find("LoadingPanel");
            loadingCanvas = targetCanvas;
        }
        else
        {
            Transform canvasTrans = transform.Find("LoadingScreen_Canvas");
            if (canvasTrans != null)
            {
                loadingCanvas = canvasTrans.GetComponent<Canvas>();
                panelTrans = canvasTrans.Find("LoadingPanel");
            }
        }

        if (panelTrans != null)
        {
            loadingPanel = panelTrans.gameObject;
            canvasGroup = loadingPanel.GetComponent<CanvasGroup>();

            // Resolve references inside
            Transform bgTrans = panelTrans.Find("Background");
            if (bgTrans != null) backgroundImage = bgTrans.GetComponent<Image>();

            Transform contentTrans = panelTrans.Find("Content");
            if (contentTrans != null)
            {
                Transform logoTrans = contentTrans.Find("Logo");
                if (logoTrans != null) logoImage = logoTrans.GetComponent<Image>();
            }

            Transform bottomTrans = panelTrans.Find("BottomArea");
            if (bottomTrans != null)
            {
                Transform statusTrans = bottomTrans.Find("StatusText");
                if (statusTrans != null) statusText = statusTrans.GetComponent<TMP_Text>();

                Transform progressTrans = bottomTrans.Find("ProgressBar");
                if (progressTrans != null)
                {
                    progressBar = progressTrans.GetComponent<Slider>();
                    if (progressBar.fillRect != null)
                    {
                        progressBarFill = progressBar.fillRect.GetComponent<Image>();
                    }
                    Transform trackBgTrans = progressTrans.Find("Background");
                    if (trackBgTrans != null) progressBarBackground = trackBgTrans.GetComponent<Image>();
                }

                Transform percentTrans = bottomTrans.Find("PercentText");
                if (percentTrans != null) percentText = percentTrans.GetComponent<TMP_Text>();

                Transform tipsTrans = bottomTrans.Find("TipsText");
                if (tipsTrans != null) tipsText = tipsTrans.GetComponent<TMP_Text>();

                Transform spinnerTrans = bottomTrans.Find("Spinner");
                if (spinnerTrans != null)
                {
                    spinnerRoot = spinnerTrans.GetComponent<RectTransform>();
                    spinnerDots = spinnerTrans.GetComponentsInChildren<Image>(true);
                }
            }
        }
    }

    private void Start()
    {
        // Automatically start the loading if we are in the Init Scene (by name or index) or if isInitScene is set.
        string currentSceneName = SceneManager.GetActiveScene().name;
        if (isInitScene || currentSceneName == "Init Scene" || SceneManager.GetActiveScene().buildIndex == 0)
        {
            StartCoroutine(PlayCompanyLogoThenLoad(sceneToLoadOnInit));
        }
    }

    /// <summary>
    /// Plays the company logo splash (fade in, hold, fade out) if one is assigned,
    /// then shows the loading screen and begins loading the target scene.
    /// </summary>
    private IEnumerator PlayCompanyLogoThenLoad(string sceneName)
    {
        if (companyLogoRect != null)
        {
            yield return StartCoroutine(PlayCompanyLogo());
        }

        // Show loading screen immediately and begin loading
        ShowImmediate();
        LoadScene(sceneName);
    }

    /// <summary>Enables the company logo and animates it: fade in, hold, fade out.</summary>
    private IEnumerator PlayCompanyLogo()
    {
        companyLogoRect.gameObject.SetActive(true);
        _companyLogoCanvasGroup.alpha = 0f;

        float t = 0f;
        while (t < companyLogoFadeDuration)
        {
            t += Time.unscaledDeltaTime;
            _companyLogoCanvasGroup.alpha = Mathf.SmoothStep(0f, 1f, t / companyLogoFadeDuration);
            yield return null;
        }
        _companyLogoCanvasGroup.alpha = 1f;

        yield return new WaitForSecondsRealtime(companyLogoHoldTime);

        t = 0f;
        while (t < companyLogoFadeDuration)
        {
            t += Time.unscaledDeltaTime;
            _companyLogoCanvasGroup.alpha = Mathf.SmoothStep(1f, 0f, t / companyLogoFadeDuration);
            yield return null;
        }
        _companyLogoCanvasGroup.alpha = 0f;

        companyLogoRect.gameObject.SetActive(false);
    }

    /// <summary>Returns the RectTransform's CanvasGroup, adding one if it doesn't already have it.</summary>
    private static CanvasGroup GetOrAddCanvasGroup(RectTransform rect)
    {
        CanvasGroup group = rect.GetComponent<CanvasGroup>();
        if (group == null) group = rect.gameObject.AddComponent<CanvasGroup>();
        return group;
    }

    private void Update()
    {
        if (!IsLoading) return;

        // Smoothly interpolate the displayed progress toward the target
        _displayedProgress = Mathf.Lerp(_displayedProgress, _targetProgress,
            Time.unscaledDeltaTime * progressLerpSpeed);

        // Update UI
        if (progressBar != null)
            progressBar.value = _displayedProgress;

        // The bar lerps every frame but the label only ever shows whole percent, so without this it
        // builds a string and rebuilds the text mesh for a value that reads the same.
        int percent = Mathf.RoundToInt(_displayedProgress * 100f);
        if (percent != _displayedPercent)
        {
            _displayedPercent = percent;
            SafePlainText(percentText, percent + "%");
        }

        // Animate spinner dots
        AnimateSpinner();

        UpdateFillSparkle();
        RotateTips();
    }

    // ═══════════════════════════════════════════════════════════════════════
    //  Motion (UI motion plan, Phase 5)
    // ═══════════════════════════════════════════════════════════════════════

    [Header("Motion")]
    [Tooltip("Seconds each loading tip stays before the next one fades in (when there is more than one).")]
    public float tipRotateSeconds = 4.5f;

    private float _tipTimer;
    private int _tipIndex = -1;
    private Sequence _tipFade;
    private Image _fillSparkle;
    private Vector3 _logoRestScale = Vector3.zero;

    /// <summary>The logo eases up from slightly small, then breathes and catches the light while loading.</summary>
    private void PlayLogoEntrance()
    {
        if (logoImage == null) return;
        Transform logo = logoImage.transform;
        if (_logoRestScale == Vector3.zero) _logoRestScale = logo.localScale == Vector3.zero ? Vector3.one : logo.localScale;

        UIIdle idle = UIIdle.Ensure(logoImage.gameObject, UIIdle.Effect.Breathe | UIIdle.Effect.Shimmer);
        idle.breatheAmount = 0.015f;
        idle.breathePeriod = 3f;

        logo.DOKill();
        logo.localScale = _logoRestScale;
        if (UIMotion.ReduceMotion) return;
        logo.localScale = _logoRestScale * 0.92f;
        logo.DOScale(_logoRestScale, 0.7f).SetEase(Ease.OutBack, 1.4f).SetDelay(0.1f).SetUpdate(true).SetLink(logo.gameObject);
    }

    /// <summary>A sparkle rides the leading edge of the progress fill, turning as it goes.</summary>
    private void UpdateFillSparkle()
    {
        if (progressBar == null || progressBar.fillRect == null) return;

        if (_fillSparkle == null)
        {
            RectTransform area = progressBar.fillRect.parent as RectTransform;
            if (area == null) return;
            var go = new GameObject("Fill Sparkle", typeof(RectTransform));
            go.layer = area.gameObject.layer;
            go.transform.SetParent(area, false);
            go.AddComponent<LayoutElement>().ignoreLayout = true;
            _fillSparkle = go.AddComponent<Image>();
            _fillSparkle.sprite = UIFxSprites.Sparkle;
            _fillSparkle.color = new Color(1f, 0.95f, 0.7f, 0.95f);
            _fillSparkle.raycastTarget = false;
            RectTransform srt = _fillSparkle.rectTransform;
            float size = Mathf.Max(24f, area.rect.height * 1.8f);
            srt.sizeDelta = new Vector2(size, size);
        }

        float v = progressBar.normalizedValue;
        bool show = v > 0.01f && v < 0.995f && !UIMotion.ReduceMotion;
        if (_fillSparkle.gameObject.activeSelf != show) _fillSparkle.gameObject.SetActive(show);
        if (!show) return;

        bool reversed = progressBar.direction == Slider.Direction.RightToLeft;
        float x = reversed ? 1f - v : v;
        RectTransform rt = _fillSparkle.rectTransform;
        rt.anchorMin = rt.anchorMax = new Vector2(x, 0.5f);
        rt.anchoredPosition = Vector2.zero;
        rt.localRotation = Quaternion.Euler(0f, 0f, Time.unscaledTime * 160f);
        float pulse = 1f + Mathf.Sin(Time.unscaledTime * 9f) * 0.12f;
        rt.localScale = new Vector3(pulse, pulse, 1f);
    }

    /// <summary>With several tips, a new one fades in every few seconds while the load runs.</summary>
    private void RotateTips()
    {
        if (tipsText == null || loadingTips == null || loadingTips.Length < 2) return;

        _tipTimer += Time.unscaledDeltaTime;
        if (_tipTimer < Mathf.Max(1.5f, tipRotateSeconds)) return;
        _tipTimer = 0f;

        int next = Random.Range(0, loadingTips.Length - 1);
        if (next >= _tipIndex && _tipIndex >= 0) next++; // never the same tip twice in a row
        _tipIndex = Mathf.Clamp(next, 0, loadingTips.Length - 1);
        string tip = loadingTips[_tipIndex];

        // Through a CanvasGroup so the Bengali shaped renderer (a child graphic) fades with it.
        CanvasGroup group = tipsText.GetComponent<CanvasGroup>();
        if (group == null) group = tipsText.gameObject.AddComponent<CanvasGroup>();
        _tipFade?.Kill();
        RectTransform trt = tipsText.rectTransform;
        Vector2 rest = trt.anchoredPosition;
        _tipFade = DOTween.Sequence().SetUpdate(true).SetLink(tipsText.gameObject)
            .Append(group.DOFade(0f, 0.25f))
            .AppendCallback(() =>
            {
                SafeSetText(tipsText, tip);
                if (!UIMotion.ReduceMotion) trt.anchoredPosition = rest + new Vector2(0f, -10f);
            })
            .Append(group.DOFade(1f, 0.3f))
            .Join(trt.DOAnchorPos(rest, 0.3f).SetEase(Ease.OutCubic))
            .OnKill(() => { if (group != null) group.alpha = 1f; if (trt != null) trt.anchoredPosition = rest; });
    }

    // ─────────────────────────────────────────────
    //  Inspector — Scene Partitioning / Additive Loading
    // ─────────────────────────────────────────────
    [System.Serializable]
    public struct AdditiveSceneGroup
    {
        [Tooltip("The main base scene name (e.g. 'Outer Garden').")]
        public string baseSceneName;
        [Tooltip("List of sub-scenes to load additively with the base scene (e.g. 'OuterGarden_Art', 'OuterGarden_Props').")]
        public string[] subScenes;
    }

    [Header("Additive Scene Loading Settings")]
    [Tooltip("Define groups of scenes that should be loaded additively when a base scene is loaded.")]
    public AdditiveSceneGroup[] additiveSceneGroups;

    // ─────────────────────────────────────────────
    //  Public API
    // ─────────────────────────────────────────────

    /// <summary>
    /// Shows the loading screen and asynchronously loads the given scene.
    /// Also handles additive scene loading if scene group is defined.
    /// </summary>
    public void LoadScene(string sceneName)
    {
        if (_loadRoutine != null)
        {
            StopCoroutine(_loadRoutine);
        }

        _loadRoutine = StartCoroutine(LoadSceneRoutine(sceneName));
    }

    // ─────────────────────────────────────────────
    //  Core Loading Coroutine
    // ─────────────────────────────────────────────

    private IEnumerator LoadSceneRoutine(string sceneName)
    {
        IsLoading = true;
        _displayedProgress = 0f;
        _displayedPercent = -1;
        _targetProgress = 0f;
        _loadHolds.Clear();

        // Check if this scene has sub-scenes associated with it
        AdditiveSceneGroup activeGroup = default;
        bool hasSubScenes = false;
        if (additiveSceneGroups != null)
        {
            foreach (var group in additiveSceneGroups)
            {
                if (group.baseSceneName == sceneName && group.subScenes != null && group.subScenes.Length > 0)
                {
                    activeGroup = group;
                    hasSubScenes = true;
                    break;
                }
            }
        }

        // Update status text
        SetStatusText(LocalizationManager.Instance.Get("loading.base_scene_named", GetDisplaySceneName(sceneName)));

        // Pick a random tip
        if (loadingTips != null && loadingTips.Length > 0 && tipsText != null)
        {
            SafeSetText(tipsText, loadingTips[Random.Range(0, loadingTips.Length)]);
            tipsText.gameObject.SetActive(true);
        }

        // Show the logo that matches the scene being loaded
        ApplyLogoForScene(sceneName);
        PlayLogoEntrance();
        _tipTimer = 0f;

        // Show the background that matches the scene being loaded
        ApplyBackgroundForScene(sceneName);

        // Fade in
        yield return StartCoroutine(FadeIn());

        // Record the time we became visible
        float showTime = Time.unscaledTime;

        // Wait one frame so the UI is fully visible before the async load starts
        yield return null;

        // 1. Begin loading the base scene
        // Total weight calculation
        // The base scene gets 50% of weight, and additive subscenes share the other 50%
        float baseWeight = hasSubScenes ? 0.5f : 1.0f;
        bool loadAsAddressable = IsAddressableScene(sceneName);
        AsyncOperationHandle<SceneInstance> newAddressableHandle = default;

        // Health: scene_load runs from here to the reveal (the first frame the player can act on).
        float loadStartedAt = Time.realtimeSinceStartup;

        if (loadAsAddressable)
        {
            newAddressableHandle = Addressables.LoadSceneAsync(sceneName, LoadSceneMode.Single, false);

            while (!newAddressableHandle.IsDone)
            {
                _targetProgress = Mathf.Clamp01(newAddressableHandle.PercentComplete) * baseWeight;
                yield return null;
            }

            ReportSceneBundleHealth(sceneName, newAddressableHandle, loadStartedAt);

            if (newAddressableHandle.Status != AsyncOperationStatus.Succeeded)
            {
                Debug.LogError($"[LoadingScreenManager] Addressables failed to load scene '{sceneName}': " +
                                $"{newAddressableHandle.OperationException}");

                // A failed load still holds whatever bundle data it managed to pull down. Release it
                // and stop tracking it: storing a failed handle as the active scene would also make the
                // next transition call UnloadSceneAsync on an operation that never produced a scene.
                if (newAddressableHandle.IsValid()) Addressables.Release(newAddressableHandle);
                newAddressableHandle = default;
                loadAsAddressable = false;
            }
            else
            {
                SetStatusText(LocalizationManager.Instance.Get("loading.activating_scene", GetDisplaySceneName(sceneName)));

                AsyncOperation activateOp = newAddressableHandle.Result.ActivateAsync();
                while (!activateOp.isDone)
                {
                    yield return null;
                }
            }
        }
        else
        {
            AsyncOperation baseAsyncOp = SceneManager.LoadSceneAsync(sceneName);
            baseAsyncOp.allowSceneActivation = false;

            // Monitor base scene loading progress
            while (baseAsyncOp.progress < 0.9f)
            {
                float baseProgress = Mathf.Clamp01(baseAsyncOp.progress / 0.9f);
                _targetProgress = baseProgress * baseWeight;
                yield return null;
            }

            // Allow base scene to activate
            baseAsyncOp.allowSceneActivation = true;
            while (!baseAsyncOp.isDone)
            {
                yield return null;
            }
        }

        // Release the previously tracked Addressable scene now that the new scene is active.
        // Safe even though Single-mode load already destroyed its GameObjects — this only
        // releases the Addressables ref-count/bundle memory.
        if (_hasActiveAddressableSceneHandle)
        {
            Addressables.UnloadSceneAsync(_activeAddressableSceneHandle);
            _hasActiveAddressableSceneHandle = false;
        }

        if (loadAsAddressable)
        {
            _activeAddressableSceneHandle = newAddressableHandle;
            _hasActiveAddressableSceneHandle = true;
        }

        // 2. Load sub-scenes additively if defined
        if (hasSubScenes)
        {
            List<AsyncOperation> subSceneOps = new List<AsyncOperation>();

            // Start all additive loads
            foreach (string subScene in activeGroup.subScenes)
            {
                AsyncOperation subOp = SceneManager.LoadSceneAsync(subScene, LoadSceneMode.Additive);
                if (subOp != null)
                {
                    subSceneOps.Add(subOp);
                }
            }

            // Monitor progress of all additive sub-scenes, updating the status text with
            // whichever one is still loading so the player sees what's actually happening
            // instead of a single static "Loading environments..." message the whole time.
            bool allDone = false;
            while (!allDone)
            {
                allDone = true;
                float totalSubProgress = 0f;
                string currentSubScene = null;

                for (int i = 0; i < subSceneOps.Count; i++)
                {
                    AsyncOperation subOp = subSceneOps[i];
                    totalSubProgress += subOp.progress; // ranges from 0 to 1
                    if (!subOp.isDone)
                    {
                        allDone = false;
                        if (currentSubScene == null)
                        {
                            currentSubScene = activeGroup.subScenes[i];
                        }
                    }
                }

                SetStatusText(LocalizationManager.Instance.Get("loading.environment_named",
                    GetDisplaySceneName(currentSubScene ?? activeGroup.baseSceneName)));

                float avgSubProgress = subSceneOps.Count > 0 ? (totalSubProgress / subSceneOps.Count) : 1f;
                _targetProgress = 0.5f + (avgSubProgress * 0.5f);

                yield return null;
            }
        }

        // Loading is fully done. Fill the bar to 100%.
        _targetProgress = 1f;

        // Enforce minimum display time
        float elapsed = Time.unscaledTime - showTime;
        if (elapsed < minDisplayTime)
        {
            yield return new WaitForSecondsRealtime(minDisplayTime - elapsed);
        }

        // Wait for the displayed progress to visually reach ~100%
        while (_displayedProgress < 0.99f)
        {
            yield return null;
        }

        // Snap to 100%
        _displayedProgress = 1f;
        _displayedPercent = 100;
        if (progressBar != null) progressBar.value = 1f;
        SafePlainText(percentText, "100%");

        SetStatusText(LocalizationManager.Instance.Get("loading.preparing_scene"));

        // Wait for any external systems still holding the screen open — e.g. the
        // OcclusionCullingManager activating scene meshes behind the panel. The
        // meshes populate the world while the loading screen stays fully opaque.
        if (_loadHolds.Count > 0)
        {
            float holdStart = Time.unscaledTime;
            while (_loadHolds.Count > 0 && (Time.unscaledTime - holdStart) < maxHoldTime)
            {
                yield return null;
            }
            _loadHolds.Clear();
        }

        // Drop assets the outgoing scene was the last referent of. Unity's own unload pass runs when
        // the Single-mode load swaps scenes — before the old Addressable bundle above was released and
        // before the incoming scene finished populating — so without this pass a transition's worth of
        // textures and meshes stays resident until something else happens to trigger one. On the Outer
        // Garden route that is a ~150 MB bundle's worth. Yielded on rather than called bare: the
        // synchronous form stalls for hundreds of ms on a mid-range phone, and here it is free because
        // the panel is still fully opaque.
        yield return Resources.UnloadUnusedAssets();

        // Give the new scenes a moment to render their first frames
        yield return new WaitForSecondsRealtime(hideDelay);

        // Fade out
        FlutterIntegration.HealthReporter.SceneLoaded(
            sceneName, Mathf.RoundToInt((Time.realtimeSinceStartup - loadStartedAt) * 1000f));
        Revealing?.Invoke();
        yield return StartCoroutine(FadeOut());

        IsLoading = false;
        _loadRoutine = null;
    }

    /// <summary>
    /// Sends an asset_load health event for a remote scene bundle (Outer Garden's is ~150 MB). Reads the
    /// download status before the caller releases a failed handle. Never throws.
    /// </summary>
    private static void ReportSceneBundleHealth(string sceneName, AsyncOperationHandle<SceneInstance> handle, float startedAt)
    {
        try
        {
            bool ok = handle.Status == AsyncOperationStatus.Succeeded;
            long bytes = handle.IsValid() ? handle.GetDownloadStatus().TotalBytes : 0;

            FlutterIntegration.HealthReporter.AssetLoaded(
                FlutterIntegration.HealthReporter.Kind.Bundle,
                FlutterIntegration.HealthReporter.SceneKey(sceneName),
                ok,
                Mathf.RoundToInt((Time.realtimeSinceStartup - startedAt) * 1000f),
                fromCache: bytes == 0,
                bytes: bytes,
                err: ok ? null : (handle.OperationException?.GetType().Name ?? "failed"));
        }
        catch (System.Exception)
        {
            // Telemetry must never affect loading.
        }
    }

    // ─────────────────────────────────────────────
    //  Fade Animations
    // ─────────────────────────────────────────────

    private IEnumerator FadeIn()
    {
        if (loadingPanel != null) loadingPanel.SetActive(true);
        if (canvasGroup == null) yield break;

        canvasGroup.alpha = 0f;
        float t = 0f;

        while (t < fadeDuration)
        {
            t += Time.unscaledDeltaTime;
            canvasGroup.alpha = Mathf.SmoothStep(0f, 1f, t / fadeDuration);
            yield return null;
        }

        canvasGroup.alpha = 1f;
    }

    private IEnumerator FadeOut()
    {
        if (canvasGroup == null) yield break;

        float t = 0f;
        while (t < fadeDuration)
        {
            t += Time.unscaledDeltaTime;
            canvasGroup.alpha = Mathf.SmoothStep(1f, 0f, t / fadeDuration);
            yield return null;
        }

        canvasGroup.alpha = 0f;
        if (loadingPanel != null) loadingPanel.SetActive(false);
    }

    // ─────────────────────────────────────────────
    //  Immediate Show / Hide (no animation)
    // ─────────────────────────────────────────────

    private void ShowImmediate()
    {
        if (loadingPanel != null) loadingPanel.SetActive(true);
        if (canvasGroup != null) canvasGroup.alpha = 1f;
    }

    private void HideImmediate()
    {
        if (canvasGroup != null) canvasGroup.alpha = 0f;
        if (loadingPanel != null) loadingPanel.SetActive(false);
    }

    // ─────────────────────────────────────────────
    //  Spinner Animation
    // ─────────────────────────────────────────────

    private void AnimateSpinner()
    {
        if (spinnerDots == null) return;

        for (int i = 0; i < spinnerDots.Length; i++)
        {
            if (spinnerDots[i] == null) continue;

            // Each dot pulses with a phase offset
            float phase = Time.unscaledTime * 3f + i * 0.7f;
            float alpha = Mathf.Abs(Mathf.Sin(phase));
            Color c = spinnerDots[i].color;
            c.a = Mathf.Lerp(0.25f, 1f, alpha);
            spinnerDots[i].color = c;

            // Subtle scale pulse
            float scale = Mathf.Lerp(0.7f, 1.0f, alpha);
            spinnerDots[i].rectTransform.localScale = new Vector3(scale, scale, 1f);
        }
    }

    // ─────────────────────────────────────────────
    //  Helper
    // ─────────────────────────────────────────────

    private void SetStatusText(string text)
    {
        SafeSetText(statusText, text);
    }

    /// <summary>
    /// Assigns TMP_Text.text guarded against exceptions. A broken TextMeshPro runtime dependency
    /// (e.g. a null TMP Settings singleton on some Android builds) throws a NullReferenceException
    /// out of the text setter itself; if that happened from inside <see cref="LoadSceneRoutine"/>
    /// directly (not from a per-frame Unity callback that swallows and retries), the coroutine would
    /// die at that exact line and never reach its fade-out — stranding the player behind the loading
    /// panel forever. Losing this one label is a far smaller failure than that.
    /// </summary>
    private static void SafeSetText(TMP_Text field, string value)
    {
        if (field == null) return;

        try
        {
            // Every other label in the game goes through LocalizedRendering; the loading screen used to
            // assign TMP_Text.text directly, which left Bengali completely unshaped — conjuncts split
            // apart and the pre-base vowel signs (ি, ে, ৈ) stranded after their consonant instead of
            // before it. That is the "weird looking" Bengali on the loading screen.
            StripLatinOnlyStyling(field);
            LocalizedRendering.SetText(field, value);
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[LoadingScreenManager] Failed to set text on '{field.name}': {e.Message}");
        }
    }

    /// <summary>Digits-only labels (the percentage) must never take the shaped Bengali path — that
    /// renderer draws from a Bengali-only atlas and would turn "87%" into tofu.</summary>
    private static void SafePlainText(TMP_Text field, string value)
    {
        if (field == null) return;

        try
        {
            LocalizedRendering.SetPlainText(field, value);
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[LoadingScreenManager] Failed to set text on '{field.name}': {e.Message}");
        }
    }

    /// <summary>The status label is authored UpperCase and the tips label Italic — both are Latin
    /// typographic conventions. Bengali, Arabic and Urdu have no case at all, and TMP's faux-italic skew
    /// shears their connected letterforms into an unreadable slant, so drop both outside English.</summary>
    private static void StripLatinOnlyStyling(TMP_Text field)
    {
        AppLocale locale = LocalizationManager.Instance != null ? LocalizationManager.Instance.CurrentLocale : AppLocale.en;
        if (locale == AppLocale.en) return;

        field.fontStyle &= ~(FontStyles.UpperCase | FontStyles.LowerCase | FontStyles.SmallCaps | FontStyles.Italic);
    }

    /// <summary>Turns a raw scene name (e.g. "OuterGarden_Art") into a friendlier display name ("Outer Garden Art")
    /// for the status text, since scene names are internal identifiers rather than authored copy.</summary>
    private string GetDisplaySceneName(string sceneName)
    {
        if (string.IsNullOrEmpty(sceneName)) return sceneName;

        // The two player-facing scenes are authored copy, not internal identifiers - under a non-Latin
        // locale a bare "Jannah Garden" sat as an untranslated Latin island inside the Bengali status
        // line. Sub-scene names (OuterGarden_Art and friends) stay on the prettify path below.
        string localized = GetLocalizedSceneName(sceneName);
        if (localized != null) return localized;

        string spaced = sceneName.Replace('_', ' ');
        System.Text.StringBuilder sb = new System.Text.StringBuilder(spaced.Length + 8);
        for (int i = 0; i < spaced.Length; i++)
        {
            char c = spaced[i];
            if (i > 0 && char.IsUpper(c) && char.IsLower(spaced[i - 1]))
            {
                sb.Append(' ');
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Returns the translated name for a scene the player actually knows by name, or null if
    /// this scene has no authored copy (callers then fall back to prettifying the raw name).</summary>
    private string GetLocalizedSceneName(string sceneName)
    {
        LocalizationManager loc = LocalizationManager.Instance;
        if (loc == null) return null;

        string key = null;
        if (sceneName == jannahGardenSceneName) key = "scene.jannah_garden";
        else if (sceneName == outerGardenSceneName) key = "scene.outer_garden";
        if (key == null) return null;

        // GetOrDefault rather than Get so a locale file that hasn't picked these keys up yet falls back
        // to the prettified raw name instead of printing "scene.outer_garden" at the player.
        string value = loc.GetOrDefault(key, null);
        return string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>Whether the given scene name should be loaded via Addressables instead of SceneManager.</summary>
    private bool IsAddressableScene(string sceneName)
    {
        if (addressableSceneNames == null) return false;
        for (int i = 0; i < addressableSceneNames.Length; i++)
        {
            if (addressableSceneNames[i] == sceneName) return true;
        }
        return false;
    }

    // ─────────────────────────────────────────────
    //  Per-Scene Logo
    // ─────────────────────────────────────────────

    /// <summary>
    /// Sets the logo image to the sprite matching the scene being loaded and
    /// hides the logo entirely if no sprite is available for it.
    /// </summary>
    private void ApplyLogoForScene(string sceneName)
    {
        if (logoImage == null) return;

        Sprite sprite = GetLogoForScene(sceneName);
        if (sprite != null)
        {
            logoImage.sprite = sprite;
            logoImage.gameObject.SetActive(true);
        }
        else
        {
            // No logo assigned for this scene — hide it rather than show a stale one.
            logoImage.gameObject.SetActive(false);
        }
    }

    /// <summary>Returns the logo sprite configured for the given scene, with sensible fallbacks.</summary>
    private Sprite GetLogoForScene(string sceneName)
    {
        if (sceneName == outerGardenSceneName)
            return outerGardenLogoSprite != null ? outerGardenLogoSprite : jannahGardenLogoSprite;

        if (sceneName == jannahGardenSceneName)
            return jannahGardenLogoSprite != null ? jannahGardenLogoSprite : outerGardenLogoSprite;

        // Any other scene: default to the Jannah Garden logo.
        return jannahGardenLogoSprite != null ? jannahGardenLogoSprite : outerGardenLogoSprite;
    }

    // ─────────────────────────────────────────────
    //  Per-Scene Background
    // ─────────────────────────────────────────────

    /// <summary>
    /// Sets the background image to the sprite matching the scene being loaded,
    /// falling back to a solid colour if no sprite is available for it.
    /// </summary>
    private void ApplyBackgroundForScene(string sceneName)
    {
        if (backgroundImage == null) return;

        Sprite sprite = GetBackgroundForScene(sceneName);
        if (sprite != null)
        {
            backgroundImage.sprite = sprite;
            backgroundImage.type = Image.Type.Sliced;
            backgroundImage.color = Color.white;
        }
        else
        {
            backgroundImage.sprite = null;
            backgroundImage.color = backgroundColor;
        }
    }

    /// <summary>Returns the background sprite configured for the given scene, with sensible fallbacks.</summary>
    private Sprite GetBackgroundForScene(string sceneName)
    {
        if (sceneName == outerGardenSceneName)
            return outerGardenBackgroundSprite != null ? outerGardenBackgroundSprite : jannahGardenBackgroundSprite;

        if (sceneName == jannahGardenSceneName)
            return jannahGardenBackgroundSprite != null ? jannahGardenBackgroundSprite : outerGardenBackgroundSprite;

        // Any other scene: default to the Jannah Garden background.
        return jannahGardenBackgroundSprite != null ? jannahGardenBackgroundSprite : outerGardenBackgroundSprite;
    }

    // ═══════════════════════════════════════════════
    //  RUNTIME UI BUILDER
    //  Builds the entire loading screen UI hierarchy
    //  in code so the prefab needs zero manual wiring.
    // ═══════════════════════════════════════════════
    
    [ContextMenu("Build Loading UI")]
    public void BuildUI()
    {
        // First, check if a loading panel or generated canvas already exists and clean it up
        Transform existingPanel = transform.Find("LoadingPanel");
        if (existingPanel != null)
        {
            DestroyImmediate(existingPanel.gameObject);
        }
        Transform existingCanvas = transform.Find("LoadingScreen_Canvas");
        if (existingCanvas != null)
        {
            DestroyImmediate(existingCanvas.gameObject);
        }

        Transform parentTransform;

        if (targetCanvas != null)
        {
            // If targetCanvas is assigned, we attach the loading panel directly to it.
            // But we must first check if a LoadingPanel already exists under targetCanvas
            Transform existingTargetPanel = targetCanvas.transform.Find("LoadingPanel");
            if (existingTargetPanel != null)
            {
                DestroyImmediate(existingTargetPanel.gameObject);
            }
            parentTransform = targetCanvas.transform;
            loadingCanvas = targetCanvas;
        }
        else
        {
            // ── 1. Canvas (screen-space overlay, highest sort order) ──
            GameObject canvasGO = new GameObject("LoadingScreen_Canvas");
            canvasGO.transform.SetParent(transform, false);

            loadingCanvas = canvasGO.AddComponent<Canvas>();
            loadingCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            loadingCanvas.sortingOrder = 999;

            CanvasScaler scaler = canvasGO.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0f;

            canvasGO.AddComponent<GraphicRaycaster>();
            parentTransform = canvasGO.transform;
        }

        // ── 2. Loading Panel (holds everything, has CanvasGroup for fading) ──
        loadingPanel = new GameObject("LoadingPanel");
        loadingPanel.transform.SetParent(parentTransform, false);

        RectTransform panelRT = loadingPanel.AddComponent<RectTransform>();
        StretchFull(panelRT);

        canvasGroup = loadingPanel.AddComponent<CanvasGroup>();
        canvasGroup.blocksRaycasts = true; // Block input while loading
        canvasGroup.interactable = false;

        // ── 3. Background Image ──
        GameObject bgGO = new GameObject("Background");
        bgGO.transform.SetParent(loadingPanel.transform, false);
        RectTransform bgRT = bgGO.AddComponent<RectTransform>();
        StretchFull(bgRT);

        backgroundImage = bgGO.AddComponent<Image>();
        backgroundImage.color = backgroundColor;
        Sprite defaultBackground = jannahGardenBackgroundSprite != null ? jannahGardenBackgroundSprite : outerGardenBackgroundSprite;
        if (defaultBackground != null)
        {
            backgroundImage.sprite = defaultBackground;
            backgroundImage.type = Image.Type.Sliced;
            backgroundImage.color = Color.white;
        }

        // ── 4. Decorative vignette overlay ──
        GameObject vignetteGO = new GameObject("Vignette");
        vignetteGO.transform.SetParent(loadingPanel.transform, false);
        RectTransform vignetteRT = vignetteGO.AddComponent<RectTransform>();
        StretchFull(vignetteRT);
        Image vignetteImg = vignetteGO.AddComponent<Image>();
        vignetteImg.color = new Color(0f, 0f, 0f, 0.15f);
        vignetteImg.raycastTarget = false;

        // ── 5. Centre content container ──
        GameObject contentGO = new GameObject("Content");
        contentGO.transform.SetParent(loadingPanel.transform, false);
        RectTransform contentRT = contentGO.AddComponent<RectTransform>();
        contentRT.anchorMin = new Vector2(0.5f, 0.5f);
        contentRT.anchorMax = new Vector2(0.5f, 0.5f);
        contentRT.pivot = new Vector2(0.5f, 0.5f);
        contentRT.sizeDelta = new Vector2(500f, 400f);
        contentRT.anchoredPosition = Vector2.zero;

        // ── 6. Logo (optional) ──
        // Create the logo image if either scene logo is assigned; the correct
        // sprite is chosen per-scene at load time via ApplyLogoForScene().
        Sprite defaultLogo = jannahGardenLogoSprite != null ? jannahGardenLogoSprite : outerGardenLogoSprite;
        if (defaultLogo != null)
        {
            GameObject logoGO = new GameObject("Logo");
            logoGO.transform.SetParent(contentGO.transform, false);
            RectTransform logoRT = logoGO.AddComponent<RectTransform>();
            logoRT.anchorMin = new Vector2(0.5f, 1f);
            logoRT.anchorMax = new Vector2(0.5f, 1f);
            logoRT.pivot = new Vector2(0.5f, 1f);
            logoRT.sizeDelta = logoSize;
            logoRT.anchoredPosition = new Vector2(0f, 0f);

            logoImage = logoGO.AddComponent<Image>();
            logoImage.sprite = defaultLogo;
            logoImage.preserveAspect = true;
            logoImage.raycastTarget = false;
        }
        else
        {
            logoImage = null;
        }

        // ── 7. Bottom area (progress bar region) ──
        GameObject bottomGO = new GameObject("BottomArea");
        bottomGO.transform.SetParent(loadingPanel.transform, false);
        RectTransform bottomRT = bottomGO.AddComponent<RectTransform>();
        bottomRT.anchorMin = new Vector2(0.5f, 0f);
        bottomRT.anchorMax = new Vector2(0.5f, 0f);
        bottomRT.pivot = new Vector2(0.5f, 0f);
        bottomRT.sizeDelta = new Vector2(600f, 200f);
        bottomRT.anchoredPosition = new Vector2(0f, 60f);

        // ── 8. Status text ("Loading...") ──
        GameObject statusGO = new GameObject("StatusText");
        statusGO.transform.SetParent(bottomGO.transform, false);
        RectTransform statusRT = statusGO.AddComponent<RectTransform>();
        statusRT.anchorMin = new Vector2(0f, 1f);
        statusRT.anchorMax = new Vector2(1f, 1f);
        statusRT.pivot = new Vector2(0.5f, 1f);
        statusRT.sizeDelta = new Vector2(0f, 35f);
        statusRT.anchoredPosition = new Vector2(0f, 0f);

        statusText = statusGO.AddComponent<TextMeshProUGUI>();
        statusText.fontSize = 22f;
        statusText.color = secondaryTextColor;
        statusText.alignment = TextAlignmentOptions.Left;
        statusText.raycastTarget = false;
        statusText.fontStyle = FontStyles.UpperCase;
        if (uiFont != null) statusText.font = uiFont;
        // After the styling above, so SafeSetText's StripLatinOnlyStyling has something to strip.
        SafeSetText(statusText, LocalizationManager.Instance != null ? LocalizationManager.Instance.Get("loading.loading_text") : "Loading...");

        // ── 9. Progress bar ──
        BuildProgressBar(bottomGO.transform);

        // ── 10. Percentage text ──
        GameObject percentGO = new GameObject("PercentText");
        percentGO.transform.SetParent(bottomGO.transform, false);
        RectTransform percentRT = percentGO.AddComponent<RectTransform>();
        percentRT.anchorMin = new Vector2(1f, 1f);
        percentRT.anchorMax = new Vector2(1f, 1f);
        percentRT.pivot = new Vector2(1f, 1f);
        percentRT.sizeDelta = new Vector2(80f, 35f);
        percentRT.anchoredPosition = new Vector2(0f, 0f);

        percentText = percentGO.AddComponent<TextMeshProUGUI>();
        percentText.text = "0%";
        percentText.fontSize = 22f;
        percentText.color = accentColor;
        percentText.alignment = TextAlignmentOptions.Right;
        percentText.raycastTarget = false;
        percentText.fontStyle = FontStyles.Bold;
        if (uiFont != null) percentText.font = uiFont;

        // ── 11. Spinner dots ──
        BuildSpinner(bottomGO.transform);

        // ── 12. Tips text (optional, below progress bar) ──
        GameObject tipsGO = new GameObject("TipsText");
        tipsGO.transform.SetParent(bottomGO.transform, false);
        RectTransform tipsRT = tipsGO.AddComponent<RectTransform>();
        tipsRT.anchorMin = new Vector2(0f, 0f);
        tipsRT.anchorMax = new Vector2(1f, 0f);
        tipsRT.pivot = new Vector2(0.5f, 1f);
        tipsRT.sizeDelta = new Vector2(0f, 50f);
        tipsRT.anchoredPosition = new Vector2(0f, 40f);

        tipsText = tipsGO.AddComponent<TextMeshProUGUI>();
        tipsText.text = "";
        tipsText.fontSize = 17f;
        tipsText.color = new Color(secondaryTextColor.r, secondaryTextColor.g, secondaryTextColor.b, 0.7f);
        tipsText.alignment = TextAlignmentOptions.Center;
        tipsText.fontStyle = FontStyles.Italic;
        tipsText.raycastTarget = false;
        tipsText.enableWordWrapping = true;
        if (uiFont != null) tipsText.font = uiFont;

        if (loadingTips == null || loadingTips.Length == 0)
        {
            tipsGO.SetActive(false);
        }
    }

    // ─────────────────────────────────────────────
    //  Progress Bar Builder
    // ─────────────────────────────────────────────

    private void BuildProgressBar(Transform parent)
    {
        // Slider root
        GameObject sliderGO = new GameObject("ProgressBar");
        sliderGO.transform.SetParent(parent, false);
        RectTransform sliderRT = sliderGO.AddComponent<RectTransform>();
        sliderRT.anchorMin = new Vector2(0f, 1f);
        sliderRT.anchorMax = new Vector2(1f, 1f);
        sliderRT.pivot = new Vector2(0.5f, 1f);
        sliderRT.sizeDelta = new Vector2(0f, 40f);
        sliderRT.anchoredPosition = new Vector2(0f, -46f);

        progressBar = sliderGO.AddComponent<Slider>();
        progressBar.minValue = 0f;
        progressBar.maxValue = 1f;
        progressBar.value = 0f;
        progressBar.interactable = false;
        progressBar.transition = Selectable.Transition.None;

        // Background track — 9-sliced pill frame matching the game's other UI (e.g. the XP bar),
        // falling back to a plain translucent bar if no sprite is assigned.
        GameObject bgTrack = new GameObject("Background");
        bgTrack.transform.SetParent(sliderGO.transform, false);
        RectTransform bgTrackRT = bgTrack.AddComponent<RectTransform>();
        StretchFull(bgTrackRT);

        progressBarBackground = bgTrack.AddComponent<Image>();
        if (progressBarTrackSprite != null)
        {
            progressBarBackground.sprite = progressBarTrackSprite;
            progressBarBackground.type = Image.Type.Sliced;
            progressBarBackground.color = Color.white;
        }
        else
        {
            progressBarBackground.color = new Color(1f, 1f, 1f, 0.08f);
        }

        // Fill area
        GameObject fillArea = new GameObject("Fill Area");
        fillArea.transform.SetParent(sliderGO.transform, false);
        RectTransform fillAreaRT = fillArea.AddComponent<RectTransform>();
        fillAreaRT.anchorMin = new Vector2(0f, 0f);
        fillAreaRT.anchorMax = new Vector2(1f, 1f);
        fillAreaRT.pivot = new Vector2(0.5f, 0.5f);
        fillAreaRT.offsetMin = new Vector2(4f, 4f);
        fillAreaRT.offsetMax = new Vector2(-4f, -4f);

        // Fill image — 9-sliced pill fill matching the game's other UI (e.g. the XP bar),
        // falling back to a plain accentColor-tinted bar if no sprite is assigned.
        GameObject fill = new GameObject("Fill");
        fill.transform.SetParent(fillArea.transform, false);
        RectTransform fillRT = fill.AddComponent<RectTransform>();
        fillRT.anchorMin = Vector2.zero;
        fillRT.anchorMax = Vector2.one;
        fillRT.pivot = new Vector2(0.5f, 0.5f);
        fillRT.offsetMin = Vector2.zero;
        fillRT.offsetMax = Vector2.zero;

        progressBarFill = fill.AddComponent<Image>();
        if (progressBarFillSprite != null)
        {
            progressBarFill.sprite = progressBarFillSprite;
            progressBarFill.type = Image.Type.Sliced;
            progressBarFill.pixelsPerUnitMultiplier = 6f;
            progressBarFill.color = Color.white;
        }
        else
        {
            progressBarFill.color = accentColor;
        }

        // Wire the slider
        progressBar.fillRect = fillRT;
        progressBar.targetGraphic = progressBarFill;
    }

    // ─────────────────────────────────────────────
    //  Spinner Dots Builder
    // ─────────────────────────────────────────────

    private void BuildSpinner(Transform parent)
    {
        GameObject spinnerGO = new GameObject("Spinner");
        spinnerGO.transform.SetParent(parent, false);
        spinnerRoot = spinnerGO.AddComponent<RectTransform>();
        spinnerRoot.anchorMin = new Vector2(0.5f, 0f);
        spinnerRoot.anchorMax = new Vector2(0.5f, 0f);
        spinnerRoot.pivot = new Vector2(0.5f, 0.5f);
        spinnerRoot.sizeDelta = new Vector2(80f, 20f);
        spinnerRoot.anchoredPosition = new Vector2(0f, 80f);

        spinnerDots = new Image[SPINNER_DOT_COUNT];
        float spacing = 24f;
        float startX = -(SPINNER_DOT_COUNT - 1) * spacing * 0.5f;

        for (int i = 0; i < SPINNER_DOT_COUNT; i++)
        {
            GameObject dotGO = new GameObject($"Dot_{i}");
            dotGO.transform.SetParent(spinnerGO.transform, false);
            RectTransform dotRT = dotGO.AddComponent<RectTransform>();
            dotRT.anchorMin = new Vector2(0.5f, 0.5f);
            dotRT.anchorMax = new Vector2(0.5f, 0.5f);
            dotRT.pivot = new Vector2(0.5f, 0.5f);
            dotRT.sizeDelta = new Vector2(10f, 10f);
            dotRT.anchoredPosition = new Vector2(startX + i * spacing, 0f);

            spinnerDots[i] = dotGO.AddComponent<Image>();
            spinnerDots[i].color = accentColor;
            spinnerDots[i].raycastTarget = false;
        }
    }

    // ─────────────────────────────────────────────
    //  Utility
    // ─────────────────────────────────────────────

    /// <summary>Stretches a RectTransform to fill its parent completely.</summary>
    private static void StretchFull(RectTransform rt)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
    }
}
