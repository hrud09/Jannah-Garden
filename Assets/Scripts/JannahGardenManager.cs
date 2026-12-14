using UnityEngine;
using UnityEngine.UI;
using UnityEngine.SceneManagement;
using UnityEngine.Serialization;
using FlutterIntegration;

public class JannahGardenManager : MonoBehaviour
{
    public static JannahGardenManager Instance { get; private set; }

    [Header("Exit System")]
    [Tooltip("Reference to the exit confirmation UI panel GameObject.")]
    [SerializeField] private GameObject exitConfirmationPanel;

    [Tooltip("Button in the confirmation panel that leaves the game and returns the player to the Amal app.")]
    [FormerlySerializedAs("quitButton")]
    [SerializeField] private Button exitToAppButton;

    [Tooltip("Button in the confirmation panel that loads the Outer Garden scene.")]
    [SerializeField] private Button outerGardenButton;

    [Tooltip("Optional button to dismiss/close the exit confirmation panel.")]
    [SerializeField] private Button cancelButton;

    [Tooltip("Name of the scene to load when navigating to Outer Garden.")]
    [SerializeField] private string outerGardenSceneName = "Outer Garden";

    [Header("Debug")]
    [Tooltip("Debug mode: the Noor Coin balance starts at DebugNoorCoinsAmount (1,000,000) and Flutter balance pushes are ignored. Read from anywhere via JannahGardenManager.IsDebugMode. Turn OFF for release builds.")]
    public bool isDebugMode = false;

    /// <summary>Noor Coin balance given to the player while <see cref="IsDebugMode"/> is on.</summary>
    public const int DebugNoorCoinsAmount = 1_000_000;

    /// <summary>
    /// Global debug switch, readable from any script. Static so it keeps its value after this
    /// scene-specific manager is destroyed (e.g. in Outer Garden). Set from <see cref="isDebugMode"/>.
    /// </summary>
    public static bool IsDebugMode { get; private set; }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        // Scene-specific manager only inside JannahGarden scene; no DontDestroyOnLoad used

        ApplyDebugMode();
    }

#if UNITY_EDITOR
    // Lets the checkbox be flipped live in the Inspector during play mode.
    private void OnValidate()
    {
        if (Application.isPlaying && Instance == this)
        {
            ApplyDebugMode();
        }
    }
#endif

    /// <summary>
    /// Publishes <see cref="isDebugMode"/> to the static flag and, when it is on, tops the coin balance
    /// up to <see cref="DebugNoorCoinsAmount"/>. NoorCoinManager may already be running (it lives across
    /// scenes), so it is pushed here too; one that starts later reads <see cref="IsDebugMode"/> itself.
    /// </summary>
    private void ApplyDebugMode()
    {
        IsDebugMode = isDebugMode;

        if (IsDebugMode && NoorCoinManager.Instance != null)
        {
            NoorCoinManager.Instance.ApplyDebugBalance();
        }
    }

    // Runs before the first scene loads, so the cap applies to every scene -
    // including when a scene is opened directly - without depending on this
    // manager's GameObject being present in it.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void ConfigureFrameRate()
    {
        // vSync takes precedence over targetFrameRate; leaving it on makes
        // Unity ignore the target and cap to the display's refresh rate.
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = 60;
    }

    private void Start()
    {
        EnsureGameOnboardingManager();
        SetupExitSystem();
    }

    /// <summary>
    /// Adds a GameOnboardingManager only when the scene has none. It is a scene-wide singleton, so
    /// checking this GameObject alone is not enough: with one already placed in the scene, AddComponent
    /// would run the new component's Awake, which hits the duplicate guard and rejects it.
    ///
    /// This fallback instance has none of its UI references wired (dimOverlay/instructionPanel/
    /// primaryActionButton/gated buttons), so onboarding UI will silently no-op if it is ever the one
    /// created - it exists only as a safety net for a corrupted/missing scene state. The properly-wired
    /// "Game Onboarding Manager" GameObject placed in the scene is what actually drives onboarding.
    /// </summary>
    private void EnsureGameOnboardingManager()
    {
        if (GameOnboardingManager.Instance != null)
        {
            return;
        }

        // Instance is only assigned from Awake, so a manager sitting under a disabled
        // parent has not registered yet - include inactive objects in the search.
        if (FindFirstObjectByType<GameOnboardingManager>(FindObjectsInactive.Include) != null)
        {
            return;
        }

        gameObject.AddComponent<GameOnboardingManager>();
    }

    private void SetupExitSystem()
    {
        if (exitToAppButton != null)
        {
            exitToAppButton.onClick.AddListener(ExitToApp);
        }

        if (outerGardenButton != null)
        {
            outerGardenButton.onClick.AddListener(LoadOuterGarden);
        }

        if (cancelButton != null)
        {
            cancelButton.onClick.AddListener(CloseExitConfirmationPanel);
        }
    }

    /// <summary>
    /// Opens the exit confirmation panel with options to quit or go to Outer Garden.
    /// </summary>
    public void OpenExitConfirmationPanel()
    {
        if (exitConfirmationPanel != null)
        {
            exitConfirmationPanel.SetActive(true);
        }
        else
        {
            Debug.LogWarning("[JannahGardenManager] Exit confirmation panel reference is null.", this);
        }
    }

    /// <summary>
    /// Closes/hides the exit confirmation panel.
    /// </summary>
    public void CloseExitConfirmationPanel()
    {
        if (exitConfirmationPanel != null)
        {
            exitConfirmationPanel.SetActive(false);
        }
    }

    /// <summary>
    /// Leaves the game and hands the player back to the Amal app.
    ///
    /// Deliberately NOT <c>Application.Quit()</c>: the game runs embedded in the Flutter host via
    /// flutter_embed_unity, so quitting the player tears down the whole process and closes the app with
    /// it. Only Flutter can dismiss the Unity widget, so we ask it to — see
    /// <see cref="FlutterCommands.RequestExitGame"/> and flutter_bridge_guide.md.
    ///
    /// Nothing is saved here on purpose: pausing Unity (which is what Flutter does when the widget goes
    /// away) fires OnApplicationPause on the managers that own persistent state, and they save there.
    /// </summary>
    public void ExitToApp()
    {
        Debug.Log("[JannahGardenManager] Asking Flutter to close the game and return to the app...");

        CloseExitConfirmationPanel();

        if (FlutterBridge.Instance != null)
        {
            FlutterBridge.Instance.SendMessageToFlutterApp(
                FlutterCommands.RequestExitGame,
                new ExitGameRequestPayload { source = "exit_panel" });
            return;
        }

        Debug.LogWarning("[JannahGardenManager] No FlutterBridge — cannot return to the app.");
        if (ToastMessageManager.Instance != null)
        {
            ToastMessageManager.Instance.ShowToast(LocalizationManager.Instance.Get("garden.use_back_button"));
        }
    }

    /// <summary>
    /// Loads the Outer Garden scene via LoadingScreenManager if available, or directly.
    /// </summary>
    public void LoadOuterGarden()
    {
        Debug.Log($"[JannahGardenManager] Loading Outer Garden scene '{outerGardenSceneName}'...");

        // Nothing in Outer Garden uses a shop prefab, and that scene is a ~150 MB remote bundle on its
        // own — carrying the garden's cached item prefabs across is pure overhead at the exact moment
        // the process is at its peak. Everything here is about to be destroyed by the Single-mode
        // load, so release the lot rather than sparing what is currently placed.
        if (MemoryPressureResponder.Instance != null)
        {
            MemoryPressureResponder.Instance.ReleaseAllItemPrefabsForSceneExit();
        }

        if (LoadingScreenManager.Instance != null)
        {
            LoadingScreenManager.Instance.LoadScene(outerGardenSceneName);
        }
        else
        {
            // Fallback path hit when LoadingScreenManager hasn't bootstrapped (e.g. Play Mode
            // started directly from this scene, skipping Init Scene). Outer Garden is a
            // regular Build Settings scene, so a plain scene load works here too.
            SceneManager.LoadScene(outerGardenSceneName, LoadSceneMode.Single);
        }
    }

    private void OnDestroy()
    {
        if (Instance == this)
        {
            Instance = null;
        }

        if (exitToAppButton != null)
        {
            exitToAppButton.onClick.RemoveListener(ExitToApp);
        }

        if (outerGardenButton != null)
        {
            outerGardenButton.onClick.RemoveListener(LoadOuterGarden);
        }

        if (cancelButton != null)
        {
            cancelButton.onClick.RemoveListener(CloseExitConfirmationPanel);
        }
    }
}
