using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// The kind of thing the crosshair is resting on. Each kind gets its own on-screen button, so the
/// prompt reads "open" in front of a treasure box and "answer" in front of an orb instead of one
/// button meaning three different things.
/// </summary>
public enum InteractionTargetType
{
    None,
    TreasureBox,
    QuestionOrb,
    PlacedItem,
    Rideable
}

public class PlayersInteractionManager : MonoBehaviour
{
    public static PlayersInteractionManager Instance { get; private set; }

    [Header("Interaction Settings")]
    [Tooltip("Maximum distance at which the player can look at and interact with the treasure box.")]
    public float maxInteractionDistance = 10f;

    [Tooltip("Optional crosshair RectTransform to project raycast from. If null, projects from the screen center.")]
    public RectTransform crosshairRect;

    [Tooltip("Physics layers to include in the raycast check.")]
    public LayerMask interactionLayerMask = ~0; // Default to everything

    [Header("Placed Item Management")]
    [Tooltip("Let the player look at something they have placed and choose to move it or return it to " +
             "the Asset Store.")]
    public bool allowPlacedItemManagement = true;

    [Tooltip("Layers to search for placed items. Separate from the mask above because placed assets sit " +
             "on the default layer, not the treasure box / orb layers.")]
    public LayerMask placedItemLayerMask = ~0;

    [Header("Interaction Buttons")]
    [Tooltip("Shown while looking at a treasure box. Opens the box.")]
    public Button treasureBoxInteractButton;

    [Tooltip("Shown while looking at a question mark orb. Opens the quiz.")]
    public Button orbInteractButton;

    [Tooltip("Shown while looking at an asset the player has placed. Opens the move / return options.")]
    public Button placedItemInteractButton;

    [Tooltip("Used for any target kind left without a button of its own above. A scene wired to this one " +
             "button behaves exactly as it did before the per-kind buttons existed.")]
    public Button itemInteractButton;

    [Header("Riding")]
    [Tooltip("Offer to ride the camels (and any other GrazingAnimal marked rideable) when the player is " +
             "close to one and facing it.")]
    public bool allowRiding = true;

    [Tooltip("Shown near a rideable animal. Climbs on. Left empty, one is copied from the other " +
             "interaction buttons at start so it matches them.")]
    public Button rideInteractButton;

    [Tooltip("Shows Land while flying and Dismount after touchdown. Left empty, one is copied from the " +
             "other interaction buttons at start and placed just above them.")]
    public Button dismountButton;

    [Tooltip("Shown beside Dismount while riding. Watch an ad, then the animal tours the garden roads and the " +
             "jungle on its own for a few minutes; pressed again, stops the tour. Left empty, one is copied " +
             "from the ad-carrying interaction button at start.")]
    public Button autoTravelButton;

    [Tooltip("Shown beside Dismount/Auto Travel while riding a Pegasus. Watch an ad to fly to Cloud Blossom Island, " +
             "then tap again to return to Jannah Garden. Left empty, copied from the ad template button.")]
    public Button cloudTravelButton;

    [Tooltip("Shown beside Dhikr Zones while on a Dhikr zone. Walks the player to the Pegasus, climbs on and flies " +
             "home. Left empty, one is copied from the other interaction buttons at start.")]
    public Button gardenReturnButton;

    [Tooltip("How far the riding row (Dismount + Jannah Garden) drops while on the cloud zone, " +
             "so it doesn't block the view (canvas units). 0 or less = one button height.")]
    public float cloudReturnButtonDrop = 0f;

    /// <summary>The cloud-travel button opens the zone picker everywhere, so it reads "Dhikr Zones" in the garden too.</summary>
    private static string CloudZoneLabel => ExitDhikrLabel;

    /// <summary>The cloud-travel button's label on the Dhikr zone, where it opens the zone picker (other zones + Return to Garden).</summary>
    private static string ExitDhikrLabel => LocalizationManager.Tr("dhikr_zone.zones_button", "dhikr zones");

    [Tooltip("Gap between the riding buttons in their row (canvas units).")]
    public float rideButtonSpacing = 24f;

    public TreasureBox currentTargetBox = null;
    public QuestionMarkOrb currentTargetOrb = null;
    public PlaceableItem currentTargetPlaceable = null;
    public GrazingAnimal currentTargetAnimal = null;
    private AnimalRider rider;
    private Camera mainCam;

    private bool isInteracting = false;

    /// <summary>
    /// What the crosshair is on right now. A treasure box standing in front of a tree is still what the
    /// player means, so the order here is the priority order the raycasts already use.
    /// </summary>
    public InteractionTargetType CurrentTargetType
    {
        get
        {
            if (currentTargetBox != null) return InteractionTargetType.TreasureBox;
            if (currentTargetOrb != null) return InteractionTargetType.QuestionOrb;
            if (currentTargetPlaceable != null) return InteractionTargetType.PlacedItem;
            if (currentTargetAnimal != null) return InteractionTargetType.Rideable;
            return InteractionTargetType.None;
        }
    }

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
        mainCam = Camera.main;
        if (mainCam == null)
        {
            Debug.LogWarning("[PlayersInteractionManager] Main Camera not found. Please tag your camera as 'MainCamera'.");
        }

        // Every button starts hidden and knows the single thing it does. The shared button is the odd
        // one out: it has to work out at click time which of the three it is standing in for.
        RegisterButton(treasureBoxInteractButton, OnTreasureBoxButtonClicked);
        RegisterButton(orbInteractButton, OnOrbButtonClicked);
        RegisterButton(placedItemInteractButton, OnPlacedItemButtonClicked);
        RegisterButton(itemInteractButton, OnSharedButtonClicked);

        EnsureRideButtons();
        RegisterButton(rideInteractButton, OnRideButtonClicked);
        RegisterButton(dismountButton, OnLandOrDismountButtonClicked);
        RegisterButton(autoTravelButton, OnAutoTravelButtonClicked);
        RegisterButton(cloudTravelButton, OnCloudTravelButtonClicked);
        RegisterButton(gardenReturnButton, ReturnToGarden);

        EnsurePlacedItemActionsUI();
        LocalizationManager.OnLocaleChanged += OnLocaleChangedRefreshLabels;
    }

    private void OnDestroy()
    {
        LocalizationManager.OnLocaleChanged -= OnLocaleChangedRefreshLabels;
        UnregisterButton(treasureBoxInteractButton, OnTreasureBoxButtonClicked);
        UnregisterButton(orbInteractButton, OnOrbButtonClicked);
        UnregisterButton(placedItemInteractButton, OnPlacedItemButtonClicked);
        UnregisterButton(itemInteractButton, OnSharedButtonClicked);
        UnregisterButton(rideInteractButton, OnRideButtonClicked);
        UnregisterButton(dismountButton, OnLandOrDismountButtonClicked);
        UnregisterButton(autoTravelButton, OnAutoTravelButtonClicked);
        UnregisterButton(cloudTravelButton, OnCloudTravelButtonClicked);
        UnregisterButton(gardenReturnButton, ReturnToGarden);

        if (Instance == this) Instance = null;
    }

    /// <summary>
    /// Hides a button and hooks up what it does. Assigning the same button to two fields — the shared
    /// button also left in the treasure box slot, say — would otherwise fire its interaction twice.
    /// </summary>
    private void RegisterButton(Button button, UnityAction handler)
    {
        if (button == null) return;

        button.gameObject.SetActive(false);
        button.onClick.RemoveListener(handler);
        button.onClick.AddListener(handler);
    }

    private void UnregisterButton(Button button, UnityAction handler)
    {
        if (button == null) return;
        button.onClick.RemoveListener(handler);
    }

    /// <summary>
    /// Makes sure something in the scene can show the relocate / return options. The UI builds itself
    /// when it has no references, so adding the component is all it takes — but a designed panel already
    /// placed in the scene wins, exactly like <c>JannahGardenManager</c> does with the tutorial.
    /// </summary>
    private void EnsurePlacedItemActionsUI()
    {
        if (!allowPlacedItemManagement) return;
        if (PlacedItemActionsUI.Instance != null) return;

        // Instance is only assigned from Awake, so one sitting under a disabled parent has not
        // registered yet — include inactive objects in the search before adding another.
        if (FindFirstObjectByType<PlacedItemActionsUI>(FindObjectsInactive.Include) != null) return;

        gameObject.AddComponent<PlacedItemActionsUI>();
    }

    // ─── Button handlers ──────────────────────────────────────────────────────

    private void OnTreasureBoxButtonClicked() => BeginInteraction(InteractionTargetType.TreasureBox);

    private void OnOrbButtonClicked() => BeginInteraction(InteractionTargetType.QuestionOrb);

    private void OnPlacedItemButtonClicked() => BeginInteraction(CurrentTargetType);

    /// <summary>The fallback button, standing in for whichever kind has no button of its own.</summary>
    private void OnSharedButtonClicked() => BeginInteraction(CurrentTargetType);

    private void OnRideButtonClicked() => BeginInteraction(InteractionTargetType.Rideable);

    private void OnLandOrDismountButtonClicked()
    {
        if (rider == null || !rider.IsRiding || rider.IsTransitioning) return;
        if (rider.IsFlying) rider.Land();
        else rider.Dismount();
    }

    /// <summary>
    /// Auto Travel: while a tour runs, stops it. Otherwise asks for an ad (it is a paid-for extra), then
    /// plans the tour from where the animal stands and hands it the reins.
    /// </summary>
    private void OnAutoTravelButtonClicked()
    {
        if (rider == null || !rider.IsRiding) return;
        RideAutoTravel travel = RideAutoTravel.GetOrCreate(rider);

        if (travel.IsTravelling)
        {
            travel.Stop();
            return;
        }

        GrazingAnimal animal = rider.Mount;
        int minutes = Mathf.Max(1, Mathf.RoundToInt(travel.duration / 60f));

        void StartTour()
        {
            if (rider == null || !rider.IsRiding) return;
            if (JungleOrbRun.Instance != null) JungleOrbRun.Instance.Cancel();
            if (travel.Begin(rider))
                RideFeatures.Toast(RideFeatures.Loc("auto_travel.started"), ToastTone.Success);
            else
                RideFeatures.Toast(RideFeatures.Loc("auto_travel.no_route"), ToastTone.Warning);
        }

        RidePromptPanel panel = RidePromptPanel.Instance;
        if (panel == null)
        {
            RideAdGate.ShowAd(earned => { if (earned) StartTour(); });
            return;
        }

        panel.Show(
            RideFeatures.Loc("auto_travel.title"),
            RideFeatures.Loc(animal != null && animal.canFly ? "auto_travel.body_fly" : "auto_travel.body", minutes),
            RideFeatures.Loc("auto_travel.note"),
            RideFeatures.Instance != null ? RideFeatures.Instance.IconFor(animal) : null,
            RideFeatures.Loc("ride.watch_ad"), true,
            () => RideAdGate.ShowAd(earned =>
            {
                if (earned) StartTour();
                else RideFeatures.Toast(RideFeatures.Loc("ride.ad_failed"), ToastTone.Warning);
            }),
            null, null,
            null);
    }

    private static void ToastPegasusOutOfReach() =>
        RideFeatures.Toast(LocalizationManager.Tr("dhikr_zone.reach_pegasus_failed", "Could not reach your Pegasus. Try again."), ToastTone.Warning);

    /// <summary>From a Dhikr zone back to Jannah Garden: on foot, the player walks to the Pegasus and climbs on first.</summary>
    private void ReturnToGarden()
    {
        CloudIslandTravel travel = rider != null ? rider.GetComponent<CloudIslandTravel>() : null;
        if (travel == null || !travel.IsOnCloud || travel.IsWalkingToPegasus) return;
        if (!travel.ReturnToGardenFromAnywhere(rider)) ToastPegasusOutOfReach();
    }

    private void OnCloudTravelButtonClicked()
    {
        if (rider == null || rider.IsTransitioning) return;

        // On a Dhikr zone the button opens the same picker, with the zone the player is in locked and a
        // Return to Garden card. Both work from anywhere: walking, the player is brought back to the parked
        // Pegasus and climbs on first.
        CloudIslandTravel zoneTravel = rider.GetComponent<CloudIslandTravel>();
        if (zoneTravel != null && zoneTravel.IsOnCloud)
        {
            void WatchAdThenSwitch(CloudIslandTravel.Zone zone) => RideAdGate.ShowAd(earned =>
            {
                if (!earned) { RideFeatures.Toast(RideFeatures.Loc("ride.ad_failed"), ToastTone.Warning); return; }
                if (rider == null || !zoneTravel.IsOnCloud) return;
                string name = CloudIslandTravel.NameOf(zone);
                if (zoneTravel.TravelFromZone(rider, zone))
                    RideFeatures.Toast(LocalizationManager.Tr("dhikr_zone.flying_toast", "Flying to {0}!", name), ToastTone.Success);
                else
                    ToastPegasusOutOfReach();
            });

            DhikrZonePickerPanel zonePicker = DhikrZonePickerPanel.Instance;
            if (zonePicker != null) zonePicker.Show(WatchAdThenSwitch, null, CloudIslandTravel.ActiveZone, ReturnToGarden);
            else ReturnToGarden();
            return;
        }

        if (!rider.IsRiding) return;
        if (rider.Mount == null || !rider.Mount.canFly) return;

        CloudIslandTravel cloudTravel = CloudIslandTravel.GetOrCreate(rider);
        if (cloudTravel == null || cloudTravel.IsInTransit) return;

        if (cloudTravel.IsOnCloud)
        {
            cloudTravel.FlyToGarden(rider);
            return;
        }

        void StartCloudFlight(CloudIslandTravel.Zone zone)
        {
            if (rider == null || !rider.IsRiding) return;
            string name = CloudIslandTravel.NameOf(zone);
            if (cloudTravel.FlyToCloud(rider, zone))
                RideFeatures.Toast(LocalizationManager.Tr("dhikr_zone.flying_toast", "Flying to {0}!", name), ToastTone.Success);
            else
                RideFeatures.Toast(LocalizationManager.Tr("dhikr_zone.not_found_toast", "Could not find {0}.", name), ToastTone.Warning);
        }

        void WatchAdThenFly(CloudIslandTravel.Zone zone) => RideAdGate.ShowAd(earned =>
        {
            if (earned) StartCloudFlight(zone);
            else RideFeatures.Toast(RideFeatures.Loc("ride.ad_failed"), ToastTone.Warning);
        });

        // One card per zone (DhikrZoneCatalog); each card's button watches an ad, then flies there.
        DhikrZonePickerPanel picker = DhikrZonePickerPanel.Instance;
        if (picker != null)
        {
            picker.Show(WatchAdThenFly);
            return;
        }

        WatchAdThenFly(CloudIslandTravel.Zone.Zone1);
    }

    // ─── Riding ───────────────────────────────────────────────────────────────

    /// <summary>The player's rider, added on first use. Null until a player exists.</summary>
    private AnimalRider ResolveRider()
    {
        if (rider != null) return rider;

        var movement = FindFirstObjectByType<IdyllicFantasyNature.PlayerMovement>();
        rider = AnimalRider.GetOrCreate(movement);
        return rider;
    }

    /// <summary>
    /// Fills in the Ride and Dismount buttons when the scene doesn't have its own, by copying an
    /// existing interaction button — same canvas, sprite and size, so they look like the rest. Ride
    /// shares the others' spot (only one of those shows at a time); Dismount sits just above, because
    /// it stays up while the player rides past orbs and treasure boxes and their buttons come and go.
    /// </summary>
    private void EnsureRideButtons()
    {
        if (!allowRiding) return;

        Button template = placedItemInteractButton != null ? placedItemInteractButton
            : treasureBoxInteractButton != null ? treasureBoxInteractButton
            : orbInteractButton != null ? orbInteractButton
            : itemInteractButton;
        if (template == null) return;

        if (rideInteractButton == null)
        {
            rideInteractButton = CopyButton(template, "Ride Button", "interaction.ride_button", "ride", 0f);
        }

        if (dismountButton == null)
        {
            float height = ((RectTransform)template.transform).rect.height;
            if (height <= 0f) height = ((RectTransform)template.transform).sizeDelta.y;
            dismountButton = CopyButton(template, "Dismount Button", "interaction.dismount_button", "dismount",
                                        height * 1.2f);
        }

        _dismountLabel = dismountButton.GetComponentInChildren<LocalizedText>(true);
        if (_dismountLabel == null)
        {
            TMPro.TMP_Text label = dismountButton.GetComponentInChildren<TMPro.TMP_Text>(true);
            if (label != null) _dismountLabel = label.gameObject.AddComponent<LocalizedText>();
        }
        if (_dismountLabel != null) _dismountLabel.SetKey("interaction.dismount_button");

        float step = ((RectTransform)template.transform).rect.height;
        if (step <= 0f) step = ((RectTransform)template.transform).sizeDelta.y;

        if (autoTravelButton == null)
        {
            // The treasure box's Open button carries the little TV that marks "this plays an ad".
            Button adTemplate = treasureBoxInteractButton != null ? treasureBoxInteractButton : template;
            autoTravelButton = CopyButton(adTemplate, "Auto Travel Button", "interaction.auto_travel_button",
                                          "auto travel", step * 1.2f);
            _autoTravelLabel = autoTravelButton.GetComponentInChildren<LocalizedText>(true);
            Transform adIcon = autoTravelButton.transform.Find("Ad Icon");
            _autoTravelAdIcon = adIcon != null ? adIcon.gameObject : null;
        }

        if (cloudTravelButton == null)
        {
            Button adTemplate = treasureBoxInteractButton != null ? treasureBoxInteractButton : template;
            cloudTravelButton = CopyButton(adTemplate, "Cloud Travel Button", "interaction.cloud_island_button",
                                           CloudZoneLabel, step * 1.2f);
            _cloudTravelLabel = cloudTravelButton.GetComponentInChildren<LocalizedText>(true);
            if (_cloudTravelLabel != null) _cloudTravelLabel.enabled = false;
            _cloudTravelTmpText = cloudTravelButton.GetComponentInChildren<TMPro.TMP_Text>(true);
            if (_cloudTravelTmpText != null)
            {
                LocalizedRendering.SetText(_cloudTravelTmpText, CloudZoneLabel);
                _cloudTravelTmpText.alignment = TMPro.TextAlignmentOptions.Center;
                _cloudTravelTmpText.enableAutoSizing = true;
                _cloudTravelTmpText.fontSizeMin = 12f;
                if (_cloudTravelTmpText.fontSizeMax < _cloudTravelTmpText.fontSize)
                    _cloudTravelTmpText.fontSizeMax = _cloudTravelTmpText.fontSize;
                CacheTextLayout(_cloudTravelTmpText.rectTransform, out _cloudTravelAdTextLayout);
            }
            TMPro.TMP_Text centeredTemplateText = template != null ? template.GetComponentInChildren<TMPro.TMP_Text>(true) : null;
            if (centeredTemplateText != null)
            {
                CacheTextLayout(centeredTemplateText.rectTransform, out _cloudTravelCenteredTextLayout);
                _hasCloudTravelCenteredLayout = true;
            }
            Transform adIcon = cloudTravelButton.transform.Find("Ad Icon");
            _cloudTravelAdIcon = adIcon != null ? adIcon.gameObject : null;
            AddZoneBadge(cloudTravelButton);
        }

        if (gardenReturnButton == null)
        {
            gardenReturnButton = CopyButton(template, "Garden Return Button", "dhikr_zone.return_card_name",
                                            "Jannah Garden", step * 1.2f);
            // Two words: shrink onto one line rather than wrap.
            TMPro.TMP_Text label = gardenReturnButton.GetComponentInChildren<TMPro.TMP_Text>(true);
            if (label != null)
            {
                label.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
                label.fontSizeMax = Mathf.Max(label.fontSize, 12f);
                label.fontSizeMin = 12f;
                label.enableAutoSizing = true;
            }
        }
        if (rideInteractButton != null) _rideButtonHome = ((RectTransform)rideInteractButton.transform).anchoredPosition;

        _rideRowBaseY = ((RectTransform)dismountButton.transform).anchoredPosition.y;
        _rideRowBaseX = ((RectTransform)template.transform).anchoredPosition.x;
    }

    /// <summary>A small cloud badge on the button's top-left corner, clear of its label and ad icon.</summary>
    private static void AddZoneBadge(Button button)
    {
        Sprite cloud = Resources.Load<Sprite>("TravelHud/jg_icon_cloud");
        if (cloud == null || button.transform.Find("Zone Badge") != null) return;
        var rt = new GameObject("Zone Badge", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
        rt.SetParent(button.transform, false);
        float h = ((RectTransform)button.transform).rect.height;
        if (h <= 1f) h = ((RectTransform)button.transform).sizeDelta.y;
        float size = Mathf.Max(24f, h * 0.55f);
        rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(size, size);
        rt.anchoredPosition = new Vector2(size * 0.25f, -size * 0.2f);
        Image img = rt.GetComponent<Image>();
        img.sprite = cloud;
        img.preserveAspect = true;
        img.raycastTarget = false;
    }

    private LocalizedText _dismountLabel;
    private bool _dismountShowsLand;
    private LocalizedText _autoTravelLabel;
    private GameObject _autoTravelAdIcon;
    private bool _autoTravelShowsStop;
    private struct TextRectLayout
    {
        public Vector2 anchorMin;
        public Vector2 anchorMax;
        public Vector2 pivot;
        public Vector2 anchoredPosition;
        public Vector2 sizeDelta;
    }

    private static void CacheTextLayout(RectTransform rt, out TextRectLayout layout)
    {
        layout = new TextRectLayout
        {
            anchorMin = rt.anchorMin,
            anchorMax = rt.anchorMax,
            pivot = rt.pivot,
            anchoredPosition = rt.anchoredPosition,
            sizeDelta = rt.sizeDelta
        };
    }

    private static void ApplyTextLayout(RectTransform rt, in TextRectLayout layout)
    {
        rt.anchorMin = layout.anchorMin;
        rt.anchorMax = layout.anchorMax;
        rt.pivot = layout.pivot;
        rt.anchoredPosition = layout.anchoredPosition;
        rt.sizeDelta = layout.sizeDelta;
    }

    private LocalizedText _cloudTravelLabel;
    private TMPro.TMP_Text _cloudTravelTmpText;
    private GameObject _cloudTravelAdIcon;
    private bool _cloudTravelShowsGarden;
    // Set when the language changes: the cloud button's text is set by code, so it must be redrawn.
    private bool _cloudTravelLabelStale;

    private void OnLocaleChangedRefreshLabels() => _cloudTravelLabelStale = true;
    private TextRectLayout _cloudTravelAdTextLayout;
    private TextRectLayout _cloudTravelCenteredTextLayout;
    private bool _hasCloudTravelCenteredLayout;
    private float _rideRowBaseX, _rideRowBaseY;
    private Vector2 _rideButtonHome;
    private bool _rideButtonInRow;
    private readonly System.Collections.Generic.List<Button> _rideRow = new System.Collections.Generic.List<Button>(4);

    /// <summary>
    /// Lines up whichever riding buttons are showing (Dismount, Auto Travel, Cloud Travel, Jannah Garden) side by
    /// side, centred where Dismount sits, so none overlaps whatever else is on screen. On a Dhikr zone the row
    /// drops to the Ride button's own spot, so Ride joins the row there instead of being covered by it.
    /// </summary>
    private void LayoutRideRow()
    {
        _rideRow.Clear();
        if (rideInteractButton != null)
        {
            if (_cloudTravelShowsGarden)
            {
                _rideButtonInRow = true;
                if (rideInteractButton.gameObject.activeSelf) _rideRow.Add(rideInteractButton);
            }
            else if (_rideButtonInRow)
            {
                _rideButtonInRow = false;
                ((RectTransform)rideInteractButton.transform).anchoredPosition = _rideButtonHome;
            }
        }
        if (dismountButton != null && dismountButton.gameObject.activeSelf) _rideRow.Add(dismountButton);
        if (autoTravelButton != null && autoTravelButton.gameObject.activeSelf) _rideRow.Add(autoTravelButton);
        if (cloudTravelButton != null && cloudTravelButton.gameObject.activeSelf) _rideRow.Add(cloudTravelButton);
        if (gardenReturnButton != null && gardenReturnButton.gameObject.activeSelf) _rideRow.Add(gardenReturnButton);
        if (_rideRow.Count == 0) return;

        float total = -rideButtonSpacing;
        foreach (Button b in _rideRow) total += ((RectTransform)b.transform).rect.width + rideButtonSpacing;

        float x = _rideRowBaseX - total * 0.5f;
        foreach (Button b in _rideRow)
        {
            var rt = (RectTransform)b.transform;
            float w = rt.rect.width;
            // On the cloud zone the whole row sits lower so it doesn't block the view.
            float y = _rideRowBaseY;
            if (_cloudTravelShowsGarden)
            {
                float drop = cloudReturnButtonDrop > 0f ? cloudReturnButtonDrop : rt.rect.height * 1.2f;
                y -= drop;
            }
            rt.anchoredPosition = new Vector2(x + w * rt.pivot.x, y);
            x += w + rideButtonSpacing;
        }
    }

    /// <summary>Auto Travel's label reads "stop" while a tour runs, and loses its ad mark (stopping is free).</summary>
    private void UpdateAutoTravelLabel(bool travelling)
    {
        if (autoTravelButton == null || travelling == _autoTravelShowsStop) return;
        _autoTravelShowsStop = travelling;
        if (_autoTravelLabel != null)
        {
            _autoTravelLabel.SetKey(travelling ? "interaction.auto_travel_stop" : "interaction.auto_travel_button");
        }
        if (_autoTravelAdIcon != null) _autoTravelAdIcon.SetActive(!travelling);
    }

    private void UpdateCloudTravelLabel(bool onCloud)
    {
        if (cloudTravelButton == null || (onCloud == _cloudTravelShowsGarden && !_cloudTravelLabelStale)) return;
        _cloudTravelShowsGarden = onCloud;
        _cloudTravelLabelStale = false;
        if (_cloudTravelLabel != null)
        {
            _cloudTravelLabel.enabled = false;
        }
        if (_cloudTravelTmpText != null)
        {
            LocalizedRendering.SetText(_cloudTravelTmpText, onCloud ? ExitDhikrLabel : CloudZoneLabel);
            if (onCloud)
            {
                if (_hasCloudTravelCenteredLayout)
                {
                    ApplyTextLayout(_cloudTravelTmpText.rectTransform, _cloudTravelCenteredTextLayout);
                }
                else
                {
                    RectTransform rt = _cloudTravelTmpText.rectTransform;
                    rt.anchorMin = Vector2.zero;
                    rt.anchorMax = Vector2.one;
                    rt.offsetMin = new Vector2(18f, 6f);
                    rt.offsetMax = new Vector2(-18f, -6f);
                }
            }
            else
            {
                ApplyTextLayout(_cloudTravelTmpText.rectTransform, _cloudTravelAdTextLayout);
            }
            _cloudTravelTmpText.alignment = TMPro.TextAlignmentOptions.Center;
        }
        if (_cloudTravelAdIcon != null) _cloudTravelAdIcon.SetActive(!onCloud);
    }

    private void UpdateDismountLabel(bool flying)
    {
        if (_dismountLabel == null || flying == _dismountShowsLand) return;
        _dismountShowsLand = flying;
        _dismountLabel.SetKey(flying ? "interaction.land_button" : "interaction.dismount_button");
    }

    private static Button CopyButton(Button template, string objectName, string labelKey, string fallbackLabel,
                                     float raiseBy)
    {
        GameObject copy = Instantiate(template.gameObject, template.transform.parent);
        copy.name = objectName;
        copy.SetActive(false);

        RectTransform rect = (RectTransform)copy.transform;
        rect.anchoredPosition += new Vector2(0f, raiseBy);

        Button button = copy.GetComponent<Button>();

        // Inspector-wired clicks belong to the interaction the template was made for, not this one.
        for (int i = 0; i < button.onClick.GetPersistentEventCount(); i++)
        {
            button.onClick.SetPersistentListenerState(i, UnityEventCallState.Off);
        }

        LocalizedText localized = copy.GetComponentInChildren<LocalizedText>(true);
        if (localized != null)
        {
            localized.SetKey(labelKey);
        }
        else
        {
            TMPro.TMP_Text label = copy.GetComponentInChildren<TMPro.TMP_Text>(true);
            if (label != null) label.text = fallbackLabel;
        }

        return button;
    }

    /// <summary>The animal the Ride button should offer, when nothing more specific is targeted.</summary>
    private GrazingAnimal FindTargetedAnimal()
    {
        if (!allowRiding) return null;
        if (currentTargetBox != null || currentTargetOrb != null || currentTargetPlaceable != null) return null;
        if (ItemPlacementManager.Instance != null && ItemPlacementManager.Instance.IsPlacing) return null;

        AnimalRider r = ResolveRider();
        if (r == null) return null;

        // On a Dhikr zone the parked Pegasus is the only way home, so being near it is enough: the player
        // gets off beside it facing past it, and would otherwise have to turn round to be offered the ride.
        CloudIslandTravel zoneTravel = r.GetComponent<CloudIslandTravel>();
        GrazingAnimal parked = zoneTravel != null ? zoneTravel.ParkedPegasusInReach(r) : null;
        return parked != null ? parked : r.FindMountable();
    }

    /// <summary>
    /// Runs the interaction for <paramref name="type"/> against whatever is currently targeted. The
    /// buttons are hidden first: the panel that opens is the player's next step, not another prompt.
    /// </summary>
    private void BeginInteraction(InteractionTargetType type)
    {
        if (type == InteractionTargetType.None) return;

        isInteracting = true;
        HideAllButtons();

        switch (type)
        {
            case InteractionTargetType.TreasureBox:
                // The box plays its own cue once the manager knows whether it is openable or still
                // on its timer, so nothing is sounded here.
                OpenTargetedTreasureBox();
                break;

            case InteractionTargetType.QuestionOrb:
                if (currentTargetOrb != null)
                {
                    GameSfx.PlayAt(SoundEffect.OrbCollect, currentTargetOrb.transform);
                    currentTargetOrb.OpenQuiz();
                }
                break;

            case InteractionTargetType.PlacedItem:
                if (currentTargetPlaceable != null && PlacedItemActionsUI.Instance != null)
                {
                    PlacedItemActionsUI.Instance.Show(currentTargetPlaceable);
                }
                break;

            case InteractionTargetType.Rideable:
                AnimalRider r = ResolveRider();
                if (r != null && currentTargetAnimal != null)
                {
                    r.TryMount(currentTargetAnimal);
                }
                break;
        }
    }

    private void OpenTargetedTreasureBox()
    {
        if (currentTargetBox == null || TreasureBoxManager.Instance == null) return;

        TreasureBoxTier tier = currentTargetBox.tier;
        int slot = currentTargetBox.slotIndex;

        if (TreasureBoxConfirmationPanel.Instance != null)
        {
            TreasureBoxConfirmationPanel.Instance.Show(tier, slot);
            return;
        }

        // No confirmation panel in the scene: open directly. TryOpenBox runs the rewarded-ad gate itself
        // through TreasureBoxManager.AdService, so this must not show an ad of its own — doing that was
        // the same double-ad mistake the confirmation panel used to make.
        TreasureBoxManager.Instance.TryOpenBox(tier, slot);
    }

    private void Update()
    {
        if (mainCam == null)
        {
            mainCam = Camera.main;
            if (mainCam == null) return;
        }

        // Target detection (two raycasts, parent-component walks, the mount search and the button
        // layout) at ~15 Hz: a 66 ms delay in a highlight appearing is invisible, the per-frame cost on a
        // phone is not. Taps are still handled every frame.
        if (Time.unscaledTime >= _nextTargetScan)
        {
            _nextTargetScan = Time.unscaledTime + TargetScanInterval;
            PerformInteractionRaycast();
        }
        DetectOrbClick();
    }

    private const float TargetScanInterval = 1f / 15f;
    private float _nextTargetScan;

    /// <summary>
    /// Casts a ray from the camera through the crosshair (or center screen) to detect TreasureBox colliders.
    /// </summary>
    private void PerformInteractionRaycast()
    {
        Ray ray;
        if (crosshairRect != null)
        {
            ray = mainCam.ScreenPointToRay(crosshairRect.position);
        }
        else
        {
            // Fallback to center screen viewport ray
            ray = mainCam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
        }

        RaycastHit hit;
        TreasureBox detectedBox = null;
        QuestionMarkOrb detectedOrb = null;
        GameObject hitObject = null;

        bool didHit = Physics.Raycast(ray, out hit, maxInteractionDistance, interactionLayerMask);

        // Draw the ray in the Editor/Scene view (and Game view if Gizmos are enabled)
        // Colors the ray green when it hits an object, and red when it hits nothing
#if UNITY_EDITOR
        Color rayColor = didHit ? Color.green : Color.red;
        Debug.DrawRay(ray.origin, ray.direction * maxInteractionDistance, rayColor);
#endif

        // Perform raycast check
        if (didHit)
        {
            hitObject = hit.collider.gameObject;

            // Attempt to find the TreasureBox component on the hit object or its parent hierarchies.
            // GetComponentInParent already checks the object itself, so it covers both cases.
            detectedBox = hit.collider.GetComponentInParent<TreasureBox>();

            // Also check for QuestionMarkOrb
            detectedOrb = hit.collider.GetComponentInParent<QuestionMarkOrb>();
        }

        // Handle highlighting transitions for TreasureBox
        if (detectedBox != currentTargetBox)
        {
            isInteracting = false;
            // Disable outline on the previous box
            if (currentTargetBox != null)
            {
                currentTargetBox.SetOutline(false);
            }

            // Update current target and enable outline on the new box
            currentTargetBox = detectedBox;
            if (currentTargetBox != null)
            {
                currentTargetBox.SetOutline(true);
            }
        }

        // Handle highlighting transitions for QuestionMarkOrb
        if (detectedOrb != currentTargetOrb)
        {
            isInteracting = false;
            if (currentTargetOrb != null)
            {
                currentTargetOrb.SetFocus(false);
            }

            currentTargetOrb = detectedOrb;
            if (currentTargetOrb != null)
            {
                currentTargetOrb.SetFocus(true);
                GameSfx.PlayAt(SoundEffect.OrbFocus, currentTargetOrb.transform);
            }
        }

        // Placed assets are the lowest-priority target: a treasure box standing in front of a tree is
        // still what the player means.
        PlaceableItem detectedPlaceable = null;
        if (currentTargetBox == null && currentTargetOrb == null)
        {
            detectedPlaceable = FindTargetedPlaced(ray);
        }

        if (detectedPlaceable != currentTargetPlaceable)
        {
            isInteracting = false;
            if (currentTargetPlaceable != null)
            {
                currentTargetPlaceable.SetHighlight(false);
            }

            currentTargetPlaceable = detectedPlaceable;
            if (currentTargetPlaceable != null)
            {
                currentTargetPlaceable.SetHighlight(true);
            }
        }

        // Lowest priority of all: an animal is offered only when nothing more specific is targeted.
        GrazingAnimal detectedAnimal = FindTargetedAnimal();
        if (detectedAnimal != currentTargetAnimal)
        {
            isInteracting = false;
            currentTargetAnimal = detectedAnimal;
        }

        UpdateInteractionButtons();
    }

    /// <summary>
    /// Shows the one button that belongs to whatever is targeted, and hides the rest. Only ever one is
    /// on screen, which is why they can all share the same spot on the canvas.
    /// </summary>
    private void UpdateInteractionButtons()
    {
        InteractionTargetType target = CurrentTargetType;

        // Nothing to prompt while the interaction just fired, or while a toast is using the screen.
        if (isInteracting) target = InteractionTargetType.None;
        if (ToastMessageManager.Instance != null && ToastMessageManager.Instance.IsShowing)
        {
            target = InteractionTargetType.None;
        }

        Button wanted = GetButtonFor(target);

        ShowOnly(treasureBoxInteractButton, wanted);
        ShowOnly(orbInteractButton, wanted);
        ShowOnly(placedItemInteractButton, wanted);
        ShowOnly(itemInteractButton, wanted);
        ShowOnly(rideInteractButton, wanted);

        bool riding = rider != null && rider.IsRiding;
        // Looked up while walking too: on the Dhikr zone the player may be off the Pegasus.
        CloudIslandTravel cloudTravel = rider != null ? rider.GetComponent<CloudIslandTravel>() : null;
        bool cloudLocked = cloudTravel != null && cloudTravel.IsDismountLocked;
        bool cloudInTransit = cloudTravel != null && cloudTravel.IsInTransit;
        bool onCloud = cloudTravel != null && cloudTravel.IsOnCloud;
        bool isPegasus = riding && rider.Mount != null && rider.Mount.canFly;

        // The riding action lands a flying pegasus first, then offers Dismount after touchdown.
        // Hidden while flying to or exploring Cloud Blossom Island so the player stays mounted.
        bool canRideAction = riding && !rider.IsTransitioning;
        UpdateDismountLabel(rider != null && rider.IsFlying);
        ShowOnly(dismountButton, canRideAction && !cloudLocked ? dismountButton : null);

        RideAutoTravel travel = riding ? rider.GetComponent<RideAutoTravel>() : null;
        bool travelling = travel != null && travel.IsTravelling;

        // Auto Travel stays on offer while in Jannah Garden; hidden while on Cloud Island.
        ShowOnly(autoTravelButton, !cloudLocked && !onCloud && (canRideAction || travelling) ? autoTravelButton : null);
        UpdateAutoTravelLabel(travelling);

        // Shown while riding a Pegasus, hidden in transit. On the cloud zone it reads "exit dhikr mode", sits
        // lower, and stays up while walking too: pressing it takes the player back to the Pegasus and home.
        // Both zone buttons step aside while the player is being walked to the Pegasus.
        bool walkingBack = cloudTravel != null && cloudTravel.IsWalkingToPegasus;
        if (walkingBack) ShowOnly(rideInteractButton, null);
        bool showCloudButton = !cloudInTransit && !walkingBack && rider != null && !rider.IsTransitioning &&
                               (isPegasus || (onCloud && !riding));
        ShowOnly(cloudTravelButton, showCloudButton ? cloudTravelButton : null);
        ShowOnly(gardenReturnButton, showCloudButton && onCloud ? gardenReturnButton : null);
        UpdateCloudTravelLabel(onCloud);

        LayoutRideRow();

        // The altitude stick stays up for as long as the player rides something that flies, unless
        // Auto Travel or Cloud Island transit is flying it for them.
        bool canFly = canRideAction && isPegasus && !travelling && !cloudInTransit;
        SetAltitudeStick(canFly);
    }

    /// <summary>
    /// The button for a target kind, falling back to the shared one so a scene that has not been split
    /// into per-kind buttons — or has only had some of them wired — still prompts the player.
    /// </summary>
    private Button GetButtonFor(InteractionTargetType type)
    {
        switch (type)
        {
            case InteractionTargetType.TreasureBox:
                return treasureBoxInteractButton != null ? treasureBoxInteractButton : itemInteractButton;

            case InteractionTargetType.QuestionOrb:
                return orbInteractButton != null ? orbInteractButton : itemInteractButton;

            case InteractionTargetType.PlacedItem:
                return placedItemInteractButton != null ? placedItemInteractButton : itemInteractButton;

            case InteractionTargetType.Rideable:
                return rideInteractButton != null ? rideInteractButton : itemInteractButton;

            default:
                return null;
        }
    }

    private static void ShowOnly(Button button, Button wanted)
    {
        if (button == null) return;

        bool shouldShow = button == wanted;
        if (button.gameObject.activeSelf != shouldShow)
        {
            button.gameObject.SetActive(shouldShow);
        }
    }

    private void HideAllButtons()
    {
        ShowOnly(treasureBoxInteractButton, null);
        ShowOnly(orbInteractButton, null);
        ShowOnly(placedItemInteractButton, null);
        ShowOnly(itemInteractButton, null);
        ShowOnly(rideInteractButton, null);
    }

    /// <summary>
    /// Looks for a placed asset the player owns (<see cref="PlaceableItem"/>) under the crosshair. Runs
    /// as its own raycast because placed items sit on the default layer, which
    /// <see cref="interactionLayerMask"/> deliberately excludes.
    /// </summary>
    private PlaceableItem FindTargetedPlaced(Ray ray)
    {
        if (!allowPlacedItemManagement) return null;

        // Nothing to offer while an item is already following the crosshair, or while the options for
        // another item are open.
        if (ItemPlacementManager.Instance != null && ItemPlacementManager.Instance.IsPlacing) return null;
        if (PlacedItemActionsUI.Instance != null && PlacedItemActionsUI.Instance.IsOpen) return null;

        if (!Physics.Raycast(ray, out RaycastHit hit, maxInteractionDistance, placedItemLayerMask,
                             QueryTriggerInteraction.Ignore))
        {
            return null;
        }

        // Searches the hit object itself before walking up, so this covers both.
        PlaceableItem hitPlaceable = hit.collider.GetComponentInParent<PlaceableItem>();

        // Animals are never "managed": looking at one offers the ride button instead (FindTargetedAnimal).
        if (hitPlaceable != null && hitPlaceable.GetComponent<PlacedAnimal>() != null) return null;

        // A ghost being positioned has its PlaceableItem disabled, and an item whose placement timer is
        // still counting down isn't manageable yet — neither is a valid target.
        return (hitPlaceable != null && hitPlaceable.enabled && hitPlaceable.IsFullyPlaced) ? hitPlaceable : null;
    }

    private void DetectOrbClick()
    {
        if (isInteracting) return;
        if (ToastMessageManager.Instance != null && ToastMessageManager.Instance.IsShowing) return;

        bool clicked = false;
        Vector2 pointerPosition = Vector2.zero;

#if ENABLE_INPUT_SYSTEM
        if (Pointer.current != null && Pointer.current.press.wasPressedThisFrame)
        {
            clicked = true;
            pointerPosition = Pointer.current.position.ReadValue();
        }
#else
        if (Input.GetMouseButtonDown(0))
        {
            clicked = true;
            pointerPosition = Input.mousePosition;
        }
#endif

        if (clicked)
        {
            // Avoid clicking through UI elements
            if (UnityEngine.EventSystems.EventSystem.current != null)
            {
                if (UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject())
                {
                    return;
                }
#if ENABLE_INPUT_SYSTEM
                if (Touchscreen.current != null && Touchscreen.current.touches.Count > 0)
                {
                    int touchId = Touchscreen.current.touches[0].touchId.ReadValue();
                    if (UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject(touchId))
                    {
                        return;
                    }
                }
#else
                if (Input.touchCount > 0)
                {
                    int touchId = Input.GetTouch(0).fingerId;
                    if (UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject(touchId))
                    {
                        return;
                    }
                }
#endif
            }

            Ray ray = mainCam.ScreenPointToRay(pointerPosition);
            RaycastHit hit;
            if (Physics.Raycast(ray, out hit, maxInteractionDistance, interactionLayerMask))
            {
                QuestionMarkOrb clickedOrb = hit.collider.GetComponent<QuestionMarkOrb>();
                if (clickedOrb == null)
                {
                    clickedOrb = hit.collider.GetComponentInParent<QuestionMarkOrb>();
                }

                if (clickedOrb != null)
                {
                    // Clicked on the orb! Set it as the current target and trigger interaction.
                    currentTargetBox = null;
                    currentTargetOrb = clickedOrb;
                    BeginInteraction(InteractionTargetType.QuestionOrb);
                }
            }
        }
    }

    private void OnDisable()
    {
        // Turn off any active outlines when the script is disabled
        if (currentTargetBox != null)
        {
            currentTargetBox.SetOutline(false);
            currentTargetBox = null;
        }

        if (currentTargetOrb != null)
        {
            currentTargetOrb.SetFocus(false);
            currentTargetOrb = null;
        }

        if (currentTargetPlaceable != null)
        {
            currentTargetPlaceable.SetHighlight(false);
            currentTargetPlaceable = null;
        }

        currentTargetAnimal = null;
        HideAllButtons();
        ShowOnly(dismountButton, null);
        ShowOnly(autoTravelButton, null);
        ShowOnly(cloudTravelButton, null);
        SetAltitudeStick(false);
    }

    private bool _altitudeStickShown;

    /// <summary>Shows or hides the flying up/down stick, sliding it in from the right like the HUD.</summary>
    private void SetAltitudeStick(bool show)
    {
        if (show == _altitudeStickShown) return;
        RideFeatures features = RideFeatures.Instance;
        if (features == null || features.altitudeStick == null) return;
        _altitudeStickShown = show;
        UIToggleMotion.SetActive(features.altitudeStick.gameObject, show, 0f, new Vector2(80f, 0f));
    }
}
