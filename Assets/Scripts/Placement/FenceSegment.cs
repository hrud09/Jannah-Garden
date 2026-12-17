using UnityEngine;

/// <summary>
/// Marks a placeable item as one straight fence section that joins up with others end to end.
///
/// The section runs along its local X axis, centred on its pivot. The <see cref="PostEnd"/> (+X) carries
/// a post; the <see cref="OpenEnd"/> (-X) does not, and is closed either by the next section's post or,
/// when nothing joins it, by an end cap that <see cref="FenceNetwork"/> adds and removes on its own.
/// Two cells thick on a 1/12 m grid, the section's centre line always lies on a grid line, so every
/// joint lands exactly on a lattice corner — straight runs and right-angle corners alike.
/// </summary>
[DisallowMultipleComponent]
public class FenceSegment : MonoBehaviour
{
    [Tooltip("Half the joint-to-joint length of the section, in metres. 0.75 for the 1.5 m Islamic fence.")]
    public float halfLength = 0.75f;

    [Tooltip("Closing post shown at an open end that no other section's post covers. Not sold on its own.")]
    public GameObject endCapPrefab;

    private PlaceableItem _placeable;

    /// <summary>The placed item's save id, used as its grid owner id.</summary>
    public string UniqueId
    {
        get
        {
            if (_placeable == null) _placeable = GetComponent<PlaceableItem>();
            return _placeable != null ? _placeable.uniqueId : null;
        }
    }

    /// <summary>Unit direction from the open end towards the post end, flattened and snapped to an axis.</summary>
    public Vector3 Direction => AxisFor(transform.eulerAngles.y);

    /// <summary>World position of the end that carries a post.</summary>
    public Vector3 PostEnd => transform.position + Direction * halfLength;

    /// <summary>World position of the end without a post.</summary>
    public Vector3 OpenEnd => transform.position - Direction * halfLength;

    /// <summary>Yaw rounded to the quarter-turn it was placed at.</summary>
    public float Yaw => QuantizeYaw(transform.eulerAngles.y);

    /// <summary>Rounds a yaw to the nearest quarter-turn, in [0, 360).</summary>
    public static float QuantizeYaw(float yaw)
    {
        float q = Mathf.Round(yaw / 90f) * 90f;
        q %= 360f;
        if (q < 0f) q += 360f;
        return q;
    }

    /// <summary>The section's local +X in world space for <paramref name="yaw"/>, rounded to an exact axis.</summary>
    public static Vector3 AxisFor(float yaw)
    {
        Vector3 d = Quaternion.Euler(0f, QuantizeYaw(yaw), 0f) * Vector3.right;
        return new Vector3(Mathf.Round(d.x), 0f, Mathf.Round(d.z));
    }
}
