using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// <summary>
/// Zaman copy of Cloud Garden: rebuilds the rope bridges clear of the clouds, keeps ivy off the
/// walkways, and adds small butterflies over the gardens.
///
/// The bridges were laid over the island formula, but the finished cloud meshes bulge past it and
/// swallowed planks. Here the real cloud colliders are measured and each bridge is built fresh on one
/// smooth line between the original landings (moving the old planks left some standing on edge where
/// the old deck jumped). Saved as new meshes in BridgeDir, so it can be run again after any island change.
/// </summary>
public static partial class CloudGardenBuilder
{
    private const string BridgeDir = ZamanAssets + "/Bridge Fix";
    private const string FlockName = "Garden Butterflies";
    private static readonly string[] BridgeNames = { "Rope Bridge Blossom-Spring", "Rope Bridge Blossom-Grove" };

    /// <summary>A bridge's centre line in plan, with the walkway height sampled along it.</summary>
    private class Walkway
    {
        public Vector3 Start, Dir, Side;
        public float Length;
        public float[] Old, New;

        public float Along(Vector3 p) => Vector3.Dot(new Vector3(p.x - Start.x, 0f, p.z - Start.z), Dir);
        public float Across(Vector3 p) => Vector3.Dot(new Vector3(p.x - Start.x, 0f, p.z - Start.z), Side);

        public float Sample(float[] a, float s)
        {
            float f = Mathf.Clamp01(s / Length) * (a.Length - 1);
            int i = Mathf.Min((int)f, a.Length - 2);
            return Mathf.Lerp(a[i], a[i + 1], f - i);
        }

        /// <summary>A point on the finished deck, <paramref name="across"/> metres to its side.</summary>
        public Vector3 Deck(float s, float across = 0f)
        {
            Vector3 p = Start + Dir * s + Side * across;
            p.y = Sample(New, s);
            return p;
        }

        public Quaternion Facing(float s) =>
            Quaternion.LookRotation(Deck(Mathf.Min(s + 0.15f, Length)) - Deck(Mathf.Max(s - 0.15f, 0f)), Vector3.up);
    }

    private static string BridgeMesh(string name, string suffix) => Dir + "/Meshes/CG_" + name.Replace(' ', '_') + suffix + ".asset";

    /// <summary>Reads the original deck line back from the bridge's collider (four vertices a row).</summary>
    private static Walkway ReadWalkway(Transform bridge)
    {
        Vector3[] v = AssetDatabase.LoadAssetAtPath<UnityEngine.Mesh>(BridgeMesh(bridge.name, "_Collider")).vertices;
        int rows = v.Length / 4;
        System.Func<int, Vector3> Mid = k => bridge.position + (v[k * 4] + v[k * 4 + 1]) * 0.5f + Vector3.down * 0.04f;
        Vector3 a = Mid(0), d = Mid(rows - 1) - a;
        d.y = 0f;
        var w = new Walkway { Start = a, Length = d.magnitude, Dir = d.normalized, Old = new float[rows * 4 - 3] };
        w.Side = Vector3.Cross(Vector3.up, w.Dir);
        for (int i = 0; i < w.Old.Length; i++)
            w.Old[i] = Mathf.Lerp(Mid(i / 4).y, Mid(Mathf.Min(i / 4 + 1, rows - 1)).y, i % 4 / 4f);
        return w;
    }

    [MenuItem(HeroMenu + "Fix Bridges", priority = 70)]
    public static void FixBridgesMenu()
    {
        if (!HeroReady()) return;
        FixBridges();
        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        EditorSceneManager.SaveOpenScenes();
        AssetDatabase.SaveAssets();
    }

    private static List<MeshCollider> CloudGrounds()
    {
        var o = new List<MeshCollider>();
        foreach (Transform t in GameObject.Find("Cloud Islands").transform)
        {
            Transform cloud = t.Find("Cloud_" + t.name);
            if (cloud != null && cloud.TryGetComponent(out MeshCollider c) && c.enabled) o.Add(c);
        }

        return o;
    }

    private static float GroundAt(List<MeshCollider> grounds, float x, float z)
    {
        float best = float.MinValue;
        foreach (MeshCollider c in grounds)
            if (c.Raycast(new Ray(new Vector3(x, 80f, z), Vector3.down), out RaycastHit h, 200f)) best = Mathf.Max(best, h.point.y);
        return best;
    }

    /// <summary>The highest cloud under the full width of a plank centred at <paramref name="p"/>.</summary>
    private static float GroundAcross(Walkway w, List<MeshCollider> grounds, Vector3 p)
    {
        float best = float.MinValue;
        for (int j = -2; j <= 2; j++)
        {
            Vector3 q = p + w.Side * (j * DeckWidth * 0.25f);
            best = Mathf.Max(best, GroundAt(grounds, q.x, q.z));
        }

        return best;
    }

    private static void FixBridges()
    {
        EnsureFolder(BridgeDir);
        Physics.SyncTransforms();
        Transform islands = GameObject.Find("Cloud Islands").transform;
        List<MeshCollider> grounds = CloudGrounds();
        var ways = new List<Walkway>();
        foreach (string name in BridgeNames)
        {
            Transform bridge = islands.Find(name);
            Walkway w = ReadWalkway(bridge);
            RaiseWalkway(w, grounds);
            ways.Add(w);

            bridge.GetComponent<MeshFilter>().sharedMesh = BridgeVisual(w, bridge, grounds);
            var col = bridge.GetComponent<MeshCollider>();
            UnityEngine.Mesh colMesh = BridgeCollider(w, bridge, grounds);
            col.sharedMesh = null;
            col.sharedMesh = colMesh;

            float steepest = 0f, step = w.Length / (w.New.Length - 1);
            for (int i = 1; i < w.New.Length; i++) steepest = Mathf.Max(steepest, Mathf.Abs(w.New[i] - w.New[i - 1]) / step);
            Debug.Log("[Bridges] " + name + ": rebuilt, steepest " + (Mathf.Atan(steepest) * Mathf.Rad2Deg).ToString("0") + " degrees.");
        }

        Physics.SyncTransforms();
        foreach (Transform t in islands)
            foreach (string child in new[] { "Ivy", "Vines" })
            {
                Transform plant = t.Find(child);
                if (plant != null) ClearWalkways(plant.GetComponent<MeshFilter>(), ways);
            }
    }

    /// <summary>The lowest smooth line that clears the cloud everywhere across the deck and is never too steep to walk.</summary>
    private static void RaiseWalkway(Walkway w, List<MeshCollider> grounds)
    {
        const float Clearance = 0.12f, MaxSlope = 0.5f, Soft = 1.2f;
        int n = w.Old.Length;
        float step = w.Length / (n - 1);
        var need = new float[n];
        Vector3 z = w.Start + w.Dir * w.Length;
        float startY = GroundAt(grounds, w.Start.x, w.Start.z) + Clearance, endY = GroundAt(grounds, z.x, z.z) + Clearance;
        float sag = w.Length * 0.05f + 0.4f;
        for (int i = 0; i < n; i++)
        {
            // A plain hanging curve. The old deck line is not used: it has steps where it met the island formula.
            float t = i / (n - 1f);
            need[i] = Mathf.Lerp(startY, endY, t) - sag * 4f * t * (1f - t);
            for (int j = -2; j <= 2; j++)
            {
                Vector3 p = w.Start + w.Dir * (i * step) + w.Side * (j * DeckWidth * 0.25f);
                need[i] = Mathf.Max(need[i], GroundAt(grounds, p.x, p.z) + Clearance);
            }
        }

        int reach = Mathf.CeilToInt(Soft / step);
        var hull = new float[n];
        for (int i = 0; i < n; i++)
        {
            hull[i] = need[i];
            for (int j = 0; j < n; j++) hull[i] = Mathf.Max(hull[i], need[j] - MaxSlope * Mathf.Max(0, Mathf.Abs(i - j) - reach) * step);
        }

        // Averaging over the same reach rounds the corners and still stays above the cloud.
        w.New = new float[n];
        for (int i = 0; i < n; i++)
        {
            float sum = 0f;
            for (int j = -reach; j <= reach; j++) sum += hull[Mathf.Clamp(i + j, 0, n - 1)];
            w.New[i] = Mathf.Max(sum / (2 * reach + 1), need[i]);
        }
    }

    /// <summary>Planks, gateways and ropes, all laid along the finished deck line.</summary>
    private static UnityEngine.Mesh BridgeVisual(Walkway w, Transform bridge, List<MeshCollider> grounds)
    {
        var rng = new System.Random(bridge.name.Length);
        System.Func<float, float, float> U = (lo, hi) => lo + (float)rng.NextDouble() * (hi - lo);
        System.Func<Vector3, Vector3> L = p => p - bridge.position;
        var v = new List<Vector3>();
        var n = new List<Vector3>();
        var uv = new List<Vector2>();
        var wood = new List<int>();
        var rope = new List<int>();

        // Planks, spaced along the slope so the gaps stay even where the deck climbs.
        const float Pitch = 0.36f, Fine = 0.02f;
        float walked = Pitch;
        for (float s = 0f; s <= w.Length; s += Fine)
        {
            walked += Vector3.Distance(w.Deck(s), w.Deck(Mathf.Min(s + Fine, w.Length)));
            if (walked < Pitch) continue;
            walked -= Pitch;
            Quaternion rot = w.Facing(s) * Quaternion.Euler(U(-1f, 1f), U(-2f, 2f), U(-0.8f, 0.8f));
            var size = new Vector3(DeckWidth + U(-0.1f, 0.06f), 0.07f, 0.27f + U(-0.02f, 0.02f));
            AddBox(v, n, uv, wood, L(w.Deck(s, U(-0.03f, 0.03f))), rot, size, rng.Next(6), false);

            // AddBox leaves out the bottom face, but this deck is seen from below: mirror the top (the first of its five quads).
            int top = v.Count - 20, under = v.Count;
            for (int k = 0; k < 4; k++)
            {
                v.Add(v[top + k] - rot * Vector3.up * size.y);
                n.Add(rot * Vector3.down);
                uv.Add(uv[top + k]);
            }

            int face = wood.Count - 30;
            for (int k = face; k < face + 6; k += 3)
                wood.AddRange(new[] { wood[k] - top + under, wood[k + 2] - top + under, wood[k + 1] - top + under });
        }

        // A gateway at each end.
        const float PostOut = 0.25f, PostAcross = DeckWidth * 0.5f + 0.16f;
        Quaternion level = Quaternion.LookRotation(w.Dir);
        for (int end = 0; end < 2; end++)
        {
            float s = end == 0 ? -PostOut : w.Length + PostOut;
            for (int g = -1; g <= 1; g += 2)
            {
                Vector3 p = w.Deck(s, g * PostAcross);
                float ground = GroundAt(grounds, p.x, p.z);
                if (ground < p.y - 3f) ground = p.y;
                Vector3 bottom = new Vector3(p.x, ground - 0.6f, p.z), top = p + Vector3.up * 2.35f;
                AddBox(v, n, uv, wood, L((bottom + top) * 0.5f), level * Quaternion.Euler(0f, U(-3f, 3f), 0f), new Vector3(0.2f, top.y - bottom.y, 0.2f), 6 + (g + 1) / 2, true);
                AddBox(v, n, uv, wood, L(top + Vector3.up * 0.04f), level * Quaternion.Euler(0f, 45f, 0f), new Vector3(0.17f, 0.08f, 0.17f), 7, true);
                AddRing(v, n, uv, rope, L(p + Vector3.up * RailHeight), 0.14f, 0.035f);
                AddRing(v, n, uv, rope, L(p + Vector3.up * 0.12f), 0.14f, 0.035f);
            }

            AddBox(v, n, uv, wood, L(w.Deck(s) + Vector3.up * 2.2f), level, new Vector3(DeckWidth + 0.75f, 0.16f, 0.18f), 3, false);
        }

        // Handrails, the ropes under the plank ends, and hangers between them.
        const int Seg = 64;
        for (int g = -1; g <= 1; g += 2)
        {
            var rail = new List<Vector3>();
            var under = new List<Vector3>();
            for (int k = 0; k <= Seg; k++)
            {
                float t = k / (float)Seg;
                rail.Add(L(w.Deck(Mathf.Lerp(-PostOut, w.Length + PostOut, t), g * PostAcross) + Vector3.up * (RailHeight - 0.6f * t * (1f - t))));
                under.Add(L(w.Deck(w.Length * t, g * (DeckWidth * 0.5f - 0.1f)) + Vector3.down * 0.07f));
            }

            AddTube(v, n, uv, rope, rail, 0.04f, 6);
            AddTube(v, n, uv, rope, under, 0.045f, 6);
            for (int k = 2; k < Seg - 1; k += 3)
            {
                Vector3 hi = rail[k], lo = under[k] + Vector3.up * 0.08f;
                AddTube(v, n, uv, rope, new List<Vector3> { lo, Vector3.Lerp(lo, hi, 0.5f) + w.Dir * 0.015f, hi }, 0.022f, 4);
            }
        }

        var mesh = new UnityEngine.Mesh();
        mesh.SetVertices(v);
        mesh.SetNormals(n);
        mesh.SetUVs(0, uv);
        mesh.subMeshCount = 2;
        mesh.SetTriangles(wood, 0);
        mesh.SetTriangles(rope, 1);
        AddRamps(w, bridge, mesh, true, grounds);
        return SaveBridge(mesh, bridge, "");
    }

    /// <summary>Invisible collider: the deck ribbon with a waist-high wall on each side.</summary>
    private static UnityEngine.Mesh BridgeCollider(Walkway w, Transform bridge, List<MeshCollider> grounds)
    {
        const int Seg = 96;
        var v = new List<Vector3>();
        var tris = new List<int>();
        for (int k = 0; k <= Seg; k++)
        {
            for (int c = 0; c < 4; c++)
                v.Add(w.Deck(w.Length * k / Seg, (c % 2 * 2 - 1) * DeckWidth * 0.5f) + Vector3.up * (c < 2 ? 0.04f : 1f) - bridge.position);
            if (k == 0) continue;
            int a = (k - 1) * 4, b = k * 4;
            tris.AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
            tris.AddRange(new[] { a, a + 2, b, b, a + 2, b + 2, a, b, a + 2, b, b + 2, a + 2 });
            tris.AddRange(new[] { a + 1, b + 1, a + 3, b + 1, b + 3, a + 3, a + 1, a + 3, b + 1, b + 1, a + 3, b + 3 });
        }

        var mesh = new UnityEngine.Mesh();
        mesh.SetVertices(v);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        AddRamps(w, bridge, mesh, false, grounds);
        return SaveBridge(mesh, bridge, "_Collider");
    }

    private static UnityEngine.Mesh SaveBridge(UnityEngine.Mesh mesh, Transform bridge, string suffix)
    {
        mesh.RecalculateBounds();
        string file = System.IO.Path.GetFileName(BridgeMesh(bridge.name, suffix));
        mesh.name = System.IO.Path.GetFileNameWithoutExtension(file);
        return SaveAsset(mesh, BridgeDir + "/" + file);
    }

    /// <summary>A few planks leading down from each raised end to the meadow: the player can only step up 0.3 m.</summary>
    private static void AddRamps(Walkway w, Transform bridge, UnityEngine.Mesh mesh, bool planks, List<MeshCollider> grounds)
    {
        const int Count = 4;
        const float Pitch = 0.36f;
        var v = new List<Vector3>(mesh.vertices);
        var n = new List<Vector3>(mesh.normals);
        var uv = new List<Vector2>();
        mesh.GetUVs(0, uv);
        var tris = new List<int>(mesh.GetTriangles(0));
        for (int end = 0; end < 2; end++)
        {
            Vector3 outward = end == 0 ? -w.Dir : w.Dir;
            Vector3 from = w.Start + (end == 0 ? Vector3.zero : w.Dir * w.Length);
            from.y = w.New[end == 0 ? 0 : w.New.Length - 1];
            Vector3 foot = from + outward * (Pitch * Count);
            float footY = GroundAcross(w, grounds, foot) + 0.06f;
            var line = new List<Vector3> { from };
            for (int i = 1; i <= Count; i++)
            {
                Vector3 p = from + outward * (Pitch * i);
                p.y = Mathf.Max(Mathf.Lerp(from.y, footY, i / (float)Count), GroundAcross(w, grounds, p) + 0.06f);
                line.Add(p);
            }

            if (planks)
            {
                for (int i = 1; i <= Count; i++)
                {
                    Vector3 ahead = line[i] - line[i - 1];
                    Quaternion rot = Quaternion.LookRotation(ahead.normalized, Vector3.up) * Quaternion.Euler(0f, i % 2 * 3f - 1.5f, 0f);
                    AddBox(v, n, uv, tris, line[i] - bridge.position, rot, new Vector3(DeckWidth - 0.06f, 0.07f, 0.27f), (i + end) % 6, false);
                }

                continue;
            }

            // The collider runs on into the ground, so there is no lip at the foot.
            // On a sideways slope the last plank stands higher, so the run-out grows with it to stay walkable.
            float drop = line[Count].y - GroundAt(grounds, foot.x, foot.z) + 0.1f;
            Vector3 last = line[Count] + outward * Mathf.Max(0.35f, drop * 2.5f);
            last.y = GroundAt(grounds, last.x, last.z) - 0.1f;
            line.Add(last);
            for (int i = 0; i < line.Count; i++)
            {
                for (int s = -1; s <= 1; s += 2)
                {
                    v.Add(line[i] + w.Side * (s * DeckWidth * 0.5f) + Vector3.up * 0.04f - bridge.position);
                    n.Add(Vector3.up);
                }

                if (i == 0) continue;
                int d = v.Count - 1;
                tris.AddRange(end == 0
                    ? new[] { d - 3, d - 2, d - 1, d - 2, d, d - 1 }
                    : new[] { d - 3, d - 1, d - 2, d - 2, d - 1, d });
            }
        }

        mesh.SetVertices(v);
        mesh.SetNormals(n);
        if (planks) mesh.SetUVs(0, uv);
        mesh.SetTriangles(tris, 0);
        if (planks) mesh.RecalculateTangents();
    }

    /// <summary>Removes every leaf or strand that reaches into a walkway.</summary>
    private static void ClearWalkways(MeshFilter filter, List<Walkway> ways)
    {
        // Always cut from the full plant, not from an earlier cut.
        string path = AssetDatabase.GetAssetPath(filter.sharedMesh), file = System.IO.Path.GetFileName(path);
        UnityEngine.Mesh source = filter.sharedMesh;
        if (path.StartsWith(BridgeDir))
        {
            source = AssetDatabase.LoadAssetAtPath<UnityEngine.Mesh>(ZamanAssets + "/" + file);
            if (source == null) source = AssetDatabase.LoadAssetAtPath<UnityEngine.Mesh>(HeroDir + "/" + file);
        }

        Vector3[] v = source.vertices;
        var inWay = new bool[v.Length];
        for (int i = 0; i < v.Length; i++)
        {
            Vector3 p = filter.transform.TransformPoint(v[i]);
            foreach (Walkway w in ways)
            {
                float s = w.Along(p);
                if (s < -2.2f || s > w.Length + 2.2f || Mathf.Abs(w.Across(p)) > DeckWidth * 0.5f + 0.4f) continue;
                float up = p.y - w.Sample(w.New, s);
                if (up > -0.45f && up < 2.4f) inWay[i] = true;
            }
        }

        // Group triangles into leaves by shared vertices.
        var parent = new int[v.Length];
        for (int i = 0; i < parent.Length; i++) parent[i] = i;
        System.Func<int, int> Find = i =>
        {
            while (parent[i] != i) i = parent[i] = parent[parent[i]];
            return i;
        };
        int[] all = source.triangles;
        for (int t = 0; t < all.Length; t += 3)
        {
            parent[Find(all[t + 1])] = Find(all[t]);
            parent[Find(all[t + 2])] = Find(all[t]);
        }

        var size = new int[v.Length];
        var hit = new bool[v.Length];
        for (int i = 0; i < v.Length; i++)
        {
            size[Find(i)]++;
            if (inWay[i]) hit[Find(i)] = true;
        }

        UnityEngine.Mesh mesh = Object.Instantiate(source);
        int cut = 0;
        for (int sub = 0; sub < source.subMeshCount; sub++)
        {
            int[] tris = source.GetTriangles(sub);
            var keep = new List<int>(tris.Length);
            for (int t = 0; t < tris.Length; t += 3)
            {
                int g = Find(tris[t]);
                // A long stem only loses the part in the way.
                bool drop = size[g] <= 80 ? hit[g] : inWay[tris[t]] || inWay[tris[t + 1]] || inWay[tris[t + 2]];
                if (drop) cut++;
                else for (int k = 0; k < 3; k++) keep.Add(tris[t + k]);
            }

            mesh.SetTriangles(keep, sub, false);
        }

        if (cut == 0)
        {
            Object.DestroyImmediate(mesh);
            filter.sharedMesh = source;
            return;
        }

        filter.sharedMesh = SaveAsset(mesh, BridgeDir + "/" + file);
        Debug.Log("[Bridges] " + filter.transform.parent.name + " " + filter.name + ": cleared " + cut + " of " + all.Length / 3 + " triangles.");
    }

    /// <summary>Whether a spot on the hero cloud (local x,z) lies on a bridge or its landing.</summary>
    private static bool OnHeroBridge(Vector2 p)
    {
        if (heroWays == null)
        {
            heroWays = new List<Walkway>();
            foreach (string name in BridgeNames) heroWays.Add(ReadWalkway(GameObject.Find("Cloud Islands").transform.Find(name)));
        }

        Vector3 world = HeroCentre + new Vector3(p.x, 0f, p.y);
        foreach (Walkway w in heroWays)
            if (w.Along(world) > -1.8f && w.Along(world) < w.Length && Mathf.Abs(w.Across(world)) < DeckWidth * 0.5f + 0.5f) return true;
        return false;
    }

    private static List<Walkway> heroWays;

    // ------------------------------------------------------------------------------------------
    // Butterflies
    // ------------------------------------------------------------------------------------------

    [MenuItem(HeroMenu + "Add Garden Butterflies", priority = 71)]
    public static void AddGardenButterflies()
    {
        if (!HeroReady()) return;
        Physics.SyncTransforms();
        Transform islands = GameObject.Find("Cloud Islands").transform;
        Transform old = islands.Find(FlockName);
        if (old != null) Object.DestroyImmediate(old.gameObject);

        var rng = new System.Random(2026);
        System.Func<float, float, float> R = (a, b) => a + (b - a) * (float)rng.NextDouble();
        const int Grid = 7;
        var flyers = new List<Butterflies.Flyer>();
        foreach (MeshCollider ground in CloudGrounds())
        {
            var only = new List<MeshCollider> { ground };
            Bounds b = ground.bounds;
            float reach = Mathf.Min(b.extents.x, b.extents.z);
            if (reach < 6f) continue; // the far islets
            bool hero = ground.name == "Cloud_Blossom Isle";
            int count = hero ? 20 : 7;
            float top = GroundAt(only, b.center.x, b.center.z);
            for (int i = 0; i < count; i++)
            {
                // Spread evenly like sunflower seeds, so no part of a garden is empty.
                float a = i * 2.39996f + R(-0.3f, 0.3f), d = Mathf.Sqrt((i + 0.5f) / count) * reach * 0.66f;
                float hx = b.center.x + Mathf.Cos(a) * d, hz = b.center.z + Mathf.Sin(a) * d;
                float hy = GroundAt(only, hx, hz);
                if (hy < top - 3f) hy = top;
                var f = new Butterflies.Flyer
                {
                    home = new Vector3(hx, hy, hz),
                    radius = Mathf.Min(4f, reach * 0.3f),
                    wingspan = R(0.34f, 0.46f),
                    variant = flyers.Count % 4,
                    tint = Color.Lerp(Color.white, new Color(1f, 0.93f, 0.88f), R(0f, 1f)),
                    ground = new float[Grid * Grid],
                };
                float ext = f.radius + Butterflies.GridMargin;
                for (int gz = 0; gz < Grid; gz++)
                for (int gx = 0; gx < Grid; gx++)
                {
                    float y = GroundAt(only, hx - ext + 2f * ext * gx / (Grid - 1), hz - ext + 2f * ext * gz / (Grid - 1));
                    f.ground[gz * Grid + gx] = y < hy - 1.5f ? hy : y; // past the rim, stay at meadow height
                }

                flyers.Add(f);
            }
        }

        var go = new GameObject(FlockName);
        go.SetActive(false);
        go.transform.SetParent(islands, false);
        go.AddComponent<MeshFilter>();
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>(Dir + "/Materials/CG_Butterfly.mat");
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        mr.lightProbeUsage = LightProbeUsage.Off;
        mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
        var flock = go.AddComponent<Butterflies>();
        flock.flyers = flyers.ToArray();
        flock.gridSize = Grid;
        flock.toSun = ToSun;
        flock.minHeight = 1f;
        flock.maxHeight = 2.5f;
        flock.speed = 1.05f;
        flock.seed = 41;
        go.SetActive(true);
        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        EditorSceneManager.SaveOpenScenes();
        Debug.Log("[Butterflies] " + flyers.Count + " small butterflies, one draw call.");
    }
}
