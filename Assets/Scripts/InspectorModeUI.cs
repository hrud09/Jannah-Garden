using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

/// <summary>
/// UI controller for the Inspector Mode toggle button.
/// Attach this to any GameObject in the Outer Garden canvas.
/// 
/// Assign the toggle button in the inspector. Optionally assign:
/// - Up/Down buttons for mobile vertical movement
/// - A label to display "INSPECTOR MODE" when active
/// - A PlayerMovement reference (auto-finds if null)
/// </summary>
public class InspectorModeUI : MonoBehaviour
{
    [Header("Required")]
    [Tooltip("The button that toggles Inspector Mode on/off.")]
    public Button toggleButton;

    [Header("Button Visuals")]
    [Tooltip("TMP label on the toggle button. TMP rather than UI.Text so the label goes through " +
             "LocalizedRendering and shapes correctly in Bengali, Arabic and Urdu.")]
    public TMP_Text toggleButtonText;
    [Tooltip("Label shown when Inspector Mode is active (e.g. a floating 'INSPECTOR MODE' text). Hidden when inactive.")]
    public GameObject activeModeLabel;

    [Header("Optional — Mobile Vertical Controls")]
    [Tooltip("Hold to fly up in Inspector Mode. Hidden when not in Inspector Mode.")]
    public Button flyUpButton;
    [Tooltip("Hold to fly down in Inspector Mode. Hidden when not in Inspector Mode.")]
    public Button flyDownButton;

    [Header("Player Reference (Auto-detected)")]
    [Tooltip("Reference to the PlayerMovement component. Auto-detected if null.")]
    public IdyllicFantasyNature.PlayerMovement playerMovement;

    // Camera reference for pitch unlock
    private IdyllicFantasyNature.CameraMovement _cameraMovement;

    // What the UI is currently showing, so Update can re-sync if PlayerMovement.Start ran first
    // (script order is undefined, and in a flight-only scene the mode is set there).
    private bool _shownMode;

    // The toggle was hidden because the player is in the Zikir zone; re-shown on leaving it.
    private bool _hiddenForZikir;

    private void Start()
    {
        // Auto-find PlayerMovement if not assigned
        if (playerMovement == null)
        {
            playerMovement = FindObjectOfType<IdyllicFantasyNature.PlayerMovement>();
        }

        if (playerMovement == null)
        {
            Debug.LogWarning("[InspectorModeUI] PlayerMovement not found in scene. Inspector Mode button will not work.");
        }

        // Auto-find CameraMovement
        _cameraMovement = FindObjectOfType<IdyllicFantasyNature.CameraMovement>();

        // Setup toggle button
        if (toggleButton != null)
        {
            toggleButton.onClick.AddListener(OnToggleClicked);
        }

        // Setup vertical control buttons (mobile)
        SetupVerticalButton(flyUpButton, 1f);
        SetupVerticalButton(flyDownButton, -1f);

        // Subscribe to mode changes for UI updates
        if (playerMovement != null)
        {
            playerMovement.OnInspectorModeChanged += OnModeChanged;
        }

        // Initialize UI state
        UpdateUI(playerMovement != null && playerMovement.IsInspectorMode);
    }

    private void OnDestroy()
    {
        if (playerMovement != null)
        {
            playerMovement.OnInspectorModeChanged -= OnModeChanged;
        }
    }

    private void Update()
    {
        if (playerMovement == null) return;

        if (TravelHudMode.InZikirZone)
        {
            // No inspector mode in the Zikir experience zone: drop out of it and hide the toggle.
            if (playerMovement.IsInspectorMode && !playerMovement.IsInspectorModeLocked)
                playerMovement.ExitInspectorMode();
            if (toggleButton != null && toggleButton.gameObject.activeSelf)
                toggleButton.gameObject.SetActive(false);
            _hiddenForZikir = true;
        }
        else if (playerMovement.IsInspectorModeLocked)
        {
            // Flight-only scene: the player never walks, so there is nothing to toggle.
            if (toggleButton != null && toggleButton.gameObject.activeSelf)
                toggleButton.gameObject.SetActive(false);
        }
        else if (toggleButton != null)
        {
            // Back from the Zikir zone: bring the toggle back.
            if (_hiddenForZikir) { toggleButton.gameObject.SetActive(true); _hiddenForZikir = false; }

            // AnimalRider can be added after this UI starts, so read the movement state directly.
            toggleButton.interactable = !playerMovement.IsMounted;
        }

        // Catch a mode set before this UI subscribed.
        if (playerMovement.IsInspectorMode != _shownMode)
            UpdateUI(playerMovement.IsInspectorMode);
    }

    // ─── Toggle Button ───────────────────────────────────────────────

    private void OnToggleClicked()
    {
        if (playerMovement == null || playerMovement.IsMounted) return;
        if (TravelHudMode.InZikirZone) return; // Not available in the Zikir zone.

        playerMovement.ToggleInspectorMode();
    }

    // ─── Mode Changed Callback ───────────────────────────────────────

    private void OnModeChanged(bool isInspectorMode)
    {
        GameEvents.InspectorModeToggled(isInspectorMode);
        UpdateUI(isInspectorMode);

        // Unlock/lock camera pitch
        if (_cameraMovement != null)
        {
            _cameraMovement.unlockFullPitch = isInspectorMode;
        }
    }

    // ─── UI State Updates ────────────────────────────────────────────

    private void UpdateUI(bool isInspectorMode)
    {
        _shownMode = isInspectorMode;

        if (toggleButtonText != null)
        {
            LocalizedRendering.SetText(toggleButtonText, LocalizationManager.Instance.Get(
                isInspectorMode ? "interaction.inspector_mode_on" : "interaction.inspector_mode_off"));
        }

        // Show/hide active mode label. In a flight-only scene it would never turn off, so it is
        // just clutter there and stays hidden.
        bool locked = playerMovement != null && playerMovement.IsInspectorModeLocked;
        if (activeModeLabel != null)
        {
            UIToggleMotion.SetActive(activeModeLabel, isInspectorMode && !locked, 0f, new Vector2(0f, -14f));
        }

        // Show/hide vertical control buttons: up rises into place, down drops into place, a beat apart.
        if (flyUpButton != null)
        {
            UIToggleMotion.SetActive(flyUpButton.gameObject, isInspectorMode, 0.05f, new Vector2(0f, -40f));
        }
        if (flyDownButton != null)
        {
            UIToggleMotion.SetActive(flyDownButton.gameObject, isInspectorMode, 0.1f, new Vector2(0f, 40f));
        }
    }

    // ─── Vertical Button Helpers (Hold to move up/down) ──────────────

    private void SetupVerticalButton(Button button, float direction)
    {
        if (button == null) return;

        // Hide by default
        button.gameObject.SetActive(false);

        // Add EventTrigger for hold-to-move behavior
        EventTrigger trigger = button.gameObject.GetComponent<EventTrigger>();
        if (trigger == null)
        {
            trigger = button.gameObject.AddComponent<EventTrigger>();
        }

        // PointerDown → start moving
        EventTrigger.Entry pointerDown = new EventTrigger.Entry();
        pointerDown.eventID = EventTriggerType.PointerDown;
        pointerDown.callback.AddListener((data) =>
        {
            if (playerMovement != null)
            {
                playerMovement.SetInspectorVerticalInput(direction);
            }
        });
        trigger.triggers.Add(pointerDown);

        // PointerUp → stop moving
        EventTrigger.Entry pointerUp = new EventTrigger.Entry();
        pointerUp.eventID = EventTriggerType.PointerUp;
        pointerUp.callback.AddListener((data) =>
        {
            if (playerMovement != null)
            {
                playerMovement.SetInspectorVerticalInput(0f);
            }
        });
        trigger.triggers.Add(pointerUp);

        // PointerExit → stop moving (safety)
        EventTrigger.Entry pointerExit = new EventTrigger.Entry();
        pointerExit.eventID = EventTriggerType.PointerExit;
        pointerExit.callback.AddListener((data) =>
        {
            if (playerMovement != null)
            {
                playerMovement.SetInspectorVerticalInput(0f);
            }
        });
        trigger.triggers.Add(pointerExit);
    }
}
