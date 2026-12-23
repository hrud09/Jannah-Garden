using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Flight paths between Jannah Garden and the zones floating above it, and from one zone to another. A straight line up
/// would run into the islands' undersides, so the Pegasus circles out from under them, spirals up through the
/// clouds beside them, and glides in from above. The way home is the same in reverse.
/// </summary>
public static class CloudSpiralPath
{
    /// <summary>Radius of the spiral round the zone's centre: clear of the outermost island (~105 m).</summary>
    public const float Radius = 130f;

    private const float ApproachHeight = 34f; // above the landing spot; the tallest trees are ~18 m
    private const float ExitHeight = 27f;
    private const float ClimbSlope = 0.42f;   // metres up per metre along
    private const float DescentSlope = 0.36f;
    private const int SpiralSamples = 96, GlideSamples = 48;

    /// <summary>From the garden, up round the islands and down onto <paramref name="landing"/>.</summary>
    public static Vector3[] Up(Vector3 start, Vector3 forward, Vector3 centre, Vector3 landing)
    {
        Vector3 from = start + Vector3.up * 2.5f;
        Polar(from, forward, centre, out float r0, out float a0);
        float top = landing.y + ApproachHeight;

        // Come in from whichever quarter needs the shortest spiral that is still gentle enough.
        float need = NeededSweep(top - from.y, ClimbSlope);
        float sweep = float.MaxValue;
        for (int quarter = 0; quarter < 4; quarter++)
        {
            float s = Sweep(a0, quarter * 90f, need);
            if (Mathf.Abs(s) < Mathf.Abs(sweep)) sweep = s;
        }

        var points = new List<Vector3>(SpiralSamples + GlideSamples);
        for (int i = 0; i < SpiralSamples; i++)
        {
            float t = i / (SpiralSamples - 1f);
            float r = Mathf.Lerp(r0, Radius, Mathf.SmoothStep(0f, 1f, t / 0.4f)); // out from under the islands first
            points.Add(At(centre, r, a0 + sweep * t, Mathf.Lerp(from.y, top, t)));
        }

        Vector3 p0 = points[points.Count - 1];
        Vector3 along = Tangent(a0 + sweep, sweep);
        Vector3 inward = Flat(landing - p0).normalized;
        AddBezier(points, p0, p0 + along * 45f + inward * 25f, landing - inward * 21f + Vector3.up * 12f, landing);
        return points.ToArray();
    }

    /// <summary>From anywhere on the zone, out over its edge and down through the clouds to <paramref name="end"/>.</summary>
    public static Vector3[] Down(Vector3 start, Vector3 forward, Vector3 centre, Vector3 end)
    {
        Vector3 from = start + Vector3.up * 2.5f;
        Polar(from, forward, centre, out _, out float a0);
        float top = Mathf.Max(from.y, centre.y) + ExitHeight;

        Polar(end, forward, centre, out float r1, out float a1);
        float sweep = Sweep(a0, a1, NeededSweep(top - end.y, DescentSlope));

        var points = new List<Vector3>(SpiralSamples + GlideSamples) { from };
        Vector3 rim = At(centre, Radius, a0, top);
        Vector3 outward = Flat(rim - centre).normalized;
        AddBezier(points, from, from + Vector3.up * (ExitHeight * 0.8f) + outward * 12f,
                  rim - Tangent(a0, sweep) * 30f - outward * 15f, rim);
        for (int i = 1; i < SpiralSamples; i++)
        {
            float t = i / (SpiralSamples - 1f);
            float r = Mathf.Lerp(Radius, r1, Mathf.SmoothStep(0f, 1f, (t - 0.6f) / 0.4f)); // in only once below them
            points.Add(At(centre, r, a0 + sweep * t, Mathf.Lerp(top, end.y, t)));
        }
        return points.ToArray();
    }

    /// <summary>
    /// From one zone to another: out over the edge, down through the clouds to <paramref name="lowY"/>, a level
    /// stretch in the open below them, then up through the clouds again and down onto <paramref name="landing"/>.
    /// The low stretch is placed where the whole flight is short and smooth, and near <paramref name="garden"/>
    /// so there is something to see below.
    /// </summary>
    public static Vector3[] Between(Vector3 start, Vector3 forward, Vector3 fromCentre, Vector3 toCentre,
                                    Vector3 landing, Vector3 garden, float lowY)
    {
        const float level = 35f;
        List<Vector3> best = null;
        float bestCost = float.MaxValue;
        for (int angle = 0; angle < 360; angle += 15)
        {
            Vector3 low = At(fromCentre, Radius, angle, lowY);
            Vector3[] down = Down(start, forward, fromCentre, low);
            Vector3 heading = Flat(low - down[down.Length - 2]).normalized;
            Vector3 climbFrom = low + heading * level;
            Vector3[] up = Up(climbFrom - Vector3.up * 2.5f, heading, toCentre, landing);

            float cost = Length(down) + Length(up)
                       + 2f * Vector3.Angle(heading, Flat(up[1] - up[0]))
                       + 3f * Mathf.Max(0f, Flat(low - garden).magnitude - 90f);
            if (cost >= bestCost) continue;
            bestCost = cost;
            best = new List<Vector3>(down);
            for (int i = 1; i < 6; i++) best.Add(Vector3.Lerp(low, climbFrom, i / 6f));
            best.AddRange(up);
        }
        return best.ToArray();
    }

    private static float Length(Vector3[] points)
    {
        float length = 0f;
        for (int i = 1; i < points.Length; i++) length += Vector3.Distance(points[i - 1], points[i]);
        return length;
    }

    // At most half a turn is ever required: one of the two ways round always offers that much.
    private static float NeededSweep(float height, float slope) =>
        Mathf.Min(180f, Mathf.Max(0f, height) / slope / Radius * Mathf.Rad2Deg);

    /// <summary>Signed turn (degrees) from one bearing to another: the shorter way round that is at least <paramref name="need"/>.</summary>
    private static float Sweep(float fromAngle, float toAngle, float need)
    {
        float left = Mathf.Repeat(toAngle - fromAngle, 360f);
        float right = left - 360f;
        bool leftOk = left >= need - 0.01f, rightOk = -right >= need - 0.01f;
        if (leftOk && rightOk) return left <= -right ? left : right;
        return leftOk ? left : right;
    }

    private static void Polar(Vector3 p, Vector3 forward, Vector3 centre, out float radius, out float angle)
    {
        Vector3 d = Flat(p - centre);
        radius = d.magnitude;
        if (radius < 10f) d = Flat(forward).sqrMagnitude > 0.01f ? Flat(forward) : Vector3.right;
        angle = Mathf.Atan2(d.z, d.x) * Mathf.Rad2Deg;
    }

    private static Vector3 At(Vector3 centre, float radius, float angle, float y) =>
        new Vector3(centre.x + Mathf.Cos(angle * Mathf.Deg2Rad) * radius, y,
                    centre.z + Mathf.Sin(angle * Mathf.Deg2Rad) * radius);

    private static Vector3 Tangent(float angle, float sweep) =>
        new Vector3(-Mathf.Sin(angle * Mathf.Deg2Rad), 0f, Mathf.Cos(angle * Mathf.Deg2Rad)) * Mathf.Sign(sweep);

    private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

    private static void AddBezier(List<Vector3> points, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3)
    {
        for (int i = 1; i <= GlideSamples; i++)
        {
            float t = (float)i / GlideSamples, u = 1f - t;
            points.Add(u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3);
        }
    }
}
