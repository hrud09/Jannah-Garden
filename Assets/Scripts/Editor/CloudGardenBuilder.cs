using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

/// <summary>
/// Builds the "Cloud Garden" scene: a garden above the clouds. Islands made of cloud carry
/// blossom trees, shrubs, lilies and lavender. Hanging rope-and-plank bridges join them,
/// waterfalls pour off their edges into a sea of cloud, and petals drift through golden light.
///
/// THE CLOUD ASSET. Every cloud the player can see up close is a solid mesh, not billboards:
///  * An island is ~100 overlapping, noise-displaced ellipsoid "puffs" merged into one mesh.
///  * Triangles buried inside a neighbouring puff are deleted, roughly halving the count, and
///    the cloud sea also drops the undersides nobody can see from above.
///  * Crevice occlusion is baked into vertex colour by probing outward from each vertex, so the
///    seams between puffs shade like billows with no SSAO or lightmap.
///  * The mesh is drawn opaque with Jannah/Environment/Cloud Solid: one draw call per island and
///    no transparent overdraw. Pastel wrap lighting, a rim glow and silhouette haze make the hard
///    mesh read as soft cloud.
/// Soft billboard puffs (the existing Volumetric Cloud Bank) are used only for a few wisps and
/// splash mists, where a little transparency buys a lot of softness.
///
/// Tools > Environment > Cloud Garden > Rebuild Scene wipes the scene and regenerates it and its
/// assets in Assets/Art/Cloud Garden. Tune this builder rather than hand-editing the scene.
/// </summary>
public static partial class CloudGardenBuilder
{
    private const string ScenePath = "Assets/Scenes/Cloud Garden.unity";
    private const string Dir = "Assets/Art/Cloud Garden";
    private const string NoisePath = "Assets/Textures/Environment/CloudBankNoise.png";
    private const string CloudBankMaterialPath = "Assets/Materials/Environment/CloudBank.mat";
    private const string IFN = "Assets/3D Assets/Idyllic Fantasy Nature/Prefabs/";
    private const string SNBTrees = "Assets/Packs and Plugins/StylizedNatureBundle/Prefabs/Trees/LODs/";
    private const string SNBMaterials = "Assets/Packs and Plugins/StylizedNatureBundle/Materials/";

    private static readonly Vector3 CameraPosition = new Vector3(6f, 15f, -34f);
    private static readonly Vector3 CameraTarget = new Vector3(10f, -1f, 48f);

    // Direction toward the key light: over the camera's right shoulder, so the cloud faces turned
    // to the viewer are sunlit cream like the reference painting, with lavender shade on the left.
    private static readonly Vector3 ToSun = new Vector3(0.6f, 0.65f, -0.45f).normalized;

    // Where the painted sun glow and the light shafts sit: upper right of the hero view.
    private static readonly Vector3 GlowDirection = new Vector3(0.45f, 0.33f, 0.83f).normalized;

    // Just under the islands (lowest hero island tip is ~-16.5), so they read as floating close
    // above the cloud sea rather than high over a distant floor. Was -62.
    private const float SeaTop = -24f;

    // Islands and islets (centre, horizontal radius, bottom y): the sea's cumulus heads keep clear.
    private static readonly List<KeyValuePair<Vector3, Vector2>> SkyObstacles = new List<KeyValuePair<Vector3, Vector2>>();
    private const float SeaRadius = 820f;
    private static readonly Vector3 SeaCentre = new Vector3(10f, 0f, 40f);

    private static Texture2D noise;
    private static Material cloudMat, seaMat, farMat, wispMat, fringeMat;
    private static Material barkPale, leafPink, leafPeach, leafGold, leafGreen, leafSage;
    private static int totalCloudTris;

    // Centres of the flower drifts on each island top: where the butterflies make their homes.
    private static readonly List<KeyValuePair<Island, Vector3>> FlowerSpots = new List<KeyValuePair<Island, Vector3>>();

    // ==========================================================================================
    // Cloud puffs
    // ==========================================================================================

    private class Puff
    {
        public Vector3 C;
        public Vector3 S = Vector3.one;
        public float R;
        public int Sub;
        public float Anim;
        public Vector3 NoiseOffset;
        public bool Underside;
        /// <summary>Multiplier on the mesh's noise amplitude (smaller = smoother puff).</summary>
        public float Amp = 1f;
        /// <summary>Optional radius multiplier by direction (e.g. to follow an island's outline).</summary>
        public System.Func<Vector3, float> Shape;
        /// <summary>The puff is sliced off flat above this height (same space as C).</summary>
        public float CapY = float.PositiveInfinity;
        /// <summary>Drop downward-facing triangles (hidden inside the island).</summary>
        public bool CullBelow;

        public float ShapeAt(Vector3 dir)
        {
            if (Shape == null || (dir.x == 0f && dir.z == 0f)) return 1f;
            return Shape(dir);
        }

        public float Extent => R * Mathf.Max(S.x, Mathf.Max(S.y, S.z)) * 1.12f * (Shape != null ? 1.3f : 1f);

        public bool Inside(Vector3 p, float k)
        {
            if (p.y > CapY) return false;
            Vector3 d = p - C;
            float x = d.x / S.x, y = d.y / S.y, z = d.z / S.z;
            float rr = R * k * ShapeAt(d);
            return x * x + y * y + z * z < rr * rr;
        }
    }

    private struct CloudMeshSettings
    {
        public float NoiseAmp;
        public float AOScale;
        public float HeightAO;
        public float YMin, YMax;
        public bool CullUnderside;
        /// <summary>Smooth-union radius (m) blending neighbouring puffs; 0 keeps hard seams.</summary>
        public float Blend;
    }

    private static readonly Dictionary<int, KeyValuePair<Vector3[], int[]>> IcoCache = new Dictionary<int, KeyValuePair<Vector3[], int[]>>();

    private static KeyValuePair<Vector3[], int[]> Icosphere(int sub)
    {
        if (IcoCache.TryGetValue(sub, out var cached)) return cached;

        float t = (1f + Mathf.Sqrt(5f)) * 0.5f;
        var v = new List<Vector3>
        {
            new Vector3(-1, t, 0), new Vector3(1, t, 0), new Vector3(-1, -t, 0), new Vector3(1, -t, 0),
            new Vector3(0, -1, t), new Vector3(0, 1, t), new Vector3(0, -1, -t), new Vector3(0, 1, -t),
            new Vector3(t, 0, -1), new Vector3(t, 0, 1), new Vector3(-t, 0, -1), new Vector3(-t, 0, 1),
        };
        for (int i = 0; i < v.Count; i++) v[i] = v[i].normalized;
        var f = new List<int>
        {
            0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8,
            3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1,
        };

        for (int s = 0; s < sub; s++)
        {
            var mid = new Dictionary<long, int>();
            System.Func<int, int, int> M = (a, b) =>
            {
                long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                if (mid.TryGetValue(key, out int idx)) return idx;
                v.Add(((v[a] + v[b]) * 0.5f).normalized);
                mid[key] = v.Count - 1;
                return v.Count - 1;
            };
            var nf = new List<int>(f.Count * 4);
            for (int i = 0; i < f.Count; i += 3)
            {
                int a = f[i], b = f[i + 1], c = f[i + 2];
                int ab = M(a, b), bc = M(b, c), ca = M(c, a);
                nf.AddRange(new[] { a, ab, ca, b, bc, ab, c, ca, bc, ab, bc, ca });
            }

            f = nf;
        }

        // Make sure the winding faces outward.
        Vector3 n = Vector3.Cross(v[f[1]] - v[f[0]], v[f[2]] - v[f[0]]);
        if (Vector3.Dot(n, v[f[0]] + v[f[1]] + v[f[2]]) < 0f)
        {
            for (int i = 0; i < f.Count; i += 3) (f[i + 1], f[i + 2]) = (f[i + 2], f[i + 1]);
        }

        var result = new KeyValuePair<Vector3[], int[]>(v.ToArray(), f.ToArray());
        IcoCache[sub] = result;
        return result;
    }

    /// <summary>Radius multiplier of a puff along unit direction u: a few soft cauliflower lobes.</summary>
    private static float Displace(Puff p, Vector3 u, float amp)
    {
        Vector3 q = u * 2.3f + p.NoiseOffset;
        float n = (Mathf.PerlinNoise(q.x, q.y) + Mathf.PerlinNoise(q.y + 31.7f, q.z) + Mathf.PerlinNoise(q.z + 7.3f, q.x + 17.1f)) / 3f;
        Vector3 q2 = u * 3.7f + p.NoiseOffset * 1.3f;
        float n2 = (Mathf.PerlinNoise(q2.x, q2.y) + Mathf.PerlinNoise(q2.y, q2.z + 5f)) * 0.5f;
        return 1f + amp * ((n - 0.5f) * 2.4f + (n2 - 0.5f) * 0.9f);
    }

    /// <summary>
    /// Approximate signed distance (m) from x to puff p's displaced surface: 0 on the surface
    /// (exactly, for the puff's own vertices), negative inside.
    /// </summary>
    private static float PuffField(Puff p, Vector3 x, float amp)
    {
        Vector3 q = x - p.C;
        q = new Vector3(q.x / p.S.x, q.y / p.S.y, q.z / p.S.z);
        float r = q.magnitude;
        float minS = Mathf.Min(p.S.x, Mathf.Min(p.S.y, p.S.z));
        float f;
        if (r < 1e-4f)
        {
            f = -p.R * minS;
        }
        else
        {
            Vector3 u = q / r;
            f = (r - p.R * p.ShapeAt(u) * Displace(p, u, amp * p.Amp)) * minS;
        }

        if (!float.IsInfinity(p.CapY)) f = Mathf.Max(f, x.y - p.CapY);
        return f;
    }

    /// <summary>
    /// Smooth union of the puffs: where two puffs meet, the crease fills in with a soft valley
    /// (fillet of radius ~k) instead of a sharp seam, so the cloud reads as billows growing out
    /// of one mass rather than a pile of separate balls.
    ///
    /// Only the two nearest surfaces are blended (polynomial smooth-min). Blending all of them
    /// (exponential smooth-min) inflates the island wherever many puffs overlap and melts every
    /// billow into one smooth marshmallow.
    /// </summary>
    private static float CloudField(List<Puff> puffs, Vector3 x, float amp, float k)
    {
        float a = float.MaxValue, b = float.MaxValue;
        for (int i = 0; i < puffs.Count; i++)
        {
            float f = PuffField(puffs[i], x, amp);
            if (f < a) { b = a; a = f; }
            else if (f < b) b = f;
        }

        if (b == float.MaxValue) return a;
        float h = Mathf.Max(k - (b - a), 0f) / k;
        return a - h * h * k * 0.25f;
    }

    private static Vector3 CloudGradient(List<Puff> puffs, Vector3 x, float amp, float k)
    {
        const float h = 0.04f;
        float f0 = CloudField(puffs, x, amp, k);
        var g = new Vector3(
            CloudField(puffs, x + new Vector3(h, 0f, 0f), amp, k) - f0,
            CloudField(puffs, x + new Vector3(0f, h, 0f), amp, k) - f0,
            CloudField(puffs, x + new Vector3(0f, 0f, h), amp, k) - f0) / h;
        return g;
    }

    /// <summary>
    /// Moves a vertex of the hard puff union onto the smooth-union surface (Newton steps along the
    /// field gradient) and returns the smooth surface's normal there.
    /// </summary>
    private static Vector3 ProjectToBlend(List<Puff> puffs, Vector3 x, Vector3 fallbackNormal, float amp, float k, out Vector3 normal)
    {
        for (int it = 0; it < 4; it++)
        {
            float f = CloudField(puffs, x, amp, k);
            if (Mathf.Abs(f) < 0.005f) break;
            Vector3 g = CloudGradient(puffs, x, amp, k);
            float gg = g.sqrMagnitude;
            if (gg < 1e-6f) break;
            Vector3 step = g * (f / gg);
            if (step.magnitude > k * 1.5f) step = step.normalized * (k * 1.5f);
            x -= step;
        }

        Vector3 n = CloudGradient(puffs, x, amp, k);
        normal = n.sqrMagnitude > 1e-6f ? n.normalized : fallbackNormal;
        return x;
    }

    /// <summary>
    /// Merges <paramref name="emit"/> into one mesh (positions relative to <paramref name="origin"/>),
    /// dropping triangles buried in any puff of <paramref name="all"/> and baking crevice occlusion.
    /// </summary>
    private static UnityEngine.Mesh BuildCloudMesh(string name, List<Puff> emit, List<Puff> all, Vector3 origin, CloudMeshSettings s)
    {
        var verts = new List<Vector3>();
        var norms = new List<Vector3>();
        var cols = new List<Color32>();
        var tris = new List<int>();
        float[] aoDist = { 0.35f, 0.9f, 1.8f, 3.0f };
        float[] aoWeight = { 0.34f, 0.3f, 0.2f, 0.16f };
        float aoReach = aoDist[3] * s.AOScale;
        var neighbours = new List<Puff>();
        var rng = new System.Random(name.GetHashCode());

        foreach (Puff p in emit)
        {
            neighbours.Clear();
            foreach (Puff q in all)
            {
                if (q == p) continue;
                if ((q.C - p.C).magnitude < p.Extent + q.Extent + aoReach) neighbours.Add(q);
            }

            var ico = Icosphere(p.Sub);
            Vector3[] unit = ico.Key;
            int[] faces = ico.Value;
            int n = unit.Length;
            var pos = new Vector3[n];
            var nrm = new Vector3[n];
            var buried = new bool[n];
            for (int i = 0; i < n; i++)
            {
                Vector3 local = Vector3.Scale(unit[i] * (p.R * p.ShapeAt(unit[i]) * Displace(p, unit[i], s.NoiseAmp * p.Amp)), p.S);
                pos[i] = p.C + local;
                if (pos[i].y > p.CapY) pos[i].y = p.CapY;
                // Conservative: only call a vertex buried if it is inside the neighbour even
                // where that neighbour's surface is dented inward by its own noise (the noise
                // stays within about +-0.65 x amplitude).
                foreach (Puff q in neighbours)
                {
                    if (q.Inside(pos[i], (1f - s.NoiseAmp * 0.75f) * 0.985f)) { buried[i] = true; break; }
                }
            }

            for (int i = 0; i < faces.Length; i += 3)
            {
                Vector3 fn = Vector3.Cross(pos[faces[i + 1]] - pos[faces[i]], pos[faces[i + 2]] - pos[faces[i]]);
                nrm[faces[i]] += fn;
                nrm[faces[i + 1]] += fn;
                nrm[faces[i + 2]] += fn;
            }

            for (int i = 0; i < n; i++) nrm[i] = nrm[i].normalized;

            var remap = new int[n];
            for (int i = 0; i < n; i++) remap[i] = -1;
            byte puffRandom = (byte)rng.Next(256);
            byte anim = (byte)(Mathf.Clamp01(p.Anim) * 255f);
            List<Puff> field = null;
            if (s.Blend > 0f)
            {
                field = new List<Puff>(neighbours) { p };
            }

            for (int i = 0; i < faces.Length; i += 3)
            {
                int a = faces[i], b = faces[i + 1], c = faces[i + 2];
                if (buried[a] && buried[b] && buried[c]) continue;
                if ((s.CullUnderside || p.CullBelow) && nrm[a].y < -0.3f && nrm[b].y < -0.3f && nrm[c].y < -0.3f) continue;

                foreach (int k in new[] { a, b, c })
                {
                    if (remap[k] >= 0) continue;
                    remap[k] = verts.Count;
                    Vector3 vp = pos[k], vn = nrm[k];
                    if (field != null)
                    {
                        vp = ProjectToBlend(field, vp, vn, s.NoiseAmp, s.Blend, out vn);
                    }

                    verts.Add(vp - origin);
                    norms.Add(vn);

                    // Crevice occlusion: how much of the space just outside this vertex is
                    // filled by cloud. With blending, probe the smooth field (soft valleys get a
                    // soft, wide shade instead of a dark line outlining each puff).
                    float occ = 0f;
                    for (int d = 0; d < aoDist.Length; d++)
                    {
                        Vector3 probe = vp + vn * (aoDist[d] * s.AOScale);
                        if (field != null)
                        {
                            if (CloudField(field, probe, s.NoiseAmp, s.Blend) < 0f) occ += aoWeight[d];
                            continue;
                        }

                        foreach (Puff q in neighbours)
                        {
                            if (q.Inside(probe, 1f)) { occ += aoWeight[d]; break; }
                        }
                    }

                    float h = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(s.YMin, s.YMax, vp.y));
                    float ao = (1f - occ * 0.85f) * Mathf.Lerp(s.HeightAO, 1f, h);
                    cols.Add(new Color32((byte)(Mathf.Clamp01(ao) * 255f), puffRandom, anim, 255));
                }

                tris.Add(remap[a]);
                tris.Add(remap[b]);
                tris.Add(remap[c]);
            }
        }

        var mesh = new UnityEngine.Mesh
        {
            name = name,
            indexFormat = verts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16,
        };
        mesh.SetVertices(verts);
        mesh.SetNormals(norms);
        mesh.SetColors(cols);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        // Breathing moves vertices up to ~0.2m along their normals.
        Bounds bounds = mesh.bounds;
        bounds.Expand(1f);
        mesh.bounds = bounds;
        MeshUtility.Optimize(mesh);
        totalCloudTris += tris.Count / 3;
        return mesh;
    }

    // ==========================================================================================
    // Islands
    // ==========================================================================================

    private class Island
    {
        public string Name;
        public Vector3 Centre;
        public float R;
        public float Depth;
        public int Seed;
        public int Detail;
        /// <summary>A level meadow on top (sitting areas, easy walking) instead of lumpy cushions.</summary>
        public bool FlatTop;
        public readonly List<Puff> Puffs = new List<Puff>();
        /// <summary>The built cloud mesh's collider; when set, Surface() reads the real mesh.</summary>
        public MeshCollider Collider;
        private readonly float p0, p1, p2;

        public Island(string name, Vector3 centre, float r, float depth, int seed, int detail)
        {
            Name = name;
            Centre = centre;
            R = r;
            Depth = depth;
            Seed = seed;
            Detail = detail;
            var rng = new System.Random(seed);
            p0 = (float)rng.NextDouble() * 6.283f;
            p1 = (float)rng.NextDouble() * 6.283f;
            p2 = (float)rng.NextDouble() * 6.283f;
        }

        public float Rim(float th)
        {
            return R * (1f + 0.10f * Mathf.Sin(2f * th + p0) + 0.07f * Mathf.Sin(3f * th + p1) + 0.04f * Mathf.Sin(5f * th + p2));
        }

        /// <summary>World height of the cloud top above (x, z) in world space, or MinValue.</summary>
        public float Surface(float x, float z)
        {
            if (Collider != null)
            {
                var ray = new Ray(new Vector3(x, Centre.y + R * 2f, z), Vector3.down);
                return Collider.Raycast(ray, out RaycastHit hit, R * 6f) ? hit.point.y : float.MinValue;
            }

            float best = float.MinValue;
            Vector3 c = Centre;
            foreach (Puff p in Puffs)
            {
                if (p.Underside) continue;
                float disp = 1f;
                float top = float.MinValue;
                float shape = p.ShapeAt(new Vector3(x - c.x - p.C.x, 0f, z - c.z - p.C.z));
                for (int it = 0; it < 3; it++)
                {
                    float rr = p.R * disp * shape;
                    float dx = (x - c.x - p.C.x) / p.S.x, dz = (z - c.z - p.C.z) / p.S.z;
                    float q = rr * rr - dx * dx - dz * dz;
                    if (q <= 0f) { top = float.MinValue; break; }
                    float ly = Mathf.Sqrt(q);
                    top = c.y + p.C.y + ly * p.S.y;
                    disp = Displace(p, new Vector3(dx, ly, dz).normalized, IslandNoiseAmp * p.Amp);
                }

                if (top > float.MinValue) top = Mathf.Min(top, c.y + p.CapY);
                best = Mathf.Max(best, top);
            }

            return best;
        }

        public Vector3 SurfaceNormal(float x, float z)
        {
            const float e = 0.4f;
            float hx = Surface(x + e, z) - Surface(x - e, z);
            float hz = Surface(x, z + e) - Surface(x, z - e);
            return new Vector3(-hx, 2f * e, -hz).normalized;
        }

        /// <summary>
        /// Outermost point of the cloud along bearing th at local height y (world position),
        /// i.e. where a vine or waterfall leaves the cloud's side.
        /// </summary>
        public Vector3 Edge(float th, float localY)
        {
            var dir = new Vector3(Mathf.Cos(th), 0f, Mathf.Sin(th));
            float last = 0f;
            for (float d = 0f; d < R * 2f; d += 0.2f)
            {
                Vector3 p = dir * d + Vector3.up * localY;
                foreach (Puff q in Puffs)
                {
                    if (q.Inside(p, 1f)) { last = d; break; }
                }
            }

            return Centre + dir * last + Vector3.up * localY;
        }
    }

    private const float IslandNoiseAmp = 0.14f;

    /// <summary>Local height of a flat-topped island's meadow.</summary>
    private const float FlatTopHeight = 0.45f;

    /// <summary>
    /// Icosphere level for a puff of radius r: from its real size, capped by the island's detail
    /// tier, so a small island isn't built from needlessly dense spheres.
    /// </summary>
    private static int SubFor(float r, int maxSub)
    {
        int s = r < 1.3f ? 1 : r < 3.4f ? 2 : 3;
        return Mathf.Clamp(s, 1, maxSub);
    }

    private static void SculptIsland(Island isl)
    {
        var rng = new System.Random(isl.Seed * 7 + 1);
        System.Func<float, float, float> U = (a, b) => a + (float)rng.NextDouble() * (b - a);
        float R = isl.R;
        int maxSub = isl.Detail >= 2 ? 3 : isl.Detail == 1 ? 2 : 1;
        System.Action<Vector3, Vector3, float, int, float, bool> Add = (c, sc, r, sub, anim, under) =>
            isl.Puffs.Add(new Puff
            {
                C = c, S = sc, R = r, Sub = sub, Anim = anim, Underside = under,
                NoiseOffset = new Vector3(U(0f, 100f), U(0f, 100f), U(0f, 100f)),
            });

        // Top cushions: broad flattened puffs whose tops form a gently lumpy, walkable meadow.
        // Only their caps survive the burial cull, so they never need more than level 2.
        float spacing = R * 0.3f;
        var tops = new List<Vector2>();
        for (int i = 0; i < 5000 && tops.Count < 400; i++)
        {
            float th = U(0f, Mathf.PI * 2f);
            float e = Mathf.Sqrt(U(0f, 1f)) * 0.8f;
            Vector2 p = new Vector2(Mathf.Cos(th), Mathf.Sin(th)) * (isl.Rim(th) * e);
            bool ok = true;
            foreach (Vector2 q in tops)
            {
                if ((q - p).sqrMagnitude < spacing * spacing * 0.75f) { ok = false; break; }
            }

            if (!ok) continue;
            tops.Add(p);
            if (isl.FlatTop)
            {
                // Replaced by the meadow plate below; same number of draws, so the rim is unchanged.
                for (int d = 0; d < 5; d++) U(0f, 1f);
            }
            else
            {
                float r = R * U(0.24f, 0.32f);
                Add(new Vector3(p.x, -r * 0.55f * 0.85f + U(-0.1f, 0.4f), p.y), new Vector3(1f, 0.55f, 1f), r,
                    Mathf.Min(2, SubFor(r, maxSub)), 0f, false);
            }
        }

        if (isl.FlatTop)
        {
            // Level meadow: one wide, flattened puff following the island's outline, its top sliced
            // off flat at FlatTopHeight. The sliced cap is a true plane (no seams, nothing to trip
            // on); the rounded shoulder below it tucks under the rim billows.
            float pr = R * 0.78f;
            float semi = 2.5f;
            var plate = new Puff
            {
                C = new Vector3(0f, FlatTopHeight - 1.2f, 0f), S = new Vector3(1f, semi / pr, 1f), R = pr,
                Sub = SubFor(pr, maxSub), Anim = 0f, Amp = 0.15f, CapY = FlatTopHeight, CullBelow = true,
                // Not drawn from rng, which would shift every rim billow after it.
                NoiseOffset = new Vector3(isl.Seed % 97, 13f, 41f),
                Shape = u => isl.Rim(Mathf.Atan2(u.z, u.x)) / R,
            };
            isl.Puffs.Add(plate);
        }

        // Upper rim: big round billows bulging past the edge, their tops a little above the meadow
        // so the island reads as a plump cushion.
        for (float th = 0f; th < Mathf.PI * 2f;)
        {
            float rb = R * U(0.23f, 0.3f);
            float rad = isl.Rim(th) - rb * 0.5f;
            var rimC = new Vector3(Mathf.Cos(th) * rad, -rb * 0.62f + U(-0.25f, 0.35f), Mathf.Sin(th) * rad);
            Add(rimC, new Vector3(1f, 0.95f, 1f), rb, SubFor(rb, maxSub), 0.35f, false);

            // Cauliflower: small bubbles sitting on the billow's outer shoulder, the layered
            // puffs-on-puffs look of painted cumulus. Near islands only.
            if (maxSub >= 2)
            {
                var outward = new Vector3(Mathf.Cos(th), 0f, Mathf.Sin(th));
                var tangent = new Vector3(-Mathf.Sin(th), 0f, Mathf.Cos(th));
                int bubbles = 2 + (U(0f, 1f) < 0.5f ? 1 : 0);
                for (int k = 0; k < bubbles; k++)
                {
                    Vector3 dir = (outward * U(0.6f, 0.9f) + Vector3.up * U(0.15f, 0.6f) + tangent * U(-0.6f, 0.6f)).normalized;
                    float rr = rb * U(0.32f, 0.46f);
                    Add(rimC + Vector3.Scale(dir, new Vector3(1f, 0.95f, 1f)) * (rb * 0.86f), Vector3.one, rr, SubFor(rr, maxSub), 0.35f, false);
                }
            }

            th += rb * U(0.85f, 1.1f) / isl.Rim(th);
        }

        // Lower rim: a second row stacked under the first and nearly as far out, so from above the
        // island shows a deep, billowed side rather than a thin plate.
        for (float th = U(0f, 0.5f); th < Mathf.PI * 2f;)
        {
            float rb = R * U(0.24f, 0.32f);
            float rad = isl.Rim(th) * 0.95f - rb * 0.42f;
            var lowC = new Vector3(Mathf.Cos(th) * rad, -R * 0.36f - rb * 0.1f + U(-0.5f, 0.5f), Mathf.Sin(th) * rad);
            Add(lowC, new Vector3(1f, 0.95f, 1f), rb, SubFor(rb, maxSub), 1f, true);

            // Smaller billows bulging from the lower side too, so the cliff of cloud is layered
            // cauliflower all the way down rather than a row of smooth balls.
            if (maxSub >= 2)
            {
                var outward = new Vector3(Mathf.Cos(th), 0f, Mathf.Sin(th));
                var tangent = new Vector3(-Mathf.Sin(th), 0f, Mathf.Cos(th));
                int bubbles = 1 + (U(0f, 1f) < 0.5f ? 1 : 0);
                for (int k = 0; k < bubbles; k++)
                {
                    Vector3 dir = (outward * U(0.7f, 1f) + Vector3.up * U(-0.45f, 0.25f) + tangent * U(-0.7f, 0.7f)).normalized;
                    float rr = rb * U(0.3f, 0.45f);
                    Add(lowC + dir * (rb * 0.88f), Vector3.one, rr, SubFor(rr, maxSub), 1f, true);
                }
            }
            th += rb * U(0.9f, 1.1f) / isl.Rim(th);
        }

        // Underside: shrinking rings of billows down to a rounded tip.
        const int L = 3;
        for (int k = 1; k <= L; k++)
        {
            float f = k / (float)(L + 1);
            float ringR = R * 0.78f * Mathf.Pow(1f - f, 0.85f);
            float y = -isl.Depth * (0.3f + 0.7f * f);
            float rk = R * (0.3f - 0.13f * f);
            int n = Mathf.Max(3, Mathf.CeilToInt(2f * Mathf.PI * ringR / (rk * 1.15f)));
            for (int j = 0; j < n; j++)
            {
                float th = (j + U(-0.25f, 0.25f)) / n * Mathf.PI * 2f + k * 0.7f;
                float rad = ringR * (isl.Rim(th) / R) * U(0.9f, 1.05f);
                float rr = rk * U(0.85f, 1.15f);
                Add(new Vector3(Mathf.Cos(th) * rad, y + U(-1f, 1f) * R * 0.04f, Mathf.Sin(th) * rad),
                    new Vector3(1f, 0.9f, 1f), rr, Mathf.Min(2, SubFor(rr, maxSub)), 1f, true);
            }

            Add(new Vector3(0f, y, 0f), Vector3.one, ringR * 0.75f + rk * 0.3f, 1, 1f, true);
        }

        float tip = R * 0.17f;
        Add(new Vector3(U(-1f, 1f) * R * 0.05f, -isl.Depth + R * 0.14f, U(-1f, 1f) * R * 0.05f), Vector3.one, tip,
            Mathf.Min(2, SubFor(tip, maxSub)), 1f, true);

        // A few irregular bulges so no two islands share a silhouette.
        for (int i = 0; i < 5; i++)
        {
            float th = U(0f, Mathf.PI * 2f);
            float rad = isl.Rim(th) * U(0.72f, 0.92f);
            float rr = R * U(0.13f, 0.2f);
            Add(new Vector3(Mathf.Cos(th) * rad, U(-isl.Depth * 0.55f, -R * 0.15f), Mathf.Sin(th) * rad),
                Vector3.one, rr, Mathf.Min(2, SubFor(rr, maxSub)), 1f, true);
        }
    }

    private static GameObject CreateCloudObject(string name, UnityEngine.Mesh mesh, Material mat, Vector3 position,
                                                Transform parent, bool collider, bool castShadows, bool prefab, Material fringe = null)
    {
        var go = new GameObject(name);
        go.transform.position = position;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        // A second material on a one-submesh mesh draws the same mesh again: the vapour shell.
        mr.sharedMaterials = fringe != null ? new[] { mat, fringe } : new[] { mat };
        mr.shadowCastingMode = castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
        mr.lightProbeUsage = LightProbeUsage.Off;
        mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
        if (collider) go.AddComponent<MeshCollider>().sharedMesh = mesh;
        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic);

        if (prefab)
        {
            // Saved as a reusable cloud asset: mesh + material + collider, no dressing.
            string path = Dir + "/Prefabs/" + name + ".prefab";
            // Returns the asset; `go` itself becomes the connected scene instance.
            PrefabUtility.SaveAsPrefabAssetAndConnect(go, path, InteractionMode.AutomatedAction);
        }

        go.transform.SetParent(parent, true);
        return go;
    }

    private static Island BuildIsland(Transform root, string name, Vector3 centre, float r, float depth, int seed, int detail,
                                      Material mat, bool castShadows, bool flatTop = false)
    {
        var isl = new Island(name, centre, r, depth, seed, detail) { FlatTop = flatTop };
        SculptIsland(isl);
        SkyObstacles.Add(new KeyValuePair<Vector3, Vector2>(centre, new Vector2(r * 1.3f, centre.y - depth - 1.5f)));

        float yMin = float.MaxValue, yMax = float.MinValue;
        foreach (Puff p in isl.Puffs)
        {
            yMin = Mathf.Min(yMin, p.C.y - p.R * p.S.y);
            yMax = Mathf.Max(yMax, p.C.y + p.R * p.S.y);
        }

        var settings = new CloudMeshSettings
        {
            NoiseAmp = IslandNoiseAmp, AOScale = r * 0.1f, HeightAO = 0.68f, YMin = yMin, YMax = yMax, Blend = r * 0.075f,
        };
        UnityEngine.Mesh mesh = SaveAsset(BuildCloudMesh("CG_Cloud_" + name, isl.Puffs, isl.Puffs, Vector3.zero, settings),
            Dir + "/Meshes/CG_Cloud_" + name + ".asset");

        var holder = new GameObject(name).transform;
        holder.SetParent(root, false);
        GameObject cloud = CreateCloudObject("Cloud_" + name, mesh, mat, centre, holder, true, castShadows, true, fringeMat);
        // Plants, benches and bridges sit on the real (blended) surface, not the analytic union.
        isl.Collider = cloud.GetComponent<MeshCollider>();
        Physics.SyncTransforms();
        return isl;
    }

    // ==========================================================================================
    // Entry point
    // ==========================================================================================

    [MenuItem("Tools/Environment/Cloud Garden/Rebuild Scene", priority = 41)]
    public static void Rebuild()
    {
        Scene scene = SceneManager.GetActiveScene();
        if (scene.path != ScenePath)
        {
            // Only offer to save a real, saved scene; an untitled scratch scene is discarded.
            if (scene.isDirty && !string.IsNullOrEmpty(scene.path) && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                return;
            }

            if (File.Exists(ScenePath))
            {
                scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            }
            else
            {
                scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                EditorSceneManager.SaveScene(scene, ScenePath);
            }
        }

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            Object.DestroyImmediate(root);
        }

        EnsureFolder(Dir + "/Meshes");
        EnsureFolder(Dir + "/Materials");
        EnsureFolder(Dir + "/Textures");
        EnsureFolder(Dir + "/Prefabs");

        totalCloudTris = 0;
        FlowerSpots.Clear();
        ClearZones.Clear();
        SkyObstacles.Clear();
        woodMat = ropeMat = null;
        ivyMat = null;
        ivySources = new Dictionary<string, IvySource>();
        noise = AssetDatabase.LoadAssetAtPath<Texture2D>(NoisePath);
        if (noise == null)
        {
            EditorApplication.ExecuteMenuItem("Tools/Environment/Cloud Bank/Regenerate Noise Texture");
            noise = AssetDatabase.LoadAssetAtPath<Texture2D>(NoisePath);
        }

        CreateMaterials();
        BuildLighting();
        BuildCamera();

        var islandsRoot = new GameObject("Cloud Islands").transform;
        Island a = BuildIsland(islandsRoot, "Blossom Isle", new Vector3(-16f, 0f, 24f), 17f, 16f, 101, 2, cloudMat, true, true);
        Island b = BuildIsland(islandsRoot, "Grove Isle", new Vector3(2f, 7f, 78f), 15f, 14f, 202, 1, cloudMat, true);
        Island c = BuildIsland(islandsRoot, "Spring Isle", new Vector3(50f, 3f, 50f), 13f, 12f, 303, 2, cloudMat, true);
        Island d = BuildIsland(islandsRoot, "Lily Isle", new Vector3(26f, -4f, 4f), 8f, 8f, 404, 2, cloudMat, true);

        // The old cloud-puff bridges were replaced by rope bridges; drop their stale assets.
        foreach (string old in new[] { "Bridge Blossom-Spring", "Bridge Blossom-Grove" })
        {
            AssetDatabase.DeleteAsset(Dir + "/Prefabs/Cloud_" + old + ".prefab");
            AssetDatabase.DeleteAsset(Dir + "/Meshes/CG_" + old + ".asset");
        }

        BuildRopeBridge(islandsRoot, "Rope Bridge Blossom-Spring", a, c, 11);
        BuildRopeBridge(islandsRoot, "Rope Bridge Blossom-Grove", a, b, 12);

        DressBlossomIsle(a);
        DressGroveIsle(b);
        DressSpringIsle(c);
        DressLilyIsle(d);

        BuildDistantIslets(islandsRoot);
        BuildCloudSea();
        BuildWisps(a, b, c);
        BuildLightShafts();
        BuildParticles();
        BuildButterflies(new[] { a, b, c, d }, new[] { 3, 2, 2, 2 });
        InstanceDressing(islandsRoot);

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();

        if (SceneView.lastActiveSceneView != null && Camera.main != null)
        {
            SceneView.lastActiveSceneView.AlignViewToObject(Camera.main.transform);
        }

        Debug.Log("[Cloud Garden] Scene rebuilt. Solid cloud triangles (after burial culling): " + totalCloudTris);
    }

    // ==========================================================================================
    // Materials
    // ==========================================================================================

    private static void CreateMaterials()
    {
        Shader solid = Shader.Find("Jannah/Environment/Cloud Solid");

        // Peak brightness is kept just under 1 after sun and ambient: cream in the light, clear
        // lavender in shade. Any brighter and bloom + fog wash the whole scene to white.
        var m = new Material(solid) { name = "CG_Cloud" };
        m.SetTexture("_CloudNoise", noise);
        // Soft vapour, not packed snow: light rolls across the whole island (mass normal) rather
        // than shading every puff as its own ball, the seams between puffs are only gently
        // shaded, and the cloud glows where light scatters through its thin edges. The user found
        // the earlier crisp, deep-creviced look read as snow.
        // Kept well under 1 and cool: the user found the bright cream version painful to look at
        // ("burning my eyes"). Neutral tonemapping in the volume profile handles the rest.
        m.SetColor("_LitColor", new Color(0.95f, 0.94f, 0.93f));
        m.SetColor("_ShadowColor", new Color(0.62f, 0.68f, 0.9f));
        m.SetColor("_CreviceColor", new Color(0.46f, 0.52f, 0.78f));
        m.SetFloat("_Wrap", 0.4f);
        m.SetFloat("_Softness", 0.75f);
        m.SetFloat("_AmbientStrength", 0.08f);
        m.SetFloat("_AOStrength", 0.75f);
        m.SetFloat("_AOContrast", 1.1f);
        m.SetColor("_TerminatorColor", new Color(1f, 0.82f, 0.76f));
        m.SetFloat("_TerminatorWarmth", 0.08f);
        m.SetColor("_RimColor", new Color(1f, 0.95f, 0.86f));
        m.SetFloat("_RimStrength", 0.15f);
        m.SetFloat("_RimPower", 2.5f);
        m.SetFloat("_SilverLining", 0.4f);
        m.SetFloat("_EdgeHaze", 0.14f);
        m.SetFloat("_NoiseScale", 0.09f);
        m.SetFloat("_NoiseStrength", 0.2f);
        m.SetFloat("_Variation", 0.03f);
        m.SetFloat("_ShapeBlend", 0.4f);
        m.SetFloat("_ShapeOffsetY", -5f);
        m.SetFloat("_ShapeSquash", 1.4f);
        m.SetColor("_ScatterColor", new Color(1f, 0.9f, 0.84f));
        m.SetFloat("_ScatterStrength", 0.22f);
        m.SetFloat("_ScatterPower", 5f);
        // Kept low: higher outlines every puff and the island reads as bubble wrap.
        m.SetFloat("_EdgeGlow", 0.15f);
        cloudMat = SaveAsset(m, Dir + "/Materials/CG_Cloud.mat");

        // The vapour fringe: the same shading on a transparent shell pushed out past the solid,
        // eroded by drifting noise. A second material on each hero island (one extra draw).
        m = new Material(cloudMat) { name = "CG_CloudFringe" };
        m.EnableKeyword("CLOUD_FRINGE");
        m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        m.SetFloat("_ZWrite", 0f);
        m.SetFloat("_FringeWidth", 0.6f);
        m.SetFloat("_FringeInner", 0.38f);
        m.SetFloat("_FringeSoft", 0.22f);
        m.SetFloat("_FringeErode", 0.3f);
        m.SetFloat("_FringeOpacity", 0.8f);
        m.SetFloat("_FringeNoiseScale", 0.3f);
        fringeMat = SaveAsset(m, Dir + "/Materials/CG_CloudFringe.mat");
        fringeMat.renderQueue = (int)RenderQueue.Transparent - 10;
        fringeMat.SetShaderPassEnabled("ShadowCaster", false);
        fringeMat.SetShaderPassEnabled("DepthOnly", false);
        fringeMat.SetShaderPassEnabled("DepthNormals", false);
        EditorUtility.SetDirty(fringeMat);

        // The sea lies below: a touch cooler and hazier, with a slow, big swell.
        m = new Material(cloudMat) { name = "CG_CloudSea" };
        m.SetColor("_LitColor", new Color(0.86f, 0.89f, 0.94f));
        m.SetColor("_ShadowColor", new Color(0.58f, 0.66f, 0.88f));
        m.SetColor("_CreviceColor", new Color(0.48f, 0.56f, 0.82f));
        m.SetFloat("_AmbientStrength", 0.06f);
        m.SetFloat("_Wrap", 0.35f);
        m.SetFloat("_Softness", 0.55f);
        m.SetFloat("_NoiseScale", 0.03f);
        m.SetFloat("_NoiseStrength", 0.25f);
        m.SetFloat("_EdgeHaze", 0.25f);
        // A sea chunk's pivot is not the centre of any cloud mass, so no mass normal there.
        m.SetFloat("_ShapeBlend", 0f);
        m.SetFloat("_ScatterStrength", 0.15f);
        m.SetFloat("_EdgeGlow", 0.15f);
        // Aerial perspective: a light veil of the haze colour so the islands, just above the
        // sea, still separate from it.
        m.SetFloat("_Haze", 0.14f);
        m.SetFloat("_ShadowStrength", 0f);
        m.SetVector("_Breathe", new Vector4(0.6f, 0.18f, 0.03f, 0f));
        seaMat = SaveAsset(m, Dir + "/Materials/CG_CloudSea.mat");

        // Distant islets: same look, no noise fetch.
        m = new Material(cloudMat) { name = "CG_CloudFar" };
        m.EnableKeyword("CLOUD_SOLID_CHEAP");
        m.SetFloat("_EdgeHaze", 0.2f);
        farMat = SaveAsset(m, Dir + "/Materials/CG_CloudFar.mat");

        var bank = AssetDatabase.LoadAssetAtPath<Material>(CloudBankMaterialPath);
        if (bank == null)
        {
            EditorApplication.ExecuteMenuItem("Tools/Environment/Cloud Bank/Regenerate Noise Texture");
            bank = AssetDatabase.LoadAssetAtPath<Material>(CloudBankMaterialPath);
        }

        m = new Material(bank) { name = "CG_Wisps" };
        m.SetFloat("_VerticalBillboard", 0f);
        m.SetVector("_NearFade", new Vector4(6f, 22f, 0f, 0f));
        m.SetFloat("_FogInfluence", 0.35f);
        m.SetFloat("_Coverage", 0.1f);
        m.SetFloat("_DensityScale", 2.6f);
        m.SetFloat("_SoftEdge", 1.3f);
        m.SetFloat("_Opacity", 1.8f);
        m.SetFloat("_BottomFade", 0.3f);
        m.SetColor("_LightTint", new Color(0.92f, 0.93f, 0.95f));
        m.SetColor("_ShadowTint", new Color(0.68f, 0.74f, 0.9f));
        m.SetVector("_Sway", new Vector4(0.6f, 0.2f, 1.2f, 0.05f));
        wispMat = SaveAsset(m, Dir + "/Materials/CG_Wisps.mat");

        // Tree recolours: a grayscale copy of each SNB atlas, tinted per material, so canopies can
        // be pink, peach or gold (multiplying the green atlas by pink only gives mud).
        var veg = AssetDatabase.LoadAssetAtPath<Material>(SNBMaterials + "M_SNB_Vegetation.mat");
        var bark = AssetDatabase.LoadAssetAtPath<Material>(SNBMaterials + "M_SNB_Trees.mat");
        Texture2D grayLeaves = GrayCopy(veg.GetTexture("_BaseMap"), Dir + "/Textures/CG_FoliageGray.png", true, 0.9f);
        Texture2D grayBark = GrayCopy(bark.GetTexture("_BaseMap"), Dir + "/Textures/CG_BarkGray.png", false, 0.8f);

        m = new Material(bark) { name = "CG_BarkPale" };
        m.SetTexture("_BaseMap", grayBark);
        m.SetColor("_BaseColor", new Color(0.97f, 0.95f, 0.95f));
        m.SetFloat("_Brightness", 1.25f);
        barkPale = SaveAsset(m, Dir + "/Materials/CG_BarkPale.mat");

        leafPink = Leaves("CG_LeavesPink", veg, grayLeaves, new Color(1f, 0.7f, 0.86f), 1.9f);
        leafPeach = Leaves("CG_LeavesBlush", veg, grayLeaves, new Color(1f, 0.82f, 0.9f), 1.8f);
        leafGold = Leaves("CG_LeavesGold", veg, grayLeaves, new Color(1f, 0.87f, 0.46f), 1.6f);
        leafGreen = Leaves("CG_LeavesGreen", veg, grayLeaves, new Color(0.62f, 0.9f, 0.5f), 1.45f);
        leafSage = Leaves("CG_LeavesSage", veg, grayLeaves, new Color(0.58f, 0.84f, 0.58f), 1.45f);

        // Hanging vines and wisteria: the Idyllic willow strand texture, recoloured by its own
        // shader's top/bottom colours.
        string[] willow = AssetDatabase.FindAssets("Willow_Branch_Green t:Material");
        var willowMat = willow.Length > 0 ? AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(willow[0])) : null;
        if (willowMat != null)
        {
            vineGreen = Vine("CG_VineGreen", willowMat, new Color(0.5f, 0.74f, 0.36f), new Color(0.36f, 0.58f, 0.34f));
            vineWisteria = Vine("CG_VineWisteria", willowMat, new Color(0.86f, 0.72f, 1f), new Color(1f, 0.74f, 0.88f));
            vinePeach = Vine("CG_VinePeach", willowMat, new Color(1f, 0.9f, 0.7f), new Color(1f, 0.82f, 0.62f));
        }
    }

    private static Material vineGreen, vineWisteria, vinePeach;

    private static Material Vine(string name, Material source, Color top, Color bottom)
    {
        var m = new Material(source) { name = name };
        m.SetColor("_Top_Color", top);
        m.SetColor("_Bottom_Color", bottom);
        m.SetFloat("_Wind_Strength", 0.12f);
        return SaveAsset(m, Dir + "/Materials/" + name + ".mat");
    }

    private static Material Leaves(string name, Material source, Texture2D gray, Color tint, float brightness)
    {
        var m = new Material(source) { name = name };
        m.SetTexture("_BaseMap", gray);
        m.SetColor("_BaseColor", tint);
        // The SNB shader's own self-shading darkens canopies a lot; pastel blossom needs lifting.
        m.SetFloat("_Brightness", brightness);
        m.SetFloat("_HeightBrightness", 0.25f);
        return SaveAsset(m, Dir + "/Materials/" + name + ".mat");
    }

    /// <summary>
    /// Writes a normalised grayscale copy of a texture (alpha kept) so a material tint fully
    /// controls its hue. Read through a blit, so the source needn't be readable.
    /// </summary>
    private static Texture2D GrayCopy(Texture src, string path, bool alphaIsCoverage, float gamma)
    {
        bool srgb = GraphicsFormatUtility.IsSRGBFormat(src.graphicsFormat);
        var rt = RenderTexture.GetTemporary(src.width, src.height, 0, RenderTextureFormat.ARGB32,
            srgb ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);
        Graphics.Blit(src, rt);
        RenderTexture prev = RenderTexture.active;
        RenderTexture.active = rt;
        var tex = new Texture2D(src.width, src.height, TextureFormat.RGBA32, false, !srgb);
        tex.ReadPixels(new Rect(0, 0, src.width, src.height), 0, 0);
        tex.Apply();
        RenderTexture.active = prev;
        RenderTexture.ReleaseTemporary(rt);

        Color32[] px = tex.GetPixels32();
        var lums = new List<float>(px.Length);
        foreach (Color32 c in px)
        {
            if (alphaIsCoverage && c.a < 128) continue;
            lums.Add((0.3f * c.r + 0.59f * c.g + 0.11f * c.b) / 255f);
        }

        // Lift the median to ~0.8 (a green atlas is dark once its hue is gone), letting only the
        // brightest few percent clip, so the material tint reads as the true canopy colour.
        lums.Sort();
        float median = lums.Count > 0 ? Mathf.Max(0.05f, lums[lums.Count / 2]) : 1f;
        float p95 = lums.Count > 0 ? Mathf.Max(0.05f, lums[(int)(lums.Count * 0.95f)]) : 1f;
        float scale = Mathf.Min(0.8f / median, 1.15f / p95);
        for (int i = 0; i < px.Length; i++)
        {
            Color32 c = px[i];
            float l = (0.3f * c.r + 0.59f * c.g + 0.11f * c.b) / 255f;
            byte g = (byte)(Mathf.Pow(Mathf.Clamp01(l * scale), gamma) * 255f);
            px[i] = new Color32(g, g, g, alphaIsCoverage ? c.a : (byte)255);
        }

        tex.SetPixels32(px);
        tex.Apply();
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);

        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.sRGBTexture = true;
        importer.alphaIsTransparency = alphaIsCoverage;
        importer.mipmapEnabled = true;
        importer.maxTextureSize = 1024;
        TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings("Android");
        android.overridden = true;
        android.maxTextureSize = 1024;
        android.format = alphaIsCoverage ? TextureImporterFormat.ASTC_6x6 : TextureImporterFormat.ASTC_8x8;
        importer.SetPlatformTextureSettings(android);
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    // ==========================================================================================
    // Lighting, sky, camera
    // ==========================================================================================

    private static void BuildLighting()
    {
        var lighting = new GameObject("Lighting");

        var sunGO = new GameObject("Sun");
        sunGO.transform.SetParent(lighting.transform);
        sunGO.transform.rotation = Quaternion.LookRotation(-ToSun);
        var sun = sunGO.AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.color = new Color(1f, 0.96f, 0.9f);
        sun.intensity = 0.95f;
        sun.shadows = LightShadows.Soft;
        sun.shadowStrength = 0.75f;
        sunGO.AddComponent<UniversalAdditionalLightData>();

        var sky = new Material(Shader.Find("Jannah/Environment/Heavenly Sky")) { name = "CG_Sky" };
        sky.SetTexture("_CloudNoise", noise);
        sky.SetVector("_GlowDirection", GlowDirection);
        // Blue like the Jannah Garden scene's sky (deep cornflower overhead, pale cyan-blue at the
        // horizon), with only a soft sun glow: the earlier peach horizon and strong glow glared.
        sky.SetColor("_ZenithColor", new Color(0.16f, 0.38f, 0.7f));
        sky.SetColor("_SkyColor", new Color(0.3f, 0.56f, 0.86f));
        sky.SetColor("_HorizonColor", new Color(0.66f, 0.84f, 0.98f));
        sky.SetColor("_BelowColor", new Color(0.62f, 0.76f, 0.94f));
        sky.SetColor("_GlowColor", new Color(1f, 0.94f, 0.8f));
        sky.SetFloat("_HorizonWidth", 0.2f);
        sky.SetFloat("_CirrusStrength", 0.18f);
        sky.SetFloat("_HaloStrength", 0.1f);
        sky.SetFloat("_GlowStrength", 0.22f);
        sky = SaveAsset(sky, Dir + "/Materials/CG_Sky.mat");

        RenderSettings.skybox = sky;
        RenderSettings.sun = sun;
        // Trilight ambient, cool and moderate so the cloud and plants keep their form.
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.55f, 0.68f, 0.92f);
        RenderSettings.ambientEquatorColor = new Color(0.72f, 0.78f, 0.88f);
        RenderSettings.ambientGroundColor = new Color(0.66f, 0.7f, 0.82f);
        RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;

        // Fog in the horizon colour: the cloud sea, far towers and sky all melt into one haze.
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = new Color(0.7f, 0.8f, 0.93f);
        RenderSettings.fogStartDistance = 140f;
        RenderSettings.fogEndDistance = 950f;

        var volumeGO = new GameObject("Global Volume");
        volumeGO.transform.SetParent(lighting.transform);
        var volume = volumeGO.AddComponent<Volume>();
        volume.isGlobal = true;
        volume.sharedProfile = BuildVolumeProfile();

        DynamicGI.UpdateEnvironment();
    }

    private static VolumeProfile BuildVolumeProfile()
    {
        string path = Dir + "/CG_PostProfile.asset";
        var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
        if (profile == null)
        {
            profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, path);
        }

        foreach (VolumeComponent comp in profile.components.ToArray())
        {
            AssetDatabase.RemoveObjectFromAsset(comp);
            Object.DestroyImmediate(comp, true);
        }

        profile.components.Clear();

        var bloom = profile.Add<Bloom>(true);
        bloom.threshold.value = 1.3f;
        bloom.intensity.value = 0.08f;
        bloom.scatter.value = 0.75f;
        bloom.tint.value = new Color(1f, 0.97f, 0.92f);

        var adjust = profile.Add<ColorAdjustments>(true);
        adjust.postExposure.value = -0.05f;
        adjust.contrast.value = 10f;
        adjust.saturation.value = 20f;
        adjust.colorFilter.value = Color.white;
        adjust.hueShift.value = 0f;

        var tone = profile.Add<Tonemapping>(true);
        // Neutral rolls highlights off instead of clipping the white cloud to glare.
        tone.mode.value = TonemappingMode.Neutral;

        var white = profile.Add<WhiteBalance>(true);
        white.temperature.value = 0f;
        white.tint.value = 0f;

        var vignette = profile.Add<Vignette>(true);
        vignette.intensity.value = 0.18f;
        vignette.smoothness.value = 0.5f;
        vignette.color.value = new Color(0.2f, 0.26f, 0.42f);

        foreach (VolumeComponent comp in profile.components)
        {
            comp.hideFlags = HideFlags.HideInInspector | HideFlags.HideInHierarchy;
            AssetDatabase.AddObjectToAsset(comp, profile);
        }

        EditorUtility.SetDirty(profile);
        return profile;
    }

    private static void BuildCamera()
    {
        var camGO = new GameObject("Main Camera") { tag = "MainCamera" };
        var cam = camGO.AddComponent<Camera>();
        cam.fieldOfView = 52f;
        cam.nearClipPlane = 0.3f;
        cam.farClipPlane = 2000f;
        cam.clearFlags = CameraClearFlags.Skybox;
        camGO.AddComponent<AudioListener>();
        camGO.AddComponent<UniversalAdditionalCameraData>().renderPostProcessing = true;
        camGO.transform.position = CameraPosition;
        camGO.transform.LookAt(CameraTarget);
    }

    // ==========================================================================================
    // Bridges, sea, islets
    // ==========================================================================================

    // Places on island tops kept free of plants: bridge landings and the paths leading in from
    // them. World x, z and radius.
    private static readonly List<Vector3> ClearZones = new List<Vector3>();

    private static bool InClearZone(float x, float z, float pad = 0f)
    {
        foreach (Vector3 c in ClearZones)
        {
            float dx = x - c.x, dz = z - c.y;
            if (dx * dx + dz * dz < (c.z + pad) * (c.z + pad)) return true;
        }

        return false;
    }

    private static Material woodMat, ropeMat;

    private const float DeckWidth = 1.7f;
    private const float RailHeight = 1.15f;

    /// <summary>
    /// A hanging rope-and-plank bridge from island <paramref name="from"/> to <paramref name="to"/>.
    /// Two posts and a lintel at each landing, a plank deck sagging between them, rope handrails
    /// and stringers, and vertical rope hangers. One mesh: a wood submesh and a rope submesh, so
    /// one renderer, plus a simple invisible collider (deck and waist-high side walls).
    /// </summary>
    private static void BuildRopeBridge(Transform root, string name, Island from, Island to, int seed)
    {
        var rng = new System.Random(seed);
        System.Func<float, float, float> U = (lo, hi) => lo + (float)rng.NextDouble() * (hi - lo);
        EnsureBridgeMaterials();

        Vector3 dir = to.Centre - from.Centre;
        dir.y = 0f;
        dir.Normalize();
        Vector3 side = Vector3.Cross(Vector3.up, dir);

        // Landings: on the meadow a little inside each island's rim.
        System.Func<Island, Vector3, Vector3> landing = (isl, outward) =>
        {
            float th = Mathf.Atan2(outward.z, outward.x);
            Vector3 p = isl.Centre + outward * (isl.Rim(th) * 0.8f);
            p.y = isl.Surface(p.x, p.z) + 0.05f;
            return p;
        };
        Vector3 A = landing(from, dir);
        Vector3 B = landing(to, -dir);
        float span = new Vector2(B.x - A.x, B.z - A.z).magnitude;
        float sag = span * 0.05f + 0.4f;
        Vector3 origin = (A + B) * 0.5f;

        // Keep the landings and the walk in from them clear of flowers and bushes.
        foreach (var end in new[] { new KeyValuePair<Island, Vector3>(from, A), new KeyValuePair<Island, Vector3>(to, B) })
        {
            Vector3 inward = end.Key.Centre - end.Value;
            inward.y = 0f;
            float len = inward.magnitude;
            inward /= len;
            for (float s = -1f; s <= len * 0.45f; s += 1.6f)
            {
                Vector3 p = end.Value + inward * s;
                ClearZones.Add(new Vector3(p.x, p.z, 1.9f));
            }
        }

        // Deck centre line: a hanging curve between the landings, but never through the cloud.
        System.Func<float, Vector3> deck = t =>
        {
            Vector3 p = Vector3.Lerp(A, B, t) + Vector3.down * (sag * 4f * t * (1f - t));
            float ground = Mathf.Max(from.Surface(p.x, p.z), to.Surface(p.x, p.z));
            if (ground > float.MinValue) p.y = Mathf.Max(p.y, ground + 0.06f);
            return p;
        };

        var verts = new List<Vector3>();
        var norms = new List<Vector3>();
        var uvs = new List<Vector2>();
        var woodTris = new List<int>();
        var ropeTris = new List<int>();
        System.Func<Vector3, Vector3> L = p => p - origin;

        // Planks.
        const float Pitch = 0.36f;
        int planks = Mathf.FloorToInt(span / Pitch);
        for (int i = 0; i <= planks; i++)
        {
            float t = i / (float)planks;
            Vector3 c = deck(t);
            Vector3 ahead = deck(Mathf.Min(1f, t + 0.01f)) - deck(Mathf.Max(0f, t - 0.01f));
            Quaternion rot = Quaternion.LookRotation(ahead.normalized, Vector3.up)
                           * Quaternion.Euler(U(-1.5f, 1.5f), U(-2.5f, 2.5f), U(-1.2f, 1.2f));
            var size = new Vector3(DeckWidth + U(-0.1f, 0.06f), 0.07f, 0.27f + U(-0.02f, 0.02f));
            AddBox(verts, norms, uvs, woodTris, L(c + Vector3.up * U(-0.01f, 0.01f) + side * U(-0.04f, 0.04f)), rot, size, rng.Next(6), false);
        }

        // Posts and lintels at both landings.
        Vector3[] postTops = new Vector3[4];
        for (int e = 0; e < 2; e++)
        {
            Vector3 land = e == 0 ? A : B;
            Island isl = e == 0 ? from : to;
            Vector3 back = e == 0 ? -dir : dir;
            for (int s = 0; s < 2; s++)
            {
                Vector3 p = land + back * 0.25f + side * ((s == 0 ? -1f : 1f) * (DeckWidth * 0.5f + 0.16f));
                float ground = isl.Surface(p.x, p.z);
                if (ground < land.y - 3f) ground = land.y;
                Vector3 bottom = new Vector3(p.x, ground - 0.6f, p.z);
                Vector3 top = new Vector3(p.x, land.y + 2.35f, p.z);
                AddBox(verts, norms, uvs, woodTris, L((bottom + top) * 0.5f), Quaternion.LookRotation(dir) * Quaternion.Euler(0f, U(-3f, 3f), 0f),
                    new Vector3(0.2f, top.y - bottom.y, 0.2f), 6 + s, true);
                // A rounded cap so the post doesn't end as a flat-topped box.
                AddBox(verts, norms, uvs, woodTris, L(top + Vector3.up * 0.04f), Quaternion.LookRotation(dir) * Quaternion.Euler(0f, 45f, 0f),
                    new Vector3(0.17f, 0.08f, 0.17f), 7, true);
                postTops[e * 2 + s] = new Vector3(p.x, land.y + RailHeight + 0.05f, p.z);
                // Rope lashing where the handrail meets the post.
                AddRing(verts, norms, uvs, ropeTris, L(postTops[e * 2 + s]), 0.14f, 0.035f);
                AddRing(verts, norms, uvs, ropeTris, L(new Vector3(p.x, land.y + 0.12f, p.z)), 0.14f, 0.035f);
            }

            // Lintel across the post tops: a little gateway at each end.
            Vector3 mid = land + back * 0.25f + Vector3.up * 2.2f;
            AddBox(verts, norms, uvs, woodTris, L(mid), Quaternion.LookRotation(dir), new Vector3(DeckWidth + 0.75f, 0.16f, 0.18f), 3, false);
        }

        // Ropes: two handrails, two deck stringers under the plank ends, and hangers between.
        const int Seg = 48;
        for (int s = 0; s < 2; s++)
        {
            float sg = s == 0 ? -1f : 1f;
            var rail = new List<Vector3>();
            var stringer = new List<Vector3>();
            Vector3 railA = postTops[s], railB = postTops[2 + s];
            for (int k = 0; k <= Seg; k++)
            {
                float t = k / (float)Seg;
                // The rail sags a touch more than the deck: about waist height in the middle.
                Vector3 r = Vector3.Lerp(railA, railB, t) + Vector3.down * ((sag + 0.18f) * 4f * t * (1f - t));
                Vector3 dk = deck(t);
                r.y = Mathf.Max(r.y, dk.y + 0.95f);
                rail.Add(L(r));
                stringer.Add(L(dk + side * (sg * (DeckWidth * 0.5f - 0.1f)) + Vector3.down * 0.07f));
            }

            AddTube(verts, norms, uvs, ropeTris, rail, 0.04f, 6);
            AddTube(verts, norms, uvs, ropeTris, stringer, 0.045f, 6);

            for (int k = 2; k < Seg - 1; k += 2)
            {
                Vector3 hi = rail[k], lo = stringer[k] + Vector3.up * 0.08f;
                AddTube(verts, norms, uvs, ropeTris, new List<Vector3> { lo, Vector3.Lerp(lo, hi, 0.5f) + dir * 0.015f, hi }, 0.022f, 4);
            }
        }

        var mesh = new UnityEngine.Mesh { name = "CG_" + name };
        mesh.indexFormat = verts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        mesh.SetVertices(verts);
        mesh.SetNormals(norms);
        mesh.SetUVs(0, uvs);
        mesh.subMeshCount = 2;
        mesh.SetTriangles(woodTris, 0);
        mesh.SetTriangles(ropeTris, 1);
        mesh.RecalculateBounds();
        mesh.RecalculateTangents();
        mesh = SaveAsset(mesh, Dir + "/Meshes/CG_" + name.Replace(' ', '_') + ".asset");

        var go = new GameObject(name);
        go.transform.SetParent(root, false);
        go.transform.position = origin;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterials = new[] { woodMat, ropeMat };
        mr.shadowCastingMode = ShadowCastingMode.On;
        mr.lightProbeUsage = LightProbeUsage.Off;
        mr.reflectionProbeUsage = ReflectionProbeUsage.Off;

        // Collider: the deck ribbon and a wall on each side up to the rails.
        var cv = new List<Vector3>();
        var ct = new List<int>();
        for (int k = 0; k <= Seg; k++)
        {
            Vector3 dk = deck(k / (float)Seg);
            cv.Add(L(dk - side * (DeckWidth * 0.5f) + Vector3.up * 0.04f));
            cv.Add(L(dk + side * (DeckWidth * 0.5f) + Vector3.up * 0.04f));
            cv.Add(L(dk - side * (DeckWidth * 0.5f) + Vector3.up * 1.0f));
            cv.Add(L(dk + side * (DeckWidth * 0.5f) + Vector3.up * 1.0f));
            if (k == 0) continue;
            int a = (k - 1) * 4, b = k * 4;
            ct.AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
            ct.AddRange(new[] { a, a + 2, b, b, a + 2, b + 2, a, b, a + 2, b, b + 2, a + 2 });
            ct.AddRange(new[] { a + 1, b + 1, a + 3, b + 1, b + 3, a + 3, a + 1, a + 3, b + 1, b + 1, a + 3, b + 3 });
        }

        var colMesh = new UnityEngine.Mesh { name = "CG_" + name + "_Collider" };
        colMesh.SetVertices(cv);
        colMesh.SetTriangles(ct, 0);
        colMesh.RecalculateNormals();
        colMesh = SaveAsset(colMesh, Dir + "/Meshes/CG_" + name.Replace(' ', '_') + "_Collider.asset");
        go.AddComponent<MeshCollider>().sharedMesh = colMesh;
        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic);
    }

    /// <summary>
    /// Stylized wood (a strip atlas: six plank tones and two post tones, grain along U) and a
    /// twisted rope texture, both generated, so the bridge needs no outside assets.
    /// </summary>
    private static void EnsureBridgeMaterials()
    {
        if (woodMat != null && ropeMat != null) return;
        Shader lit = Shader.Find("Universal Render Pipeline/Simple Lit");

        const int W = 256, H = 256;
        var px = new Color32[W * H];
        var tones = new[]
        {
            new Color(0.66f, 0.46f, 0.3f), new Color(0.6f, 0.41f, 0.27f), new Color(0.72f, 0.52f, 0.34f),
            new Color(0.63f, 0.45f, 0.31f), new Color(0.69f, 0.48f, 0.3f), new Color(0.58f, 0.4f, 0.28f),
            new Color(0.5f, 0.35f, 0.25f), new Color(0.55f, 0.38f, 0.26f),
        };
        var rng = new System.Random(5);
        for (int band = 0; band < 8; band++)
        {
            float ph = (float)rng.NextDouble() * 50f;
            for (int y = band * 32; y < band * 32 + 32; y++)
            {
                float v = (y - band * 32) / 31f;
                // Rounded plank edges: darker toward the strip borders.
                float edge = Mathf.SmoothStep(0f, 1f, Mathf.Min(v, 1f - v) * 6f);
                for (int x = 0; x < W; x++)
                {
                    float u = x / (float)W;
                    float grain = Mathf.PerlinNoise(u * 3f + ph, y * 0.35f) * 0.6f + Mathf.PerlinNoise(u * 22f + ph, y * 0.9f) * 0.4f;
                    float streak = Mathf.Sin((y * 0.9f + grain * 9f) * 1.3f) * 0.5f + 0.5f;
                    float k = Mathf.Lerp(0.78f, 1.08f, grain) * Mathf.Lerp(0.93f, 1f, streak) * Mathf.Lerp(0.72f, 1f, edge);
                    Color c = tones[band] * k;
                    px[y * W + x] = new Color32((byte)(Mathf.Clamp01(c.r) * 255f), (byte)(Mathf.Clamp01(c.g) * 255f), (byte)(Mathf.Clamp01(c.b) * 255f), 255);
                }
            }
        }

        Texture2D woodTex = SaveTexture(new Texture2D(W, H, TextureFormat.RGBA32, true), px, Dir + "/Textures/CG_Wood.png");
        SetRepeat(woodTex, false);

        const int R = 64;
        px = new Color32[R * R];
        for (int y = 0; y < R; y++)
        {
            for (int x = 0; x < R; x++)
            {
                // Three twisted strands: diagonal bands with darker grooves between them.
                float s = Mathf.Repeat((x + y) / (R / 3f), 1f);
                float strand = Mathf.Sin(s * Mathf.PI);
                float fib = Mathf.PerlinNoise(x * 0.4f, y * 0.4f);
                float k = Mathf.Lerp(0.62f, 1.05f, Mathf.Pow(strand, 0.6f)) * Mathf.Lerp(0.92f, 1.04f, fib);
                var c = new Color(0.86f, 0.74f, 0.54f) * k;
                px[y * R + x] = new Color32((byte)(Mathf.Clamp01(c.r) * 255f), (byte)(Mathf.Clamp01(c.g) * 255f), (byte)(Mathf.Clamp01(c.b) * 255f), 255);
            }
        }

        Texture2D ropeTex = SaveTexture(new Texture2D(R, R, TextureFormat.RGBA32, true), px, Dir + "/Textures/CG_Rope.png");
        SetRepeat(ropeTex, true);

        var m = new Material(lit) { name = "CG_Wood" };
        m.SetTexture("_BaseMap", woodTex);
        m.SetColor("_BaseColor", new Color(1f, 0.97f, 0.94f));
        m.SetFloat("_Smoothness", 0.1f);
        m.SetColor("_SpecColor", new Color(0.05f, 0.05f, 0.05f));
        m.enableInstancing = true;
        woodMat = SaveAsset(m, Dir + "/Materials/CG_Wood.mat");

        m = new Material(lit) { name = "CG_Rope" };
        m.SetTexture("_BaseMap", ropeTex);
        m.SetColor("_BaseColor", Color.white);
        m.SetFloat("_Smoothness", 0.05f);
        m.SetColor("_SpecColor", new Color(0.03f, 0.03f, 0.03f));
        ropeMat = SaveAsset(m, Dir + "/Materials/CG_Rope.mat");
    }

    private static void SetRepeat(Texture2D tex, bool both)
    {
        var importer = (TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(tex));
        importer.alphaIsTransparency = false;
        importer.wrapModeU = TextureWrapMode.Repeat;
        importer.wrapModeV = both ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
        importer.maxTextureSize = 256;
        importer.SaveAndReimport();
    }

    /// <summary>
    /// A box (no bottom face) whose texture is one strip of the wood atlas. Grain runs along the
    /// box's local X, or along Y for upright posts.
    /// </summary>
    private static void AddBox(List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris,
                               Vector3 centre, Quaternion rot, Vector3 size, int strip, bool upright)
    {
        Vector3 h = size * 0.5f;
        float v0 = strip / 8f + 0.01f, v1 = (strip + 1) / 8f - 0.01f;
        float uOff = (strip * 0.37f) % 1f;
        // Each face: normal, then the two in-plane axes (a, b) and their half extents.
        var faces = new[]
        {
            (Vector3.up, Vector3.right, Vector3.forward, h.x, h.z, h.y),
            (Vector3.forward, Vector3.right, Vector3.up, h.x, h.y, h.z),
            (Vector3.back, Vector3.left, Vector3.up, h.x, h.y, h.z),
            (Vector3.right, Vector3.back, Vector3.up, h.z, h.y, h.x),
            (Vector3.left, Vector3.forward, Vector3.up, h.z, h.y, h.x),
        };
        foreach (var f in faces)
        {
            Vector3 n = f.Item1, a = f.Item2, b = f.Item3;
            float ea = f.Item4, eb = f.Item5, en = f.Item6;
            int bi = verts.Count;
            for (int k = 0; k < 4; k++)
            {
                float sa = (k & 1) == 0 ? -1f : 1f, sb = (k & 2) == 0 ? -1f : 1f;
                Vector3 lp = n * en + a * (sa * ea) + b * (sb * eb);
                verts.Add(centre + rot * lp);
                norms.Add(rot * n);
                // Grain direction: the box's longest horizontal (or vertical for posts) axis.
                float along = upright ? lp.y / Mathf.Max(0.01f, size.y) : lp.x / Mathf.Max(0.01f, size.x);
                float across = upright ? (Mathf.Abs(n.x) > 0.5f ? lp.z / size.z : lp.x / size.x) : (Mathf.Abs(n.z) > 0.5f ? lp.y / size.y : lp.z / size.z);
                if (Mathf.Abs(n.y) > 0.5f && upright) across = lp.x / size.x;
                uvs.Add(new Vector2(uOff + along * (upright ? size.y : size.x) * 0.35f, Mathf.Lerp(v0, v1, across + 0.5f)));
            }

            // Wind each quad so it faces along n.
            Vector3 c0 = rot * (a * -ea + b * -eb), c1 = rot * (a * ea + b * -eb), c2 = rot * (a * -ea + b * eb);
            // Unity's front face normal is Cross(b - a, c - a).
            bool alongN = Vector3.Dot(Vector3.Cross(c1 - c0, c2 - c0), rot * n) > 0f;
            if (alongN) tris.AddRange(new[] { bi, bi + 1, bi + 2, bi + 1, bi + 3, bi + 2 });
            else tris.AddRange(new[] { bi, bi + 2, bi + 1, bi + 1, bi + 2, bi + 3 });
        }
    }

    /// <summary>A rope tube along a polyline; texture repeats every ~0.25m along it.</summary>
    private static void AddTube(List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris,
                                List<Vector3> path, float radius, int sides)
    {
        int bi = verts.Count;
        float dist = 0f;
        for (int i = 0; i < path.Count; i++)
        {
            if (i > 0) dist += (path[i] - path[i - 1]).magnitude;
            Vector3 t = (path[Mathf.Min(i + 1, path.Count - 1)] - path[Mathf.Max(i - 1, 0)]).normalized;
            Vector3 refUp = Mathf.Abs(Vector3.Dot(t, Vector3.up)) > 0.95f ? Vector3.forward : Vector3.up;
            Vector3 x = Vector3.Cross(refUp, t).normalized;
            Vector3 y = Vector3.Cross(t, x);
            for (int s = 0; s <= sides; s++)
            {
                float a = s / (float)sides * Mathf.PI * 2f;
                Vector3 n = x * Mathf.Cos(a) + y * Mathf.Sin(a);
                verts.Add(path[i] + n * radius);
                norms.Add(n);
                uvs.Add(new Vector2(s / (float)sides, dist / 0.25f));
            }
        }

        int ring = sides + 1;
        for (int i = 0; i < path.Count - 1; i++)
        {
            for (int s = 0; s < sides; s++)
            {
                int a = bi + i * ring + s, b = a + ring;
                tris.AddRange(new[] { a, a + 1, b, a + 1, b + 1, b });
            }
        }
    }

    /// <summary>A rope lashing: a short fat ring around a post.</summary>
    private static void AddRing(List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris,
                                Vector3 centre, float ringRadius, float rope)
    {
        var path = new List<Vector3>();
        for (int k = 0; k <= 10; k++)
        {
            float a = k / 10f * Mathf.PI * 2f;
            path.Add(centre + new Vector3(Mathf.Cos(a) * ringRadius, (k / 10f - 0.5f) * 0.06f, Mathf.Sin(a) * ringRadius));
        }

        AddTube(verts, norms, uvs, tris, path, rope, 5);
    }

    private static void BuildCloudSea()
    {
        var root = new GameObject("Cloud Sea").transform;
        var rng = new System.Random(777);
        System.Func<float, float, float> U = (a, b) => a + (float)rng.NextDouble() * (b - a);
        var puffs = new List<Puff>();
        System.Action<Vector3, Vector3, float, int> Add = (c, sc, r, sub) =>
            puffs.Add(new Puff
            {
                C = c, S = sc, R = r, Sub = sub, Anim = 1f,
                NoiseOffset = new Vector3(U(0f, 100f), U(0f, 100f), U(0f, 100f)),
            });

        // Rolling cushions in concentric rings, growing with distance: fog hides the coarser far
        // detail, so far puffs are both bigger and lower-poly.
        for (float d = 0f; d < SeaRadius;)
        {
            float r = Mathf.Lerp(9f, 64f, Mathf.Pow(d / SeaRadius, 0.75f));
            float spacing = r * 1.3f;
            float ringD = d + spacing * 0.5f;
            int n = Mathf.Max(1, Mathf.FloorToInt(2f * Mathf.PI * ringD / spacing));
            float phase = U(0f, 1f);
            for (int j = 0; j < n; j++)
            {
                float th = (j + phase + U(-0.35f, 0.35f)) / n * Mathf.PI * 2f;
                float pd = ringD + U(-0.3f, 0.3f) * spacing;
                float rr = r * U(0.8f, 1.2f);
                float sy = U(0.38f, 0.52f);
                Add(SeaCentre + new Vector3(Mathf.Cos(th) * pd, SeaTop - rr * sy * U(0.55f, 0.95f), Mathf.Sin(th) * pd),
                    new Vector3(1f, sy, 1f), rr, pd < 150f ? 2 : 1);
            }

            d += spacing;
        }

        // Cumulus heads rising out of the sea.
        for (int i = 0; i < 45; i++)
        {
            float pd = Mathf.Sqrt(U(0.02f, 0.8f)) * SeaRadius;
            float th = U(0f, Mathf.PI * 2f);
            float rr = Mathf.Lerp(16f, 55f, pd / SeaRadius) * U(0.8f, 1.3f);
            Vector3 hc = SeaCentre + new Vector3(Mathf.Cos(th) * pd, SeaTop - rr * 0.2f + U(0f, rr * 0.35f), Mathf.Sin(th) * pd);
            // With the sea this close, a head could rise into an island: leave those out.
            bool blocked = false;
            foreach (var ob in SkyObstacles)
            {
                float dh = new Vector2(hc.x - ob.Key.x, hc.z - ob.Key.z).magnitude;
                if (dh < rr * 1.15f + ob.Value.x + 4f && hc.y + rr * 0.95f > ob.Value.y - 5f) { blocked = true; break; }
            }

            if (blocked) continue;
            Add(hc, new Vector3(1f, 0.8f, 1f), rr, pd < 230f ? 2 : 1);
        }

        // Towering cumulus on the horizon, washed out by fog.
        for (int i = 0; i < 30; i++)
        {
            float th = (i + U(-0.3f, 0.3f)) / 30f * Mathf.PI * 2f;
            float pd = U(560f, 760f);
            Vector3 b = SeaCentre + new Vector3(Mathf.Cos(th) * pd, SeaTop, Mathf.Sin(th) * pd);
            float s = U(0.7f, 1.3f);
            Add(b + new Vector3(0f, -10f, 0f), new Vector3(1f, 0.7f, 1f), 85f * s, 1);
            Add(b + new Vector3(U(-20f, 20f), 45f * s, U(-20f, 20f)), new Vector3(1f, 0.85f, 1f), 55f * s, 1);
            if (rng.NextDouble() < 0.6)
            {
                Add(b + new Vector3(U(-25f, 25f), 85f * s, U(-25f, 25f)), Vector3.one, 34f * s, 1);
            }
        }

        // Chunk into sectors x distance bands so each chunk frustum-culls on its own.
        const int Sectors = 12;
        float[] bands = { 230f, 480f, float.MaxValue };
        var settings = new CloudMeshSettings
        {
            NoiseAmp = 0.09f, AOScale = 7f, HeightAO = 0.78f, YMin = SeaTop - 40f, YMax = SeaTop + 10f, CullUnderside = true, Blend = 3.5f,
        };
        int chunks = 0;
        for (int band = 0; band < bands.Length; band++)
        {
            for (int sec = 0; sec < Sectors; sec++)
            {
                var emit = new List<Puff>();
                foreach (Puff p in puffs)
                {
                    Vector3 o = p.C - SeaCentre;
                    float pd = new Vector2(o.x, o.z).magnitude;
                    int pb = pd < bands[0] ? 0 : pd < bands[1] ? 1 : 2;
                    int ps = Mathf.Clamp((int)((Mathf.Atan2(o.z, o.x) + Mathf.PI) / (Mathf.PI * 2f) * Sectors), 0, Sectors - 1);
                    if (pb == band && ps == sec) emit.Add(p);
                }

                if (emit.Count == 0) continue;
                Vector3 centre = Vector3.zero;
                foreach (Puff p in emit) centre += p.C;
                centre /= emit.Count;
                string meshName = "CG_CloudSea_" + band + "_" + sec;
                UnityEngine.Mesh mesh = SaveAsset(BuildCloudMesh(meshName, emit, puffs, centre, settings), Dir + "/Meshes/" + meshName + ".asset");
                var go = CreateCloudObject("Sea " + band + "-" + sec, mesh, seaMat, centre, root, false, false, false);
                GameObjectUtility.SetStaticEditorFlags(go, 0);
                chunks++;
            }
        }

        // A flat sheet far under the puffs so a gap between them never shows the void.
        var floorMat = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { name = "CG_CloudFloor" };
        floorMat.SetColor("_BaseColor", new Color(0.86f, 0.85f, 0.94f));
        floorMat = SaveAsset(floorMat, Dir + "/Materials/CG_CloudFloor.mat");
        var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
        floor.name = "Cloud Floor";
        Object.DestroyImmediate(floor.GetComponent<Collider>());
        floor.transform.SetParent(root, false);
        floor.transform.position = SeaCentre + Vector3.up * (SeaTop - 55f);
        floor.transform.localScale = new Vector3(180f, 1f, 180f);
        var fr = floor.GetComponent<MeshRenderer>();
        fr.sharedMaterial = floorMat;
        fr.shadowCastingMode = ShadowCastingMode.Off;
        fr.receiveShadows = false;
    }

    private static void BuildDistantIslets(Transform root)
    {
        var holder = new GameObject("Distant Islets").transform;
        holder.SetParent(root, false);
        Vector3[] pos =
        {
            new Vector3(-110f, 12f, 150f), new Vector3(125f, 22f, 190f), new Vector3(-55f, 32f, 265f), new Vector3(205f, -6f, 120f),
            new Vector3(-190f, 2f, 80f), new Vector3(60f, 42f, 330f), new Vector3(-265f, 20f, 235f),
        };
        float[] radius = { 8f, 9f, 7f, 8f, 6f, 9f, 7f };
        string[] trees = { "Tree_04_c", "Tree_02_b", "Tree_04_e", "Tree_03_b", "Tree_02_d", "Tree_04_a", "Tree_03_d" };
        Material[] leaves = { leafPink, leafGold, leafGreen, leafPeach, leafSage, leafPink, leafGold };

        for (int i = 0; i < pos.Length; i++)
        {
            var isl = new Island("Islet " + (i + 1), pos[i], radius[i], radius[i] * 0.9f, 500 + i, 0);
            SculptIsland(isl);
            SkyObstacles.Add(new KeyValuePair<Vector3, Vector2>(pos[i], new Vector2(radius[i] * 1.3f, pos[i].y - radius[i] * 0.9f - 1.5f)));
            var settings = new CloudMeshSettings
            {
                NoiseAmp = IslandNoiseAmp, AOScale = radius[i] * 0.1f, HeightAO = 0.68f, YMin = -isl.Depth, YMax = 1f, Blend = radius[i] * 0.075f,
            };
            UnityEngine.Mesh mesh = SaveAsset(BuildCloudMesh("CG_Cloud_Islet" + (i + 1), isl.Puffs, isl.Puffs, Vector3.zero, settings),
                Dir + "/Meshes/CG_Cloud_Islet" + (i + 1) + ".asset");
            var go = CreateCloudObject("Cloud_Islet " + (i + 1), mesh, farMat, pos[i], holder, false, false, false);

            PlaceTree(isl, go.transform, trees[i], Vector2.zero, 1.5f, i * 77f, leaves[i], false);
            if (i == 1 || i == 4)
            {
                BuildWaterfall(go.transform, isl, -1.9f + i * 0.4f, 1.4f, 40f, 900 + i);
            }

            foreach (Renderer r in go.GetComponentsInChildren<Renderer>())
            {
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.receiveShadows = false;
            }
        }
    }

    // ==========================================================================================
    // Island dressing
    // ==========================================================================================

    private static readonly string[] Lavender = { "Flower_Purple", "FlowerMeadow_Purple", "FlowerMeadow_BluePurple", "Flower_Purple" };
    private static readonly string[] PinkFlowers = { "Flower_Pink", "FlowerMeadow_Pink", "FlowerMeadow_RedPink", "FlowerMeadow_PurpleRedPink" };
    private static readonly string[] WhiteFlowers = { "Flower_White", "FlowerMeadow_White", "Flower_White" };
    private static readonly string[] GoldFlowers = { "Flower_Yellow", "Flower_Orange", "FlowerMeadow_Orange", "Flower_Yellow" };
    private static readonly string[] Tufts = { "Grass_01", "Grass_02", "Grass_03", "Grass_01", "Plant_03", "Plant_05" };

    // Camera-facing bearings are computed per island, so "front" always faces the hero view.
    private static float FrontBearing(Island isl)
    {
        Vector3 d = CameraPosition - isl.Centre;
        return Mathf.Atan2(d.z, d.x);
    }

    private static void DressBlossomIsle(Island isl)
    {
        Transform t = GameObject.Find(isl.Name).transform;
        float front = FrontBearing(isl);
        var rng = new System.Random(1);
        var trees = new List<Vector2>
        {
            PlaceTree(isl, t, "Tree_01_a", new Vector2(-5f, 6f), 1.15f, 200f, leafPink, true),
            PlaceTree(isl, t, "Tree_04_a", new Vector2(8f, 9f), 1.25f, 40f, leafPeach, true),
            PlaceTree(isl, t, "Tree_02_b", new Vector2(-11f, -2f), 1.0f, 150f, leafGreen, false),
            PlaceTree(isl, t, "Tree_03_d", new Vector2(-6f, 11f), 0.95f, 300f, leafGold, false),
            PlaceTree(isl, t, "Tree_04_c", new Vector2(-1f, -10f), 0.8f, 80f, leafPink, false),
        };
        // Sitting area on the level meadow, looking out past the front rim over the sea of cloud.
        float seatBearing = front + 0.35f;
        Vector2 seat = new Vector2(Mathf.Cos(seatBearing), Mathf.Sin(seatBearing)) * (isl.Rim(seatBearing) * 0.42f);
        BuildSittingArea(isl, t, seat, seatBearing);
        ScatterFlora(isl, t, rng, trees, new[] { Lavender, Lavender, PinkFlowers, WhiteFlowers, Lavender, PinkFlowers }, 15, 10,
            new Vector3(seat.x, seat.y, 4.2f), 0.9f);
        PlantShrubs(isl, t, rng, trees, 16, 16, 6, new[] { leafGreen, leafSage, leafPink }, new Vector3(seat.x, seat.y, 4.2f));
        HangVines(isl, t, rng, front, 34, 1.6f);
        BuildWaterfall(t, isl, front - 0.55f, 2.6f, 62f, 21);
        BuildWaterfall(t, isl, front + 1.25f, 1.6f, 58f, 22);
        CladIvy(isl, t, front, 3.4f, 22, 9, 1.9f, front - 0.55f, front + 1.25f);
    }

    private static void DressGroveIsle(Island isl)
    {
        Transform t = GameObject.Find(isl.Name).transform;
        float front = FrontBearing(isl);
        var rng = new System.Random(2);
        var trees = new List<Vector2>
        {
            PlaceTree(isl, t, "Tree_04_e", new Vector2(-1f, 2f), 1.6f, 120f, leafPink, true),
            PlaceTree(isl, t, "Tree_03_a", new Vector2(-9f, -2f), 1.8f, 10f, leafGreen, true),
            PlaceTree(isl, t, "Tree_02_c", new Vector2(7f, -2f), 1.5f, 260f, leafGold, true),
            PlaceTree(isl, t, "Tree_04_c", new Vector2(5f, 8f), 1.2f, 30f, leafPeach, false),
            PlaceTree(isl, t, "Tree_02_d", new Vector2(-6f, 8f), 1.1f, 200f, leafSage, false),
        };
        ScatterFlora(isl, t, rng, trees, new[] { PinkFlowers, GoldFlowers, Lavender, WhiteFlowers }, 11, 8, null, 0.9f);
        PlantShrubs(isl, t, rng, trees, 13, 12, 4, new[] { leafGreen, leafSage, leafGold });
        HangVines(isl, t, rng, front, 24, 1.4f);
        BuildWaterfall(t, isl, front - 1.1f, 2.0f, 66f, 23);
        CladIvy(isl, t, front, 3.4f, 18, 8, 1.7f, front - 1.1f);
    }

    private static void DressSpringIsle(Island isl)
    {
        Transform t = GameObject.Find(isl.Name).transform;
        float front = FrontBearing(isl);
        var rng = new System.Random(3);
        var trees = new List<Vector2>
        {
            PlaceTree(isl, t, "Tree_01_c", new Vector2(3f, 4f), 1.0f, 300f, leafGreen, true),
            PlaceTree(isl, t, "Tree_04_c", new Vector2(-3f, 6f), 1.05f, 120f, leafPink, false),
            PlaceTree(isl, t, "Tree_02_b", new Vector2(6f, -4f), 0.85f, 240f, leafGold, false),
        };
        ScatterFlora(isl, t, rng, trees, new[] { GoldFlowers, PinkFlowers, WhiteFlowers, Lavender }, 11, 8, null, 0.9f);
        PlantShrubs(isl, t, rng, trees, 12, 10, 4, new[] { leafGreen, leafSage, leafPeach });
        HangVines(isl, t, rng, front, 28, 1.6f);
        BuildWaterfall(t, isl, front + 0.35f, 2.2f, 62f, 24);
        CladIvy(isl, t, front, 3.4f, 16, 7, 1.6f, front + 0.35f);
    }

    private static void DressLilyIsle(Island isl)
    {
        Transform t = GameObject.Find(isl.Name).transform;
        float front = FrontBearing(isl);
        var rng = new System.Random(4);
        var trees = new List<Vector2>
        {
            PlaceTree(isl, t, "Tree_02_d", new Vector2(1.5f, 2.5f), 0.75f, 60f, leafPink, false),
        };
        ScatterFlora(isl, t, rng, trees, new[] { Lavender, PinkFlowers, Lavender, GoldFlowers, PinkFlowers }, 9, 5, null, 0.9f);
        PlantShrubs(isl, t, rng, trees, 8, 6, 2, new[] { leafGreen, leafPink });
        HangVines(isl, t, rng, front, 18, 1.1f);
        CladIvy(isl, t, front, 3.6f, 12, 6, 1.2f);
    }

    private const string BenchDir = "Assets/3D Assets/Jannah Garden Assets/_Optimized_Unity/Azure_Mosaic_Bench/";

    /// <summary>
    /// Two mosaic benches in a shallow arc at local <paramref name="centre"/>, both facing outward
    /// along <paramref name="bearing"/>, with a little lavender at either end. The bench is the
    /// project's optimized asset: LOD0 20k / LOD1 7k / LOD2 2.5k tris with mobile OmniShade
    /// materials. Box colliders, not mesh colliders.
    /// </summary>
    private static void BuildSittingArea(Island isl, Transform parent, Vector2 centre, float bearing)
    {
        var area = new GameObject("Sitting Area").transform;
        area.SetParent(parent, false);
        var outward = new Vector3(Mathf.Cos(bearing), 0f, Mathf.Sin(bearing));
        var tangent = new Vector3(-outward.z, 0f, outward.x);
        Vector3 c = new Vector3(isl.Centre.x + centre.x, 0f, isl.Centre.z + centre.y);
        Vector3 focus = c + outward * 7f;

        var mats = new[]
        {
            AssetDatabase.LoadAssetAtPath<Material>(BenchDir + "Azure_Mosaic_Bench_LOD0.mat"),
            AssetDatabase.LoadAssetAtPath<Material>(BenchDir + "Azure_Mosaic_Bench_LOD1.mat"),
            AssetDatabase.LoadAssetAtPath<Material>(BenchDir + "Azure_Mosaic_Bench_LOD2.mat"),
        };

        for (int k = -1; k <= 1; k += 2)
        {
            Vector3 p = c + tangent * (1.15f * k);
            Vector3 look = focus - p;
            float yaw = Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg;
            Quaternion rot = Quaternion.Euler(0f, yaw, 0f);

            // Rest on the lowest point under the footprint, legs sunk a touch into the cloud.
            float y = float.MaxValue;
            for (int cx = -1; cx <= 1; cx += 2)
            {
                for (int cz = -1; cz <= 1; cz += 2)
                {
                    Vector3 corner = p + rot * new Vector3(0.9f * cx, 0f, 0.4f * cz);
                    y = Mathf.Min(y, isl.Surface(corner.x, corner.z));
                }
            }

            GameObject bench = Place(BenchDir + "Azure_Mosaic_Bench.fbx", area, new Vector3(p.x, y - 0.04f, p.z), yaw, 1f);
            if (bench == null) return;
            bench.name = "Bench " + (k < 0 ? "L" : "R");
            foreach (Renderer r in bench.GetComponentsInChildren<Renderer>())
            {
                for (int l = 0; l < mats.Length; l++)
                {
                    if (mats[l] != null && r.name.EndsWith("_LOD" + l)) r.sharedMaterial = mats[l];
                }

                r.lightProbeUsage = LightProbeUsage.Off;
                r.reflectionProbeUsage = ReflectionProbeUsage.Off;
                // Only the full-detail bench casts a shadow; the lower LODs are too far to need one.
                r.shadowCastingMode = r.name.EndsWith("_LOD0") ? ShadowCastingMode.On : ShadowCastingMode.Off;
            }

            var seatBox = bench.AddComponent<BoxCollider>();
            seatBox.center = new Vector3(0f, 0.25f, 0.02f);
            seatBox.size = new Vector3(1.86f, 0.5f, 0.8f);
            var backBox = bench.AddComponent<BoxCollider>();
            backBox.center = new Vector3(0f, 0.8f, -0.32f);
            backBox.size = new Vector3(1.86f, 0.62f, 0.16f);

            // Lavender tucked in at the outer end of each bench.
            for (int f = 0; f < 2; f++)
            {
                // The bench's local +x points along -tangent, so the outer end is at x = -k.
                Vector3 fp = p + rot * new Vector3(-k * (1.35f + f * 0.45f), 0f, -0.15f - f * 0.35f);
                float fy = isl.Surface(fp.x, fp.z);
                Place(IFN + Lavender[f % Lavender.Length] + ".prefab", area, new Vector3(fp.x, fy - 0.06f, fp.z), yaw + f * 70f, 2.2f + f * 0.4f);
            }
        }

        foreach (Renderer r in area.GetComponentsInChildren<Renderer>())
        {
            if (!r.name.StartsWith("Azure_Mosaic_Bench")) r.shadowCastingMode = ShadowCastingMode.Off;
        }
    }

    /// <summary>Places a recoloured SNB tree rooted in the cloud; returns its local XZ.</summary>
    private static Vector2 PlaceTree(Island isl, Transform parent, string prefab, Vector2 local, float scale, float yaw,
                                     Material leaves, bool hero)
    {
        float x = isl.Centre.x + local.x, z = isl.Centre.z + local.y;
        float y = isl.Surface(x, z);
        // Sit on the lowest point under the root flare so no root hangs in the air.
        for (int k = 0; k < 6; k++)
        {
            float a = k * Mathf.PI / 3f;
            y = Mathf.Min(y, isl.Surface(x + Mathf.Cos(a) * 1.2f * scale, z + Mathf.Sin(a) * 1.2f * scale));
        }

        GameObject tree = Place(SNBTrees + prefab + "_LOD.prefab", parent, new Vector3(x, y - 0.35f, z), yaw, scale);
        if (tree == null) return local;
        tree.name = prefab + (hero ? " (hero)" : "");

        foreach (Renderer r in tree.GetComponentsInChildren<Renderer>(true))
        {
            Material[] mats = r.sharedMaterials;
            for (int i = 0; i < mats.Length; i++)
            {
                if (mats[i] == null) continue;
                if (mats[i].name.StartsWith("M_SNB_Vegetation")) mats[i] = leaves;
                else if (mats[i].name.StartsWith("M_SNB_Trees")) mats[i] = barkPale;
            }

            r.sharedMaterials = mats;
        }

        if (hero)
        {
            // Focal trees: hold full detail until genuinely small on screen (the Mobile tier's
            // LOD bias otherwise drops them to the blocky LOD1 canopy from the hero camera).
            var lodGroup = tree.GetComponent<LODGroup>();
            if (lodGroup != null)
            {
                LOD[] lods = lodGroup.GetLODs();
                float[] heights = { 0.05f, 0.015f, 0.002f };
                for (int i = 0; i < lods.Length && i < heights.Length; i++) lods[i].screenRelativeTransitionHeight = heights[i];
                lodGroup.SetLODs(lods);
            }
        }

        return local;
    }

    private static bool TopPoint(Island isl, Vector2 local, float minUp, out Vector3 world)
    {
        float x = isl.Centre.x + local.x, z = isl.Centre.z + local.y;
        float y = isl.Surface(x, z);
        world = new Vector3(x, y, z);
        if (y < isl.Centre.y - 3f) return false;
        return isl.SurfaceNormal(x, z).y >= minUp;
    }

    private static void ScatterFlora(Island isl, Transform parent, System.Random rng, List<Vector2> trees,
                                     string[][] palettes, int flowerPatches, int grassPatches, Vector3? keepClear = null,
                                     float meadow = 0f)
    {
        // keepClear: (local x, local z, radius) of an area left open, such as a sitting area.
        Transform dress = new GameObject("Dressing").transform;
        dress.SetParent(parent, false);
        System.Func<float> rand = () => (float)rng.NextDouble();
        System.Func<float, float, Vector2> randomTop = (minE, maxE) =>
        {
            float th = rand() * Mathf.PI * 2f;
            float e = Mathf.Sqrt(Mathf.Lerp(minE * minE, maxE * maxE, rand()));
            return new Vector2(Mathf.Cos(th), Mathf.Sin(th)) * (isl.Rim(th) * e);
        };
        System.Func<Vector2, bool> clearOfTrees = p =>
        {
            foreach (Vector2 tr in trees) if ((p - tr).magnitude < 2.2f) return false;
            if (keepClear.HasValue && (p - new Vector2(keepClear.Value.x, keepClear.Value.y)).magnitude < keepClear.Value.z) return false;
            return !InClearZone(isl.Centre.x + p.x, isl.Centre.z + p.y);
        };

        // Grass around each trunk, so a tree grows out of a little meadow rather than bare cloud.
        foreach (Vector2 tr in trees)
        {
            for (int k = 0; k < 14; k++)
            {
                float a = rand() * Mathf.PI * 2f;
                Vector2 p = tr + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (1.6f + rand() * 2.6f);
                if (keepClear.HasValue && (p - new Vector2(keepClear.Value.x, keepClear.Value.y)).magnitude < keepClear.Value.z) continue;
                if (InClearZone(isl.Centre.x + p.x, isl.Centre.z + p.y)) continue;
                if (!TopPoint(isl, p, 0.75f, out Vector3 w)) continue;
                Place(IFN + Tufts[rng.Next(Tufts.Length)] + ".prefab", dress, w + Vector3.down * 0.08f, rand() * 360f, 1.0f + rand() * 0.6f);
            }
        }

        // Grass patches.
        for (int g = 0; g < grassPatches; g++)
        {
            Vector2 c = randomTop(0.1f, 0.85f);
            for (int k = 0; k < 9; k++)
            {
                float a = rand() * Mathf.PI * 2f;
                Vector2 p = c + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (rand() * 2.2f);
                if (!clearOfTrees(p) || !TopPoint(isl, p, 0.75f, out Vector3 w)) continue;
                Place(IFN + Tufts[rng.Next(Tufts.Length)] + ".prefab", dress, w + Vector3.down * 0.08f, rand() * 360f, 0.9f + rand() * 0.6f);
            }
        }

        // Flower drifts, one colour family each, mostly toward the rim where they read against sky.
        for (int f = 0; f < flowerPatches; f++)
        {
            string[] palette = palettes[f % palettes.Length];
            Vector2 c = randomTop(0.35f, 0.92f);
            int count = 6 + rng.Next(5);
            for (int k = 0, tries = 0; k < count && tries < 40; tries++)
            {
                float a = rand() * Mathf.PI * 2f;
                Vector2 p = c + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (Mathf.Sqrt(rand()) * 2.4f);
                if (!clearOfTrees(p) || !TopPoint(isl, p, 0.65f, out Vector3 w)) continue;
                string name = palette[rng.Next(palette.Length)];
                float scale = name.StartsWith("FlowerMeadow") ? 2.4f + rand() * 0.8f : 2.3f + rand() * 1.0f;
                Place(IFN + name + ".prefab", dress, w + Vector3.down * 0.06f, rand() * 360f, scale);
                if (rand() < 0.35f)
                {
                    Place(IFN + Tufts[rng.Next(3)] + ".prefab", dress, w + Vector3.down * 0.08f, rand() * 360f, 0.9f + rand() * 0.4f);
                }

                k++;
            }

            if (TopPoint(isl, c, 0.6f, out Vector3 patch)) FlowerSpots.Add(new KeyValuePair<Island, Vector3>(isl, patch));
        }

        if (meadow > 0f) SowMeadow(isl, dress, trees, keepClear, meadow);

        foreach (Renderer r in dress.GetComponentsInChildren<Renderer>())
        {
            r.shadowCastingMode = ShadowCastingMode.Off;
        }
    }

    /// <summary>
    /// A grass meadow over the island top: a jittered grid of tufts masked by Perlin noise, so the
    /// grass grows in broad drifts with cloud showing between them, thinning toward the rim. It
    /// uses its own random stream so the flower and tree layout is unchanged. (Not a lawn mesh:
    /// the user rejected a green ground layer draped over the cloud.) The tufts end up GPU
    /// instanced by InstanceDressing.
    /// </summary>
    private static void SowMeadow(Island isl, Transform dress, List<Vector2> trees, Vector3? keepClear, float density)
    {
        var rng = new System.Random(isl.Seed * 7 + 3);
        System.Func<float> rand = () => (float)rng.NextDouble();
        float ox = rand() * 100f, oz = rand() * 100f;
        const float step = 1.1f;
        float span = isl.R * 1.2f;
        for (float gx = -span; gx <= span; gx += step)
        {
            for (float gz = -span; gz <= span; gz += step)
            {
                var p = new Vector2(gx + (rand() - 0.5f) * step * 0.9f, gz + (rand() - 0.5f) * step * 0.9f);
                float e = p.magnitude / isl.Rim(Mathf.Atan2(p.y, p.x));
                if (e > 0.96f) continue;
                // Perlin is ~0.2-0.8; a higher density lowers the bar. The outer lip keeps a little
                // more cloud showing, so the grass meets the ivy without a hard green edge.
                float bar = 0.62f - density * 0.4f + Mathf.Clamp01((e - 0.72f) / 0.24f) * 0.2f;
                if (Mathf.PerlinNoise(ox + p.x * 0.11f, oz + p.y * 0.11f) < bar) continue;
                bool blocked = false;
                foreach (Vector2 tr in trees) if ((p - tr).magnitude < 1.3f) { blocked = true; break; }
                if (blocked) continue;
                if (keepClear.HasValue && (p - new Vector2(keepClear.Value.x, keepClear.Value.y)).magnitude < keepClear.Value.z) continue;
                if (InClearZone(isl.Centre.x + p.x, isl.Centre.z + p.y)) continue;
                // The rounded lip slopes; tufts may sit on it, but not on the side wall.
                if (!TopPoint(isl, p, e > 0.82f ? 0.55f : 0.75f, out Vector3 w)) continue;
                // Mostly the leafy grass clumps; the odd small plant for texture.
                string tuft = rand() < 0.9f ? Tufts[rng.Next(4)] : Tufts[4 + rng.Next(2)];
                Place(IFN + tuft + ".prefab", dress, w + Vector3.down * 0.08f, rand() * 360f, 0.85f + rand() * 0.55f);
            }
        }
    }

    // ------------------------------------------------------------------------------------------
    // Ivy clinging to the cloud sides
    // ------------------------------------------------------------------------------------------

    private const string TSIPlants = "Assets/Packs and Plugins/ToonScapes/Spring Isles/Prefabs/Vegetation/Plants & Flowers/";
    private static readonly string[] IvyPieces = { "TSI_Ivy_03A", "TSI_Ivy_04A", "TSI_Ivy_05A", "TSI_Ivy_04A" };
    private static Material ivyMat;
    private static Dictionary<string, IvySource> ivySources;

    /// <summary>A ToonScapes ivy drape read into arrays, with its curtain frame worked out.</summary>
    private class IvySource
    {
        public Vector3[] V, N;
        public Vector4[] T;
        public Color32[] C;
        public List<Vector4>[] UV;
        public int[] Tri;
        /// <summary>xz centroid; y = top of the piece.</summary>
        public Vector3 Origin;
        /// <summary>Horizontal axis pointing away from the wall the piece hangs on.</summary>
        public Vector3 Out;
        public float OutMin;
    }

    private static IvySource LoadIvy(string prefab, int lod)
    {
        string key = prefab + "_" + lod;
        if (ivySources.TryGetValue(key, out IvySource cached)) return cached;
        ivySources[key] = null;
        var go = AssetDatabase.LoadAssetAtPath<GameObject>(TSIPlants + prefab + ".prefab");
        if (go == null) return null;
        MeshFilter mf = null;
        foreach (MeshFilter f in go.GetComponentsInChildren<MeshFilter>(true))
        {
            if (f.name.EndsWith("_LOD" + lod)) mf = f;
        }

        if (mf == null || mf.sharedMesh == null) return null;
        UnityEngine.Mesh m = mf.sharedMesh;
        var src = new IvySource
        {
            V = m.vertices, N = m.normals, T = m.tangents, C = m.colors32, Tri = m.triangles,
            UV = new List<Vector4>[4],
        };
        for (int ch = 0; ch < 4; ch++)
        {
            src.UV[ch] = new List<Vector4>();
            m.GetUVs(ch, src.UV[ch]);
        }

        // The curtain's plane: principal horizontal axis of all vertices (PCA in xz). Its normal
        // points away from the wall; the part lying over the wall top marks the inside.
        float mx = 0f, mz = 0f, top = float.MinValue;
        foreach (Vector3 v in src.V) { mx += v.x; mz += v.z; top = Mathf.Max(top, v.y); }
        mx /= src.V.Length;
        mz /= src.V.Length;
        float sxx = 0f, szz = 0f, sxz = 0f;
        foreach (Vector3 v in src.V)
        {
            float dx = v.x - mx, dz = v.z - mz;
            sxx += dx * dx; szz += dz * dz; sxz += dx * dz;
        }

        float tr = sxx + szz, det = sxx * szz - sxz * sxz;
        float l1 = tr * 0.5f + Mathf.Sqrt(Mathf.Max(0f, tr * tr * 0.25f - det));
        Vector2 along = Mathf.Abs(sxz) > 1e-6f ? new Vector2(l1 - szz, sxz).normalized : (sxx >= szz ? Vector2.right : Vector2.up);
        var outward = new Vector3(-along.y, 0f, along.x);
        Vector3 topMean = Vector3.zero;
        int topCount = 0;
        foreach (Vector3 v in src.V)
        {
            if (v.y > top - 0.4f) { topMean += new Vector3(v.x - mx, 0f, v.z - mz); topCount++; }
        }

        if (topCount > 0 && Vector3.Dot(topMean / topCount, outward) > 0f) outward = -outward;
        src.Origin = new Vector3(mx, top, mz);
        src.Out = outward;
        src.OutMin = float.MaxValue;
        foreach (Vector3 v in src.V) src.OutMin = Mathf.Min(src.OutMin, Vector3.Dot(v - src.Origin, outward));
        ivySources[key] = src;
        return src;
    }

    private static Material IvyMaterial()
    {
        if (ivyMat != null) return ivyMat;
        var source = AssetDatabase.LoadAssetAtPath<GameObject>(TSIPlants + "TSI_Ivy_04A.prefab");
        Renderer r = source != null ? source.GetComponentInChildren<Renderer>() : null;
        if (r == null || r.sharedMaterial == null) return null;
        var m = new Material(r.sharedMaterial) { name = "CG_Ivy" };
        // The drapes are baked into one shrink-wrapped mesh per island, so object space is the
        // island's, not the plant's: wind would sway whole sheets. Ivy clings; keep it still.
        if (m.HasProperty("_EnableWind")) m.SetFloat("_EnableWind", 0f);
        m.DisableKeyword("_ENABLEWIND_ON");
        m.DisableKeyword("_WIND_ON");
        m.DisableKeyword("_GRASSDISTANCEFADEENABLE_ON");
        m.enableInstancing = false;
        ivyMat = SaveAsset(m, Dir + "/Materials/CG_Ivy.mat");
        return ivyMat;
    }

    /// <summary>
    /// Ivy clinging to the cloud's sides so less bare white shows: ToonScapes ivy drapes placed
    /// around the island (densest on the camera side, in a rim tier and a lower tier), then
    /// shrink-wrapped onto the real cloud surface: each vertex is pushed along the drape's
    /// outward axis onto the island's MeshCollider and lifted off it by its original leaf depth,
    /// so the ivy follows every billow instead of hanging through air. All drapes of an island
    /// are one mesh (one renderer); back-side drapes use the lighter LOD1 source.
    /// <paramref name="avoid"/> are bearings (waterfalls) to leave uncovered.
    /// </summary>
    private static void CladIvy(Island isl, Transform parent, float front, float arc, int frontCount, int backCount,
                                float scale, params float[] avoid)
    {
        Material mat = IvyMaterial();
        if (mat == null || isl.Collider == null) return;
        if (ivySources == null) ivySources = new Dictionary<string, IvySource>();
        var rng = new System.Random(isl.Seed * 13 + 5);
        System.Func<float, float, float> U = (a, b) => a + (float)rng.NextDouble() * (b - a);

        var verts = new List<Vector3>();
        var norms = new List<Vector3>();
        var tans = new List<Vector4>();
        var cols = new List<Color32>();
        var uvs = new[] { new List<Vector4>(), new List<Vector4>(), new List<Vector4>(), new List<Vector4>() };
        var tris = new List<int>();
        int pieces = 0;

        // (bearing, tier, lod) for every drape.
        var plan = new List<Vector3>();
        int midCount = Mathf.RoundToInt(frontCount * 0.65f);
        for (int i = 0; i < frontCount; i++) plan.Add(new Vector3(front + ((i + U(0.2f, 0.8f)) / frontCount - 0.5f) * arc, 0f, 0f));
        for (int i = 0; i < midCount; i++) plan.Add(new Vector3(front + ((i + U(0.1f, 0.9f)) / midCount - 0.5f) * arc * 0.9f, 1f, 0f));
        float backArc = Mathf.PI * 2f - arc;
        for (int i = 0; i < backCount; i++) plan.Add(new Vector3(front + arc * 0.5f + (i + U(0.2f, 0.8f)) / backCount * backArc, 0f, 1f));

        foreach (Vector3 job in plan)
        {
            float th = job.x;
            float s = scale * U(0.8f, 1.2f) * (job.y > 0f ? 0.9f : 1f);
            bool blocked = false;
            foreach (float a in avoid)
            {
                if (Mathf.Abs(Mathf.DeltaAngle(th * Mathf.Rad2Deg, a * Mathf.Rad2Deg)) * Mathf.Deg2Rad * isl.R < 1.4f * s + 1.6f) blocked = true;
            }

            if (blocked) continue;
            IvySource src = LoadIvy(IvyPieces[rng.Next(IvyPieces.Length)], job.z > 0f ? 1 : 0);
            if (src == null) continue;

            var dir = new Vector3(Mathf.Cos(th), 0f, Mathf.Sin(th));
            float rimR = isl.Rim(th);
            float crest = isl.Surface(isl.Centre.x + dir.x * rimR * 0.88f, isl.Centre.z + dir.z * rimR * 0.88f);
            if (crest <= float.MinValue) continue;
            float anchorY = job.y > 0f ? crest - isl.Depth * U(0.3f, 0.45f) : crest - 0.25f * s;
            var probe = new Ray(new Vector3(isl.Centre.x, anchorY, isl.Centre.z) + dir * (isl.R * 3f), -dir);
            if (!isl.Collider.Raycast(probe, out RaycastHit anchor, isl.R * 3f)) continue;

            Vector3 outW = new Vector3(anchor.normal.x, 0f, anchor.normal.z);
            outW = outW.sqrMagnitude > 0.01f ? (outW.normalized + dir).normalized : dir;
            outW = Quaternion.AngleAxis(U(-15f, 15f), Vector3.up) * outW;
            Quaternion q = Quaternion.LookRotation(outW, Vector3.up) * Quaternion.Inverse(Quaternion.LookRotation(src.Out, Vector3.up));

            int n = src.V.Length;
            var placed = new Vector3[n];
            var ok = new bool[n];
            for (int v = 0; v < n; v++)
            {
                Vector3 lv = src.V[v] - src.Origin;
                Vector3 guess = anchor.point + q * (lv * s);
                var ray = new Ray(guess + outW * (isl.R * 2f), -outW);
                if (!isl.Collider.Raycast(ray, out RaycastHit h, isl.R * 4f)) continue;
                float depth = Vector3.Dot(lv, src.Out) - src.OutMin;
                placed[v] = h.point + h.normal * (0.32f + depth * s * 0.4f);
                ok[v] = true;
            }

            int baseIndex = verts.Count;
            var remap = new int[n];
            for (int v = 0; v < n; v++) remap[v] = -1;
            int before = tris.Count;
            for (int t = 0; t < src.Tri.Length; t += 3)
            {
                int i0 = src.Tri[t], i1 = src.Tri[t + 1], i2 = src.Tri[t + 2];
                if (!ok[i0] || !ok[i1] || !ok[i2]) continue;
                // Drop triangles the wrap tore open (a leaf spanning a deep crease).
                bool torn = false;
                for (int k = 0; k < 3; k++)
                {
                    int a = src.Tri[t + k], b = src.Tri[t + (k + 1) % 3];
                    float l0 = (src.V[a] - src.V[b]).magnitude * s;
                    if ((placed[a] - placed[b]).magnitude > l0 * 2.2f + 0.5f) torn = true;
                }

                if (torn) continue;
                foreach (int idx in new[] { i0, i1, i2 })
                {
                    if (remap[idx] < 0)
                    {
                        remap[idx] = verts.Count;
                        verts.Add(placed[idx]);
                        norms.Add(src.N.Length == n ? q * src.N[idx] : outW);
                        Vector4 tg = src.T.Length == n ? src.T[idx] : new Vector4(1f, 0f, 0f, 1f);
                        Vector3 tr = q * new Vector3(tg.x, tg.y, tg.z);
                        tans.Add(new Vector4(tr.x, tr.y, tr.z, tg.w));
                        cols.Add(src.C.Length == n ? src.C[idx] : new Color32(255, 255, 255, 255));
                        for (int ch = 0; ch < 4; ch++) uvs[ch].Add(src.UV[ch].Count == n ? src.UV[ch][idx] : Vector4.zero);
                    }

                    tris.Add(remap[idx]);
                }
            }

            if (tris.Count > before) pieces++;
        }

        if (tris.Count == 0) return;
        var mesh = new UnityEngine.Mesh { name = "CG_Ivy_" + isl.Name };
        if (verts.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        mesh.SetVertices(verts);
        mesh.SetNormals(norms);
        mesh.SetTangents(tans);
        mesh.SetColors(cols);
        for (int ch = 0; ch < 4; ch++)
        {
            bool used = false;
            foreach (Vector4 uv in uvs[ch]) if (uv != Vector4.zero) { used = true; break; }
            if (used) mesh.SetUVs(ch, uvs[ch]);
        }

        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        mesh = SaveAsset(mesh, Dir + "/Meshes/CG_Ivy_" + isl.Name.Replace(' ', '_') + ".asset");

        var go = new GameObject("Ivy");
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.lightProbeUsage = LightProbeUsage.Off;
        mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
        Debug.Log("[Cloud Garden] Ivy on " + isl.Name + ": " + pieces + " drapes, " + tris.Count / 3 + " tris");
    }

    /// <summary>
    /// The grass and flower dressing (thousands of tiny renderers once the meadows are in) is
    /// baked into one GPU-instanced InstancedSceneryRenderer; the source GameObjects are removed.
    /// </summary>
    private static void InstanceDressing(Transform islandsRoot)
    {
        var sources = new List<Transform>();
        foreach (Transform t in islandsRoot.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == "Dressing") sources.Add(t);
        }

        var collector = new InstancedSceneryBaker.Collector();
        foreach (Transform s in sources) collector.AddHierarchy(s, null, r => false);
        InstancedSceneryData data = collector.BuildData(Dir + "/CG_Dressing_Instanced.asset");

        var holder = new GameObject("Garden Dressing (GPU Instanced)");
        holder.transform.SetParent(islandsRoot, false);
        int colliders = 0;
        foreach (Transform s in sources)
        {
            colliders += InstancedSceneryBaker.CopyColliders(s, holder.transform);
            Object.DestroyImmediate(s.gameObject);
        }

        var renderer = holder.AddComponent<InstancedSceneryRenderer>();
        renderer.data = data;
        // The hero view looks at the islands from 40-100 m: keep the grass drawn that far.
        renderer.minCullDistance = 150f;
        renderer.cullPerMetre = 60f;
        renderer.minShadowCasterSize = 1000f;
        // OnEnable ran when the component was added, before it had data.
        renderer.Load();
        Debug.Log("[Cloud Garden] Dressing instanced: " + collector.SourceRenderers + " renderers -> " +
                  data.batches.Length + " batches, " + colliders + " colliders kept");
    }

    private const string SNBVeg = "Assets/Packs and Plugins/StylizedNatureBundle/Prefabs/Vegetation/";
    private static readonly string[] SnbBushes = { "Bush_01_a", "Bush_01_c", "Bush_01_e", "Bush_02_a", "Bush_02_c", "Bush_02_e" };
    private static readonly string[] SnbFerns = { "Plant_01", "Plant_04_a", "Plant_04_c", "Plant_02_a", "Plant_02_b" };
    private static readonly string[] SnbBlooms = { "Flower_11_LOD", "Flower_13_LOD", "Flower_15_LOD", "Flower_16_LOD" };

    /// <summary>
    /// Shrubs, ferns and blooms: a hedge of bushes around the rim (so each island top reads as an
    /// enclosed garden), fern clumps at the tree feet and between the bushes, and taller flowering
    /// plants. SNB leafy meshes take the pastel leaf tints; the SNB flowers keep their own colours.
    /// </summary>
    private static void PlantShrubs(Island isl, Transform parent, System.Random rng, List<Vector2> trees,
                                    int bushes, int ferns, int blooms, Material[] bushTints, Vector3? keepClear = null)
    {
        Transform shrubs = new GameObject("Shrubs").transform;
        shrubs.SetParent(parent, false);
        System.Func<float> rand = () => (float)rng.NextDouble();
        System.Func<Vector2, float, bool> clear = (p, treeGap) =>
        {
            foreach (Vector2 tr in trees) if ((p - tr).magnitude < treeGap) return false;
            if (keepClear.HasValue && (p - new Vector2(keepClear.Value.x, keepClear.Value.y)).magnitude < keepClear.Value.z + 0.8f) return false;
            return !InClearZone(isl.Centre.x + p.x, isl.Centre.z + p.y, 0.6f);
        };
        System.Action<GameObject, Material> tint = (go, leaves) =>
        {
            if (go == null) return;
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
            {
                Material[] mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (mats[i] != null && mats[i].name == "M_SNB_Vegetation") mats[i] = leaves;
                }

                r.sharedMaterials = mats;
            }
        };

        // Rim hedge: spread evenly around the outline, with jitter, so it frames the top.
        float phase = rand() * Mathf.PI * 2f;
        for (int i = 0; i < bushes; i++)
        {
            for (int tries = 0; tries < 6; tries++)
            {
                float th = phase + (i + rand() * 0.6f) / bushes * Mathf.PI * 2f;
                Vector2 p = new Vector2(Mathf.Cos(th), Mathf.Sin(th)) * (isl.Rim(th) * (0.66f + rand() * 0.16f));
                if (!clear(p, 2.6f) || !TopPoint(isl, p, 0.72f, out Vector3 w)) continue;
                // SNB bushes only: the IFN Bush_03 reads as a dark cabbage against the pastels.
                GameObject b = Place(SNBVeg + SnbBushes[rng.Next(SnbBushes.Length)] + ".prefab", shrubs, w + Vector3.down * 0.12f, rand() * 360f, 1.1f + rand() * 0.7f);
                tint(b, bushTints[rng.Next(bushTints.Length)]);
                break;
            }
        }

        // Fern clumps: half at the tree feet, half scattered between.
        for (int i = 0; i < ferns; i++)
        {
            Vector2 p;
            if (trees.Count > 0 && i % 2 == 0)
            {
                float a = rand() * Mathf.PI * 2f;
                p = trees[rng.Next(trees.Count)] + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (1.3f + rand() * 1.2f);
                if (!clear(p, 1.1f)) continue;
            }
            else
            {
                float th = rand() * Mathf.PI * 2f;
                p = new Vector2(Mathf.Cos(th), Mathf.Sin(th)) * (isl.Rim(th) * Mathf.Sqrt(rand()) * 0.8f);
                if (!clear(p, 2.0f)) continue;
            }

            if (!TopPoint(isl, p, 0.7f, out Vector3 w)) continue;
            GameObject f = Place(SNBVeg + SnbFerns[rng.Next(SnbFerns.Length)] + ".prefab", shrubs, w + Vector3.down * 0.06f, rand() * 360f, 1.0f + rand() * 0.6f);
            tint(f, rand() < 0.6f ? leafGreen : leafSage);
        }

        // Taller flowering plants, in pairs.
        for (int i = 0; i < blooms; i++)
        {
            float th = rand() * Mathf.PI * 2f;
            Vector2 c = new Vector2(Mathf.Cos(th), Mathf.Sin(th)) * (isl.Rim(th) * (0.3f + rand() * 0.5f));
            string kind = SnbBlooms[rng.Next(SnbBlooms.Length)];
            for (int k = 0; k < 2; k++)
            {
                Vector2 p = c + new Vector2(rand() - 0.5f, rand() - 0.5f) * 1.6f;
                if (!clear(p, 2.0f) || !TopPoint(isl, p, 0.72f, out Vector3 w)) continue;
                Place(SNBVeg + kind + ".prefab", shrubs, w + Vector3.down * 0.05f, rand() * 360f, 0.9f + rand() * 0.4f);
            }
        }

        foreach (Renderer r in shrubs.GetComponentsInChildren<Renderer>(true))
        {
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }
    }

    /// <summary>
    /// Vines and wisteria draped from the cloud's widest billows, mostly on the side facing the
    /// camera. Each strand is two crossed alpha-cut cards with the willow strand texture; all of an
    /// island's strands are one mesh with a submesh per colour, so they cost one renderer.
    /// </summary>
    private static void HangVines(Island isl, Transform parent, System.Random rng, float front, int count, float scale)
    {
        if (vineGreen == null) return;
        System.Func<float, float, float> U = (a, b) => a + (float)rng.NextDouble() * (b - a);
        var verts = new List<Vector3>();
        var norms = new List<Vector3>();
        var uvs = new List<Vector2>();
        var subTris = new[] { new List<int>(), new List<int>(), new List<int>() };

        for (int i = 0; i < count; i++)
        {
            float th = front + (i / (float)Mathf.Max(1, count - 1) - 0.5f) * 2.8f + U(-0.12f, 0.12f);
            float localY = -isl.R * U(0.1f, 0.2f);
            Vector3 edge = isl.Edge(th, localY);
            var outward = new Vector3(Mathf.Cos(th), 0f, Mathf.Sin(th));
            float h = scale * U(3.4f, 6.2f);
            // The strand fills the texture's height but only its middle ~40% of the width, so a
            // square card keeps the leaves unstretched.
            float w = h;
            Vector3 top = edge - outward * 0.45f + Vector3.up * 0.35f;
            float roll = U(0f, 1f);
            int sub = roll < 0.62f ? 0 : roll < 0.85f ? 1 : 2;

            for (int card = 0; card < 2; card++)
            {
                Vector3 facing = Quaternion.AngleAxis(card == 0 ? U(-15f, 15f) : U(55f, 70f), Vector3.up) * outward;
                Vector3 across = Vector3.Cross(Vector3.up, facing);
                Vector3 hang = Vector3.down * h + outward * U(0.2f, 0.7f);
                int bi = verts.Count;
                verts.Add(top - across * (w * 0.5f) + outward * 0.1f);
                verts.Add(top + across * (w * 0.5f) + outward * 0.1f);
                verts.Add(top - across * (w * 0.5f) + hang);
                verts.Add(top + across * (w * 0.5f) + hang);
                for (int k = 0; k < 4; k++) norms.Add((outward + Vector3.up * 0.3f).normalized);
                uvs.Add(new Vector2(0f, 1f));
                uvs.Add(new Vector2(1f, 1f));
                uvs.Add(new Vector2(0f, 0f));
                uvs.Add(new Vector2(1f, 0f));
                subTris[sub].AddRange(new[] { bi, bi + 2, bi + 1, bi + 1, bi + 2, bi + 3 });
            }
        }

        var mesh = new UnityEngine.Mesh { name = "CG_Vines_" + isl.Name };
        mesh.SetVertices(verts);
        mesh.SetNormals(norms);
        mesh.SetUVs(0, uvs);
        mesh.subMeshCount = 3;
        for (int s = 0; s < 3; s++) mesh.SetTriangles(subTris[s], s);
        mesh.RecalculateBounds();
        mesh = SaveAsset(mesh, Dir + "/Meshes/CG_Vines_" + isl.Name.Replace(' ', '_') + ".asset");

        var go = new GameObject("Vines");
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterials = new[] { vineGreen, vineWisteria, vinePeach };
        mr.shadowCastingMode = ShadowCastingMode.Off;
    }

    // ==========================================================================================
    // Water, wisps, light, particles
    // ==========================================================================================

    private static Material waterfallMat;

    /// <summary>
    /// A waterfall leaving the island's side at bearing <paramref name="th"/>: it starts hidden
    /// inside a rim billow, arcs out and falls toward the cloud sea, dissolving into spray.
    /// </summary>
    private static void BuildWaterfall(Transform parent, Island isl, float th, float width, float length, int seed)
    {
        if (waterfallMat == null)
        {
            var m = new Material(Shader.Find("Jannah/Environment/Sky Waterfall")) { name = "CG_Waterfall" };
            m.SetTexture("_NoiseTex", noise);
            waterfallMat = SaveAsset(m, Dir + "/Materials/CG_Waterfall.mat");
        }

        float localY = -isl.R * 0.12f;
        Vector3 edge = isl.Edge(th, localY);
        var outward = new Vector3(Mathf.Cos(th), 0f, Mathf.Sin(th));
        Vector3 across = Vector3.Cross(Vector3.up, outward);
        Vector3 start = edge - outward * 1.6f + Vector3.up * 0.4f;
        // Fall only until it plunges into the cloud sea (the drop is ~length - 3.5 m).
        length = Mathf.Min(length, start.y - SeaTop + 7f);

        var verts = new List<Vector3>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector2>();
        var tris = new List<int>();
        var rng = new System.Random(seed);

        // Two sheets: a broad main fall and a thinner one beside and in front of it.
        for (int sheet = 0; sheet < 2; sheet++)
        {
            float w0 = sheet == 0 ? width : width * 0.45f;
            Vector3 offset = sheet == 0 ? Vector3.zero : across * (width * 0.55f) + outward * 0.35f;
            float vOffset = sheet == 0 ? 0f : 13f + (float)rng.NextDouble() * 10f;
            float len = sheet == 0 ? length : length * 0.8f;
            const int Seg = 30;
            int baseIndex = verts.Count;
            float arc = 0f;
            Vector3 prev = start + offset;
            for (int i = 0; i <= Seg; i++)
            {
                float s = i / (float)Seg * len;
                float outD = 3.2f * (1f - Mathf.Exp(-s / 3f));
                float drop = s * s / (s + 3.5f);
                Vector3 c = start + offset + outward * outD + Vector3.down * drop;
                arc += (c - prev).magnitude;
                prev = c;
                float w = w0 * (1f + 0.7f * s / len);
                for (int j = 0; j <= 2; j++)
                {
                    float u = j / 2f;
                    float bulge = j == 1 ? w * 0.18f : 0f;
                    verts.Add(c + across * ((u - 0.5f) * w) + outward * bulge - parent.position);
                    uv0.Add(new Vector2(u, arc + vOffset));
                    uv1.Add(new Vector2(i / (float)Seg, 0f));
                }
            }

            for (int i = 0; i < Seg; i++)
            {
                for (int j = 0; j < 2; j++)
                {
                    int a = baseIndex + i * 3 + j, b = a + 1, c = a + 3, d = a + 4;
                    tris.AddRange(new[] { a, c, b, b, c, d });
                }
            }
        }

        var mesh = new UnityEngine.Mesh { name = "CG_Waterfall_" + seed };
        mesh.SetVertices(verts);
        mesh.SetUVs(0, uv0);
        mesh.SetUVs(1, uv1);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        mesh = SaveAsset(mesh, Dir + "/Meshes/CG_Waterfall_" + seed + ".asset");

        var go = new GameObject("Waterfall");
        go.transform.SetParent(parent, false);
        go.transform.position = parent.position;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = waterfallMat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;

        // Spray where it dissolves.
        Vector3 end = start + outward * 3.2f + Vector3.down * Mathf.Min(length * length / (length + 3.5f), start.y - SeaTop - 1f);
        AddCloudBank(go.transform, "Spray", end, wispMat, seed, new CloudBank.Layer
        {
            name = "Spray", placement = CloudBank.Placement.Disc, radius = width * 1.2f, innerRadius = 0f, discCount = 3,
            followTerrain = false, baseHeight = -3f, topHeight = 2f, minWidth = width * 3f, maxWidth = width * 5f, heightRatio = 0.6f,
            opacity = 0.55f, innerDensity = 1f, tint = Color.white, tintVariation = 0.04f, opacityVariation = 0.2f,
        });
    }

    private static void BuildWisps(Island a, Island b, Island c)
    {
        var root = new GameObject("Wisps").transform;
        // Placed in the open air between islands, never crossing cloud geometry: the billboard
        // shader has no depth fade, so an intersection would show as a hard line.
        AddCloudBank(root, "Wisps Gap", new Vector3(4f, -9f, 52f), wispMat, 31, WispLayer(12f, 5, 14f, 22f, -4f, 3f, 0.6f));
        AddCloudBank(root, "Wisps Under Bridge", new Vector3(20f, -10f, 30f), wispMat, 32, WispLayer(9f, 4, 12f, 18f, -3f, 2f, 0.55f));
        AddCloudBank(root, "Wisps Left", new Vector3(-48f, -6f, 30f), wispMat, 33, WispLayer(8f, 4, 14f, 20f, -3f, 4f, 0.6f));
        AddCloudBank(root, "Wisps Right", new Vector3(78f, -4f, 62f), wispMat, 34, WispLayer(10f, 4, 14f, 22f, -3f, 4f, 0.6f));
        AddCloudBank(root, "Wisps Far", new Vector3(30f, 2f, 125f), wispMat, 35, WispLayer(28f, 6, 24f, 40f, -6f, 6f, 0.55f));
    }

    private static CloudBank.Layer WispLayer(float radius, int count, float minW, float maxW, float lo, float hi, float opacity)
    {
        return new CloudBank.Layer
        {
            name = "Wisps", placement = CloudBank.Placement.Disc, radius = radius, innerRadius = 0f, discCount = count,
            followTerrain = false, baseHeight = lo, topHeight = hi, minWidth = minW, maxWidth = maxW, heightRatio = 0.5f,
            opacity = opacity, innerDensity = 1f, tint = Color.white, tintVariation = 0.05f, opacityVariation = 0.3f,
        };
    }

    private static void BuildLightShafts()
    {
        var m = new Material(Shader.Find("Jannah/Environment/Light Shaft")) { name = "CG_LightShaft" };
        m.SetTexture("_NoiseTex", noise);
        m.SetFloat("_Intensity", 0.05f);
        m.SetVector("_NearFade", new Vector4(25f, 90f, 0f, 0f));
        m = SaveAsset(m, Dir + "/Materials/CG_LightShaft.mat");

        var rng = new System.Random(55);
        System.Func<float, float, float> U = (a, b) => a + (float)rng.NextDouble() * (b - a);
        Vector3 source = CameraTarget + GlowDirection * 260f;
        var verts = new List<Vector3>();
        var norms = new List<Vector3>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector2>();
        var tris = new List<int>();

        for (int i = 0; i < 5; i++)
        {
            Vector3 s = source + new Vector3(U(-40f, 40f), U(-20f, 20f), U(-30f, 30f));
            // End above the (now close) cloud sea, so no beam is cut off by it.
            Vector3 e = new Vector3(U(-30f, 80f), U(-18f, -7f), U(20f, 110f));
            Vector3 axis = (e - s).normalized;
            float w0 = U(2f, 5f), w1 = U(9f, 20f);
            int bi = verts.Count;
            verts.AddRange(new[] { s, s, e, e });
            norms.AddRange(new[] { axis, axis, axis, axis });
            uv0.AddRange(new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) });
            uv1.AddRange(new[] { new Vector2(w0, w1), new Vector2(w0, w1), new Vector2(w0, w1), new Vector2(w0, w1) });
            tris.AddRange(new[] { bi, bi + 2, bi + 1, bi + 1, bi + 2, bi + 3 });
        }

        var mesh = new UnityEngine.Mesh { name = "CG_LightShafts" };
        mesh.SetVertices(verts);
        mesh.SetNormals(norms);
        mesh.SetUVs(0, uv0);
        mesh.SetUVs(1, uv1);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        Bounds bounds = mesh.bounds;
        bounds.Expand(70f);
        mesh.bounds = bounds;
        mesh = SaveAsset(mesh, Dir + "/Meshes/CG_LightShafts.asset");

        var go = new GameObject("Light Shafts");
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = m;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
    }

    private static void BuildParticles()
    {
        var root = new GameObject("Atmosphere");

        Texture2D petal = PetalTexture(Dir + "/Textures/CG_Petal.png");
        var petalMat = new Material(Shader.Find("Jannah/Environment/Sky Particle")) { name = "CG_Petal" };
        petalMat.SetTexture("_BaseMap", petal);
        petalMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        petalMat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        petalMat = SaveAsset(petalMat, Dir + "/Materials/CG_Petal.mat");

        Texture2D mote = MoteTexture(Dir + "/Textures/CG_Mote.png");
        var moteMat = new Material(Shader.Find("Jannah/Environment/Sky Particle")) { name = "CG_Mote" };
        moteMat.SetTexture("_BaseMap", mote);
        moteMat.SetFloat("_SrcBlend", (float)BlendMode.One);
        moteMat.SetFloat("_DstBlend", (float)BlendMode.One);
        moteMat = SaveAsset(moteMat, Dir + "/Materials/CG_Mote.mat");

        var petals = new Gradient();
        petals.SetKeys(
            new[]
            {
                new GradientColorKey(new Color(1f, 0.7f, 0.82f), 0f), new GradientColorKey(new Color(1f, 0.86f, 0.92f), 0.35f),
                new GradientColorKey(new Color(1f, 0.98f, 0.96f), 0.6f), new GradientColorKey(new Color(1f, 0.66f, 0.78f), 0.8f),
                new GradientColorKey(new Color(0.62f, 0.86f, 0.5f), 1f),
            },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
        ParticleSystem ps = MakeParticles(root.transform, "Drifting Petals", petalMat, new Vector3(14f, 8f, 40f),
            new Vector3(150f, 45f, 120f), 300, 16f, 18f, new Vector2(0.18f, 0.38f), petals);
        var vel = ps.velocityOverLifetime;
        vel.enabled = true;
        vel.space = ParticleSystemSimulationSpace.World;
        vel.x = new ParticleSystem.MinMaxCurve(0.5f, 1.2f);
        vel.y = new ParticleSystem.MinMaxCurve(-0.45f, -0.15f);
        vel.z = new ParticleSystem.MinMaxCurve(-0.3f, 0.3f);
        var rot = ps.rotationOverLifetime;
        rot.enabled = true;
        rot.z = new ParticleSystem.MinMaxCurve(-2f, 2f);

        // Petals passing right by the camera, larger, so the foreground has depth too.
        ParticleSystem near = MakeParticles(root.transform, "Near Petals", petalMat, CameraPosition + new Vector3(0f, -2f, 18f),
            new Vector3(40f, 14f, 22f), 40, 3f, 12f, new Vector2(0.12f, 0.22f), petals);
        var nvel = near.velocityOverLifetime;
        nvel.enabled = true;
        nvel.space = ParticleSystemSimulationSpace.World;
        nvel.x = new ParticleSystem.MinMaxCurve(0.4f, 0.9f);
        nvel.y = new ParticleSystem.MinMaxCurve(-0.35f, -0.1f);
        nvel.z = new ParticleSystem.MinMaxCurve(-0.2f, 0.2f);
        var nrot = near.rotationOverLifetime;
        nrot.enabled = true;
        nrot.z = new ParticleSystem.MinMaxCurve(-2f, 2f);

        var gold = new Gradient();
        gold.SetKeys(
            new[] { new GradientColorKey(new Color(1f, 0.88f, 0.55f), 0f), new GradientColorKey(new Color(1f, 0.97f, 0.85f), 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
        ParticleSystem motes = MakeParticles(root.transform, "Light Motes", moteMat, new Vector3(10f, 6f, 45f),
            new Vector3(110f, 30f, 90f), 120, 8f, 10f, new Vector2(0.25f, 0.6f), gold);
        var size = motes.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
            new Keyframe(0f, 0.2f), new Keyframe(0.25f, 1f), new Keyframe(0.5f, 0.5f), new Keyframe(0.75f, 1f), new Keyframe(1f, 0f)));
    }

    /// <summary>
    /// A few butterflies over each island top, each living around one flower drift: one mesh and
    /// one draw call for all of them (see <see cref="Butterflies"/>).
    /// </summary>
    private static void BuildButterflies(Island[] islands, int[] counts)
    {
        Texture2D atlas = ButterflyTexture(Dir + "/Textures/CG_Butterfly.png");
        var mat = new Material(Shader.Find("Jannah/Environment/Sky Particle")) { name = "CG_Butterfly" };
        mat.SetTexture("_BaseMap", atlas);
        mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        mat = SaveAsset(mat, Dir + "/Materials/CG_Butterfly.mat");

        var rng = new System.Random(77);
        System.Func<float, float, float> U = (lo, hi) => lo + (float)rng.NextDouble() * (hi - lo);
        const int grid = 7;
        var flyers = new List<Butterflies.Flyer>();
        int variant = 0;

        for (int i = 0; i < islands.Length; i++)
        {
            Island isl = islands[i];
            var spots = new List<Vector3>();
            foreach (var kv in FlowerSpots) if (kv.Key == isl) spots.Add(kv.Value);
            if (spots.Count == 0) continue;

            // Spread the homes out: each next one is the flower drift farthest from those taken.
            var homes = new List<Vector3> { spots[rng.Next(spots.Count)] };
            while (homes.Count < Mathf.Min(counts[i], spots.Count))
            {
                Vector3 best = spots[0];
                float bestD = -1f;
                foreach (Vector3 s in spots)
                {
                    float d = float.MaxValue;
                    foreach (Vector3 h in homes) d = Mathf.Min(d, (s - h).sqrMagnitude);
                    if (d > bestD) { bestD = d; best = s; }
                }

                homes.Add(best);
            }

            foreach (Vector3 spot in homes)
            {
                // Pull the home a little inward, so they mostly flutter over the meadow.
                Vector3 inward = new Vector3(isl.Centre.x - spot.x, 0f, isl.Centre.z - spot.z) * 0.2f;
                float hx = spot.x + inward.x, hz = spot.z + inward.z;
                float hy = isl.Surface(hx, hz);
                if (hy < isl.Centre.y - 3f) hy = spot.y;
                var f = new Butterflies.Flyer
                {
                    home = new Vector3(hx, hy, hz),
                    radius = Mathf.Min(4.5f, isl.R * 0.35f),
                    wingspan = U(0.38f, 0.52f),
                    variant = variant++ % 4,
                    tint = Color.Lerp(Color.white, new Color(1f, 0.95f, 0.9f), U(0f, 1f)),
                    ground = new float[grid * grid],
                };

                float ext = f.radius + Butterflies.GridMargin;
                for (int gz = 0; gz < grid; gz++)
                {
                    for (int gx = 0; gx < grid; gx++)
                    {
                        float x = hx - ext + 2f * ext * gx / (grid - 1);
                        float z = hz - ext + 2f * ext * gz / (grid - 1);
                        float y = isl.Surface(x, z);
                        // Off the island the cloud falls away; keep flying at meadow height.
                        f.ground[gz * grid + gx] = y < isl.Centre.y - 3f ? hy : y;
                    }
                }

                flyers.Add(f);
            }
        }

        var go = new GameObject("Butterflies");
        go.SetActive(false);
        go.AddComponent<MeshFilter>();
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        mr.lightProbeUsage = LightProbeUsage.Off;
        mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
        var flock = go.AddComponent<Butterflies>();
        flock.flyers = flyers.ToArray();
        flock.gridSize = grid;
        flock.toSun = ToSun;
        go.SetActive(true);
    }

    /// <summary>
    /// 2x2 atlas of one right wing each (forewing + hindwing, body strip along u = 0): rose, sky
    /// blue, lemon and pearl. u runs from the body to the tip, v from the tail to the head.
    /// </summary>
    private static Texture2D ButterflyTexture(string path)
    {
        const int Cell = 128, N = Cell * 2;
        Color[][] palette =
        {
            new[] { new Color(1f, 0.52f, 0.7f), new Color(1f, 0.76f, 0.87f), new Color(0.6f, 0.28f, 0.46f) },
            new[] { new Color(0.42f, 0.64f, 1f), new Color(0.7f, 0.85f, 1f), new Color(0.26f, 0.34f, 0.64f) },
            new[] { new Color(1f, 0.68f, 0.24f), new Color(1f, 0.89f, 0.5f), new Color(0.6f, 0.37f, 0.17f) },
            new[] { new Color(0.86f, 0.8f, 1f), new Color(1f, 0.98f, 0.96f), new Color(0.6f, 0.5f, 0.86f) },
        };
        Color body = new Color(0.27f, 0.21f, 0.29f);

        // Wing outlines as rotated ellipses (centre, radii, angle) in wing space.
        Vector2 foreC = new Vector2(0.42f, 0.64f), foreR = new Vector2(0.5f, 0.24f);
        Vector2 hindC = new Vector2(0.3f, 0.32f), hindR = new Vector2(0.3f, 0.26f);
        float foreA = 25f * Mathf.Deg2Rad, hindA = -20f * Mathf.Deg2Rad;
        System.Func<Vector2, Vector2, Vector2, float, float> E = (p, c, r, a) =>
        {
            Vector2 d = p - c;
            float x = d.x * Mathf.Cos(a) + d.y * Mathf.Sin(a);
            float y = -d.x * Mathf.Sin(a) + d.y * Mathf.Cos(a);
            return Mathf.Sqrt(x / r.x * (x / r.x) + y / r.y * (y / r.y));
        };
        System.Func<Vector2, Vector2, float, float, float, Vector2> OnEllipse = (c, r, a, k, phi) =>
        {
            float x = r.x * k * Mathf.Cos(phi), y = r.y * k * Mathf.Sin(phi);
            return c + new Vector2(x * Mathf.Cos(a) - y * Mathf.Sin(a), x * Mathf.Sin(a) + y * Mathf.Cos(a));
        };
        var dots = new[]
        {
            OnEllipse(foreC, foreR, foreA, 0.86f, 8f * Mathf.Deg2Rad),
            OnEllipse(foreC, foreR, foreA, 0.86f, 38f * Mathf.Deg2Rad),
            OnEllipse(foreC, foreR, foreA, 0.85f, 68f * Mathf.Deg2Rad),
        };
        Vector2 eye = OnEllipse(hindC, hindR, hindA, 0.55f, -35f * Mathf.Deg2Rad);

        var tex = new Texture2D(N, N, TextureFormat.RGBA32, false);
        var px = new Color32[N * N];
        for (int cell = 0; cell < 4; cell++)
        {
            Color inner = palette[cell][0], mid = palette[cell][1], edge = palette[cell][2];
            int ox = (cell & 1) * Cell, oy = ((cell >> 1) & 1) * Cell;
            for (int y = 0; y < Cell; y++)
            {
                for (int x = 0; x < Cell; x++)
                {
                    // A small transparent margin keeps mip levels from bleeding between cells, on
                    // every side but the hinge, where the two wings' body strips must meet.
                    var p = new Vector2((x + 0.5f) / Cell / 0.97f, ((y + 0.5f) / Cell - 0.03f) / 0.94f);
                    float e = Mathf.Min(E(p, foreC, foreR, foreA), E(p, hindC, hindR, hindA));
                    float alpha = Mathf.Clamp01((1f - e) * 12f) * (p.x < 0f ? 0f : 1f);

                    Color col = Color.Lerp(inner, mid, Mathf.SmoothStep(0f, 1f, p.x * 1.6f));
                    // Faint veins fanning out from the body.
                    float ang = Mathf.Atan2(p.y - 0.5f, Mathf.Max(p.x, 0.001f));
                    col *= 1f - 0.07f * Mathf.Pow(Mathf.Abs(Mathf.Cos(ang * 7f)), 24f) * Mathf.Clamp01(p.x * 3f);
                    // (Mathf.SmoothStep interpolates between its first two arguments, hence InverseLerp.)
                    col = Color.Lerp(col, edge, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.8f, 0.92f, e)));
                    foreach (Vector2 d in dots)
                    {
                        col = Color.Lerp(col, Color.white, Mathf.Clamp01((0.03f - (p - d).magnitude) * 120f));
                    }

                    float eyeD = (p - eye).magnitude;
                    col = Color.Lerp(col, edge, Mathf.Clamp01((0.05f - eyeD) * 90f));
                    col = Color.Lerp(col, Color.white, Mathf.Clamp01((0.02f - eyeD) * 120f));

                    // The body: a soft dark strip along the hinge.
                    if (p.x < 0.035f && p.y > 0.12f && p.y < 0.9f)
                    {
                        col = body;
                        alpha = 1f;
                    }

                    col.a = alpha;
                    px[(oy + y) * N + ox + x] = col;
                }
            }
        }

        return SaveTexture(tex, px, path);
    }

    private static ParticleSystem MakeParticles(Transform parent, string name, Material mat, Vector3 centre, Vector3 box, int max,
                                                float rate, float lifetime, Vector2 sizeRange, Gradient colours)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.position = centre;
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.loop = true;
        main.prewarm = true;
        main.duration = 10f;
        main.startLifetime = new ParticleSystem.MinMaxCurve(lifetime * 0.7f, lifetime);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0f, 0.3f);
        main.startSize = new ParticleSystem.MinMaxCurve(sizeRange.x, sizeRange.y);
        main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.startColor = new ParticleSystem.MinMaxGradient(colours) { mode = ParticleSystemGradientMode.RandomColor };
        main.maxParticles = max;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.scalingMode = ParticleSystemScalingMode.Hierarchy;

        var emission = ps.emission;
        emission.rateOverTime = rate;

        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Box;
        shape.scale = box;

        var noiseModule = ps.noise;
        noiseModule.enabled = true;
        noiseModule.strength = 0.6f;
        noiseModule.frequency = 0.15f;
        noiseModule.scrollSpeed = 0.1f;
        noiseModule.quality = ParticleSystemNoiseQuality.Low;

        var fade = ps.colorOverLifetime;
        fade.enabled = true;
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.12f), new GradientAlphaKey(1f, 0.8f), new GradientAlphaKey(0f, 1f) });
        fade.color = new ParticleSystem.MinMaxGradient(g);

        var renderer = go.GetComponent<ParticleSystemRenderer>();
        renderer.sharedMaterial = mat;
        renderer.renderMode = ParticleSystemRenderMode.Billboard;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.maxParticleSize = 0.06f;
        ps.Play();
        return ps;
    }

    private static Texture2D PetalTexture(string path)
    {
        const int N = 64;
        var tex = new Texture2D(N, N, TextureFormat.RGBA32, false);
        var px = new Color32[N * N];
        for (int y = 0; y < N; y++)
        {
            for (int x = 0; x < N; x++)
            {
                float u = (x + 0.5f) / N * 2f - 1f;
                float v = (y + 0.5f) / N * 2f - 1f;
                // Teardrop petal with a small notch at the tip.
                float half = 0.62f * Mathf.Sqrt(Mathf.Max(0f, 1f - v * v)) * (1f - 0.3f * v);
                float notch = 0.18f * Mathf.Max(0f, 1f - Mathf.Abs(u) * 6f) * Mathf.Clamp01((v - 0.75f) * 4f);
                float inside = Mathf.Clamp01((half - Mathf.Abs(u)) * 14f) * Mathf.Clamp01((0.97f - v - notch) * 14f);
                float shade = Mathf.Lerp(0.82f, 1f, Mathf.Clamp01(v * 0.5f + 0.6f)) * (1f - 0.12f * Mathf.Abs(u));
                byte c = (byte)(Mathf.Clamp01(shade) * 255f);
                px[y * N + x] = new Color32(c, c, c, (byte)(inside * 255f));
            }
        }

        return SaveTexture(tex, px, path);
    }

    private static Texture2D MoteTexture(string path)
    {
        const int N = 32;
        var tex = new Texture2D(N, N, TextureFormat.RGBA32, false);
        var px = new Color32[N * N];
        for (int y = 0; y < N; y++)
        {
            for (int x = 0; x < N; x++)
            {
                float u = (x + 0.5f) / N * 2f - 1f;
                float v = (y + 0.5f) / N * 2f - 1f;
                float d = Mathf.Sqrt(u * u + v * v);
                float a = Mathf.Exp(-d * d * 5f) * Mathf.Clamp01((1f - d) * 3f);
                px[y * N + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }

        return SaveTexture(tex, px, path);
    }

    private static Texture2D SaveTexture(Texture2D tex, Color32[] px, string path)
    {
        tex.SetPixels32(px);
        tex.Apply();
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.alphaIsTransparency = true;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.mipmapEnabled = true;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    // ==========================================================================================
    // Helpers
    // ==========================================================================================

    private static void AddCloudBank(Transform parent, string name, Vector3 position, Material material, int seed, CloudBank.Layer layer)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.position = position;
        go.SetActive(false);
        var bank = go.AddComponent<CloudBank>();
        bank.cloudMaterial = material;
        bank.sectors = 1;
        bank.seed = seed;
        bank.layers = new List<CloudBank.Layer> { layer };
        go.SetActive(true);
    }

    private static Bounds RendererBounds(GameObject go)
    {
        var lod = go.GetComponentInChildren<LODGroup>();
        Renderer[] renderers = lod != null && lod.GetLODs().Length > 0 ? lod.GetLODs()[0].renderers : go.GetComponentsInChildren<Renderer>();
        Bounds b = default;
        bool any = false;
        foreach (Renderer r in renderers)
        {
            if (r == null) continue;
            if (!any) { b = r.bounds; any = true; }
            else b.Encapsulate(r.bounds);
        }

        return any ? b : new Bounds(go.transform.position, Vector3.zero);
    }

    private static T SaveAsset<T>(T obj, string path) where T : Object
    {
        var existing = AssetDatabase.LoadAssetAtPath<T>(path);
        if (existing == null)
        {
            AssetDatabase.CreateAsset(obj, path);
            return obj;
        }

        if (existing is Material existingMat && obj is Material newMat)
        {
            existingMat.shader = newMat.shader;
            existingMat.CopyPropertiesFromMaterial(newMat);
            existingMat.shaderKeywords = newMat.shaderKeywords;
        }
        else if (existing is UnityEngine.Mesh existingMesh && obj is UnityEngine.Mesh newMesh)
        {
            // Through the Mesh API, not CopySerialized: CopySerialized leaves the GPU copy stale.
            existingMesh.Clear();
            existingMesh.indexFormat = newMesh.indexFormat;
            existingMesh.SetVertices(newMesh.vertices);
            if (newMesh.normals.Length > 0) existingMesh.normals = newMesh.normals;
            if (newMesh.tangents.Length > 0) existingMesh.tangents = newMesh.tangents;
            var uvList = new List<Vector4>();
            for (int ch = 0; ch < 4; ch++)
            {
                newMesh.GetUVs(ch, uvList);
                if (uvList.Count > 0) existingMesh.SetUVs(ch, uvList);
            }

            if (newMesh.colors32.Length > 0) existingMesh.colors32 = newMesh.colors32;
            existingMesh.subMeshCount = newMesh.subMeshCount;
            for (int i = 0; i < newMesh.subMeshCount; i++) existingMesh.SetTriangles(newMesh.GetTriangles(i), i);
            existingMesh.bounds = newMesh.bounds;
        }
        else
        {
            EditorUtility.CopySerialized(obj, existing);
        }

        existing.name = Path.GetFileNameWithoutExtension(path);
        EditorUtility.SetDirty(existing);
        Object.DestroyImmediate(obj);
        return existing;
    }

    private static GameObject Place(string path, Transform parent, Vector3 position, float yaw, float scale)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (prefab == null)
        {
            Debug.LogWarning("[Cloud Garden] Missing prefab " + path);
            return null;
        }

        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
        go.transform.position = position;
        go.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        go.transform.localScale = prefab.transform.localScale * scale;
        return go;
    }

    private static void EnsureFolder(string folder)
    {
        if (AssetDatabase.IsValidFolder(folder)) return;
        string[] parts = folder.Split('/');
        string current = parts[0];
        for (int i = 1; i < parts.Length; i++)
        {
            string next = current + "/" + parts[i];
            if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(current, parts[i]);
            current = next;
        }
    }
}
