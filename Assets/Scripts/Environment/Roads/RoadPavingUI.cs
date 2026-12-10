using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The panel the player lays paving stones from: the stone tray, the colour of each stone, the price,
/// and why a stone will not go down where they are pointing.
///
/// <para>It owns no rules. Everything it shows it reads back off <see cref="RoadPavingController"/>,
/// and every button calls one method on it, so the step the player sees and the mode the game is in
/// cannot drift apart.</para>
///
/// <para>Colour belongs to the stone, not to the panel: each card in the tray carries its own swatch
/// and its icon is tinted to it, so the tray shows five stones in the five colours they will actually
/// be laid in rather than five names and a colour row somewhere else.</para>
/// </summary>
public class RoadPavingUI : MonoBehaviour
{
    [SerializeField] private RoadPavingController controller;

    [Header("Panel")]
    [Tooltip("Everything this feature draws: the tray panel and the laying bar. Off while closed.")]
    [SerializeField] private GameObject pavingRoot;

    [Tooltip("The tray panel. Slides down out of frame the moment a stone is chosen, so the player can " +
             "see the ground they are paving.")]
    [SerializeField] private RectTransform panelRect;

    [Tooltip("The laying bar along the bottom of the screen. Rises as the tray panel leaves.")]
    [SerializeField] private RectTransform layBar;

    [SerializeField] private Button openButton;
    [SerializeField] private Button closeButton;
    [SerializeField] private TMP_Text stepTitle;
    [SerializeField] private TMP_Text stepHint;
    [Tooltip("Why a stone will not go down. Lives on the bar, so it is readable while laying.")]
    [SerializeField] private TMP_Text statusText;

    [Header("Sliding")]
    [SerializeField] private float panelShownY = 24f;
    [SerializeField] private float barShownY = 0f;
    [Tooltip("Seconds the panel and bar take to trade places.")]
    [SerializeField] private float slideSeconds = 0.22f;

    [Header("Step 1 — choose")]
    [Tooltip("Content of the tray's scroll rect — the cards are laid out in here.")]
    [SerializeField] private RectTransform tileTray;
    [SerializeField] private RoadTileCard tileCardTemplate;

    [Header("Colour picker")]
    [Tooltip("Popover shown above the card whose chip was tapped.")]
    [SerializeField] private RectTransform colorPopover;
    [Tooltip("Full-panel catcher behind the popover: a tap anywhere else closes it.")]
    [SerializeField] private Button popoverScrim;
    [SerializeField] private TMP_Text popoverTitle;
    [SerializeField] private RectTransform swatchGrid;
    [SerializeField] private Button swatchTemplate;

    [Header("Step 2 — lay")]
    [SerializeField] private Button layButton;
    [SerializeField] private Button undoButton;
    [SerializeField] private Button rotateLeftButton;
    [SerializeField] private Button rotateRightButton;
    [SerializeField] private Button changeTileButton;
    [Tooltip("Icon of the stone in hand on the laying step's chip, tinted to its colour.")]
    [SerializeField] private Image chipIcon;
    [Tooltip("The 'tap to change stone' line under the chip. Localised here, not baked at build time.")]
    [SerializeField] private TMP_Text changeHint;
    [SerializeField] private TMP_Text tileReadout;
    [SerializeField] private TMP_Text costReadout;

    [Tooltip("Degrees one tap of the rotate buttons turns a stone that is not locked to a neighbour.")]
    [SerializeField] private float rotateStep = 15f;

    /// <summary>How much larger the card of the stone in hand sits than the rest.</summary>
    private const float SelectedCardScale = 1.05f;

    private readonly List<RoadTileCard> _cards = new List<RoadTileCard>();
    private readonly List<(int colorIndex, Button button, GameObject check)> _swatches =
        new List<(int, Button, GameObject)>();

    private bool _built;
    private bool _swatchesBuilt;
    private Coroutine _panelSlide;
    private Coroutine _barSlide;
    private Coroutine _hideRoot;

    /// <summary>The tile type whose colour the popover is open for, or -1 when it is closed.</summary>
    private int _popoverTile = -1;

    /// <summary>
    /// Shows or hides everything this feature draws, and tells <see cref="BottomScreenUI"/> about it:
    /// the tray and the laying bar both sit along the bottom edge, so while they are up a toast has to
    /// come down from the top instead of rising into them.
    /// </summary>
    private void SetPavingRootActive(bool active)
    {
        if (pavingRoot != null) pavingRoot.SetActive(active);
        BottomScreenUI.Set(this, active);
    }

    private void Awake()
    {
        if (controller == null) controller = RoadPavingController.Instance;
        if (pavingRoot != null) SetPavingRootActive(false);
        ParkOffScreen();
        if (tileCardTemplate != null) tileCardTemplate.gameObject.SetActive(false);
        if (swatchTemplate != null) swatchTemplate.gameObject.SetActive(false);
        if (colorPopover != null) colorPopover.gameObject.SetActive(false);

        Bind(openButton, Open);
        Bind(closeButton, Close);
        Bind(layButton, () => controller.LayTile());
        Bind(undoButton, () => controller.UndoLastTile());
        Bind(changeTileButton, BackToTray);
        Bind(rotateLeftButton, () => controller.NudgeYaw(-rotateStep));
        Bind(rotateRightButton, () => controller.NudgeYaw(rotateStep));
        Bind(popoverScrim, CloseColorPopover);
    }

    private void OnEnable()
    {
        if (controller == null) controller = RoadPavingController.Instance;
        if (controller == null) return;
        controller.ModeChanged += OnModeChanged;
        controller.Readout += Refresh;
        controller.TileColorChanged += OnTileColorChanged;
    }

    private void OnDisable()
    {
        BottomScreenUI.Release(this);
        if (controller == null) return;
        controller.ModeChanged -= OnModeChanged;
        controller.Readout -= Refresh;
        controller.TileColorChanged -= OnTileColorChanged;
    }

    private void Bind(Button b, UnityEngine.Events.UnityAction action)
    {
        if (b != null) b.onClick.AddListener(action);
    }

    public void Open()
    {
        if (controller == null) controller = RoadPavingController.Instance;
        if (controller == null) return;
        BuildTileTray();
        BuildSwatches();
        if (pavingRoot != null) SetPavingRootActive(true);
        ParkOffScreen();
        GameSfx.Play(SoundEffect.PanelOpen);
        controller.Open();
        Refresh();
    }

    public void Close()
    {
        CloseColorPopover();
        if (controller != null) controller.Close();
        GameSfx.Play(SoundEffect.PanelClose);
    }

    // ─── Sliding ───────────────────────────────────────────────────────────────

    /// <summary>
    /// The panel and the bar never share the screen: choosing a stone sends the panel down and brings
    /// the bar up, and tapping the bar's chip trades them back.
    ///
    /// <para>They slide rather than blink because the panel going away is the thing the player most
    /// needs to understand — a panel that vanished would read as a glitch, where one that slips off the
    /// bottom edge reads as put away, and tells them where to reach for it again.</para>
    /// </summary>
    private void ApplyLayout(RoadPavingController.Mode mode, bool animate)
    {
        bool panelIn = mode == RoadPavingController.Mode.Choosing;
        bool barIn = mode == RoadPavingController.Mode.Laying;

        MoveTo(panelRect, panelIn ? panelShownY : HiddenY(panelRect), animate, ref _panelSlide);
        MoveTo(layBar, barIn ? barShownY : HiddenY(layBar), animate, ref _barSlide);

        // Off: the pieces are already on their way out; switch the root off once they have gone, so the
        // slide is seen rather than cut short by the GameObject disappearing under it.
        if (mode == RoadPavingController.Mode.Off && pavingRoot != null)
        {
            if (_hideRoot != null) StopCoroutine(_hideRoot);
            if (animate && isActiveAndEnabled) _hideRoot = StartCoroutine(HideRootAfterSlide());
            else SetPavingRootActive(false);
        }
    }

    private IEnumerator HideRootAfterSlide()
    {
        yield return new WaitForSecondsRealtime(Mathf.Max(0.01f, slideSeconds));
        if (controller == null || controller.CurrentMode == RoadPavingController.Mode.Off)
            if (pavingRoot != null) SetPavingRootActive(false);
        _hideRoot = null;
    }

    /// <summary>Just past the bottom edge: far enough that no rounded corner of it stays in frame.</summary>
    private static float HiddenY(RectTransform rt) =>
        rt == null ? 0f : -(rt.sizeDelta.y + 60f);

    private void MoveTo(RectTransform rt, float y, bool animate, ref Coroutine handle)
    {
        if (rt == null) return;
        if (handle != null) StopCoroutine(handle);
        handle = null;

        if (!animate || !isActiveAndEnabled || slideSeconds <= 0f)
        {
            rt.anchoredPosition = new Vector2(rt.anchoredPosition.x, y);
            return;
        }
        handle = StartCoroutine(SlideRoutine(rt, y));
    }

    private IEnumerator SlideRoutine(RectTransform rt, float targetY)
    {
        Vector2 from = rt.anchoredPosition;
        for (float t = 0f; t < slideSeconds; t += Time.unscaledDeltaTime)
        {
            float k = Mathf.Clamp01(t / slideSeconds);
            k = 1f - Mathf.Pow(1f - k, 3f); // ease out: leaves briskly, arrives softly
            rt.anchoredPosition = new Vector2(from.x, Mathf.Lerp(from.y, targetY, k));
            yield return null;
        }
        rt.anchoredPosition = new Vector2(from.x, targetY);
    }

    /// <summary>Puts both pieces below the bottom edge without animating — the state a closed panel is in.</summary>
    private void ParkOffScreen()
    {
        if (panelRect != null)
            panelRect.anchoredPosition = new Vector2(panelRect.anchoredPosition.x, HiddenY(panelRect));
        if (layBar != null)
            layBar.anchoredPosition = new Vector2(layBar.anchoredPosition.x, HiddenY(layBar));
    }

    private void BackToTray()
    {
        CloseColorPopover();
        controller.BackToChoosing();
    }

    private void OnModeChanged(RoadPavingController.Mode mode)
    {
        CloseColorPopover();
        ApplyLayout(mode, true);
        Refresh();
    }

    private void OnTileColorChanged(int tileType) => RefreshCards();

    // ─── Tile tray ─────────────────────────────────────────────────────────────

    private void BuildTileTray()
    {
        if (_built || tileTray == null || tileCardTemplate == null) return;
        RoadTileLayout layout = RoadPavingStore.Instance != null ? RoadPavingStore.Instance.Layout : null;
        if (layout == null) return;

        for (int i = 0; i < layout.TileTypeCount; i++)
        {
            int type = i;
            RoadTileCard card = Instantiate(tileCardTemplate, tileTray);
            card.gameObject.SetActive(true);
            card.gameObject.name = "Tile Card — " + layout.NameOf(type);
            card.tileType = type;

            if (card.nameLabel != null) card.nameLabel.text = layout.NameOf(type);
            if (card.costLabel != null) card.costLabel.text = layout.CostOf(type).ToString();

            Sprite art = layout.IconOf(type);
            if (card.icon != null)
            {
                card.icon.sprite = art;
                // No icon baked yet: hide the empty well rather than show a white box, and the name
                // below it carries the card on its own as it did before icons existed.
                card.icon.enabled = art != null;
            }

            Button body = card.GetComponent<Button>();
            if (body != null) body.onClick.AddListener(() => controller.ChooseTile(type));
            if (card.colorChip != null)
                card.colorChip.onClick.AddListener(() => ToggleColorPopover(type, card));

            _cards.Add(card);
        }
        _built = true;
    }

    private void RefreshCards()
    {
        RoadTileLayout layout = RoadPavingStore.Instance != null ? RoadPavingStore.Instance.Layout : null;
        if (layout == null) return;

        int inHand = controller.TileType;
        bool laying = controller.CurrentMode == RoadPavingController.Mode.Laying;

        foreach (RoadTileCard card in _cards)
        {
            if (card == null) continue;
            int color = controller.ColorOfTile(card.tileType);
            bool mix = color == RoadTilePalette.RandomMixIndex;

            // Mix has no one colour to show, so the icon stays as baked — the honest answer to
            // "what colour is this stone" when the answer is "a different one each time".
            if (card.icon != null)
                card.icon.color = mix ? Color.white : RoadTilePalette.ColorOf(color);
            if (card.colorDot != null)
                card.colorDot.color = mix ? MixChipColor : RoadTilePalette.ColorOf(color);
            if (card.colorLabel != null)
                card.colorLabel.text = ColorLabel(color);

            bool selected = laying && card.tileType == inHand;
            if (card.selectedFrame != null) card.selectedFrame.SetActive(selected);
            if (card.selectedCheck != null) card.selectedCheck.SetActive(selected);
            card.transform.localScale = Vector3.one * (selected ? SelectedCardScale : 1f);
        }
    }

    // ─── Colour popover ────────────────────────────────────────────────────────

    private static readonly Color MixChipColor = new Color32(0xF0, 0xC4, 0x52, 0xFF);

    private void BuildSwatches()
    {
        if (_swatchesBuilt || swatchGrid == null || swatchTemplate == null) return;

        AddSwatch(RoadTilePalette.RandomMixIndex, MixChipColor);
        for (int i = 0; i < RoadTilePalette.Count; i++) AddSwatch(i, RoadTilePalette.ColorOf(i));

        _swatchesBuilt = true;
    }

    private void AddSwatch(int colorIndex, Color swatchColor)
    {
        Button b = Instantiate(swatchTemplate, swatchGrid);
        b.gameObject.SetActive(true);
        b.gameObject.name = "Swatch — " + RoadTilePalette.NameOf(colorIndex);

        // The template's own Image is the swatch's rim; the "Fill" child is the colour itself, so a
        // chosen swatch can wear a gold ring without the ring taking the colour too.
        Transform fill = b.transform.Find("Fill");
        Image fillImage = fill != null ? fill.GetComponent<Image>() : b.targetGraphic as Image;
        if (fillImage != null) fillImage.color = swatchColor;

        Transform ring = b.transform.Find("Ring");
        GameObject check = ring != null ? ring.gameObject : null;
        if (check != null) check.SetActive(false);

        TMP_Text label = b.GetComponentInChildren<TMP_Text>(true);
        if (label != null)
            label.text = colorIndex == RoadTilePalette.RandomMixIndex
                ? T("roads.paving.color.mix", "Mix")
                : string.Empty;

        int idx = colorIndex;
        b.onClick.AddListener(() => PickColor(idx));
        _swatches.Add((colorIndex, b, check));
    }

    private void ToggleColorPopover(int tileType, RoadTileCard card)
    {
        if (_popoverTile == tileType) { CloseColorPopover(); return; }
        OpenColorPopover(tileType, card);
    }

    private void OpenColorPopover(int tileType, RoadTileCard card)
    {
        if (colorPopover == null) return;
        BuildSwatches();

        _popoverTile = tileType;
        RoadTileLayout layout = RoadPavingStore.Instance != null ? RoadPavingStore.Instance.Layout : null;
        if (popoverTitle != null && layout != null)
            popoverTitle.text = string.Format(
                T("roads.paving.color.title", "{0} colour"), layout.NameOf(tileType));

        colorPopover.gameObject.SetActive(true);
        if (popoverScrim != null) popoverScrim.gameObject.SetActive(true);
        AnchorPopoverTo(card);
        RefreshSwatches();
        GameSfx.Play(SoundEffect.PanelOpen);
    }

    /// <summary>
    /// Slides the popover over the card it belongs to, then pulls it back inside the panel if that
    /// would hang it off the edge. Anchoring it to the card is what makes it read as that stone's
    /// colours rather than a panel-wide setting; clamping is what keeps the end cards usable.
    /// </summary>
    private void AnchorPopoverTo(RoadTileCard card)
    {
        RectTransform parent = colorPopover.parent as RectTransform;
        if (parent == null || card == null) return;

        Vector3 cardWorld = ((RectTransform)card.transform).position;
        Vector2 local = parent.InverseTransformPoint(cardWorld);

        float halfParent = parent.rect.width * 0.5f;
        float halfSelf = colorPopover.rect.width * 0.5f;
        float limit = Mathf.Max(0f, halfParent - halfSelf - 12f);

        Vector2 pos = colorPopover.anchoredPosition;
        pos.x = Mathf.Clamp(local.x, -limit, limit);
        colorPopover.anchoredPosition = pos;
    }

    private void PickColor(int colorIndex)
    {
        if (_popoverTile < 0) return;
        controller.ChooseColorFor(_popoverTile, colorIndex);
        RefreshSwatches();
        CloseColorPopover();
    }

    private void CloseColorPopover()
    {
        _popoverTile = -1;
        if (colorPopover != null) colorPopover.gameObject.SetActive(false);
        if (popoverScrim != null) popoverScrim.gameObject.SetActive(false);
    }

    private void RefreshSwatches()
    {
        if (_popoverTile < 0) return;
        int chosen = controller.ColorOfTile(_popoverTile);
        foreach (var entry in _swatches)
        {
            if (entry.button == null) continue;
            bool isChosen = entry.colorIndex == chosen;
            if (entry.check != null) entry.check.SetActive(isChosen);
            entry.button.transform.localScale = Vector3.one * (isChosen ? 1.12f : 1f);
        }
    }

    // ─── Readouts ──────────────────────────────────────────────────────────────

    private void Refresh()
    {
        if (controller == null) return;
        RoadPavingController.Mode mode = controller.CurrentMode;

        // The panel is only ever the tray now — the laying step lives on the bar — so its heading does
        // not change under the player while they scroll it.
        Set(stepTitle, T("roads.paving.step_choose.title", "Choose your stone"));
        Set(stepHint, T("roads.paving.step_choose.hint",
            "Tap a stone to take it, or its colour dot to change how it looks."));

        RefreshCards();
        RefreshLay();
        Set(statusText, StatusLine(mode));
    }

    private void RefreshLay()
    {
        RoadTileLayout layout = RoadPavingStore.Instance != null ? RoadPavingStore.Instance.Layout : null;
        if (layout == null) return;

        Set(changeHint, T("roads.paving.change_hint", "Tap to change stone"));

        int color = controller.SelectedColorIndex;
        Set(tileReadout, $"{layout.NameOf(controller.TileType)} · {ColorLabel(color)}");
        Set(costReadout, controller.TileCost.ToString());

        if (chipIcon != null)
        {
            Sprite art = layout.IconOf(controller.TileType);
            chipIcon.sprite = art;
            chipIcon.enabled = art != null;
            chipIcon.color = color == RoadTilePalette.RandomMixIndex
                ? Color.white : RoadTilePalette.ColorOf(color);
        }

        if (layButton != null) layButton.interactable = controller.CanLay;
        if (undoButton != null) undoButton.interactable = controller.CanUndo;

        // Rotation is the player's only while the stone is loose; once it locks onto a neighbour the
        // snap decides which way it faces, and a rotate button that did nothing would just confuse.
        bool canTurn = !controller.GhostIsSnapped;
        if (rotateLeftButton != null) rotateLeftButton.interactable = canTurn;
        if (rotateRightButton != null) rotateRightButton.interactable = canTurn;
    }

    private string StatusLine(RoadPavingController.Mode mode)
    {
        if (mode != RoadPavingController.Mode.Laying) return string.Empty;
        switch (controller.BlockReason)
        {
            case RoadPavingController.Block.Overlaps:
                return T("roads.paving.block.overlaps", "There is already a stone there.");
            case RoadPavingController.Block.TooFar:
                return T("roads.paving.block.too_far", "Walk closer to lay a stone there.");
            case RoadPavingController.Block.TooSteep:
                return T("roads.paving.block.too_steep", "The ground is too uneven there.");
            case RoadPavingController.Block.OffTerrain:
                return T("roads.paving.block.off_terrain", "Aim at the ground to lay a stone.");
            case RoadPavingController.Block.CannotAfford:
                return T("roads.paving.block.coins", "Not enough Noor coins for this stone.");
            case RoadPavingController.Block.TileLimit:
                return T("roads.paving.block.limit", "You have laid as many stones as the garden holds.");
            default:
                return controller.GhostIsSnapped
                    ? T("roads.paving.snapped", "Snapped to the stone beside it.")
                    : string.Empty;
        }
    }

    /// <summary>A swatch's name in the player's language, falling back to the palette's English.</summary>
    private static string ColorLabel(int colorIndex)
    {
        string english = RoadTilePalette.NameOf(colorIndex);
        return T("roads.paving.color." + english.ToLowerInvariant(), english);
    }

    private static void Set(TMP_Text label, string text)
    {
        if (label != null) label.text = text;
    }

    private static string T(string key, string english) =>
        LocalizationManager.Instance != null ? LocalizationManager.Instance.GetOrDefault(key, english) : english;
}
