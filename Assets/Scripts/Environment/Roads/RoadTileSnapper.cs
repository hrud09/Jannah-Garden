using System.Collections.Generic;
using UnityEngine;

/// <summary>Where a tile would end up if the player laid it where they are aiming.</summary>
public struct RoadTileFit
{
    /// <summary>Tile centre on the ground plane.</summary>
    public Vector2 centre;

    /// <summary>Degrees about Y.</summary>
    public float yaw;

    /// <summary>True when the tile locked onto a neighbour rather than sitting where the crosshair was.</summary>
    public bool snapped;

    /// <summary>True when the tile cannot go here — it would overlap one already down.</summary>
    public bool blocked;
}

/// <summary>
/// Fits one tile against the ones already on the ground, corner to corner.
///
/// <para>Tiles are not squares on a lattice: the set runs from long paving bricks to hexagons, and the
/// roads bend. So instead of rounding the tile to a grid cell, this takes the real outline of the tile
/// the player is holding (<see cref="RoadTileFootprint"/>) and the real outlines of its neighbours, and
/// tries gluing every edge of the one to every edge of the others. Each glue brings a corner of the new
/// tile onto a corner of its neighbour and turns the tile so the two edges run flush — which is what
/// makes a hexagon meet a hexagon and a brick course carry on in line, rather than sitting near it.
/// The candidate whose centre lands closest to where the player is actually aiming wins.</para>
///
/// <para>Pure geometry: it reads the store, never writes to it.</para>
/// </summary>
public static class RoadTileSnapper
{
    /// <summary>How far from the aim point a neighbour can be and still be worth trying to glue onto.</summary>
    private const float SearchRadius = 2.2f;

    /// <summary>
    /// How far a glued fit may drag the tile away from the crosshair before the player is taken to mean
    /// "not there". Generous, because snapping is the point of the mode — but not so generous that the
    /// tile teleports across the road.
    /// </summary>
    private const float MaxSnapPull = 0.85f;

    private static readonly List<Vector2> GhostPoly = new List<Vector2>(16);
    private static readonly List<Vector2> OtherPoly = new List<Vector2>(16);
    private static readonly List<Vector2> TestPoly = new List<Vector2>(16);

    // Kept apart from OtherPoly on purpose: Fit walks a neighbour's edges while calling Overlaps, which
    // reuses OtherPoly for every tile it checks. Sharing one list would rewrite the edges mid-walk.
    private static readonly List<Vector2> NeighbourPoly = new List<Vector2>(16);

    /// <summary>
    /// Works out where a tile of <paramref name="type"/> goes if the player is aiming at
    /// <paramref name="aim"/>, holding it at <paramref name="freeYaw"/> degrees.
    /// </summary>
    public static RoadTileFit Fit(RoadPavingStore store, RoadTileLayout layout, int type, Vector2 aim, float freeYaw)
    {
        var fit = new RoadTileFit { centre = aim, yaw = freeYaw, snapped = false, blocked = false };
        if (store == null || layout == null) return fit;

        RoadTileFootprint mine = layout.FootprintOf(type);
        if (mine == null) return fit;

        float gap = Mathf.Max(0f, layout.handGap);
        List<int> neighbours = store.Near(aim, SearchRadius);

        float bestScore = float.MaxValue;
        bool found = false;
        Vector2 bestCentre = aim;
        float bestYaw = freeYaw;

        foreach (int index in neighbours)
        {
            PavedTile other = store.TileAt(index);
            if (other == null) continue;
            RoadTileFootprint theirs = layout.FootprintOf(other.type);
            if (theirs == null) continue;

            Vector2 otherCentre = new Vector2(other.x, other.z);
            BuildWorld(NeighbourPoly, theirs, otherCentre, other.yaw);
            int on = NeighbourPoly.Count;

            for (int e = 0; e < on; e++)
            {
                Vector2 a = NeighbourPoly[e];
                Vector2 b = NeighbourPoly[(e + 1) % on];
                Vector2 edge = b - a;
                if (edge.sqrMagnitude < 1e-6f) continue;

                // Outward from the neighbour, so the two tiles end up side by side rather than on top
                // of each other, with the grout gap between them.
                Vector2 outward = new Vector2(edge.y, -edge.x).normalized;
                if (Vector2.Dot(outward, (a + b) * 0.5f - otherCentre) < 0f) outward = -outward;
                Vector2 push = outward * gap;

                int mn = mine.points.Length;
                for (int g = 0; g < mn; g++)
                {
                    Vector2 p = mine.points[g];
                    Vector2 q = mine.points[(g + 1) % mn];
                    Vector2 localEdge = q - p;
                    if (localEdge.sqrMagnitude < 1e-6f) continue;

                    // Glue the new tile's edge onto this one reversed (p to b, q to a), which is what
                    // puts the two tiles back to back instead of overlapping.
                    float yaw = YawThatMaps(localEdge, a - b);

                    // Two corner-to-corner alignments: pin p onto b, or pin q onto a. They are the same
                    // placement when the two edges are the same length, and both are worth trying when
                    // they are not — a short brick can meet a long one at either end.
                    for (int v = 0; v < 2; v++)
                    {
                        Vector2 centre = v == 0
                            ? b - Rotate(p, yaw)
                            : a - Rotate(q, yaw);
                        centre += push;

                        float score = (centre - aim).sqrMagnitude;
                        if (score >= bestScore || score > MaxSnapPull * MaxSnapPull) continue;

                        BuildWorld(TestPoly, mine, centre, yaw);
                        if (Overlaps(store, layout, TestPoly, centre, mine.radius, gap, null)) continue;

                        bestScore = score;
                        bestCentre = centre;
                        bestYaw = yaw;
                        found = true;
                    }
                }
            }
        }

        if (found)
        {
            fit.centre = bestCentre;
            fit.yaw = bestYaw;
            fit.snapped = true;
            fit.blocked = false;
            return fit;
        }

        // Nothing to lock onto: the tile sits where the crosshair is, turned the way the player is
        // holding it, and is only refused if it would land on top of something.
        BuildWorld(TestPoly, mine, aim, freeYaw);
        fit.blocked = Overlaps(store, layout, TestPoly, aim, mine.radius, gap, null);
        return fit;
    }

    /// <summary>The world outline of a tile already on the ground.</summary>
    public static void BuildWorld(List<Vector2> into, RoadTileFootprint f, Vector2 centre, float yaw)
    {
        into.Clear();
        for (int i = 0; i < f.points.Length; i++) into.Add(centre + Rotate(f.points[i], yaw));
    }

    /// <summary>Rotates a point in the tile's own XZ by <paramref name="yawDegrees"/> about Y.</summary>
    public static Vector2 Rotate(Vector2 v, float yawDegrees)
    {
        float r = yawDegrees * Mathf.Deg2Rad;
        float c = Mathf.Cos(r), s = Mathf.Sin(r);
        // Matches Quaternion.Euler(0, yaw, 0) applied to (x, 0, z).
        return new Vector2(v.x * c + v.y * s, -v.x * s + v.y * c);
    }

    /// <summary>The yaw that turns <paramref name="from"/> onto <paramref name="to"/>.</summary>
    private static float YawThatMaps(Vector2 from, Vector2 to)
    {
        float a = Mathf.Atan2(from.y, from.x);
        float b = Mathf.Atan2(to.y, to.x);
        return (a - b) * Mathf.Rad2Deg;
    }

    /// <summary>
    /// True if this outline would sit on top of a tile already down. The grout gap is allowed: two
    /// tiles that share an edge are touching, not overlapping, so both outlines are pulled in slightly
    /// before the test.
    /// </summary>
    public static bool Overlaps(RoadPavingStore store, RoadTileLayout layout, List<Vector2> world,
                                Vector2 centre, float radius, float gap, PavedTile ignore)
    {
        float inset = Mathf.Max(0.01f, gap * 0.45f);
        Shrink(GhostPoly, world, centre, inset);

        foreach (int index in store.Near(centre, radius + SearchRadius))
        {
            PavedTile other = store.TileAt(index);
            if (other == null || ReferenceEquals(other, ignore)) continue;
            RoadTileFootprint theirs = layout.FootprintOf(other.type);
            if (theirs == null) continue;

            var oc = new Vector2(other.x, other.z);
            if ((oc - centre).sqrMagnitude > (radius + theirs.radius) * (radius + theirs.radius)) continue;

            BuildWorld(OtherPoly, theirs, oc, other.yaw);
            Shrink(OtherPoly, OtherPoly, oc, inset);
            if (Intersect(GhostPoly, OtherPoly)) return true;
        }
        return false;
    }

    /// <summary>Pulls an outline in toward its own centre, so touching outlines read as separate.</summary>
    private static void Shrink(List<Vector2> into, IList<Vector2> source, Vector2 centre, float by)
    {
        var copy = into == source ? new List<Vector2>(source) : null;
        IList<Vector2> src = copy ?? source;
        into.Clear();
        for (int i = 0; i < src.Count; i++)
        {
            Vector2 d = src[i] - centre;
            float len = d.magnitude;
            float k = len > 1e-4f ? Mathf.Max(0f, len - by) / len : 0f;
            into.Add(centre + d * k);
        }
    }

    /// <summary>Separating-axis test between two convex outlines.</summary>
    private static bool Intersect(List<Vector2> a, List<Vector2> b)
    {
        return !HasSeparatingAxis(a, b) && !HasSeparatingAxis(b, a);
    }

    private static bool HasSeparatingAxis(List<Vector2> from, List<Vector2> other)
    {
        int n = from.Count;
        for (int i = 0; i < n; i++)
        {
            Vector2 edge = from[(i + 1) % n] - from[i];
            if (edge.sqrMagnitude < 1e-8f) continue;
            var axis = new Vector2(-edge.y, edge.x);

            Project(from, axis, out float minA, out float maxA);
            Project(other, axis, out float minB, out float maxB);
            if (maxA < minB || maxB < minA) return true;
        }
        return false;
    }

    private static void Project(List<Vector2> poly, Vector2 axis, out float min, out float max)
    {
        min = float.MaxValue;
        max = float.MinValue;
        for (int i = 0; i < poly.Count; i++)
        {
            float d = Vector2.Dot(poly[i], axis);
            if (d < min) min = d;
            if (d > max) max = d;
        }
    }
}
