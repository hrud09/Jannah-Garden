using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Remembers where the player has walked on a Dhikr zone since getting off the Pegasus, so they can be walked
/// back to it. The islands and rope bridges have no navigation data, but ground the player has already covered
/// is known to be walkable. The way back is the shortest one over that ground, with bends cut straight
/// wherever the ground between is clear and unbroken.
/// </summary>
public sealed class DhikrZoneTrail
{
    private const float Spacing = 1f;      // Metres between remembered spots.
    private const float MergeRadius = 0.6f; // Coming this close to a remembered spot reuses it.
    private const float LinkRadius = 1.8f; // Spots this close are joined when the ground between is clear.
    private const float JumpDistance = 4f; // Moving further than this at once was a teleport, not a walk.
    private const float MaxStraight = 30f; // Longest shortcut tried when straightening the route.

    private readonly List<Vector3> _spots = new List<Vector3>();
    private readonly List<List<int>> _links = new List<List<int>>();
    private int _current = -1;

    private readonly CharacterController _body;
    private readonly Transform _ignore;

    public DhikrZoneTrail(CharacterController body)
    {
        _body = body;
        _ignore = body != null ? body.transform : null;
    }

    public void Clear()
    {
        _spots.Clear();
        _links.Clear();
        _current = -1;
    }

    /// <summary>Call while the player is on foot; the first call after <see cref="Clear"/> marks the Pegasus's end.</summary>
    public void Record(Vector3 position)
    {
        if (_current < 0) { _current = Add(position); return; }

        float moved = Vector3.Distance(position, _spots[_current]);
        if (moved < Spacing) return;

        int near = Nearest(position, moved > JumpDistance ? LinkRadius : MergeRadius);
        int next = near >= 0 ? near : Add(position);
        if (moved <= JumpDistance) Link(_current, next);

        if (near < 0)
        {
            for (int i = 0; i < next; i++)
                if (Vector3.Distance(_spots[i], position) <= LinkRadius && IsClear(_spots[i], position)) Link(i, next);
        }
        _current = next;
    }

    /// <summary>The way from <paramref name="from"/> back to where the player got off, or null if it isn't known.</summary>
    public List<Vector3> RouteBack(Vector3 from)
    {
        if (_current < 0) return null;

        // Breadth first from the Pegasus's end: spots are evenly spaced, so fewest steps is the shortest way.
        var towardStart = new int[_spots.Count];
        for (int i = 0; i < towardStart.Length; i++) towardStart[i] = -1;
        towardStart[0] = 0;
        var queue = new Queue<int>();
        queue.Enqueue(0);
        while (queue.Count > 0)
        {
            int at = queue.Dequeue();
            foreach (int n in _links[at])
            {
                if (towardStart[n] >= 0) continue;
                towardStart[n] = at;
                queue.Enqueue(n);
            }
        }
        if (towardStart[_current] < 0) return null;

        var raw = new List<Vector3> { from };
        for (int i = _current; ; i = towardStart[i])
        {
            raw.Add(_spots[i]);
            if (i == 0) break;
        }

        // Cut straight to the furthest spot ahead that can be walked to directly.
        var route = new List<Vector3>();
        int here = 0;
        while (here < raw.Count - 1)
        {
            int next = here + 1;
            for (int j = here + 2; j < raw.Count; j++)
            {
                if (Vector3.Distance(raw[here], raw[j]) > MaxStraight) break;
                if (IsClear(raw[here], raw[j])) next = j;
            }
            route.Add(raw[next]);
            here = next;
        }
        return route;
    }

    private int Add(Vector3 position)
    {
        _spots.Add(position);
        _links.Add(new List<int>());
        return _spots.Count - 1;
    }

    private void Link(int a, int b)
    {
        if (a == b || _links[a].Contains(b)) return;
        _links[a].Add(b);
        _links[b].Add(a);
    }

    private int Nearest(Vector3 position, float radius)
    {
        int best = -1;
        float bestDistance = radius;
        for (int i = 0; i < _spots.Count; i++)
        {
            float d = Vector3.Distance(_spots[i], position);
            if (d > bestDistance) continue;
            bestDistance = d;
            best = i;
        }
        return best;
    }

    private static readonly RaycastHit[] Hits = new RaycastHit[16];
    private static readonly Collider[] Overlaps = new Collider[16];

    /// <summary>Unbroken, gentle ground and room for the player's body all the way from a to b (player pivots).</summary>
    private bool IsClear(Vector3 a, Vector3 b)
    {
        if (_body == null) return false;

        const float step = 0.4f;
        const float maxRise = 0.35f;
        const float kneeHeight = 0.45f; // Lower things are stepped over; the ground check covers them.
        float feetOffset = _body.center.y - _body.height * 0.5f;
        float radius = _body.radius;
        int count = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(a, b) / step));

        if (!TryGround(a + Vector3.up * feetOffset, 1f, out float ground)) return false;
        for (int i = 1; i <= count; i++)
        {
            Vector3 p = Vector3.Lerp(a, b, (float)i / count);
            p.y = ground;
            if (!TryGround(p, maxRise, out ground)) return false;

            Vector3 low = new Vector3(p.x, ground + kneeHeight + radius, p.z);
            Vector3 high = new Vector3(p.x, Mathf.Max(low.y, ground + _body.height - radius), p.z);
            int n = Physics.OverlapCapsuleNonAlloc(low, high, radius, Overlaps, ~0, QueryTriggerInteraction.Ignore);
            for (int k = 0; k < n; k++)
                if (!Overlaps[k].transform.IsChildOf(_ignore)) return false;
        }
        return Mathf.Abs(ground - (b.y + feetOffset)) < 1f; // Ended on b's level, not under or over it.
    }

    private bool TryGround(Vector3 feet, float tolerance, out float y)
    {
        y = float.NegativeInfinity;
        int n = Physics.RaycastNonAlloc(feet + Vector3.up * tolerance, Vector3.down, Hits, tolerance * 2f, ~0,
                                        QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
            if (!Hits[i].collider.transform.IsChildOf(_ignore)) y = Mathf.Max(y, Hits[i].point.y);
        return !float.IsNegativeInfinity(y);
    }
}
