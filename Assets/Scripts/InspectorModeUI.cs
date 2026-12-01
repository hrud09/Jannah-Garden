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
        // AnimalRider can be added after this UI starts, so read the movement state directly.
        if (toggleButton != null)
            toggleButton.interactable = playerMovement != null && !playerMovement.IsMounted;
    }

    // ─── Toggle Button ───────────────────────────────────────────────

    private void OnToggleClicked()
    {
        if (playerMovement == null || playerMovement.IsMounted) return;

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
        if (toggleButtonText != null)
        {
            LocalizedRendering.SetText(toggleButtonText, LocalizationManager.Instance.Get(
                isInspectorMode ? "interaction.inspector_mode_on" : "interaction.inspector_mode_off"));
        }

        // Show/hide active mode label
        if (activeModeLabel != null)
        {
            UIToggleMotion.SetActive(activeModeLabel, isInspectorMode, 0f, new Vector2(0f, -14f));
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
