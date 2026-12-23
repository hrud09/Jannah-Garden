using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Makes chosen trees of "Jikr Area 1 Zaman Update" glow: their leaves get a light-giving material, with haze round the
/// canopy, light on the grass below and rising sparks. Everything is drawn without HDR or bloom, which the phone tier
/// does not have. Re-run it after changing the list; the undo menu puts the prefabs' own leaves back.
/// </summary>
public static class JikrArea1TreeGlowBuilder
{
    private const string Menu = "Tools/Environment/Jikr Area 1/Zaman Update/";
    private const string ScenePath = "Assets/Scenes/Zaman/Jikr Area 1 Zaman Update.unity";
    private const string Folder = "Assets/Art/Jikr Area 1 Zaman Update/Tree Glow";
    private const string RootName = "Tree Glow";

    private struct Hue
    {
        public string name; public Color deep, hot, haze;
        public Hue(string n, Color d, Color h, Color z) { name = n; deep = d; hot = h; haze = z; }
    }

    // sRGB colours. deep = shaded leaves, hot = brightest leaves, haze = the light round the tree.
    private static readonly Hue Gold = new Hue("Gold", new Color(1f, 0.42f, 0f), new Color(1f, 0.93f, 0.35f), new Color(1f, 0.74f, 0.2f));
    private static readonly Hue Azure = new Hue("Azure", new Color(0.05f, 0.25f, 1f), new Color(0.3f, 0.82f, 1f), new Color(0.3f, 0.6f, 1f));
    private static readonly Hue Violet = new Hue("Violet", new Color(0.38f, 0.08f, 1f), new Color(0.86f, 0.58f, 1f), new Color(0.66f, 0.4f, 1f));
    private static readonly Hue Lime = new Hue("Lime", new Color(0.3f, 0.75f, 0f), new Color(0.92f, 1f, 0.35f), new Color(0.75f, 1f, 0.25f));
    private static readonly Hue Aqua = new Hue("Aqua", new Color(0f, 0.6f, 0.55f), new Color(0.45f, 1f, 0.88f), new Color(0.15f, 1f, 0.82f));

    /// <summary>island, tree, which one of that name (from the west), glow.</summary>
    private static readonly (string island, string tree, int nth, Hue hue)[] Chosen =
    {
        ("Centre Island", "The Tree", 0, Gold),
        ("Centre Island", "BroadleafTree_05_Blue", 0, Violet),
        ("Centre Island", "BroadleafTree_05_Blue", 1, Azure),
        ("Centre Island", "BroadleafTree_04_Blue", 0, Violet),
        ("Centre Island", "WillowTree_01_Green", 0, Lime),
        ("Centre Island", "Tree_02_b_LOD", 0, Aqua),
        ("West Island", "BroadleafTree_05_Blue", 0, Azure),
        ("West Island", "WillowTree_01_Green", 0, Lime),
        ("West Island", "Tree_02_a_LOD", 0, Aqua),
        ("East Island", "BroadleafTree_02_Blue", 0, Violet),
        ("East Island", "WillowTree_01_Green", 0, Lime),
        ("East Island", "Tree_02_c_LOD", 0, Aqua),
        ("Waterfall Island", "BroadleafTree_02_Blue", 0, Azure),
        ("Waterfall Island", "WillowTree_01_Green", 0, Lime),
        ("Waterfall Island", "Tree_04_c_LOD", 0, Aqua),
    };

    [MenuItem(Menu + "Make Chosen Trees Glow", priority = 42)]
    public static void BuildInOpenScene()
    {
        if (!Ready()) return;
        Build();
        Save();
    }

    [MenuItem(Menu + "Remove Tree Glow", priority = 43)]
    public static void RemoveInOpenScene()
    {
        if (!Ready()) return;
        Clear();
        Save();
    }

    private static bool Ready()
    {
        if (!EditorApplication.isPlaying && EditorSceneManager.GetActiveScene().path == ScenePath) return true;
        Debug.LogError("[TreeGlow] Leave Play mode and open '" + ScenePath + "' first.");
        return false;
    }

    private static void Save()
    {
        var scene = EditorSceneManager.GetActiveScene();
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
    }

    private static Transform Island(string name)
    {
        var root = GameObject.Find("Floating Islands");
        return root == null ? null : root.GetComponentsInChildren<Transform>().FirstOrDefault(t => t.name == name);
    }

    /// <summary>Removes the light and gives every glowing tree its prefab's own leaves back.</summary>
    private static void Clear()
    {
        var old = GameObject.Find(RootName);
        if (old) Object.DestroyImmediate(old);
        foreach (var r in Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
        {
            if (!r.sharedMaterials.Any(m => m && m.shader.name == "Jannah/Environment/Glow Leaves")) continue;
            var source = PrefabUtility.GetCorrespondingObjectFromSource(r);
            if (source) r.sharedMaterials = source.sharedMaterials;
            else Debug.LogWarning("[TreeGlow] " + r.name + " is no longer a prefab instance; its leaves stay glowing.");
        }
    }

    public static void Build()
    {
        Clear();
        Physics.SyncTransforms();
        if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder(System.IO.Path.GetDirectoryName(Folder).Replace('\\', '/'), "Tree Glow");
        var haze = new Cards(); var sparks = new Cards(); var pools = new Cards();
        var rng = new System.Random(7);
        int done = 0;
        foreach (var (island, tree, nth, hue) in Chosen)
        {
            var parent = Island(island);
            var lg = parent == null ? null : parent.GetComponentsInChildren<LODGroup>().Where(l => l.name == tree).OrderBy(l => l.transform.position.x).ElementAtOrDefault(nth);
            if (lg == null) { Debug.LogWarning($"[TreeGlow] No '{tree}' number {nth + 1} on {island}."); continue; }

            foreach (var r in lg.GetLODs().SelectMany(l => l.renderers).Where(r => r && r.sharedMaterials.Length == 2))
            {
                var mats = r.sharedMaterials;
                int leaf = LeafSlot(r);
                mats[leaf] = LeafMaterial(mats[leaf], mats[1 - leaf], hue);
                r.sharedMaterials = mats;
            }

            var near = lg.GetLODs()[0].renderers.First(r => r);
            var canopy = LeafBounds(near);
            float radius = Mathf.Max(canopy.extents.x, canopy.extents.z);
            float size = Mathf.Max(radius, canopy.extents.y);
            var ground = parent.GetComponentsInChildren<MeshCollider>().First(c => c.name == "Grass Top");
            float phase = (float)rng.NextDouble() * 6.28f;

            haze.Card(canopy.center, size * 2f, hue.haze, 0.3f, phase, size * 1.3f);
            haze.Card(canopy.center, size * 1.35f, hue.haze, 0.2f, phase, size * 1.3f);
            pools.Pool(ground, lg.transform.position, radius * 1.6f, hue.haze, phase);
            for (int i = 0; i < 16; i++)
            {
                var off = new Vector3((float)rng.NextDouble() * 2f - 1f, 0f, (float)rng.NextDouble() * 2f - 1f) * (radius * 1.1f);
                var p = new Vector3(canopy.center.x + off.x, lg.transform.position.y + 1f + (float)rng.NextDouble() * canopy.size.y * 0.8f, canopy.center.z + off.z);
                sparks.Card(p, 0.16f + 0.2f * (float)rng.NextDouble(), Color.Lerp(hue.haze, hue.hot, 0.6f), 1f, (float)rng.NextDouble() * 10f, 0.2f, 0.5f);
            }
            done++;
        }

        var root = new GameObject(RootName).transform;
        Draw(root, "Light On The Grass", pools, AuraMaterial("Glow Light On Grass", 0.5f, 0.25f, 1.4f, 0f, 0f, 3005));
        Draw(root, "Haze", haze, AuraMaterial("Glow Haze", 1f, 0.75f, 1.8f, 0f, 0.7f, 3020));
        Draw(root, "Sparks", sparks, AuraMaterial("Glow Sparks", 1.5f, 0.6f, 3.5f, 5f, 0f, 3021));
        Debug.Log($"[TreeGlow] {done} of {Chosen.Length} trees glow. Haze {haze.Tris}, grass light {pools.Tris}, sparks {sparks.Tris} triangles in 3 draws.");
    }

    /// <summary>These models have two submeshes, bark and leaves, but not always in the same order.</summary>
    private static int LeafSlot(Renderer r)
    {
        string first = r.sharedMaterials[0].name;
        return first == "Tree_Bark" || first == "M_SNB_Trees" ? 1 : 0;
    }

    private static Bounds LeafBounds(Renderer r)
    {
        var mesh = r.GetComponent<MeshFilter>().sharedMesh;
        var v = mesh.vertices; var b = new Bounds(); bool first = true;
        foreach (int i in mesh.GetTriangles(LeafSlot(r)))
        {
            var p = r.transform.TransformPoint(v[i]);
            if (first) { b = new Bounds(p, Vector3.zero); first = false; } else b.Encapsulate(p);
        }
        return b;
    }

    private static Material LeafMaterial(Material leaf, Material bark, Hue hue)
    {
        var tex = leaf.HasProperty("_BaseMap") ? leaf.GetTexture("_BaseMap") : leaf.GetTexture("_Texture");
        string kind = tex.name.Contains("Willow") ? "Willow" : tex.name.Contains("Broadleaf") ? "Broadleaf" : "SNB";
        var m = LoadOrCreate($"Glow Leaves - {kind} {hue.name}", "Jannah/Environment/Glow Leaves");
        m.SetTexture("_BaseMap", tex);
        m.SetColor("_DeepColor", hue.deep);
        m.SetColor("_HotColor", hue.hot);
        m.SetFloat("_WindTrunkAmplitude", bark.HasProperty("_WindTrunkAmplitude") ? bark.GetFloat("_WindTrunkAmplitude") : 0f);
        m.SetFloat("_WindTrunkSpeed", bark.HasProperty("_WindTrunkSpeed") ? bark.GetFloat("_WindTrunkSpeed") : 0f);
        EditorUtility.SetDirty(m);
        return m;
    }

    private static Material AuraMaterial(string name, float strength, float cover, float falloff, float rise, float nearFade, int queue)
    {
        var m = LoadOrCreate(name, "Jannah/Environment/Glow Aura");
        m.SetFloat("_Strength", strength); m.SetFloat("_Cover", cover); m.SetFloat("_Falloff", falloff);
        m.SetFloat("_Rise", rise); m.SetFloat("_NearFade", nearFade);
        m.renderQueue = queue;
        EditorUtility.SetDirty(m);
        return m;
    }

    private static Material LoadOrCreate(string name, string shader)
    {
        string path = Folder + "/" + name + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null) { m = new Material(Shader.Find(shader)); AssetDatabase.CreateAsset(m, path); }
        return m;
    }

    private static void Draw(Transform root, string name, Cards cards, Material mat)
    {
        string path = Folder + "/" + name + ".asset";
        var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        bool create = mesh == null;
        if (create) mesh = new Mesh(); else mesh.Clear(false);
        mesh.name = name;
        cards.Fill(mesh);
        if (create) AssetDatabase.CreateAsset(mesh, path); else EditorUtility.SetDirty(mesh);
        var go = new GameObject(name);
        go.transform.SetParent(root, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off;
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
    }

    private class Cards
    {
        private readonly List<Vector3> v = new List<Vector3>();
        private readonly List<Color> c = new List<Color>();
        private readonly List<Vector2> uv = new List<Vector2>();
        private readonly List<Vector4> d = new List<Vector4>();
        private readonly List<int> t = new List<int>();
        private float reach;
        public int Tris => t.Count / 3;

        private void Add(Vector3 p, Color col, float a, Vector2 corner, Vector4 data)
        {
            col = col.linear; col.a = a; // vertex colours are not converted by Unity
            v.Add(p); c.Add(col); uv.Add(corner); d.Add(data);
        }

        public void Card(Vector3 centre, float radius, Color col, float alpha, float phase, float pull, float drift = 0f)
        {
            int k = v.Count;
            foreach (var q in new[] { new Vector2(-1, -1), new Vector2(-1, 1), new Vector2(1, 1), new Vector2(1, -1) })
                Add(centre, col, alpha, q, new Vector4(radius, drift, phase, pull));
            t.AddRange(new[] { k, k + 1, k + 2, k, k + 2, k + 3 });
            reach = Mathf.Max(reach, radius + 6f);
        }

        /// <summary>A disc of light laid on the grass; it stops at the island's edge.</summary>
        public void Pool(MeshCollider ground, Vector3 centre, float radius, Color col, float phase)
        {
            const int N = 18;
            var index = new int[N + 1, N + 1];
            for (int z = 0; z <= N; z++)
                for (int x = 0; x <= N; x++)
                {
                    var q = new Vector2(x, z) * (2f / N) - Vector2.one;
                    index[x, z] = -1;
                    var from = new Vector3(centre.x + q.x * radius, centre.y + 15f, centre.z + q.y * radius);
                    if (!ground.Raycast(new Ray(from, Vector3.down), out var hit, 25f) || hit.normal.y < 0.5f) continue;
                    index[x, z] = v.Count;
                    Add(hit.point + Vector3.up * 0.06f, col, 1f, q, new Vector4(0f, 0f, phase, 0f));
                }
            // Fade out over the last three cells before the island's rim.
            for (int z = 0; z <= N; z++)
                for (int x = 0; x <= N; x++)
                {
                    if (index[x, z] < 0) continue;
                    float rim = 4f;
                    for (int j = -4; j <= 4; j++)
                        for (int i = -4; i <= 4; i++)
                        {
                            int X = x + i, Z = z + j;
                            if (X >= 0 && X <= N && Z >= 0 && Z <= N && index[X, Z] < 0) rim = Mathf.Min(rim, Mathf.Sqrt(i * i + j * j));
                        }
                    var light = c[index[x, z]];
                    light.a *= Mathf.SmoothStep(0f, 1f, (rim - 1f) / 3f);
                    c[index[x, z]] = light;
                }
            for (int z = 0; z < N; z++)
                for (int x = 0; x < N; x++)
                {
                    int a = index[x, z], b = index[x, z + 1], e = index[x + 1, z + 1], f = index[x + 1, z];
                    if (a < 0 || b < 0 || e < 0 || f < 0) continue;
                    if (uv[a].magnitude > 1f && uv[b].magnitude > 1f && uv[e].magnitude > 1f && uv[f].magnitude > 1f) continue;
                    t.AddRange(new[] { a, b, e, a, e, f });
                }
        }

        public void Fill(Mesh m)
        {
            m.indexFormat = IndexFormat.UInt32;
            m.SetVertices(v); m.SetColors(c); m.SetUVs(0, uv); m.SetUVs(1, d); m.SetTriangles(t, 0);
            m.RecalculateBounds();
            var b = m.bounds; b.Expand(reach * 2f); m.bounds = b; // the cards open out in the shader
            m.UploadMeshData(false);
        }
    }
}