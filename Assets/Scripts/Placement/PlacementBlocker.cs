using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Marks a fixed scene structure (the house, the Majlis tents) as ground no placed item may overlap.
/// Its footprint is the XZ bounds of its renderers, grown by <see cref="padding"/>, so items can't be
/// pushed into the walls (QA v1.12.8 #5). <see cref="GardenGrid.Evaluate"/> reports an overlap as
/// <see cref="PlacementValidity.Occupied"/>.
/// </summary>
[DisallowMultipleComponent]
public class PlacementBlocker : MonoBehaviour
{
    [Tooltip("Metres of clearance kept around the structure's footprint.")]
    public float padding = 1.5f;

    [Tooltip("Optional: use these renderers only. Empty = every renderer under this object " +
             "(LOD1+ and inactive ones skipped).")]
    public Renderer[] footprintRenderers;

    [Tooltip("Optional: the structure's own collider. Set it for anything that isn't roughly a box (the " +
             "cross-shaped Public Space), so the open ground in its corners stays free.")]
    public Collider shape;

    private static readonly List<PlacementBlocker> Active = new List<PlacementBlocker>();

    private Rect _footprint;
    private bool _hasFootprint;

    private void OnEnable()
    {
        RecomputeFootprint();
        if (!Active.Contains(this)) Active.Add(this);
    }

    private void OnDisable() => Active.Remove(this);

    /// <summary>Rebuilds the cached footprint; call if the structure is moved at runtime.</summary>
    public void RecomputeFootprint()
    {
        _hasFootprint = false;
        Bounds b = default;

        if (shape != null)
        {
            b = shape.bounds;
            _hasFootprint = true;
            _footprint = Rect.MinMaxRect(b.min.x - padding, b.min.z - padding, b.max.x + padding, b.max.z + padding);
            return;
        }

        IEnumerable<Renderer> source = footprintRenderers != null && footprintRenderers.Length > 0
            ? footprintRenderers
            : GetComponentsInChildren<Renderer>(false);

        foreach (Renderer r in source)
        {
            if (r == null || r is ParticleSystemRenderer) continue;
            // LOD groups: the LOD0 mesh is the true outline; lower LODs only add duplicates.
            string n = r.name;
            if (n.Contains("_LOD") && !n.Contains("_LOD0")) continue;

            if (!_hasFootprint) { b = r.bounds; _hasFootprint = true; }
            else b.Encapsulate(r.bounds);
        }

        if (!_hasFootprint)
        {
            Debug.LogWarning($"[PlacementBlocker] '{name}' has no renderers — it blocks nothing.", this);
            return;
        }

        _footprint = Rect.MinMaxRect(b.min.x - padding, b.min.z - padding, b.max.x + padding, b.max.z + padding);
    }

    /// <summary>True when the world XZ rectangle overlaps any active structure's footprint.</summary>
    public static bool OverlapsAny(Rect worldXZ)
    {
        for (int i = 0; i < Active.Count; i++)
        {
            PlacementBlocker blocker = Active[i];
            if (blocker != null && blocker.Overlaps(worldXZ, blocker.padding)) return true;
        }
        return false;
    }

    /// <summary>
    /// True when the world XZ rectangle reaches into a structure itself, ignoring the clearance kept
    /// around it. Finds items from old saves that a structure was later built on top of.
    /// </summary>
    public static bool IsInsideAny(Rect worldXZ)
    {
        for (int i = 0; i < Active.Count; i++)
        {
            PlacementBlocker blocker = Active[i];
            if (blocker != null && blocker.Overlaps(worldXZ, 0f)) return true;
        }
        return false;
    }

    /// <param name="clearance">Metres kept free around the structure, up to <see cref="padding"/>.</param>
    private bool Overlaps(Rect worldXZ, float clearance)
    {
        if (!_hasFootprint) return false;

        float trim = padding - clearance;
        Rect footprint = Rect.MinMaxRect(_footprint.xMin + trim, _footprint.yMin + trim,
                                         _footprint.xMax - trim, _footprint.yMax - trim);
        if (!footprint.Overlaps(worldXZ)) return false;
        if (shape == null) return true;

        // Probe the real outline from above. Half a metre is finer than any gap in these structures.
        const float probeSpacing = 0.5f;
        float xMin = worldXZ.xMin - clearance, zMin = worldXZ.yMin - clearance;
        float width = worldXZ.width + clearance * 2f, depth = worldXZ.height + clearance * 2f;
        int stepsX = Mathf.Max(1, Mathf.CeilToInt(width / probeSpacing));
        int stepsZ = Mathf.Max(1, Mathf.CeilToInt(depth / probeSpacing));
        Bounds b = shape.bounds;

        for (int x = 0; x <= stepsX; x++)
        {
            for (int z = 0; z <= stepsZ; z++)
            {
                var from = new Vector3(xMin + width * x / stepsX, b.max.y + 1f, zMin + depth * z / stepsZ);
                if (shape.Raycast(new Ray(from, Vector3.down), out _, b.size.y + 2f)) return true;
            }
        }
        return false;
    }

#if UNITY_EDITOR
    private void OnDrawGizmosSelected()
    {
        if (!Application.isPlaying) RecomputeFootprint();
        if (!_hasFootprint) return;
        Gizmos.color = new Color(1f, 0.3f, 0.2f, 0.6f);
        Vector3 c = new Vector3(_footprint.center.x, transform.position.y, _footprint.center.y);
        Gizmos.DrawWireCube(c, new Vector3(_footprint.width, 0.2f, _footprint.height));
    }
#endif
}
