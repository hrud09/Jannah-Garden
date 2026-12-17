using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Jannah > Environment > Conform Terrain To Selected Model: reshapes the terrain under and around the
/// selected model so the ground meets the model's bottom.
///
/// <list type="number">
/// <item>Every triangle of the model's meshes is rasterised onto the terrain's height grid, keeping the
/// lowest surface at each grid point. Edges and vertices are splatted too, so vertical walls register
/// their bottom at the footprint's edge. That works for open-bottomed shells (Meshy exports) as well as
/// closed meshes.</item>
/// <item>Each grid point takes the minimum over its 3x3 neighbourhood, so the terrain's linear
/// interpolation between points cannot poke up through a step or a riser.</item>
/// <item>Inside the footprint the ground goes to that height minus <see cref="Offset"/>. Over
/// <see cref="Falloff"/> metres outside it, the ground eases back to its original height.</item>
/// <item>Going outward from the model, no grid step may be steeper than <see cref="MaxSlopeDeg"/>
/// (the player's CharacterController stops at 45°). Where the blend is too steep (a dip or bank right
/// at the model's edge), the ramp is stretched up to <see cref="MaxRampExtra"/> metres past the falloff.</item>
/// <item>The <see cref="PaintLayerName"/> terrain layer is painted over the footprint and fades out over
/// the same distance. Grass and detail objects under the footprint are cleared.</item>
/// </list>
/// The terrain data is copied to Backup/ next to it before anything is written, and the edit can be
/// undone. Running it again on a moved model works: the previous result is just the new "original".
/// </summary>
public static class ConformTerrainToModel
{
    private const float Offset = 0.03f;          // terrain sits this far below the model's bottom
    private const float Falloff = 5f;            // metres to blend back to the original ground
    private const float MaxSlopeDeg = 30f;       // walkable ramp, well under the player's 45° slope limit
    private const float MaxRampExtra = 10f;      // how far past the falloff a too-steep ramp may be stretched
    private const float DetailClearMargin = 0.5f;
    private const string PaintLayerName = "Spring Stone";

    [MenuItem("Jannah/Environment/Conform Terrain To Selected Model")]
    private static void Run()
    {
        var go = Selection.activeGameObject;
        var report = Apply(go, true);
        Debug.Log(report, go);
    }

    [MenuItem("Jannah/Environment/Conform Terrain To Selected Model", true)]
    private static bool Validate() =>
        Selection.activeGameObject != null && Selection.activeGameObject.GetComponentInChildren<MeshFilter>() != null;

    /// <summary>Runs the conform on <paramref name="model"/> and returns a one-line-per-fact report.</summary>
    public static string Apply(GameObject model, bool backup)
    {
        var meshes = model.GetComponentsInChildren<MeshFilter>();
        Bounds wb = default; bool hasBounds = false;
        foreach (var r in model.GetComponentsInChildren<Renderer>())
        {
            if (!hasBounds) { wb = r.bounds; hasBounds = true; } else wb.Encapsulate(r.bounds);
        }
        if (!hasBounds) return "ConformTerrainToModel: " + model.name + " has no renderers.";

        var terrain = FindTerrain(wb.center);
        if (terrain == null) return "ConformTerrainToModel: no terrain under " + model.name + ".";
        var data = terrain.terrainData;
        var tpos = terrain.transform.position;
        int res = data.heightmapResolution;
        float cellX = data.size.x / (res - 1), cellZ = data.size.z / (res - 1);

        // Window of height grid points: footprint plus falloff plus ramp room plus one cell.
        float reach = Falloff + MaxRampExtra;
        int x0 = Mathf.Max(0, Mathf.FloorToInt((wb.min.x - reach - tpos.x) / cellX) - 1);
        int x1 = Mathf.Min(res - 1, Mathf.CeilToInt((wb.max.x + reach - tpos.x) / cellX) + 1);
        int z0 = Mathf.Max(0, Mathf.FloorToInt((wb.min.z - reach - tpos.z) / cellZ) - 1);
        int z1 = Mathf.Min(res - 1, Mathf.CeilToInt((wb.max.z + reach - tpos.z) / cellZ) + 1);
        int w = x1 - x0 + 1, h = z1 - z0 + 1;

        // 1. Lowest model surface per grid point (world Y), +inf where the model doesn't cover it.
        var low = new float[h, w];
        for (int j = 0; j < h; j++) for (int i = 0; i < w; i++) low[j, i] = float.PositiveInfinity;
        foreach (var mf in meshes)
        {
            var mesh = mf.sharedMesh;
            if (mesh == null) continue;
            var verts = mesh.vertices;
            var tris = mesh.triangles;
            var m = mf.transform.localToWorldMatrix;
            var wv = new Vector3[verts.Length];
            for (int v = 0; v < verts.Length; v++)
            {
                var p = m.MultiplyPoint3x4(verts[v]);
                // Grid space: x/z in cells relative to the window, y in world metres.
                wv[v] = new Vector3((p.x - tpos.x) / cellX - x0, p.y, (p.z - tpos.z) / cellZ - z0);
            }
            for (int k = 0; k < tris.Length; k += 3)
            {
                Vector3 a = wv[tris[k]], b = wv[tris[k + 1]], c = wv[tris[k + 2]];
                RasteriseTriangle(low, a, b, c, w, h);
                SplatEdge(low, a, b, w, h);
                SplatEdge(low, b, c, w, h);
                SplatEdge(low, c, a, w, h);
            }
        }

        // 2. Erode: each point takes the min over its 3x3 neighbourhood.
        var target = new float[h, w];
        int covered = 0;
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                float mn = float.PositiveInfinity;
                for (int dj = -1; dj <= 1; dj++)
                    for (int di = -1; di <= 1; di++)
                    {
                        int jj = j + dj, ii = i + di;
                        if (jj < 0 || ii < 0 || jj >= h || ii >= w) continue;
                        mn = Mathf.Min(mn, low[jj, ii]);
                    }
                target[j, i] = mn;
                if (!float.IsInfinity(low[j, i])) covered++;
            }
        if (covered == 0) return "ConformTerrainToModel: " + model.name + " covers no terrain grid points.";

        // 3. Distance (metres) from each point to the nearest covered point, and that point's target height.
        //    Two-pass seed propagation (each point inherits its neighbours' nearest seed): near-exact and linear.
        var seedI = new int[h, w];
        var seedJ = new int[h, w];
        var dist = new float[h, w];
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                bool seed = !float.IsInfinity(low[j, i]);
                seedI[j, i] = seed ? i : -1; seedJ[j, i] = seed ? j : -1;
                dist[j, i] = seed ? 0 : float.PositiveInfinity;
            }
        for (int pass = 0; pass < 2; pass++)
        {
            int step = pass == 0 ? 1 : -1;
            for (int j = pass == 0 ? 0 : h - 1; j >= 0 && j < h; j += step)
                for (int i = pass == 0 ? 0 : w - 1; i >= 0 && i < w; i += step)
                    for (int dj = -1; dj <= 1; dj++)
                        for (int di = -1; di <= 1; di++)
                        {
                            int jj = j + dj, ii = i + di;
                            if (jj < 0 || ii < 0 || jj >= h || ii >= w || seedI[jj, ii] < 0) continue;
                            float dx = (i - seedI[jj, ii]) * cellX, dz = (j - seedJ[jj, ii]) * cellZ;
                            float dd = Mathf.Sqrt(dx * dx + dz * dz);
                            if (dd < dist[j, i]) { dist[j, i] = dd; seedI[j, i] = seedI[jj, ii]; seedJ[j, i] = seedJ[jj, ii]; }
                        }
        }

        // 4. Heights: blend within the falloff.
        if (backup) Backup(data);
        Undo.RegisterCompleteObjectUndo(data, "Conform Terrain To " + model.name);
        var heights = data.GetHeights(x0, z0, w, h);
        var y0 = new float[h, w];   // original, world metres
        var y = new float[h, w];    // result, world metres
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                y0[j, i] = tpos.y + heights[j, i] * data.size.y;
                float d = dist[j, i];
                y[j, i] = d >= Falloff ? y0[j, i]
                    : Mathf.Lerp(target[seedJ[j, i], seedI[j, i]] - Offset, y0[j, i], Smooth(d / Falloff));
            }

        // 5. Slope limit, going outward: each point stays within MaxSlopeDeg of its neighbours that are
        //    nearer the model (already final), or within the original slope where that was steeper, so
        //    natural banks further out are left alone. Covered points are fixed.
        float tanS = Mathf.Tan(MaxSlopeDeg * Mathf.Deg2Rad);
        var order = new List<int>();
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
                if (dist[j, i] > 0 && dist[j, i] < reach) order.Add(j * w + i);
        order.Sort((p, q) => dist[p / w, p % w].CompareTo(dist[q / w, q % w]));
        int clamped = 0; float edgeClamp = 0;
        foreach (int idx in order)
        {
            int j = idx / w, i = idx % w;
            float lo = float.NegativeInfinity, hi = float.PositiveInfinity;
            for (int dj = -1; dj <= 1; dj++)
                for (int di = -1; di <= 1; di++)
                {
                    int jj = j + dj, ii = i + di;
                    if ((di == 0 && dj == 0) || jj < 0 || ii < 0 || jj >= h || ii >= w) continue;
                    if (dist[jj, ii] >= dist[j, i]) continue;
                    float run = Mathf.Sqrt(di * di * cellX * cellX + dj * dj * cellZ * cellZ);
                    // Never steeper than the limit, unless the untouched ground was already steeper there.
                    float rise = Mathf.Max(tanS * run, Mathf.Abs(y0[j, i] - y0[jj, ii]));
                    lo = Mathf.Max(lo, y[jj, ii] - rise);
                    hi = Mathf.Min(hi, y[jj, ii] + rise);
                }
            if (lo > hi) continue;
            float c = Mathf.Clamp(y[j, i], lo, hi);
            if (Mathf.Abs(c - y[j, i]) > 1e-4f)
            {
                clamped++;
                if (dist[j, i] > reach - 2 * Mathf.Max(cellX, cellZ)) edgeClamp = Mathf.Max(edgeClamp, Mathf.Abs(c - y[j, i]));
                y[j, i] = c;
            }
        }

        float maxRaise = 0, maxLower = 0; int changed = 0;
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                if (Mathf.Abs(y[j, i] - y0[j, i]) < 1e-5f) continue;
                heights[j, i] = Mathf.Clamp01((y[j, i] - tpos.y) / data.size.y);
                maxRaise = Mathf.Max(maxRaise, y[j, i] - y0[j, i]);
                maxLower = Mathf.Max(maxLower, y0[j, i] - y[j, i]);
                changed++;
            }
        data.SetHeights(x0, z0, heights);

        // 6. Paint.
        string paintNote = PaintLayer(data, tpos, cellX, cellZ, x0, z0, w, h, dist);

        // 7. Details.
        int cleared = ClearDetails(data, tpos, cellX, cellZ, x0, z0, w, h, dist);

        // 8. Trees standing on the footprint are left alone but reported.
        int trees = 0;
        foreach (var tree in data.treeInstances)
        {
            float gx = tree.position.x * (res - 1) - x0, gz = tree.position.z * (res - 1) - z0;
            int i = Mathf.RoundToInt(gx), j = Mathf.RoundToInt(gz);
            if (i >= 0 && j >= 0 && i < w && j < h && dist[j, i] == 0) trees++;
        }

        EditorUtility.SetDirty(data);
        terrain.Flush();
        return "ConformTerrainToModel: " + model.name + " on " + terrain.name +
               " | covered points " + covered + ", changed " + changed +
               " | max raise " + maxRaise.ToString("F2") + " m, max lower " + maxLower.ToString("F2") + " m" +
               " | slope-limited points " + clamped +
               (edgeClamp > 0.05f ? " | WARNING ramp still clamped " + edgeClamp.ToString("F2") + " m at the window edge" : "") +
               " | " + paintNote + " | detail instances cleared " + cleared +
               (trees > 0 ? " | WARNING " + trees + " trees on the footprint" : "");
    }

    private static float Smooth(float x) { x = Mathf.Clamp01(x); return x * x * (3 - 2 * x); }

    private static Terrain FindTerrain(Vector3 p)
    {
        foreach (var t in Terrain.activeTerrains)
        {
            var o = t.transform.position; var s = t.terrainData.size;
            if (p.x >= o.x && p.z >= o.z && p.x <= o.x + s.x && p.z <= o.z + s.z) return t;
        }
        return null;
    }

    private static void RasteriseTriangle(float[,] low, Vector3 a, Vector3 b, Vector3 c, int w, int h)
    {
        float area = (b.x - a.x) * (c.z - a.z) - (c.x - a.x) * (b.z - a.z);
        if (Mathf.Abs(area) < 1e-6f) return; // vertical: the edges cover it
        int i0 = Mathf.Max(0, Mathf.CeilToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x))));
        int i1 = Mathf.Min(w - 1, Mathf.FloorToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x))));
        int j0 = Mathf.Max(0, Mathf.CeilToInt(Mathf.Min(a.z, Mathf.Min(b.z, c.z))));
        int j1 = Mathf.Min(h - 1, Mathf.FloorToInt(Mathf.Max(a.z, Mathf.Max(b.z, c.z))));
        for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
            {
                float l1 = ((b.x - i) * (c.z - j) - (c.x - i) * (b.z - j)) / area;
                float l2 = ((c.x - i) * (a.z - j) - (a.x - i) * (c.z - j)) / area;
                float l3 = 1 - l1 - l2;
                if (l1 < -1e-4f || l2 < -1e-4f || l3 < -1e-4f) continue;
                float y = l1 * a.y + l2 * b.y + l3 * c.y;
                if (y < low[j, i]) low[j, i] = y;
            }
    }

    private static void SplatEdge(float[,] low, Vector3 a, Vector3 b, int w, int h)
    {
        float len = Mathf.Max(Mathf.Abs(b.x - a.x), Mathf.Abs(b.z - a.z));
        int steps = Mathf.Max(1, Mathf.CeilToInt(len * 2));
        for (int s = 0; s <= steps; s++)
        {
            var p = Vector3.Lerp(a, b, s / (float)steps);
            int i = Mathf.RoundToInt(p.x), j = Mathf.RoundToInt(p.z);
            if (i < 0 || j < 0 || i >= w || j >= h) continue;
            if (p.y < low[j, i]) low[j, i] = p.y;
        }
    }

    /// <summary>Distance field sampled at a world point (bilinear over the height window), +inf outside it.</summary>
    private static float SampleDist(float[,] dist, float gx, float gz, int w, int h)
    {
        if (gx < 0 || gz < 0 || gx > w - 1 || gz > h - 1) return float.PositiveInfinity;
        int i = Mathf.Min((int)gx, w - 2), j = Mathf.Min((int)gz, h - 2);
        float fx = gx - i, fz = gz - j;
        float d00 = Mathf.Min(dist[j, i], 1e6f), d10 = Mathf.Min(dist[j, i + 1], 1e6f);
        float d01 = Mathf.Min(dist[j + 1, i], 1e6f), d11 = Mathf.Min(dist[j + 1, i + 1], 1e6f);
        return Mathf.Lerp(Mathf.Lerp(d00, d10, fx), Mathf.Lerp(d01, d11, fx), fz);
    }

    private static string PaintLayer(TerrainData data, Vector3 tpos, float cellX, float cellZ,
                                     int x0, int z0, int w, int h, float[,] dist)
    {
        var layers = data.terrainLayers;
        int li = -1;
        for (int k = 0; k < layers.Length; k++) if (layers[k] != null && layers[k].name == PaintLayerName) li = k;
        if (li < 0) return "layer '" + PaintLayerName + "' not on terrain, no paint";

        int aw = data.alphamapWidth, ah = data.alphamapHeight;
        float ax = data.size.x / aw, az = data.size.z / ah; // alphamap texels are cell-centred
        Undo.RegisterCompleteObjectUndo(data.alphamapTextures, "Conform Terrain Paint");
        int a0 = Mathf.Max(0, Mathf.FloorToInt(x0 * cellX / ax)), a1 = Mathf.Min(aw - 1, Mathf.CeilToInt((x0 + w - 1) * cellX / ax));
        int b0 = Mathf.Max(0, Mathf.FloorToInt(z0 * cellZ / az)), b1 = Mathf.Min(ah - 1, Mathf.CeilToInt((z0 + h - 1) * cellZ / az));
        var maps = data.GetAlphamaps(a0, b0, a1 - a0 + 1, b1 - b0 + 1);
        int n = layers.Length, painted = 0;
        for (int j = 0; j < maps.GetLength(0); j++)
            for (int i = 0; i < maps.GetLength(1); i++)
            {
                float wx = (a0 + i + 0.5f) * ax, wz = (b0 + j + 0.5f) * az;
                float d = SampleDist(dist, wx / cellX - x0, wz / cellZ - z0, w, h);
                if (d >= Falloff) continue;
                float want = 1 - Smooth(d / Falloff);
                float cur = maps[j, i, li];
                if (want <= cur) continue;
                float rest = 1 - cur, newRest = 1 - want;
                for (int k = 0; k < n; k++)
                {
                    if (k == li) continue;
                    maps[j, i, k] = rest > 1e-5f ? maps[j, i, k] * newRest / rest : 0;
                }
                maps[j, i, li] = want;
                painted++;
            }
        data.SetAlphamaps(a0, b0, maps);
        return "painted " + painted + " texels with " + PaintLayerName;
    }

    private static int ClearDetails(TerrainData data, Vector3 tpos, float cellX, float cellZ,
                                    int x0, int z0, int w, int h, float[,] dist)
    {
        int dres = data.detailResolution;
        if (dres <= 0 || data.detailPrototypes.Length == 0) return 0;
        float dx = data.size.x / dres, dz = data.size.z / dres;
        int a0 = Mathf.Max(0, Mathf.FloorToInt(x0 * cellX / dx)), a1 = Mathf.Min(dres - 1, Mathf.CeilToInt((x0 + w - 1) * cellX / dx));
        int b0 = Mathf.Max(0, Mathf.FloorToInt(z0 * cellZ / dz)), b1 = Mathf.Min(dres - 1, Mathf.CeilToInt((z0 + h - 1) * cellZ / dz));
        int cw = a1 - a0 + 1, ch = b1 - b0 + 1;
        var clear = new bool[ch, cw];
        for (int j = 0; j < ch; j++)
            for (int i = 0; i < cw; i++)
            {
                float wx = (a0 + i + 0.5f) * dx, wz = (b0 + j + 0.5f) * dz;
                clear[j, i] = SampleDist(dist, wx / cellX - x0, wz / cellZ - z0, w, h) <= DetailClearMargin;
            }
        int removed = 0;
        for (int layer = 0; layer < data.detailPrototypes.Length; layer++)
        {
            var layerData = data.GetDetailLayer(a0, b0, cw, ch, layer);
            bool any = false;
            for (int j = 0; j < ch; j++)
                for (int i = 0; i < cw; i++)
                    if (clear[j, i] && layerData[j, i] != 0) { removed += layerData[j, i]; layerData[j, i] = 0; any = true; }
            if (any) data.SetDetailLayer(a0, b0, layer, layerData);
        }
        return removed;
    }

    private static void Backup(TerrainData data)
    {
        string path = AssetDatabase.GetAssetPath(data);
        if (string.IsNullOrEmpty(path)) return;
        string dir = Path.GetDirectoryName(path).Replace('\\', '/') + "/Backup";
        if (!AssetDatabase.IsValidFolder(dir)) AssetDatabase.CreateFolder(Path.GetDirectoryName(path).Replace('\\', '/'), "Backup");
        string dst = dir + "/" + Path.GetFileNameWithoutExtension(path) + " " + System.DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".asset";
        AssetDatabase.SaveAssets(); // copy what is on disk only after pending edits are written
        AssetDatabase.CopyAsset(path, dst);
    }
}
