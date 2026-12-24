using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// <summary>
/// The clouds of the Zaman copy of Jikr Area 1: a solid sea of billows (one opaque surface) plus a
/// modest number of cumulus cards whose volumetric lighting is baked into one atlas.
///
/// They replace the CloudBank layers, which are switched off rather than deleted, so "Restore Old
/// Clouds" brings them straight back. Nothing here runs in the player: it is all meshes, one
/// texture pair and two materials.
/// </summary>
public static class JikrArea1CloudBuilder
{
    private const string Menu = "Tools/Environment/Jikr Area 1/Zaman Update/";
    private const string ScenePath = "Assets/Scenes/Zaman/Jikr Area 1 Zaman Update.unity";
    private const string Folder = "Assets/Art/Jikr Area 1 Zaman Update/Clouds";
    private const string AtlasPath = Folder + "/JA1_CloudAtlas.png";
    private const string LobePath = Folder + "/JA1_CloudLobes.png";
    private const string ComputePath = "Assets/Scripts/Editor/CloudBake.compute";
    private const string RootName = "Baked Clouds";
    private const string OldRootName = "Clouds";
    private const int Tile = 512, Columns = 4, Rows = 2;
    private const int Towers = 5; // tiles 0-4 are heaped cumulus, 5-7 long low banks

    private struct IslandInfo
    {
        public Vector3 Centre;
        public float R, Top, Bottom;
    }

    private struct Card
    {
        public Vector3 Centre;
        public float Width, Height, Brightness, Haze, Opacity, Sway, SeaFade;
        public int TileIndex;
        public bool Mirror;
        public IslandInfo Island;
    }

    private static readonly List<IslandInfo> Islands = new List<IslandInfo>();
    private static readonly List<IslandInfo> Spires = new List<IslandInfo>();
    private static readonly List<Vector3> FallEnds = new List<Vector3>();
    private static readonly List<Vector3> KeepOut = new List<Vector3>(); // x, z, radius
    internal static Vector2[][] hulls;
    private static bool fromScratch;
    private static System.Random rng;

    // ------------------------------------------------------------------------------------------

    [MenuItem(Menu + "Build Baked Clouds", priority = 44)]
    public static void BuildInOpenScene()
    {
        if (!Ready()) return;
        Build();
        Save();
    }

    [MenuItem(Menu + "Rebake Clouds From Scratch", priority = 45)]
    public static void Rebake()
    {
        if (!Ready()) return;
        // Overwrites the files in place: deleting and recreating them breaks references to them.
        fromScratch = true;
        try { Build(); }
        finally { fromScratch = false; }
        Save();
    }

    [MenuItem(Menu + "Restore Old Clouds", priority = 46)]
    public static void RestoreInOpenScene()
    {
        if (!Ready()) return;
        GameObject root = Root(RootName);
        if (root != null) Object.DestroyImmediate(root);
        SetOldClouds(true);
        Save();
    }

    private static bool Ready()
    {
        if (!Application.isPlaying && SceneManager.GetActiveScene().path == ScenePath) return true;
        Debug.LogError("[Clouds] Open " + ScenePath + " outside Play mode first.");
        return false;
    }

    private static void Save()
    {
        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        EditorSceneManager.SaveOpenScenes();
        AssetDatabase.SaveAssets();
    }

    private static GameObject Root(string name)
    {
        foreach (GameObject go in SceneManager.GetActiveScene().GetRootGameObjects())
            if (go.name == name) return go;
        return null;
    }

    private static void SetOldClouds(bool on)
    {
        GameObject old = Root(OldRootName);
        if (old != null) old.SetActive(on);
        GameObject islands = Root("Floating Islands");
        if (islands == null) return;
        foreach (CloudBank bank in islands.GetComponentsInChildren<CloudBank>(true)) bank.gameObject.SetActive(on);
    }

    // ------------------------------------------------------------------------------------------

    public static void Build()
    {
        if (!AssetDatabase.IsValidFolder(Folder))
            AssetDatabase.CreateFolder(Path.GetDirectoryName(Folder).Replace('\\', '/'), Path.GetFileName(Folder));

        GameObject previous = Root(RootName);
        if (previous != null) Object.DestroyImmediate(previous);
        rng = new System.Random(20261222);

        ReadScene();
        LoadOrBake(AtlasPath, BakeAtlas);
        LoadOrBake(LobePath, BakeLobes);
        MeasureHulls();

        Material sea = GetMaterial("JA1_CloudSea", "Jannah/Environment/Cloud Sea");
        Material cards = GetMaterial("JA1_CloudCards", "Jannah/Environment/Baked Cloud Card");
        // Load the textures only now: creating or importing an asset can invalidate ones loaded before it.
        sea.SetTexture("_LobeMap", AssetDatabase.LoadAssetAtPath<Texture2D>(LobePath));
        cards.SetTexture("_Atlas", AssetDatabase.LoadAssetAtPath<Texture2D>(AtlasPath));
        EditorUtility.SetDirty(sea);
        EditorUtility.SetDirty(cards);

        var root = new GameObject(RootName);
        var meshes = new List<Mesh>();
        BuildSea(root.transform, sea, meshes);
        BuildCards(root.transform, cards, meshes);
        SaveMeshes(root, meshes);
        SetOldClouds(false);

        long tris = 0;
        foreach (Mesh m in meshes) tris += m.GetIndexCount(0) / 3;
        Debug.Log("[Clouds] Built: " + meshes.Count + " meshes, " + tris + " triangles.");
    }

    private static Material GetMaterial(string name, string shader)
    {
        string path = Folder + "/" + name + ".mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(Shader.Find(shader)) { name = name };
            AssetDatabase.CreateAsset(mat, path);
        }
        else if (fromScratch)
        {
            var defaults = new Material(Shader.Find(shader));
            mat.shader = defaults.shader;
            mat.CopyPropertiesFromMaterial(defaults);
            Object.DestroyImmediate(defaults);
        }

        return mat;
    }

    private static void ReadScene()
    {
        Islands.Clear();
        Spires.Clear();
        FallEnds.Clear();
        KeepOut.Clear();
        Transform root = Root("Floating Islands").transform;
        foreach (string name in new[] { "Centre Island", "West Island", "East Island", "Waterfall Island" })
        {
            Transform t = root.Find(name);
            Bounds b = MeshBounds(t.Find("Rock"));
            var isl = new IslandInfo
            {
                Centre = new Vector3(b.center.x, t.position.y, b.center.z),
                R = (b.size.x + b.size.z) * 0.25f, Top = b.max.y, Bottom = b.min.y,
            };
            Islands.Add(isl);
            KeepOut.Add(new Vector3(isl.Centre.x, isl.Centre.z, isl.R));
            foreach (Transform c in t)
            {
                if (!c.name.StartsWith("Waterfall (")) continue;
                CloudBank spray = c.GetComponentInChildren<CloudBank>(true);
                foreach (CloudBank bank in c.GetComponentsInChildren<CloudBank>(true))
                    if (bank.name == "Spray") spray = bank;
                if (spray != null) FallEnds.Add(spray.transform.position);
            }
        }

        GameObject distant = Root("Distant Islands");
        if (distant == null) return;
        foreach (Transform t in distant.transform)
        {
            Bounds b = MeshBounds(t);
            float r = Mathf.Max(b.extents.x, b.extents.z);
            KeepOut.Add(new Vector3(b.center.x, b.center.z, r));
            if (t.name.StartsWith("Spire"))
                Spires.Add(new IslandInfo { Centre = new Vector3(b.center.x, 0f, b.center.z), R = r, Top = b.max.y, Bottom = b.min.y });
        }
    }

    private static Bounds MeshBounds(Transform t)
    {
        var renderers = t.GetComponentsInChildren<MeshRenderer>();
        Bounds b = renderers[0].bounds;
        foreach (MeshRenderer r in renderers) b.Encapsulate(r.bounds);
        return b;
    }

    // ------------------------------------------------------------------------------------------
    // The sea
    // ------------------------------------------------------------------------------------------

    private const float SeaBase = -66f;

    private static float Hash(int x, int z, int k)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + z * 668265263 + k * 1274126177);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / (float)0x1000000;
        }
    }

    /// <summary>Overlapping round domes, 0 in the creases to 1 on top; period > 0 makes it tile.</summary>
    private static float Domes(float x, float z, int salt, int period = 0)
    {
        int cx = Mathf.FloorToInt(x), cz = Mathf.FloorToInt(z);
        float best = 0f;
        for (int j = -1; j <= 1; j++)
        for (int i = -1; i <= 1; i++)
        {
            int hx = cx + i, hz = cz + j;
            if (period > 0) { hx = (hx % period + period) % period; hz = (hz % period + period) % period; }
            float px = cx + i + 0.15f + 0.7f * Hash(hx, hz, salt), pz = cz + j + 0.15f + 0.7f * Hash(hx, hz, salt + 1);
            float r = 0.75f + 0.25f * Hash(hx, hz, salt + 2);
            float d2 = ((x - px) * (x - px) + (z - pz) * (z - pz)) / (r * r);
            if (d2 >= 1f) continue;
            // Rounded shoulders, not a true half ball: its vertical rim turns every crease into a
            // crack, and the sea into snow and rock.
            float h = (1f - d2) * (1f + 0.45f * d2) * (0.65f + 0.35f * Hash(hx, hz, salt + 3));
            // Polynomial smooth max: creases, but not knife cuts.
            float k = Mathf.Max(0.22f - Mathf.Abs(best - h), 0f) / 0.22f;
            best = Mathf.Max(best, h) + k * k * 0.055f;
        }

        return best;
    }

    private static float SeaHeight(float x, float z, out float open)
    {
        float r = Mathf.Sqrt(x * x + z * z);
        // Uneven ground for the domes, so no billow is a clean circle.
        float wx = (Mathf.PerlinNoise(x * 0.021f + 31f, z * 0.021f + 7f) - 0.5f) * 34f;
        float wz = (Mathf.PerlinNoise(x * 0.021f + 83f, z * 0.021f + 53f) - 0.5f) * 34f;
        float swell = Mathf.PerlinNoise(x * 0.0065f + 12f, z * 0.0065f + 91f);
        float far = Mathf.InverseLerp(250f, 900f, r);
        float a = Domes((x + wx) / 62f, (z + wz) / 62f, 11);
        float b = Domes((x + wx * 0.7f) / 27f, (z + wz * 0.7f) / 27f, 23) * (1f - Mathf.InverseLerp(420f, 700f, r));
        float c = Domes((x + wx * 0.4f) / 12.5f, (z + wz * 0.4f) / 12.5f, 37) * (1f - Mathf.InverseLerp(190f, 320f, r));
        float h = SeaBase + 19f * a * (0.35f + 1.1f * swell) + 6f * swell + 8.5f * b + 3.6f * c + far * 10f;

        // A soft mound under each waterfall, so the water always ends inside the cloud.
        foreach (Vector3 f in FallEnds)
        {
            float d2 = (x - f.x) * (x - f.x) + (z - f.z) * (z - f.z);
            if (d2 > 3600f) continue;
            float target = -45f + 4f * b + 2.6f * c;
            h = Mathf.Lerp(h, Mathf.Max(h, target), Mathf.Exp(-d2 / 420f));
        }

        // Cloud piles up against the far rock spires, so they do not meet a flat waterline.
        foreach (IslandInfo s in Spires)
        {
            float d = new Vector2(x - s.Centre.x, z - s.Centre.z).magnitude / (s.R * 1.7f);
            if (d < 2.5f) h += (8f + 10f * Domes(x / 16f, z / 16f, 91)) * Mathf.Exp(-d * d);
        }

        open = Mathf.Clamp01(0.1f + 0.45f * a + 0.4f * b + 0.2f * c + 0.25f * (swell - 0.4f));
        return h;
    }

    private static float SeaHeight(float x, float z) => SeaHeight(x, z, out _);

    private static float IslandShadow(Vector3 p, Vector3 toSun)
    {
        float s = 0f;
        foreach (IslandInfo i in Islands)
        {
            float y = Mathf.Lerp(i.Top, i.Bottom, 0.35f);
            Vector3 q = p + toSun * ((y - p.y) / toSun.y);
            float d = new Vector2(q.x - i.Centre.x, q.z - i.Centre.z).magnitude;
            s = Mathf.Max(s, 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(i.R * 0.55f, i.R * 1.35f, d)));
        }

        return s;
    }

    private static void BuildSea(Transform root, Material mat, List<Mesh> meshes)
    {
        const int Around = 208, Sectors = 16, Per = Around / Sectors;
        var radii = new List<float> { 0f };
        while (radii[radii.Count - 1] < 1900f)
        {
            float r = radii[radii.Count - 1];
            radii.Add(r + Mathf.Max(3.6f, r * 2f * Mathf.PI / Around * 0.95f));
        }

        int rings = radii.Count;
        var parent = new GameObject("Cloud Sea").transform;
        parent.SetParent(root, false);
        Vector3 toSun = -RenderSettings.sun.transform.forward;

        for (int s = 0; s < Sectors; s++)
        {
            var v = new List<Vector3>();
            var n = new List<Vector3>();
            var c = new List<Color32>();
            var t = new List<int>();
            for (int j = 0; j < rings; j++)
            for (int i = 0; i <= Per; i++)
            {
                float ang = (s * Per + i) % Around * 2f * Mathf.PI / Around, r = radii[j];
                float x = Mathf.Cos(ang) * r, z = Mathf.Sin(ang) * r;
                float h = SeaHeight(x, z, out float open);
                float e = Mathf.Max(1.2f, r * 0.012f);
                float dx = (SeaHeight(x + e, z) - SeaHeight(x - e, z)) / (2f * e);
                float dz = (SeaHeight(x, z + e) - SeaHeight(x, z - e)) / (2f * e);
                var p = new Vector3(x, h, z);
                v.Add(p);
                n.Add(new Vector3(-dx, 1f, -dz).normalized);
                float detail = 1f - 0.85f * Mathf.InverseLerp(150f, 800f, r);
                c.Add(new Color(open, IslandShadow(p, toSun), detail, 1f));
            }

            for (int j = 0; j < rings - 1; j++)
            for (int i = 0; i < Per; i++)
            {
                int a = j * (Per + 1) + i, b = a + 1, d = a + Per + 1, e = d + 1;
                if (j > 0) { t.Add(a); t.Add(b); t.Add(d); }
                t.Add(b); t.Add(e); t.Add(d);
            }

            var mesh = new Mesh { name = "Cloud Sea " + s };
            mesh.SetVertices(v);
            mesh.SetNormals(n);
            mesh.SetColors(c);
            mesh.SetTriangles(t, 0);
            mesh.RecalculateBounds();
            Bounds mb = mesh.bounds;
            mb.Expand(new Vector3(0f, 3f, 0f));
            mesh.bounds = mb;
            meshes.Add(mesh);
            AddRenderer(parent, mesh, mat, Vector3.zero);
        }
    }

    private static MeshRenderer AddRenderer(Transform parent, Mesh mesh, Material mat, Vector3 position)
    {
        var go = new GameObject(mesh.name);
        // Same layer as the old clouds: seen by the main camera, not by a minimap.
        int layer = LayerMask.NameToLayer("Culling Layer");
        if (layer >= 0) go.layer = layer;
        go.transform.SetParent(parent, false);
        go.transform.position = position;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off;
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        r.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        return r;
    }

    // ------------------------------------------------------------------------------------------
    // The cards
    // ------------------------------------------------------------------------------------------

    private static float Rand(float a, float b) => a + (b - a) * (float)rng.NextDouble();

    private static bool Blocked(Vector3 p, float reach)
    {
        foreach (Vector3 k in KeepOut)
            if (new Vector2(p.x - k.x, p.z - k.y).magnitude < k.z + reach) return true;
        return false;
    }

    private static Card NewCard(Vector3 centre, float width, bool tower)
    {
        return new Card
        {
            Centre = centre, Width = width, Height = width, Brightness = Rand(0.96f, 1f), Opacity = 1f, Sway = 1f,
            SeaFade = 10f, TileIndex = tower ? rng.Next(Towers) : Towers + rng.Next(Columns * Rows - Towers),
            Mirror = rng.Next(2) == 0,
        };
    }

    private static void BuildCards(Transform root, Material mat, List<Mesh> meshes)
    {
        // ---- Horizon: heaped cumulus rising out of the sea all round. Never re-sorted against
        // each other (the rings are drawn far to near), so they merge into eight sectors.
        var horizon = new List<Card>();
        AddRing(horizon, 34, 1300f, 1400f, 640f, 800f, 0.6f, 0.68f, true);
        AddRing(horizon, 24, 1000f, 1150f, 330f, 500f, 0.35f, 0.48f);
        AddRing(horizon, 19, 620f, 760f, 190f, 300f, 0.14f, 0.24f);
        horizon.Sort((a, b) => (b.Centre.x * b.Centre.x + b.Centre.z * b.Centre.z).CompareTo(a.Centre.x * a.Centre.x + a.Centre.z * a.Centre.z));
        var parent = new GameObject("Horizon Cumulus").transform;
        parent.SetParent(root, false);
        const int Sectors = 8;
        for (int s = 0; s < Sectors; s++)
        {
            List<Card> part = horizon.FindAll(c => (int)((Mathf.Atan2(c.Centre.z, c.Centre.x) / (2f * Mathf.PI) + 1f) * Sectors) % Sectors == s);
            if (part.Count == 0) continue;
            Mesh mesh = CardMesh("Horizon " + s, part, Vector3.zero);
            meshes.Add(mesh);
            AddRenderer(parent, mesh, mat, Vector3.zero).sortingOrder = -2;
        }

        // ---- Everything nearer is one renderer per cloud, so Unity sorts them properly.
        var near = new List<Card>();

        // Cumulus standing in the sea at mid distance.
        for (int i = 0, tries = 0; i < 9 && tries < 200; tries++)
        {
            float ang = (i + Rand(-0.3f, 0.3f)) / 9f * 2f * Mathf.PI, r = Rand(270f, 430f), w = Rand(95f, 150f);
            var p = new Vector3(Mathf.Cos(ang) * r, 0f, Mathf.Sin(ang) * r);
            if (Blocked(p, w * 0.45f)) continue;
            p.y = SeaHeight(p.x, p.z) + w * 0.24f;
            Card c = NewCard(p, w, true);
            c.Haze = 0.1f;
            near.Add(c);
            i++;
        }

        // Low banks lying on the sea, so its surface breaks into real vapour here and there.
        for (int i = 0, tries = 0; i < 16 && tries < 400; tries++)
        {
            float ang = (i + Rand(-0.4f, 0.4f)) / 16f * 2f * Mathf.PI, r = Rand(85f, 260f), w = Rand(60f, 100f);
            var p = new Vector3(Mathf.Cos(ang) * r, 0f, Mathf.Sin(ang) * r);
            p.y = SeaHeight(p.x, p.z) + w * 0.09f;
            Card c = NewCard(p, w, false);
            c.SeaFade = 8f;
            near.Add(c);
            i++;
        }

        // Round each island, three tiers that make it float IN the clouds rather than above them:
        // a thick bank the lower rock sinks into, lighter veils across the cliff above it, and a
        // few loose wisps out at grass height. Then a pillow under the tip.
        foreach (IslandInfo isl in Islands)
        {
            bool big = isl.R > 28f;
            AddTier(near, isl, big ? 13 : 9, 1.25f, 1.5f, 0.12f, 0.34f, 1.35f, 1.75f, 1f, false);
            AddTier(near, isl, big ? 10 : 7, 1.35f, 1.6f, 0.45f, 0.66f, 0.8f, 1.15f, 0.92f, true);
            AddTier(near, isl, big ? 6 : 4, 1.75f, 2.2f, 0.78f, 0.98f, 0.5f, 0.8f, 0.8f, true);
            AddFrontClouds(near, isl);
            for (int i = 0; i < 2; i++)
            {
                Vector3 p = isl.Centre + new Vector3(Rand(-0.35f, 0.35f), 0f, Rand(-0.35f, 0.35f)) * isl.R;
                float w = isl.R * Rand(1.5f, 1.9f);
                p.y = isl.Bottom - w * 0.13f; // wholly under the tip: a card cut by rock leaves stray tufts
                Card c = NewCard(p, w, false);
                c.Island = isl;
                near.Add(c);
            }
        }

        // The far rock spires stand in the sea too: hide where they go in.
        foreach (IslandInfo spire in Spires)
            for (int i = 0; i < 3; i++)
            {
                // One squarely on the side facing the islands, two flanking it.
                float ang = Mathf.Atan2(-spire.Centre.z, -spire.Centre.x) + (i == 0 ? 0f : i == 1 ? 1.1f : -1.1f) + Rand(-0.15f, 0.15f);
                float w = spire.R * Rand(4f, 5f);
                Vector3 p = spire.Centre + new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * (spire.R * 1.3f + 6f);
                p.y = SeaHeight(p.x, p.z) + w * (i == 0 ? 0.08f : 0f);
                Card c = NewCard(p, w, i == 0);
                c.Haze = 0.12f;
                c.SeaFade = 4f;
                c.Island = spire;
                near.Add(c);
            }

        // Spray where each waterfall meets the sea.
        foreach (Vector3 f in FallEnds)
            for (int i = 0; i < 2; i++)
            {
                Card c = NewCard(new Vector3(f.x + Rand(-4f, 4f), f.y + Rand(3f, 5f), f.z + Rand(-4f, 1f)), Rand(17f, 24f), i == 0);
                c.SeaFade = 5f;
                c.Opacity = 0.9f;
                c.Sway = 0.3f;
                near.Add(c);
            }

        // A few loose clouds drifting between the islands and the horizon.
        for (int i = 0, tries = 0; i < 9 && tries < 300; tries++)
        {
            float ang = (i + Rand(-0.4f, 0.4f)) / 9f * 2f * Mathf.PI, r = Rand(135f, 230f), w = Rand(34f, 58f);
            var p = new Vector3(Mathf.Cos(ang) * r, Rand(-28f, 4f), Mathf.Sin(ang) * r);
            if (Blocked(p, w * 0.5f)) continue;
            Card c = NewCard(p, w, i % 2 == 0);
            c.Opacity = 0.92f;
            c.Sway = 3f;
            near.Add(c);
            i++;
        }

        parent = new GameObject("Near Clouds").transform;
        parent.SetParent(root, false);
        for (int i = 0; i < near.Count; i++)
        {
            Mesh mesh = CardMesh("Cloud " + i, new List<Card> { near[i] }, near[i].Centre);
            meshes.Add(mesh);
            AddRenderer(parent, mesh, mat, near[i].Centre);
        }
    }

    /// <summary>
    /// Clouds in front of the cliff as the main camera sees it. That camera looks down on the
    /// islands, so a cloud merely beside the rock is seen against the sea; these are slid from the
    /// part of the cliff they should cover toward the camera until they clear the rock.
    /// </summary>
    private static void AddFrontClouds(List<Card> list, IslandInfo isl)
    {
        Vector3 cam = Camera.main.transform.position;
        Vector3 toCam = cam - isl.Centre;
        toCam.y = 0f;
        toCam.Normalize();
        var side = new Vector3(toCam.z, 0f, -toCam.x);
        float depth = isl.Top - isl.Bottom;
        // Across the cliff (in radii), height on it (0 tip, 1 grass), width (in radii).
        Vector3[] spots =
        {
            new Vector3(-1.05f, 0.42f, 1.0f), new Vector3(-0.62f, 0.2f, 1.15f), new Vector3(-0.15f, 0.06f, 1.25f),
            new Vector3(0.35f, 0.1f, 1.2f), new Vector3(0.75f, 0.24f, 1.1f), new Vector3(1.12f, 0.46f, 0.95f),
        };
        foreach (Vector3 s in spots)
        {
            Vector3 target = isl.Centre + side * (isl.R * (s.x + Rand(-0.08f, 0.08f))) + toCam * (isl.R * 0.5f);
            target.y = isl.Bottom + depth * (s.y + 0.12f + Rand(-0.04f, 0.04f));
            Vector3 step = (cam - target).normalized;
            Vector3 p = target;
            for (int i = 0; i < 200 && new Vector2(p.x - isl.Centre.x, p.z - isl.Centre.z).magnitude < isl.R * 1.4f; i++) p += step;
            float w = isl.R * s.z * Rand(0.95f, 1.1f);
            if (OtherIsland(isl, p, w * 0.2f)) continue;
            Card c = NewCard(p, w, true);
            c.Island = isl;
            c.Sway = 0.7f;
            list.Add(c);
        }
    }

    /// <summary>A ring of clouds round one island. Distances and widths are in island radii,
    /// heights in fractions of its depth (0 = rock tip, 1 = grass).</summary>
    private static void AddTier(List<Card> list, IslandInfo isl, int count, float out0, float out1, float y0, float y1,
                                float w0, float w1, float opacity, bool clearOfFalls)
    {
        float depth = isl.Top - isl.Bottom, turn = Rand(0f, 1f);
        for (int i = 0; i < count; i++)
        {
            float ang = (i + turn + Rand(-0.25f, 0.25f)) / count * 2f * Mathf.PI;
            var dir = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
            Vector3 p = isl.Centre + dir * isl.R * Rand(out0, out1);
            float w = isl.R * Rand(w0, w1);
            // Heaped clouds mostly: a low bank is too thin to cover any rock.
            Card c = NewCard(p, w, i % 4 != 3);
            // A heap's top is about 0.17 widths above its centre; keep it off the grass and bridges.
            c.Centre.y = Mathf.Min(isl.Bottom + depth * Rand(y0, y1), isl.Top - 1f - w * 0.17f);
            c.Opacity = opacity;
            c.Island = isl;
            if (clearOfFalls && NearFall(isl, dir)) continue;
            if (OtherIsland(isl, p, w * 0.3f)) continue;
            list.Add(c);
        }
    }
    private static void AddRing(List<Card> list, int count, float r0, float r1, float w0, float w1, float haze0, float haze1, bool low = false)
    {
        for (int i = 0; i < count; i++)
        {
            float ang = (i + Rand(-0.35f, 0.35f)) / count * 2f * Mathf.PI, r = Rand(r0, r1), w = Rand(w0, w1);
            var p = new Vector3(Mathf.Cos(ang) * r, 0f, Mathf.Sin(ang) * r);
            p.y = SeaBase + w * Rand(0.2f, 0.3f);
            Card c = NewCard(p, w, !low && rng.Next(4) != 0);
            if (low) c.Centre.y -= 75f;
            c.Haze = Rand(haze0, haze1);
            c.SeaFade = 35f;
            c.Sway = 0.5f;
            list.Add(c);
        }
    }

    private static bool NearFall(IslandInfo isl, Vector3 dir)
    {
        foreach (Vector3 f in FallEnds)
        {
            var d = new Vector3(f.x - isl.Centre.x, 0f, f.z - isl.Centre.z);
            if (d.magnitude < isl.R * 1.6f && Vector3.Angle(d, dir) < 17f) return true;
        }

        return false;
    }

    private static bool OtherIsland(IslandInfo self, Vector3 p, float reach)
    {
        foreach (IslandInfo o in Islands)
            if (o.Centre != self.Centre && new Vector2(p.x - o.Centre.x, p.z - o.Centre.z).magnitude < o.R + reach) return true;
        return false;
    }

    private static Mesh CardMesh(string name, List<Card> cards, Vector3 origin)
    {
        var v = new List<Vector3>();
        var uv = new List<Vector2>();
        var corner = new List<Vector4>();
        var island = new List<Vector4>();
        var fades = new List<Vector4>();
        var colors = new List<Color>();
        var t = new List<int>();
        var bounds = new Bounds(cards[0].Centre - origin, Vector3.zero);
        foreach (Card c in cards)
        {
            int first = v.Count;
            float phase = Rand(0f, 1f);
            int col = c.TileIndex % Columns, row = c.TileIndex / Columns;
            foreach (Vector2 h in hulls[c.TileIndex])
            {
                v.Add(c.Centre - origin);
                uv.Add(new Vector2((col + h.x * 0.5f + 0.5f) / Columns, (row + h.y * 0.5f + 0.5f) / Rows));
                corner.Add(new Vector4(h.x * c.Width * 0.5f * (c.Mirror ? -1f : 1f), h.y * c.Height * 0.5f, phase, c.Sway));
                island.Add(new Vector4(c.Island.Centre.x - origin.x, c.Island.Centre.z - origin.z, c.Island.R, c.Island.Bottom - origin.y));
                fades.Add(new Vector4(c.Island.Top - origin.y, SeaHeight(c.Centre.x, c.Centre.z) - 1f - origin.y, c.SeaFade, 0f));
                colors.Add(new Color(c.Brightness, c.Mirror ? 1f : 0f, c.Haze, c.Opacity));
            }

            for (int i = 1; i < hulls[c.TileIndex].Length - 1; i++) { t.Add(first); t.Add(first + i); t.Add(first + i + 1); }
            bounds.Encapsulate(new Bounds(c.Centre - origin, Vector3.one * (c.Width * 1.05f + 8f * c.Sway)));
        }

        var mesh = new Mesh { name = name };
        mesh.SetVertices(v);
        mesh.SetUVs(0, uv);
        mesh.SetUVs(1, corner);
        mesh.SetUVs(2, island);
        mesh.SetUVs(3, fades);
        mesh.SetColors(colors);
        mesh.SetTriangles(t, 0);
        mesh.bounds = bounds;
        return mesh;
    }

    /// <summary>All the meshes live in one asset; rebuilding replaces it.</summary>
    private static void SaveMeshes(GameObject root, List<Mesh> meshes)
    {
        string path = Folder + "/JA1_CloudMeshes.asset";
        AssetDatabase.DeleteAsset(path);
        AssetDatabase.CreateAsset(meshes[0], path);
        for (int i = 1; i < meshes.Count; i++) AssetDatabase.AddObjectToAsset(meshes[i], path);
        AssetDatabase.SaveAssets();
    }

    // ------------------------------------------------------------------------------------------
    // Textures
    // ------------------------------------------------------------------------------------------

    private static Texture2D LoadOrBake(string path, System.Func<Texture2D> bake)
    {
        if (fromScratch || !File.Exists(path))
        {
            Texture2D tex = bake();
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(path);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            bool atlas = path == AtlasPath;
            imp.sRGBTexture = false;
            imp.alphaSource = atlas ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None;
            imp.alphaIsTransparency = false;
            imp.mipmapEnabled = true;
            imp.streamingMipmaps = false;
            imp.wrapMode = atlas ? TextureWrapMode.Clamp : TextureWrapMode.Repeat;
            imp.maxTextureSize = 2048;
            foreach (string platform in new[] { "Android", "iPhone" })
                imp.SetPlatformTextureSettings(new TextureImporterPlatformSettings
                {
                    name = platform, overridden = true, maxTextureSize = 2048,
                    format = atlas ? TextureImporterFormat.ASTC_5x5 : TextureImporterFormat.ASTC_6x6,
                });
            imp.SaveAndReimport();
        }

        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    /// <summary>A tiling heap of small domes: slope in RG, height in B.</summary>
    private static Texture2D BakeLobes()
    {
        const int N = 512;
        var h = new float[N, N];
        for (int y = 0; y < N; y++)
        for (int x = 0; x < N; x++)
        {
            float u = x / (float)N, v = y / (float)N;
            float wu = Mathf.Sin((v + u) * 2f * Mathf.PI) * 0.02f, wv = Mathf.Sin((u - v) * 4f * Mathf.PI) * 0.015f;
            h[x, y] = 0.55f * Domes((u + wu) * 4f, (v + wv) * 4f, 51, 4) + 0.3f * Domes((u + wv) * 9f, (v + wu) * 9f, 61, 9)
                    + 0.15f * Domes(u * 19f, v * 19f, 71, 19);
        }

        var px = new Color[N * N];
        for (int y = 0; y < N; y++)
        for (int x = 0; x < N; x++)
        {
            float dx = h[(x + 2) % N, y] - h[(x + N - 2) % N, y], dy = h[x, (y + 2) % N] - h[x, (y + N - 2) % N];
            px[y * N + x] = new Color(0.5f - Mathf.Clamp(dx * 7f, -1f, 1f) * 0.5f, 0.5f - Mathf.Clamp(dy * 7f, -1f, 1f) * 0.5f, h[x, y]);
        }

        var tex = new Texture2D(N, N, TextureFormat.RGB24, false, true);
        tex.SetPixels(px);
        return tex;
    }

    /// <summary>Heap balls into a cumulus: a broad base, then smaller and smaller heads on top.</summary>
    private static List<Vector4> HeapBalls(int tile, System.Random r, out float baseY)
    {
        System.Func<float, float, float> R = (a, b) => a + (b - a) * (float)r.NextDouble();
        var balls = new List<Vector4>();
        bool tower = tile < Towers;
        baseY = tower ? -0.5f : -0.2f;
        int core = tower ? 7 : 9;
        float half = tower ? 0.52f : 0.66f, peak = R(-0.25f, 0.25f), tall = tower ? R(0.35f, 0.62f) : R(0.02f, 0.14f);
        for (int i = 0; i < core; i++)
        {
            float x = Mathf.Lerp(-half, half, i / (core - 1f)) + R(-0.05f, 0.05f);
            float envelope = Mathf.Exp(-(x - peak) * (x - peak) / (tower ? 0.09f : 0.3f));
            float rad = Mathf.Lerp(0.12f, tower ? 0.27f : 0.17f, envelope) * R(0.85f, 1.1f);
            balls.Add(new Vector4(x, baseY + rad * 0.55f, R(-0.2f, 0.2f), rad));
            for (float y = baseY + rad; tower && y < baseY + tall * envelope * 1.25f; y += rad * 0.75f)
                balls.Add(new Vector4(x * (1f - 0.25f * (y - baseY)) + R(-0.08f, 0.08f), y, R(-0.18f, 0.18f), rad * R(0.65f, 0.95f)));
        }

        int parents = balls.Count;
        for (int i = 0; balls.Count < 90 && i < 400; i++)
        {
            Vector4 p = balls[r.Next(i < 60 ? parents : balls.Count)];
            if (p.w < 0.07f) continue;
            var d = new Vector3(R(-1f, 1f), R(-0.1f, 1f), R(-1f, 0.5f)).normalized;
            float rad = p.w * R(0.38f, 0.6f);
            var c = new Vector4(p.x + d.x * p.w * 0.9f, p.y + d.y * p.w * 0.9f, p.z + d.z * p.w * 0.9f, rad);
            if (Mathf.Abs(c.x) + rad > 0.88f || c.y + rad > 0.85f || Mathf.Abs(c.z) + rad > 0.85f) continue;
            balls.Add(c);
        }

        return balls;
    }

    private static Texture2D BakeAtlas()
    {
        var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
        int kDensity = cs.FindKernel("Density"), kRender = cs.FindKernel("Render");
        var volume = new RenderTexture(Tile, Tile, 0, RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear)
        {
            dimension = TextureDimension.Tex3D, volumeDepth = Tile / 2, enableRandomWrite = true,
            filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
        };
        volume.Create();
        var target = new RenderTexture(Tile, Tile, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { enableRandomWrite = true };
        target.Create();
        var atlas = new Texture2D(Tile * Columns, Tile * Rows, TextureFormat.RGBA32, false, true);
        RenderTexture active = RenderTexture.active;

        for (int tile = 0; tile < Columns * Rows; tile++)
        {
            List<Vector4> balls = HeapBalls(tile, new System.Random(500 + tile * 17), out float baseY);
            var array = new Vector4[96];
            balls.CopyTo(array);
            cs.SetVectorArray("_Balls", array);
            cs.SetInt("_BallCount", balls.Count);
            cs.SetFloat("_Seed", 10f + tile * 7.3f);
            cs.SetFloat("_BaseY", baseY);
            cs.SetFloat("_Wispy", tile < Towers ? 0f : 0.35f);
            cs.SetTexture(kDensity, "_Volume", volume);
            cs.SetTexture(kRender, "_VolumeRead", volume);
            cs.SetTexture(kRender, "_Tile", target);

            // Small bites, so a slow GPU never trips the driver's watchdog.
            for (int z = 0; z < Tile / 2; z += 8)
            {
                cs.SetInt("_SliceStart", z);
                cs.Dispatch(kDensity, Tile / 8, Tile / 8, 8);
                GL.Flush();
            }

            for (int y = 0; y < Tile; y += 32)
            {
                cs.SetInt("_SliceStart", y);
                cs.Dispatch(kRender, Tile / 8, 4, 1);
                GL.Flush();
            }

            RenderTexture.active = target;
            // ReadPixels into an 8-bit texture; compute row 0 is the bottom of the cloud.
            var read = new Texture2D(Tile, Tile, TextureFormat.RGBAFloat, false, true);
            read.ReadPixels(new Rect(0, 0, Tile, Tile), 0, 0);
            Color[] px = read.GetPixels();
            Object.DestroyImmediate(read);
            atlas.SetPixels(tile % Columns * Tile, tile / Columns * Tile, Tile, Tile, px);
        }

        RenderTexture.active = active;
        volume.Release();
        target.Release();
        return atlas;
    }

    /// <summary>The tightest octagon round each baked cloud, in the tile's -1..1 space.</summary>
    internal static void MeasureHulls()
    {
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
        tex.LoadImage(File.ReadAllBytes(AtlasPath));
        Color32[] px = tex.GetPixels32();
        int width = tex.width;
        Object.DestroyImmediate(tex);
        hulls = new Vector2[Columns * Rows][];
        for (int tile = 0; tile < hulls.Length; tile++)
        {
            var reach = new float[8];
            var dirs = new Vector2[8];
            for (int k = 0; k < 8; k++)
            {
                dirs[k] = new Vector2(Mathf.Cos(k * Mathf.PI / 4f), Mathf.Sin(k * Mathf.PI / 4f));
                reach[k] = -9f;
            }

            int ox = tile % Columns * Tile, oy = tile / Columns * Tile;
            for (int y = 0; y < Tile; y += 2)
            for (int x = 0; x < Tile; x += 2)
            {
                if (px[(oy + y) * width + ox + x].a < 5) continue;
                var p = new Vector2((x + 0.5f) / Tile * 2f - 1f, (y + 0.5f) / Tile * 2f - 1f);
                for (int k = 0; k < 8; k++) reach[k] = Mathf.Max(reach[k], Vector2.Dot(p, dirs[k]) + 0.012f);
            }

            hulls[tile] = new Vector2[8];
            for (int k = 0; k < 8; k++)
            {
                Vector2 a = dirs[k], b = dirs[(k + 1) % 8];
                float ra = reach[k], rb = reach[(k + 1) % 8], det = a.x * b.y - a.y * b.x;
                hulls[tile][k] = new Vector2((ra * b.y - rb * a.y) / det, (a.x * rb - b.x * ra) / det);
            }
        }
    }
}
