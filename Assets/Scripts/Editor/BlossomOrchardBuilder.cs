using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Builds Zikir Zone 2, the "Blossom Orchard": a sheltered ground valley far from Jannah Garden.
/// A ring of grassy hills hides it from the outside; rows of pomegranate, apple and blossom trees
/// fill the valley floor, a stream winds through it, palms crown the rim, and petals drift down.
/// A glade in the middle holds a copy of Zone 1's sitting area for dhikr.
///
/// Tools > Environment > Blossom Orchard > Rebuild replaces the "Blossom Orchard" root in the open
/// scene and regenerates its meshes and materials in Assets/Art/Blossom Orchard. Tune this builder
/// rather than hand-editing the result. The root is placed outside the camera's far plane from
/// the garden (-500, 0, -300), so it cannot be seen from there.
/// </summary>
public static class BlossomOrchardBuilder
{
    public const string RootName = "Blossom Orchard";
    private const string Dir = "Assets/Art/Blossom Orchard";
    private const string Plants = "Assets/Prefabs/Shop Items/PlantsAndGardens/";
    private const string IFN = "Assets/3D Assets/Idyllic Fantasy Nature/Prefabs/";
    private const string SNBTrees = "Assets/Packs and Plugins/StylizedNatureBundle/Prefabs/Trees/LODs/";
    // Pink leaf materials made by CloudGardenBuilder for Zone 1 (the SNB green atlas can't simply be tinted pink).
    private const string CGMaterials = "Assets/Art/Cloud Garden/Materials/";
    private const float GladeRadius = 8f;

    private static readonly Vector3 Origin = new Vector3(-4200f, 0f, 100f);
    private const float Radius = 75f;      // valley radius, rim included
    private const float RimHeight = 22f;

    private static Transform _root;

    [MenuItem("Tools/Environment/Blossom Orchard/Rebuild")]
    public static void Rebuild()
    {
        Random.InitState(42);
        if (!AssetDatabase.IsValidFolder("Assets/Art")) AssetDatabase.CreateFolder("Assets", "Art");
        if (!AssetDatabase.IsValidFolder(Dir)) AssetDatabase.CreateFolder("Assets/Art", "Blossom Orchard");

        Scene scene = SceneManager.GetActiveScene();
        GameObject cloudIslands = null;
        foreach (GameObject g in scene.GetRootGameObjects())
        {
            if (g.name == RootName) Undo.DestroyObjectImmediate(g);
            else if (g.name == "Cloud Islands") cloudIslands = g;
        }

        var root = new GameObject(RootName);
        Undo.RegisterCreatedObjectUndo(root, "Build Blossom Orchard");
        root.transform.position = Origin;
        _root = root.transform;

        BuildGround();
        BuildStream();
        int trees = BuildOrchard();
        BuildRimPalms();
        BuildFlowers();
        BuildGlade(cloudIslands);
        BuildPetals();
        BuildButterflies();

        AssetDatabase.SaveAssets();
        EditorSceneManager.MarkSceneDirty(scene);
        Selection.activeGameObject = root;
        Debug.Log($"[BlossomOrchardBuilder] Built {RootName} with {trees} orchard trees at {Origin}.");
    }

    // ---------- shape ----------

    private static float StreamX(float z) => 10f * Mathf.Sin(z * 0.045f) + 4f * Mathf.Sin(z * 0.11f + 1f);

    private static float Height(float x, float z)
    {
        float r = new Vector2(x, z).magnitude;
        float rim = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(Radius * 0.6f, Radius, r)) * RimHeight;
        float roll = (Mathf.PerlinNoise(x * 0.03f + 7f, z * 0.03f + 3f) - 0.5f) * 3f;
        float d = Mathf.Abs(x - StreamX(z)) / 4f;
        float bed = d < 1f ? -1.2f * (1f - d * d) : 0f;
        return rim + roll + bed;
    }

    private static bool NearStream(float x, float z, float width) => Mathf.Abs(x - StreamX(z)) < width;

    // ---------- pieces ----------

    private static void BuildGround()
    {
        const int n = 120;
        float size = Radius * 2f;
        var verts = new List<Vector3>();
        var cols = new List<Color>();
        var tris = new List<int>();
        Color grass = new Color(0.55f, 0.78f, 0.38f), hill = new Color(0.40f, 0.64f, 0.32f);
        Color light = new Color(0.66f, 0.84f, 0.44f), bank = new Color(0.80f, 0.74f, 0.56f);

        for (int j = 0; j <= n; j++)
        for (int i = 0; i <= n; i++)
        {
            float x = -Radius + size * i / n, z = -Radius + size * j / n;
            verts.Add(new Vector3(x, Height(x, z), z));
            float r = new Vector2(x, z).magnitude;
            Color c = Color.Lerp(grass, hill, Mathf.InverseLerp(Radius * 0.6f, Radius, r));
            c = Color.Lerp(c, light, Mathf.PerlinNoise(x * 0.08f, z * 0.08f) * 0.5f);
            float d = Mathf.Abs(x - StreamX(z));
            if (d < 6f) c = Color.Lerp(bank, c, Mathf.InverseLerp(3.5f, 6f, d));
            // sandy glade for the dhikr circle
            c = Color.Lerp(new Color(0.93f, 0.86f, 0.70f), c, Mathf.InverseLerp(GladeRadius - 1.5f, GladeRadius + 1f, r));
            cols.Add(c);
        }
        // Keep only the round valley: drop the square corners outside the rim.
        float cut = Radius * Radius;
        for (int j = 0; j < n; j++)
        for (int i = 0; i < n; i++)
        {
            int a = j * (n + 1) + i, b = a + 1, c = a + n + 1, d = c + 1;
            Vector3 mid = (verts[a] + verts[d]) * 0.5f;
            if (mid.x * mid.x + mid.z * mid.z > cut) continue;
            tris.AddRange(new[] { a, c, b, b, c, d });
        }

        var mesh = new Mesh { name = "Orchard Valley Ground", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        mesh.SetVertices(verts);
        mesh.SetColors(cols);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        mesh = SaveMesh(mesh);

        var go = new GameObject("Ground", typeof(MeshFilter), typeof(MeshRenderer), typeof(MeshCollider));
        go.transform.SetParent(_root, false);
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
        // Particles/Simple Lit multiplies by vertex colour, which carries the grass tint.
        go.GetComponent<MeshRenderer>().sharedMaterial = Mat("Orchard Ground", "Universal Render Pipeline/Particles/Simple Lit", Color.white, 0.05f);
        go.GetComponent<MeshCollider>().sharedMesh = mesh;
        go.isStatic = true;
    }

    private static void BuildStream()
    {
        const int s = 80;
        var verts = new List<Vector3>();
        var tris = new List<int>();
        for (int k = 0; k <= s; k++)
        {
            float z = -Radius * 0.85f + Radius * 1.7f * k / s;
            float x = StreamX(z);
            verts.Add(new Vector3(x - 3.2f, -0.45f, z));
            verts.Add(new Vector3(x + 3.2f, -0.45f, z));
            if (k < s)
            {
                int a = k * 2;
                tris.AddRange(new[] { a, a + 2, a + 1, a + 1, a + 2, a + 3 });
            }
        }
        var mesh = new Mesh { name = "Orchard Stream" };
        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh = SaveMesh(mesh);

        var go = new GameObject("Stream", typeof(MeshFilter), typeof(MeshRenderer));
        go.transform.SetParent(_root, false);
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
        go.GetComponent<MeshRenderer>().sharedMaterial = Mat("Orchard Stream Water", "Universal Render Pipeline/Lit", new Color(0.45f, 0.82f, 0.86f), 0.92f);
        go.isStatic = true;
    }

    private static int BuildOrchard()
    {
        string[] fruit =
        {
            Plants + "Pomegranate_Tree_0806145639.prefab",
            Plants + "Pomegranate_Tree_0806145350.prefab",
            Plants + "Whimsical_Apple_Tree.prefab",
        };
        string[] bloom = { "Tree_01_a", "Tree_04_a", "Tree_04_c", "Tree_02_b", "Tree_04_e" };
        Material[] petals =
        {
            AssetDatabase.LoadAssetAtPath<Material>(CGMaterials + "CG_LeavesPink.mat"),
            AssetDatabase.LoadAssetAtPath<Material>(CGMaterials + "CG_LeavesBlush.mat"),
        };

        Transform parent = Group("Orchard Rows");
        int count = 0;
        for (float z = -50f; z <= 50f; z += 11f)
        for (float x = -52f; x <= 52f; x += 10f)
        {
            float lx = x + Random.Range(-1.2f, 1.2f), lz = z + Random.Range(-1.2f, 1.2f);
            if (new Vector2(lx, lz).magnitude > Radius * 0.68f) continue;   // stay off the rim slope
            if (NearStream(lx, lz, 8f)) continue;                            // open stream banks
            if (Mathf.Abs(lx) < 9f && Mathf.Abs(lz) < 18f) continue;          // central glade + arrival path
            if (Random.value < 0.45f)
            {
                GameObject t = Place(SNBTrees + bloom[Random.Range(0, bloom.Length)] + "_LOD.prefab", parent, lx, lz, 8.5f);
                if (t) { Repaint(t, petals[Random.Range(0, petals.Length)]); count++; }
            }
            else if (Place(fruit[Random.Range(0, fruit.Length)], parent, lx, lz, 6.5f)) count++;
        }
        return count;
    }

    private static void BuildRimPalms()
    {
        Transform parent = Group("Rim Palms");
        for (int k = 0; k < 18; k++)
        {
            float a = k / 18f * Mathf.PI * 2f + Random.Range(-0.1f, 0.1f);
            float r = Radius * Random.Range(0.72f, 0.82f);
            Place(Plants + "Low_Poly_Coconut_Palm.prefab", parent, Mathf.Cos(a) * r, Mathf.Sin(a) * r, 11f);
        }
    }

    private static void BuildFlowers()
    {
        string[] meadows = { "FlowerMeadow_Pink", "FlowerMeadow_PurpleRedPink", "FlowerMeadow_White", "FlowerMeadow_RedPink", "Flower_Pink", "Flower_White" };
        Transform parent = Group("Flower Meadows");
        for (int k = 0; k < 280; k++)
        {
            Vector2 p = Random.insideUnitCircle * Radius * 0.7f;
            if (NearStream(p.x, p.y, 3.6f) || p.magnitude < GladeRadius) continue;
            GameObject f = Place(IFN + meadows[Random.Range(0, meadows.Length)] + ".prefab", parent, p.x, p.y, 0f);
            if (f) { f.transform.localScale *= Random.Range(2f, 3f); f.isStatic = true; }
        }
        // A ring of pink flowers framing the dhikr glade.
        for (int k = 0; k < 22; k++)
        {
            float a = k / 22f * Mathf.PI * 2f;
            GameObject f = Place(IFN + (k % 2 == 0 ? "FlowerMeadow_Pink" : "FlowerMeadow_White") + ".prefab", parent,
                                 Mathf.Cos(a) * (GladeRadius + 1f), Mathf.Sin(a) * (GladeRadius + 1f), 0f);
            if (f) { f.transform.localScale *= 2.5f; f.isStatic = true; }
        }
    }

    private static void BuildGlade(GameObject cloudIslands)
    {
        Transform glade = Group("Dhikr Glade");
        glade.position = Origin + new Vector3(0f, Height(0f, 0f), 0f);

        Transform src = cloudIslands ? cloudIslands.transform.Find("Blossom Isle/Sitting Area") : null;
        if (src)
        {
            GameObject sit = Object.Instantiate(src.gameObject, glade);
            sit.name = "Sitting Area";
            Bounds b = BoundsOf(sit);
            sit.transform.position += glade.position - new Vector3(b.center.x, b.min.y, b.center.z);
        }
        else Debug.LogWarning("[BlossomOrchardBuilder] Zone 1's sitting area (Cloud Islands/Blossom Isle/Sitting Area) was not found.");

        Place(Plants + "Petal_Cascade.prefab", glade, 0f, 9f, 4f);

        var arrival = new GameObject("Arrival Point").transform;
        arrival.SetParent(_root, false);
        arrival.position = Origin + new Vector3(0f, Height(0f, -14f) + 0.5f, -14f);
    }

    /// <summary>
    /// Adds (or replaces) just the butterflies on the Blossom Orchard already in the scene, without
    /// rebuilding the rest of the valley.
    /// </summary>
    [MenuItem("Tools/Environment/Blossom Orchard/Add Butterflies")]
    public static void AddButterflies()
    {
        GameObject root = null;
        foreach (GameObject g in SceneManager.GetActiveScene().GetRootGameObjects())
            if (g.name == RootName) { root = g; break; }
        if (root == null) { Debug.LogWarning("[BlossomOrchardBuilder] No " + RootName + " in the open scene."); return; }

        Transform old = root.transform.Find("Butterflies");
        if (old != null) Undo.DestroyObjectImmediate(old.gameObject);
        _root = root.transform;
        BuildButterflies();
        EditorSceneManager.MarkSceneDirty(root.scene);
        Debug.Log("[BlossomOrchardBuilder] Added butterflies to " + RootName + ".");
    }

    /// <summary>
    /// Butterflies fluttering over the valley meadows and around the dhikr glade: the same single-mesh
    /// flock as Zone 1 (<see cref="Butterflies"/>), sharing its wing material.
    /// </summary>
    private static void BuildButterflies()
    {
        var mat = AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Cloud Garden/Materials/CG_Butterfly.mat");
        if (mat == null)
        {
            Debug.LogWarning("[BlossomOrchardBuilder] CG_Butterfly.mat not found: build Zone 1 (Cloud Garden) first. No butterflies added.");
            return;
        }

        // Own generator, so adding butterflies never shifts the rest of the valley's random layout.
        var rng = new System.Random(91);
        System.Func<float, float, float> U = (lo, hi) => lo + (float)rng.NextDouble() * (hi - lo);
        const int grid = 7;
        const float radius = 5f;
        var flyers = new List<Butterflies.Flyer>();
        var homes = new List<Vector2>();

        // A few around the glade, where players sit for dhikr; the rest spread over the meadows.
        for (int k = 0; k < 4; k++)
        {
            float a = k / 4f * Mathf.PI * 2f + 0.4f;
            homes.Add(new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (GladeRadius + 2.5f));
        }
        for (int tries = 0; homes.Count < 14 && tries < 400; tries++)
        {
            Vector2 p = new Vector2(U(-1f, 1f), U(-1f, 1f)) * Radius * 0.6f;
            if (p.magnitude > Radius * 0.6f || p.magnitude < GladeRadius + 4f || NearStream(p.x, p.y, 4f)) continue;
            bool clear = true;
            foreach (Vector2 h in homes) if ((h - p).sqrMagnitude < 14f * 14f) { clear = false; break; }
            if (clear) homes.Add(p);
        }

        int variant = 0;
        foreach (Vector2 h in homes)
        {
            Vector3 home = Origin + new Vector3(h.x, Height(h.x, h.y), h.y);
            var f = new Butterflies.Flyer
            {
                home = home,
                radius = radius,
                wingspan = U(0.38f, 0.52f),
                variant = variant++ % 4,
                tint = Color.Lerp(Color.white, new Color(1f, 0.92f, 0.95f), U(0f, 1f)),
                ground = new float[grid * grid],
            };
            float ext = radius + Butterflies.GridMargin;
            for (int gz = 0; gz < grid; gz++)
            for (int gx = 0; gx < grid; gx++)
            {
                float x = h.x - ext + 2f * ext * gx / (grid - 1);
                float z = h.y - ext + 2f * ext * gz / (grid - 1);
                f.ground[gz * grid + gx] = Origin.y + Height(x, z);
            }
            flyers.Add(f);
        }

        var go = new GameObject("Butterflies");
        go.SetActive(false);
        go.transform.SetParent(_root, false);
        go.transform.position = Origin + new Vector3(0f, Height(0f, 0f), 0f);
        go.AddComponent<MeshFilter>();
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        mr.receiveShadows = false;
        mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
        mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        var flock = go.AddComponent<Butterflies>();
        flock.flyers = flyers.ToArray();
        flock.gridSize = grid;
        go.SetActive(true);
        Undo.RegisterCreatedObjectUndo(go, "Add Butterflies");
    }

    private static void BuildPetals()
    {
        var go = new GameObject("Falling Petals", typeof(ParticleSystem));
        go.transform.SetParent(_root, false);
        go.transform.localPosition = new Vector3(0f, 18f, 0f);
        go.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        var ps = go.GetComponent<ParticleSystem>();

        var main = ps.main;
        main.startLifetime = 14f;
        main.startSpeed = 0.3f;
        main.startSize = new ParticleSystem.MinMaxCurve(0.12f, 0.25f);
        main.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 0.78f, 0.86f), new Color(1f, 0.95f, 0.97f));
        main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.gravityModifier = 0.02f;
        main.maxParticles = 1500;
        main.prewarm = true;

        var emission = ps.emission;
        emission.rateOverTime = 90f;
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Box;
        shape.scale = new Vector3(110f, 110f, 2f);
        var noise = ps.noise;
        noise.enabled = true;
        noise.strength = 0.6f;
        noise.frequency = 0.2f;
        var spin = ps.rotationOverLifetime;
        spin.enabled = true;
        spin.z = new ParticleSystem.MinMaxCurve(-1f, 1f);

        go.GetComponent<ParticleSystemRenderer>().sharedMaterial =
            Mat("Petal", "Universal Render Pipeline/Particles/Unlit", Color.white, 0f);
    }

    // ---------- helpers ----------

    private static Transform Group(string name)
    {
        var t = new GameObject(name).transform;
        t.SetParent(_root, false);
        return t;
    }

    private static GameObject Place(string path, Transform parent, float x, float z, float targetHeight)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (!prefab)
        {
            Debug.LogWarning("[BlossomOrchardBuilder] Missing prefab " + path);
            return null;
        }
        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
        go.transform.position = Origin + new Vector3(x, Height(x, z), z);
        go.transform.rotation = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);
        if (targetHeight > 0f)
        {
            Bounds b = BoundsOf(go);
            if (b.size.y > 0.01f) go.transform.localScale *= targetHeight * Random.Range(0.9f, 1.15f) / b.size.y;
        }
        return go;
    }

    /// <summary>Swaps an SNB tree's green leaf material for a blossom one, as Zone 1 does.</summary>
    private static void Repaint(GameObject tree, Material leaves)
    {
        if (!leaves) return;
        foreach (Renderer r in tree.GetComponentsInChildren<Renderer>(true))
        {
            Material[] mats = r.sharedMaterials;
            for (int i = 0; i < mats.Length; i++)
                if (mats[i] && mats[i].name.StartsWith("M_SNB_Vegetation")) mats[i] = leaves;
            r.sharedMaterials = mats;
        }
    }

    private static Bounds BoundsOf(GameObject go)
    {
        Renderer[] rs = go.GetComponentsInChildren<Renderer>();
        if (rs.Length == 0) return new Bounds(go.transform.position, Vector3.zero);
        Bounds b = rs[0].bounds;
        foreach (Renderer r in rs) b.Encapsulate(r.bounds);
        return b;
    }

    private static Mesh SaveMesh(Mesh mesh)
    {
        string path = Dir + "/" + mesh.name + ".asset";
        var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (existing)
        {
            EditorUtility.CopySerialized(mesh, existing);
            return existing;
        }
        AssetDatabase.CreateAsset(mesh, path);
        return mesh;
    }

    private static Material Mat(string name, string shader, Color color, float smoothness)
    {
        string path = Dir + "/" + name + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (!m)
        {
            m = new Material(Shader.Find(shader));
            AssetDatabase.CreateAsset(m, path);
        }
        m.SetColor("_BaseColor", color);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
        EditorUtility.SetDirty(m);
        return m;
    }
}
