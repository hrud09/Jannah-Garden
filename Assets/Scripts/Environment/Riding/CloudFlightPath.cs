using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Editable 3D flight corridor for the Pegasus between Jannah Garden (starting from
/// <see cref="entryHeight"/> above the garden) and the Cloud Blossom Island.
///
/// Select this GameObject in Unity's Edit Mode to drag waypoints directly in the Scene View,
/// add/remove points, or auto-generate a smooth default arc. <see cref="CloudIslandTravel"/>
/// automatically discovers and follows this path at runtime.
/// </summary>
[DisallowMultipleComponent]
public class CloudFlightPath : MonoBehaviour
{
    [Header("Garden Entry")]
    [Tooltip("Height above the Jannah Garden ground where the Pegasus joins this general flight path (metres).")]
    [Min(2f)]
    public float entryHeight = 14f;

    [Header("Path Shape")]
    [Tooltip("Waypoints along the flight path, stored in this GameObject's local space. " +
             "Waypoint 0 is the garden entry point (at Entry Height); the last waypoint is the cloud arrival point.")]
    public List<Vector3> waypoints = new List<Vector3>();

    [Tooltip("Smooth Catmull-Rom curve samples per waypoint segment.")]
    [Range(4, 32)]
    public int samplesPerSegment = 14;

    [Tooltip("When true, returning from the cloud to Jannah Garden also follows this path in reverse.")]
    public bool useForReturnTrip = true;

    [Header("Scene View Gizmos")]
    public bool alwaysDrawGizmos = true;
    public Color pathColor = new Color(0.35f, 0.85f, 1f, 0.95f);
    public Color waypointColor = new Color(1f, 0.85f, 0.25f, 1f);
    public Color entryColor = new Color(0.35f, 1f, 0.55f, 1f);
    public Color endColor = new Color(1f, 0.55f, 0.85f, 1f);

    public bool HasValidPath => waypoints != null && waypoints.Count >= 2;

    private void Reset()
    {
        PopulateDefaultPath();
    }

    public Vector3 GetWorldWaypoint(int index)
    {
        return transform.TransformPoint(waypoints[index]);
    }

    public void SetWorldWaypoint(int index, Vector3 worldPos)
    {
        waypoints[index] = transform.InverseTransformPoint(worldPos);
    }

    /// <summary>
    /// Samples the full flight path from the Pegasus's current garden position up to <see cref="entryHeight"/>,
    /// then smoothly along the user-edited waypoints to the cloud.
    /// </summary>
    public Vector3[] BuildToCloudSamples(Vector3 startPos)
    {
        if (!HasValidPath) return null;

        var worldPts = new List<Vector3>(waypoints.Count + 2);
        Vector3 takeoffPos = startPos + Vector3.up * 2.5f;
        Vector3 entryPos = GetWorldWaypoint(0);

        // Smoothly climb from wherever the Pegasus took off in the garden up to the entry waypoint.
        Vector3 midClimb = Vector3.Lerp(takeoffPos, entryPos, 0.5f);
        midClimb.y = Mathf.Max(midClimb.y, Mathf.Lerp(takeoffPos.y, entryPos.y, 0.65f));

        worldPts.Add(takeoffPos);
        if (Vector3.Distance(takeoffPos, entryPos) > 10f)
        {
            worldPts.Add(midClimb);
        }

        for (int i = 0; i < waypoints.Count; i++)
        {
            worldPts.Add(GetWorldWaypoint(i));
        }

        return SampleCatmullRom(worldPts, samplesPerSegment);
    }

    /// <summary>
    /// Samples the return flight path from the cloud back along the reversed waypoints to the garden entry
    /// height, then glides smoothly down to <paramref name="gardenReturnPos"/>.
    /// </summary>
    public Vector3[] BuildToGardenSamples(Vector3 startPos, Vector3 gardenReturnPos)
    {
        if (!HasValidPath) return null;

        var worldPts = new List<Vector3>(waypoints.Count + 2);
        Vector3 takeoffPos = startPos + Vector3.up * 2.5f;
        worldPts.Add(takeoffPos);

        for (int i = waypoints.Count - 1; i >= 0; i--)
        {
            Vector3 wp = GetWorldWaypoint(i);
            // Skip the last waypoint if we are already practically standing on it.
            if (i == waypoints.Count - 1 && Vector3.Distance(takeoffPos, wp) < 6f) continue;
            worldPts.Add(wp);
        }

        worldPts.Add(gardenReturnPos);
        return SampleCatmullRom(worldPts, samplesPerSegment);
    }

    /// <summary>
    /// Populates a smooth default path starting at <see cref="entryHeight"/> above the garden centre
    /// and curving gracefully up and over to <c>Cloud Islands/Blossom Isle</c>.
    /// </summary>
    public void PopulateDefaultPath()
    {
        Vector3 gardenGround = ResolveGardenCentre();
        Vector3 entryWorld = new Vector3(gardenGround.x, gardenGround.y + entryHeight, gardenGround.z);

        Vector3 cloudWorld = entryWorld + new Vector3(0f, 35f, 65f);
        float cloudRadius = 22f;
        if (TryResolveBlossomIsle(out Vector3 foundCloud, out float foundRadius))
        {
            cloudWorld = foundCloud;
            cloudRadius = foundRadius;
        }

        Vector3 fromCloud = new Vector3(entryWorld.x - cloudWorld.x, 0f, entryWorld.z - cloudWorld.z);
        Vector3 dirFromCloud = fromCloud.sqrMagnitude > 0.01f ? fromCloud.normalized : Vector3.back;
        Vector3 sideDir = Quaternion.Euler(0f, 35f, 0f) * dirFromCloud;

        float clearance = cloudRadius + 16f;
        Vector3 sideClimb = new Vector3(
            cloudWorld.x + sideDir.x * clearance,
            Mathf.Lerp(entryWorld.y, cloudWorld.y, 0.55f) + 6f,
            cloudWorld.z + sideDir.z * clearance);

        Vector3 overRim = new Vector3(
            cloudWorld.x + sideDir.x * (cloudRadius * 0.75f),
            cloudWorld.y + 11f,
            cloudWorld.z + sideDir.z * (cloudRadius * 0.75f));

        Vector3 midArc = Vector3.Lerp(entryWorld, sideClimb, 0.5f);
        midArc.y = Mathf.Lerp(entryWorld.y, sideClimb.y, 0.55f) + 3f;

        waypoints = new List<Vector3>
        {
            transform.InverseTransformPoint(entryWorld),
            transform.InverseTransformPoint(midArc),
            transform.InverseTransformPoint(sideClimb),
            transform.InverseTransformPoint(overRim),
            transform.InverseTransformPoint(cloudWorld)
        };
    }

    /// <summary>
    /// Snaps waypoint 0's Y position to exactly <see cref="entryHeight"/> above the terrain beneath it.
    /// </summary>
    public void SnapEntryToHeight()
    {
        if (waypoints == null || waypoints.Count == 0) return;
        Vector3 wp = GetWorldWaypoint(0);
        wp.y = SampleGroundY(wp) + entryHeight;
        SetWorldWaypoint(0, wp);
    }

    public static Vector3[] SampleCatmullRom(IList<Vector3> controlPoints, int samplesPerSeg)
    {
        if (controlPoints == null || controlPoints.Count == 0) return null;
        if (controlPoints.Count == 1) return new[] { controlPoints[0] };

        int steps = Mathf.Max(2, samplesPerSeg);
        int segCount = controlPoints.Count - 1;
        var result = new List<Vector3>(segCount * steps + 1);

        for (int i = 0; i < segCount; i++)
        {
            Vector3 p0 = controlPoints[Mathf.Max(0, i - 1)];
            Vector3 p1 = controlPoints[i];
            Vector3 p2 = controlPoints[i + 1];
            Vector3 p3 = controlPoints[Mathf.Min(controlPoints.Count - 1, i + 2)];

            for (int s = 0; s < steps; s++)
            {
                float t = (float)s / steps;
                result.Add(EvalCatmullRom(p0, p1, p2, p3, t));
            }
        }

        result.Add(controlPoints[controlPoints.Count - 1]);
        return result.ToArray();
    }

    private static Vector3 EvalCatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float t2 = t * t;
        float t3 = t2 * t;
        return 0.5f * (
            (2f * p1) +
            (-p0 + p2) * t +
            (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
            (-p0 + 3f * p1 - 3f * p2 + p3) * t3
        );
    }

    private static Vector3 ResolveGardenCentre()
    {
        Terrain terrain = Terrain.activeTerrain;
        if (terrain != null && terrain.terrainData != null)
        {
            Vector3 origin = terrain.transform.position;
            Vector3 size = terrain.terrainData.size;
            Vector3 centre = new Vector3(origin.x + size.x * 0.5f, origin.y, origin.z + size.z * 0.5f);
            centre.y = terrain.SampleHeight(centre) + origin.y;
            return centre;
        }
        return Vector3.zero;
    }

    private static float SampleGroundY(Vector3 worldPos)
    {
        Terrain terrain = Terrain.activeTerrain;
        if (terrain != null)
        {
            return terrain.SampleHeight(worldPos) + terrain.transform.position.y;
        }
        return 0f;
    }

    private static bool TryResolveBlossomIsle(out Vector3 position, out float cloudRadius)
    {
        cloudRadius = 22f;
        GameObject blossomIsle = GameObject.Find("Cloud Islands/Blossom Isle");
        if (blossomIsle == null) blossomIsle = GameObject.Find("Blossom Isle");
        if (blossomIsle == null)
        {
            position = Vector3.zero;
            return false;
        }

        Transform cloudTransform = blossomIsle.transform.Find("Cloud_Blossom Isle");
        Collider col = cloudTransform != null
            ? cloudTransform.GetComponent<Collider>()
            : blossomIsle.GetComponentInChildren<Collider>();

        if (col != null)
        {
            Bounds b = col.bounds;
            cloudRadius = Mathf.Max(b.extents.x, b.extents.z);
            Vector3 rayOrigin = new Vector3(b.center.x, b.max.y + 5f, b.center.z);
            if (col.Raycast(new Ray(rayOrigin, Vector3.down), out RaycastHit hit, b.size.y + 10f))
            {
                position = hit.point;
                return true;
            }
            position = new Vector3(b.center.x, b.max.y, b.center.z);
            return true;
        }

        Renderer rend = cloudTransform != null
            ? cloudTransform.GetComponent<Renderer>()
            : blossomIsle.GetComponentInChildren<Renderer>();
        if (rend != null)
        {
            Bounds b = rend.bounds;
            cloudRadius = Mathf.Max(b.extents.x, b.extents.z);
            position = new Vector3(b.center.x, b.max.y, b.center.z);
            return true;
        }

        position = blossomIsle.transform.position;
        return true;
    }

    private void OnDrawGizmos()
    {
        if (!alwaysDrawGizmos) return;
        DrawPathGizmos(selected: false);
    }

    private void OnDrawGizmosSelected()
    {
        DrawPathGizmos(selected: true);
    }

    private void DrawPathGizmos(bool selected)
    {
        if (!HasValidPath) return;

        var worldPts = new List<Vector3>(waypoints.Count);
        for (int i = 0; i < waypoints.Count; i++)
        {
            worldPts.Add(GetWorldWaypoint(i));
        }

        Vector3[] samples = SampleCatmullRom(worldPts, Mathf.Min(samplesPerSegment, 16));
        if (samples == null || samples.Length < 2) return;

        Gizmos.color = selected ? pathColor : new Color(pathColor.r, pathColor.g, pathColor.b, pathColor.a * 0.55f);
        for (int i = 0; i < samples.Length - 1; i++)
        {
            Gizmos.DrawLine(samples[i], samples[i + 1]);
        }

        // Draw vertical drop line from waypoint 0 down to the garden ground to show Entry Height.
        Vector3 entry = worldPts[0];
        Vector3 entryGround = new Vector3(entry.x, SampleGroundY(entry), entry.z);
        Gizmos.color = new Color(entryColor.r, entryColor.g, entryColor.b, selected ? 0.8f : 0.4f);
        Gizmos.DrawLine(entryGround, entry);
        Gizmos.DrawWireSphere(entryGround, 0.7f);

        // Draw waypoint spheres.
        for (int i = 0; i < worldPts.Count; i++)
        {
            if (i == 0) Gizmos.color = entryColor;
            else if (i == worldPts.Count - 1) Gizmos.color = endColor;
            else Gizmos.color = waypointColor;

            Gizmos.DrawSphere(worldPts[i], selected ? 0.9f : 0.65f);
        }
    }
}
