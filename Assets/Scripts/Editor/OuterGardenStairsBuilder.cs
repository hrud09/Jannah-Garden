using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using Ring = OuterGardenMossRingBuilder;

/// <summary>
/// Old mossy, ivy-hung stone stairs and bridges for Outer Garden V2: one from the lookout to the ring platform (it
/// follows wherever the platform has been moved), and more up the cliffs and across the gorges, so every level of the
/// garden has a visible way to it. Each site is found from the terrain (the cliff's lip, the river's banks) at the
/// clearest spot near a wanted position, so nothing stands in rocks or trees.
/// Players float up a smooth ramp collider under the steps. Plants in the way are taken out of the baked scenery
/// (a full V2 build bakes them afresh first).
/// </summary>
public static class OuterGardenStairsBuilder
{
    private const string RootName = "Old Stairs";
    private const int Seed = 5150;

    private class Stair
    {
        public string name;
        /// <summary>Centre line from the first step to the last: position with y = walking height, ~0.25 m apart.</summary>
        public List<Vector3> line;
        public float width = 2.8f;
        /// <summary>Solid down to the ground, or a slab carried across a gap.</summary>
        public bool bridge;
        public bool pillarsAtStart = true, pillarsAtEnd = true;
        /// <summary>Slab thickens towards this end (an abutment in the bank).</summary>
        public bool abutStart = true, abutEnd = true;
        public float Length => (line.Count - 1) * Step;
    }

    private const float Step = 0.25f;
    private static Terrain terrain;

    private static float Ground(float x, float z) => terrain.SampleHeight(new Vector3(x, 0f, z)) + terrain.transform.position.y;
    private static float Ground(Vector2 p) => Ground(p.x, p.y);
    private static float Range(System.Random rng, float a, float b) => a + (b - a) * (float)rng.NextDouble();

    [MenuItem("Tools/Environment/Outer Garden V2/Build Old Stairs And Bridges")]
    public static void BuildInOpenScene()
    {
        var scene = EditorSceneManager.GetActiveScene();
        if (scene.path != OuterGardenV2Builder.ScenePath) { Debug.LogError("[OldStairs] Open '" + OuterGardenV2Builder.ScenePath + "' first."); return; }
        var root = scene.GetRootGameObjects().Select(r => r.transform.Find("Outer Garden V2")).FirstOrDefault(t => t != null);
        if (root == null) { Debug.LogError("[OldStairs] No 'Outer Garden V2' object: build the scene first."); return; }
        Build(root);
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
    }

    public static void Build(Transform parent)
    {
        terrain = Terrain.activeTerrain;
        var old = parent.Find(RootName);
        if (old) Object.DestroyImmediate(old.gameObject);
        Physics.SyncTransforms();

        var stairs = Plan(parent);
        int rocks = ClearRocks(parent, stairs);
        var root = new GameObject(RootName).transform;
        root.SetParent(parent, false);
        var stone = StoneMaterial();
        var leaf = Ring.LeafMaterial("Moss Ring Leaves", new Color(0.82f, 1.0f, 0.72f), 0.85f);
        var moss = Ring.MossMaterial();
        var young = Ring.LeafMaterial("Moss Ring Leaves Young", new Color(1.55f, 1.6f, 0.95f), 0.9f);
        long tris = 0;
        for (int i = 0; i < stairs.Count; i++) tris += BuildStair(stairs[i], root, new System.Random(Seed + i * 97), stone, moss, leaf, young);
        int cleared = ClearPlants(parent, stairs);
        AssetDatabase.SaveAssets();
        Physics.SyncTransforms();

        var bad = new List<string>();
        foreach (var s in stairs)
        {
            var path = s.line.Where((p, i) => i % 6 == 0).Append(s.line[s.line.Count - 1]).ToList();
            if (!HoverReachabilityMap.FollowPath(path, 4f, out var at)) bad.Add($"{s.name} (forward, stuck at {at})");
            path.Reverse();
            if (!HoverReachabilityMap.FollowPath(path, 4f, out at)) bad.Add($"{s.name} (back, stuck at {at})");
        }
        foreach (var s in stairs) Debug.Log($"[OldStairs] {s.name}: {s.line[0]:F1} -> {s.line[s.line.Count - 1]:F1}, {s.Length:0} m long, {(s.bridge ? "bridge" : "solid")}");
        Debug.Log($"[OldStairs] {stairs.Count} stairs, {tris:N0} triangles in all, {cleared} plant pieces and {rocks} boulders cleared. " + (bad.Count == 0 ? "The player gets along every one, both ways." : "PROBLEMS: " + string.Join("; ", bad)));
    }

    // ==========================================================================================
    // Sites
    // ==========================================================================================

    private static List<Stair> Plan(Transform parent)
    {
        var list = new List<Stair>();
        void Add(Stair s, string name) { if (s == null) { Debug.LogWarning("[OldStairs] No clear spot for " + name); return; } s.name = name; list.Add(s); }

        var ring = parent.Find("Moss Ring Platform");
        if (ring) Add(PlatformStair(ring), "Stair To The Ring Platform");

        var north = Vector2.up;
        // Up the first ledge (lookout level to the middle level), east of the gorge.
        Add(BestCliff(30f, 22f, x => new Vector2(x, -8f), north, 32f, list), "Ledge Stair East");
        Add(BestCliff(76f, 18f, x => new Vector2(x, -4f), north, 32f, list), "Ledge Stair Far East");
        // Up the second ledge (middle level to the upper level).
        Add(BestCliff(-34f, 14f, x => new Vector2(x, 46f), north, 32f, list), "Upper Stair West");
        Add(BestCliff(-80f, 26f, x => new Vector2(x, 44f), north, 32f, list), "Upper Stair Far West");
        Add(BestCliff(32f, 24f, x => new Vector2(x, 46f), north, 32f, list), "Upper Stair East");
        Add(BestCliff(82f, 16f, x => new Vector2(x, 44f), north, 32f, list), "Upper Stair Far East");
        // Across the gorges.
        Add(BestBridge(-48f, 26f, x => new Vector2(x, OutflowZ(x)), new Vector2(-0.24f, 0.97f).normalized, list), "Bridge To The West Bluff");
        Add(BestBridge(27f, 11f, z => new Vector2(RiverX(z), z), Vector2.right, list), "Middle Bridge");
        Add(BestBridge(94f, 14f, z => new Vector2(RiverX(z), z), Vector2.right, list), "Upper Bridge");
        // Down to the water: out of the river on its south bank.
        Add(BestCliff(-34f, 34f, x => new Vector2(x, OutflowZ(x)), new Vector2(0.28f, -0.96f).normalized, 14f, list, 38f), "River Stair");
        return list;
    }

    // The river's centre line, as laid out in OuterGardenV2Builder.MainRiver.
    private static float OutflowZ(float x) => x > -28f ? Mathf.Lerp(-28f, -18f, Mathf.InverseLerp(-28f, -8f, x)) : x > -58f ? Mathf.Lerp(-34f, -28f, Mathf.InverseLerp(-58f, -28f, x)) : Mathf.Lerp(-47f, -34f, Mathf.InverseLerp(-94f, -58f, x));
    private static float RiverX(float z)
    {
        var p = new[] { new Vector2(2f, 6f), new Vector2(-2f, 17f), new Vector2(6f, 31f), new Vector2(-4f, 47f), new Vector2(4f, 62f), new Vector2(-1f, 90f), new Vector2(7f, 120f) };
        for (int i = 0; i < p.Length - 1; i++) if (z <= p[i + 1].y) return Mathf.Lerp(p[i].x, p[i + 1].x, Mathf.InverseLerp(p[i].y, p[i + 1].y, z));
        return p[p.Length - 1].x;
    }

    /// <summary>From the front of the disc, curving round to land between the rocks on the lookout's edge (as the user drew it).</summary>
    private static Stair PlatformStair(Transform ring)
    {
        var land = new Vector2(3.7f, -32.2f);
        var a = ring.TransformPoint(0f, Ring.DiscTop - 0.05f, Ring.DiscRadius - 0.1f);
        var f = ring.forward;
        var p0 = new Vector2(a.x, a.z); var p1 = p0 + new Vector2(f.x, f.z).normalized * 6f;
        var p2 = land + new Vector2(-0.4f, 6.5f);
        var s = new Stair { bridge = true, width = 2.8f, pillarsAtStart = false, abutStart = false };
        s.line = Resample(t => { float u = 1f - t; return u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * land; });
        float y1 = Ground(land) + 0.06f;
        // Level for a moment at the disc, then an even descent; never under the bank.
        SetHeights(s, t => Mathf.Lerp(a.y, y1, Mathf.InverseLerp(0.05f, 1f, t)), true);
        return s;
    }

    private static List<Vector3> Resample(Func<float, Vector2> curve)
    {
        var fine = Enumerable.Range(0, 401).Select(i => curve(i / 400f)).ToList();
        float len = 0f; var acc = new List<float> { 0f };
        for (int i = 1; i < fine.Count; i++) { len += Vector2.Distance(fine[i - 1], fine[i]); acc.Add(len); }
        int n = Mathf.Max(4, Mathf.RoundToInt(len / Step));
        var line = new List<Vector3>(); int k = 0;
        for (int i = 0; i <= n; i++)
        {
            float d = len * i / n;
            while (k < acc.Count - 2 && acc[k + 1] < d) k++;
            var p = Vector2.Lerp(fine[k], fine[k + 1], Mathf.InverseLerp(acc[k], acc[k + 1], d));
            line.Add(new Vector3(p.x, 0f, p.y));
        }
        return line;
    }

    private static void SetHeights(Stair s, Func<float, float> height, bool clearGround)
    {
        for (int i = 0; i < s.line.Count; i++)
        {
            var p = s.line[i];
            float h = height((float)i / (s.line.Count - 1));
            if (clearGround)
            {
                var r = Right(s, i) * (s.width * 0.4f);
                h = Mathf.Max(h, Mathf.Max(Ground(p.x, p.z), Mathf.Max(Ground(p.x + r.x, p.z + r.z), Ground(p.x - r.x, p.z - r.z))) + 0.05f);
            }
            s.line[i] = new Vector3(p.x, h, p.z);
        }
        // Take the kinks out of the climb.
        for (int pass = 0; pass < 12; pass++)
        for (int i = 1; i < s.line.Count - 1; i++)
        {
            var p = s.line[i]; p.y = Mathf.Max(p.y, (s.line[i - 1].y + s.line[i + 1].y) * 0.5f); s.line[i] = p;
        }
    }

    private static Vector3 Tangent(Stair s, int i)
    {
        var d = s.line[Mathf.Min(s.line.Count - 1, i + 2)] - s.line[Mathf.Max(0, i - 2)];
        return d.normalized;
    }
    private static Vector3 Right(Stair s, int i) { var t = Tangent(s, i); return Vector3.Cross(Vector3.up, new Vector3(t.x, 0f, t.z)).normalized; }

    /// <summary>Distance along a ray where the ground stops climbing (just past the steepest part), or -1.</summary>
    private static float FindLip(Vector2 o, Vector2 d, float max, out float steepest)
    {
        steepest = 0f; float best = 0f;
        for (float t = 0f; t < max; t += 0.25f)
        {
            float sl = (Ground(o + d * (t + 0.25f)) - Ground(o + d * (t - 0.25f))) / 0.5f;
            if (sl > best) { best = sl; steepest = t; }
        }
        if (best < 0.6f) return -1f;
        for (float t = steepest; t < max + 8f; t += 0.25f)
            if ((Ground(o + d * (t + 0.5f)) - Ground(o + d * (t - 0.5f))) < 0.28f) return t;
        return -1f;
    }

    /// <summary>A straight, solid stair up a cliff: from its lip back down at a steady slope until it meets the ground.</summary>
    private static Stair Cliff(Vector2 from, Vector2 up, float reach, float slopeDegrees)
    {
        float lip = FindLip(from, up, reach, out float steep);
        if (lip < 0f) return null;
        float end = lip + 1f, top = Ground(from + up * end) + 0.05f, slope = Mathf.Tan(slopeDegrees * Mathf.Deg2Rad);
        float run = 2f;
        for (; run < 26f; run += 0.25f)
        {
            float h = top - slope * run;
            if (end - run < steep - 1.5f && h <= Mathf.Max(Ground(from + up * (end - run)), -0.35f) + 0.05f) break;
        }
        if (run >= 26f) return null;
        Vector2 a = from + up * (end - run), b = from + up * end;
        float bottom = Mathf.Max(Ground(a), -0.35f) + 0.05f;
        if (top - bottom < 3f || top - bottom > 9.4f) return null; // not a ledge, or it starts in a stream bed
        var s = new Stair { bridge = false, width = 3f };
        s.line = Resample(t => Vector2.Lerp(a, b, t));
        SetHeights(s, t => Mathf.Lerp(bottom, top, t), true);
        return s;
    }

    private static Stair Bridge(Vector2 c, Vector2 across)
    {
        float l1 = FindLip(c, across, 20f, out _), l0 = FindLip(c, -across, 20f, out _);
        if (l0 < 0f || l1 < 0f) return null;
        Vector2 a = c - across * (l0 + 1.2f), b = c + across * (l1 + 1.2f);
        float ya = Ground(a) + 0.05f, yb = Ground(b) + 0.05f;
        var s = new Stair { bridge = true, width = 3f };
        s.line = Resample(t => Vector2.Lerp(a, b, t));
        SetHeights(s, t => Mathf.Lerp(ya, yb, t) + Mathf.Sin(t * Mathf.PI) * 0.9f, true);
        return s;
    }

    private static Stair BestCliff(float want, float spread, Func<float, Vector2> from, Vector2 up, float reach, List<Stair> others, float slope = 31f)
        => Best(want, spread, v => Cliff(from(v), up, reach, slope), others);

    private static Stair BestBridge(float want, float spread, Func<float, Vector2> centre, Vector2 across, List<Stair> others)
        => Best(want, spread, v => Bridge(centre(v), across), others);

    private static Stair Best(float want, float spread, Func<float, Stair> make, List<Stair> others)
    {
        Stair best = null; float score = float.MaxValue;
        for (float o = -spread; o <= spread; o += 1f)
        {
            var s = make(want + o);
            if (s == null) continue;
            if (others.Any(k => k.line.Any(p => (new Vector2(p.x, p.z) - new Vector2(s.line[s.line.Count / 2].x, s.line[s.line.Count / 2].z)).magnitude < 12f))) continue;
            float c = Obstacles(s) * 40f + s.Length * 0.8f + Mathf.Abs(o) * 0.6f;
            if (c < score) { score = c; best = s; }
        }
        if (best != null && Obstacles(best) > 0) Debug.Log($"[OldStairs] NOTE {Obstacles(best)} solid thing(s) stay in the way near {best.line[best.line.Count / 2]}: " + string.Join(", ", ObstacleList(best).Select(c => c.name + " " + c.bounds)));
        return best;
    }

    /// <summary>Rocks, trunks and the like in the walking space (and a landing beyond each end).</summary>
    private static int Obstacles(Stair s) => ObstacleList(s).Count;

    private static HashSet<Collider> ObstacleList(Stair s)
    {
        var found = new HashSet<Collider>();
        void Check(Vector3 p, Vector3 dir)
        {
            var rot = Quaternion.LookRotation(new Vector3(dir.x, 0f, dir.z));
            foreach (var c in Physics.OverlapBox(p + Vector3.up * 1.7f, new Vector3(s.width * 0.5f + 0.25f, 1.3f, 0.6f), rot, ~0, QueryTriggerInteraction.Ignore))
                if (!(c is TerrainCollider) && !(c is CharacterController) && c.name != "Water") found.Add(c);
        }
        for (int i = 0; i < s.line.Count; i += 4) Check(s.line[i], Tangent(s, i));
        for (float d = 1f; d <= 3f; d += 1f)
        {
            var a = s.line[0] - Flat(Tangent(s, 0)) * d; a.y = Mathf.Max(Ground(a.x, a.z), 0f); Check(a, Tangent(s, 0));
            var b = s.line[s.line.Count - 1] + Flat(Tangent(s, s.line.Count - 1)) * d; b.y = Mathf.Max(Ground(b.x, b.z), 0f); Check(b, Tangent(s, s.line.Count - 1));
        }
        return found;
    }

    private static Vector3 Flat(Vector3 v) { v.y = 0f; return v.normalized; }

    // ==========================================================================================
    // Meshes
    // ==========================================================================================

    private static long BuildStair(Stair s, Transform root, System.Random rng, Material stone, Material moss, Material leaf, Material young)
    {
        var origin = s.line[0];
        var go = new GameObject(s.name).transform;
        go.SetParent(root, false);
        go.position = origin;

        var bottom = Bottom(s);
        var body = new Ring.Geo();
        Body(body, s, bottom, 2, 0.12f, true, rng, origin);
        var blocks = new Ring.Geo();
        Steps(blocks, s, rng, origin);
        var trim = new Ring.Geo();
        Kerbs(trim, s, rng, origin);
        var caps = new List<(Vector3 pos, float height)>();
        Pillars(trim, s, rng, origin, caps);
        var cushions = new Ring.Geo();
        Moss(cushions, s, bottom, rng, origin, caps);
        var leaves = new Ring.Geo();
        Ivy(leaves, s, bottom, rng, origin, caps);

        MeshRenderer Part(string name, Mesh mesh, params Material[] mats)
        {
            var p = new GameObject(name);
            p.transform.SetParent(go, false);
            p.AddComponent<MeshFilter>().sharedMesh = OuterGardenV2Builder.SaveMesh(mesh, "Old Stairs - " + s.name + " - " + name);
            var r = p.AddComponent<MeshRenderer>();
            r.sharedMaterials = mats;
            r.shadowCastingMode = name != "Stone" ? ShadowCastingMode.Off : ShadowCastingMode.On;
            r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            return r;
        }
        var mBody = body.ToMesh(true);
        var stoneMesh = Combine(mBody, blocks.ToMesh(false), trim.ToMesh(false));
        var rs = Part("Stone", stoneMesh, stone);
        var rm = Part("Moss", cushions.ToMesh(true), moss);
        var ri = Part("Ivy", leaves.ToMesh(false), leaf, young);

        // Ivy and moss go once they are only a few pixels in the fog; the stone stays as a landmark.
        var lg = go.gameObject.AddComponent<LODGroup>();
        lg.SetLODs(new[] { new LOD(0.13f, new Renderer[] { rs, rm, ri }), new LOD(0.015f, new Renderer[] { rs }) });
        lg.RecalculateBounds();

        // Smooth ramp for the floating player.
        var ramp = new Ring.Geo();
        Body(ramp, s, bottom, 4, 0f, false, rng, origin);
        var rampMesh = ramp.ToMesh(true);
        var col = new GameObject("Ramp Collider");
        col.transform.SetParent(go, false);
        col.AddComponent<MeshCollider>().sharedMesh = OuterGardenV2Builder.SaveMesh(rampMesh, "Old Stairs - " + s.name + " - Collider");
        return stoneMesh.GetIndexCount(0) / 3 + cushions.t.Count / 3 + (leaves.t.Count + leaves.t2.Count) / 3;
    }

    private static Mesh Combine(params Mesh[] parts)
    {
        var m = new Mesh { indexFormat = IndexFormat.UInt16 };
        m.CombineMeshes(parts.Select(p => new CombineInstance { mesh = p, transform = Matrix4x4.identity }).ToArray(), true, true);
        m.RecalculateTangents();
        foreach (var p in parts) Object.DestroyImmediate(p);
        return m;
    }

    /// <summary>Underside height along the line: into the ground, or an arched slab over a gap.</summary>
    private static float[] Bottom(Stair s)
    {
        int n = s.line.Count; var b = new float[n];
        for (int i = 0; i < n; i++)
        {
            var p = s.line[i]; var r = Right(s, i) * (s.width * 0.5f);
            float g = Mathf.Min(Ground(p.x, p.z), Mathf.Min(Ground(p.x + r.x, p.z + r.z), Ground(p.x - r.x, p.z - r.z))) - 0.5f;
            if (!s.bridge) { b[i] = Mathf.Min(g, p.y - 0.6f); continue; }
            float t = (float)i / (n - 1), len = s.Length;
            float a0 = s.abutStart ? Mathf.Pow(1f - Mathf.Clamp01(t * len / (len * 0.45f)), 2.2f) * len * 0.2f : 0f;
            float a1 = s.abutEnd ? Mathf.Pow(1f - Mathf.Clamp01((1f - t) * len / (len * 0.45f)), 2.2f) * len * 0.2f : 0f;
            b[i] = Mathf.Min(p.y - 0.6f, Mathf.Max(g, p.y - 0.75f - a0 - a1));
        }
        return b;
    }

    /// <summary>The mass under the steps: top, two rough side walls, underside and ends. Every face has its own vertices.</summary>
    private static void Body(Ring.Geo g, Stair s, float[] bottom, int stride, float drop, bool rough, System.Random rng, Vector3 origin)
    {
        var idx = new List<int>();
        for (int i = 0; i < s.line.Count - 1; i += stride) idx.Add(i);
        idx.Add(s.line.Count - 1);
        const int V = 4;
        float ox = (float)rng.NextDouble() * 50f;
        Vector3 P(int i, float side, float v)
        {
            var p = s.line[i]; var r = Right(s, i);
            float top = p.y - drop, y = Mathf.Lerp(top, bottom[i], v), w = s.width * 0.5f;
            if (rough)
            {
                // Weathered: bulges, and a wider foot the lower it goes.
                w += -0.06f + v * 0.12f * Mathf.Min(3f, top - bottom[i]) + (Mathf.PerlinNoise(ox + i * 0.17f, y * 0.9f + 20f) - 0.5f) * 0.42f * Mathf.Clamp01(v * 4f);
            }
            var q = p + r * (side * w) - origin; q.y = y - origin.y; return q;
        }
        void Grid(Func<int, int, Vector3> at, int us, int vs, bool flip)
        {
            int b = g.v.Count;
            for (int u = 0; u < us; u++) for (int v = 0; v < vs; v++) { var q = at(u, v); g.v.Add(q); g.uv.Add(new Vector2(u * 0.2f, v * 0.2f)); g.n.Add(Vector3.up); }
            for (int u = 0; u < us - 1; u++) for (int v = 0; v < vs - 1; v++)
            {
                int a = b + u * vs + v, c = a + vs;
                g.t.AddRange(flip ? new[] { a, c, a + 1, a + 1, c, c + 1 } : new[] { a, a + 1, c, c, a + 1, c + 1 });
            }
        }
        int m = idx.Count; const float inv = 1f / (V - 1);
        Grid((u, v) => P(idx[u], v == 0 ? -1f : 1f, 0f), m, 2, true);           // top
        Grid((u, v) => P(idx[u], 1f, v * inv), m, V, true);                     // right side
        Grid((u, v) => P(idx[u], -1f, v * inv), m, V, false);                   // left side
        Grid((u, v) => P(idx[u], v == 0 ? -1f : 1f, 1f), m, 2, false);          // underside
        Grid((u, v) => P(idx[0], u == 0 ? -1f : 1f, v * inv), 2, V, true);      // start
        Grid((u, v) => P(idx[m - 1], u == 0 ? -1f : 1f, v * inv), 2, V, false); // end
    }

    /// <summary>A worn stone block: a box with knocked-off top edges and uneven corners (flat shaded).</summary>
    private static void Block(Ring.Geo g, System.Random rng, Vector3 centre, Quaternion rot, Vector3 size, float wear)
    {
        var h = size * 0.5f; float ch = Mathf.Min(0.07f, size.y * 0.3f);
        Vector3 J() => new Vector3(Range(rng, -wear, wear), Range(rng, -wear, wear) * 0.6f, Range(rng, -wear, wear));
        var ring = new[] { new Vector2(-1, -1), new Vector2(1, -1), new Vector2(1, 1), new Vector2(-1, 1) };
        var lo = ring.Select(c => new Vector3(c.x * h.x, -h.y, c.y * h.z)).ToArray();
        var mid = ring.Select(c => new Vector3(c.x * h.x, h.y - ch, c.y * h.z) + J()).ToArray();
        var top = ring.Select((c, i) => new Vector3(mid[i].x - c.x * Range(rng, 0.6f, 1.6f) * ch, h.y, mid[i].z - c.y * Range(rng, 0.6f, 1.6f) * ch) + Vector3.up * Range(rng, -wear, wear) * 0.4f).ToArray();
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            int k = g.v.Count; var n = rot * Vector3.Cross(b - a, c - a).normalized;
            foreach (var p in new[] { a, b, c, d }) { g.v.Add(centre + rot * p); g.n.Add(n); g.uv.Add(new Vector2((p.x + p.y) * 0.2f, (p.z + p.y) * 0.2f)); }
            g.t.AddRange(new[] { k, k + 1, k + 2, k, k + 2, k + 3 });
        }
        for (int i = 0; i < 4; i++)
        {
            int j = (i + 1) % 4;
            Quad(lo[i], mid[i], mid[j], lo[j]);
            Quad(mid[i], top[i], top[j], mid[j]);
        }
        Quad(top[0], top[3], top[2], top[1]);
    }

    private static int StepCount(Stair s)
    {
        float rise = 0f; for (int i = 1; i < s.line.Count; i++) rise += Mathf.Abs(s.line[i].y - s.line[i - 1].y);
        return Mathf.Max(3, Mathf.Max(Mathf.RoundToInt(rise / 0.24f), Mathf.CeilToInt(s.Length / 1.15f)));
    }

    private static Vector3 At(Stair s, float d, out int i)
    {
        float f = Mathf.Clamp(d / Step, 0f, s.line.Count - 1.001f); i = (int)f;
        return Vector3.Lerp(s.line[i], s.line[i + 1], f - i);
    }

    private static void Steps(Ring.Geo g, Stair s, System.Random rng, Vector3 origin)
    {
        int n = StepCount(s); float tread = s.Length / n;
        for (int k = 0; k < n; k++)
        {
            var p = At(s, (k + 0.5f) * tread, out int i);
            var rot = Quaternion.LookRotation(Flat(Tangent(s, i)));
            int stones = 2 + rng.Next(2);
            // Uneven joints across the step.
            var cuts = new List<float> { -s.width * 0.5f - Range(rng, 0f, 0.14f) };
            for (int j = 1; j < stones; j++) cuts.Add(-s.width * 0.5f + s.width * (j + Range(rng, -0.22f, 0.22f)) / stones);
            cuts.Add(s.width * 0.5f + Range(rng, 0f, 0.14f));
            for (int j = 0; j < stones; j++)
            {
                float w = cuts[j + 1] - cuts[j] - 0.035f, x = (cuts[j] + cuts[j + 1]) * 0.5f;
                float thick = 0.42f;
                var c = p + rot * new Vector3(x, 0f, Range(rng, -0.03f, 0.03f)) + Vector3.up * (0.02f - thick * 0.5f + Range(rng, -0.03f, 0.025f));
                Block(g, rng, c - origin, rot * Quaternion.Euler(Range(rng, -1.2f, 1.2f), Range(rng, -1.5f, 1.5f), Range(rng, -1.2f, 1.2f)), new Vector3(w, thick, tread + 0.1f), 0.03f);
            }
        }
    }

    /// <summary>Broken kerb stones along both edges, some fallen away.</summary>
    private static void Kerbs(Ring.Geo g, Stair s, System.Random rng, Vector3 origin)
    {
        foreach (float side in new[] { -1f, 1f })
        {
            float d = s.pillarsAtStart ? 0.75f : 1.2f, stop = s.Length - (s.pillarsAtEnd ? 0.75f : 0.3f);
            while (d < stop - 0.4f)
            {
                float len = Mathf.Min(Range(rng, 0.65f, 1.3f), stop - d);
                if (rng.NextDouble() > 0.2)
                {
                    float hgt = Range(rng, 0.42f, 0.62f);
                    var p = At(s, d + len * 0.5f, out int i);
                    var rot = Quaternion.LookRotation(Tangent(s, i)) * Quaternion.Euler(Range(rng, -2f, 2f), Range(rng, -4f, 4f), Range(rng, -4f, 4f));
                    Block(g, rng, p + Right(s, i) * (side * (s.width * 0.5f + 0.03f)) + Vector3.up * (hgt * 0.5f - 0.12f) - origin, rot, new Vector3(Range(rng, 0.3f, 0.38f), hgt, len - 0.05f), 0.05f);
                }
                d += len;
            }
        }
    }

    private static void Pillars(Ring.Geo g, Stair s, System.Random rng, Vector3 origin, List<(Vector3, float)> caps)
    {
        void Pair(int i)
        {
            var p = s.line[i]; var rot = Quaternion.LookRotation(Flat(Tangent(s, i)));
            foreach (float side in new[] { -1f, 1f })
            {
                var c = p + rot * new Vector3(side * (s.width * 0.5f + 0.16f), 0f, 0f);
                float y = Mathf.Min(p.y, Ground(c.x, c.z)) - 0.5f, w = 0.68f;
                float target = p.y + (rng.NextDouble() < 0.4 ? Range(rng, 0.7f, 1.0f) : Range(rng, 1.4f, 1.9f)); // some have lost their top
                while (y < target)
                {
                    float hh = Range(rng, 0.4f, 0.55f);
                    Block(g, rng, new Vector3(c.x + Range(rng, -0.03f, 0.03f), y + hh * 0.5f, c.z + Range(rng, -0.03f, 0.03f)) - origin, rot * Quaternion.Euler(0f, Range(rng, -6f, 6f), 0f), new Vector3(w, hh + 0.03f, w), 0.04f);
                    y += hh; w = Mathf.Max(0.5f, w - 0.035f);
                }
                if (target > p.y + 1.3f) { Block(g, rng, new Vector3(c.x, y + 0.08f, c.z) - origin, rot, new Vector3(w + 0.2f, 0.2f, w + 0.2f), 0.03f); y += 0.18f; }
                caps.Add((new Vector3(c.x, y, c.z), y - p.y));
            }
        }
        if (s.pillarsAtStart) Pair(1);
        if (s.pillarsAtEnd) Pair(s.line.Count - 2);
    }

    /// <summary>A soft, ragged cushion of moss lying on a surface.</summary>
    private static void Cushion(Ring.Geo g, System.Random rng, Vector3 p, Vector3 normal, Vector3 along, float rx, float rz, float height)
    {
        const int N = 9;
        var a = Vector3.ProjectOnPlane(along, normal).normalized; var c = Vector3.Cross(normal, a);
        int b = g.v.Count;
        void V(Vector3 q) { g.v.Add(q); g.n.Add(normal); g.uv.Add(new Vector2(q.x, q.z)); }
        V(p + normal * height);
        var rag = Enumerable.Range(0, N).Select(_ => Range(rng, 0.65f, 1.2f)).ToArray();
        for (int ring = 0; ring < 2; ring++)
        for (int i = 0; i < N; i++)
        {
            float t = i * Mathf.PI * 2f / N, r = rag[i] * (ring == 0 ? 0.68f : 1f);
            V(p + (a * (Mathf.Cos(t) * rz) + c * (Mathf.Sin(t) * rx)) * r + normal * (ring == 0 ? height * Range(rng, 0.65f, 0.95f) : -0.03f));
        }
        for (int i = 0; i < N; i++)
        {
            int j = (i + 1) % N, i1 = b + 1 + i, j1 = b + 1 + j, i2 = i1 + N, j2 = j1 + N;
            g.t.AddRange(new[] { b, i1, j1, i1, i2, j1, j1, i2, j2 });
        }
    }

    /// <summary>Moss in the corners of the steps, thickest at the sides where nobody walks, on the kerbs and pillars, and down the walls.</summary>
    private static void Moss(Ring.Geo g, Stair s, float[] bottom, System.Random rng, Vector3 origin, List<(Vector3 pos, float height)> caps)
    {
        int n = StepCount(s); float tread = s.Length / n, seed = (float)rng.NextDouble() * 100f;
        for (int k = 0; k < n; k++)
        {
            float patch = Mathf.PerlinNoise(seed + k * tread * 0.35f, 3f);
            int count = Mathf.RoundToInt(Mathf.Lerp(1f, 4.5f, patch) * Mathf.Lerp(0.8f, 1.5f, Mathf.InverseLerp(0.4f, 1.1f, tread)));
            for (int c = 0; c < count; c++)
            {
                // Pushed out towards the kerbs.
                float x = Mathf.Sign(Range(rng, -1f, 1f)) * (1f - Mathf.Pow((float)rng.NextDouble(), 1.7f) * 0.95f) * (s.width * 0.5f - 0.1f);
                var p = At(s, (k + 0.5f) * tread, out int i);
                var f = Flat(Tangent(s, i));
                p += Right(s, i) * x + f * Range(rng, -0.42f, 0.42f) * tread + Vector3.up * 0.015f;
                Cushion(g, rng, p - origin, Vector3.up, f, Range(rng, 0.2f, 0.5f), Mathf.Min(Range(rng, 0.14f, 0.34f), tread * 0.5f), Range(rng, 0.035f, 0.07f));
            }
        }
        foreach (float side in new[] { -1f, 1f })
        {
            int kerb = Mathf.RoundToInt(s.Length * 1.3f), wall = Mathf.RoundToInt(s.Length * 2.2f);
            for (int k = 0; k < kerb; k++)
            {
                var p = At(s, Range(rng, 0.8f, s.Length - 0.8f), out int i);
                Cushion(g, rng, p + Right(s, i) * (side * (s.width * 0.5f + 0.03f)) + Vector3.up * 0.36f - origin, (Vector3.up + Right(s, i) * (side * 0.25f)).normalized, Tangent(s, i), Range(rng, 0.16f, 0.25f), Range(rng, 0.25f, 0.6f), Range(rng, 0.08f, 0.16f));
            }
            for (int k = 0; k < wall; k++)
            {
                var p = At(s, Range(rng, 0.2f, s.Length - 0.2f), out int i);
                float depth = p.y - bottom[i], dn = Mathf.Pow((float)rng.NextDouble(), 1.4f) * Mathf.Min(depth, 4f);
                float foot = Mathf.Clamp01(dn / Mathf.Max(0.5f, depth)) * 0.12f * Mathf.Min(3f, depth);
                Cushion(g, rng, p + Right(s, i) * (side * (s.width * 0.5f + foot + 0.02f)) + Vector3.down * (dn + 0.1f) - origin, Right(s, i) * side, Vector3.up, Range(rng, 0.25f, 0.6f), Range(rng, 0.3f, 0.75f), Range(rng, 0.08f, 0.16f));
            }
        }
        foreach (var (pos, height) in caps)
        {
            Cushion(g, rng, pos - origin, Vector3.up, Vector3.forward, 0.34f, 0.34f, 0.09f);
            for (int k = 0; k < 3; k++)
            {
                float a = rng.Next(4) * Mathf.PI * 0.5f; var o = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                var q = Quaternion.LookRotation(Flat(s.line[1] - s.line[0])) * o;
                Cushion(g, rng, pos + q * 0.31f + Vector3.down * Range(rng, 0.2f, Mathf.Max(0.3f, height)) - origin, q, Vector3.up, Range(rng, 0.14f, 0.24f), Range(rng, 0.16f, 0.32f), 0.05f);
            }
        }
    }

    /// <summary>Ivy in drifts over the kerbs and down the walls, a little creeping onto the steps, strands under the edges.</summary>
    private static void Ivy(Ring.Geo g, Stair s, float[] bottom, System.Random rng, Vector3 origin, List<(Vector3 pos, float height)> caps)
    {
        float seed = (float)rng.NextDouble() * 100f;
        foreach (float side in new[] { -1f, 1f })
        {
            int cards = Mathf.RoundToInt(s.Length * 30f);
            for (int k = 0; k < cards; k++)
            {
                float d = Range(rng, 0f, s.Length);
                float patch = Mathf.PerlinNoise(seed + d * 0.28f, side * 7f + 30f);
                if (patch < Range(rng, 0.18f, 0.62f)) continue;
                var p = At(s, d, out int i);
                var outw = Right(s, i) * side;
                float roll = (float)rng.NextDouble();
                if (roll < 0.3f) // over the kerb
                    Ring.LeafCard(g, rng, p + outw * (s.width * 0.5f + Range(rng, -0.16f, 0.2f)) + Vector3.up * Range(rng, 0.34f, 0.54f) - origin, (Vector3.up + outw * Range(rng, -0.4f, 0.7f)).normalized, Range(rng, 0.38f, 0.62f), 0.4f);
                else if (roll < 0.42f) // creeping in over the step
                    Ring.LeafCard(g, rng, p + outw * (s.width * 0.5f - Range(rng, 0.2f, 0.6f)) + Vector3.up * Range(rng, 0.05f, 0.1f) - origin, Vector3.up, Range(rng, 0.3f, 0.5f), 0.18f);
                else // down the wall
                {
                    float wall = Mathf.Min(p.y + 0.4f - bottom[i], 4.5f * patch);
                    float dn = Mathf.Pow((float)rng.NextDouble(), 1.3f) * wall;
                    float foot = Mathf.Clamp01((dn - 0.4f) / Mathf.Max(0.5f, p.y - bottom[i])) * 0.12f * Mathf.Min(3f, p.y - bottom[i]);
                    Ring.LeafCard(g, rng, p + outw * (s.width * 0.5f + 0.2f + foot + Range(rng, 0f, 0.12f)) + Vector3.up * (0.4f - dn) - origin, outw, Range(rng, 0.42f, 0.72f), 0.45f);
                }
            }
            int strands = Mathf.RoundToInt(s.Length * (s.bridge ? 2.2f : 0.8f));
            for (int k = 0; k < strands; k++)
            {
                var p = At(s, Range(rng, 0.3f, s.Length - 0.3f), out int i);
                var outw = Right(s, i) * side;
                var top = p + outw * (s.width * 0.5f + 0.24f) + Vector3.up * 0.2f;
                float len = Mathf.Min(top.y - Mathf.Max(Ground(top.x, top.z), 0f) - 0.1f, Range(rng, 0.8f, s.bridge ? 3f : 1.6f));
                if (len > 0.5f) Ring.Strand(g, rng, top - origin, len, outw, k % 4 != 0);
            }
        }
        foreach (var (pos, height) in caps)
        for (int k = 0; k < 26; k++)
        {
            float a = Range(rng, 0f, Mathf.PI * 2f), dn = Mathf.Pow((float)rng.NextDouble(), 1.4f) * height;
            var o = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
            if (dn < 0.12f) Ring.LeafCard(g, rng, pos + o * Range(rng, 0f, 0.35f) + Vector3.up * 0.05f - origin, Vector3.up, Range(rng, 0.35f, 0.55f), 0.3f);
            else Ring.LeafCard(g, rng, pos + o * 0.42f + Vector3.down * dn - origin, o, Range(rng, 0.32f, 0.52f), 0.35f);
        }
    }

    private static Material StoneMaterial()
    {
        string path = OuterGardenV2Builder.Art + "/Materials/Old Stair Stone.mat";
        var src = AssetDatabase.LoadAssetAtPath<Material>(OuterGardenV2Builder.Art + "/Materials/TSI_Stone_Ruins_1A (V2 Wet Rock).mat");
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null) { m = new Material(src); AssetDatabase.CreateAsset(m, path); }
        else { m.shader = src.shader; m.CopyPropertiesFromMaterial(src); }
        m.shaderKeywords = src.shaderKeywords;
        m.SetTexture("_DetailMask", null);              // that mask is laid out for the pack's own ruins
        m.SetColor("_BaseTint", new Color(0.58f, 0.63f, 0.53f)); // damp, greenish; the moss itself is modelled (Moss)
        EditorUtility.SetDirty(m);
        return m;
    }

    // ==========================================================================================
    // Plants in the way
    // ==========================================================================================

    /// <summary>Boulders standing right on a stair's centre line come out: collider and baked rock.</summary>
    private static int ClearRocks(Transform parent, List<Stair> stairs)
    {
        var rocks = new HashSet<Collider>();
        foreach (var s in stairs)
        for (int i = 5; i < s.line.Count - 5; i += 2)
            foreach (var c in Physics.OverlapCapsule(s.line[i] + Vector3.up * 1.05f, s.line[i] + Vector3.up * 2.2f, 1f, ~0, QueryTriggerInteraction.Ignore))
                if (c.name.StartsWith("TSI_Cliff") || c.name.StartsWith("TSI_Rock")) rocks.Add(c);
        foreach (var c in rocks)
        {
            var cb = c.bounds; int gone = 0;
            foreach (var rend in parent.GetComponentsInChildren<InstancedSceneryRenderer>(true))
                gone += Filter(rend, (m, mb) =>
                {
                    var wc = m.MultiplyPoint3x4(mb.center);
                    return (wc - cb.center).magnitude < 1.5f && mb.size.magnitude * m.lossyScale.y > cb.size.magnitude * 0.6f;
                });
            Debug.Log($"[OldStairs] Boulder {c.name} at {cb.center} taken out ({gone} baked pieces).");
            Object.DestroyImmediate(c.gameObject);
        }
        Physics.SyncTransforms();
        return rocks.Count;
    }

    /// <summary>Takes baked plants that would poke through the steps, or bury their ends, out of the scenery data.</summary>
    private static int ClearPlants(Transform parent, List<Stair> stairs)
    {
        // Coarse lookup of the stairs' points.
        var pts = new List<(Vector3 p, float r, bool landing)>();
        foreach (var s in stairs)
        {
            for (int i = 0; i < s.line.Count; i += 2) pts.Add((s.line[i], s.width * 0.5f + 0.25f, false));
            foreach (float d in new[] { 0.8f, 1.8f, 2.8f })
            {
                var a = s.line[0] - Flat(Tangent(s, 0)) * d; a.y = Ground(a.x, a.z);
                var b = s.line[s.line.Count - 1] + Flat(Tangent(s, s.line.Count - 1)) * d; b.y = Ground(b.x, b.z);
                pts.Add((a, s.width * 0.5f + 0.2f, true)); pts.Add((b, s.width * 0.5f + 0.2f, true));
            }
        }
        int removed = 0;
        foreach (var rend in parent.GetComponentsInChildren<InstancedSceneryRenderer>(true))
        {
            removed += Filter(rend, (m, b) => InTheWay(m, b, pts));
        }
        return removed;
    }

    /// <summary>Removes the baked instances that match; returns how many went.</summary>
    internal static int Filter(InstancedSceneryRenderer rend, Func<Matrix4x4, Bounds, bool> match) => Filter(rend, (Mesh mesh, Matrix4x4 m) => match(m, mesh.bounds));

    internal static int Filter(InstancedSceneryRenderer rend, Func<Mesh, Matrix4x4, bool> match)
    {
        var data = rend.data;
        if (data == null) return 0;
        var all = data.DecodeMatrices();
        if (all == null) return 0;
        var keep = new List<Matrix4x4>(all.Length);
        var ranges = (InstancedSceneryData.Range[])data.ranges.Clone();
        for (int r = 0; r < ranges.Length; r++)
        {
            var rg = ranges[r]; var mesh = data.batches[rg.batch].mesh;
            int start = keep.Count;
            for (int i = rg.start; i < rg.start + rg.count; i++)
                if (mesh == null || !match(mesh, all[i])) keep.Add(all[i]);
            rg.start = start; rg.count = keep.Count - start;
            ranges[r] = rg;
        }
        int removed = all.Length - keep.Count;
        if (removed == 0) return 0;
        data.ranges = ranges;
        data.EncodeMatrices(keep);
        EditorUtility.SetDirty(data);
        rend.Load();
        return removed;
    }
    private static bool InTheWay(Matrix4x4 m, Bounds b, List<(Vector3 p, float r, bool landing)> pts)
    {
        var pivot = (Vector3)m.GetColumn(3);
        float scale = m.lossyScale.y;
        if (b.size.y * scale > 9f) return false; // trees: the site search already keeps clear of trunks
        float spread = Mathf.Min(0.9f, Mathf.Max(b.extents.x, b.extents.z) * scale * 0.55f);
        float lo = float.MaxValue, hi = float.MinValue;
        for (int k = 0; k < 8; k++)
        {
            float y = m.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((k & 1) * 2 - 1, (k & 2) - 1, (k & 4) / 2 - 1))).y;
            lo = Mathf.Min(lo, y); hi = Mathf.Max(hi, y);
        }
        foreach (var (p, r, landing) in pts)
        {
            float dx = pivot.x - p.x, dz = pivot.z - p.z, rr = r + spread;
            if (dx * dx + dz * dz > rr * rr) continue;
            // Low cover (grass, leaf litter) may stay on the landings.
            if (hi > p.y + (landing ? 0.45f : -0.05f) && lo < p.y + 2.8f) return true;
        }
        return false;
    }
}
