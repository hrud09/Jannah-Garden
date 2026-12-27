using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Gives every phone the best picture it can hold at a steady frame rate, with no player setting.
///
/// Android devices range from flagships to 2 GB budget phones. <see cref="DeviceGraphicsProfile"/> guesses a
/// starting <see cref="GraphicsLevel"/> from the GPU and memory, then <see cref="GraphicsLevelGovernor"/> moves it
/// from the measured frame rate and the phone's heat. This component measures, applies the level (render
/// scale, shadows, terrain grass, LOD bias, view distance) and remembers the last one that held.
///
/// It bootstraps itself (no scene object needed), only runs on mobile devices or when the "Mobile"
/// quality level is active (so the editor previews it), and restores every global setting it touched
/// when destroyed, so play mode in the editor never leaves the URP asset or QualitySettings modified.
/// </summary>
[DefaultExecutionOrder(200)]
public sealed class AdaptivePerformanceController : MonoBehaviour
{
    public static AdaptivePerformanceController Instance { get; private set; }

    public struct Settings
    {
        public float renderScale;
        public int maxShortSide;        // render-height cap: a 1440p phone gains little above ~1200 lines
        public int msaa;
        public float shadowDistance;    // 0 = main-light shadows off
        public int shadowResolution;
        public float detailDistance;    // terrain grass/flowers
        public float detailDensity;
        public float lodBias;
        public float terrainPixelError;
        public float viewDistanceScale; // MobileEnvironmentOptimizer cull bands / far plane / fog
        public int minimapInterval;
    }

    // Indexed by GraphicsLevel. Medium is the look the Mobile assets were tuned to before levels existed.
    // Low keeps a short real-time shadow until sun shade is baked into the ground.
    private static readonly Settings[] LevelSettings =
    {
        /* Ultra  */ new Settings { renderScale = 1f,    maxShortSide = 1260, msaa = 2, shadowDistance = 40f, shadowResolution = 2048, detailDistance = 70f, detailDensity = 0.9f,  lodBias = 1f,    terrainPixelError = 5f,  viewDistanceScale = 1.3f, minimapInterval = 2 },
        /* High   */ new Settings { renderScale = 0.85f, maxShortSide = 1080, msaa = 1, shadowDistance = 30f, shadowResolution = 1024, detailDistance = 55f, detailDensity = 0.75f, lodBias = 0.8f,  terrainPixelError = 8f,  viewDistanceScale = 1.1f, minimapInterval = 3 },
        /* Medium */ new Settings { renderScale = 0.75f, maxShortSide = 960,  msaa = 1, shadowDistance = 25f, shadowResolution = 1024, detailDistance = 45f, detailDensity = 0.6f,  lodBias = 0.6f,  terrainPixelError = 10f, viewDistanceScale = 1f,   minimapInterval = 3 },
        /* Low    */ new Settings { renderScale = 0.65f, maxShortSide = 756,  msaa = 1, shadowDistance = 12f, shadowResolution = 1024, detailDistance = 28f, detailDensity = 0.35f, lodBias = 0.45f, terrainPixelError = 20f, viewDistanceScale = 0.75f, minimapInterval = 5 },
        /* Lowest */ new Settings { renderScale = 0.55f, maxShortSide = 648,  msaa = 1, shadowDistance = 0f,  shadowResolution = 1024, detailDistance = 18f, detailDensity = 0.2f,  lodBias = 0.3f,  terrainPixelError = 32f, viewDistanceScale = 0.6f, minimapInterval = 6 },
    };

    private const string PrefStep = "perf.step.v2"; // old "perf.tier" numbers meant different levels

    private const float WarmupSeconds = 6f;       // skip scene load / shader warm-up / Addressables hitches
    private const float WindowSeconds = 2f;
    private const float CooldownSeconds = 4f;     // a render-scale change reallocates targets; let it settle
    private const float HitchSeconds = 0.25f;     // single long frames (GC, loading) are not sustained load
    private const int MaxHitchesPerWindow = 4;    // ...but several in a row are
    private const float ThermalPollSeconds = 5f;

    /// <summary>The level in use. Desktop and the PC quality level always run full quality.</summary>
    public static GraphicsLevel CurrentLevel => Instance != null ? Instance.governor.Current.Level : GraphicsLevel.Ultra;
    public static event System.Action LevelChanged;

    public float MeasuredFps { get; private set; }
    public int TargetFps => governor.Current.Fps;

    private GraphicsLevelGovernor governor;
    private float windowTime;
    private int windowFrames, windowHitches;
    private float warmupUntil;
    private float cooldownUntil;
    private float nextThermalPoll;
    private int thermalStatus;
#if UNITY_ANDROID && !UNITY_EDITOR
    private AndroidJavaObject powerManager;
    private bool thermalUnavailable;
#endif

    private readonly FrameTiming[] timings = new FrameTiming[1];
    private double gpuMsSum, cpuMsSum;
    private int timingSamples;

    // ---- originals, restored in OnDestroy
    private UniversalRenderPipelineAsset urp;
    private float origRenderScale, origShadowDistance;
    private int origMsaa, origShadowResolution, origTargetFps;
    private float origLodBias, origQualityShadowDistance;
    private float origQDetailDistance, origQDetailDensity, origQPixelError;
    private bool captured;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        if (Instance != null || !ShouldRun()) return;
        var go = new GameObject("[AdaptivePerformance]");
        DontDestroyOnLoad(go);
        go.AddComponent<AdaptivePerformanceController>();
    }

    private static bool ShouldRun()
    {
        if (Application.isMobilePlatform) return true;
        int level = QualitySettings.GetQualityLevel();
        string[] names = QualitySettings.names;
        return level >= 0 && level < names.Length && names[level] == "Mobile";
    }

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;

        urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        CaptureOriginals();

        UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoaded;

        DeviceGraphicsProfile.Choose(SystemInfo.graphicsDeviceName, SystemInfo.systemMemorySize, SystemInfo.processorCount,
            Application.platform == RuntimePlatform.Android, out GraphicsLevel start, out GraphicsLevel ceiling);
        int startIndex = PlayerPrefs.GetInt(PrefStep, GraphicsLevelGovernor.StartIndexOf(start));
#if UNITY_EDITOR
        if (!AdaptInEditor) { startIndex = GraphicsLevelGovernor.StartIndexOf(GraphicsLevel.Medium); ceiling = GraphicsLevel.Ultra; }
#endif
        governor = new GraphicsLevelGovernor(startIndex, ceiling);
        Debug.Log($"[AdaptivePerformance] {SystemInfo.graphicsDeviceName}, {SystemInfo.systemMemorySize} MB: start {governor.Current.Level} @ {governor.Current.Fps}, ceiling {ceiling}");

        ApplyCurrent();
        ResetWindow(WarmupSeconds);
    }

    private void OnDestroy()
    {
        if (Instance != this) return;
        Instance = null;
        UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoaded;
        RestoreOriginals();
#if UNITY_ANDROID && !UNITY_EDITOR
        powerManager?.Dispose();
#endif
    }

    private void OnSceneLoaded(UnityEngine.SceneManagement.Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode)
    {
        // Terrains, cameras and the environment optimizer are per scene: push the current tier onto the new ones.
        ApplySettings(LevelSettings[(int)governor.Current.Level]);
        ResetWindow(WarmupSeconds);
    }

    private void OnApplicationPause(bool paused)
    {
        if (!paused) ResetWindow(WarmupSeconds * 0.5f);
    }

    // Full-screen ads take focus without always pausing the player; their return is a burst of hitches.
    private void OnApplicationFocus(bool focused)
    {
        if (focused) ResetWindow(WarmupSeconds * 0.5f);
    }

    /// <summary>
    /// Known heavy moments whose frame rate says nothing about steady gameplay: the loading screen, the
    /// garden rebuilding from a save, a house ad on screen.
    /// </summary>
    private static bool IsTransientLoad()
    {
        LoadingScreenManager loading = LoadingScreenManager.Instance;
        if (loading != null && loading.IsLoading) return true;
        ItemPlacementManager placement = ItemPlacementManager.Instance;
        if (placement != null && placement.IsRebuildingGarden) return true;
        return HouseAdPresenter.IsShowing;
    }

    // ------------------------------------------------------------------ measurement

    private void ResetWindow(float extraDelay)
    {
        windowTime = 0f;
        windowFrames = 0;
        windowHitches = 0;
        gpuMsSum = cpuMsSum = 0;
        timingSamples = 0;
        warmupUntil = Time.unscaledTime + extraDelay;
    }

    /// <summary>
    /// Editor frame rates (unfocused Game view, editor overhead) say nothing about a phone, so in the editor
    /// the controller only applies the Medium level unless this is switched on.
    /// </summary>
    public static bool AdaptInEditor = false;

    private void Update()
    {
#if UNITY_EDITOR
        if (!AdaptInEditor) return;
#endif
        float now = Time.unscaledTime;

        if (IsTransientLoad())
        {
            ResetWindow(1f);
            return;
        }

        if (now < warmupUntil || now < cooldownUntil) return;

        float dt = Time.unscaledDeltaTime;
        if (dt <= 0f || (dt > HitchSeconds && ++windowHitches <= MaxHitchesPerWindow)) return;

        windowTime += dt;
        windowFrames++;
        SampleFrameTiming();

        if (windowTime < WindowSeconds) return;

        MeasuredFps = windowFrames / windowTime;
        double worstMs = timingSamples > 10 ? System.Math.Max(gpuMsSum, cpuMsSum) / timingSamples : 0;
        bool changed = governor.Evaluate(MeasuredFps, windowTime, worstMs, PollThermalStatus(now));
        if (PlayerPrefs.GetInt(PrefStep, -1) != governor.StableIndex)
        {
            PlayerPrefs.SetInt(PrefStep, governor.StableIndex);
            PlayerPrefs.Save();
        }
        if (changed)
        {
            Debug.Log($"[AdaptivePerformance] {MeasuredFps:0} FPS, thermal {thermalStatus}: now {governor.Current.Level} @ {governor.Current.Fps}{(governor.InTrial ? " (trial)" : "")}");
            ApplyCurrent();
        }
        ResetWindow(0f);
    }

    private void SampleFrameTiming()
    {
        if (!FrameTimingManager.IsFeatureEnabled()) return;
        FrameTimingManager.CaptureFrameTimings();
        if (FrameTimingManager.GetLatestTimings(1, timings) < 1) return;
        double gpu = timings[0].gpuFrameTime;
        double cpu = System.Math.Max(timings[0].cpuMainThreadFrameTime, timings[0].cpuRenderThreadFrameTime);
        if (gpu <= 0 || cpu <= 0) return;
        gpuMsSum += gpu;
        cpuMsSum += cpu;
        timingSamples++;
    }

    /// <summary>Android's own heat reading (API 29+); 0 = cool or unknown.</summary>
    private int PollThermalStatus(float now)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (thermalUnavailable || now < nextThermalPoll) return thermalStatus;
        nextThermalPoll = now + ThermalPollSeconds;
        try
        {
            if (powerManager == null)
            {
                using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                {
                    if (version.GetStatic<int>("SDK_INT") < 29) { thermalUnavailable = true; return 0; }
                }
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                {
                    powerManager = activity.Call<AndroidJavaObject>("getSystemService", "power");
                }
            }
            thermalStatus = powerManager.Call<int>("getCurrentThermalStatus");
        }
        catch (System.Exception e)
        {
            thermalUnavailable = true;
            thermalStatus = 0;
            Debug.LogWarning("[AdaptivePerformance] No thermal reading: " + e.Message);
        }
#endif
        return thermalStatus;
    }

    // ------------------------------------------------------------------ applying levels

    private void ApplyCurrent()
    {
        ApplySettings(LevelSettings[(int)governor.Current.Level]);
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = governor.Current.Fps;
        cooldownUntil = Time.unscaledTime + CooldownSeconds;
        LevelChanged?.Invoke();
    }

    private void ApplySettings(Settings t)
    {
        if (urp != null)
        {
            int shortSide = Mathf.Max(1, Mathf.Min(Screen.width, Screen.height));
            urp.renderScale = Mathf.Min(t.renderScale, (float)t.maxShortSide / shortSide);
            urp.msaaSampleCount = t.msaa;
            urp.shadowDistance = t.shadowDistance;
            urp.mainLightShadowmapResolution = t.shadowResolution;
        }

        QualitySettings.lodBias = t.lodBias;
        QualitySettings.terrainDetailDistance = t.detailDistance;
        QualitySettings.terrainDetailDensityScale = t.detailDensity;
        QualitySettings.terrainPixelError = t.terrainPixelError;

        // The Mobile quality level overrides the terrains' own pixel error / detail distance / density
        // (terrainQualityOverrides), so the QualitySettings values above are what the terrains use.

        // Main-light shadows: shadow distance 0 stops URP drawing casters, but turning the camera's shadow
        // rendering off also skips the shadow-map pass and its render-target switch entirely.
        Camera main = Camera.main;
        if (main != null)
        {
            var data = main.GetComponent<UniversalAdditionalCameraData>();
            if (data != null) data.renderShadows = t.shadowDistance > 0f;
        }

        var optimizer = FindFirstObjectByType<MobileEnvironmentOptimizer>();
        if (optimizer != null)
        {
            optimizer.SetDistanceScale(t.viewDistanceScale);
            optimizer.minimapRenderInterval = t.minimapInterval;
        }

        // GPU-instanced scenery (Spring Isles dressing) follows the same view-distance level.
        InstancedSceneryRenderer.GlobalDistanceScale = t.viewDistanceScale;
    }

    private void CaptureOriginals()
    {
        if (urp != null)
        {
            origRenderScale = urp.renderScale;
            origShadowDistance = urp.shadowDistance;
            origMsaa = urp.msaaSampleCount;
            origShadowResolution = urp.mainLightShadowmapResolution;
        }
        origTargetFps = Application.targetFrameRate;
        origLodBias = QualitySettings.lodBias;
        origQualityShadowDistance = QualitySettings.shadowDistance;
        origQDetailDistance = QualitySettings.terrainDetailDistance;
        origQDetailDensity = QualitySettings.terrainDetailDensityScale;
        origQPixelError = QualitySettings.terrainPixelError;
        captured = true;
    }

    private void RestoreOriginals()
    {
        if (!captured) return;
        if (urp != null)
        {
            urp.renderScale = origRenderScale;
            urp.shadowDistance = origShadowDistance;
            urp.msaaSampleCount = origMsaa;
            urp.mainLightShadowmapResolution = origShadowResolution;
        }
        QualitySettings.lodBias = origLodBias;
        QualitySettings.shadowDistance = origQualityShadowDistance;
        QualitySettings.terrainDetailDistance = origQDetailDistance;
        QualitySettings.terrainDetailDensityScale = origQDetailDensity;
        QualitySettings.terrainPixelError = origQPixelError;
        Application.targetFrameRate = origTargetFps;
    }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    /// <summary>Debug hook: preview a level (e.g. from an MCP script).</summary>
    public void ForceLevel(GraphicsLevel level)
    {
        governor.Force(GraphicsLevelGovernor.StartIndexOf(level));
        ApplyCurrent();
    }
#endif
}
