using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Swims every fish under this transform around the lake.
///
/// The fish models (Assets/3D Assets/Unity_Export_Fish) swim on the spot; this moves them. Each fish
/// picks a point somewhere in the lake it can reach in a straight line, swims to it at its own cruising
/// speed, turning no faster than <see cref="turnRate"/>, then picks another. "Somewhere in the lake" means
/// inside the lake surface's footprint and over terrain deep enough to hold the fish between
/// <see cref="depthRange"/> under the surface and <see cref="floorClearance"/> above the bed, so they
/// never beach themselves on the shore or scrape the bottom. A look-ahead probe makes a fish give up on
/// its point and turn away early if the water ahead gets too shallow.
///
/// One Update drives the whole school (no per-fish MonoBehaviours). Fish start their swim clip at a
/// random time and speed their tail up or down with their swimming speed so no two are in step.
/// </summary>
[DisallowMultipleComponent]
public class PondFishSchool : MonoBehaviour
{
    private const string LakeShaderName = "Jannah/Environment/Lake Water";

    [Tooltip("The lake surface renderer. Found automatically (by its shader) if left empty.")]
    public Renderer lakeSurface;

    [Header("Where they swim")]
    [Tooltip("How far under the surface (m) fish like to swim: each fish picks its own depth in this range.")]
    public Vector2 depthRange = new Vector2(0.3f, 0.9f);
    [Tooltip("Never closer than this to the lake bed (m).")]
    public float floorClearance = 0.3f;
    [Tooltip("Keep this far (m) inside the lake surface's edge.")]
    public float edgeMargin = 1f;
    [Tooltip("Farthest (m) a fish travels to its next point.")]
    public float wanderRadius = 14f;

    [Header("How they swim")]
    [Tooltip("Cruising speed range (m/s): each fish gets its own.")]
    public Vector2 speedRange = new Vector2(0.4f, 0.9f);
    [Tooltip("Turn rate (deg/s).")]
    public float turnRate = 80f;
    [Tooltip("Steepest climb or dive (deg).")]
    public float maxPitch = 18f;
    [Tooltip("How far ahead (m) a fish checks the water is deep enough.")]
    public float lookAhead = 1.5f;
    [Tooltip("Swimming speed at which the swim clip plays at its authored rate (m/s).")]
    public float clipReferenceSpeed = 0.6f;

    [Header("Cost")]
    [Tooltip("Fish farther than this (m) from the main camera are not drawn: the water hides them. Each fish is its own draw call.")]
    public float viewDistance = 30f;

    private struct Fish
    {
        public Transform t;
        public Animator animator;
        public Renderer renderer;
        public bool hidden;
        public Vector3 target;
        public float cruise;
        public float depth;
        public float speed;
        public float noiseSeed;
    }

    private readonly List<Fish> _fish = new List<Fish>();
    private Terrain _terrain;
    private float _surfaceY;
    private Rect _area;
    private bool _ready;

    private void Start()
    {
        _ready = Resolve();
        if (!_ready)
        {
            Debug.LogWarning("[Pond Fish] No lake surface found; fish will not swim.", this);
            return;
        }

        // Each direct child is one fish: its root is moved, its Animator (on the model inside) plays.
        foreach (Transform child in transform)
        {
            Animator a = child.GetComponentInChildren<Animator>(true);
            var f = new Fish
            {
                t = child,
                animator = a,
                renderer = child.GetComponentInChildren<Renderer>(true),
                cruise = Random.Range(speedRange.x, speedRange.y),
                depth = Random.Range(depthRange.x, depthRange.y),
                noiseSeed = Random.value * 100f,
            };
            f.speed = f.cruise;

            // Placed out of the water (or the lake moved)? Drop it somewhere valid.
            Vector3 p = f.t.position;
            if (!IsSwimmable(p, f.depth) && TryRandomPoint(new Vector3(_area.center.x, 0f, _area.center.y),
                    Mathf.Max(_area.width, _area.height), f.depth, out Vector3 start))
                p = start;
            p.y = SwimHeight(p, f.depth);
            f.t.position = p;

            f.target = PickTarget(f);
            if (a != null && a.isActiveAndEnabled && a.runtimeAnimatorController != null) a.Play(0, 0, Random.value);
            _fish.Add(f);
        }
    }

    private void Update()
    {
        if (!_ready) return;
        float dt = Time.deltaTime;
        if (dt <= 0f) return;
        float time = Time.time;
        Camera cam = Camera.main;

        for (int i = 0; i < _fish.Count; i++)
        {
            Fish f = _fish[i];
            if (f.t == null) continue;

            Vector3 pos = f.t.position;
            Vector3 fwd = f.t.forward;

            // Arrived, or the water ahead is too shallow: choose somewhere else.
            Vector3 flatToTarget = f.target - pos;
            flatToTarget.y = 0f;
            Vector3 flatFwd = new Vector3(fwd.x, 0f, fwd.z);
            bool blocked = flatFwd.sqrMagnitude > 1e-4f &&
                           !IsSwimmable(pos + flatFwd.normalized * lookAhead, f.depth);
            if (flatToTarget.sqrMagnitude < 1f || blocked) f.target = PickTarget(f);

            // Speed wanders gently around this fish's cruise, and drops while turning hard.
            Vector3 toTarget = f.target - pos;
            float angle = Vector3.Angle(flatFwd, new Vector3(toTarget.x, 0f, toTarget.z));
            float wobble = 0.75f + 0.5f * Mathf.PerlinNoise(f.noiseSeed, time * 0.2f);
            float turnSlow = Mathf.Lerp(1f, 0.55f, Mathf.Clamp01(angle / 120f));
            f.speed = Mathf.MoveTowards(f.speed, f.cruise * wobble * turnSlow, dt * 0.5f);

            // Head for the target: yaw at the turn rate, pitch only as much as the depth change needs.
            Vector3 desired = toTarget.sqrMagnitude > 1e-4f ? toTarget.normalized : fwd;
            float flatLen = new Vector2(desired.x, desired.z).magnitude;
            float pitch = Mathf.Clamp(Mathf.Atan2(desired.y, Mathf.Max(flatLen, 1e-3f)) * Mathf.Rad2Deg, -maxPitch, maxPitch);
            Quaternion goal = Quaternion.LookRotation(new Vector3(desired.x, 0f, desired.z).sqrMagnitude > 1e-6f
                ? new Vector3(desired.x, 0f, desired.z) : flatFwd, Vector3.up) * Quaternion.Euler(-pitch, 0f, 0f);
            float rate = blocked ? turnRate * 1.6f : turnRate;
            Quaternion rot = Quaternion.RotateTowards(f.t.rotation, goal, rate * dt);

            Vector3 next = pos + rot * Vector3.forward * (f.speed * dt);
            // Never above the depth band's top or into the bed, whatever the heading says.
            next.y = Mathf.Clamp(next.y, GroundHeight(next) + floorClearance, _surfaceY - depthRange.x * 0.5f);
            if (!_area.Contains(new Vector2(next.x, next.z))) next = new Vector3(pos.x, next.y, pos.z);

            f.t.SetPositionAndRotation(next, rot);
            if (f.animator != null)
                f.animator.speed = Mathf.Clamp(f.speed / Mathf.Max(clipReferenceSpeed, 0.05f), 0.6f, 1.6f);

            if (cam != null && f.renderer != null)
            {
                // A little farther to hide than to show, so a fish on the line does not flicker.
                float limit = viewDistance + (f.hidden ? 0f : 2f);
                bool hide = (cam.transform.position - next).sqrMagnitude > limit * limit;
                if (hide != f.hidden) f.renderer.forceRenderingOff = f.hidden = hide;
            }

            _fish[i] = f;
        }
    }

    // ---------------------------------------------------------------------------------------------

    private Vector3 PickTarget(Fish f)
    {
        Vector3 from = f.t.position;
        for (int attempt = 0; attempt < 24; attempt++)
        {
            if (!TryRandomPoint(from, wanderRadius, f.depth, out Vector3 p)) continue;
            if ((p - from).sqrMagnitude < 9f) continue;
            if (PathIsClear(from, p, f.depth)) return p;
        }
        // Nothing reachable: turn around on the spot by aiming back where we came from.
        Vector3 back = from - f.t.forward * 3f;
        back.y = SwimHeight(back, f.depth);
        return back;
    }

    private bool TryRandomPoint(Vector3 around, float radius, float depth, out Vector3 point)
    {
        for (int i = 0; i < 8; i++)
        {
            Vector2 r = Random.insideUnitCircle * radius;
            var p = new Vector3(around.x + r.x, 0f, around.z + r.y);
            if (!IsSwimmable(p, depth)) continue;
            p.y = SwimHeight(p, depth);
            point = p;
            return true;
        }
        point = default;
        return false;
    }

    private bool PathIsClear(Vector3 a, Vector3 b, float depth)
    {
        float len = Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));
        int steps = Mathf.CeilToInt(len);
        for (int s = 1; s <= steps; s++)
            if (!IsSwimmable(Vector3.Lerp(a, b, s / (float)steps), depth)) return false;
        return true;
    }

    /// <summary>Inside the lake and deep enough here for a fish at <paramref name="depth"/>.</summary>
    private bool IsSwimmable(Vector3 p, float depth)
    {
        if (!_area.Contains(new Vector2(p.x, p.z))) return false;
        // Room for the fish at its shallowest allowed depth plus the floor clearance.
        return GroundHeight(p) + floorClearance < _surfaceY - Mathf.Min(depth, depthRange.x);
    }

    private float SwimHeight(Vector3 p, float depth)
    {
        float floor = GroundHeight(p) + floorClearance;
        return Mathf.Clamp(_surfaceY - depth, floor, _surfaceY - depthRange.x * 0.5f);
    }

    private float GroundHeight(Vector3 p)
    {
        if (_terrain == null) _terrain = Terrain.activeTerrain;
        return _terrain != null ? _terrain.SampleHeight(p) + _terrain.transform.position.y : float.NegativeInfinity;
    }

    private bool Resolve()
    {
        if (lakeSurface == null)
        {
            foreach (Renderer r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                Material m = r.sharedMaterial;
                if (m != null && m.shader != null && m.shader.name == LakeShaderName)
                {
                    lakeSurface = r;
                    break;
                }
            }
        }
        if (lakeSurface == null) return false;

        Bounds b = lakeSurface.bounds;
        _surfaceY = b.center.y;
        _area = Rect.MinMaxRect(b.min.x + edgeMargin, b.min.z + edgeMargin, b.max.x - edgeMargin, b.max.z - edgeMargin);
        _terrain = Terrain.activeTerrain;
        return true;
    }

    private void OnDrawGizmosSelected()
    {
        if (lakeSurface == null) return;
        Bounds b = lakeSurface.bounds;
        Gizmos.color = new Color(0.2f, 0.8f, 1f, 0.6f);
        Gizmos.DrawWireCube(new Vector3(b.center.x, b.center.y - (depthRange.x + depthRange.y) * 0.5f, b.center.z),
            new Vector3(b.size.x - edgeMargin * 2f, depthRange.y - depthRange.x, b.size.z - edgeMargin * 2f));
    }
}
