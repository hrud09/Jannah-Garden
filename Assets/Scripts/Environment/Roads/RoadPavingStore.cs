using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Colorful palette for hand-laid garden tiles. Index 0 is Natural Stone (white tint) so older saves
/// without a saved color index remain unchanged; indices 1..N are vibrant, garden-friendly stone tints.
/// </summary>
public static class RoadTilePalette
{
    public const int RandomMixIndex = -1;

    public readonly struct Swatch
    {
        public readonly string name;
        public readonly Color color;

        public Swatch(string name, byte r, byte g, byte b)
        {
            this.name = name;
            this.color = new Color32(r, g, b, 255);
        }
    }

    public static readonly Swatch[] Swatches =
    {
        new Swatch("Natural",    0xFF, 0xFF, 0xFF),
        new Swatch("Turquoise",  0x38, 0xC6, 0xB8),
        new Swatch("Terracotta", 0xE0, 0x6D, 0x44),
        new Swatch("Amber",      0xF0, 0xB8, 0x3C),
        new Swatch("Emerald",    0x2F, 0xA8, 0x66),
        new Swatch("Rose",       0xE8, 0x74, 0x9A),
        new Swatch("Sapphire",   0x3B, 0x82, 0xD6),
        new Swatch("Amethyst",   0x9B, 0x6B, 0xCE),
        new Swatch("Coral",      0xF2, 0x79, 0x66),
        new Swatch("Jade",       0x6B, 0xD4, 0x9E),
        new Swatch("Azure",      0x5C, 0xB8, 0xF0),
        new Swatch("Marigold",   0xF5, 0x96, 0x2A),
        new Swatch("Crimson",    0xD6, 0x45, 0x5D),
    };

    public static int Count => Swatches.Length;

    public static Color ColorOf(int index)
    {
        if (index < 0 || index >= Swatches.Length) return Color.white;
        return Swatches[index].color;
    }

    public static string NameOf(int index)
    {
        if (index == RandomMixIndex) return "Mix";
        if (index < 0 || index >= Swatches.Length) return "Natural";
        return Swatches[index].name;
    }

    /// <summary>Picks a random colorful swatch (skipping Natural), avoiding repeating <paramref name="previous"/>.</summary>
    public static int PickRandomColorful(int previous = -1)
    {
        if (Swatches.Length <= 2) return Swatches.Length - 1;
        int picked = UnityEngine.Random.Range(1, Swatches.Length);
        if (picked == previous)
            picked = 1 + (picked % (Swatches.Length - 1));
        return picked;
    }
}

/// <summary>One tile the player laid by hand. Flat data: this is what goes in the save file.</summary>
[Serializable]
public class PavedTile
{
    public int type;
    public float x, y, z;

    /// <summary>Degrees about Y.</summary>
    public float yaw;

    /// <summary>Index into <see cref="RoadTilePalette.Swatches"/>. Defaults to 0 (Natural) for older saves.</summary>
    public int colorIndex;

    public Vector3 Position => new Vector3(x, y, z);
}

[Serializable]
public class RoadPavingSaveData
{
    public List<PavedTile> tiles = new List<PavedTile>();

    /// <summary>
    /// The colour the player last chose for each tile type, indexed by tile type. A stone keeps the
    /// colour they picked for it, so the flagstones stay terracotta and the hexagons stay turquoise
    /// without them setting it again every time they open the tray.
    ///
    /// <para>Empty or short for a save written before per-tile colour; missing entries read as
    /// <see cref="RoadTilePalette.RandomMixIndex"/>, which is where the panel started anyway.</para>
    /// </summary>
    public List<int> tileColors = new List<int>();
}

/// <summary>
/// Every tile the player has laid by hand: the record of them, the lookup that lets a new tile find its
/// neighbours, and the instanced draw that puts them on the ground.
///
/// <para>Hand-laid tiles are not GameObjects. A garden paved tile by tile runs to thousands of them, and
/// thousands of transforms with renderers would cost more than the rest of the game put together. They
/// live here as <see cref="PavedTile"/> records, are grouped into per-type chunks of matrices, and go
/// out through <see cref="Graphics.RenderMeshInstanced"/> exactly as the baked roads in
/// <see cref="RoadDecorationManager"/> do — the two sets share a mesh, a material and a draw path, so a
/// stretch the player paved and a stretch they bought read as the same road.</para>
/// </summary>
[DefaultExecutionOrder(-49)]
public class RoadPavingStore : MonoBehaviour
{
    public static RoadPavingStore Instance { get; private set; }

    private const string SaveKey = "road_paving";

    /// <summary>Side of one bucket in the neighbour lookup, metres. A shade over the widest tile.</summary>
    private const float HashCell = 1.5f;

    /// <summary>Tiles per instanced draw.</summary>
    private const int MaxPerDraw = 500;

    /// <summary>Side of one render chunk, metres. Bigger than the bake's: hand-laid tiles are sparser.</summary>
    private const float ChunkSize = 24f;

    [SerializeField] private RoadTileLayout layout;

    /// <summary>Raised whenever a tile is laid or lifted.</summary>
    public event Action Changed;

    private readonly RoadPavingSaveData _data = new RoadPavingSaveData();
    private readonly Dictionary<Vector2Int, List<int>> _hash = new Dictionary<Vector2Int, List<int>>();

    private struct PavedChunk
    {
        public int tileType;
        public int colorIndex;
        public Bounds bounds;
        public Matrix4x4[] matrices;
    }

    private readonly struct ChunkKey : IEquatable<ChunkKey>
    {
        public readonly int tileType;
        public readonly int colorIndex;
        public readonly int cx;
        public readonly int cz;

        public ChunkKey(int tileType, int colorIndex, int cx, int cz)
        {
            this.tileType = tileType;
            this.colorIndex = colorIndex;
            this.cx = cx;
            this.cz = cz;
        }

        public bool Equals(ChunkKey other) =>
            tileType == other.tileType && colorIndex == other.colorIndex && cx == other.cx && cz == other.cz;

        public override bool Equals(object obj) => obj is ChunkKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = tileType;
                h = (h * 397) ^ colorIndex;
                h = (h * 397) ^ cx;
                h = (h * 397) ^ cz;
                return h;
            }
        }
    }

    private readonly List<PavedChunk> _chunks = new List<PavedChunk>();
    private bool _chunksDirty = true;
    private float _nextSave;
    private bool _savePending;

    private readonly Plane[] _planes = new Plane[6];
    private Camera _cam;
    private Terrain _terrain;
    private MaterialPropertyBlock _mpb;

    public RoadTileLayout Layout => layout;
    public IReadOnlyList<PavedTile> Tiles => _data.tiles;
    public int TileCount => _data.tiles.Count;

    public bool AtTileLimit => layout != null && _data.tiles.Count >= Mathf.Max(1, layout.handTileLimit);

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(this);
            return;
        }
        Instance = this;

        if (layout == null && RoadDecorationManager.Instance != null)
            layout = RoadDecorationManager.Instance.Layout;

        CloudSave.Register(SaveKey, HandleCloudData);
        RoadPavingSaveData saved = SaveSystem.Load<RoadPavingSaveData>(SaveKey);
        if (saved != null) Adopt(saved);
    }

    private void OnDestroy()
    {
        if (Instance != this) return;
        Instance = null;
        CloudSave.Unregister(SaveKey, HandleCloudData);
        if (_savePending) WriteSave();
    }

    private void OnApplicationPause(bool paused)
    {
        if (paused && _savePending) WriteSave();
    }

    // ─── Tiles ─────────────────────────────────────────────────────────────────

    public PavedTile Add(int type, Vector3 position, float yaw, int colorIndex = 0)
    {
        var tile = new PavedTile
        {
            type = type,
            x = position.x,
            y = position.y,
            z = position.z,
            yaw = yaw,
            colorIndex = colorIndex,
        };
        _data.tiles.Add(tile);
        Index(_data.tiles.Count - 1, tile);
        MarkDirty();
        return tile;
    }

    /// <summary>
    /// Computes a tile's world rotation so it sits flush with the terrain slope at <paramref name="centre"/>
    /// while preserving its horizontal <paramref name="yaw"/>.
    /// </summary>
    public static Quaternion AlignToTerrain(Terrain terrain, Vector2 centre, float yaw)
    {
        Quaternion yawRot = Quaternion.Euler(0f, yaw, 0f);
        if (terrain == null || terrain.terrainData == null) return yawRot;

        TerrainData td = terrain.terrainData;
        Vector3 tp = terrain.transform.position;
        float u = Mathf.Clamp01((centre.x - tp.x) / td.size.x);
        float v = Mathf.Clamp01((centre.y - tp.z) / td.size.z);
        Vector3 normal = td.GetInterpolatedNormal(u, v).normalized;
        return Quaternion.FromToRotation(Vector3.up, normal) * yawRot;
    }

    public bool Remove(PavedTile tile)
    {
        int i = _data.tiles.IndexOf(tile);
        if (i < 0) return false;
        _data.tiles.RemoveAt(i);
        Reindex();
        MarkDirty();
        return true;
    }

    /// <summary>The tile nearest this spot within <paramref name="radius"/> metres, or null.</summary>
    public PavedTile NearestTile(Vector3 world, float radius)
    {
        PavedTile best = null;
        float bestSqr = radius * radius;
        foreach (int i in Near(new Vector2(world.x, world.z), radius))
        {
            PavedTile t = _data.tiles[i];
            float dx = t.x - world.x, dz = t.z - world.z;
            float d = dx * dx + dz * dz;
            if (d >= bestSqr) continue;
            bestSqr = d;
            best = t;
        }
        return best;
    }

    /// <summary>Indices of every tile whose centre is within <paramref name="radius"/> of <paramref name="p"/>.</summary>
    public List<int> Near(Vector2 p, float radius)
    {
        var found = new List<int>();
        int r = Mathf.CeilToInt(radius / HashCell);
        Vector2Int c = Cell(p);
        float r2 = radius * radius;
        for (int dx = -r; dx <= r; dx++)
        for (int dz = -r; dz <= r; dz++)
        {
            if (!_hash.TryGetValue(new Vector2Int(c.x + dx, c.y + dz), out List<int> bucket)) continue;
            foreach (int i in bucket)
            {
                PavedTile t = _data.tiles[i];
                float ddx = t.x - p.x, ddz = t.z - p.y;
                if (ddx * ddx + ddz * ddz <= r2) found.Add(i);
            }
        }
        return found;
    }

    // ─── Per-tile colour ───────────────────────────────────────────────────────

    /// <summary>The colour chosen for this tile type, or Mix if they have not chosen one.</summary>
    public int GetTileColor(int tileType)
    {
        if (tileType < 0 || _data.tileColors == null || tileType >= _data.tileColors.Count)
            return RoadTilePalette.RandomMixIndex;
        int c = _data.tileColors[tileType];
        if (c == RoadTilePalette.RandomMixIndex) return c;
        return c >= 0 && c < RoadTilePalette.Count ? c : RoadTilePalette.RandomMixIndex;
    }

    /// <summary>Remembers the colour for this tile type and queues it for the save file.</summary>
    public void SetTileColor(int tileType, int colorIndex)
    {
        if (tileType < 0) return;
        if (colorIndex != RoadTilePalette.RandomMixIndex &&
            (colorIndex < 0 || colorIndex >= RoadTilePalette.Count))
            return;

        if (_data.tileColors == null) _data.tileColors = new List<int>();
        while (_data.tileColors.Count <= tileType) _data.tileColors.Add(RoadTilePalette.RandomMixIndex);
        if (_data.tileColors[tileType] == colorIndex) return;

        _data.tileColors[tileType] = colorIndex;
        // Only the choice changed, not a tile on the ground: no chunk rebuild, just a delayed write.
        _savePending = true;
        _nextSave = Time.unscaledTime + 2f;
    }

    public PavedTile TileAt(int index) => index >= 0 && index < _data.tiles.Count ? _data.tiles[index] : null;

    private static Vector2Int Cell(Vector2 p) =>
        new Vector2Int(Mathf.FloorToInt(p.x / HashCell), Mathf.FloorToInt(p.y / HashCell));

    private void Index(int i, PavedTile t)
    {
        Vector2Int c = Cell(new Vector2(t.x, t.z));
        if (!_hash.TryGetValue(c, out List<int> bucket)) _hash[c] = bucket = new List<int>();
        bucket.Add(i);
    }

    private void Reindex()
    {
        _hash.Clear();
        for (int i = 0; i < _data.tiles.Count; i++) Index(i, _data.tiles[i]);
    }

    // ─── Saving ────────────────────────────────────────────────────────────────

    private void MarkDirty()
    {
        _chunksDirty = true;
        _savePending = true;
        // Laying a tile is a one-tap action the player repeats quickly; writing the whole file on each
        // one would hitch. Coalesce into a write a couple of seconds after the last tile.
        _nextSave = Time.unscaledTime + 2f;
        Changed?.Invoke();
    }

    private void Update()
    {
        if (_savePending && Time.unscaledTime >= _nextSave) WriteSave();
    }

    private void WriteSave()
    {
        _savePending = false;
        CloudSave.Save(SaveKey, _data);
    }

    private void HandleCloudData(string json)
    {
        if (string.IsNullOrEmpty(json)) return;
        RoadPavingSaveData saved = SaveSystem.FromJson<RoadPavingSaveData>(json, SaveKey);
        // The cloud copy is the whole picture, not an increment: a tile lifted on another device has to
        // disappear here too, so this replaces rather than merges. Local work still in flight is written
        // back on the next tile, which is the same race every other placement in the game runs.
        if (saved != null) Adopt(saved);
    }

    private void Adopt(RoadPavingSaveData saved)
    {
        _data.tiles.Clear();
        if (saved.tiles != null) _data.tiles.AddRange(saved.tiles);
        _data.tileColors.Clear();
        if (saved.tileColors != null) _data.tileColors.AddRange(saved.tileColors);
        Reindex();
        _chunksDirty = true;
        Changed?.Invoke();
    }

    // ─── Drawing ───────────────────────────────────────────────────────────────

    private void RebuildChunks()
    {
        _chunksDirty = false;
        _chunks.Clear();
        if (layout == null || _data.tiles.Count == 0) return;

        if (_terrain == null) _terrain = Terrain.activeTerrain;

        // Bucket by (tile type, color swatch, coarse ground chunk) so each draw is one mesh + color over tight bounds.
        var buckets = new Dictionary<ChunkKey, List<Matrix4x4>>();
        foreach (PavedTile t in _data.tiles)
        {
            var key = new ChunkKey(t.type, t.colorIndex,
                                   Mathf.FloorToInt(t.x / ChunkSize),
                                   Mathf.FloorToInt(t.z / ChunkSize));
            if (!buckets.TryGetValue(key, out List<Matrix4x4> list)) buckets[key] = list = new List<Matrix4x4>();
            // Tiles always lie on the ground, so follow today's: a tile laid before the terrain was reshaped
            // carries the old height in its save.
            if (_terrain != null)
                t.y = _terrain.SampleHeight(t.Position) + _terrain.transform.position.y + layout.handLift;
            Quaternion rot = AlignToTerrain(_terrain, new Vector2(t.x, t.z), t.yaw);
            list.Add(Matrix4x4.TRS(t.Position, rot, Vector3.one));
        }

        foreach (KeyValuePair<ChunkKey, List<Matrix4x4>> kv in buckets)
        {
            List<Matrix4x4> list = kv.Value;
            for (int start = 0; start < list.Count; start += MaxPerDraw)
            {
                int n = Mathf.Min(MaxPerDraw, list.Count - start);
                var m = new Matrix4x4[n];
                list.CopyTo(start, m, 0, n);

                var b = new Bounds(new Vector3(m[0].m03, m[0].m13, m[0].m23), Vector3.one * 0.1f);
                for (int i = 1; i < n; i++) b.Encapsulate(new Vector3(m[i].m03, m[i].m13, m[i].m23));
                b.Expand(1.2f); // the tiles own footprint, plus a margin so culling never clips an edge

                _chunks.Add(new PavedChunk
                {
                    tileType = kv.Key.tileType,
                    colorIndex = kv.Key.colorIndex,
                    bounds = b,
                    matrices = m,
                });
            }
        }
    }

    private void LateUpdate()
    {
        if (layout == null || layout.material == null) return;
        if (_chunksDirty) RebuildChunks();
        if (_chunks.Count == 0) return;

        if (_cam == null || !_cam.isActiveAndEnabled) _cam = Camera.main;
        if (_cam == null) return;
        if (_mpb == null) _mpb = new MaterialPropertyBlock();

        GeometryUtility.CalculateFrustumPlanes(_cam, _planes);
        Vector3 eye = _cam.transform.position;
        float lodSqr = layout.lodDistance * layout.lodDistance;
        float cullSqr = layout.cullDistance * layout.cullDistance;

        var rp = new RenderParams(layout.material)
        {
            camera = _cam,
            shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off,
            receiveShadows = true,
            layer = gameObject.layer,
            matProps = _mpb,
        };

        foreach (PavedChunk chunk in _chunks)
        {
            float d = chunk.bounds.SqrDistance(eye);
            if (d > cullSqr) continue;
            if (!GeometryUtility.TestPlanesAABB(_planes, chunk.bounds)) continue;

            Mesh[] set = d < lodSqr ? layout.nearMeshes : layout.farMeshes;
            if (set == null || chunk.tileType >= set.Length || set[chunk.tileType] == null) set = layout.nearMeshes;
            if (set == null || chunk.tileType >= set.Length) continue;
            Mesh mesh = set[chunk.tileType];
            if (mesh == null) continue;

            Color tint = RoadTilePalette.ColorOf(chunk.colorIndex);
            _mpb.SetColor("_BaseColor", tint);
            _mpb.SetColor("_Color", tint);

            Graphics.RenderMeshInstanced(rp, mesh, 0, chunk.matrices);
        }
    }
}
