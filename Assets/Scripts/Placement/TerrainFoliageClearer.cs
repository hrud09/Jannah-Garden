using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Clears terrain grass, flowers, plants and reeds (detail layers) under each placed item's grid
/// footprint, and brings them back when the item is moved or removed (QA v1.12.8 #13: foliage clipping
/// through placed assets).
///
/// <para>The values a cell had before it was first cleared are remembered, so restoring puts the
/// authored foliage back exactly. A cell is only restored once no other placed item still covers it.</para>
///
/// <para>In the Editor, terrain edits in Play mode would be written into the TerrainData asset, so
/// the terrain is given a runtime copy first. Builds edit their in-memory terrain only.</para>
/// </summary>
public static class TerrainFoliageClearer
{
    /// <summary>Extra metres cleared around a footprint so blades don't poke through the edges.</summary>
    public const float EdgePadding = 0.15f;

    private static Terrain _terrain;
    private static int _layerCount;
    private static int _res;

    // Detail-cell index → that cell's original density on every layer.
    private static readonly Dictionary<int, int[]> Originals = new Dictionary<int, int[]>();
    // Item id → the detail-map rectangle cleared for it.
    private static readonly Dictionary<string, RectInt> Cleared = new Dictionary<string, RectInt>();

    private static bool Prepare(GardenGrid grid)
    {
        Terrain t = grid != null && grid.terrain != null ? grid.terrain : Terrain.activeTerrain;
        if (t == null || t.terrainData == null) return false;

        if (t != _terrain)
        {
            Originals.Clear();
            Cleared.Clear();
            _terrain = t;
#if UNITY_EDITOR
            // Never let Play mode write foliage holes into the TerrainData asset.
            TerrainData copy = Object.Instantiate(t.terrainData);
            copy.name = t.terrainData.name + " (runtime)";
            t.terrainData = copy;
            TerrainCollider col = t.GetComponent<TerrainCollider>();
            if (col != null) col.terrainData = copy;
#endif
        }

        _layerCount = _terrain.terrainData.detailPrototypes.Length;
        _res = _terrain.terrainData.detailResolution;
        return _layerCount > 0 && _res > 0;
    }

    /// <summary>The detail-map rectangle under a grid area (grid cells → world → detail cells).</summary>
    private static RectInt DetailRect(GardenGrid grid, RectInt area)
    {
        Vector3 c = grid.CellAreaCenter(area.min, area.size);
        float halfW = area.width * grid.CellSize * 0.5f + EdgePadding;
        float halfH = area.height * grid.CellSize * 0.5f + EdgePadding;

        Vector3 origin = _terrain.transform.position;
        Vector3 size = _terrain.terrainData.size;
        int x0 = Mathf.FloorToInt((c.x - halfW - origin.x) / size.x * _res);
        int x1 = Mathf.CeilToInt((c.x + halfW - origin.x) / size.x * _res);
        int y0 = Mathf.FloorToInt((c.z - halfH - origin.z) / size.z * _res);
        int y1 = Mathf.CeilToInt((c.z + halfH - origin.z) / size.z * _res);

        x0 = Mathf.Clamp(x0, 0, _res); x1 = Mathf.Clamp(x1, 0, _res);
        y0 = Mathf.Clamp(y0, 0, _res); y1 = Mathf.Clamp(y1, 0, _res);
        return new RectInt(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>Clears foliage under the item's registered grid footprint.</summary>
    public static void ClearFor(GardenGrid grid, string itemId)
    {
        if (string.IsNullOrEmpty(itemId) || grid == null || !grid.TryGetArea(itemId, out RectInt area)) return;
        if (!Prepare(grid)) return;

        // Re-placement under the same id (relocation): put the old spot back first.
        if (Cleared.ContainsKey(itemId)) RestoreFor(grid, itemId);

        RectInt r = DetailRect(grid, area);
        if (r.width <= 0 || r.height <= 0) return;
        Cleared[itemId] = r;

        TerrainData data = _terrain.terrainData;
        for (int layer = 0; layer < _layerCount; layer++)
        {
            int[,] block = data.GetDetailLayer(r.x, r.y, r.width, r.height, layer);
            bool any = false;
            for (int y = 0; y < r.height; y++)
            for (int x = 0; x < r.width; x++)
            {
                int key = (r.y + y) * _res + (r.x + x);
                if (!Originals.TryGetValue(key, out int[] orig))
                {
                    orig = new int[_layerCount];
                    for (int i = 0; i < _layerCount; i++) orig[i] = -1; // -1 = not captured yet
                    Originals[key] = orig;
                }
                if (orig[layer] < 0) orig[layer] = block[y, x];
                if (block[y, x] != 0) { block[y, x] = 0; any = true; }
            }
            if (any) data.SetDetailLayer(r.x, r.y, layer, block);
        }
        TerrainDetailBatcher.DetailsChanged(_terrain, r);
    }

    /// <summary>
    /// Restores foliage under an item that is leaving the garden. Call before the grid releases its
    /// area. Cells still under another item stay cleared.
    /// </summary>
    public static void RestoreFor(GardenGrid grid, string itemId)
    {
        if (string.IsNullOrEmpty(itemId) || !Cleared.TryGetValue(itemId, out RectInt r)) return;
        Cleared.Remove(itemId);
        if (_terrain == null || _terrain.terrainData == null) return;

        TerrainData data = _terrain.terrainData;
        for (int layer = 0; layer < _layerCount; layer++)
        {
            int[,] block = data.GetDetailLayer(r.x, r.y, r.width, r.height, layer);
            bool any = false;
            for (int y = 0; y < r.height; y++)
            for (int x = 0; x < r.width; x++)
            {
                int cx = r.x + x, cy = r.y + y;
                if (StillCovered(cx, cy)) continue;
                int key = cy * _res + cx;
                if (!Originals.TryGetValue(key, out int[] orig) || orig[layer] < 0) continue;
                if (block[y, x] != orig[layer]) { block[y, x] = orig[layer]; any = true; }
            }
            if (any) data.SetDetailLayer(r.x, r.y, layer, block);
        }
        TerrainDetailBatcher.DetailsChanged(_terrain, r);
    }

    /// <summary>Restores every item's foliage (the garden is being rebuilt or torn down).</summary>
    public static void RestoreAll(GardenGrid grid)
    {
        var ids = new List<string>(Cleared.Keys);
        // Drop them all from the coverage set first, so no cell is held back by a sibling being removed too.
        var rects = new List<RectInt>();
        foreach (string id in ids) rects.Add(Cleared[id]);
        Cleared.Clear();
        if (_terrain == null || _terrain.terrainData == null) return;

        foreach (RectInt r in rects)
        {
            Cleared["__restore"] = r;
            RestoreFor(grid, "__restore");
        }
    }

    private static bool StillCovered(int cx, int cy)
    {
        foreach (RectInt other in Cleared.Values)
            if (cx >= other.xMin && cx < other.xMax && cy >= other.yMin && cy < other.yMax) return true;
        return false;
    }
}
