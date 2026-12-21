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
            if (blocker != null && blocker._hasFootprint && blocker._footprint.Overlaps(worldXZ)) return true;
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
