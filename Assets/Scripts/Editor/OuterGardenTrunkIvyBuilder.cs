using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;
using Ring = OuterGardenMossRingBuilder;

/// <summary>
/// Ivy on the big trunks of Outer Garden V2. For each tree model, stems are grown up the model's real bark (found by
/// raycasts on its trunk triangles) and every leaf cluster lies on the surface where it sits, so the ivy bends round
/// the trunk and over the roots. The mesh is in the tree's own space: it is drawn with the tree's own transform and
/// sways with the same wind.
/// Replaces the flat hanging-ivy curtains used before (they stood off the round trunks and had straight tops).
/// </summary>
public static class OuterGardenTrunkIvyBuilder
{
    private const string Drawer = "Trunk Ivy (GPU Instanced)";
    private const string Prefabs = "Assets/Packs and Plugins/Synty/PolygonNatureBiomes/PNB_Enchanted_Forest/Prefabs/";
    private const int Variants = 2;

    /// <summary>scale: typical size the garden uses the model at, so leaves come out at real size.</summary>
    private static readonly (string tree, float scale, int stems, float top)[] Trees =
    {
        ("SM_Env_Tree_Giant_01", 0.56f, 11, 11f), ("SM_Env_Tree_Giant_02", 0.56f, 11, 11f),
        ("SM_Env_Tree_Large_01", 0.95f, 7, 8.5f), ("SM_Env_Tree_Large_02", 0.95f, 7, 8.5f),
    };

    [MenuItem("Tools/Environment/Outer Garden V2/Grow Ivy On The Trunks")]
    public static void BuildInOpenScene()
    {
        var scene = EditorSceneManager.GetActiveScene();
        if (scene.path != OuterGardenV2Builder.ScenePath) { Debug.LogError("[TrunkIvy] Open '" + OuterGardenV2Builder.ScenePath + "' first."); return; }
        var root = scene.GetRootGameObjects().Select(r => r.transform.Find("Outer Garden V2")).FirstOrDefault(t => t != null);
        if (root == null) { Debug.LogError("[TrunkIvy] No 'Outer Garden V2' object: build the scene first."); return; }
        Build(root);
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
    }

    public static void Build(Transform parent)
    {
        var old = parent.Find(Drawer);
        if (old) Object.DestroyImmediate(old.gameObject);
        var scenery = parent.Find("Scenery (GPU Instanced)").GetComponent<InstancedSceneryRenderer>();
        int curtains = OuterGardenStairsBuilder.Filter(scenery, (mesh, m) => mesh.name.StartsWith("TSI_Ivy_0"));

        var staging = new GameObject("__TrunkIvyStaging").transform;
        int trunks = 0; string sizes = "";
        try
        {
            var matrices = scenery.data.DecodeMatrices();
            foreach (var (tree, scale, stems, top) in Trees)
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Prefabs + tree + ".prefab");
                var bark = prefab.GetComponentsInChildren<MeshFilter>().First(f => f.name == tree + "_LOD1").sharedMesh;
                var meshes = new List<(Mesh near, Mesh far)>();
                for (int v = 0; v < Variants; v++)
                {
                    var rng = new System.Random(tree.GetHashCodeStable() + v * 101);
                    Grow(bark, scale, stems, top, rng, out var near, out var far);
                    string n = "Trunk Ivy - " + tree.Replace("SM_Env_Tree_", "") + " " + (char)('A' + v);
                    meshes.Add((OuterGardenV2Builder.SaveMesh(near, n + " Near"), OuterGardenV2Builder.SaveMesh(far, n + " Far")));
                    sizes += $"{n}: {Tris(near)}/{Tris(far)} triangles; ";
                }
                // Every tree of this model in the garden, whatever its leaf colour.
                var seen = new HashSet<Vector3Int>();
                foreach (var rg in scenery.data.ranges)
                {
                    var b = scenery.data.batches[rg.batch];
                    if (b.mesh != bark) continue;
                    for (int i = rg.start; i < rg.start + rg.count; i++)
                    {
                        var m = matrices[i]; var p = (Vector3)m.GetColumn(3); float s = m.lossyScale.y;
                        if (s < scale * 0.7f) continue; // a banyan's crown: its trunk is another model
                        if (!seen.Add(Vector3Int.RoundToInt(p * 4f))) continue;
                        Place(staging, meshes[seen.Count % Variants], Materials(b.material), m);
                        trunks++;
                    }
                }
            }
            var collector = new InstancedSceneryBaker.Collector { OwnCellClass = 99, CellSize = 16f };
            foreach (Transform t in staging) collector.AddHierarchy(t);
            var data = collector.BuildData(OuterGardenV2Builder.Art + "/Outer Garden V2 Trunk Ivy.asset");
            var go = new GameObject(Drawer);
            go.transform.SetParent(parent, false);
            var rend = go.AddComponent<InstancedSceneryRenderer>();
            EditorUtility.CopySerialized(scenery, rend); // same distances and cross-fade as the trees
            rend.data = data;
            rend.shadowCasterDistance = 0f;
            rend.Load();
        }
        finally { Object.DestroyImmediate(staging.gameObject); }
        AssetDatabase.SaveAssets();
        Debug.Log($"[TrunkIvy] {trunks} trunks. {sizes}{curtains} old curtain pieces removed.");
    }

    private static int GetHashCodeStable(this string s) => s.Aggregate(17, (h, c) => (h * 31 + c) & 0xffff);
    private static int Tris(Mesh m) => Enumerable.Range(0, m.subMeshCount).Sum(s => (int)m.GetIndexCount(s)) / 3;

    private static void Place(Transform staging, (Mesh near, Mesh far) mesh, Material[] mats, Matrix4x4 m)
    {
        var t = new GameObject("Ivy").transform;
        t.SetParent(staging, false);
        t.SetPositionAndRotation(m.GetColumn(3), m.rotation);
        t.localScale = m.lossyScale;
        Renderer Lod(Mesh me)
        {
            var g = new GameObject(me.name);
            g.transform.SetParent(t, false);
            g.AddComponent<MeshFilter>().sharedMesh = me;
            var r = g.AddComponent<MeshRenderer>();
            r.sharedMaterials = mats;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return r;
        }
        var lg = t.gameObject.AddComponent<LODGroup>();
        var lods = new[] { new LOD(0.5f, new[] { Lod(mesh.near) }), new LOD(0.01f, new[] { Lod(mesh.far) }) };
        lg.SetLODs(lods);
        lg.RecalculateBounds();
        // Switch distances on a phone (LOD bias 0.6), as in OuterGardenV2Builder.SetLods.
        float size = lg.size * m.lossyScale.y;
        float Height(float d) => size / (2f * Mathf.Tan(30f * Mathf.Deg2Rad) * (d / 0.6f));
        lods[0].screenRelativeTransitionHeight = Mathf.Min(0.95f, Height(20f));
        lods[1].screenRelativeTransitionHeight = Mathf.Min(0.9f, Height(75f));
        lg.SetLODs(lods);
    }

    /// <summary>The two leaf tones, with exactly the tree's own sway.</summary>
    private static Material[] Materials(Material tree)
    {
        var mats = new[] { Ring.LeafMaterial("Trunk Ivy Leaves", new Color(0.95f, 1.15f, 0.78f), 0.88f), Ring.LeafMaterial("Trunk Ivy Leaves Young", new Color(1.6f, 1.7f, 1f), 0.9f) };
        foreach (var m in mats)
        {
            foreach (var p in new[] { "_WindStrength", "_WindSpeed", "_WindHeight" }) m.SetFloat(p, tree.GetFloat(p));
            m.SetFloat("_FlutterStrength", 0.012f);
            m.enableInstancing = true;
            EditorUtility.SetDirty(m);
        }
        return mats;
    }

    // ==========================================================================================
    // Growing
    // ==========================================================================================

    private static float Range(System.Random rng, float a, float b) => a + (b - a) * (float)rng.NextDouble();

    /// <summary>'top' and all leaf sizes are metres in the garden; the meshes are in the model's space (divided by scale).</summary>
    private static void Grow(Mesh tree, float scale, int stems, float top, System.Random rng, out Mesh nearMesh, out Mesh farMesh)
    {
        // The bark alone: vertex colour B marks leaves.
        var col = tree.colors; var v = tree.vertices;
        var bark = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, vertices = v };
        var tri = tree.triangles; var keep = new List<int>();
        for (int i = 0; i < tri.Length; i += 3) if (col[tri[i]].b < 0.5f && v[tri[i]].y < (top + 4f) / scale) { keep.Add(tri[i]); keep.Add(tri[i + 1]); keep.Add(tri[i + 2]); }
        bark.SetTriangles(keep, 0);
        var probe = new GameObject("__Bark");
        var near = new Ring.Geo(); var far = new Ring.Geo();
        try
        {
            probe.transform.position = new Vector3(0f, -6000f, 0f);
            var mc = probe.AddComponent<MeshCollider>(); mc.sharedMesh = bark;
            Physics.SyncTransforms();
            var o = probe.transform.position;
            float k = 1f / scale;

            bool Bark(float angle, float h, out Vector3 p, out Vector3 n)
            {
                var d = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                p = n = default;
                if (!mc.Raycast(new Ray(o + d * (3.4f * k) + Vector3.up * h, -d), out var hit, 3.4f * k)) return false;
                p = hit.point - o; n = hit.normal;
                return n.y > -0.5f;
            }

            void Stem(float angle, float h, float end, float vigour, int depth)
            {
                float turn = Range(rng, -0.35f, 0.35f), seed = Range(rng, 0f, 100f), step = 0.17f * k, first = h;
                bool had = false; Vector3 last = default, lastN = default;
                while (h < end)
                {
                    if (!Bark(angle, h, out var p, out var n)) break;
                    if (had && (p - last).magnitude > 0.6f * k) break; // off a root or round a fork: the stem stops there
                    float r = Mathf.Max(0.3f * k, new Vector2(p.x, p.z).magnitude);
                    float left = Mathf.InverseLerp(end, first, h);   // 1 at the foot, 0 at the tip
                    if (had) Vine(near, last + lastN * (0.02f * k), p + n * (0.02f * k), n, Mathf.Lerp(0.008f, 0.024f, left) * k);
                    last = p; lastN = n; had = true;

                    // Leaves either side of the stem, a wide mat low down and a narrow tip. Each looks up its own bit of bark.
                    float spread = Mathf.Lerp(0.07f, 0.42f, Mathf.Pow(left, 0.7f)) * vigour * k;
                    int leaves = 1 + (int)(Mathf.Lerp(0.4f, 2.6f, left) * vigour + (float)rng.NextDouble());
                    for (int i = 0; i < leaves; i++)
                    {
                        float off = Range(rng, -1f, 1f) * spread;
                        if (!Bark(angle + off / r, h + Range(rng, -0.12f, 0.12f) * k, out var lp, out var ln) || (lp - p).magnitude > spread + 0.35f * k) continue;
                        float size = Range(rng, 0.26f, 0.44f) * Mathf.Lerp(0.65f, 1.1f, left) * k;
                        var at = lp + ln * (Range(rng, 0.025f, 0.07f) * k);
                        Ring.LeafCard(near, rng, at, ln, size, 0.22f);
                        if (rng.NextDouble() < 0.34) Ring.LeafCard(far, rng, at, ln, size * 1.6f, 0.15f);
                    }
                    if (depth < 2 && rng.NextDouble() < 0.05 * vigour) Stem(angle, h, h + (end - h) * Range(rng, 0.35f, 0.8f), vigour * 0.7f, depth + 1);
                    h += step;
                    angle += (turn + (Mathf.PerlinNoise(seed, h * scale * 0.7f) - 0.5f) * 2.4f) * step / r;
                }
            }

            // Uneven round the trunk: thick on the shady half, a few thin stems elsewhere.
            float shade = Range(rng, 0f, Mathf.PI * 2f);
            for (int i = 0; i < stems; i++)
            {
                bool main = i < stems * 0.65f;
                float a = shade + (main ? Range(rng, -1.3f, 1.3f) : Range(rng, 1.3f, 5f));
                float height = top * (main ? Range(rng, 0.5f, 1f) : Range(rng, 0.25f, 0.6f));
                Stem(a, 0.1f * k, height * k, main ? Range(rng, 0.9f, 1.3f) : Range(rng, 0.6f, 0.9f), 0);
            }
        }
        finally { Object.DestroyImmediate(probe); Object.DestroyImmediate(bark); }
        nearMesh = near.ToMesh(false); farMesh = far.ToMesh(false);
    }

    /// <summary>A short length of woody stem lying on the bark.</summary>
    private static void Vine(Ring.Geo g, Vector3 a, Vector3 b, Vector3 n, float w)
    {
        var side = Vector3.Cross(n, b - a).normalized * w;
        int k = g.v.Count;
        foreach (var p in new[] { a - side, a + side, b + side, b - side }) { g.v.Add(p); g.n.Add(n); g.uv.Add(new Vector2(0.567f, 0.75f)); }
        g.t.AddRange(new[] { k, k + 1, k + 2, k, k + 2, k + 3 });
    }
}