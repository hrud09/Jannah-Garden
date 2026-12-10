using System;
using UnityEngine;

/// <summary>
/// Laying paving stones by hand, from the player's side: pick a stone, put it down, keep going.
///
/// <para>Two steps, and no marking out beforehand — the player chooses one of the Garden Tiles and
/// then places it wherever they like in reach. A ghost of the stone follows the crosshair. Near a
/// stone already down it locks corner to corner against it (<see cref="RoadTileSnapper"/>) and turns
/// so the two run flush; out in the open it sits where they are aiming, turned the way they are
/// holding it. That is what lets a path grow stone by stone and still come out straight, without the
/// player lining anything up themselves.</para>
///
/// <para>Every stone is bought as it is laid, and the one just laid can be lifted for a full refund.
/// The stones themselves go to <see cref="RoadPavingStore"/>, which keeps them as matrices rather
/// than objects and draws them with the roads bought from the shop.</para>
/// </summary>
public class RoadPavingController : MonoBehaviour
{
    public static RoadPavingController Instance { get; private set; }

    public enum Mode { Off, Choosing, Laying }

    /// <summary>Why the stone under the crosshair cannot be laid right now.</summary>
    public enum Block { None, Overlaps, TooFar, TooSteep, OffTerrain, CannotAfford, TileLimit }

    [Header("Scene")]
    [SerializeField] private Terrain terrain;
    [SerializeField] private TerrainCollider terrainCollider;

    [Tooltip("The same crosshair the item placement uses — the stone is laid where this points.")]
    [SerializeField] private RectTransform crosshairRect;

    [Header("Ghost")]
    [Tooltip("Material the ghost stone is drawn with. Tinted per state through a property block.")]
    [SerializeField] private Material ghostMaterial;

    [SerializeField] private Color ghostFreeTint = new Color(0.72f, 0.92f, 0.70f, 0.55f);
    [SerializeField] private Color ghostSnappedTint = new Color(1f, 0.86f, 0.45f, 0.75f);
    [SerializeField] private Color ghostBlockedTint = new Color(0.95f, 0.42f, 0.38f, 0.55f);

    [Header("Rules")]
    [Tooltip("How far from the player a stone may be laid, metres.")]
    [SerializeField] private float reach = 14f;

    [Tooltip("Steepest ground a stone may be laid on, in degrees. A stone pasted flat onto a bank " +
             "floats at one end however well it snapped.")]
    [Range(0f, 90f)]
    [SerializeField] private float maxSlopeDegrees = 32f;

    /// <summary>Raised when the mode changes, so the panel can show the right step.</summary>
    public event Action<Mode> ModeChanged;

    /// <summary>Raised whenever the readouts change — the cost, why a stone is refused.</summary>
    public event Action Readout;

    private Mode _mode = Mode.Off;
    private Camera _cam;
    private GameObject _ghost;
    private MeshFilter _ghostFilter;
    private MeshRenderer _ghostRenderer;
    private MaterialPropertyBlock _block;

    private int _tileType;
    private int _selectedColorIndex = RoadTilePalette.RandomMixIndex;
    private int _nextRandomColorIndex = 1;
    private float _freeYaw;
    private RoadTileFit _fit;
    private Block _why = Block.None;
    private bool _fitValid;

    /// <summary>The last stone laid, so it can be lifted again for nothing.</summary>
    private PavedTile _lastLaid;

    public Mode CurrentMode => _mode;
    public Block BlockReason => _why;
    public int TileType => _tileType;
    public int SelectedColorIndex => _selectedColorIndex;
    public int ActiveColorIndex =>
        _selectedColorIndex == RoadTilePalette.RandomMixIndex ? _nextRandomColorIndex : _selectedColorIndex;
    public bool CanUndo => _lastLaid != null;

    private RoadPavingStore Store => RoadPavingStore.Instance;
    private RoadTileLayout Layout => Store != null ? Store.Layout : null;

    /// <summary>What the next stone costs.</summary>
    public int TileCost => Layout != null ? Layout.CostOf(_tileType) : 0;

    /// <summary>Stones laid by hand so far.</summary>
    public int TilesLaid => Store != null ? Store.TileCount : 0;

    public bool CanLay => _mode == Mode.Laying && _fitValid && _why == Block.None;

    /// <summary>True while the ghost is locked onto a neighbour, so the UI can grey out the rotation.</summary>
    public bool GhostIsSnapped => _fitValid && _fit.snapped;

    public float FreeYaw => _freeYaw;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(this);
            return;
        }
        Instance = this;
        _block = new MaterialPropertyBlock();

        if (terrain == null && terrainCollider != null) terrain = terrainCollider.GetComponent<Terrain>();
        if (terrainCollider == null && terrain != null) terrainCollider = terrain.GetComponent<TerrainCollider>();
        _nextRandomColorIndex = RoadTilePalette.PickRandomColorful();
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    // ─── Modes ─────────────────────────────────────────────────────────────────

    /// <summary>Opens paving at the tile tray.</summary>
    public void Open()
    {
        if (Store == null || Layout == null)
        {
            Debug.LogError("[Roads] Paving opened with no RoadPavingStore or no layout in the scene.");
            return;
        }
        _lastLaid = null;
        SetMode(Mode.Choosing);
    }

    public void Close()
    {
        SetMode(Mode.Off);
        _lastLaid = null;
        DestroyGhost();
    }

    /// <summary>Chooses the stone and moves on to laying it.</summary>
    public void ChooseTile(int tileType)
    {
        if (Layout == null || tileType < 0 || tileType >= Layout.TileTypeCount) return;
        _tileType = tileType;
        GameSfx.Play(SoundEffect.ItemSelect);
        BuildGhost();
        SetMode(Mode.Laying);
        Readout?.Invoke();
    }

    /// <summary>Chooses the tile color swatch, or <see cref="RoadTilePalette.RandomMixIndex"/> for random mix.</summary>
    public void ChooseColor(int colorIndex)
    {
        if (colorIndex != RoadTilePalette.RandomMixIndex &&
            (colorIndex < 0 || colorIndex >= RoadTilePalette.Count))
            return;
        _selectedColorIndex = colorIndex;
        if (_selectedColorIndex == RoadTilePalette.RandomMixIndex)
            _nextRandomColorIndex = RoadTilePalette.PickRandomColorful(_nextRandomColorIndex);
        GameSfx.Play(SoundEffect.ItemSelect);
        Readout?.Invoke();
    }

    /// <summary>Back from laying to the tile tray.</summary>
    public void BackToChoosing()
    {
        if (_mode != Mode.Laying) return;
        DestroyGhost();
        SetMode(Mode.Choosing);
    }

    private void SetMode(Mode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        ModeChanged?.Invoke(mode);
        Readout?.Invoke();
    }

    // ─── Laying ────────────────────────────────────────────────────────────────

    private void Update()
    {
        if (_mode != Mode.Laying) return;
        UpdateGhost();
    }

    private void UpdateGhost()
    {
        if (_ghost == null || crosshairRect == null) return;

        _fitValid = false;
        _why = Block.None;

        if (!RaycastGround(crosshairRect.position, out Vector3 hit))
        {
            _ghost.SetActive(false);
            _why = Block.OffTerrain;
            Readout?.Invoke();
            return;
        }

        var aim = new Vector2(hit.x, hit.z);
        _fit = RoadTileSnapper.Fit(Store, Layout, _tileType, aim, _freeYaw);

        Vector3 pos = Ground(_fit.centre);
        Quaternion rot = RoadPavingStore.AlignToTerrain(terrain, _fit.centre, _fit.yaw);

        _ghost.SetActive(true);
        _ghost.transform.SetPositionAndRotation(pos, rot);

        _why = Evaluate(_fit, pos);
        _fitValid = true;

        Color tint;
        if (_why != Block.None)
        {
            tint = ghostBlockedTint;
        }
        else
        {
            Color swatch = RoadTilePalette.ColorOf(ActiveColorIndex);
            float alpha = _fit.snapped ? 0.88f : 0.72f;
            tint = new Color(swatch.r, swatch.g, swatch.b, alpha);
        }
        if (_ghostRenderer != null)
        {
            _ghostRenderer.GetPropertyBlock(_block);
            _block.SetColor("_BaseColor", tint);
            _block.SetColor("_Color", tint);
            _ghostRenderer.SetPropertyBlock(_block);
        }

        Readout?.Invoke();
    }

    /// <summary>Where a stone centred here sits: on the terrain, raised by the layout's lift.</summary>
    private Vector3 Ground(Vector2 centre)
    {
        float y = terrain != null
            ? terrain.SampleHeight(new Vector3(centre.x, 0f, centre.y)) + terrain.transform.position.y
            : 0f;
        return new Vector3(centre.x, y + (Layout != null ? Layout.handLift : 0.045f), centre.y);
    }

    private Block Evaluate(RoadTileFit fit, Vector3 position)
    {
        if (Store.AtTileLimit) return Block.TileLimit;
        if (fit.blocked) return Block.Overlaps;

        Transform player = TargetDirectionController.Instance != null
            ? TargetDirectionController.Instance.transform : null;
        if (player != null)
        {
            float dx = position.x - player.position.x, dz = position.z - player.position.z;
            if (dx * dx + dz * dz > reach * reach) return Block.TooFar;
        }

        if (terrain != null && IsTooSteep(fit)) return Block.TooSteep;

        if (NoorCoinManager.Instance != null && !NoorCoinManager.Instance.CanAfford(TileCost))
            return Block.CannotAfford;

        return Block.None;
    }

    /// <summary>
    /// Compares the ground height under the stone's own corners rather than reading the terrain's
    /// slope at its centre: what matters is whether this particular stone would sit flat, and a long
    /// brick bridges a dip a round one would not notice.
    /// </summary>
    private bool IsTooSteep(RoadTileFit fit)
    {
        RoadTileFootprint f = Layout.FootprintOf(_tileType);
        if (f == null) return false;

        float lowest = float.MaxValue, highest = float.MinValue;
        foreach (Vector2 local in f.points)
        {
            Vector2 corner = fit.centre + RoadTileSnapper.Rotate(local, fit.yaw);
            float y = terrain.SampleHeight(new Vector3(corner.x, 0f, corner.y));
            lowest = Mathf.Min(lowest, y);
            highest = Mathf.Max(highest, y);
        }

        float span = Mathf.Max(0.05f, f.radius * 2f);
        return Mathf.Atan2(highest - lowest, span) * Mathf.Rad2Deg > maxSlopeDegrees;
    }

    /// <summary>Buys and lays the stone under the crosshair.</summary>
    public void LayTile()
    {
        if (_mode != Mode.Laying || !_fitValid)
        {
            GameSfx.Play(SoundEffect.ItemPlaceBlocked);
            return;
        }

        if (_why == Block.CannotAfford)
        {
            if (NoorCoinStorePopup.Instance != null) NoorCoinStorePopup.Instance.Open();
            else GameSfx.Play(SoundEffect.ItemPlaceBlocked);
            return;
        }
        if (_why != Block.None)
        {
            GameSfx.Play(SoundEffect.ItemPlaceBlocked);
            return;
        }

        int cost = TileCost;
        if (NoorCoinManager.Instance != null &&
            !NoorCoinManager.Instance.TrySpend(cost, GameEvents.CoinSink.ShopPurchase, RoadTileItemId(_tileType)))
        {
            if (NoorCoinStorePopup.Instance != null) NoorCoinStorePopup.Instance.Open();
            return;
        }

        int colorIdx = ActiveColorIndex;
        _lastLaid = Store.Add(_tileType, Ground(_fit.centre), _fit.yaw, colorIdx);
        if (_selectedColorIndex == RoadTilePalette.RandomMixIndex)
            _nextRandomColorIndex = RoadTilePalette.PickRandomColorful(colorIdx);
        GameSfx.Play(SoundEffect.ItemPlace);
        Readout?.Invoke();
    }

    /// <summary>
    /// Lifts the stone just laid and gives the coins back in full — the player has not moved on yet,
    /// so this is a correction rather than a sale.
    /// </summary>
    public void UndoLastTile()
    {
        if (_lastLaid == null) return;
        PavedTile tile = _lastLaid;
        _lastLaid = null;
        if (!Store.Remove(tile)) return;

        if (NoorCoinManager.Instance != null)
            NoorCoinManager.Instance.Earn(Layout.CostOf(tile.type), true, GameEvents.CoinSource.Refund,
                                          RoadTileItemId(tile.type));
        GameSfx.Play(SoundEffect.ItemPickUp);
        Readout?.Invoke();
    }

    /// <summary>Turns the stone the player is holding. Ignored while it is locked onto a neighbour.</summary>
    public void SetFreeYaw(float degrees)
    {
        _freeYaw = Mathf.Repeat(degrees, 360f);
        Readout?.Invoke();
    }

    public void NudgeYaw(float degrees)
    {
        SetFreeYaw(_freeYaw + degrees);
        GameSfx.Play(SoundEffect.ItemRotate);
    }

    private static string RoadTileItemId(int tileType) => "road_tile_" + tileType;

    // ─── Ghost ─────────────────────────────────────────────────────────────────

    private void BuildGhost()
    {
        if (Layout == null) return;
        if (_ghost == null)
        {
            _ghost = new GameObject("Road Tile Ghost") { layer = gameObject.layer };
            _ghost.transform.SetParent(transform, false);
            _ghostFilter = _ghost.AddComponent<MeshFilter>();
            _ghostRenderer = _ghost.AddComponent<MeshRenderer>();
            _ghostRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _ghostRenderer.receiveShadows = false;
        }
        _ghostRenderer.sharedMaterial = ghostMaterial != null ? ghostMaterial : Layout.material;
        _ghostFilter.sharedMesh = _tileType < Layout.nearMeshes.Length ? Layout.nearMeshes[_tileType] : null;
        _ghost.SetActive(true);
    }

    private void DestroyGhost()
    {
        if (_ghost == null) return;
        Destroy(_ghost);
        _ghost = null;
        _ghostFilter = null;
        _ghostRenderer = null;
        _fitValid = false;
    }

    // ─── Ground ────────────────────────────────────────────────────────────────

    private bool RaycastGround(Vector2 screen, out Vector3 hit)
    {
        hit = Vector3.zero;
        if (_cam == null || !_cam.isActiveAndEnabled) _cam = Camera.main;
        if (_cam == null || terrainCollider == null) return false;

        Ray ray = _cam.ScreenPointToRay(screen);
        if (!terrainCollider.Raycast(ray, out RaycastHit info, 1000f)) return false;
        hit = info.point;
        return true;
    }
}
