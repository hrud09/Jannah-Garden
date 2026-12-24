using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// <summary>
/// A richer hero cloud (Blossom Isle, the big one in front) for the Zaman copy of Cloud Garden.
///
/// The island keeps its place, outline and walkable top. Its sides become heaped cumulus with soft
/// baked puffs round them; the top gets a pond whose stream runs to the lip and pours off it, a
/// stone path, a full meadow and brighter blossom trees; the ivy is finer. What it replaces is
/// switched off, never deleted, so "Restore Old Hero Cloud" brings everything back. All new assets
/// go in HeroDir; the original Cloud Garden scene and its art are not touched.
/// </summary>
public static partial class CloudGardenBuilder
{
    private const string HeroMenu = "Tools/Environment/Cloud Garden/Zaman Update/";
    private const string HeroScene = "Assets/Scenes/Zaman/Cloud Garden Zaman Update.unity";
    private const string ZamanAssets = "Assets/Scenes/Zaman/Cloud Garden Zaman Update Assets";
    private const string HeroDir = ZamanAssets + "/Hero Cloud";
    private const string HeroRoot = "Hero Cloud";
    private const string OldDressing = ZamanAssets + "/CG_Dressing_Instanced.asset";
    private const string TSI = "Assets/Packs and Plugins/ToonScapes/Spring Isles/Prefabs/";

    private static readonly Vector3 HeroCentre = new Vector3(-16f, 0f, 24f);

    // Everything below is in the island's local x,z.
    private const float WaterY = 0.28f;
    private static readonly Vector2 PondCentre = new Vector2(-0.9f, -3.1f);
    private static readonly Vector2 PondSize = new Vector2(3.5f, 2.7f);
    private const float StreamHalf = 0.95f;
    private static readonly Vector2[] StreamKeys =
    {
        new Vector2(-0.7f, -4.6f), new Vector2(0.2f, -6.8f), new Vector2(1.9f, -9.2f), new Vector2(3.2f, -11.8f),
        new Vector2(4.3f, -14.6f), new Vector2(5.4f, -17.6f), new Vector2(6.6f, -21f),
    };
    private static readonly Vector2[][] PathKeys =
    {
        new[] { new Vector2(9.6f, 4.3f), new Vector2(8.6f, 1.2f), new Vector2(7.4f, -1.6f), new Vector2(7.4f, -4.4f) },
        new[] { new Vector2(3.1f, 11.6f), new Vector2(3.9f, 8.0f), new Vector2(5.2f, 4.4f), new Vector2(7.6f, 1.4f) },
    };
    private static readonly Vector2 Seat = new Vector2(5.0f, -5.8f);
    private static List<Vector2> stream;
    private static List<Vector2>[] paths;

    [MenuItem(HeroMenu + "Build Better Hero Cloud", priority = 60)]
    public static void BuildHero()
    {
        if (!HeroReady()) return;
        RestoreHeroObjects();
        EnsureFolder(HeroDir);
        noise = AssetDatabase.LoadAssetAtPath<Texture2D>(NoisePath);
        LoadHeroStatics();

        stream = Spline(StreamKeys, 0.35f);
        paths = new[] { Spline(PathKeys[0], 0.3f), Spline(PathKeys[1], 0.3f) };

        Transform island = GameObject.Find("Cloud Islands").transform.Find("Blossom Isle");
        Transform cloud = island.Find("Cloud_Blossom Isle");
        var root = new GameObject(HeroRoot).transform;
        // Inside "Cloud Islands": the game hides that group until the player flies there.
        root.SetParent(island.parent, false);

        // Same recipe as the original, so the outline and the puffs line up with the real cloud.
        // The name only decides where shared helpers save, keeping them off the original's assets.
        var isl = new Island("Blossom Isle Hero", HeroCentre, 17f, 16f, 101, 2) { FlatTop = true };
        SculptIsland(isl);

        BuildHeroBody(cloud, isl);
        BuildHeroPuffs(root);
        float fallBearing = BuildHeroWater(root, isl);
        BuildHeroStones(root, isl);
        BuildHeroGarden(root, island, isl);

        // Finer ivy than before, more of it, clear of the new fall.
        float front = FrontBearing(isl);
        CladIvy(isl, root, front, 3.6f, 36, 13, 0.95f, fallBearing);
        AdoptMesh(root, "Ivy", "/Meshes/CG_Ivy_Blossom_Isle_Hero.asset");
        foreach (Puff p in isl.Puffs) p.R *= 1.1f; // the billows now stand out further
        HangHeroVines(isl, root, front, fallBearing);

        SetOldHero(island, false);
        FixBridges(); // the bridges must clear whichever cloud is showing
        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        EditorSceneManager.SaveOpenScenes();
        AssetDatabase.SaveAssets();
        Debug.Log("[Hero Cloud] Built.");
    }

    [MenuItem(HeroMenu + "Restore Old Hero Cloud", priority = 61)]
    public static void RestoreHero()
    {
        if (!HeroReady()) return;
        RestoreHeroObjects();
        FixBridges();
        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        EditorSceneManager.SaveOpenScenes();
    }

    private static bool HeroReady()
    {
        if (!Application.isPlaying && SceneManager.GetActiveScene().path == HeroScene) return true;
        Debug.LogError("[Hero Cloud] Open " + HeroScene + " outside Play mode first.");
        return false;
    }

    private static void RestoreHeroObjects()
    {
        Transform previous = GameObject.Find("Cloud Islands").transform.Find(HeroRoot);
        if (previous != null) Object.DestroyImmediate(previous.gameObject);

        Transform island = GameObject.Find("Cloud Islands").transform.Find("Blossom Isle");
        SetOldHero(island, true);
        var cloud = island.Find("Cloud_Blossom Isle").gameObject;
        var mesh = AssetDatabase.LoadAssetAtPath<UnityEngine.Mesh>(Dir + "/Meshes/CG_Cloud_Blossom Isle.asset");
        cloud.GetComponent<MeshFilter>().sharedMesh = mesh;
        cloud.GetComponent<MeshCollider>().sharedMesh = mesh;
        cloud.GetComponent<MeshRenderer>().sharedMaterials = new[]
        {
            AssetDatabase.LoadAssetAtPath<Material>(Dir + "/Materials/CG_Cloud.mat"),
            AssetDatabase.LoadAssetAtPath<Material>(Dir + "/Materials/CG_CloudFringe.mat"),
        };
        GameObjectUtility.SetStaticEditorFlags(cloud, StaticEditorFlags.BatchingStatic);
        Physics.SyncTransforms();
    }

    private static void SetOldHero(Transform island, bool on)
    {
        foreach (Transform t in island)
        {
            if (t.name.StartsWith("Tree_") || t.name == "Waterfall" || t.name == "Ivy" || t.name == "Vines") t.gameObject.SetActive(on);
            if (t.name != "Shrubs") continue;
            // Only the shrubs that would stand in the water, the path or a trunk.
            foreach (Transform s in t)
            {
                var p = new Vector2(s.position.x - HeroCentre.x, s.position.z - HeroCentre.z);
                s.gameObject.SetActive(on || HeroClear(p, 0.7f));
            }
        }

        // The grass and flowers of all islands are one instanced set: swap in a copy without ours.
        var holder = GameObject.Find("Cloud Islands").transform.Find("Garden Dressing (GPU Instanced)").GetComponent<InstancedSceneryRenderer>();
        var full = AssetDatabase.LoadAssetAtPath<InstancedSceneryData>(OldDressing);
        if (on) holder.data = full;
        else
        {
            var rest = Object.Instantiate(full);
            for (int i = 0; i < rest.cells.Length; i++)
            {
                InstancedSceneryData.Cell c = rest.cells[i];
                Vector3 d = c.bounds.center - HeroCentre;
                d.y = 0f;
                if (d.magnitude > 23f) continue;
                c.lod0Count = c.lod1Count = c.lod2Count = c.lod3Count = 0;
                rest.cells[i] = c;
            }

            holder.data = SaveAsset(rest, HeroDir + "/CG_Dressing_OtherIslands.asset");
        }

        holder.Load();
    }

    private static void LoadHeroStatics()
    {
        System.Func<string, Material> M = n => AssetDatabase.LoadAssetAtPath<Material>(Dir + "/Materials/" + n + ".mat");
        // Preset so the shared ivy helper doesn't rewrite the original scene's material.
        ivyMat = AssetDatabase.LoadAssetAtPath<Material>(ZamanAssets + "/CG_Ivy.mat");
        ivySources = new Dictionary<string, IvySource>();
        vineGreen = M("CG_VineGreen");
        vineWisteria = M("CG_VineWisteria");
        vinePeach = M("CG_VinePeach");
        barkPale = M("CG_BarkPale");
        leafPink = HeroLeaves("Hero_BlossomPink", M("CG_LeavesPink"), new Color(1f, 0.74f, 0.86f), 3.1f);
        leafPeach = HeroLeaves("Hero_BlossomWhite", M("CG_LeavesBlush"), new Color(1f, 0.85f, 0.92f), 3.2f);
        leafGold = M("CG_LeavesGold");
        leafGreen = M("CG_LeavesGreen");
        leafSage = M("CG_LeavesSage");
    }

    private static Material HeroLeaves(string name, Material source, Color tint, float brightness)
    {
        var m = new Material(source) { name = name };
        m.SetColor("_BaseColor", tint);
        m.SetFloat("_Brightness", brightness);
        return SaveAsset(m, HeroDir + "/" + name + ".mat");
    }

    // ------------------------------------------------------------------------------------------
    // Layout helpers
    // ------------------------------------------------------------------------------------------

    private static List<Vector2> Spline(Vector2[] k, float step)
    {
        var o = new List<Vector2>();
        for (int i = 0; i < k.Length - 1; i++)
        {
            Vector2 a = k[Mathf.Max(0, i - 1)], b = k[i], c = k[i + 1], d = k[Mathf.Min(k.Length - 1, i + 2)];
            int n = Mathf.Max(1, Mathf.CeilToInt((c - b).magnitude / step));
            for (int j = 0; j < n; j++)
            {
                float t = j / (float)n;
                o.Add(0.5f * (2f * b + (c - a) * t + (2f * a - 5f * b + 4f * c - d) * t * t + (3f * b - a - 3f * c + d) * t * t * t));
            }
        }

        o.Add(k[k.Length - 1]);
        return o;
    }

    private static float DistanceTo(List<Vector2> line, Vector2 p)
    {
        float best = float.MaxValue;
        foreach (Vector2 q in line) best = Mathf.Min(best, (p - q).sqrMagnitude);
        return Mathf.Sqrt(best);
    }

    /// <summary>Metres outside the pond's edge (negative inside). The edge wobbles a little.</summary>
    private static float PondDistance(Vector2 p)
    {
        Vector2 d = p - PondCentre;
        float th = Mathf.Atan2(d.y, d.x);
        float wobble = 1f + 0.08f * Mathf.Sin(2f * th + 0.6f) + 0.06f * Mathf.Sin(3f * th + 2f);
        float q = new Vector2(d.x / PondSize.x, d.y / PondSize.y).magnitude;
        return (q - wobble) * (PondSize.x + PondSize.y) * 0.5f;
    }

    private static float WaterDistance(Vector2 p) => Mathf.Min(PondDistance(p), DistanceTo(stream, p) - StreamHalf);

    private static bool HeroClear(Vector2 p, float pad)
    {
        if (WaterDistance(p) < pad || (p - Seat).magnitude < 2.7f + pad * 0.5f) return false;
        foreach (List<Vector2> path in paths) if (DistanceTo(path, p) < 0.65f + pad) return false;
        return true;
    }

    private static Vector3 OnTop(Island isl, Vector2 p)
    {
        float x = HeroCentre.x + p.x, z = HeroCentre.z + p.y;
        return new Vector3(x, isl.Surface(x, z), z);
    }

    // ------------------------------------------------------------------------------------------
    // The cloud itself
    // ------------------------------------------------------------------------------------------

    private static float Hash31(int x, int y, int z, int k)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + z * 1440662683 + k * 1274126177);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / (float)0x1000000;
        }
    }

    /// <summary>Overlapping round domes with a crease where they meet: 0 in a crease, 1 on a crown.</summary>
    private static float Billows(Vector3 p, float cell, int salt)
    {
        p /= cell;
        int ix = Mathf.FloorToInt(p.x), iy = Mathf.FloorToInt(p.y), iz = Mathf.FloorToInt(p.z);
        float best = 0f;
        for (int z = -1; z <= 1; z++)
        for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            int cx = ix + x, cy = iy + y, cz = iz + z;
            var c = new Vector3(cx + 0.15f + 0.7f * Hash31(cx, cy, cz, salt), cy + 0.15f + 0.7f * Hash31(cx, cy, cz, salt + 1),
                                cz + 0.15f + 0.7f * Hash31(cx, cy, cz, salt + 2));
            float r = 0.8f + 0.25f * Hash31(cx, cy, cz, salt + 3);
            best = Mathf.Max(best, 1f - (p - c).sqrMagnitude / (r * r));
        }

        return Mathf.Sqrt(best);
    }

    private static float Relief(Vector3 p) => 2.4f * (Billows(p, 4.8f, 3) - 0.6f) + 1f * (Billows(p, 2.2f, 11) - 0.5f);

    /// <summary>
    /// The original mesh, with the pond and stream bed pressed into the top and the sides pushed
    /// out into heaped billows. The top is otherwise untouched, so everything on it still sits.
    /// </summary>
    private static void BuildHeroBody(Transform cloud, Island isl)
    {
        var source = AssetDatabase.LoadAssetAtPath<UnityEngine.Mesh>(Dir + "/Meshes/CG_Cloud_Blossom Isle.asset");
        var v = new List<Vector3>(source.vertices);
        var n = new List<Vector3>(source.normals);
        var c = new List<Color32>(source.colors32);
        var tris = new List<int>(source.triangles);

        // The flat meadow is made of 2 m triangles: refine it where the water will be dug in.
        for (int pass = 0; pass < 3; pass++) tris = RefineNearWater(v, n, c, tris, 0.42f);

        for (int i = 0; i < v.Count; i++)
        {
            Vector3 p = v[i], nr = n[i];
            var flat = new Vector2(p.x, p.z);
            float water = WaterDistance(flat);
            float side = Mathf.Clamp01((1.3f - p.y) / 2.4f) * Mathf.Clamp01((0.8f - nr.y) * 2.5f);
            side *= Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.6f, 3f, water)); // keep the brink clean
            float ao = c[i].r / 255f;
            if (side > 0.001f)
            {
                const float e = 0.12f;
                float h = Relief(p);
                var g = new Vector3(Relief(p + new Vector3(e, 0f, 0f)) - h, Relief(p + new Vector3(0f, e, 0f)) - h,
                                    Relief(p + new Vector3(0f, 0f, e)) - h) / e;
                g -= nr * Vector3.Dot(g, nr);
                v[i] = p + nr * (h * side);
                n[i] = (nr - Vector3.ClampMagnitude(g, 1.4f) * (side * 0.85f)).normalized;
                float open = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-1.2f, 0.95f, h));
                ao *= Mathf.Lerp(1f, Mathf.Lerp(0.3f, 1.08f, open), side);
            }

            // Pond and stream bed.
            if (water < 1.6f && v[i].y > -2.2f && nr.y > 0f)
            {
                float bed = WaterY - 0.4f;
                float bank = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.35f, 1.6f, water));
                float y = v[i].y;
                if (y > bed)
                {
                    v[i] = new Vector3(v[i].x, Mathf.Lerp(bed, y, bank), v[i].z);
                    ao *= Mathf.Lerp(0.8f, 1f, bank);
                }
            }

            c[i] = new Color32((byte)(Mathf.Clamp01(ao) * 255f), c[i].g, c[i].b, 255);
        }

        var mesh = new UnityEngine.Mesh { name = "Hero_Cloud", indexFormat = v.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
        mesh.SetVertices(v);
        mesh.SetNormals(n);
        mesh.SetColors(c);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        Bounds b = mesh.bounds;
        b.Expand(1f);
        mesh.bounds = b;
        MeshUtility.Optimize(mesh);
        mesh = SaveAsset(mesh, HeroDir + "/Hero_Cloud.asset");

        // Whiter crowns, bluer hollows: depth from colour, without going brighter overall.
        var body = new Material(AssetDatabase.LoadAssetAtPath<Material>(Dir + "/Materials/CG_Cloud.mat")) { name = "Hero_Cloud" };
        body.SetColor("_LitColor", new Color(0.88f, 0.94f, 1.03f));
        body.SetColor("_ShadowColor", new Color(0.6f, 0.7f, 0.93f));
        body.SetColor("_CreviceColor", new Color(0.4f, 0.52f, 0.84f));
        body.SetColor("_TerminatorColor", new Color(1f, 0.8f, 0.86f));
        body.SetFloat("_TerminatorWarmth", 0.05f);
        body.SetFloat("_Wrap", 0.02f);
        body.SetFloat("_Softness", 1f);
        body.SetFloat("_AOStrength", 0.9f);
        body.SetFloat("_AOContrast", 1.7f);
        body.SetFloat("_ShapeBlend", 0.35f);
        body.SetFloat("_NoiseStrength", 0.3f);
        body = SaveAsset(body, HeroDir + "/Hero_CloudBody.mat");
        var fringe = new Material(AssetDatabase.LoadAssetAtPath<Material>(Dir + "/Materials/CG_CloudFringe.mat")) { name = "Hero_CloudFringe" };
        foreach (string p in new[] { "_LitColor", "_ShadowColor", "_CreviceColor", "_TerminatorColor" }) fringe.SetColor(p, body.GetColor(p));
        fringe.SetFloat("_FringeWidth", 0.75f);
        int queue = fringe.renderQueue;
        fringe = SaveAsset(fringe, HeroDir + "/Hero_CloudFringe.mat");
        fringe.renderQueue = queue;
        foreach (string pass in new[] { "ShadowCaster", "DepthOnly", "DepthNormals" }) fringe.SetShaderPassEnabled(pass, false);
        EditorUtility.SetDirty(fringe);

        cloud.GetComponent<MeshFilter>().sharedMesh = mesh;
        var collider = cloud.GetComponent<MeshCollider>();
        collider.sharedMesh = null;
        collider.sharedMesh = mesh;
        cloud.GetComponent<MeshRenderer>().sharedMaterials = new[] { body, fringe };
        // Static batching would drop the object's pivot, which the shader rounds the light about.
        GameObjectUtility.SetStaticEditorFlags(cloud.gameObject, 0);
        Physics.SyncTransforms();
        isl.Collider = collider;
        Debug.Log("[Hero Cloud] Cloud: " + tris.Count / 3 + " triangles (was " + source.triangles.Length / 3 + ").");
    }

    /// <summary>Splits long edges near the water. The test looks only at the edge, so neighbours agree.</summary>
    private static List<int> RefineNearWater(List<Vector3> v, List<Vector3> n, List<Color32> c, List<int> tris, float maxEdge)
    {
        var mids = new Dictionary<long, int>();
        System.Func<int, int, int> Mid = (a, b) =>
        {
            long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            if (mids.TryGetValue(key, out int m)) return m;
            Vector3 p = (v[a] + v[b]) * 0.5f;
            float length = (v[a] - v[b]).magnitude;
            m = -1;
            if (length > maxEdge && p.y > -2.5f && WaterDistance(new Vector2(p.x, p.z)) < 1.7f + length * 0.5f)
            {
                m = v.Count;
                v.Add(p);
                n.Add((n[a] + n[b]).normalized);
                c.Add(Color32.Lerp(c[a], c[b], 0.5f));
            }

            mids[key] = m;
            return m;
        };

        var o = new List<int>(tris.Count);
        for (int t = 0; t < tris.Count; t += 3)
        {
            int a = tris[t], b = tris[t + 1], d = tris[t + 2];
            int ab = Mid(a, b), bd = Mid(b, d), da = Mid(d, a);
            int count = (ab >= 0 ? 1 : 0) + (bd >= 0 ? 1 : 0) + (da >= 0 ? 1 : 0);
            if (count == 0) { o.AddRange(new[] { a, b, d }); continue; }
            if (count == 3) { o.AddRange(new[] { a, ab, da, ab, b, bd, da, bd, d, ab, bd, da }); continue; }
            // Turn the triangle so the split edges come first.
            while (!(ab >= 0 && (count == 1 || bd >= 0)))
            {
                (a, b, d) = (b, d, a);
                (ab, bd, da) = (bd, da, ab);
            }

            if (count == 1) o.AddRange(new[] { a, ab, d, ab, b, d });
            else o.AddRange(new[] { a, ab, d, ab, bd, d, ab, b, bd });
        }

        return o;
    }

    // ------------------------------------------------------------------------------------------
    // Soft puffs round the sides (ray-marched clouds baked for Jikr Area 1)
    // ------------------------------------------------------------------------------------------

    private static void BuildHeroPuffs(Transform root)
    {
        JikrArea1CloudBuilder.MeasureHulls();
        Vector2[][] hulls = JikrArea1CloudBuilder.hulls;
        var source = AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Jikr Area 1 Zaman Update/Clouds/JA1_CloudCards.mat");
        var mat = new Material(source) { name = "Hero_Puffs" };
        mat.SetColor("_LitColor", new Color(0.95f, 0.965f, 0.99f));
        mat.SetColor("_ShadeColor", new Color(0.66f, 0.74f, 0.94f));
        mat.SetVector("_NearFade", new Vector4(9f, 20f, 0f, 0f));
        mat.SetVector("_Sway", new Vector4(1f, 0.3f, 0.12f, 0f));
        mat = SaveAsset(mat, HeroDir + "/Hero_Puffs.mat");

        var rng = new System.Random(515);
        System.Func<float, float, float> R = (a, b) => a + (b - a) * (float)rng.NextDouble();
        var shape = new Island("", HeroCentre, 17f, 16f, 101, 2);
        Vector2 exit = StreamKeys[StreamKeys.Length - 1];
        float fall = Mathf.Atan2(exit.y, exit.x);

        // (bearing, distance in rim radii, height, width, opacity)
        const int Sectors = 8;
        var cards = new List<KeyValuePair<float, float[]>>[Sectors];
        for (int s = 0; s < Sectors; s++) cards[s] = new List<KeyValuePair<float, float[]>>();
        System.Action<int, float, float, float, float, float, float, float> Tier = (count, d0, d1, y0, y1, w0, w1, op) =>
        {
            for (int i = 0; i < count; i++)
            {
                float th = (i + R(-0.25f, 0.25f)) / count * Mathf.PI * 2f;
                float w = R(w0, w1);
                if (Mathf.Abs(Mathf.DeltaAngle(th * Mathf.Rad2Deg, fall * Mathf.Rad2Deg)) < 9f + w * 0.9f) continue;
                int s = (int)(Mathf.Repeat(th / (Mathf.PI * 2f), 1f) * Sectors) % Sectors;
                float d = R(d0, d1);
                cards[s].Add(new KeyValuePair<float, float[]>(d, new[] { th, R(y0, y1), w, op, rng.Next(8), rng.Next(2), R(0f, 1f) }));
            }
        };
        Tier(11, 0.82f, 0.95f, -14f, -11.5f, 17f, 22f, 1f);
        Tier(17, 1.1f, 1.2f, -8f, -5.8f, 11f, 15f, 1f);
        Tier(15, 1.16f, 1.28f, -4.2f, -2.4f, 6f, 9f, 0.95f);

        // The gap left for the fall is wide: line it with smaller puffs that clear the water.
        for (int side = -1; side <= 1; side += 2)
        for (int i = 0; i < 6; i++)
        {
            float w = R(7f, 9.5f), th = fall + side * (R(4f, 7f) + w * 1.25f + (i % 2) * 11f) * Mathf.Deg2Rad;
            int s = (int)(Mathf.Repeat(th / (Mathf.PI * 2f), 1f) * Sectors) % Sectors;
            float d = R(1.18f, 1.28f);
            cards[s].Add(new KeyValuePair<float, float[]>(d, new[] { th, -3.6f - i * 1.7f, w, 1f, rng.Next(8), rng.Next(2), R(0f, 1f) }));
        }

        var parent = new GameObject("Soft Puffs").transform;
        parent.SetParent(root, false);
        for (int s = 0; s < Sectors; s++)
        {
            if (cards[s].Count == 0) continue;
            cards[s].Sort((a, b) => a.Key.CompareTo(b.Key)); // outermost last, so it lies in front
            float mid = (s + 0.5f) / Sectors * Mathf.PI * 2f;
            Vector3 origin = HeroCentre + new Vector3(Mathf.Cos(mid), 0f, Mathf.Sin(mid)) * 17f + Vector3.down * 8f;
            var v = new List<Vector3>();
            var uv = new List<Vector2>();
            var corner = new List<Vector4>();
            var none = new List<Vector4>();
            var fades = new List<Vector4>();
            var colors = new List<Color>();
            var tris = new List<int>();
            var bounds = new Bounds();
            foreach (var card in cards[s])
            {
                float[] k = card.Value;
                Vector3 centre = HeroCentre + new Vector3(Mathf.Cos(k[0]), 0f, Mathf.Sin(k[0])) * (shape.Rim(k[0]) * card.Key);
                centre.y = k[1];
                int tile = (int)k[4], first = v.Count;
                bool mirror = k[5] > 0f;
                foreach (Vector2 h in hulls[tile])
                {
                    v.Add(centre - origin);
                    uv.Add(new Vector2((tile % 4 + h.x * 0.5f + 0.5f) / 4f, (tile / 4 + h.y * 0.5f + 0.5f) / 2f));
                    corner.Add(new Vector4(h.x * k[2] * 0.5f * (mirror ? -1f : 1f), h.y * k[2] * 0.5f, k[6], 0.5f));
                    none.Add(Vector4.zero);
                    fades.Add(new Vector4(1f, SeaTop - 1f - origin.y, 4f, 0f));
                    colors.Add(new Color(1f, mirror ? 1f : 0f, 0f, k[3]));
                }

                for (int i = 1; i < hulls[tile].Length - 1; i++) tris.AddRange(new[] { first, first + i, first + i + 1 });
                var cb = new Bounds(centre - origin, Vector3.one * (k[2] + 2f));
                if (first == 0) bounds = cb; else bounds.Encapsulate(cb);
            }

            var mesh = new UnityEngine.Mesh { name = "Hero_Puffs_" + s };
            mesh.SetVertices(v);
            mesh.SetUVs(0, uv);
            mesh.SetUVs(1, corner);
            mesh.SetUVs(2, none);
            mesh.SetUVs(3, fades);
            mesh.colors32 = colors.ConvertAll(x => (Color32)x).ToArray();
            mesh.SetTriangles(tris, 0);
            mesh.bounds = bounds;
            HeroRenderer(parent, "Puffs " + s, SaveAsset(mesh, HeroDir + "/Hero_Puffs_" + s + ".asset"), mat, origin);
        }
    }

    private static MeshRenderer HeroRenderer(Transform parent, string name, UnityEngine.Mesh mesh, Material mat, Vector3 position)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.position = position;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off;
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        return r;
    }

    // ------------------------------------------------------------------------------------------
    // Pond, stream and the fall off the lip
    // ------------------------------------------------------------------------------------------

    private static Material HeroWater(string name, System.Action<Material> tune)
    {
        var m = new Material(Shader.Find("Jannah/Environment/Falling Water")) { name = name };
        m.SetTexture("_WaterTex", AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Art/Jikr Area 1 Zaman Update/Better Water/JA1_Water.png"));
        tune(m);
        return SaveAsset(m, HeroDir + "/" + name + ".mat");
    }

    /// <summary>Builds the water; returns the bearing the fall leaves the island on.</summary>
    private static float BuildHeroWater(Transform root, Island isl)
    {
        Material pond = HeroWater("Hero_Pond", m =>
        {
            m.SetColor("_WaterColor", new Color(0.5f, 0.86f, 0.95f));
            m.SetColor("_DeepColor", new Color(0.24f, 0.64f, 0.84f));
            m.SetFloat("_FlowScale", 5f);
            m.SetVector("_Tiling", new Vector4(0.2f, 0.035f, 0f, 0f));
            m.SetFloat("_FoamAmount", 0.2f);
            m.SetFloat("_FoamAtBrink", 0f);
            m.SetFloat("_FoamAtEdges", 0f);
            m.SetFloat("_FoamWithDrop", 0f);
            m.SetFloat("_BreakUp", 0f);
            m.SetFloat("_SideRagged", 0f);
        });
        Material river = HeroWater("Hero_Stream", m =>
        {
            m.SetFloat("_FlowScale", 0.42f);
            m.SetVector("_Tiling", new Vector4(0.24f, 0.5f, 0f, 0f));
            m.SetColor("_WaterColor", new Color(0.52f, 0.86f, 0.97f));
            m.SetColor("_DeepColor", new Color(0.24f, 0.62f, 0.86f));
            m.SetFloat("_FoamAmount", 0.24f);
            m.SetFloat("_FoamAtBrink", 0f);
            m.SetFloat("_FoamAtEdges", 0.3f);
            m.SetFloat("_SideRagged", 0f);
            m.SetFloat("_BreakUp", 0f);
        });
        Material fallMat = HeroWater("Hero_Fall", m => { });

        // ---- Pond: a disc a little wider than the basin; the banks hide its edge.
        var v = new List<Vector3>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector3>();
        var tris = new List<int>();
        const int Around = 36;
        const float Span = 14f;
        System.Action<Vector2> PondVertex = p =>
        {
            v.Add(new Vector3(p.x, WaterY, p.y));
            uv0.Add(new Vector2((p.x - PondCentre.x) / Span + 0.5f, p.y));
            uv1.Add(new Vector3(0.3f, 1f, Span));
        };
        PondVertex(PondCentre);
        for (int i = 0; i < Around; i++)
        {
            float th = i / (float)Around * Mathf.PI * 2f;
            var dir = new Vector2(Mathf.Cos(th), Mathf.Sin(th));
            float r = 0.5f;
            while (r < 6f && PondDistance(PondCentre + dir * r) < 0.75f) r += 0.05f;
            PondVertex(PondCentre + dir * r);
            tris.AddRange(new[] { 0, 1 + (i + 1) % Around, 1 + i });
        }

        HeroRenderer(root, "Pond", WaterMesh("Hero_Pond", v, uv0, uv1, tris), pond, HeroCentre).sortingOrder = -2;

        // ---- Where the stream leaves the cloud: the first point whose ground drops away.
        int last = stream.Count - 1;
        for (int i = stream.Count / 2; i < stream.Count; i++)
            if (OnTop(isl, stream[i]).y < WaterY - 0.75f) { last = i; break; }

        var centres = new List<Vector3>();
        var sides = new List<Vector3>();
        float width = StreamHalf * 2f + 0.9f; // reaches into the banks
        v = new List<Vector3>(); uv0 = new List<Vector2>(); uv1 = new List<Vector3>(); tris = new List<int>();
        float run = 0f;
        for (int i = 0; i <= last; i++)
        {
            Vector2 t = (stream[Mathf.Min(i + 1, stream.Count - 1)] - stream[Mathf.Max(0, i - 1)]).normalized;
            if (i > 0) run += (stream[i] - stream[i - 1]).magnitude;
            var c = new Vector3(stream[i].x, WaterY + 0.015f - 0.06f * i / last, stream[i].y);
            var side = new Vector3(-t.y, 0f, t.x);
            centres.Add(c);
            sides.Add(side);
            for (int j = 0; j < 3; j++)
            {
                v.Add(c + side * ((j - 1) * 0.5f * width));
                uv0.Add(new Vector2(j * 0.5f, run));
                uv1.Add(new Vector3(0.05f, Mathf.Clamp01(run / 1.6f), width));
                if (i == 0 || j == 0) continue;
                int d = v.Count - 1;
                tris.AddRange(new[] { d - 4, d - 1, d - 3, d - 3, d - 1, d });
            }
        }

        HeroRenderer(root, "Stream", WaterMesh("Hero_Stream", v, uv0, uv1, tris), river, HeroCentre).sortingOrder = -1;

        // ---- The fall: starts back on the stream and fades in over it, then a true throw.
        const int Columns = 8, Rows = 24, Lead = 6;
        const float Gravity = 9.8f, Out = 3f, Launch = 3.6f;
        Vector3 brink = centres[last];
        Vector2 along = (stream[last] - stream[last - 2]).normalized;
        var outward = new Vector3(along.x, 0f, along.y);
        Vector3 across = sides[last];
        float endY = SeaTop - 1f;
        float total = Mathf.Sqrt(2f * (brink.y - endY) / Gravity);
        v = new List<Vector3>(); uv0 = new List<Vector2>(); uv1 = new List<Vector3>(); tris = new List<int>();
        for (int i = -Lead; i <= Rows; i++)
        {
            Vector3 c, s = across;
            float flow, progress, fade, w;
            if (i < 0)
            {
                c = centres[last + i] + Vector3.up * 0.03f;
                s = sides[last + i];
                flow = i * 0.35f / Launch;
                progress = i * 0.02f;
                fade = Mathf.SmoothStep(0f, 1f, (i + Lead) / (float)(Lead - 1));
                w = width;
            }
            else
            {
                float t = total * Mathf.Pow(i / (float)Rows, 0.9f);
                float drop = 0.5f * Gravity * t * t;
                c = brink + Vector3.up * 0.03f + outward * (Out * (1f - Mathf.Exp(-t * Launch / Out))) + Vector3.down * drop;
                flow = t;
                progress = drop / (brink.y - endY);
                fade = 1f;
                w = width * (1f + 0.55f * t / total);
            }

            float bow = w * 0.2f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, 0.12f, progress));
            for (int j = 0; j <= Columns; j++)
            {
                float u = j / (float)Columns, e = 2f * u - 1f;
                v.Add(c + s * (e * 0.5f * w) + outward * (bow * (1f - e * e)));
                uv0.Add(new Vector2(u, flow));
                uv1.Add(new Vector3(progress, fade, w));
                if (i == -Lead || j == 0) continue;
                int d = v.Count - 1, up = d - Columns - 1;
                tris.AddRange(new[] { up - 1, d - 1, up, up, d - 1, d });
            }
        }

        HeroRenderer(root, "Waterfall", WaterMesh("Hero_Fall", v, uv0, uv1, tris), fallMat, HeroCentre);
        return Mathf.Atan2(brink.z, brink.x);
    }

    private static UnityEngine.Mesh WaterMesh(string name, List<Vector3> v, List<Vector2> uv0, List<Vector3> uv1, List<int> tris)
    {
        var mesh = new UnityEngine.Mesh { name = name };
        mesh.SetVertices(v);
        mesh.SetUVs(0, uv0);
        mesh.SetUVs(1, uv1);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return SaveAsset(mesh, HeroDir + "/" + name + ".asset");
    }

    // ------------------------------------------------------------------------------------------
    // Stones and lilies: merged, one renderer per material
    // ------------------------------------------------------------------------------------------

    /// <summary>Height of a prefab's highest point above its pivot.</summary>
    private static float TopOf(string prefab) =>
        AssetDatabase.LoadAssetAtPath<GameObject>(TSI + prefab + ".prefab").GetComponentInChildren<MeshRenderer>().bounds.max.y;

    private static void BuildHeroStones(Transform root, Island isl)
    {
        var parts = new Dictionary<Material, List<CombineInstance>>();
        System.Action<string, Vector3, float, float, bool> Add = (prefab, at, yaw, scale, near) =>
        {
            var go = AssetDatabase.LoadAssetAtPath<GameObject>(TSI + prefab + ".prefab");
            if (go == null) { Debug.LogWarning("[Hero Cloud] Missing " + prefab); return; }
            LODGroup lods = go.GetComponentInChildren<LODGroup>();
            var r = lods != null ? lods.GetLODs()[near ? 0 : 1].renderers[0] as MeshRenderer : go.GetComponentInChildren<MeshRenderer>();
            if (!parts.TryGetValue(r.sharedMaterial, out var list)) parts[r.sharedMaterial] = list = new List<CombineInstance>();
            Matrix4x4 local = go.transform.worldToLocalMatrix * r.transform.localToWorldMatrix;
            list.Add(new CombineInstance
            {
                mesh = r.GetComponent<MeshFilter>().sharedMesh,
                transform = Matrix4x4.TRS(at - HeroCentre, Quaternion.Euler(0f, yaw, 0f), Vector3.one * scale) * local,
            });
        };
        var rng = new System.Random(88);
        System.Func<float, float, float> R = (a, b) => a + (b - a) * (float)rng.NextDouble();

        // Round the pond: clusters with gaps, open where the stream leaves.
        for (int i = 0; i < 40; i++)
        {
            float th = (i + R(-0.3f, 0.3f)) / 40f * Mathf.PI * 2f;
            var dir = new Vector2(Mathf.Cos(th), Mathf.Sin(th));
            float r = 0.5f;
            while (r < 6f && PondDistance(PondCentre + dir * r) < 0.3f) r += 0.05f;
            Vector2 p = PondCentre + dir * (r + R(-0.1f, 0.35f));
            if (DistanceTo(stream, p) < StreamHalf + 0.35f) continue;
            bool big = Mathf.Sin(th * 3f + 1f) > 0.35f && i % 2 == 0;
            string kind = big ? "Rocks/TSI_Rock_Small_0" + (2 + rng.Next(2)) + "B" : "Rocks/TSI_Rock_Small_0" + (4 + rng.Next(3)) + "B";
            Add(kind, OnTop(isl, p) + Vector3.down * (big ? 0.3f : 0.08f), R(0f, 360f), big ? R(0.6f, 0.85f) : R(0.65f, 1.05f), false);
        }

        // Down both banks of the stream.
        for (int i = 6; i < stream.Count - 9; i += 3)
            for (int side = -1; side <= 1; side += 2)
            {
                if (R(0f, 1f) < 0.3f) continue;
                Vector2 t = (stream[i + 1] - stream[i - 1]).normalized;
                Vector2 p = stream[i] + new Vector2(-t.y, t.x) * (side * (StreamHalf + R(0.15f, 0.5f)));
                Vector3 at = OnTop(isl, p);
                if (at.y < -0.6f || PondDistance(p) < 0.4f) continue;
                Add("Rocks/TSI_Rock_Small_0" + (4 + rng.Next(4)) + "A", at + Vector3.down * 0.08f, R(0f, 360f), R(0.6f, 1.05f), false);
            }

        // Stepping stones from the two bridges to the benches.
        foreach (List<Vector2> path in paths)
        {
            float walked = 9f, next = 0f;
            for (int i = 1; i < path.Count; i++)
            {
                walked += (path[i] - path[i - 1]).magnitude;
                if (walked < next || OnHeroBridge(path[i])) continue; // the ramps cover their own ground
                walked = 0f;
                int kind = 1 + rng.Next(3);
                next = kind == 1 ? 1.35f : kind == 2 ? 1.15f : 0.95f;
                Vector2 t = (path[i] - path[i - 1]).normalized;
                Vector3 at = OnTop(isl, path[i] + new Vector2(-t.y, t.x) * R(-0.18f, 0.18f));
                // Half a metre thick: sink them until only the face shows.
                Add("Building Props/Stone Kit/TSI_Stepping_Stone_Top_0" + kind + "B", at + Vector3.up * (0.1f - TopOf("Building Props/Stone Kit/TSI_Stepping_Stone_Top_0" + kind + "B")), R(0f, 360f), 1f, false);
            }
        }

        // Lilies in three drifts, off the current.
        Vector2[] drifts = { new Vector2(-2.6f, -2.6f), new Vector2(0.9f, -1.9f), new Vector2(-2.2f, -4.3f) };
        foreach (Vector2 d in drifts)
            for (int k = 0; k < 4; k++)
            {
                Vector2 p = d + new Vector2(R(-0.8f, 0.8f), R(-0.6f, 0.6f));
                if (PondDistance(p) > -0.4f) continue;
                string kind = k == 0 ? "TSI_Water_Lily_Flower_01A" : k == 1 ? "TSI_Water_Lily_02A" : k == 2 ? "TSI_Water_Lily_05A" : "TSI_Water_Lily_04A";
                Add("Vegetation/Water Vegetation/" + kind, new Vector3(HeroCentre.x + p.x, WaterY + 0.03f + k * 0.006f, HeroCentre.z + p.y), R(0f, 360f), k == 0 ? 1.1f : 0.65f, false);
            }

        long total = 0;
        foreach (var part in parts)
        {
            var mesh = new UnityEngine.Mesh { name = "Hero_" + part.Key.name, indexFormat = IndexFormat.UInt32 };
            mesh.CombineMeshes(part.Value.ToArray(), true, true);
            total += mesh.GetIndexCount(0) / 3;
            mesh = SaveAsset(mesh, HeroDir + "/Hero_" + part.Key.name + ".asset");
            MeshRenderer r = HeroRenderer(root, part.Key.name.Contains("Vegetation") ? "Lilies" : part.Key.name.Contains("Ruins") ? "Stone Path" : "Pond Rocks", mesh, part.Key, HeroCentre);
            r.receiveShadows = true;
        }

        Debug.Log("[Hero Cloud] Stones and lilies: " + total + " triangles in " + parts.Count + " meshes.");
    }

    // ------------------------------------------------------------------------------------------
    // Trees, meadow and flowers
    // ------------------------------------------------------------------------------------------

    private static void BuildHeroGarden(Transform root, Transform island, Island isl)
    {
        Transform treesRoot = new GameObject("Trees").transform;
        treesRoot.SetParent(root, false);
        var trees = new List<Vector2>
        {
            PlaceTree(isl, treesRoot, "Tree_01_a", new Vector2(-5.5f, 6f), 1.55f, 200f, leafPink, true),
            PlaceTree(isl, treesRoot, "Tree_04_a", new Vector2(9f, 9.5f), 1.45f, 40f, leafPeach, true),
            PlaceTree(isl, treesRoot, "Tree_02_b", new Vector2(-11.5f, -1f), 1.25f, 150f, leafGreen, true),
            PlaceTree(isl, treesRoot, "Tree_03_d", new Vector2(-6.5f, 12f), 1.15f, 300f, leafGold, true),
            PlaceTree(isl, treesRoot, "Tree_04_c", new Vector2(-4.6f, -10f), 1.05f, 80f, leafPink, true),
        };

        // Fresher greens than the pack's olive, in copies.
        var fresh = new Dictionary<string, Material>();
        System.Action<string, Color, Color> Green = (name, top, bottom) =>
        {
            var src = AssetDatabase.LoadAssetAtPath<GameObject>(IFN + name + ".prefab").GetComponentInChildren<MeshRenderer>().sharedMaterial;
            var m = new Material(src) { name = "Hero_" + src.name };
            m.SetColor("_Top_Color", top);
            m.SetColor("_Bottom_Color", bottom);
            m.enableInstancing = true;
            fresh[src.name] = SaveAsset(m, HeroDir + "/Hero_" + src.name + ".mat");
        };
        Green("Grass_01", new Color(0.5f, 0.74f, 0.26f, 0f), new Color(0.26f, 0.5f, 0.2f, 0f));
        Green("Grass_02", new Color(0.43f, 0.7f, 0.29f, 0f), new Color(0.22f, 0.47f, 0.22f, 0f));
        Green("Grass_03", new Color(0.58f, 0.77f, 0.3f, 0f), new Color(0.3f, 0.53f, 0.2f, 0f));

        Transform dress = new GameObject("Hero Dressing").transform;
        var rng = new System.Random(4242);
        System.Func<float, float, float> R = (a, b) => a + (b - a) * (float)rng.NextDouble();
        System.Func<Vector2, float> Rim = p => p.magnitude / isl.Rim(Mathf.Atan2(p.y, p.x));

        // Meadow: nearly closed in the middle, breaking into drifts so cloud shows toward the rim.
        const float Step = 0.62f;
        int tufts = 0;
        for (float gx = -20f; gx <= 20f; gx += Step)
        for (float gz = -20f; gz <= 20f; gz += Step)
        {
            var p = new Vector2(gx + R(-0.3f, 0.3f), gz + R(-0.3f, 0.3f));
            float e = Rim(p);
            if (e > 0.95f || !HeroClear(p, 0.22f) || OnHeroBridge(p)) continue;
            float cover = Mathf.PerlinNoise(p.x * 0.16f + 31f, p.y * 0.16f + 7f) + 0.35f - Mathf.Clamp01((e - 0.6f) / 0.35f) * 0.5f;
            if (cover < 0.42f) continue;
            if (!TopPoint(isl, p, e > 0.82f ? 0.55f : 0.7f, out Vector3 w)) continue;
            float edge = Mathf.Lerp(0.75f, 1.1f, Mathf.Clamp01((cover - 0.42f) * 4f)); // shorter where it thins out
            Place(IFN + "Grass_0" + (1 + rng.Next(3)) + ".prefab", dress, w + Vector3.down * 0.07f, R(0f, 360f), edge * R(0.85f, 1.2f));
            tufts++;
        }

        // Flowers: drifts of one colour family, plus a loose border along the water and the path.
        string[][] palettes = { PinkFlowers, Lavender, WhiteFlowers, Lavender, PinkFlowers, GoldFlowers };
        System.Action<Vector2, string[]> Bloom = (p, palette) =>
        {
            if (Rim(p) > 0.93f || !HeroClear(p, 0.28f) || OnHeroBridge(p) || !TopPoint(isl, p, 0.62f, out Vector3 w)) return;
            string name = palette[rng.Next(palette.Length)];
            Place(IFN + name + ".prefab", dress, w + Vector3.down * 0.04f, R(0f, 360f), R(1.6f, 2.4f));
        };
        for (int f = 0; f < 26; f++)
        {
            float th = R(0f, Mathf.PI * 2f);
            Vector2 c = new Vector2(Mathf.Cos(th), Mathf.Sin(th)) * (isl.Rim(th) * Mathf.Sqrt(R(0.12f, 0.8f)));
            string[] palette = palettes[f % palettes.Length];
            for (int k = 0; k < 10; k++)
            {
                float a = R(0f, Mathf.PI * 2f);
                Bloom(c + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (Mathf.Sqrt(R(0f, 1f)) * 2f), palette);
            }
        }

        for (int i = 0; i < 70; i++)
        {
            float th = R(0f, Mathf.PI * 2f);
            var dir = new Vector2(Mathf.Cos(th), Mathf.Sin(th));
            float r = 0.5f, gap = R(0.75f, 1.5f);
            while (r < 7f && PondDistance(PondCentre + dir * r) < gap) r += 0.05f;
            Bloom(PondCentre + dir * r, palettes[(int)(th * 1.9f) % 5]);
        }

        foreach (List<Vector2> path in paths)
            for (int i = 3; i < path.Count; i += 3)
            {
                Vector2 t = (path[i] - path[i - 1]).normalized;
                Bloom(path[i] + new Vector2(-t.y, t.x) * ((rng.Next(2) * 2 - 1) * R(1f, 1.4f)), palettes[i / 9 % 3]);
            }

        foreach (MeshRenderer r in dress.GetComponentsInChildren<MeshRenderer>())
        {
            r.shadowCastingMode = ShadowCastingMode.Off;
            Material[] mats = r.sharedMaterials;
            for (int i = 0; i < mats.Length; i++) if (mats[i] != null && fresh.TryGetValue(mats[i].name, out Material f)) mats[i] = f;
            r.sharedMaterials = mats;
        }

        var collector = new InstancedSceneryBaker.Collector();
        collector.AddHierarchy(dress, null, r => false);
        InstancedSceneryData data = collector.BuildData(HeroDir + "/Hero_Dressing.asset");
        Object.DestroyImmediate(dress.gameObject);
        var holder = new GameObject("Meadow (GPU Instanced)");
        holder.transform.SetParent(root, false);
        var renderer = holder.AddComponent<InstancedSceneryRenderer>();
        renderer.data = data;
        renderer.minCullDistance = 150f;
        renderer.cullPerMetre = 60f;
        renderer.minShadowCasterSize = 1000f;
        renderer.Load();
        Debug.Log("[Hero Cloud] Meadow: " + tufts + " tufts, " + collector.SourceRenderers + " plants in all, " + data.batches.Length + " batches.");
    }

    // ------------------------------------------------------------------------------------------
    // Vines
    // ------------------------------------------------------------------------------------------

    private static void HangHeroVines(Island isl, Transform root, float front, float fall)
    {
        HangVines(isl, root, new System.Random(9), front, 30, 1.3f);
        AdoptMesh(root, "Vines", "/Meshes/CG_Vines_Blossom_Isle_Hero.asset");

        // Drop the strands that would hang in the waterfall (8 vertices a strand).
        var filter = root.Find("Vines").GetComponent<MeshFilter>();
        UnityEngine.Mesh mesh = filter.sharedMesh;
        Vector3[] v = mesh.vertices;
        for (int s = 0; s < mesh.subMeshCount; s++)
        {
            var keep = new List<int>();
            int[] t = mesh.GetTriangles(s);
            for (int i = 0; i < t.Length; i += 6)
            {
                Vector3 p = v[t[i]] - HeroCentre;
                float away = Mathf.Abs(Mathf.DeltaAngle(Mathf.Atan2(p.z, p.x) * Mathf.Rad2Deg, fall * Mathf.Rad2Deg));
                if (away < 13f) continue;
                for (int k = 0; k < 6; k++) keep.Add(t[i + k]);
            }

            mesh.SetTriangles(keep, s);
        }

        EditorUtility.SetDirty(mesh);
    }

    /// <summary>Moves a mesh the shared helpers saved with the original's art into HeroDir.</summary>
    private static void AdoptMesh(Transform root, string child, string from)
    {
        Transform t = root.Find(child);
        if (t == null) return;
        var filter = t.GetComponent<MeshFilter>();
        filter.sharedMesh = SaveAsset(Object.Instantiate(filter.sharedMesh), HeroDir + "/Hero_" + child + ".asset");
        AssetDatabase.DeleteAsset(Dir + from);
    }
}
