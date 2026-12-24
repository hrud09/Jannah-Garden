using UnityEngine;

/// <summary>
/// A handful of butterflies fluttering over a meadow. All of them are one dynamic mesh (two wing
/// quads each) rebuilt on the CPU every frame, so the whole flock is a single draw call with no
/// per-butterfly GameObjects, animators or particles.
///
/// Each butterfly wanders between random points within <see cref="Flyer.radius"/> of its home,
/// flies with erratic, bobbing flaps and the odd short glide, and keeps above the ground using a
/// small height grid baked by the scene builder.
///
/// Homes and ground heights are relative to this object, so moving it (or its parent) moves the flock.
/// </summary>
[ExecuteAlways]
[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
public class Butterflies : MonoBehaviour
{
    [System.Serializable]
    public class Flyer
    {
        public Vector3 home;
        public float radius = 4f;
        public float wingspan = 0.4f;
        [Tooltip("Cell of the 2x2 wing atlas.")]
        public int variant;
        public Color tint = Color.white;
        [Tooltip("Ground heights on a gridSize x gridSize grid spanning home +- (radius + GridMargin).")]
        public float[] ground;
    }

    public const float GridMargin = 1.5f;

    public Flyer[] flyers = new Flyer[0];
    public int gridSize = 7;
    public Vector3 toSun = new Vector3(0.6f, 0.65f, -0.45f);
    public float minHeight = 0.6f;
    public float maxHeight = 2.0f;
    public float speed = 1.2f;
    [Tooltip("Makes every butterfly bigger or smaller.")]
    [Range(0.2f, 3f)] public float size = 1f;
    public int seed = 7;

    private struct State
    {
        public Vector3 Pos, Vel, Target, Forward;
        public float Retarget, Phase, FlapRate, Angle, GlideUntil, NextGlide, Bank, Wobble;
    }

    private State[] state;
    private Mesh mesh;
    private Vector3[] verts;
    private Color32[] cols;
    private System.Random rng;
    private MeshRenderer meshRenderer;

    private float Rand(float a, float b) => a + (float)rng.NextDouble() * (b - a);

    private void OnEnable()
    {
        meshRenderer = GetComponent<MeshRenderer>();
        rng = new System.Random(seed);
        int n = flyers.Length;
        state = new State[n];
        verts = new Vector3[n * 8];
        cols = new Color32[n * 8];
        var uvs = new Vector2[n * 8];
        var tris = new int[n * 12];

        var bounds = new Bounds(n > 0 ? flyers[0].home : Vector3.zero, Vector3.zero);
        for (int i = 0; i < n; i++)
        {
            Flyer f = flyers[i];
            Vector3 start = f.home + RandomInDisc(f.radius * 0.6f);
            start.y = Ground(f, start) + Rand(minHeight, maxHeight);
            float heading = Rand(0f, Mathf.PI * 2f);
            state[i] = new State
            {
                Pos = start,
                Target = start,
                Forward = new Vector3(Mathf.Cos(heading), 0f, Mathf.Sin(heading)),
                Phase = Rand(0f, 10f),
                FlapRate = Rand(5.5f, 7.5f),
                Angle = 0.5f,
                NextGlide = Rand(1f, 4f),
                Wobble = Rand(0f, 10f),
            };

            // Wing UVs: u runs from the body (0) to the tip (1), v from the tail (0) to the head (1).
            // Both wings use the same UVs, so the left one is the mirror image of the right.
            float u0 = (f.variant & 1) * 0.5f, v0 = ((f.variant >> 1) & 1) * 0.5f;
            Vector2 hingeRear = new Vector2(u0, v0), hingeFront = new Vector2(u0, v0 + 0.5f);
            Vector2 tipRear = new Vector2(u0 + 0.5f, v0), tipFront = new Vector2(u0 + 0.5f, v0 + 0.5f);
            int b = i * 8;
            for (int w = 0; w < 2; w++)
            {
                int o = b + w * 4;
                uvs[o] = hingeRear;
                uvs[o + 1] = hingeFront;
                uvs[o + 2] = tipRear;
                uvs[o + 3] = tipFront;
                int t = i * 12 + w * 6;
                tris[t] = o; tris[t + 1] = o + 1; tris[t + 2] = o + 2;
                tris[t + 3] = o + 2; tris[t + 4] = o + 1; tris[t + 5] = o + 3;
            }

            float ext = f.radius + GridMargin;
            bounds.Encapsulate(f.home + new Vector3(-ext, -1f, -ext));
            bounds.Encapsulate(f.home + new Vector3(ext, maxHeight + 3f, ext));
        }

        if (mesh == null)
        {
            mesh = new Mesh { name = "Butterflies", hideFlags = HideFlags.DontSave };
            mesh.MarkDynamic();
        }

        mesh.Clear();
        WriteWings(0f);
        mesh.vertices = verts;
        mesh.colors32 = cols;
        mesh.uv = uvs;
        mesh.triangles = tris;
        // The flock never leaves its homes' neighbourhoods.
        mesh.bounds = bounds;
        GetComponent<MeshFilter>().sharedMesh = mesh;
    }

    // Show a new size at once in edit mode, where Update doesn't run.
    private void OnValidate()
    {
        if (Application.isPlaying || mesh == null || state == null || state.Length != flyers.Length) return;
        WriteWings(0f);
        mesh.vertices = verts;
    }

    private void OnDisable()
    {
        if (mesh == null) return;
        if (Application.isPlaying) Destroy(mesh);
        else DestroyImmediate(mesh);
        mesh = null;
    }

    private void Update()
    {
        if (!Application.isPlaying || state == null) return;
        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        float time = Time.time;
        for (int i = 0; i < state.Length; i++) Simulate(flyers[i], ref state[i], dt, time);
        if (!meshRenderer.isVisible) return;
        WriteWings(time);
        mesh.vertices = verts;
        mesh.colors32 = cols;
    }

    private void Simulate(Flyer f, ref State s, float dt, float time)
    {
        Vector3 toTarget = s.Target - s.Pos;
        if (time > s.Retarget || new Vector2(toTarget.x, toTarget.z).sqrMagnitude < 0.3f)
        {
            Vector3 t = f.home + RandomInDisc(f.radius);
            t.y = Ground(f, t) + Rand(minHeight, maxHeight);
            s.Target = t;
            s.Retarget = time + Rand(2.5f, 6f);
            toTarget = s.Target - s.Pos;
        }

        // Erratic flight: aim at the target but weave from side to side.
        Vector3 dir = toTarget.normalized;
        Vector3 side = Vector3.Cross(Vector3.up, dir);
        float weave = Mathf.Sin(time * 2.1f + s.Wobble) + 0.5f * Mathf.Sin(time * 3.7f + s.Wobble * 1.7f);
        Vector3 desired = (dir + side * (weave * 0.55f)) * speed;

        bool gliding = time < s.GlideUntil;
        if (gliding) desired.y -= 0.35f;
        s.Vel = Vector3.Lerp(s.Vel, desired, 1f - Mathf.Exp(-dt * 2.2f));
        s.Pos += s.Vel * dt;

        float g = Ground(f, s.Pos) + 0.35f;
        if (s.Pos.y < g)
        {
            s.Pos.y = g;
            s.Vel.y = Mathf.Max(s.Vel.y, 0.3f);
        }

        if (time > s.NextGlide)
        {
            s.GlideUntil = time + Rand(0.35f, 1.1f);
            s.NextGlide = s.GlideUntil + Rand(1.5f, 4.5f);
        }

        // Wings: a fast stroke from steeply up to just below level, or held in a shallow V to glide.
        float target;
        if (gliding)
        {
            target = 0.3f;
        }
        else
        {
            s.Phase += dt * s.FlapRate * Mathf.PI * 2f;
            target = 0.5f + 0.85f * Mathf.Sin(s.Phase);
        }

        s.Angle = gliding ? Mathf.Lerp(s.Angle, target, 1f - Mathf.Exp(-dt * 10f)) : target;

        Vector3 flat = new Vector3(s.Vel.x, 0f, s.Vel.z);
        if (flat.sqrMagnitude > 0.01f)
        {
            Vector3 newForward = flat.normalized;
            float turn = Vector3.SignedAngle(s.Forward, newForward, Vector3.up) / Mathf.Max(dt, 1e-4f);
            s.Bank = Mathf.Lerp(s.Bank, Mathf.Clamp(-turn * 0.15f, -30f, 30f), 1f - Mathf.Exp(-dt * 4f));
            s.Forward = newForward;
        }
    }

    private void WriteWings(float time)
    {
        Vector3 sun = toSun.normalized;
        for (int i = 0; i < state.Length; i++)
        {
            Flyer f = flyers[i];
            State s = state[i];

            Vector3 fwd = (s.Forward + Vector3.up * Mathf.Clamp(s.Vel.y, -0.6f, 0.6f) * 0.5f + Vector3.up * 0.25f).normalized;
            Vector3 up = Quaternion.AngleAxis(s.Bank, fwd) * Vector3.up;
            Vector3 right = Vector3.Cross(up, fwd).normalized;
            up = Vector3.Cross(fwd, right);

            // Each downstroke lifts the body a little: the bobbing flight of a butterfly.
            Vector3 c = s.Pos + up * (0.045f * Mathf.Sin(s.Phase - 0.6f));
            float half = f.wingspan * size * 0.5f;
            float chord = f.wingspan * size * 0.42f;
            float cos = Mathf.Cos(s.Angle), sin = Mathf.Sin(s.Angle);

            int b = i * 8;
            for (int w = 0; w < 2; w++)
            {
                float side = w == 0 ? 1f : -1f;
                Vector3 span = (right * (cos * side) + up * sin) * half;
                Vector3 hingeRear = c - fwd * (chord * 0.55f);
                Vector3 hingeFront = c + fwd * (chord * 0.45f);
                int o = b + w * 4;
                verts[o] = hingeRear;
                verts[o + 1] = hingeFront;
                verts[o + 2] = hingeRear + span * 0.92f - fwd * (chord * 0.08f);
                verts[o + 3] = hingeFront + span + fwd * (chord * 0.12f);

                // Thin wings: lit from either side, brightest when square to the sun.
                Vector3 n = Vector3.Cross(fwd, span).normalized;
                float shade = Mathf.Lerp(0.84f, 1.04f, Mathf.Abs(Vector3.Dot(n, sun)));
                var col = new Color32(
                    (byte)(Mathf.Clamp01(f.tint.r * shade) * 255f),
                    (byte)(Mathf.Clamp01(f.tint.g * shade) * 255f),
                    (byte)(Mathf.Clamp01(f.tint.b * shade) * 255f),
                    255);
                cols[o] = col;
                cols[o + 1] = col;
                cols[o + 2] = col;
                cols[o + 3] = col;
            }
        }
    }

    private Vector3 RandomInDisc(float radius)
    {
        float a = Rand(0f, Mathf.PI * 2f);
        float r = Mathf.Sqrt(Rand(0f, 1f)) * radius;
        return new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
    }

    private float Ground(Flyer f, Vector3 p)
    {
        if (f.ground == null || f.ground.Length != gridSize * gridSize) return f.home.y;
        float ext = f.radius + GridMargin;
        float gx = Mathf.Clamp01((p.x - f.home.x + ext) / (2f * ext)) * (gridSize - 1);
        float gz = Mathf.Clamp01((p.z - f.home.z + ext) / (2f * ext)) * (gridSize - 1);
        int x0 = Mathf.Min((int)gx, gridSize - 2), z0 = Mathf.Min((int)gz, gridSize - 2);
        float tx = gx - x0, tz = gz - z0;
        float h00 = f.ground[z0 * gridSize + x0], h10 = f.ground[z0 * gridSize + x0 + 1];
        float h01 = f.ground[(z0 + 1) * gridSize + x0], h11 = f.ground[(z0 + 1) * gridSize + x0 + 1];
        return Mathf.Lerp(Mathf.Lerp(h00, h10, tx), Mathf.Lerp(h01, h11, tx), tz);
    }
}
