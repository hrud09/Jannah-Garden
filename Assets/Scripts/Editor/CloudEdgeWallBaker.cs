using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Bakes the invisible walls that keep a walking player on Dhikr Zone 1 (the "Cloud Islands").
///
/// The walkable footprint of every cloud island and rope bridge is sampled on a grid of downward raycasts.
/// Every edge between a walkable cell and empty sky becomes a vertical wall, so the ring follows the real
/// shape of the islands and stays open where a bridge joins an island. All walls go into one double-sided
/// static MeshCollider, saved as a mesh asset and placed under <c>Cloud Islands/Cloud Edge Walls</c>.
///
/// The object is saved inactive; <see cref="CloudIslandTravel"/> switches it on once the Pegasus has landed
/// and off again when the player flies home. Its parent name makes a flying Pegasus pass straight through it
/// (see AnimalRider.IsCloudEdgeWall). Re-run after moving or reshaping an island or bridge.
/// </summary>
public static class CloudEdgeWallBaker
{
    private const string MeshPath = "Assets/Meshes/Generated/CloudEdgeWalls.asset";
    private const string ColliderName = "Edge Wall Collider";

    private const float CellSize = 0.5f;
    private const float MaxWalkableSlope = 55f;  // Steeper cloud sides are where the walk ends.
    private const float WallHeight = 4f;         // Above the walkable surface.
    private const float WallDepth = 3f;          // Below it, so a slope down to the rim can't slip under.
    private const int MaxRunCells = 8;           // Longest merged wall piece, in cells.
    private const int MaxPinholeCells = 16;      // Enclosed gaps up to 4 m² are collider pinholes, not drops.
    private const float MaxStepDown = 1.5f;      // A bigger height jump between neighbouring cells is a cliff.

    [MenuItem("Jannah/Dhikr Zone/Bake Cloud Edge Walls")]
    public static void BakeMenu()
    {
        string report = Bake();
        Debug.Log("[CloudEdgeWallBaker] " + report);
    }

    public static string Bake()
    {
        GameObject root = FindRoot();
        if (root == null) return "FAILED: no 'Cloud Islands' root in the open scene.";

        var bridgeColliders = new HashSet<Collider>();
        List<Collider> ground = CollectGround(root.transform, bridgeColliders);
        return Bake(root, ground, bridgeColliders, MeshPath);
    }

    /// <summary>
    /// Bakes the walls round any zone: <paramref name="ground"/> is everything a player can walk on,
    /// <paramref name="bridgeColliders"/> the part of it that is bridges.
    /// </summary>
    public static string Bake(GameObject root, List<Collider> ground, HashSet<Collider> bridgeColliders, string meshPath)
    {
        if (ground.Count == 0) return $"FAILED: no island or bridge colliders under '{root.name}'.";

        // Colliders under an inactive root still raycast in the editor only if enabled and active;
        // the root may be saved inactive, so turn it on for the bake.
        bool wasActive = root.activeSelf;
        if (!wasActive) root.SetActive(true);
        Physics.SyncTransforms();

        Bounds area = ground[0].bounds;
        foreach (Collider c in ground) area.Encapsulate(c.bounds);
        area.Expand(new Vector3(2f, 0f, 2f));

        int nx = Mathf.CeilToInt(area.size.x / CellSize);
        int nz = Mathf.CeilToInt(area.size.z / CellSize);
        var height = new float[nx, nz];
        var hit = new bool[nx, nz];      // Any ground below (even steep).
        var walk = new bool[nx, nz];     // Ground below that a player can stand on.
        var bridge = new bool[nx, nz];   // Some rope bridge lies under this cell.
        float minSlopeY = Mathf.Cos(MaxWalkableSlope * Mathf.Deg2Rad);
        float rayTop = area.max.y + 5f;
        float rayLen = area.size.y + 10f;

        for (int x = 0; x < nx; x++)
        for (int z = 0; z < nz; z++)
        {
            var origin = new Vector3(area.min.x + (x + 0.5f) * CellSize, rayTop, area.min.z + (z + 0.5f) * CellSize);
            var ray = new Ray(origin, Vector3.down);
            float best = float.NegativeInfinity;
            Vector3 normal = Vector3.up;
            foreach (Collider c in ground)
            {
                if (!c.Raycast(ray, out RaycastHit h, rayLen)) continue;
                if (bridgeColliders.Contains(c)) bridge[x, z] = true;
                if (h.point.y > best)
                {
                    best = h.point.y;
                    normal = h.normal;
                }
            }
            if (float.IsNegativeInfinity(best)) continue;
            hit[x, z] = true;
            height[x, z] = best;
            // A bridge deck is walkable even where a steep cloud lip overhangs its end.
            walk[x, z] = normal.y >= minSlopeY || bridge[x, z];
        }

        // Pull island walls one cell in from the rim, so a sub-cell notch in the cloud's edge can't let a
        // player slip out between the last sampled point and the wall. Bridges keep their full width.
        {
            var eroded = (bool[,])walk.Clone();
            for (int x = 0; x < nx; x++)
            for (int z = 0; z < nz; z++)
            {
                if (!walk[x, z] || bridge[x, z]) continue;
                bool rim = x == 0 || z == 0 || x == nx - 1 || z == nz - 1 ||
                           (!walk[x - 1, z] && !bridge[x - 1, z]) || (!walk[x + 1, z] && !bridge[x + 1, z]) ||
                           (!walk[x, z - 1] && !bridge[x, z - 1]) || (!walk[x, z + 1] && !bridge[x, z + 1]);
                if (rim) eroded[x, z] = false;
            }
            walk = eroded;
        }

        // Steep spots inside an island (a bump, a rock face) are not edges: flood the sky in from the grid
        // border, and treat anything it can't reach that still has ground under it as walkable.
        var outside = new bool[nx, nz];
        var queue = new Queue<Vector2Int>();
        for (int x = 0; x < nx; x++) { Seed(x, 0); Seed(x, nz - 1); }
        for (int z = 0; z < nz; z++) { Seed(0, z); Seed(nx - 1, z); }
        void Seed(int x, int z)
        {
            if (walk[x, z] || outside[x, z]) return;
            outside[x, z] = true;
            queue.Enqueue(new Vector2Int(x, z));
        }
        while (queue.Count > 0)
        {
            Vector2Int p = queue.Dequeue();
            if (p.x > 0) Seed(p.x - 1, p.y);
            if (p.x < nx - 1) Seed(p.x + 1, p.y);
            if (p.y > 0) Seed(p.x, p.y - 1);
            if (p.y < nz - 1) Seed(p.x, p.y + 1);
        }
        int filled = 0;
        for (int x = 0; x < nx; x++)
        for (int z = 0; z < nz; z++)
        {
            if (!walk[x, z] && !outside[x, z] && hit[x, z]) { walk[x, z] = true; filled++; }
        }

        // Pinholes in a cloud's collider (no ground at all, but enclosed and tiny) would become invisible
        // posts in the middle of the island; a player can't fall through them, so close them up.
        var seen = new bool[nx, nz];
        var component = new List<Vector2Int>();
        for (int x = 0; x < nx; x++)
        for (int z = 0; z < nz; z++)
        {
            if (walk[x, z] || outside[x, z] || seen[x, z]) continue;
            component.Clear();
            queue.Enqueue(new Vector2Int(x, z));
            seen[x, z] = true;
            while (queue.Count > 0)
            {
                Vector2Int p = queue.Dequeue();
                component.Add(p);
                for (int k = 0; k < 4; k++)
                {
                    int ax = p.x + (k == 0 ? 1 : k == 1 ? -1 : 0), az = p.y + (k == 2 ? 1 : k == 3 ? -1 : 0);
                    if (ax < 0 || az < 0 || ax >= nx || az >= nz || walk[ax, az] || seen[ax, az]) continue;
                    seen[ax, az] = true;
                    queue.Enqueue(new Vector2Int(ax, az));
                }
            }
            if (component.Count > MaxPinholeCells) continue;
            foreach (Vector2Int p in component)
            {
                walk[p.x, p.y] = true;
                height[p.x, p.y] = NeighbourHeight(p.x, p.y);
                filled++;
            }
        }

        float NeighbourHeight(int x, int z)
        {
            for (int r = 1; r < 8; r++)
            for (int dx = -r; dx <= r; dx++)
            for (int dz = -r; dz <= r; dz++)
            {
                int ax = x + dx, az = z + dz;
                if (ax >= 0 && az >= 0 && ax < nx && az < nz && hit[ax, az]) return height[ax, az];
            }
            return area.center.y;
        }

        // Collect wall segments, merging runs of edges along the same grid line.
        var verts = new List<Vector3>();
        var tris = new List<int>();
        int segments = 0;

        // Edges facing -x / +x: vertical grid lines, runs along z.
        for (int side = -1; side <= 1; side += 2)
        for (int x = 0; x < nx; x++)
        {
            int z = 0;
            while (z < nz)
            {
                if (!IsEdge(x, z, side, 0)) { z++; continue; }
                int start = z;
                float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
                while (z < nz && z - start < MaxRunCells && IsEdge(x, z, side, 0))
                {
                    lo = Mathf.Min(lo, height[x, z]);
                    hi = Mathf.Max(hi, height[x, z]);
                    z++;
                }
                float wx = area.min.x + (x + (side > 0 ? 1f : 0f)) * CellSize;
                AddQuad(new Vector3(wx, 0f, area.min.z + start * CellSize),
                        new Vector3(wx, 0f, area.min.z + z * CellSize), lo - WallDepth, hi + WallHeight);
            }
        }

        // Edges facing -z / +z: horizontal grid lines, runs along x.
        for (int side = -1; side <= 1; side += 2)
        for (int z = 0; z < nz; z++)
        {
            int x = 0;
            while (x < nx)
            {
                if (!IsEdge(x, z, 0, side)) { x++; continue; }
                int start = x;
                float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
                while (x < nx && x - start < MaxRunCells && IsEdge(x, z, 0, side))
                {
                    lo = Mathf.Min(lo, height[x, z]);
                    hi = Mathf.Max(hi, height[x, z]);
                    x++;
                }
                float wz = area.min.z + (z + (side > 0 ? 1f : 0f)) * CellSize;
                AddQuad(new Vector3(area.min.x + start * CellSize, 0f, wz),
                        new Vector3(area.min.x + x * CellSize, 0f, wz), lo - WallDepth, hi + WallHeight);
            }
        }

        bool IsEdge(int x, int z, int dx, int dz)
        {
            if (!walk[x, z]) return false;
            int ox = x + dx, oz = z + dz;
            if (ox < 0 || oz < 0 || ox >= nx || oz >= nz || !walk[ox, oz]) return true;
            // A cliff down to a lower ledge is an edge too (walled from the top only): dropping onto the
            // ledge would leave the player stuck below it.
            // Bridge decks ramp steeply onto the islands, so never wall a step that touches a bridge.
            if (bridge[x, z] || bridge[ox, oz]) return false;
            return height[x, z] - height[ox, oz] > MaxStepDown;
        }

        void AddQuad(Vector3 a, Vector3 b, float bottom, float top)
        {
            int i = verts.Count;
            verts.Add(new Vector3(a.x, bottom, a.z));
            verts.Add(new Vector3(b.x, bottom, b.z));
            verts.Add(new Vector3(b.x, top, b.z));
            verts.Add(new Vector3(a.x, top, a.z));
            // Both windings: a player is stopped from either side.
            tris.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3 });
            tris.AddRange(new[] { i, i + 2, i + 1, i, i + 3, i + 2 });
            segments++;
        }

        if (!wasActive) root.SetActive(false);
        if (segments == 0) return "FAILED: no edges found.";

        // Mesh lives in the root's local space so the walls move with the islands.
        Transform rt = root.transform;
        for (int i = 0; i < verts.Count; i++) verts[i] = rt.InverseTransformPoint(verts[i]);

        // Always write a fresh asset: a MeshCollider refused to take back a mesh asset edited in place.
        var mesh = new Mesh { name = Path.GetFileNameWithoutExtension(meshPath) };
        mesh.indexFormat = verts.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        if (AssetDatabase.LoadAssetAtPath<Mesh>(meshPath) != null) AssetDatabase.DeleteAsset(meshPath);
        Directory.CreateDirectory(Path.GetDirectoryName(meshPath));
        AssetDatabase.CreateAsset(mesh, meshPath);
        AssetDatabase.SaveAssets();
        mesh = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);

        Transform walls = rt.Find(CloudIslandTravel.EdgeWallsName);
        if (walls == null)
        {
            var go = new GameObject(CloudIslandTravel.EdgeWallsName);
            Undo.RegisterCreatedObjectUndo(go, "Bake Cloud Edge Walls");
            go.transform.SetParent(rt, false);
            walls = go.transform;
        }
        walls.localPosition = Vector3.zero;
        walls.localRotation = Quaternion.identity;
        walls.localScale = Vector3.one;

        Transform colT = walls.Find(ColliderName);
        if (colT == null)
        {
            var go = new GameObject(ColliderName);
            Undo.RegisterCreatedObjectUndo(go, "Bake Cloud Edge Walls");
            go.transform.SetParent(walls, false);
            colT = go.transform;
        }
        colT.localPosition = Vector3.zero;
        colT.localRotation = Quaternion.identity;
        colT.localScale = Vector3.one;
        colT.gameObject.isStatic = true;
        var mc = colT.GetComponent<MeshCollider>();
        if (mc == null) mc = Undo.AddComponent<MeshCollider>(colT.gameObject);
        Undo.RecordObject(mc, "Bake Cloud Edge Walls");
        mc.convex = false;
        mc.sharedMesh = mesh;
        EditorUtility.SetDirty(mc);
        if (mc.sharedMesh == null) return "FAILED: the MeshCollider would not take the baked mesh.";

        // Off until the player lands (CloudIslandTravel turns it on).
        walls.gameObject.SetActive(false);
        EditorSceneManager.MarkSceneDirty(root.scene);

        return $"Baked {segments} wall pieces ({tris.Count / 3} tris) from {ground.Count} ground colliders on a " +
               $"{nx}x{nz} grid; filled {filled} interior steep cells. Mesh: {meshPath}";
    }

    private static GameObject FindRoot()
    {
        for (int s = 0; s < UnityEngine.SceneManagement.SceneManager.sceneCount; s++)
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(s);
            if (!scene.isLoaded) continue;
            foreach (GameObject go in scene.GetRootGameObjects())
                if (go.name == DhikrZoneVisibility.RootName) return go;
        }
        return null;
    }

    /// <summary>The walkable cloud surfaces ("Cloud_* Isle") and the rope bridges between them.</summary>
    private static List<Collider> CollectGround(Transform root, HashSet<Collider> bridges)
    {
        var list = new List<Collider>();
        foreach (Transform child in root)
        {
            if (child.name == CloudIslandTravel.EdgeWallsName || child.name == "Distant Islets") continue;
            if (child.name.StartsWith("Rope Bridge"))
            {
                foreach (Collider c in child.GetComponentsInChildren<Collider>(true))
                    if (!c.isTrigger) { list.Add(c); bridges.Add(c); }
                continue;
            }
            foreach (Transform isle in child)
            {
                if (!isle.name.StartsWith("Cloud_")) continue;
                Collider c = isle.GetComponent<Collider>();
                if (c != null && !c.isTrigger) list.Add(c);
            }
        }
        return list;
    }
}
