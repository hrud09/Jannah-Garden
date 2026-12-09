using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

/// <summary>
/// Redesigns the garden's roads with the Garden Tiles set (Assets/3D Assets/Garden Tiles), as shop items.
///
/// <para>Reads the painted road (terrain dirt layer, the same mask <see cref="GardenTerrainRegions"/>
/// uses), splits it into <see cref="SectionCount"/> stretches and lays a different paving pattern in
/// each — honeycomb hexagons, crazy-paving flagstones, basketweave, stepping stones and so on. The
/// result is a <see cref="RoadTileLayout"/> of tile transforms that <see cref="RoadDecorationManager"/>
/// draws instanced, but only for sections the player has bought: every section starts hidden.</para>
///
/// <para>Each section becomes one item in the shop's Roads tab (category <see cref="ShopItemCategory.Roads"/>),
/// whose <see cref="ShopItemData.roadSectionId"/> names it. Safe to re-run: sections, items and icons
/// are matched by id. Section ids are stable as long as the painted roads are — repainting a road can
/// move a section boundary, which shifts tiles between items but keeps purchases (ids) valid.</para>
/// </summary>
public static class GardenRoadTiler
{
    private const string TileFolder = "Assets/3D Assets/Garden Tiles";
    private const string LayoutPath = TileFolder + "/RoadTileLayout.asset";
    private const string MaterialPath = TileFolder + "/M_PathStone_Instanced.mat";
    private const string IconFolder = "Assets/2D Assets/UI/Shop Road Icons";
    private const string ShopPrefabPath = "Assets/Prefabs/UI/In-Game Shop.prefab";

    private const int SectionCount = 8;
    private const float RoadWeight = GardenTerrainRegions.RoadThreshold; // dirt weight that counts as road
    private const float ChunkSize = 16f;
    private const int MaxPerDraw = 1000;
    private const float Gap = 0.05f;      // grout between tiles, metres
    private const float Lift = 0.045f;    // clears terrain bumps under a tile's corners

    private static readonly string[] TileNames = { "Rectangle", "RoundedSquare", "Round", "Hexagon", "Flagstone" };
    private const int Brick = 0, RSquare = 1, Round = 2, Hex = 3, Flag = 4;

    /// <summary>Unscaled half extents of each tile's footprint (from the FBX bounds).</summary>
    private static readonly Vector2[] HalfSize =
    {
        new Vector2(0.45f, 0.23f), new Vector2(0.30f, 0.30f), new Vector2(0.29f, 0.29f),
        new Vector2(0.30f, 0.34f), new Vector2(0.34f, 0.27f),
    };

    private enum Pattern { Honeycomb, CrazyPaving, Basketweave, SteppingStones, BrickBond, GardenSquares, DiamondChecker, Mosaic }

    private struct Style
    {
        public Pattern pattern;
        public string name;
        public string blurb;
        public ShopItemTier tier;
        public int level;
    }

    // One per section, in section order. Cheaper, simpler patterns first.
    private static readonly Style[] Styles =
    {
        new Style { pattern = Pattern.SteppingStones, name = "Stepping Stone", tier = ShopItemTier.Tier1, level = 1,
            blurb = "Round stones set down the middle of the path, one stride apart." },
        new Style { pattern = Pattern.CrazyPaving, name = "Flagstone", tier = ShopItemTier.Tier1, level = 1,
            blurb = "Irregular flagstones laid edge to edge like an old courtyard." },
        new Style { pattern = Pattern.GardenSquares, name = "Garden Square", tier = ShopItemTier.Tier2, level = 2,
            blurb = "Soft-cornered square slabs laid in rows that follow the bend of the road." },
        new Style { pattern = Pattern.BrickBond, name = "Brick Bond", tier = ShopItemTier.Tier2, level = 3,
            blurb = "Long paving bricks in a running bond along the road." },
        new Style { pattern = Pattern.Honeycomb, name = "Honeycomb", tier = ShopItemTier.Tier3, level = 4,
            blurb = "Hexagonal tiles fitted together in a honeycomb." },
        new Style { pattern = Pattern.Basketweave, name = "Basketweave", tier = ShopItemTier.Tier3, level = 5,
            blurb = "Paired bricks turned at right angles, woven like a basket." },
        new Style { pattern = Pattern.DiamondChecker, name = "Diamond", tier = ShopItemTier.Tier4, level = 6,
            blurb = "Square tiles turned on their points in a diamond lattice." },
        new Style { pattern = Pattern.Mosaic, name = "Mosaic", tier = ShopItemTier.Tier4, level = 7,
            blurb = "Every stone in the set — rounds, hexagons and flagstones — in a hand-laid mosaic." },
    };

    private struct Tile
    {
        public int type;
        public Vector2 pos;   // world XZ
        public float yaw;     // degrees
        public float scale;
    }

    /// <summary>The ground a pattern is laid on: a mask, a road direction and a ridge test.</summary>
    private interface IGround
    {
        bool Inside(Vector2 p);
        float Depth(Vector2 p);         // metres from the road edge
        Vector2 Tangent(Vector2 p);     // unit, along the road
        Rect Bounds { get; }
    }

    // =============================================================================================

    [MenuItem("Jannah/Roads/Build Road Tiles")]
    public static void Build()
    {
        Terrain terrain = Terrain.activeTerrain;
        if (terrain == null)
        {
            Debug.LogError("[Roads] No active terrain. Open the Jannah Garden scene.");
            return;
        }

        FixTextureImports();
        Mesh[] near = LoadTileMeshes(out Material sourceMaterial);
        if (near == null) return;

        var map = new RoadMap(terrain);
        int[] sectionOf = map.Partition(SectionCount);

        RoadTileLayout layout = AssetDatabase.LoadAssetAtPath<RoadTileLayout>(LayoutPath);
        if (layout == null)
        {
            layout = ScriptableObject.CreateInstance<RoadTileLayout>();
            AssetDatabase.CreateAsset(layout, LayoutPath);
        }

        layout.nearMeshes = near;
        layout.farMeshes = BuildFarMeshes(near, layout);
        layout.material = EnsureMaterial(sourceMaterial);
        layout.sections = new List<RoadTileSection>();

        var report = new List<string>();
        for (int s = 0; s < SectionCount; s++)
        {
            Style style = Styles[s % Styles.Length];
            var ground = new SectionGround(map, sectionOf, s);
            var rng = new System.Random(7919 * (s + 1));
            List<Tile> tiles = Lay(style.pattern, ground, rng);

            Vector2 c = map.SectionCentroid(sectionOf, s);
            var section = new RoadTileSection
            {
                id = $"road_section_{s + 1}",
                pattern = style.pattern.ToString(),
                displayName = $"{style.name} {Compass(c, map)} Path",
                center = new Vector3(c.x, terrain.SampleHeight(new Vector3(c.x, 0, c.y)), c.y),
                tileCount = tiles.Count,
                chunks = Chunk(tiles, terrain),
            };
            layout.sections.Add(section);
            report.Add($"{section.id}: {section.displayName} — {tiles.Count} tiles in {section.chunks.Count} draws");
        }

        // The player's own paving snaps tiles against each other's outlines, so the outlines have to be
        // re-measured whenever the mesh set changes — here, rather than as a step someone has to
        // remember.
        RoadTileFootprintBaker.Bake(layout);

        EditorUtility.SetDirty(layout);
        AssetDatabase.SaveAssets();

        EnsureSceneManager(layout);
        BuildShopItems(layout, near);

        Debug.Log($"[Roads] Laid {layout.sections.Sum(x => x.tileCount)} tiles in {layout.sections.Count} hidden sections:\n  "
                  + string.Join("\n  ", report));
    }

    [MenuItem("Jannah/Roads/Preview: Pave All Sections (Play Mode)")]
    private static void PreviewAll()
    {
        if (!Application.isPlaying || RoadDecorationManager.Instance == null || RoadDecorationManager.Instance.Layout == null)
        {
            Debug.LogWarning("[Roads] Enter Play Mode in the Jannah Garden scene first. (This saves the unlocks.)");
            return;
        }
        foreach (RoadTileSection s in RoadDecorationManager.Instance.Layout.sections) RoadDecorationManager.Instance.Unlock(s.id);
    }

    [MenuItem("Jannah/Roads/Reset Paved Sections (local save)")]
    private static void ResetSave()
    {
        SaveSystem.Delete("road_sections");
        Debug.Log("[Roads] Local road_sections save deleted. (A cloud copy, if any, will restore it on sync.)");
    }

    // =============================================================================================
    //  Patterns
    // =============================================================================================

    private static List<Tile> Lay(Pattern pattern, IGround g, System.Random rng)
    {
        switch (pattern)
        {
            case Pattern.Honeycomb: return HexLattice(g, 1.5f);
            case Pattern.Basketweave: return Basketweave(g, 1.4f);
            case Pattern.DiamondChecker: return SquareLattice(g, RSquare, 1.45f, 45f);
            case Pattern.SteppingStones: return SteppingStones(g, rng);
            case Pattern.CrazyPaving: return Greedy(g, rng, new[] { Flag }, 1.55f, 0.18f, aligned: false, step: 0.22f);
            case Pattern.BrickBond: return Greedy(g, rng, new[] { Brick }, 1.4f, 0f, aligned: true, step: 0.18f);
            case Pattern.GardenSquares: return Greedy(g, rng, new[] { RSquare }, 1.5f, 0f, aligned: true, step: 0.2f);
            case Pattern.Mosaic: return Greedy(g, rng, new[] { Round, Hex, Flag, Flag }, 1.3f, 0.25f, aligned: false, step: 0.16f);
            default: return new List<Tile>();
        }
    }

    /// <summary>Pointy-top hexagons on an exact world lattice.</summary>
    private static List<Tile> HexLattice(IGround g, float s)
    {
        var tiles = new List<Tile>();
        float r = HalfSize[Hex].y * s;
        float dx = HalfSize[Hex].x * 2f * s + Gap;
        float dz = 1.5f * r + Gap * 0.87f;
        Rect b = g.Bounds;
        int row = 0;
        for (float z = b.yMin; z <= b.yMax; z += dz, row++)
        {
            float off = (row & 1) == 0 ? 0f : dx * 0.5f;
            for (float x = b.xMin + off; x <= b.xMax; x += dx)
                TryKeep(g, tiles, new Tile { type = Hex, pos = new Vector2(x, z), yaw = 0f, scale = s });
        }
        return tiles;
    }

    /// <summary>Square tiles on a lattice rotated by <paramref name="angle"/>.</summary>
    private static List<Tile> SquareLattice(IGround g, int type, float s, float angle)
    {
        var tiles = new List<Tile>();
        float step = HalfSize[type].x * 2f * s + Gap;
        Rect b = g.Bounds;
        Vector2 c = b.center;
        float reach = Mathf.Max(b.width, b.height) * 0.75f;
        Quaternion q = Quaternion.Euler(0, angle, 0);
        for (float u = -reach; u <= reach; u += step)
        for (float v = -reach; v <= reach; v += step)
        {
            Vector3 w = q * new Vector3(u, 0, v);
            TryKeep(g, tiles, new Tile { type = type, pos = c + new Vector2(w.x, w.z), yaw = angle, scale = s });
        }
        return tiles;
    }

    /// <summary>Blocks of two parallel bricks, alternating direction like a woven basket.</summary>
    private static List<Tile> Basketweave(IGround g, float s)
    {
        var tiles = new List<Tile>();
        float len = HalfSize[Brick].x * 2f * s;
        float wid = HalfSize[Brick].y * 2f * s;
        float block = Mathf.Max(len, wid * 2f + Gap) + Gap;
        float half = (wid + Gap) * 0.5f;
        Rect b = g.Bounds;
        int bz = 0;
        for (float z = b.yMin; z <= b.yMax; z += block, bz++)
        {
            int bx = 0;
            for (float x = b.xMin; x <= b.xMax; x += block, bx++)
            {
                bool across = ((bx + bz) & 1) == 0;
                for (int k = -1; k <= 1; k += 2)
                {
                    Vector2 p = across ? new Vector2(x, z + k * half) : new Vector2(x + k * half, z);
                    TryKeep(g, tiles, new Tile { type = Brick, pos = p, yaw = across ? 0f : 90f, scale = s });
                }
            }
        }
        return tiles;
    }

    /// <summary>Round stones down the road's centre line, a stride apart.</summary>
    private static List<Tile> SteppingStones(IGround g, System.Random rng)
    {
        var placed = new List<Tile>();
        var hash = new Dictionary<Vector2Int, List<int>>();
        var candidates = new List<(Vector2 p, float d)>();
        Rect b = g.Bounds;
        const float step = 0.25f;
        for (float z = b.yMin; z <= b.yMax; z += step)
        for (float x = b.xMin; x <= b.xMax; x += step)
        {
            var p = new Vector2(x, z);
            if (!g.Inside(p)) continue;
            float d = g.Depth(p);
            if (d < 0.6f) continue;
            // On the ridge: no deeper ground across the road from here.
            Vector2 t = g.Tangent(p);
            Vector2 n = new Vector2(-t.y, t.x);
            if (g.Depth(p + n * 0.4f) > d + 0.05f || g.Depth(p - n * 0.4f) > d + 0.05f) continue;
            candidates.Add((p, d));
        }

        foreach (var c in candidates.OrderByDescending(c => c.d))
        {
            float sc = 1.65f + (float)rng.NextDouble() * 0.25f;
            var tile = new Tile { type = Round, pos = c.p, yaw = (float)rng.NextDouble() * 360f, scale = sc };
            if (Overlaps(tile, placed, hash, extraGap: 0.42f)) continue;
            Add(tile, placed, hash);
        }
        return placed;
    }

    /// <summary>
    /// Scanline greedy fill: every candidate point gets a tile unless it would overlap one already
    /// laid. <paramref name="aligned"/> turns tiles along the road; otherwise they get a random yaw.
    /// </summary>
    private static List<Tile> Greedy(IGround g, System.Random rng, int[] types, float scale, float scaleJitter, bool aligned, float step)
    {
        var placed = new List<Tile>();
        var hash = new Dictionary<Vector2Int, List<int>>();
        Rect b = g.Bounds;
        for (float z = b.yMin; z <= b.yMax; z += step)
        for (float x = b.xMin; x <= b.xMax; x += step)
        {
            var p = new Vector2(x + ((float)rng.NextDouble() - 0.5f) * step * 0.5f, z + ((float)rng.NextDouble() - 0.5f) * step * 0.5f);
            if (!g.Inside(p)) continue;
            int type = types[rng.Next(types.Length)];
            float yaw;
            if (aligned)
            {
                Vector2 t = g.Tangent(p);
                yaw = Mathf.Atan2(-t.y, t.x) * Mathf.Rad2Deg; // the tile's long (X) axis along the road
            }
            else yaw = (float)rng.NextDouble() * 360f;
            float s = scale * (1f + ((float)rng.NextDouble() * 2f - 1f) * scaleJitter);
            var tile = new Tile { type = type, pos = p, yaw = yaw, scale = s };
            if (!Fits(g, tile)) continue;
            if (Overlaps(tile, placed, hash, Gap)) continue;
            Add(tile, placed, hash);
        }
        return placed;
    }

    private static void TryKeep(IGround g, List<Tile> tiles, Tile t)
    {
        if (Fits(g, t)) tiles.Add(t);
    }

    /// <summary>The tile's centre and the midpoints of its sides are all on road.</summary>
    private static bool Fits(IGround g, Tile t)
    {
        if (!g.Inside(t.pos)) return false;
        Vector2 h = HalfSize[t.type] * t.scale * 0.8f;
        float a = -t.yaw * Mathf.Deg2Rad;
        var ax = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
        var az = new Vector2(-ax.y, ax.x);
        return g.Inside(t.pos + ax * h.x) && g.Inside(t.pos - ax * h.x)
            && g.Inside(t.pos + az * h.y) && g.Inside(t.pos - az * h.y);
    }

    // --- overlap (2D oriented boxes, SAT) ---------------------------------------------------------

    private const float HashCell = 2f;

    private static Vector2Int Key(Vector2 p) => new Vector2Int(Mathf.FloorToInt(p.x / HashCell), Mathf.FloorToInt(p.y / HashCell));

    private static void Add(Tile t, List<Tile> placed, Dictionary<Vector2Int, List<int>> hash)
    {
        placed.Add(t);
        Vector2Int k = Key(t.pos);
        if (!hash.TryGetValue(k, out List<int> list)) hash[k] = list = new List<int>();
        list.Add(placed.Count - 1);
    }

    private static bool Overlaps(Tile t, List<Tile> placed, Dictionary<Vector2Int, List<int>> hash, float extraGap)
    {
        Vector2Int k = Key(t.pos);
        for (int dz = -1; dz <= 1; dz++)
        for (int dx = -1; dx <= 1; dx++)
        {
            if (!hash.TryGetValue(new Vector2Int(k.x + dx, k.y + dz), out List<int> list)) continue;
            foreach (int i in list)
                if (BoxesOverlap(t, placed[i], extraGap)) return true;
        }
        return false;
    }

    private static bool BoxesOverlap(Tile a, Tile b, float gap)
    {
        Vector2 ha = HalfSize[a.type] * a.scale + Vector2.one * gap * 0.5f;
        Vector2 hb = HalfSize[b.type] * b.scale + Vector2.one * gap * 0.5f;
        if ((a.pos - b.pos).sqrMagnitude > (ha.magnitude + hb.magnitude) * (ha.magnitude + hb.magnitude)) return false;
        Vector2[] axes = { Axis(a.yaw, 0), Axis(a.yaw, 1), Axis(b.yaw, 0), Axis(b.yaw, 1) };
        Vector2 d = b.pos - a.pos;
        foreach (Vector2 ax in axes)
        {
            float ra = ha.x * Mathf.Abs(Vector2.Dot(Axis(a.yaw, 0), ax)) + ha.y * Mathf.Abs(Vector2.Dot(Axis(a.yaw, 1), ax));
            float rb = hb.x * Mathf.Abs(Vector2.Dot(Axis(b.yaw, 0), ax)) + hb.y * Mathf.Abs(Vector2.Dot(Axis(b.yaw, 1), ax));
            if (Mathf.Abs(Vector2.Dot(d, ax)) > ra + rb) return false;
        }
        return true;
    }

    /// <summary>World XZ direction of a tile's local X (i = 0) or Z (i = 1) axis after a Y rotation.</summary>
    private static Vector2 Axis(float yaw, int i)
    {
        Vector3 v = Quaternion.Euler(0, yaw, 0) * (i == 0 ? Vector3.right : Vector3.forward);
        return new Vector2(v.x, v.z);
    }

    // =============================================================================================
    //  The road, read from the terrain
    // =============================================================================================

    private sealed class RoadMap
    {
        public readonly int Res;
        public readonly float Cell;
        public readonly Vector3 Origin;
        public readonly float[] Weight;    // dirt weight per cell
        public readonly float[] Depth;     // metres to the nearest non-road cell (0 off road)
        public readonly Vector2[] Dir;     // unit road tangent per road cell
        public readonly List<int> RoadCells = new List<int>();

        public RoadMap(Terrain terrain)
        {
            TerrainData td = terrain.terrainData;
            Res = td.alphamapResolution;
            Cell = td.size.x / Res;
            Origin = terrain.transform.position;
            float[,,] a = td.GetAlphamaps(0, 0, Res, Res);
            int n = Res * Res;
            Weight = new float[n];
            Depth = new float[n];
            for (int y = 0; y < Res; y++)
            for (int x = 0; x < Res; x++)
            {
                int i = y * Res + x;
                Weight[i] = a[y, x, GardenTerrainRegions.LayerDirt];
                bool road = Weight[i] > RoadWeight;
                Depth[i] = road ? float.MaxValue : 0f;
                if (road) RoadCells.Add(i);
            }

            // Two-pass chamfer distance to the road edge.
            float d1 = Cell, d2 = Cell * 1.41421f;
            for (int y = 0; y < Res; y++)
            for (int x = 0; x < Res; x++) Relax(x, y, -1, 0, d1, -1, -1, d2, 0, -1, d1, 1, -1, d2);
            for (int y = Res - 1; y >= 0; y--)
            for (int x = Res - 1; x >= 0; x--) Relax(x, y, 1, 0, d1, 1, 1, d2, 0, 1, d1, -1, 1, d2);

            // Road direction: the depth gradient points across the road; average it as a doubled angle
            // (so opposite kerbs agree) over a small window, then turn it ninety degrees.
            var grad = new Vector2[n];
            foreach (int i in RoadCells)
            {
                int x = i % Res, y = i / Res;
                grad[i] = new Vector2(D(x + 1, y) - D(x - 1, y), D(x, y + 1) - D(x, y - 1));
            }
            Dir = new Vector2[n];
            const int R = 4;
            foreach (int i in RoadCells)
            {
                int x = i % Res, y = i / Res;
                float c = 0f, s = 0f;
                for (int dy = -R; dy <= R; dy++)
                for (int dx = -R; dx <= R; dx++)
                {
                    int xx = x + dx, yy = y + dy;
                    if (xx < 0 || yy < 0 || xx >= Res || yy >= Res) continue;
                    Vector2 g = grad[yy * Res + xx];
                    float m = g.sqrMagnitude;
                    if (m < 1e-8f) continue;
                    float ang = Mathf.Atan2(g.y, g.x) * 2f;
                    float w = Mathf.Sqrt(m);
                    c += Mathf.Cos(ang) * w;
                    s += Mathf.Sin(ang) * w;
                }
                float across = Mathf.Atan2(s, c) * 0.5f;
                Dir[i] = new Vector2(-Mathf.Sin(across), Mathf.Cos(across));
            }
        }

        private void Relax(int x, int y, int ax, int ay, float da, int bx, int by, float db, int cx, int cy, float dc, int ex, int ey, float de)
        {
            int i = y * Res + x;
            if (Depth[i] == 0f) return;
            float best = Depth[i];
            best = Mathf.Min(best, DRaw(x + ax, y + ay) + da);
            best = Mathf.Min(best, DRaw(x + bx, y + by) + db);
            best = Mathf.Min(best, DRaw(x + cx, y + cy) + dc);
            best = Mathf.Min(best, DRaw(x + ex, y + ey) + de);
            Depth[i] = best;
        }

        private float DRaw(int x, int y) => x < 0 || y < 0 || x >= Res || y >= Res ? 0f : Depth[y * Res + x];
        private float D(int x, int y) { float v = DRaw(x, y); return v == float.MaxValue ? 0f : v; }

        public int CellAt(Vector2 world)
        {
            int x = Mathf.FloorToInt((world.x - Origin.x) / Cell);
            int y = Mathf.FloorToInt((world.y - Origin.z) / Cell);
            if (x < 0 || y < 0 || x >= Res || y >= Res) return -1;
            return y * Res + x;
        }

        public Vector2 WorldOf(int i) => new Vector2(Origin.x + (i % Res + 0.5f) * Cell, Origin.z + (i / Res + 0.5f) * Cell);

        /// <summary>Bilinear depth, so tiles do not snap to the 0.39 m alphamap grid.</summary>
        public float DepthAt(Vector2 world)
        {
            float fx = (world.x - Origin.x) / Cell - 0.5f, fy = (world.y - Origin.z) / Cell - 0.5f;
            int x0 = Mathf.FloorToInt(fx), y0 = Mathf.FloorToInt(fy);
            float tx = fx - x0, ty = fy - y0;
            return Mathf.Lerp(Mathf.Lerp(D(x0, y0), D(x0 + 1, y0), tx), Mathf.Lerp(D(x0, y0 + 1), D(x0 + 1, y0 + 1), tx), ty);
        }

        /// <summary>
        /// Splits the road into <paramref name="k"/> stretches with k-means on cell position, seeded by
        /// farthest-point from the southernmost road cell so the result is the same every run.
        /// Returns a section index per cell (-1 off road).
        /// </summary>
        public int[] Partition(int k)
        {
            var pts = RoadCells.Select(WorldOf).ToArray();
            var centers = new Vector2[k];
            centers[0] = pts.OrderBy(p => p.y).ThenBy(p => p.x).First();
            for (int c = 1; c < k; c++)
            {
                float bestD = -1f;
                Vector2 best = pts[0];
                foreach (Vector2 p in pts)
                {
                    float d = float.MaxValue;
                    for (int j = 0; j < c; j++) d = Mathf.Min(d, (p - centers[j]).sqrMagnitude);
                    if (d > bestD) { bestD = d; best = p; }
                }
                centers[c] = best;
            }

            var assign = new int[pts.Length];
            for (int iter = 0; iter < 25; iter++)
            {
                var sum = new Vector2[k];
                var count = new int[k];
                for (int i = 0; i < pts.Length; i++)
                {
                    int best = 0;
                    float bd = float.MaxValue;
                    for (int c = 0; c < k; c++)
                    {
                        float d = (pts[i] - centers[c]).sqrMagnitude;
                        if (d < bd) { bd = d; best = c; }
                    }
                    assign[i] = best;
                    sum[best] += pts[i];
                    count[best]++;
                }
                for (int c = 0; c < k; c++) if (count[c] > 0) centers[c] = sum[c] / count[c];
            }

            // Number sections south → north, west → east, so ids read in a sensible order.
            int[] order = Enumerable.Range(0, k).OrderBy(c => Mathf.Round(centers[c].y / 40f)).ThenBy(c => centers[c].x).ToArray();
            var rank = new int[k];
            for (int r = 0; r < k; r++) rank[order[r]] = r;

            var result = Enumerable.Repeat(-1, Res * Res).ToArray();
            for (int i = 0; i < pts.Length; i++) result[RoadCells[i]] = rank[assign[i]];
            return result;
        }

        public Vector2 SectionCentroid(int[] sectionOf, int s)
        {
            Vector2 sum = Vector2.zero;
            int n = 0;
            foreach (int i in RoadCells)
                if (sectionOf[i] == s) { sum += WorldOf(i); n++; }
            return n > 0 ? sum / n : Vector2.zero;
        }
    }

    private sealed class SectionGround : IGround
    {
        private readonly RoadMap _map;
        private readonly int[] _sectionOf;
        private readonly int _section;

        public Rect Bounds { get; }

        public SectionGround(RoadMap map, int[] sectionOf, int section)
        {
            _map = map;
            _sectionOf = sectionOf;
            _section = section;
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            foreach (int i in map.RoadCells)
            {
                if (sectionOf[i] != section) continue;
                Vector2 p = map.WorldOf(i);
                x0 = Mathf.Min(x0, p.x); y0 = Mathf.Min(y0, p.y);
                x1 = Mathf.Max(x1, p.x); y1 = Mathf.Max(y1, p.y);
            }
            Bounds = x0 > x1 ? new Rect() : Rect.MinMaxRect(x0 - 1f, y0 - 1f, x1 + 1f, y1 + 1f);
        }

        public bool Inside(Vector2 p)
        {
            int i = _map.CellAt(p);
            // Keep tiles off the feathered rim of the paint, where it fades into grass.
            return i >= 0 && _sectionOf[i] == _section && _map.Weight[i] > 0.5f && _map.DepthAt(p) > 0.15f;
        }

        public float Depth(Vector2 p) => _map.DepthAt(p);

        public Vector2 Tangent(Vector2 p)
        {
            int i = _map.CellAt(p);
            return i >= 0 && _map.Dir[i] != Vector2.zero ? _map.Dir[i] : Vector2.up;
        }
    }

    /// <summary>A flat disc of road, for icons.</summary>
    private sealed class DiscGround : IGround
    {
        private readonly float _r;
        public DiscGround(float r) { _r = r; Bounds = Rect.MinMaxRect(-r, -r, r, r); }
        public Rect Bounds { get; }
        public bool Inside(Vector2 p) => p.magnitude < _r;
        public float Depth(Vector2 p) => Mathf.Max(0f, Mathf.Min(_r - p.magnitude, 1.2f - Mathf.Abs(p.x)));
        public Vector2 Tangent(Vector2 p) => Vector2.up;
    }

    // =============================================================================================
    //  Output
    // =============================================================================================

    private static Matrix4x4 MatrixOf(Tile t, Terrain terrain)
    {
        TerrainData td = terrain.terrainData;
        Vector3 tp = terrain.transform.position;
        var world = new Vector3(t.pos.x, 0f, t.pos.y);
        world.y = terrain.SampleHeight(world) + tp.y + Lift;
        Vector3 normal = td.GetInterpolatedNormal((world.x - tp.x) / td.size.x, (world.z - tp.z) / td.size.z);
        Quaternion rot = Quaternion.FromToRotation(Vector3.up, normal) * Quaternion.Euler(0f, t.yaw, 0f);
        return Matrix4x4.TRS(world, rot, new Vector3(t.scale, 1.4f, t.scale));
    }

    private static List<RoadTileChunk> Chunk(List<Tile> tiles, Terrain terrain)
    {
        var chunks = new List<RoadTileChunk>();
        foreach (var group in tiles.GroupBy(t => (t.type, Mathf.FloorToInt(t.pos.x / ChunkSize), Mathf.FloorToInt(t.pos.y / ChunkSize))))
        {
            List<Matrix4x4> ms = group.Select(t => MatrixOf(t, terrain)).ToList();
            for (int start = 0; start < ms.Count; start += MaxPerDraw)
            {
                Matrix4x4[] part = ms.Skip(start).Take(MaxPerDraw).ToArray();
                var b = new Bounds(part[0].GetColumn(3), Vector3.zero);
                foreach (Matrix4x4 m in part) b.Encapsulate(m.GetColumn(3));
                b.Expand(new Vector3(2f, 0.5f, 2f));
                chunks.Add(new RoadTileChunk { tileType = group.Key.type, bounds = b, matrices = part });
            }
        }
        return chunks;
    }

    private static string Compass(Vector2 c, RoadMap map)
    {
        Vector2 mid = new Vector2(map.Origin.x, map.Origin.z) + Vector2.one * map.Res * map.Cell * 0.5f;
        Vector2 d = c - mid;
        if (d.magnitude < 18f) return "Central";
        string[] names = { "East", "Northeast", "North", "Northwest", "West", "Southwest", "South", "Southeast" };
        float ang = Mathf.Repeat(Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg + 22.5f, 360f);
        return names[(int)(ang / 45f) % 8];
    }

    /// <summary>The pack shipped its normal map imported as an sRGB colour texture, which shades every tile near-black.</summary>
    private static void FixTextureImports()
    {
        void Apply(string path, bool normal)
        {
            var imp = AssetImporter.GetAtPath(path) as TextureImporter;
            if (imp == null) return;
            TextureImporterType want = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            if (imp.textureType == want && imp.maxTextureSize <= 512) return;
            imp.textureType = want;
            imp.sRGBTexture = !normal;
            imp.maxTextureSize = 512;
            imp.SaveAndReimport();
        }
        Apply(TileFolder + "/Textures/PathStone_Normal.png", true);
        Apply(TileFolder + "/Textures/PathStone_BaseColor.png", false);
    }

    private static Mesh[] LoadTileMeshes(out Material material)
    {
        material = null;
        var meshes = new Mesh[TileNames.Length];
        for (int i = 0; i < TileNames.Length; i++)
        {
            string path = $"{TileFolder}/PathTile_{TileNames[i]}.fbx";
            GameObject go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            MeshFilter mf = go != null ? go.GetComponentInChildren<MeshFilter>() : null;
            if (mf == null || mf.sharedMesh == null)
            {
                Debug.LogError($"[Roads] Missing tile mesh at {path}.");
                return null;
            }
            meshes[i] = mf.sharedMesh;
            if (material == null) material = mf.GetComponent<Renderer>().sharedMaterial;
        }
        return meshes;
    }

    private static Material EnsureMaterial(Material source)
    {
        Material mat = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
        if (mat == null)
        {
            mat = new Material(source) { name = "M_PathStone_Instanced" };
            AssetDatabase.CreateAsset(mat, MaterialPath);
        }
        else if (source != null)
        {
            mat.shader = source.shader;
            mat.CopyPropertiesFromMaterial(source);
        }
        // The grey stone reads as slate against the garden's warm palette; tint it towards sandstone.
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", new Color(1f, 0.9f, 0.76f, 1f));
        mat.enableInstancing = true;
        EditorUtility.SetDirty(mat);
        return mat;
    }

    /// <summary>
    /// A low-poly slab per tile: the convex outline of its top face, extruded, with UVs fitted to the
    /// original's (least squares, XZ → UV) so the far tiles keep the same stone texture.
    /// Stored as sub-assets of the layout.
    /// </summary>
    private static Mesh[] BuildFarMeshes(Mesh[] near, RoadTileLayout layout)
    {
        foreach (Object o in AssetDatabase.LoadAllAssetRepresentationsAtPath(LayoutPath))
            if (o is Mesh) Object.DestroyImmediate(o, true);

        var result = new Mesh[near.Length];
        for (int t = 0; t < near.Length; t++)
        {
            Vector3[] v = near[t].vertices;
            Vector3[] nrm = near[t].normals;
            Vector2[] uv = near[t].uv;
            float top = v.Max(p => p.y), bottom = v.Min(p => p.y);

            var topIdx = Enumerable.Range(0, v.Length).Where(i => nrm.Length == v.Length && nrm[i].y > 0.7f && v[i].y > top - 0.02f).ToList();
            if (topIdx.Count < 3) topIdx = Enumerable.Range(0, v.Length).ToList();
            List<Vector2> hull = ConvexHull(v.Select(p => new Vector2(p.x, p.z)).ToList());

            // UV = A·(x, z, 1), fitted on the top face.
            Vector3 fu = Vector3.zero, fv = Vector3.zero;
            if (uv.Length == v.Length) FitPlanar(topIdx.Select(i => v[i]).ToList(), topIdx.Select(i => uv[i]).ToList(), out fu, out fv);
            Vector2 UV(Vector2 p) => new Vector2(fu.x * p.x + fu.y * p.y + fu.z, fv.x * p.x + fv.y * p.y + fv.z);

            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            Vector2 centre = hull.Aggregate(Vector2.zero, (a, b) => a + b) / hull.Count;
            // Top: a fan, slightly bevelled so the silhouette is not a knife edge.
            verts.Add(new Vector3(centre.x, top, centre.y)); uvs.Add(UV(centre));
            foreach (Vector2 h in hull)
            {
                Vector2 inset = Vector2.Lerp(h, centre, 0.06f);
                verts.Add(new Vector3(inset.x, top, inset.y)); uvs.Add(UV(inset));
            }
            int m = hull.Count;
            for (int i = 0; i < m; i++) { tris.Add(0); tris.Add(1 + (i + 1) % m); tris.Add(1 + i); }
            // Sides: one quad per hull edge, from the bevel down to the base.
            for (int i = 0; i < m; i++)
            {
                int j = (i + 1) % m;
                Vector2 a = hull[i], b = hull[j];
                Vector2 ia = Vector2.Lerp(a, centre, 0.06f), ib = Vector2.Lerp(b, centre, 0.06f);
                int s = verts.Count;
                verts.Add(new Vector3(ia.x, top, ia.y)); uvs.Add(UV(ia));
                verts.Add(new Vector3(ib.x, top, ib.y)); uvs.Add(UV(ib));
                verts.Add(new Vector3(a.x, bottom, a.y)); uvs.Add(UV(a));
                verts.Add(new Vector3(b.x, bottom, b.y)); uvs.Add(UV(b));
                tris.Add(s); tris.Add(s + 1); tris.Add(s + 2);
                tris.Add(s + 1); tris.Add(s + 3); tris.Add(s + 2);
            }

            var mesh = new Mesh { name = $"PathTile_{TileNames[t]}_Far" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            // Winding check: the top must face up.
            mesh.RecalculateNormals();
            if (mesh.normals[0].y < 0f)
            {
                tris.Reverse();
                mesh.SetTriangles(tris, 0);
                mesh.RecalculateNormals();
            }
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            AssetDatabase.AddObjectToAsset(mesh, layout);
            result[t] = mesh;
        }
        return result;
    }

    private static List<Vector2> ConvexHull(List<Vector2> pts)
    {
        pts = pts.Distinct().OrderBy(p => p.x).ThenBy(p => p.y).ToList();
        if (pts.Count < 3) return pts;
        float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);
        var h = new List<Vector2>();
        for (int pass = 0; pass < 2; pass++)
        {
            int start = h.Count;
            foreach (Vector2 p in pass == 0 ? pts : Enumerable.Reverse(pts))
            {
                while (h.Count >= start + 2 && Cross(h[h.Count - 2], h[h.Count - 1], p) <= 0f) h.RemoveAt(h.Count - 1);
                h.Add(p);
            }
            h.RemoveAt(h.Count - 1);
        }
        // Thin the outline to at most ~24 points; the far LOD does not need more.
        if (h.Count > 24)
        {
            int stride = Mathf.CeilToInt(h.Count / 24f);
            h = h.Where((p, i) => i % stride == 0).ToList();
        }
        return h;
    }

    private static void FitPlanar(List<Vector3> p, List<Vector2> uv, out Vector3 fu, out Vector3 fv)
    {
        // Normal equations for [x z 1]·a = u.
        double sxx = 0, sxz = 0, sx = 0, szz = 0, sz = 0, s1 = 0, sxu = 0, szu = 0, su = 0, sxv = 0, szv = 0, sv = 0;
        for (int i = 0; i < p.Count; i++)
        {
            double x = p[i].x, z = p[i].z;
            sxx += x * x; sxz += x * z; sx += x; szz += z * z; sz += z; s1 += 1;
            sxu += x * uv[i].x; szu += z * uv[i].x; su += uv[i].x;
            sxv += x * uv[i].y; szv += z * uv[i].y; sv += uv[i].y;
        }
        double[,] m = { { sxx, sxz, sx }, { sxz, szz, sz }, { sx, sz, s1 } };
        fu = Solve3(m, sxu, szu, su);
        fv = Solve3(m, sxv, szv, sv);
    }

    private static Vector3 Solve3(double[,] m, double b0, double b1, double b2)
    {
        double Det(double[,] a) =>
            a[0, 0] * (a[1, 1] * a[2, 2] - a[1, 2] * a[2, 1]) -
            a[0, 1] * (a[1, 0] * a[2, 2] - a[1, 2] * a[2, 0]) +
            a[0, 2] * (a[1, 0] * a[2, 1] - a[1, 1] * a[2, 0]);
        double d = Det(m);
        if (Math.Abs(d) < 1e-12) return new Vector3(1f, 0f, 0.5f);
        var r = new double[3];
        double[] b = { b0, b1, b2 };
        for (int c = 0; c < 3; c++)
        {
            var a = (double[,])m.Clone();
            for (int row = 0; row < 3; row++) a[row, c] = b[row];
            r[c] = Det(a) / d;
        }
        return new Vector3((float)r[0], (float)r[1], (float)r[2]);
    }

    // =============================================================================================
    //  Scene + shop
    // =============================================================================================

    private static void EnsureSceneManager(RoadTileLayout layout)
    {
        RoadDecorationManager mgr = Object.FindFirstObjectByType<RoadDecorationManager>(FindObjectsInactive.Include);
        if (mgr == null)
        {
            var go = new GameObject("Road Tiles");
            GameObject env = GameObject.Find("Environment");
            if (env != null) go.transform.SetParent(env.transform, false);
            Undo.RegisterCreatedObjectUndo(go, "Add Road Tiles");
            mgr = go.AddComponent<RoadDecorationManager>();
        }
        var so = new SerializedObject(mgr);
        so.FindProperty("layout").objectReferenceValue = layout;
        so.ApplyModifiedProperties();
        EditorSceneManager.MarkSceneDirty(mgr.gameObject.scene);
        EditorSceneManager.SaveScene(mgr.gameObject.scene);
    }

    private static void BuildShopItems(RoadTileLayout layout, Mesh[] near)
    {
        ShopItemsData db = LoadDatabase();
        if (db == null) return;

        EnsureFolder(IconFolder);
        ShopItemCategoryGroup group = db.categories.FirstOrDefault(g => g.category == ShopItemCategory.Roads);
        if (group == null)
        {
            group = new ShopItemCategoryGroup { category = ShopItemCategory.Roads };
            db.categories.Add(group);
        }

        for (int s = 0; s < layout.sections.Count; s++)
        {
            RoadTileSection section = layout.sections[s];
            Style style = Styles[s % Styles.Length];
            string id = "road_" + section.id.Replace("road_", "");

            ShopItemData item = null;
            foreach (ShopItemCategoryGroup g in db.categories)
            {
                item = g.items.FirstOrDefault(i => i != null && i.itemID == id);
                if (item == null) continue;
                if (g != group) { g.items.Remove(item); group.items.Add(item); }
                break;
            }
            if (item == null)
            {
                item = new ShopItemData { itemID = id };
                group.items.Add(item);
            }

            item.itemName = section.displayName;
            item.itemDescription = $"{style.blurb} Paves the {Compass2(section.displayName)} stretch of the garden road with {section.tileCount} Garden Tiles.";
            item.roadSectionId = section.id;
            item.itemCategory = ShopItemCategory.Roads;
            item.itemTier = style.tier;
            item.acquisitionType = ShopAcquisitionType.NoorCoins;
            item.noorCoinCost = Mathf.Clamp(Mathf.RoundToInt(section.tileCount * (0.12f + 0.04f * (int)style.tier) / 25f) * 25, 100, 1500);
            item.noorCoinReward = 0;
            item.isDailyOffer = false;
            item.requiredXPLevel = 1; // Every road is unlocked; where the player stands gates the purchase.
            item.sortOrder = s;
            item.placementTimerDuration = 0f;
            item.itemPrefabRef = new UnityEngine.AddressableAssets.AssetReferenceGameObject(string.Empty);
            item.itemPlacementModelPrefabRef = new UnityEngine.AddressableAssets.AssetReferenceGameObject(string.Empty);
            string iconPath = $"{IconFolder}/{id}.png";
            item.itemIcon = File.Exists(iconPath)
                ? AssetDatabase.LoadAssetAtPath<Sprite>(iconPath)
                : RenderIcon(style, near, layout.material, id);
        }

        EditorUtility.SetDirty(db);
        AssetDatabase.SaveAssets();
        ShopCategoryTabBuilder.RebuildTabs();
        ShopCategoryTabBuilder.RefreshShopItemList();
    }

    private static string Compass2(string displayName)
    {
        string[] words = displayName.Split(' ');
        return words.Length >= 2 ? words[words.Length - 2].ToLowerInvariant() : "garden";
    }

    private static ShopItemsData LoadDatabase()
    {
        GameObject root = PrefabUtility.LoadPrefabContents(ShopPrefabPath);
        if (root == null)
        {
            Debug.LogError($"[Roads] Could not open \"{ShopPrefabPath}\".");
            return null;
        }
        try
        {
            var manager = root.GetComponentInChildren<InGameShopManager>(true);
            if (manager == null || manager.shopItemsDatabase == null)
            {
                Debug.LogError("[Roads] The shop prefab has no InGameShopManager with a shopItemsDatabase.");
                return null;
            }
            return manager.shopItemsDatabase;
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    /// <summary>A disc of the section's pattern seen from three-quarters above, on transparency.</summary>
    private static Sprite RenderIcon(Style style, Mesh[] near, Material material, string fileName)
    {
        const int size = 512;
        var stage = new GameObject("~RoadIconStage");
        stage.transform.position = new Vector3(0f, 1200f, 0f);
        RenderTexture rt = null;
        try
        {
            List<Tile> tiles = Lay(style.pattern, new DiscGround(1.9f), new System.Random(17));
            foreach (Tile t in tiles)
            {
                var go = new GameObject("t", typeof(MeshFilter), typeof(MeshRenderer));
                go.transform.SetParent(stage.transform, false);
                go.transform.localPosition = new Vector3(t.pos.x, 0f, t.pos.y);
                go.transform.localRotation = Quaternion.Euler(0f, t.yaw, 0f);
                go.transform.localScale = new Vector3(t.scale, 1.4f, t.scale);
                go.GetComponent<MeshFilter>().sharedMesh = near[t.type];
                go.GetComponent<MeshRenderer>().sharedMaterial = material;
            }

            var camGo = new GameObject("~IconCam");
            camGo.transform.SetParent(stage.transform, false);
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
            cam.fieldOfView = 30f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 50f;
            cam.allowHDR = false;
            var data = camGo.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = false;
            data.renderShadows = false;
            Vector3 centre = stage.transform.position;
            cam.transform.position = centre + new Vector3(0f, 5.2f, -5.2f);
            cam.transform.LookAt(centre);

            var lightGo = new GameObject("~IconLight");
            lightGo.transform.SetParent(stage.transform, false);
            lightGo.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.3f;

            rt = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            cam.targetTexture = rt;
            cam.Render();
            RenderTexture.active = rt;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, size, size), 0, 0);
            tex.Apply();
            RenderTexture.active = null;
            cam.targetTexture = null;

            string path = $"{IconFolder}/{fileName}.png";
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(path);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.alphaIsTransparency = true;
            importer.mipmapEnabled = false;
            importer.maxTextureSize = 512;
            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Sprite>(path);
        }
        finally
        {
            if (rt != null) Object.DestroyImmediate(rt);
            Object.DestroyImmediate(stage);
        }
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }
}
