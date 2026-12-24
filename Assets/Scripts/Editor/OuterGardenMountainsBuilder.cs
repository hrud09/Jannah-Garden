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
/// Closes the two places in Outer Garden V2 where a river ran off the end of the map: a mountain with a tall waterfall
/// at the river's source (north), and a mountain with a cave mouth that swallows the outflow (west).
/// Both are scenery just past the player's reach (no colliders), built from the pack's own cliffs at mountain size.
/// Local space of each: origin on the water at the foot of the rock, +Z looks back at the garden.
/// </summary>
public static class OuterGardenMountainsBuilder
{
    private const string RootName = "River End Mountains";
    private const string RockPrefabs = "Assets/Packs and Plugins/ToonScapes/Spring Isles/Prefabs/Rocks/";
    private const string Pack = "Assets/Packs and Plugins/ToonScapes/Spring Isles/";
    private static string Mats => OuterGardenV2Builder.Art + "/Materials/";

    private static float Range(System.Random rng, float a, float b) => a + (b - a) * (float)rng.NextDouble();

    [MenuItem("Tools/Environment/Outer Garden V2/Build River End Mountains (Waterfall And Cave)")]
    public static void BuildInOpenScene()
    {
        var scene = EditorSceneManager.GetActiveScene();
        if (scene.path != OuterGardenV2Builder.ScenePath) { Debug.LogError("[Mountains] Open '" + OuterGardenV2Builder.ScenePath + "' first."); return; }
        var root = scene.GetRootGameObjects().Select(r => r.transform.Find("Outer Garden V2")).FirstOrDefault(t => t != null);
        if (root == null) { Debug.LogError("[Mountains] No 'Outer Garden V2' object: build the scene first."); return; }
        Build(root);
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
    }

    public static void Build(Transform parent)
    {
        var old = parent.Find(RootName);
        if (old) Object.DestroyImmediate(old.gameObject);
        var root = new GameObject(RootName).transform;
        root.SetParent(parent, false);

        var north = Site(root, "Waterfall Mountain (North)", new Vector3(1.5f, 16f, 134f), new Vector3(0.2f, 0f, -0.98f));
        var west = Site(root, "Cave Mountain (West)", new Vector3(-129f, 0f, -59f), new Vector3(0.946f, 0f, 0.324f));

        WaterfallRocks(north);
        CaveRocks(west);
        int gone = 0;
        foreach (var site in new[] { north, west })
        {
            var cols = site.GetComponentsInChildren<MeshFilter>().Where(f => f.name.StartsWith("TSI_")).Select(f => { var c = f.gameObject.AddComponent<MeshCollider>(); c.sharedMesh = f.sharedMesh; return c; }).ToList();
            Physics.SyncTransforms();
            gone += ClearInside(parent, site, cols);
            PlantTrees(parent, site, cols, new System.Random(site == north ? 71 : 72));
            if (site == north) Waterfall(site, cols);
            foreach (var c in cols) Object.DestroyImmediate(c);
        }
        CaveMouth(west);

        foreach (var r in root.GetComponentsInChildren<Renderer>(true))
        {
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }
        AssetDatabase.SaveAssets();
        foreach (var s in new[] { north, west })
            Debug.Log($"[Mountains] {s.name}: {s.GetComponentsInChildren<MeshFilter>().Sum(f => Enumerable.Range(0, f.sharedMesh.subMeshCount).Sum(i => (long)f.sharedMesh.GetIndexCount(i)) / 3):N0} triangles, {s.GetComponentsInChildren<MeshRenderer>().Length} renderers.");
        Debug.Log($"[Mountains] {gone} baked pieces inside the rock removed.");
    }

    private static Transform Site(Transform root, string name, Vector3 pos, Vector3 toGarden)
    {
        var t = new GameObject(name).transform;
        t.SetParent(root, false);
        t.SetPositionAndRotation(pos, Quaternion.LookRotation(toGarden));
        return t;
    }

    // ==========================================================================================
    // Rock
    // ==========================================================================================

    /// <summary>One of the pack's cliffs at mountain size: its bounds' centre lands on 'centre', 'height' metres tall.</summary>
    private static void Rock(Transform site, string rock, Vector3 centre, float height, float yaw, float widen = 1f, bool near = true)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(RockPrefabs + rock + ".prefab");
        var src = prefab.GetComponentsInChildren<MeshFilter>().First(f => f.name.EndsWith("LOD2"));
        var mesh = src.sharedMesh;
        if (!near)
        {
            var far = AssetDatabase.LoadAssetAtPath<Mesh>(OuterGardenV2Builder.Art + "/Meshes/Simplified Rocks/" + rock + "_LOD2_far.asset");
            if (far) mesh = far;
        }
        var go = new GameObject(rock);
        go.transform.SetParent(site, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var name = src.GetComponent<MeshRenderer>().sharedMaterial.name;
        go.AddComponent<MeshRenderer>().sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>(Mats + name + " (V2 Wet Rock).mat");
        float k = height / mesh.bounds.size.y;
        go.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
        go.transform.localScale = new Vector3(k * widen, k, k * widen);
        go.transform.localPosition = centre - go.transform.localRotation * Vector3.Scale(mesh.bounds.center, go.transform.localScale);
    }

    private static void WaterfallRocks(Transform s)
    {
        Rock(s, "TSI_Cliff_04A", new Vector3(0f, 7f, -11f), 40f, 0f, 0.95f);          // the wall behind the water
        Rock(s, "TSI_Cliff_05A", new Vector3(-27f, 13f, -8f), 52f, 40f, 0.72f);
        Rock(s, "TSI_Cliff_03A", new Vector3(27f, 11f, -9f), 48f, 150f, 0.8f);
        Rock(s, "TSI_Cliff_02A", new Vector3(-58f, 14f, -22f), 56f, 200f, 1f, false);
        Rock(s, "TSI_Cliff_02A", new Vector3(58f, 13f, -24f), 52f, 70f, 1f, false);
        // Peaks behind.
        Rock(s, "TSI_Cliff_02A", new Vector3(-22f, 26f, -52f), 96f, 20f, 0.8f, false);
        Rock(s, "TSI_Cliff_05A", new Vector3(26f, 20f, -48f), 80f, 250f, 0.85f, false);
        // Boulders at the foot, either side of the plunge.
        Rock(s, "TSI_Rock_Large_02A", new Vector3(-9.5f, 1f, 4f), 9f, 30f);
        Rock(s, "TSI_Rock_Large_03A", new Vector3(10f, 0.5f, 4.5f), 8f, 200f);
    }

    private static void CaveRocks(Transform s)
    {
        Rock(s, "TSI_Cliff_03A", new Vector3(27f, 10f, -9f), 40f, 60f, 0.85f);        // the two shoulders
        Rock(s, "TSI_Cliff_05A", new Vector3(-31f, 9f, -9f), 38f, 300f, 0.8f);
        Rock(s, "TSI_Cliff_04A", new Vector3(0f, 32f, -12f), 32f, 0f, 1.15f);         // the brow over the mouth
        Rock(s, "TSI_Cliff_02A", new Vector3(-54f, 12f, -20f), 48f, 100f, 1f, false);
        Rock(s, "TSI_Cliff_02A", new Vector3(54f, 14f, -22f), 54f, 330f, 1f, false);
        Rock(s, "TSI_Cliff_02A", new Vector3(14f, 24f, -64f), 86f, 160f, 0.85f, false);
        Rock(s, "TSI_Cliff_05A", new Vector3(-30f, 18f, -60f), 68f, 80f, 0.9f, false);
        Rock(s, "TSI_Rock_Large_03A", new Vector3(-12.5f, 1f, 4f), 7f, 80f);
        Rock(s, "TSI_Rock_Large_02A", new Vector3(12.5f, 1f, 3f), 8f, 140f);
    }

    // ==========================================================================================
    // Waterfall
    // ==========================================================================================

    private static void Waterfall(Transform s, List<MeshCollider> cols)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Pack + "Prefabs/Water/TSI_Waterfall_01A.prefab");
        var spray = AssetDatabase.LoadAssetAtPath<GameObject>(Pack + "Particles/TSI_Water_Particles_02A.prefab");
        var water = AssetDatabase.LoadAssetAtPath<Material>(OuterGardenV2Builder.Art + "/Water/V2 Waterfall.mat");
        // Whiter than the garden's falls: it is seen from far off, through the haze.
        string tallPath = OuterGardenV2Builder.Art + "/Water/V2 Tall Waterfall.mat";
        var tall = AssetDatabase.LoadAssetAtPath<Material>(tallPath);
        if (tall == null) { tall = new Material(water); AssetDatabase.CreateAsset(tall, tallPath); } else tall.CopyPropertiesFromMaterial(water);
        tall.SetColor("_WaterColor", new Color(1.15f, 1.35f, 1.35f, 1f));
        tall.SetFloat("_SurfaceFoamOpacity", 1f); tall.SetFloat("_VerticalFoamOpacity", 1f); tall.SetFloat("_VerticalEdgeFoamOpacity", 1f);
        EditorUtility.SetDirty(tall);
        water = tall;
        var mist = AssetDatabase.LoadAssetAtPath<Material>(Mats + "V2 Fall Mist.mat");
        var holder = new GameObject("Waterfall").transform;
        holder.SetParent(s, false);
        var wall = cols.First(c => c.name == "TSI_Cliff_04A");

        // The lip and the front of the wall over the width of the water.
        float lip = 0f, lipZ = -10f, front = -10f;
        for (float x = -4f; x <= 4f; x += 1f)
        {
            for (float y = 1f; y < 40f; y += 0.5f)
            {
                if (!wall.Raycast(new Ray(s.TransformPoint(x, y, 40f), -s.forward), out var hit, 80f)) break;
                float z = s.InverseTransformPoint(hit.point).z;
                if (z < -12f) break;
                front = Mathf.Max(front, z);
                if (y > lip) { lip = y; lipZ = z; }
            }
        }
        lip += 0.6f;
        var parts = new[] { (x: -2.4f, w: 5.4f, z: 0f, k: 1f), (x: 2.3f, w: 4.6f, z: 0.4f, k: 0.96f), (x: 0.2f, w: 3.4f, z: 1.1f, k: 0.9f) };
        foreach (var p in parts)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, holder);
            float reach = Mathf.Max(2.2f, front - lipZ + 1.2f) / 4f;
            go.transform.localPosition = new Vector3(p.x, -0.2f, lipZ + reach * 4f + p.z);
            go.transform.localRotation = Quaternion.Euler(0f, -90f, 0f);
            go.transform.localScale = new Vector3(reach, lip * p.k / 11f, p.w / 4f);
            foreach (var mr in go.GetComponentsInChildren<MeshRenderer>(true)) mr.sharedMaterial = water;
            foreach (var ps in go.GetComponentsInChildren<ParticleSystem>(true)) { var main = ps.main; main.maxParticles = Mathf.Min(main.maxParticles, 80); main.cullingMode = ParticleSystemCullingMode.PauseAndCatchup; }
        }
        float foot = Mathf.Max(lipZ + 2.2f, front + 1.2f);
        if (spray)
        {
            var sp = (GameObject)PrefabUtility.InstantiatePrefab(spray, holder);
            sp.transform.localPosition = new Vector3(0f, 0.3f, foot + 0.8f);
            sp.transform.localScale = Vector3.one * 1.8f;
        }
        OuterGardenV2Builder.MistEmitter("Fall Mist", holder, s.TransformPoint(0f, 2.5f, foot + 2f), s.rotation, new Vector3(13f, 3f, 5f), 18, new Vector2(6f, 11f), new Vector2(5f, 9f), new Color(0.95f, 0.98f, 1f, 0.5f), new Vector3(0.3f, 0.8f, 0.4f), mist);
        Debug.Log($"[Mountains] Waterfall {lip:0} m tall (lip z {lipZ:0.0}, wall front z {front:0.0}).");
    }

    // ==========================================================================================
    // Cave
    // ==========================================================================================

    /// <summary>
    /// The mouth: a ragged rock face round an arch, turning into a short tunnel that goes darker to black.
    /// No real cave behind it; the river just runs in and out of sight.
    /// </summary>
    private static void CaveMouth(Transform s)
    {
        const float halfW = 8f, spring = 4.5f, arch = 8.5f, sill = -3f;
        const int N = 40;
        // The arch, from the left foot over the top to the right foot.
        var path = new List<Vector2>();
        for (int i = 0; i <= N; i++)
        {
            float t = (float)i / N;
            if (t < 0.2f) path.Add(new Vector2(-halfW, Mathf.Lerp(sill, spring, t / 0.2f)));
            else if (t > 0.8f) path.Add(new Vector2(halfW, Mathf.Lerp(spring, sill, (t - 0.8f) / 0.2f)));
            else { float a = Mathf.PI * (1f - (t - 0.2f) / 0.6f); path.Add(new Vector2(Mathf.Cos(a) * halfW, spring + Mathf.Sin(a) * arch)); }
        }
        // (scale of the arch, depth): first the tunnel from its end outwards, then the face.
        var rows = new List<(float k, float z)> { (0.02f, -19f), (0.8f, -18.5f), (0.86f, -15f), (0.9f, -12f), (0.93f, -9f), (0.95f, -6.8f), (0.97f, -5f), (0.98f, -3.4f), (1f, -2f), (1.07f, -0.4f), (1.22f, 0.3f), (1.45f, -0.4f), (1.75f, -1.8f), (2.2f, -4f), (2.9f, -8f), (3.8f, -14f) };
        float Noise(float a, float b) => Mathf.PerlinNoise(a + 31.7f, b + 12.3f) - 0.5f;
        Vector3 P(int i, int r)
        {
            var (k, z) = rows[r]; var q = path[i];
            float bump = r == 0 ? 0f : Mathf.Lerp(0.7f, 2.6f, Mathf.InverseLerp(8f, 15f, r));
            var o = new Vector2(q.x, q.y - 0.5f);
            var n = o.normalized;
            float big = Noise(i * 0.33f, r * 0.55f) * 2f * bump, small = Noise(i * 1.1f + 9f, r * 1.3f) * bump * 0.7f;
            return new Vector3(o.x * k + n.x * (big + small), 0.5f + o.y * k + n.y * (big + small), z + Noise(i * 0.45f + 50f, r * 0.7f) * bump * 1.6f);
        }
        void Strip(string name, int from, int to, Material mat)
        {
            var g = new Ring.Geo();
            // Flat facets, like the pack's rock.
            for (int r = from; r < to; r++)
            for (int i = 0; i < N; i++)
            {
                Vector3 a = P(i, r), b = P(i + 1, r), c = P(i + 1, r + 1), d = P(i, r + 1);
                foreach (var t in new[] { (a, c, d), (a, b, c) })
                {
                    int k = g.v.Count; var nn = Vector3.Cross(t.Item2 - t.Item1, t.Item3 - t.Item1).normalized;
                    foreach (var p in new[] { t.Item1, t.Item2, t.Item3 }) { g.v.Add(p); g.n.Add(nn); g.uv.Add(new Vector2(p.x, p.y)); }
                    g.t.AddRange(new[] { k, k + 1, k + 2 });
                }
            }
            Part(s, name, g.ToMesh(false), mat);
        }
        Strip("Cave Face", 7, rows.Count - 1, CaveMaterial("Cave Rock", 1f));
        Strip("Cave Throat", 5, 7, CaveMaterial("Cave Rock Dim", 0.42f));
        Strip("Cave Deep", 3, 5, DarkMaterial("Cave Rock Dark", new Color(0.24f, 0.28f, 0.28f), 0.2f));
        Strip("Cave End", 0, 3, DarkMaterial("Cave Rock Black", new Color(0.09f, 0.11f, 0.11f), 0.13f));

        // Ivy round the mouth and curtains of it hanging into the opening.
        var rng = new System.Random(909);
        var ivy = new Ring.Geo();
        for (int k = 0; k < 900; k++)
        {
            float t = Range(rng, 0.12f, 0.88f) * N; int i = (int)t; int r = 9 + rng.Next(4);
            if (Mathf.PerlinNoise(i * 0.21f + 3f, r * 0.3f) < Range(rng, 0.2f, 0.6f)) continue;
            Vector3 a = P(i, r), b = P(i + 1, r), c = P(i, r + 1);
            var nn = Vector3.Cross(b - a, c - a).normalized;
            Ring.LeafCard(ivy, rng, a + (b - a) * (t - i) + (c - a) * (float)rng.NextDouble() * 0.9f + nn * 0.12f, nn, Range(rng, 0.8f, 1.5f), 0.45f);
        }
        for (int k = 0; k < 60; k++)
        {
            float t = Range(rng, 0.24f, 0.76f) * N; int i = (int)t;
            var top = Vector3.Lerp(P(i, 9), P(i + 1, 9), t - i) + new Vector3(0f, 0.2f, Range(rng, 0f, 0.5f));
            float len = Mathf.Min(top.y - 2.5f, Range(rng, 0.8f, 3.2f));
            if (len > 0.6f) Ring.Strand(ivy, rng, top, len, Vector3.forward, k % 4 != 0);
        }
        Part(s, "Cave Ivy", ivy.ToMesh(false), Ring.LeafMaterial("Moss Ring Leaves", new Color(0.82f, 1.0f, 0.72f), 0.85f), Ring.LeafMaterial("Moss Ring Leaves Young", new Color(1.55f, 1.6f, 0.95f), 0.9f));

        var mist = AssetDatabase.LoadAssetAtPath<Material>(Mats + "V2 Fall Mist.mat");
        OuterGardenV2Builder.MistEmitter("Cave Mist", s, s.TransformPoint(0f, 0.8f, 5f), s.rotation, new Vector3(9f, 0.6f, 8f), 8, new Vector2(3f, 6f), new Vector2(9f, 14f), new Color(0.9f, 0.96f, 1f, 0.2f), new Vector3(0.25f, 0.06f, 0.35f), mist);
    }

    private static Material CaveMaterial(string name, float light)
    {
        string path = Mats + name + ".mat";
        var shader = Shader.Find("Jannah/Environment/Rainforest Mobile");
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null) { m = new Material(shader); AssetDatabase.CreateAsset(m, path); }
        m.shader = shader;
        m.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(Pack + "Terrain/Terrain Textures/TSI_Terrain_Stone_01D.tga"));
        m.SetTexture("_TopMap", AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Packs and Plugins/Synty/PolygonNatureBiomes/PNB_Enchanted_Forest/Textures/Moss_Enchanted_Texture_01.png"));
        m.SetColor("_BaseColor", new Color(0.55f, 0.61f, 0.6f) * light);
        m.SetColor("_TopColor", new Color(0.75f, 0.9f, 0.65f) * light);
        m.SetFloat("_TriplanarScale", 7f);
        m.SetFloat("_TopThreshold", 0.62f);
        m.SetFloat("_Triplanar", 1f); m.EnableKeyword("_TRIPLANAR");
        EditorUtility.SetDirty(m);
        return m;
    }

    /// <summary>The dark inside: the scene fog would turn it pale from far off, so it uses Far Hills, whose haze can be capped.</summary>
    private static Material DarkMaterial(string name, Color tint, float maxHaze)
    {
        string path = Mats + name + ".mat";
        var shader = Shader.Find("Jannah/Environment/Far Hills");
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null) { m = new Material(shader); AssetDatabase.CreateAsset(m, path); }
        m.shader = shader; m.shaderKeywords = new string[0]; m.renderQueue = -1;
        m.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(Pack + "Terrain/Terrain Textures/TSI_Terrain_Stone_01D.tga"));
        m.SetFloat("_TextureSize", 7f);
        m.SetColor("_Tint", tint);
        m.SetColor("_HazeColor", RenderSettings.fogColor);
        m.SetFloat("_HazeStart", RenderSettings.fogStartDistance); m.SetFloat("_HazeEnd", RenderSettings.fogEndDistance); m.SetFloat("_MaxHaze", maxHaze);
        EditorUtility.SetDirty(m);
        return m;
    }

    private static void Part(Transform s, string name, Mesh mesh, params Material[] mats)
    {
        var go = new GameObject(name);
        go.transform.SetParent(s, false);
        go.AddComponent<MeshFilter>().sharedMesh = OuterGardenV2Builder.SaveMesh(mesh, "River End - " + name);
        go.AddComponent<MeshRenderer>().sharedMaterials = mats;
    }

    // ==========================================================================================
    // Trees
    // ==========================================================================================

    /// <summary>The mountain's surface straight above or below a point.</summary>
    private static bool Surface(List<MeshCollider> cols, Vector3 at, out RaycastHit best)
    {
        best = default; bool any = false;
        var ray = new Ray(new Vector3(at.x, 300f, at.z), Vector3.down);
        foreach (var c in cols)
        {
            var b = c.bounds;
            if (at.x < b.min.x || at.x > b.max.x || at.z < b.min.z || at.z > b.max.z) continue;
            if (c.Raycast(ray, out var h, 400f) && (!any || h.point.y > best.point.y)) { best = h; any = true; }
        }
        return any;
    }

    /// <summary>Trees and plants the mountain has swallowed, and trees standing right in front of the fall or the mouth.</summary>
    private static int ClearInside(Transform parent, Transform site, List<MeshCollider> cols)
    {
        int n = 0;
        foreach (var rend in parent.GetComponentsInChildren<InstancedSceneryRenderer>(true))
            n += OuterGardenStairsBuilder.Filter(rend, (m, b) =>
            {
                var p = (Vector3)m.GetColumn(3);
                var l = site.InverseTransformPoint(p);
                if (l.z > 45f || l.z < -120f || Mathf.Abs(l.x) > 110f) return false;
                if (Mathf.Abs(l.x) < 12f && l.z > -5f && l.z < 14f && b.size.y * m.lossyScale.y > 5f) return true;
                return Surface(cols, p, out var h) && h.point.y > p.y + 1.5f;
            });
        return n;
    }

    /// <summary>Forest on the mountain's ledges and tops, with the same tree cards as the forest around it.</summary>
    private static void PlantTrees(Transform parent, Transform site, List<MeshCollider> cols, System.Random rng)
    {
        var wall = parent.Find("Forest Wall (Tree Cards)");
        var data = wall ? wall.GetComponent<InstancedSceneryRenderer>().data : null;
        if (data == null) return;
        var kinds = data.batches.Where(b => b.mesh != null && b.mesh.bounds.size.y > 4f).ToArray();
        var holder = new GameObject("Trees").transform;
        holder.SetParent(site, false);
        var placed = new List<Vector3>();
        for (int tries = 0; tries < 1500 && placed.Count < 46; tries++)
        {
            var at = site.TransformPoint(Range(rng, -78f, 78f), 0f, Range(rng, -70f, 8f));
            if (!Surface(cols, at, out var h) || h.normal.y < 0.72f || h.point.y < site.position.y + 14f) continue;
            if (placed.Any(p => (p - h.point).sqrMagnitude < 36f)) continue;
            var l = site.InverseTransformPoint(h.point);
            if (Mathf.Abs(l.x) < 7f && l.z > -16f) continue; // the water's lip / the brow of the cave
            placed.Add(h.point);
            var k = kinds[rng.Next(kinds.Length)];
            var go = new GameObject("Tree " + placed.Count);
            go.transform.SetParent(holder, false);
            go.AddComponent<MeshFilter>().sharedMesh = k.mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = k.material;
            float scale = Range(rng, 11f, 19f) / k.mesh.bounds.size.y;
            go.transform.SetPositionAndRotation(h.point + Vector3.down * 0.8f, Quaternion.Euler(0f, Range(rng, 0f, 360f), 0f));
            go.transform.localScale = Vector3.one * scale;
        }
    }
}