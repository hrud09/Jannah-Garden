using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Mesh = UnityEngine.Mesh;

/// <summary>
/// Builds everything the <see cref="JannahLook"/> component needs, under "Environment/Jannah Look": its sky, glow
/// profile, petals and birds, and the plaza's landmark (a giant golden tree on the slope behind the garden's edge, with a
/// spring running down from it into a pool). All of it stands outside the walkable garden, so nothing players have
/// placed is touched and nothing new can block them.
///
/// Menu: Jannah/Look/Build Garden Look. Running it again rebuilds the objects but keeps material and profile edits.
/// Jannah/Look/Remove Garden Look takes the objects out of the scene.
/// </summary>
public static class JannahLookBuilder
{
    private const string Dir = "Assets/Art/Jannah Look";
    private const string RootName = "Jannah Look";
    private const string GardenSky = "Assets/3D Assets/Idyllic Fantasy Nature/Materials/Skybox/Skybox.mat";
    private const string ClearSky = "Assets/Art/Dhikr Zone Sky/SkyClearGradient.png";
    private const string TreeModel = "Assets/Packs and Plugins/StylizedNatureBundle/Models/Trees/Tree_04_a_LOD0.FBX";
    private const string Bark = "Assets/Packs and Plugins/StylizedNatureBundle/Materials/M_SNB_Trees.mat";
    private const string GoldLeaves = "Assets/Art/Jikr Area 1 Zaman Update/Tree Glow/Glow Leaves - SNB Gold.mat";
    private const string River = "Assets/Art/Jikr Area 1 Zaman Update/Better Water/JA1_River.mat";

    // Behind the garden's north edge (the wall stands at z = 176), in the plaza's opening view.
    private static readonly Vector2 TreeSpot = new Vector2(93f, 198f);
    private const float TreeHeight = 25f;
    private static readonly Vector2[] Stream =
    {
        new Vector2(96f, 194.5f), new Vector2(98.2f, 191f), new Vector2(100.4f, 187.5f),
        new Vector2(102.4f, 184.5f), new Vector2(104f, 181.5f),
    };
    private const float PoolRadius = 3.2f;

    [MenuItem("Jannah/Look/Remove Garden Look")]
    public static void Remove()
    {
        GameObject old = Find();
        if (old == null) return;
        Object.DestroyImmediate(old);

        // Back to the garden's earlier light.
        var cycle = Object.FindFirstObjectByType<DayNightCycle>();
        var before = AssetDatabase.LoadAssetAtPath<Material>(GardenSky);
        RenderSettings.skybox = before;
        RenderSettings.ambientMode = AmbientMode.Skybox;
        RenderSettings.fog = false;
        if (cycle != null)
        {
            cycle.daySkybox = before;
            cycle.maxIntensity = 1.2f;
            EditorUtility.SetDirty(cycle);
            SetSun(cycle.directionalLight, new Color(1f, 0.98f, 0.93f), 1.2f, 0.55f);
        }
        SetPost(false);
        DynamicGI.UpdateEnvironment();
        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
    }

    private static GameObject Find()
    {
        GameObject env = GameObject.Find("Environment");
        Transform t = env != null ? env.transform.Find(RootName) : null;
        return t != null ? t.gameObject : null;
    }

    [MenuItem("Jannah/Look/Build Garden Look")]
    public static void Build()
    {
        GameObject env = GameObject.Find("Environment");
        var cycle = Object.FindFirstObjectByType<DayNightCycle>();
        Terrain terrain = Terrain.activeTerrain;
        if (EditorApplication.isPlaying) { Debug.LogError("[JannahLook] Leave Play mode first."); return; }
        if (env == null || cycle == null || terrain == null) { Debug.LogError("[JannahLook] Open Jannah Garden first."); return; }

        Directory.CreateDirectory(Dir);
        GameObject previous = Find();
        if (previous != null) Object.DestroyImmediate(previous);
        var root = new GameObject(RootName).transform;
        root.SetParent(env.transform, false);

        var look = root.gameObject.AddComponent<JannahLook>();
        look.sun = cycle.directionalLight;
        Material sky = LoadOrCreate("Garden Sky", "Jannah/Environment/Skybox Cloud Tint", m =>
        {
            var from = AssetDatabase.LoadAssetAtPath<Material>(GardenSky);
            m.SetTexture("_Tex", from.GetTexture("_Tex"));
            m.SetTexture("_ClearSky", AssetDatabase.LoadAssetAtPath<Texture2D>(ClearSky));
            m.SetColor("_Tint", from.GetColor("_Tint"));
            m.SetFloat("_Exposure", from.GetFloat("_Exposure"));
            m.SetFloat("_Rotation", from.GetFloat("_Rotation"));
            m.SetFloat("_Look", 1f);
        });

        look.glow = BuildGlow(root);
        look.petals = Draw(root, "Drifting Petals", SaveMesh(PetalMesh(420), "Petals"), LoadOrCreate("Drifting Petals", "Jannah/Environment/Drifting Petals", null));
        look.birds = Draw(root, "Birds", SaveMesh(BirdMesh(3, 7), "Birds"), LoadOrCreate("Birds", "Jannah/Environment/Sky Flock", null));
        look.previousSky = AssetDatabase.LoadAssetAtPath<Material>(GardenSky);
        StoreInScene(look, sky, cycle);

        BuildLandmark(root, terrain);
        ReviveTrees();

        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        AssetDatabase.SaveAssets();
        Debug.Log("[JannahLook] Built.");
    }

    /// <summary>
    /// Puts the look into the scene's own settings, so the editor shows it and it can be tuned there. Only when the scene
    /// doesn't have it yet: rebuilding never overwrites tuning.
    /// </summary>
    private static void StoreInScene(JannahLook look, Material sky, DayNightCycle cycle)
    {
        if (RenderSettings.skybox == sky) return;
        RenderSettings.skybox = sky;
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.62f, 0.72f, 0.80f);
        RenderSettings.ambientEquatorColor = new Color(0.66f, 0.62f, 0.55f);
        RenderSettings.ambientGroundColor = new Color(0.36f, 0.40f, 0.30f);
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = new Color(0.98f, 0.93f, 0.84f);
        RenderSettings.fogStartDistance = 35f;
        RenderSettings.fogEndDistance = 480f;
        cycle.daySkybox = sky;
        cycle.maxIntensity = 1.5f;
        EditorUtility.SetDirty(cycle);
        SetSun(look.sun, new Color(1f, 0.93f, 0.80f), 1.5f, 0.5f);
        SetPost(true);
        DynamicGI.UpdateEnvironment();
    }

    private static void SetSun(Light sun, Color color, float intensity, float shadows)
    {
        if (sun == null) return;
        sun.color = color;
        sun.intensity = intensity;
        sun.shadowStrength = shadows;
        EditorUtility.SetDirty(sun);
    }

    private static void SetPost(bool on)
    {
        Camera cam = Camera.main;
        if (cam == null) return;
        var data = cam.GetUniversalAdditionalCameraData();
        data.renderPostProcessing = on;
        EditorUtility.SetDirty(data);
    }

    private static Volume BuildGlow(Transform root)
    {
        string path = Dir + "/Garden Glow.asset";
        var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
        if (profile == null)
        {
            profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, path);
            // Tuned for the phones' non-HDR buffer: only the sky glow, gold and white petals pass the threshold.
            var bloom = Add<Bloom>(profile);
            bloom.threshold.Override(0.90f);
            bloom.intensity.Override(0.22f);
            bloom.scatter.Override(0.62f);
            bloom.tint.Override(new Color(1f, 0.93f, 0.80f));
            bloom.downscale.Override(BloomDownscaleMode.Quarter);
            bloom.maxIterations.Override(4);
            var grade = Add<ColorAdjustments>(profile);
            grade.postExposure.Override(0f);
            grade.contrast.Override(8f);
            grade.saturation.Override(8f);
            grade.colorFilter.Override(Color.white);
            // The quality level tonemaps by default, which dulled High and Ultra below the cheaper levels.
            Add<Tonemapping>(profile).mode.Override(TonemappingMode.None);
            // The scene's older grades were never visible (post-processing was off): keep them out.
            var smh = Add<ShadowsMidtonesHighlights>(profile);
            smh.shadows.Override(new Vector4(1f, 1f, 1f, 0f));
            smh.midtones.Override(new Vector4(1f, 1f, 1f, 0f));
            smh.highlights.Override(new Vector4(1f, 1f, 1f, 0f));
            var white = Add<WhiteBalance>(profile);
            white.temperature.Override(4f);
            white.tint.Override(0f);
            var vignette = Add<Vignette>(profile);
            vignette.intensity.Override(0f);
        }
        var go = new GameObject("Glow");
        go.transform.SetParent(root, false);
        var volume = go.AddComponent<Volume>();
        volume.isGlobal = true;
        volume.priority = 50f;
        volume.weight = 1f;
        volume.sharedProfile = profile;
        return volume;
    }

    private static T Add<T>(VolumeProfile profile) where T : VolumeComponent
    {
        T c = profile.Add<T>();
        c.name = typeof(T).Name;
        AssetDatabase.AddObjectToAsset(c, profile);
        return c;
    }

    // ------------------------------------------------------------------ landmark

    private static float Ground(Terrain t, Vector2 p) => t.SampleHeight(new Vector3(p.x, 0f, p.y)) + t.transform.position.y;

    private static void BuildLandmark(Transform root, Terrain terrain)
    {
        Mesh treeMesh = AssetDatabase.LoadAssetAtPath<GameObject>(TreeModel).GetComponentInChildren<MeshFilter>().sharedMesh;
        var source = AssetDatabase.LoadAssetAtPath<GameObject>(TreeModel).GetComponentInChildren<MeshFilter>().transform;
        Material leaves = LoadOrCreate("Giant Tree Leaves", "Jannah/Environment/Glow Leaves", m =>
        {
            m.CopyPropertiesFromMaterial(AssetDatabase.LoadAssetAtPath<Material>(GoldLeaves));
            m.SetColor("_DeepColor", new Color(0.84f, 0.42f, 0.10f));
            m.SetColor("_HotColor", new Color(1f, 0.80f, 0.36f));
        });
        Material bark = AssetDatabase.LoadAssetAtPath<Material>(Bark);
        MeshRenderer Plant(string name, Vector2 spot, float height, float turn, Material crownMaterial)
        {
            MeshRenderer r = Draw(root, name, treeMesh, bark);
            r.sharedMaterials = new[] { bark, crownMaterial };
            Transform tt = r.transform;
            tt.rotation = Quaternion.Euler(0f, turn, 0f) * source.rotation;
            tt.localScale = source.lossyScale;
            tt.localScale *= height / r.bounds.size.y;
            tt.position = new Vector3(spot.x, 0f, spot.y);
            tt.position += Vector3.up * (Ground(terrain, spot) - 0.8f - r.bounds.min.y);
            return r;
        }
        MeshRenderer tree = Plant("Giant Tree", TreeSpot, TreeHeight, 40f, leaves);

        // One beyond each other edge, so every direction has something to walk toward.
        Plant("Rose Giant Tree", new Vector2(8f, 118f), 22f, 110f, Leaves("Giant Tree Leaves (Rose)", new Color(0.80f, 0.28f, 0.42f), new Color(1f, 0.70f, 0.78f)));
        Plant("Pearl Giant Tree", new Vector2(193f, 100f), 22f, 200f, Leaves("Giant Tree Leaves (Pearl)", new Color(0.78f, 0.62f, 0.60f), new Color(1f, 0.95f, 0.88f)));
        Plant("Golden Giant Tree South", new Vector2(88f, 7f), 24f, 300f, leaves);

        // Soft light round the crown and a pool of it on the slope. Two large cards and one ground patch only.
        Bounds b = tree.bounds;
        Vector3 crown = new Vector3(b.center.x, b.min.y + b.size.y * 0.62f, b.center.z);
        float r = b.extents.x;
        var cards = new List<(Vector3 centre, float radius, Color color)>
        {
            (crown, r * 1.7f, new Color(1f, 0.80f, 0.48f, 0.16f)),
            (crown + Vector3.up * r * 0.25f, r * 0.9f, new Color(1f, 0.90f, 0.66f, 0.14f)),
        };
        Draw(root, "Giant Tree Glow", SaveMesh(CardMesh(cards), "Giant Tree Glow"), LoadOrCreate("Giant Tree Glow", "Jannah/Environment/Glow Aura", m =>
        {
            m.SetFloat("_Cover", 0.35f);
            m.SetFloat("_Falloff", 1.8f);
            m.SetFloat("_Pulse", 0.08f);
        }));

        var water = LoadOrCreate("Spring Water", "Jannah/Environment/Falling Water", m =>
        {
            m.CopyPropertiesFromMaterial(AssetDatabase.LoadAssetAtPath<Material>(River));
            m.SetColor("_WaterColor", new Color(0.72f, 0.95f, 0.96f));
            m.SetColor("_DeepColor", new Color(0.28f, 0.70f, 0.80f));
            m.SetFloat("_FoamAmount", 0.30f);
            m.SetFloat("_FoamWithDrop", 0f);
            m.SetFloat("_BreakUp", 0f);
        });
        Draw(root, "Spring", SaveMesh(StreamMesh(terrain), "Spring"), water);
    }

    private static Material Leaves(string name, Color deep, Color hot) => LoadOrCreate(name, "Jannah/Environment/Glow Leaves", m =>
    {
        m.CopyPropertiesFromMaterial(AssetDatabase.LoadAssetAtPath<Material>(GoldLeaves));
        m.SetColor("_DeepColor", deep);
        m.SetColor("_HotColor", hot);
    });

    /// <summary>
    /// Nothing withers in Jannah: the baked scenery's bare trees become the leafy tree of the same shape, in the same
    /// spots. Safe to run again; needed again only after the scenery is re-baked.
    /// </summary>
    [MenuItem("Jannah/Look/Turn Dead Trees Green")]
    public static void ReviveTrees()
    {
        foreach (InstancedSceneryRenderer scenery in Object.FindObjectsByType<InstancedSceneryRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            InstancedSceneryData data = scenery.data;
            if (data == null || scenery.transform.root.name != "Environment") continue;

            // Bare batch -> the leafy batches (trunk, leaves) that replace it.
            var replace = new Dictionary<int, List<int>>();
            for (int i = 0; i < data.batches.Length; i++)
            {
                string from = data.batches[i].mesh != null ? data.batches[i].mesh.name : "";
                var match = System.Text.RegularExpressions.Regex.Match(from, @"^(?:Tree_(\d\d)_i_(LOD\d)|DeadTree_(\d\d)_(LOD_Impostor))$");
                if (!match.Success) continue;
                string number = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[3].Value;
                string to = $"Tree_{number}_a_" + (match.Groups[2].Success ? match.Groups[2].Value : match.Groups[4].Value);
                var leafy = new List<int>();
                for (int k = 0; k < data.batches.Length; k++)
                    if (data.batches[k].mesh != null && data.batches[k].mesh.name == to) leafy.Add(k);
                if (leafy.Count > 0) replace[i] = leafy;
                else Debug.LogWarning($"[JannahLook] No leafy version of {from}.");
            }
            if (replace.Count == 0) continue;

            var ranges = new List<InstancedSceneryData.Range>();
            int changed = 0;
            (int first, int count) Copy(int first, int count)
            {
                int start = ranges.Count;
                for (int r = first; r < first + count; r++)
                {
                    InstancedSceneryData.Range range = data.ranges[r];
                    if (!replace.TryGetValue(range.batch, out List<int> leafy)) { ranges.Add(range); continue; }
                    changed++;
                    foreach (int batch in leafy) { range.batch = batch; ranges.Add(range); }
                }
                return (start, ranges.Count - start);
            }
            for (int c = 0; c < data.cells.Length; c++)
            {
                InstancedSceneryData.Cell cell = data.cells[c];
                (cell.lod0First, cell.lod0Count) = Copy(cell.lod0First, cell.lod0Count);
                (cell.lod1First, cell.lod1Count) = Copy(cell.lod1First, cell.lod1Count);
                (cell.lod2First, cell.lod2Count) = Copy(cell.lod2First, cell.lod2Count);
                (cell.lod3First, cell.lod3Count) = Copy(cell.lod3First, cell.lod3Count);
                data.cells[c] = cell;
            }
            if (changed == 0) continue;
            data.ranges = ranges.ToArray();
            EditorUtility.SetDirty(data);
            AssetDatabase.SaveAssetIfDirty(data);
            bool on = scenery.enabled;
            scenery.enabled = false;
            scenery.enabled = on;
            Debug.Log($"[JannahLook] {data.name}: {changed} bare tree entries turned leafy.");
        }
    }

    /// <summary>A ribbon that follows the slope, ending in a round pool. One mesh, one draw.</summary>
    private static Mesh StreamMesh(Terrain terrain)
    {
        var v = new List<Vector3>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector3>();
        var tris = new List<int>();

        const int steps = 36, across = 5;
        Vector2 end = Stream[Stream.Length - 1];
        float poolY = Ground(terrain, end) + 0.16f, flow = 0f, lastY = float.MaxValue;
        Vector2 last = Stream[0];
        for (int i = 0; i <= steps; i++)
        {
            float t = i / (float)steps;
            Vector2 p = Path(t), dir = (Path(Mathf.Min(1f, t + 0.02f)) - Path(Mathf.Max(0f, t - 0.02f))).normalized;
            Vector2 side = new Vector2(dir.y, -dir.x);
            float width = Mathf.Lerp(1.3f, 2.6f, t);
            // Water never runs uphill: follow the ground, but only down.
            lastY = Mathf.Max(poolY + 0.03f, Mathf.Min(lastY, Ground(terrain, p) + 0.14f));
            flow += Vector2.Distance(p, last) / 2.2f;
            last = p;
            for (int k = 0; k <= across; k++)
            {
                float x = k / (float)across;
                Vector2 q = p + side * ((x - 0.5f) * width);
                float y = Mathf.Max(lastY, Ground(terrain, q) + 0.06f);
                v.Add(new Vector3(q.x, y, q.y));
                uv0.Add(new Vector2(x, flow));
                uv1.Add(new Vector3(0f, Mathf.Clamp01(t * 10f), width));
                if (i == 0 || k == 0) continue;
                int a = v.Count - 1, c = a - across - 1;
                tris.AddRange(new[] { c - 1, a - 1, c, c, a - 1, a });
            }
        }

        // Pool: rings, water flowing slowly outward.
        const int seg = 28, rings = 4;
        int start = v.Count;
        for (int ring = 0; ring <= rings; ring++)
            for (int s = 0; s <= seg; s++)
            {
                float ang = s / (float)seg * Mathf.PI * 2f, d = ring / (float)rings;
                float radius = PoolRadius * d * (1f + 0.10f * Mathf.Sin(ang * 3f) + 0.05f * Mathf.Sin(ang * 5f + 1f));
                v.Add(new Vector3(end.x + Mathf.Cos(ang) * radius, poolY, end.y + Mathf.Sin(ang) * radius));
                uv0.Add(new Vector2(0.18f + 0.64f * s / seg, d * PoolRadius / 2.2f));
                uv1.Add(new Vector3(0.3f, 1f, PoolRadius * 4f));
                if (ring == 0 || s == 0) continue;
                int a = v.Count - 1, c = a - seg - 1;
                tris.AddRange(new[] { c - 1, c, a - 1, c, a, a - 1 });
            }

        var mesh = new Mesh { name = "Spring Mesh" };
        mesh.SetVertices(v);
        mesh.SetUVs(0, uv0);
        mesh.SetUVs(1, uv1);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    private static Vector2 Path(float t)
    {
        float f = t * (Stream.Length - 1);
        int i = Mathf.Min((int)f, Stream.Length - 2);
        Vector2 a = Stream[Mathf.Max(0, i - 1)], b = Stream[i], c = Stream[i + 1], d = Stream[Mathf.Min(Stream.Length - 1, i + 2)];
        float u = f - i;
        return 0.5f * (2f * b + (c - a) * u + (2f * a - 5f * b + 4f * c - d) * u * u + (3f * b - a - 3f * c + d) * u * u * u);
    }

    // ------------------------------------------------------------------ meshes drawn by their shaders

    private static readonly Vector2[] Corners = { new Vector2(0, -1), new Vector2(0.62f, 0), new Vector2(0, 1), new Vector2(-0.62f, 0) };

    private static Mesh PetalMesh(int count)
    {
        var rnd = new System.Random(7);
        var v = new List<Vector3>(); var uv = new List<Vector2>(); var uv2 = new List<Vector2>(); var tris = new List<int>();
        for (int i = 0; i < count; i++)
        {
            var home = new Vector3((float)rnd.NextDouble(), (float)rnd.NextDouble(), (float)rnd.NextDouble());
            var data = new Vector2((float)rnd.NextDouble(), i / (float)count);
            int s = v.Count;
            foreach (Vector2 c in Corners) { v.Add(home); uv.Add(c); uv2.Add(data); }
            tris.AddRange(new[] { s, s + 1, s + 2, s, s + 2, s + 3 });
        }
        return Everywhere("Petals Mesh", v, uv, uv2, tris);
    }

    private static Mesh BirdMesh(int flocks, int perFlock)
    {
        var rnd = new System.Random(3);
        var v = new List<Vector3>(); var uv = new List<Vector2>(); var uv2 = new List<Vector2>(); var tris = new List<int>();
        for (int f = 0; f < flocks; f++)
            for (int i = 0; i < perFlock; i++)
            {
                float r = (float)rnd.NextDouble();
                var place = new Vector2(f, i);
                int s = v.Count;
                void P(float x, float y, float z, float wing) { v.Add(new Vector3(x, y, z)); uv.Add(new Vector2(wing, r)); uv2.Add(place); }
                P(0, 0, 0.42f, 0); P(0.07f, 0, 0, 0); P(-0.07f, 0, 0, 0); P(0.10f, 0, -0.48f, 0); P(-0.10f, 0, -0.48f, 0); // body, tail
                P(0.42f, 0.02f, 0.16f, 0.5f); P(0.36f, 0, -0.12f, 0.5f); P(0.92f, 0, -0.16f, 1);
                P(-0.42f, 0.02f, 0.16f, 0.5f); P(-0.36f, 0, -0.12f, 0.5f); P(-0.92f, 0, -0.16f, 1);
                foreach (int t in new[] { 0, 1, 2, 1, 3, 2, 2, 3, 4, 0, 5, 1, 1, 5, 6, 5, 7, 6, 0, 2, 8, 2, 9, 8, 8, 9, 10 }) tris.Add(s + t);
            }
        return Everywhere("Birds Mesh", v, uv, uv2, tris);
    }

    private static Mesh Everywhere(string name, List<Vector3> v, List<Vector2> uv, List<Vector2> uv2, List<int> tris)
    {
        var mesh = new Mesh { name = name };
        mesh.SetVertices(v);
        mesh.SetUVs(0, uv);
        mesh.SetUVs(1, uv2);
        mesh.SetTriangles(tris, 0, false);
        mesh.bounds = new Bounds(new Vector3(100f, 20f, 100f), Vector3.one * 800f); // the shader places it, so never cull
        return mesh;
    }

    private static Mesh CardMesh(List<(Vector3 centre, float radius, Color color)> cards)
    {
        var v = new List<Vector3>(); var c = new List<Color>(); var uv = new List<Vector2>(); var data = new List<Vector4>(); var tris = new List<int>();
        var bounds = new Bounds(cards[0].centre, Vector3.zero);
        foreach (var card in cards)
        {
            int s = v.Count;
            foreach (Vector2 k in new[] { new Vector2(-1, -1), new Vector2(1, -1), new Vector2(1, 1), new Vector2(-1, 1) })
            {
                v.Add(card.centre); c.Add(card.color); uv.Add(k); data.Add(new Vector4(card.radius, 0f, 0f, 0f));
            }
            tris.AddRange(new[] { s, s + 1, s + 2, s, s + 2, s + 3 });
            bounds.Encapsulate(new Bounds(card.centre, Vector3.one * card.radius * 2f));
        }
        var mesh = new Mesh { name = "Giant Tree Glow Mesh" };
        mesh.SetVertices(v); mesh.SetColors(c); mesh.SetUVs(0, uv); mesh.SetUVs(1, data); mesh.SetTriangles(tris, 0, false);
        mesh.bounds = bounds;
        return mesh;
    }

    // ------------------------------------------------------------------ helpers

    private static MeshRenderer Draw(Transform root, string name, Mesh mesh, Material material)
    {
        var go = new GameObject(name);
        go.transform.SetParent(root, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off;
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        return r;
    }

    private static Material LoadOrCreate(string name, string shader, System.Action<Material> setUp)
    {
        string path = $"{Dir}/{name}.mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m != null) return m;
        m = new Material(Shader.Find(shader));
        setUp?.Invoke(m);
        AssetDatabase.CreateAsset(m, path);
        return m;
    }

    private static Mesh SaveMesh(Mesh mesh, string name)
    {
        string path = $"{Dir}/{name} Mesh.asset";
        var old = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (old == null) { AssetDatabase.CreateAsset(mesh, path); return mesh; }
        EditorUtility.CopySerialized(mesh, old);
        EditorUtility.SetDirty(old);
        return old;
    }
}
