using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Every fence section standing in the garden, and the joints between them.
///
/// <para>Two jobs. While a section is being placed it offers snap candidates: positions where the new
/// section's post lands on a free open end, or its open end lands on an existing post, either straight
/// on or turning a right angle. Once sections are down it keeps the end caps right: an open end that
/// no other section's post covers gets a closing post, and loses it again the moment one does.</para>
///
/// <para>Caps are derived, never saved. <see cref="ItemPlacementManager"/> registers a section when it
/// is placed or restored from a save and unregisters it before it leaves the garden, and the caps are
/// recomputed on every change — a garden holds tens of sections, not thousands.</para>
/// </summary>
public static class FenceNetwork
{
    /// <summary>One place a new section could snap to.</summary>
    public struct Candidate
    {
        /// <summary>Where the new section's pivot goes (Y is left for the caller to resolve).</summary>
        public Vector3 centre;

        /// <summary>The new section's yaw, a multiple of 90.</summary>
        public float yaw;

        /// <summary>The placed section this candidate attaches to.</summary>
        public FenceSegment anchor;

        /// <summary>True when the new section carries straight on from <see cref="anchor"/> rather than turning.</summary>
        public bool straight;

        /// <summary>True when the new section's open end meets the anchor's post (rather than its post
        /// meeting the anchor's open end).</summary>
        public bool ontoPost;

        /// <summary>The lattice corner of the joint with <see cref="anchor"/>.</summary>
        public Vector2Int joint;
    }

    private static readonly List<FenceSegment> _segments = new List<FenceSegment>();
    private static readonly Dictionary<FenceSegment, GameObject> _caps = new Dictionary<FenceSegment, GameObject>();

    /// <summary>How far (metres) a post may sit below the panel arriving at it and still close that end.</summary>
    private const float StepTolerance = 0.06f;

    /// <summary>XZ scale of a cap standing beside a lower post at a slope step.</summary>
    private const float StepCapWidening = 1.08f;

    // Scratch collections, reused so a per-frame snap query allocates nothing.
    private static readonly HashSet<Vector2Int> _postCorners = new HashSet<Vector2Int>();
    private static readonly Dictionary<Vector2Int, float> _postTops = new Dictionary<Vector2Int, float>();
    private static readonly HashSet<Vector2Int> _cappedCorners = new HashSet<Vector2Int>();
    private static readonly List<FenceSegment> _uncap = new List<FenceSegment>();

    /// <summary>Every registered section.</summary>
    public static IReadOnlyList<FenceSegment> Segments => _segments;

    // Static state survives a play session when domain reload is off in the editor.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        _segments.Clear();
        _caps.Clear();
    }

    public static void Register(FenceSegment segment)
    {
        if (segment == null) return;
        if (!_segments.Contains(segment)) _segments.Add(segment);
        RefreshCaps();
    }

    public static void Unregister(FenceSegment segment)
    {
        if (segment == null) return;
        _segments.Remove(segment);
        RemoveCap(segment);
        RefreshCaps();
    }

    /// <summary>Forgets every section and takes down every cap — the garden is being rebuilt.</summary>
    public static void Clear()
    {
        _uncap.Clear();
        _uncap.AddRange(_caps.Keys);
        foreach (FenceSegment s in _uncap) RemoveCap(s);
        _uncap.Clear();
        _segments.Clear();
    }

    /// <summary>The lattice corner a joint sits on. Falls back to a 1/12 m rounding with no grid bound.</summary>
    public static Vector2Int Corner(Vector3 world)
    {
        GardenGrid grid = GardenGrid.Instance;
        if (grid != null && grid.IsReady) return grid.WorldToCorner(world);
        return new Vector2Int(Mathf.RoundToInt(world.x * 12f), Mathf.RoundToInt(world.z * 12f));
    }

    private static Vector3 CornerWorld(Vector2Int corner, Vector3 fallback)
    {
        GardenGrid grid = GardenGrid.Instance;
        if (grid != null && grid.IsReady) return grid.CornerToWorld(corner);
        return new Vector3(fallback.x, 0f, fallback.z);
    }

    /// <summary>True when some registered section has its post on <paramref name="corner"/>.</summary>
    public static bool HasPostAt(Vector2Int corner)
    {
        for (int i = 0; i < _segments.Count; i++)
        {
            FenceSegment s = _segments[i];
            if (s != null && Corner(s.PostEnd) == corner) return true;
        }
        return false;
    }

    /// <summary>Adds the grid owner id of every section with either end on <paramref name="corner"/>.</summary>
    public static void OwnersAt(Vector2Int corner, ICollection<string> owners)
    {
        for (int i = 0; i < _segments.Count; i++)
        {
            FenceSegment s = _segments[i];
            if (s == null) continue;
            if (Corner(s.PostEnd) != corner && Corner(s.OpenEnd) != corner) continue;
            string id = s.UniqueId;
            if (!string.IsNullOrEmpty(id) && !owners.Contains(id)) owners.Add(id);
        }
    }

    /// <summary>
    /// Fills <paramref name="results"/> with every snap position near <paramref name="aim"/>: a candidate
    /// counts when its centre is within <paramref name="maxCentreDistance"/> of the aim point, or within
    /// <paramref name="preferredReach"/> when it attaches to <paramref name="preferred"/> (the section the
    /// player just put down, so a run keeps going without having to aim precisely).
    /// </summary>
    public static void GetSnapCandidates(Vector3 aim, float halfLength, float maxCentreDistance,
        FenceSegment preferred, float preferredReach, List<Candidate> results)
    {
        results.Clear();

        _postCorners.Clear();
        for (int i = 0; i < _segments.Count; i++)
        {
            if (_segments[i] != null) _postCorners.Add(Corner(_segments[i].PostEnd));
        }

        for (int i = 0; i < _segments.Count; i++)
        {
            FenceSegment s = _segments[i];
            if (s == null) continue;

            float reach = s == preferred ? Mathf.Max(maxCentreDistance, preferredReach) : maxCentreDistance;
            float yaw = s.Yaw;

            // The new section's post on this section's open end — only while nothing covers it yet.
            Vector2Int open = Corner(s.OpenEnd);
            if (!_postCorners.Contains(open))
            {
                Vector3 joint = CornerWorld(open, s.OpenEnd);
                for (int turn = -1; turn <= 1; turn++)
                {
                    float y = yaw + turn * 90f;
                    // Post end at the joint, so the section's centre sits half a length back along its axis.
                    Vector3 centre = joint - FenceSegment.AxisFor(y) * halfLength;
                    TryAdd(results, aim, reach, centre, y, s, turn == 0, false, open);
                }
            }

            // The new section's open end on this section's post. Several sections may meet at one post.
            Vector2Int post = Corner(s.PostEnd);
            {
                Vector3 joint = CornerWorld(post, s.PostEnd);
                for (int turn = -1; turn <= 1; turn++)
                {
                    float y = yaw + turn * 90f;
                    Vector3 centre = joint + FenceSegment.AxisFor(y) * halfLength;
                    TryAdd(results, aim, reach, centre, y, s, turn == 0, true, post);
                }
            }
        }
    }

    private static void TryAdd(List<Candidate> results, Vector3 aim, float reach, Vector3 centre, float yaw,
        FenceSegment anchor, bool straight, bool ontoPost, Vector2Int joint)
    {
        float dx = centre.x - aim.x;
        float dz = centre.z - aim.z;
        if (dx * dx + dz * dz > reach * reach) return;

        results.Add(new Candidate
        {
            centre = centre,
            yaw = FenceSegment.QuantizeYaw(yaw),
            anchor = anchor,
            straight = straight,
            ontoPost = ontoPost,
            joint = joint,
        });
    }

    /// <summary>
    /// Brings the end caps in line with the sections: one cap on every open end that no post covers,
    /// none anywhere else. A cap is parented to its section so it hides and shows with it.
    /// </summary>
    public static void RefreshCaps()
    {
        _segments.RemoveAll(s => s == null);

        // The highest post standing on each corner. On a slope each section stands on its own lowest
        // ground, so a run steps down post by post; a post that sits lower than the panel arriving at
        // it leaves that panel's end hanging past the post top, and that end needs a post of its own.
        _postTops.Clear();
        foreach (FenceSegment s in _segments)
        {
            Vector2Int corner = Corner(s.PostEnd);
            float y = s.transform.position.y;
            if (!_postTops.TryGetValue(corner, out float top) || y > top) _postTops[corner] = y;
        }

        _cappedCorners.Clear();
        _uncap.Clear();

        foreach (FenceSegment s in _segments)
        {
            Vector2Int open = Corner(s.OpenEnd);
            bool hasPost = _postTops.TryGetValue(open, out float postY);
            bool covered = hasPost && postY >= s.transform.position.y - StepTolerance;
            bool needsCap = s.endCapPrefab != null && !covered && (hasPost || _cappedCorners.Add(open));

            if (needsCap)
            {
                if (!_caps.TryGetValue(s, out GameObject cap) || cap == null) cap = SpawnCap(s);
                // A step cap stands on the lower section's post: a touch wider, so it wraps that post
                // rather than z-fighting with it where the two overlap.
                if (cap != null) cap.transform.localScale = hasPost ? new Vector3(StepCapWidening, 1f, StepCapWidening) : Vector3.one;
            }
            else if (_caps.ContainsKey(s))
            {
                _uncap.Add(s);
            }
        }

        foreach (FenceSegment s in _uncap) RemoveCap(s);
        _uncap.Clear();

        // Caps whose section was destroyed outright (scene teardown) have nothing left to hang off.
        _uncap.AddRange(_caps.Keys);
        foreach (FenceSegment s in _uncap)
        {
            if (s == null) _caps.Remove(s);
        }
        _uncap.Clear();
    }

    private static GameObject SpawnCap(FenceSegment segment)
    {
        if (Objectpool.Instance == null) return null;

        GameObject cap = Objectpool.Instance.Spawn(segment.endCapPrefab, segment.OpenEnd, segment.transform.rotation);
        if (cap == null) return null;

        cap.transform.SetParent(segment.transform, true);
        cap.transform.localPosition = new Vector3(-segment.halfLength, 0f, 0f);
        cap.transform.localRotation = Quaternion.identity;
        _caps[segment] = cap;
        return cap;
    }

    private static void RemoveCap(FenceSegment segment)
    {
        if (!_caps.TryGetValue(segment, out GameObject cap)) return;
        _caps.Remove(segment);
        if (cap == null) return;

        if (Objectpool.Instance != null)
        {
            cap.transform.SetParent(Objectpool.Instance.transform, true);
            Objectpool.Instance.Despawn(cap);
        }
        else
        {
            Object.Destroy(cap);
        }
    }
}
