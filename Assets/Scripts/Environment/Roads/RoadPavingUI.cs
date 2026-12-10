using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The panel the player lays paving stones from: the stone tray, the price, and why a stone will not
/// go down where they are pointing.
///
/// <para>It owns no rules. Everything it shows it reads back off <see cref="RoadPavingController"/>,
/// and every button calls one method on it, so the step the player sees and the mode the game is in
/// cannot drift apart.</para>
/// </summary>
public class RoadPavingUI : MonoBehaviour
{
    [SerializeField] private RoadPavingController controller;

    [Header("Panel")]
    [SerializeField] private GameObject panelRoot;
    [SerializeField] private Button openButton;
    [SerializeField] private Button closeButton;
    [SerializeField] private TMP_Text stepTitle;
    [SerializeField] private TMP_Text stepHint;
    [SerializeField] private TMP_Text statusText;

    [Header("Step 1 — choose")]
    [SerializeField] private GameObject chooseGroup;
    [SerializeField] private RectTransform tileTray;
    [SerializeField] private Button tileButtonTemplate;

    [Header("Step 2 — lay")]
    [SerializeField] private GameObject layGroup;
    [SerializeField] private RectTransform colorTray;
    [SerializeField] private Button colorButtonTemplate;
    [SerializeField] private Button layButton;
    [SerializeField] private Button undoButton;
    [SerializeField] private Button rotateLeftButton;
    [SerializeField] private Button rotateRightButton;
    [SerializeField] private Button changeTileButton;
    [SerializeField] private TMP_Text tileReadout;
    [SerializeField] private TMP_Text costReadout;

    [Tooltip("Degrees one tap of the rotate buttons turns a stone that is not locked to a neighbour.")]
    [SerializeField] private float rotateStep = 15f;

    private readonly List<Button> _tileButtons = new List<Button>();
    private readonly List<(int colorIndex, Button button)> _colorButtons = new List<(int, Button)>();
    private bool _built;
    private bool _colorsBuilt;

    private void Awake()
    {
        if (controller == null) controller = RoadPavingController.Instance;
        if (panelRoot != null) panelRoot.SetActive(false);
        if (tileButtonTemplate != null) tileButtonTemplate.gameObject.SetActive(false);
        if (colorButtonTemplate != null) colorButtonTemplate.gameObject.SetActive(false);

        Bind(openButton, Open);
        Bind(closeButton, Close);
        Bind(layButton, () => controller.LayTile());
        Bind(undoButton, () => controller.UndoLastTile());
        Bind(changeTileButton, () => controller.BackToChoosing());
        Bind(rotateLeftButton, () => controller.NudgeYaw(-rotateStep));
        Bind(rotateRightButton, () => controller.NudgeYaw(rotateStep));
    }

    private void OnEnable()
    {
        if (controller == null) controller = RoadPavingController.Instance;
        if (controller == null) return;
        controller.ModeChanged += OnModeChanged;
        controller.Readout += Refresh;
    }

    private void OnDisable()
    {
        if (controller == null) return;
        controller.ModeChanged -= OnModeChanged;
        controller.Readout -= Refresh;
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
        BuildColorTray();
        if (panelRoot != null) panelRoot.SetActive(true);
        GameSfx.Play(SoundEffect.PanelOpen);
        controller.Open();
        Refresh();
    }

    public void Close()
    {
        if (controller != null) controller.Close();
        if (panelRoot != null) panelRoot.SetActive(false);
        GameSfx.Play(SoundEffect.PanelClose);
    }

    private void OnModeChanged(RoadPavingController.Mode mode)
    {
        if (mode == RoadPavingController.Mode.Off && panelRoot != null) panelRoot.SetActive(false);
        Refresh();
    }

    // ─── Tile tray ─────────────────────────────────────────────────────────────

    private void BuildTileTray()
    {
        if (_built || tileTray == null || tileButtonTemplate == null) return;
        RoadTileLayout layout = RoadPavingStore.Instance != null ? RoadPavingStore.Instance.Layout : null;
        if (layout == null) return;

        for (int i = 0; i < layout.TileTypeCount; i++)
        {
            int type = i;
            Button b = Instantiate(tileButtonTemplate, tileTray);
            b.gameObject.SetActive(true);
            b.gameObject.name = "Tile " + layout.NameOf(type);

            TMP_Text[] labels = b.GetComponentsInChildren<TMP_Text>(true);
            if (labels.Length > 0) labels[0].text = layout.NameOf(type);
            if (labels.Length > 1) labels[1].text = layout.CostOf(type).ToString();

            b.onClick.AddListener(() => controller.ChooseTile(type));
            _tileButtons.Add(b);
        }
        _built = true;
    }

    private void BuildColorTray()
    {
        if (_colorsBuilt || colorTray == null || colorButtonTemplate == null) return;

        // First swatch: Random Mix mode
        AddColorButton(RoadTilePalette.RandomMixIndex, "Mix", new Color32(0xF0, 0xC4, 0x52, 0xFF));

        for (int i = 0; i < RoadTilePalette.Count; i++)
        {
            AddColorButton(i, string.Empty, RoadTilePalette.ColorOf(i));
        }

        _colorsBuilt = true;
    }

    private void AddColorButton(int colorIndex, string label, Color swatchColor)
    {
        Button b = Instantiate(colorButtonTemplate, colorTray);
        b.gameObject.SetActive(true);
        b.gameObject.name = "Color " + RoadTilePalette.NameOf(colorIndex);

        Image img = b.targetGraphic as Image ?? b.GetComponent<Image>();
        if (img != null) img.color = swatchColor;

        TMP_Text txt = b.GetComponentInChildren<TMP_Text>(true);
        if (txt != null) txt.text = label;

        b.onClick.AddListener(() => controller.ChooseColor(colorIndex));
        _colorButtons.Add((colorIndex, b));
    }

    // ─── Readouts ──────────────────────────────────────────────────────────────

    private void Refresh()
    {
        if (controller == null) return;
        RoadPavingController.Mode mode = controller.CurrentMode;

        SetActive(chooseGroup, mode == RoadPavingController.Mode.Choosing);
        SetActive(layGroup, mode == RoadPavingController.Mode.Laying);

        switch (mode)
        {
            case RoadPavingController.Mode.Choosing:
                Set(stepTitle, T("roads.paving.step_choose.title", "Choose your stone"));
                Set(stepHint, T("roads.paving.step_choose.hint", "Each stone costs Noor coins to lay."));
                break;
            case RoadPavingController.Mode.Laying:
                Set(stepTitle, T("roads.paving.step_lay.title", "Lay the stones"));
                Set(stepHint, T("roads.paving.step_lay.hint",
                    "Aim beside a stone already down and the next one snaps against its corner."));
                break;
        }

        RefreshLay();
        Set(statusText, StatusLine(mode));
    }

    private void RefreshLay()
    {
        RoadTileLayout layout = RoadPavingStore.Instance != null ? RoadPavingStore.Instance.Layout : null;
        if (layout == null) return;

        string colorName = RoadTilePalette.NameOf(controller.SelectedColorIndex);
        Set(tileReadout, $"{layout.NameOf(controller.TileType)} · {colorName}");
        Set(costReadout, controller.TileCost.ToString());

        int selectedColor = controller.SelectedColorIndex;
        foreach (var entry in _colorButtons)
        {
            if (entry.button == null) continue;
            bool isSelected = entry.colorIndex == selectedColor;
            entry.button.transform.localScale = isSelected ? Vector3.one * 1.22f : Vector3.one * 0.92f;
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

    private static void SetActive(GameObject go, bool on)
    {
        if (go != null && go.activeSelf != on) go.SetActive(on);
    }

    private static void Set(TMP_Text label, string text)
    {
        if (label != null) label.text = text;
    }

    private static string T(string key, string english) =>
        LocalizationManager.Instance != null ? LocalizationManager.Instance.GetOrDefault(key, english) : english;
}
