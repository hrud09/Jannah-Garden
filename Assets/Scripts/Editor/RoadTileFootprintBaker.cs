using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Works out the ground outline of each Garden Tile and writes it into the
/// <see cref="RoadTileLayout"/>, along with the tiles' names and prices.
///
/// <para>The baked roads never needed an outline — their matrices already hold a finished pattern. The
/// paving the player does by hand needs one for every tile, because <see cref="RoadTileSnapper"/> fits
/// a tile against its neighbours along real edges: a hexagon has to meet a hexagon on a flat side, not
/// on the side of a box drawn around it.</para>
///
/// <para>The outline is the convex hull of the mesh seen from above, thinned down to the handful of
/// corners that actually turn. A hexagon comes out with six points, a paving brick with four.</para>
/// </summary>
public static class RoadTileFootprintBaker
{
    private const string LayoutPath = "Assets/3D Assets/Garden Tiles/RoadTileLayout.asset";

    /// <summary>
    /// Corners closer together than this share of the tile's own size are one corner. Measured against
    /// the tile rather than in absolute metres because the stones are bevelled: a brick's corner is a
    /// run of three or four hull points a centimetre apart, and keeping them would let a tile snap onto
    /// a bevel facet instead of onto the long edge the player can see.
    /// </summary>
    private const float MergeFraction = 0.22f;

    /// <summary>
    /// How far a corner may sit off the line between its neighbours, as a share of the tile's size,
    /// before it counts as a real corner rather than a wobble in the mesh.
    /// </summary>
    private const float FlatFraction = 0.09f;

    /// <summary>Most corners an outline is allowed. Keeps the snap search cheap on a phone.</summary>
    private const int MaxCorners = 8;

    /// <summary>What one tile of each type costs the player to lay by hand, in Noor coins.</summary>
    private static readonly int[] Costs = { 8, 10, 9, 14, 11 };

    [MenuItem("Jannah/Roads/Bake Tile Footprints")]
    public static void BakeMenu()
    {
        RoadTileLayout layout = AssetDatabase.LoadAssetAtPath<RoadTileLayout>(LayoutPath);
        if (layout == null)
        {
            Debug.LogError($"[Roads] No layout at {LayoutPath}. Run Jannah/Roads/Build Road Tiles first.");
            return;
        }
        Bake(layout);
        EditorUtility.SetDirty(layout);
        AssetDatabase.SaveAssets();
    }

    /// <summary>Fills in the footprints, names and prices. Safe to re-run.</summary>
    public static void Bake(RoadTileLayout layout)
    {
        if (layout == null || layout.nearMeshes == null) return;

        int n = layout.nearMeshes.Length;
        var footprints = new RoadTileFootprint[n];
        var names = new string[n];
        var report = new List<string>();

        for (int i = 0; i < n; i++)
        {
            Mesh mesh = layout.nearMeshes[i];
            names[i] = mesh != null ? Pretty(mesh.name) : "Tile " + i;
            footprints[i] = mesh != null ? Outline(mesh) : new RoadTileFootprint();
            report.Add($"{names[i]}: {footprints[i].points.Length} corners, r={footprints[i].radius:0.00} m");
        }

        layout.footprints = footprints;
        layout.tileNames = names;

        if (layout.tileCosts == null || layout.tileCosts.Length != n)
        {
            layout.tileCosts = new int[n];
            for (int i = 0; i < n; i++) layout.tileCosts[i] = i < Costs.Length ? Costs[i] : layout.defaultTileCost;
        }

        Debug.Log("[Roads] Tile footprints:\n  " + string.Join("\n  ", report));
    }

    private static RoadTileFootprint Outline(Mesh mesh)
    {
        Vector3[] verts = mesh.vertices;
        var flat = new List<Vector2>(verts.Length);
        foreach (Vector3 v in verts) flat.Add(new Vector2(v.x, v.z));

        List<Vector2> hull = ConvexHull(flat);

        float radius = 0f;
        foreach (Vector2 p in hull) radius = Mathf.Max(radius, p.magnitude);

        hull = Thin(hull, radius);
        radius = 0f;
        foreach (Vector2 p in hull) radius = Mathf.Max(radius, p.magnitude);

        return new RoadTileFootprint { points = hull.ToArray(), radius = radius };
    }

    /// <summary>Andrew's monotone chain, counter-clockwise.</summary>
    private static List<Vector2> ConvexHull(List<Vector2> points)
    {
        if (points.Count < 3) return new List<Vector2>(points);

        points.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));

        var hull = new List<Vector2>(points.Count * 2);
        for (int pass = 0; pass < 2; pass++)
        {
            int start = hull.Count;
            // Forward for the lower chain, backward for the upper one.
            for (int k = 0; k < points.Count; k++)
            {
                Vector2 p = pass == 0 ? points[k] : points[points.Count - 1 - k];
                while (hull.Count >= start + 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0f)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1); // the chain's last point starts the next chain
        }
        return hull;
    }

    private static float Cross(Vector2 o, Vector2 a, Vector2 b) =>
        (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);

    /// <summary>
    /// Cuts the hull down to the corners that carry the tile's shape: first by merging the clusters a
    /// bevel leaves behind, then by taking away whichever corner sits closest to the straight line
    /// between its neighbours, until none is left that the eye would read as flat.
    /// </summary>
    private static List<Vector2> Thin(List<Vector2> hull, float radius)
    {
        float merge = Mathf.Max(0.004f, radius * MergeFraction);
        float flat = Mathf.Max(0.002f, radius * FlatFraction);

        var kept = new List<Vector2>(hull.Count);
        foreach (Vector2 p in hull)
        {
            if (kept.Count > 0 && Vector2.Distance(kept[kept.Count - 1], p) < merge) continue;
            kept.Add(p);
        }
        if (kept.Count > 3 && Vector2.Distance(kept[0], kept[kept.Count - 1]) < merge)
            kept.RemoveAt(kept.Count - 1);

        while (kept.Count > 3)
        {
            float smallest = float.MaxValue;
            int at = -1;
            for (int i = 0; i < kept.Count; i++)
            {
                Vector2 a = kept[(i - 1 + kept.Count) % kept.Count];
                Vector2 b = kept[i];
                Vector2 c = kept[(i + 1) % kept.Count];
                float deviation = PointToLine(b, a, c);
                if (deviation >= smallest) continue;
                smallest = deviation;
                at = i;
            }
            if (at < 0) break;
            if (smallest >= flat && kept.Count <= MaxCorners) break;
            kept.RemoveAt(at);
        }
        return kept;
    }

    /// <summary>Perpendicular distance from <paramref name="p"/> to the line through a and b.</summary>
    private static float PointToLine(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float len = ab.magnitude;
        if (len < 1e-5f) return Vector2.Distance(p, a);
        return Mathf.Abs(ab.x * (a.y - p.y) - ab.y * (a.x - p.x)) / len;
    }

    private static string Pretty(string meshName)
    {
        if (string.IsNullOrEmpty(meshName)) return "Tile";
        string s = meshName.Replace('_', ' ').Trim();
        var sb = new System.Text.StringBuilder(s.Length + 4);
        for (int i = 0; i < s.Length; i++)
        {
            if (i > 0 && char.IsUpper(s[i]) && !char.IsUpper(s[i - 1]) && s[i - 1] != ' ') sb.Append(' ');
            sb.Append(s[i]);
        }
        s = sb.ToString();

        // Every mesh in the set is called "PathTile<Something>", so the prefix tells the player
        // nothing and costs a whole line on a tile card: "Path Tile Rounded Square" wraps to three.
        const string prefix = "Path Tile ";
        if (s.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase) && s.Length > prefix.Length)
            s = s.Substring(prefix.Length);

        return s.Trim();
    }
}
