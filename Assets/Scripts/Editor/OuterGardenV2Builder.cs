using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

/// <summary>
/// Outer Garden V2: the rainforest rebuilt after the user's reference painting (2026-12-15): a misty, rainy
/// jungle gorge where a river steps down in tiers over mossy rock ledges in waterfalls, framed by giant ancient
/// trees hung with vines, with glowing crystals, golden rune stones, colourful tropical plants and fireflies.
///
/// Works on its own copy of the scene (Assets/Scenes/Zaman/Outer Garden Zaman Update V2.unity) and writes only
/// to Assets/Art/Outer Garden V2, so V1 (OuterGardenRainforestBuilder) and the original Outer Garden are untouched.
///
/// Menus (Tools > Environment > Outer Garden V2):
///  * Create V2 Scene    - copies the V1 Zaman scene to the V2 path (once) and opens it.
///  * Build In Open Scene - re-runnable, seeded; refuses to run in any other scene.
///  * Measure View Cost
///
/// Layout (world metres, +Z north): the player spawns on a lookout south of the gorge and looks north up it.
///   Lower pool (water 0)  <- Fall B (8 m drop)  <- middle river (water 8)  <- Fall A (8 m)  <- upper river (16)
///   A side stream on the west bluff (water 13) drops 13 m into the lower pool as Fall C (the tall left fall).
/// The land steps up in tiers with the river (rock ledges across the valley), with rolling wooded rim hills.
/// Mobile: same pipeline as V1 (Rainforest Mobile materials, GPU-instanced scenery, fog-based culling).
/// </summary>
public static class OuterGardenV2Builder
{
    public const string ScenePath = "Assets/Scenes/Zaman/Outer Garden Zaman Update V2.unity";
    /// <summary>
    /// "Work in progress" copy for client reviews: the same gorge at an earlier stage (terrain, water, falls and
    /// rocks done; trees only partly placed; no hero details, effects or grading yet). Own scene and art folder.
    /// </summary>
    public const string WipScenePath = "Assets/Scenes/Zaman/Outer Garden Zaman Update V2 WIP.unity";
    private const string V1ScenePath = "Assets/Scenes/Zaman/Outer Garden Zaman Update.unity";
    private const string ArtRoot = "Assets/Art/Outer Garden V2";
    public static string Art => wip ? ArtRoot + " WIP" : ArtRoot;
    /// <summary>True while building the work-in-progress version.</summary>
    private static bool wip;

    /// <summary>
    /// WIP only: how far the dressing has "got" at a spot (1 = done near the lookout, fading out up the valley).
    /// </summary>
    private static float WipProgress(Vector2 p) => !wip ? 1f : 1f - Smooth(-22f, 8f, p.y);

    /// <summary>WIP: the middle tier is blocked out with grey placeholder trees; the upper tier is still empty.</summary>
    private static bool WipBlockoutZone(Vector2 p) => wip && p.y < ZStep2(p.x) - 6f;

    private static string WipPlaceholderPath(int i) => Art + "/Prefabs/WIP Placeholder Tree " + (char)('A' + i) + ".prefab";

    /// <summary>Grey blockout trees (cylinder trunk + sphere canopy) on a flat grey material.</summary>
    private static void MakeWipPlaceholders()
    {
        string matPath = Art + "/Materials/WIP Blockout Grey.mat";
        var grey = AssetDatabase.LoadAssetAtPath<Material>(matPath);
        if (grey == null) { grey = new Material(Shader.Find(MobileShaderName)); AssetDatabase.CreateAsset(grey, matPath); }
        grey.shaderKeywords = new string[0];
        grey.SetTexture("_BaseMap", null);
        grey.SetColor("_BaseColor", new Color(0.62f, 0.62f, 0.6f, 1f));
        grey.SetFloat("_Saturation", 1f);
        grey.SetFloat("_Ambient", 1f);
        grey.SetFloat("_GradientMin", 1f);
        grey.SetFloat("_SphereNormals", 0f);
        grey.enableInstancing = true;
        EditorUtility.SetDirty(grey);
        var sizes = new[] { (trunkH: 9f, trunkR: 0.9f, crown: 9f), (trunkH: 5f, trunkR: 0.55f, crown: 5.5f) };
        for (int i = 0; i < sizes.Length; i++)
        {
            var s = sizes[i];
            var root = new GameObject("WIP Placeholder Tree " + (char)('A' + i));
            var trunk = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            trunk.name = "Trunk";
            trunk.transform.SetParent(root.transform, false);
            trunk.transform.localPosition = new Vector3(0f, s.trunkH * 0.5f, 0f);
            trunk.transform.localScale = new Vector3(s.trunkR * 2f, s.trunkH * 0.5f, s.trunkR * 2f);
            trunk.GetComponent<MeshRenderer>().sharedMaterial = grey;
            var crown = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            crown.name = "Crown";
            crown.transform.SetParent(root.transform, false);
            crown.transform.localPosition = new Vector3(0f, s.trunkH + s.crown * 0.35f, 0f);
            crown.transform.localScale = new Vector3(s.crown, s.crown * 0.8f, s.crown);
            crown.GetComponent<MeshRenderer>().sharedMaterial = grey;
            Object.DestroyImmediate(crown.GetComponent<Collider>()); // only the trunk blocks the player
            PrefabUtility.SaveAsPrefabAsset(root, WipPlaceholderPath(i));
            Object.DestroyImmediate(root);
        }
    }
    private const string EF = "Assets/Packs and Plugins/Synty/PolygonNatureBiomes/PNB_Enchanted_Forest/Prefabs/";
    private const string EFProps = EF + "Props/";
    private const string EFTex = "Assets/Packs and Plugins/Synty/PolygonNatureBiomes/PNB_Enchanted_Forest/Textures/";
    private const string SNB = "Assets/Packs and Plugins/StylizedNatureBundle/Prefabs/Vegetation/";
    private const string IFN = "Assets/3D Assets/Idyllic Fantasy Nature/Prefabs/";
    private const string TS = "Assets/Packs and Plugins/ToonScapes/Spring Isles/";
    private const string TSRocks = TS + "Prefabs/Rocks/";
    private const string TSPlants = TS + "Prefabs/Vegetation/Plants & Flowers/";
    private const string TSTrees = TS + "Prefabs/Vegetation/Trees/";
    private const string MobileShaderName = "Jannah/Environment/Rainforest Mobile";
    private const string WaterShaderName = "Jannah/Environment/Rainforest Water";
    private const string MistShaderName = "Jannah/Environment/Mist Particle";
    private const int Seed = 20261215;
    /// <summary>Grey-green rain haze (the reference's distance colour).</summary>
    private static readonly Color FogColor = new Color(0.6f, 0.67f, 0.65f);
    private const float FogStart = 6f, FogEnd = 215f;
    public const float FellowCardHeight = 7.5f;
    private const float MobileLodBias = 0.6f;

    // ── Layout ─────────────────────────────────────────────────────────────────────────────────────
    public const float MapHalf = 150f;
    public const float PlayHalf = 112f;
    private const float BedDepth = 1.5f;
    /// <summary>Land height of the three tiers (each ~8 m above its river), m.</summary>
    private const float Tier0Land = 9f, Tier1Land = 16f, Tier2Land = 24f;
    private const float CliffSoft = 1.7f;
    private static readonly Vector2 Pool = new Vector2(-4f, -12f);
    private const float PoolRadius = 14f;
    private static readonly Vector2 Spring = new Vector2(-80f, 50f);
    private const float SpringRadius = 5f;
    private static readonly Vector2 Lookout = new Vector2(8f, -52f);
    private const float LookoutHeight = 5.5f, LookoutRadius = 13f;
    private static readonly Vector2 PlayerStart = new Vector2(8f, -49f);
    private static readonly Vector2 Grove = new Vector2(-56f, 18f);
    private const float GroveRadius = 14f;
    private const float LowestWater = 0f;

    private class River
    {
        public string name;
        public Vector2[] pts;
        /// <summary>Water level of each segment (pts[i] -> pts[i+1]); a change between segments is a waterfall.</summary>
        public float[] levels;
        public float halfWidth;
    }

    private static readonly River MainRiver = new River
    {
        name = "Main",
        halfWidth = 5f,
        pts = new[]
        {
            new Vector2(2f, 195f), new Vector2(-5f, 152f), new Vector2(7f, 120f), new Vector2(-1f, 90f), new Vector2(4f, 62f),
            new Vector2(-4f, 47f), new Vector2(6f, 31f), new Vector2(-2f, 17f), new Vector2(2f, 6f),
            new Vector2(-1f, -6f), new Vector2(-8f, -18f), new Vector2(-28f, -28f), new Vector2(-58f, -34f), new Vector2(-94f, -47f),
            new Vector2(-132f, -60f), new Vector2(-195f, -78f),
        },
        levels = new[] { 16f, 16f, 16f, 16f, 8f, 8f, 8f, 8f, 0f, 0f, 0f, 0f, 0f, 0f, 0f },
    };

    private static readonly River SideStream = new River
    {
        name = "Side",
        halfWidth = 2.6f,
        pts = new[] { new Vector2(-80f, 50f), new Vector2(-63f, 42f), new Vector2(-47f, 27f), new Vector2(-34f, 11f), new Vector2(-22f, -4f), new Vector2(-12f, -9f) },
        levels = new[] { 13f, 13f, 13f, 13f, 0f },
    };

    private static readonly River[] Rivers = { MainRiver, SideStream };

    /// <summary>A waterfall: where a river's level drops. Strands are side by side across the flow.</summary>
    private class Fall
    {
        public string name;
        public Vector2 at, flow;
        public float top, bottom;
        public float[] strandOffsets, strandWidths;
        public float Span => strandOffsets.Select((o, i) => Mathf.Abs(o) + strandWidths[i] * 0.5f).Max();
    }

    private static List<Fall> falls;

    private static List<Fall> Falls()
    {
        if (falls != null) return falls;
        falls = new List<Fall>();
        foreach (var r in Rivers)
            for (int k = 1; k < r.levels.Length; k++)
            {
                if (Mathf.Approximately(r.levels[k - 1], r.levels[k])) continue;
                var v = r.pts[k];
                var flow = ((r.pts[k] - r.pts[k - 1]).normalized + (r.pts[k + 1] - r.pts[k]).normalized).normalized;
                var f = new Fall { at = v, flow = flow, top = r.levels[k - 1], bottom = r.levels[k] };
                if (r == SideStream) { f.name = "Fall C (West Bluff)"; f.strandOffsets = new[] { 0f }; f.strandWidths = new[] { 4.6f }; }
                else if (f.top > 12f) { f.name = "Fall A (Upper Falls)"; f.strandOffsets = new[] { -2.8f, 2.9f }; f.strandWidths = new[] { 5f, 4.4f }; }
                else { f.name = "Fall B (Gorge Falls)"; f.strandOffsets = new[] { -2.2f, 4.4f }; f.strandWidths = new[] { 7.4f, 3.4f }; }
                falls.Add(f);
            }
        return falls;
    }

    // ==========================================================================================
    // Entry
    // ==========================================================================================

    [MenuItem("Tools/Environment/Outer Garden V2/Create V2 Scene (copy of V1)")]
    public static void CreateScene()
    {
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath) == null)
        {
            if (!AssetDatabase.CopyAsset(V1ScenePath, ScenePath)) { Debug.LogError("[OuterGardenV2] Could not copy " + V1ScenePath); return; }
            AssetDatabase.Refresh();
        }
        if (EditorSceneManager.GetActiveScene().isDirty) EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene());
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        Debug.Log("[OuterGardenV2] Opened " + ScenePath);
    }

    [MenuItem("Tools/Environment/Outer Garden V2/WIP/Create WIP Scene (copy of V2)")]
    public static void CreateWipScene()
    {
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(WipScenePath) == null)
        {
            if (!AssetDatabase.CopyAsset(ScenePath, WipScenePath)) { Debug.LogError("[OuterGardenV2] Could not copy " + ScenePath); return; }
            AssetDatabase.Refresh();
        }
        if (EditorSceneManager.GetActiveScene().isDirty) EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene());
        EditorSceneManager.OpenScene(WipScenePath, OpenSceneMode.Single);
        Debug.Log("[OuterGardenV2] Opened " + WipScenePath);
    }

    [MenuItem("Tools/Environment/Outer Garden V2/WIP/Build WIP In Open Scene")]
    public static void BuildWip()
    {
        wip = true;
        try { BuildScene(WipScenePath); }
        finally { wip = false; }
    }

    [MenuItem("Tools/Environment/Outer Garden V2/Build In Open Scene")]
    public static void Build()
    {
        wip = false;
        BuildScene(ScenePath);
    }

    private static void BuildScene(string expectedPath)
    {
        var scene = EditorSceneManager.GetActiveScene();
        if (scene.path != expectedPath)
        {
            Debug.LogError("[OuterGardenV2] Open '" + expectedPath + "' first. The builder never touches V1 or the original.");
            return;
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            EditorUtility.DisplayProgressBar("Outer Garden V2", "Materials", 0.05f);
            foreach (var d in new[] { "/Materials", "/Terrain", "/Water", "/Textures", "/Prefabs", "/Meshes" }) InstancedSceneryBaker.EnsureFolder(Art + d);
            materialCache.Clear(); canopyFraction.Clear(); canopyCache.Clear(); cardCache.Clear(); sourceByName.Clear(); variantCache.Clear(); boundsCache.Clear();
            falls = null;

            var env = scene.GetRootGameObjects().FirstOrDefault(r => r.name == "Environemnt" || r.name == "Environment");
            if (env == null) throw new Exception("No Environment root found.");

            ClearOldDressing(env.transform);

            EditorUtility.DisplayProgressBar("Outer Garden V2", "Terrain", 0.15f);
            var terrain = env.GetComponentInChildren<Terrain>(true);
            BuildTerrain(terrain);

            var root = new GameObject("Outer Garden V2").transform;
            root.SetParent(env.transform, false);

            EditorUtility.DisplayProgressBar("Outer Garden V2", "Water", 0.25f);
            BuildWater(terrain, root);
            if (!wip) MakeRuneTablets();
            else MakeWipPlaceholders();

            EditorUtility.DisplayProgressBar("Outer Garden V2", "Planning the dressing", 0.3f);
            var plan = PlanDressing(terrain, out var glowSpots);
            PaintUnderCanopies(terrain, plan);

            EditorUtility.DisplayProgressBar("Outer Garden V2", "Baking " + plan.Count + " objects", 0.45f);
            BakeDressing(plan, root);

            EditorUtility.DisplayProgressBar("Outer Garden V2", "Waterfalls, mist, rain", 0.82f);
            BuildWaterfalls(root);
            if (!wip)
            {
                BuildMist(terrain, root);
            }

            EditorUtility.DisplayProgressBar("Outer Garden V2", "Sky, light and player", 0.88f);
            BuildHorizon(env.transform, root);
            if (!wip) BuildFarRing(root); // WIP: no horizon / far lands yet
            if (!wip) BuildForestWall(terrain, root, plan);
            MoveBoundaryWalls(scene);
            SetUpLightAndFog(env.transform);
            if (!wip) AddLightEffects(scene, terrain, root, glowSpots);
            else RemovePlayerEffects(scene);
            SetUpPlayer(scene, terrain);
            if (!wip) { OuterGardenMossRingBuilder.Build(root); OuterGardenStairsBuilder.Build(root); OuterGardenMountainsBuilder.Build(root); OuterGardenTrunkIvyBuilder.Build(root); OuterGardenButterfliesBuilder.Build(root); } // the ring platform, then the old stairs (they clear plants from the fresh bake)
            SetUpSpawnPoints(terrain);
            DisableOldOcclusionList();

            EditorUtility.DisplayProgressBar("Outer Garden V2", "Texture and mesh import settings", 0.94f);
            OptimizeImports();

            foreach (var water in Object.FindObjectsByType<WaterControl>(FindObjectsSortMode.None)) water.Apply(); // the user's colours win over the defaults above

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log($"[OuterGardenV2] Built in {sw.Elapsed.TotalSeconds:0.0}s: {plan.Count} objects, {materialCache.Count} mobile materials, {Falls().Count} waterfalls.");
        }
        finally
        {
            EditorUtility.ClearProgressBar();
        }
    }

    [MenuItem("Tools/Environment/Outer Garden V2/Measure View Cost")]
    public static string MeasureViewCost()
    {
        var all = Object.FindObjectsByType<InstancedSceneryRenderer>(FindObjectsSortMode.None).Where(x => x.data != null).ToArray();
        var t = Terrain.activeTerrain;
        if (all.Length == 0 || t == null) return "Nothing to measure (open the V2 scene).";
        var camGo = new GameObject("__probe") { hideFlags = HideFlags.HideAndDontSave };
        var cam = camGo.AddComponent<Camera>();
        cam.enabled = false; cam.fieldOfView = 60f; cam.farClipPlane = 260f; cam.aspect = 16f / 9f;
        var tris = new List<long>(); var draws = new List<int>();
        var spots = new List<Vector3>();
        for (int gx = -1; gx <= 1; gx++)
        for (int gz = -1; gz <= 1; gz++) spots.Add(new Vector3(gx * 55 + 6, 0, gz * 55 - 4));
        spots[4] = new Vector3(PlayerStart.x, 0, PlayerStart.y);
        foreach (var s in spots)
        {
            var p = s;
            float water = WaterSurfaceAt(p.x, p.z);
            p.y = Mathf.Max(Ground(t, p.x, p.z), water) + 4.4f;
            foreach (float yaw in new[] { 0f, 90f, 180f, 270f })
            {
                camGo.transform.SetPositionAndRotation(p, Quaternion.Euler(8f, yaw, 0f));
                var planes = GeometryUtility.CalculateFrustumPlanes(cam);
                long tr = 0; int dr = 0;
                foreach (var r in all)
                {
                    var d = r.data;
                    r.BeginFrame(cam.fieldOfView, cam.farClipPlane, MobileLodBias);
                    var used = new HashSet<int>();
                    foreach (var c in d.cells)
                    {
                        if (!GeometryUtility.TestPlanesAABB(planes, c.bounds)) continue;
                        float dist = Vector3.Distance(c.bounds.center, p);
                        int slot = r.SelectSlot(c, dist);
                        if (slot < 0) continue;
                        bool cast = dist < r.shadowCasterDistance && c.size >= r.minShadowCasterSize;
                        for (int i = c.First(slot); i < c.First(slot) + c.Count(slot); i++)
                        {
                            var rg = d.ranges[i]; var b = d.batches[rg.batch];
                            if (!b.mesh) continue;
                            tr += (long)rg.count * (b.mesh.GetIndexCount(b.submesh) / 3);
                            used.Add(rg.batch * 2 + (cast && b.castShadows ? 1 : 0));
                        }
                    }
                    dr += used.Count;
                }
                tris.Add(tr); draws.Add(dr);
            }
        }
        Object.DestroyImmediate(camGo);
        string report = $"Outer Garden V2, 36 hover-height views (Mobile LOD bias {MobileLodBias}): instanced triangles avg {(long)tris.Average():N0} / max {tris.Max():N0}, " +
                        $"instanced draws avg {draws.Average():0} / max {draws.Max()}; + terrain (1 pass) + water + waterfalls + particles. " +
                        $"Data: " + string.Join("; ", all.Select(x => $"{x.name} {x.data.sourceObjects} objects, {x.data.batches.Length} batches, {x.data.cells.Length} cells")) + ".";
        Debug.Log("[OuterGardenV2] " + report);
        return report;
    }

    // ==========================================================================================
    // Old dressing
    // ==========================================================================================

    private static void ClearOldDressing(Transform env)
    {
        foreach (var name in new[] { "Nature", "Rainforest", "Outer Garden V2" })
        {
            var t = env.Find(name);
            if (t) Object.DestroyImmediate(t.gameObject);
        }
        var terrainT = env.Find("Terrain");
        if (terrainT)
            for (int i = terrainT.childCount - 1; i >= 0; i--) Object.DestroyImmediate(terrainT.GetChild(i).gameObject);
    }

    // ==========================================================================================
    // Shape fields
    // ==========================================================================================

    private static float Smooth(float a, float b, float x) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(a, b, x));
    private static float Noise(float x, float z, float scale, float ox, float oz) => Mathf.PerlinNoise(x / scale + ox, z / scale + oz);
    private static float RingDistance(float x, float z) => Mathf.Pow(Mathf.Pow(Mathf.Abs(x), 4f) + Mathf.Pow(Mathf.Abs(z), 4f), 0.25f);

    /// <summary>0 in the playable valley, rising to 1 across the rolling hills at the map's rim.</summary>
    private static float Bowl(float x, float z) => Smooth(PlayHalf - 14f, MapHalf - 2f, RingDistance(x, z) + (Noise(x, z, 26f, 3.1f, 7.7f) - 0.5f) * 22f);

    private static float RimHeight(float x, float z)
    {
        float a = Mathf.Atan2(z, x);
        float s = 0.5f + 0.25f * Mathf.Sin(a * 3f + 0.8f) + 0.25f * Mathf.Sin(a * 5f + 2.1f);
        return Mathf.Lerp(0.3f, 1f, s);
    }

    private static float DistToSegment(Vector2 p, Vector2 a, Vector2 b, out float t)
    {
        var ab = b - a;
        t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
        return Vector2.Distance(p, a + ab * t);
    }

    /// <summary>
    /// Signed distance to the nearest water's edge (negative in the water) and that water's level. At a waterfall
    /// the level switches on the line across the river through the lip, so each pool ends cleanly at its fall.
    /// </summary>
    private static float NearestWater(float x, float z, out float level)
    {
        var p = new Vector2(x, z);
        float wobble = (Noise(x, z, 7f, 9.3f, 1.1f) - 0.5f) * 1.4f;
        float best = float.MaxValue; level = 0f;
        River bestRiver = null; int bestSeg = -1;
        foreach (var r in Rivers)
            for (int i = 0; i < r.pts.Length - 1; i++)
            {
                float d = DistToSegment(p, r.pts[i], r.pts[i + 1], out _) - r.halfWidth - wobble;
                if (d < best) { best = d; level = r.levels[i]; bestRiver = r; bestSeg = i; }
            }
        // Fall split: near a fall vertex, the side of the lip line decides the level.
        if (bestRiver != null)
            foreach (var f in Falls())
            {
                if ((p - f.at).sqrMagnitude > 22f * 22f) continue;
                int k = Array.IndexOf(bestRiver.pts, f.at);
                if (k < 0 || (bestSeg != k - 1 && bestSeg != k)) continue;
                level = Vector2.Dot(p - f.at, f.flow) < 0f ? f.top : f.bottom;
            }
        float dp = Vector2.Distance(p, Pool) - PoolRadius - wobble * 2f;
        if (dp < best) { best = dp; level = 0f; }
        float ds = Vector2.Distance(p, Spring) - SpringRadius - wobble;
        if (ds < best) { best = ds; level = SideStream.levels[0]; }
        return best;
    }

    private static float WaterField(float x, float z) => NearestWater(x, z, out _);

    /// <summary>Water surface height at (x, z), or -1000 when on land.</summary>
    private static float WaterSurfaceAt(float x, float z) => NearestWater(x, z, out float level) < 0f ? level : -1000f;

    // Tier boundaries: rock ledges across the valley. Straight where the river falls over them, wandering away from it.
    private static float ZStep1(float x) => 6f + (Noise(x, 0f, 22f, 3.3f, 1.1f) - 0.5f) * 16f * Smooth(7f, 32f, Mathf.Abs(x - 2f)) + Mathf.Max(0f, x - 30f) * 0.15f;
    private static float ZStep2(float x) => 62f + (Noise(x, 0f, 24f, 8.8f, 4.4f) - 0.5f) * 18f * Smooth(7f, 32f, Mathf.Abs(x - 4f));
    private static float XBluff(float z) => -16.5f + (Noise(0f, z, 15f, 2.7f, 6.1f) - 0.5f) * 6f;
    private static float ZBluffSouth(float x) => -22f + (Noise(x, 0f, 16f, 5.2f, 9.4f) - 0.5f) * 6f;

    private static float TierLand(float x, float z)
    {
        float s1 = Smooth(-CliffSoft, CliffSoft, z - ZStep1(x));
        float bluff = Smooth(-CliffSoft, CliffSoft, XBluff(z) - x) * Smooth(-CliffSoft, CliffSoft, z - ZBluffSouth(x));
        s1 = Mathf.Max(s1, bluff);
        float s2 = Smooth(-CliffSoft, CliffSoft, z - ZStep2(x));
        return Tier0Land + (Tier1Land - Tier0Land) * s1 + (Tier2Land - Tier1Land) * s2;
    }

    /// <summary>Open, mossy glades among the trees (for floating through and for the fellows' cards).</summary>
    private static float Glade(float x, float z)
    {
        float g = Smooth(0.64f, 0.76f, Noise(x, z, 20f, 41.3f, 17.9f));
        float top = 1f - Smooth(LookoutRadius * 0.45f, LookoutRadius * 0.95f, Vector2.Distance(new Vector2(x, z), Lookout));
        return Mathf.Max(g, top);
    }

    private static float GroveFactor(float x, float z) => 1f - Smooth(GroveRadius * 0.5f, GroveRadius * 1.1f, Vector2.Distance(new Vector2(x, z), Grove));

    /// <summary>The view from the lookout up the gorge: no big trees in this cone, so the falls stay in sight.</summary>
    private static float ViewCorridor(float x, float z)
    {
        var d = new Vector2(x, z) - PlayerStart;
        float dist = d.magnitude;
        if (dist < 4f) return 1f;
        var axis = (new Vector2(-1f, 20f) - PlayerStart).normalized;
        float ang = Vector2.Angle(axis, d);
        return (1f - Smooth(18f, 30f, ang)) * (1f - Smooth(55f, 75f, dist));
    }

    private static float ForestFactor(float x, float z)
    {
        float f = Mathf.Clamp01(0.62f + (Noise(x, z, 30f, 12.7f, 3.4f) - 0.5f) * 1.4f);
        f *= 1f - 0.85f * Glade(x, z);
        return Mathf.Clamp01(f);
    }

    /// <summary>World height of the gorge terrain (defined everywhere, also past the map for the far ring).</summary>
    private static float HeightAt(float x, float z)
    {
        float n = (Noise(x, z, 40f, 1.7f, 4.2f) - 0.5f) * 2.4f + (Noise(x, z, 12f, 7.3f, 2.9f) - 0.5f) * 0.8f;
        float h = TierLand(x, z) + n;
        float dl = Vector2.Distance(new Vector2(x, z), Lookout);
        h += LookoutHeight * Mathf.Exp(-(dl * dl) / (2f * LookoutRadius * LookoutRadius));
        float bowl = Bowl(x, z);
        float crest = Noise(x, z, 34f, 21.1f, 8.6f);
        h += Mathf.Pow(bowl, 1.6f) * (12f + 14f * crest) * RimHeight(x, z) + bowl * (Noise(x, z, 12f, 5.5f, 9.9f) - 0.5f) * 3f;

        float w = NearestWater(x, z, out float level);
        // Steep gorge walls near the falls and the pool, wider banks upstream and out through the hills.
        float bank = 5f + Noise(x, z, 18f, 4.4f, 0.7f) * 3.5f + bowl * 28f;
        if (w < 0f) h = level - 0.2f - BedDepth * Mathf.Clamp01(-w / 2.2f);
        else if (w < bank)
        {
            float t = w / bank;
            float prof = 1f - Mathf.Pow(1f - t, 2.4f);
            h = Mathf.Lerp(level + 0.25f, h, prof);
        }
        if (w >= 0f) h = Mathf.Max(h, level + 0.2f);
        return h;
    }

    // ==========================================================================================
    // Terrain
    // ==========================================================================================

    private static void BuildTerrain(Terrain terrain)
    {
        string path = Art + "/Terrain/Outer Garden V2 Terrain.asset";
        var src = terrain.terrainData;
        var td = AssetDatabase.LoadAssetAtPath<TerrainData>(path);
        if (td == null)
        {
            if (AssetDatabase.GetAssetPath(src) == path) td = src;
            else
            {
                AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(src), path);
                td = AssetDatabase.LoadAssetAtPath<TerrainData>(path);
            }
        }
        if (td.heightmapResolution != 1025) td.heightmapResolution = 1025;
        td.size = new Vector3(MapHalf * 2f, 100f, MapHalf * 2f);
        if (td.alphamapResolution != 1024) td.alphamapResolution = 1024;
        td.baseMapResolution = 1024;
        terrain.transform.position = new Vector3(-MapHalf, -20f, -MapHalf);
        terrain.terrainData = td;
        var col = terrain.GetComponent<TerrainCollider>();
        if (col) col.terrainData = td;

        Vector3 origin = terrain.transform.position;
        Vector3 size = td.size;
        int res = td.heightmapResolution;
        var heights = new float[res, res];
        for (int zi = 0; zi < res; zi++)
        for (int xi = 0; xi < res; xi++)
        {
            float x = origin.x + xi / (float)(res - 1) * size.x;
            float z = origin.z + zi / (float)(res - 1) * size.z;
            heights[zi, xi] = Mathf.Clamp01((HeightAt(x, z) - origin.y) / size.y);
        }
        td.SetHeights(0, 0, heights);

        // Layers: deep moss (everywhere), dark grass (glades), leaf litter (forest), wet rock (cliffs, banks).
        td.terrainLayers = new[]
        {
            Layer("V2 Moss", EFTex + "Moss_Enchanted_Texture_01.png", 7f, new Color(0.92f, 1.08f, 0.82f), EFTex + "Moss_Enchanted_Normals_01.png"),
            Layer("V2 Grass", EFTex + "Grass_Enchanted_01.png", 9f, new Color(1.05f, 1.3f, 0.85f), EFTex + "Grass_Enchanted_normals.png"),
            Layer("V2 Leaf Litter", EFTex + "Leaves_Multicoloured_Texture_01.png", 5f, new Color(0.95f, 0.9f, 0.82f), EFTex + "Leaves_Normals_01.png"),
            // The same stone as the ToonScapes rocks, so the terrain's gorge walls and the rock meshes read as one cliff.
            Layer("V2 Wet Rock", TS + "Terrain/Terrain Textures/TSI_Terrain_Stone_01D.tga", 7f, new Color(0.62f, 0.68f, 0.66f), TS + "Terrain/Terrain Textures/TSI_Terrain_Stone_01N.tga"),
        };
        int ares = td.alphamapResolution;
        var alpha = new float[ares, ares, 4];
        for (int zi = 0; zi < ares; zi++)
        for (int xi = 0; xi < ares; xi++)
        {
            float u = xi / (float)(ares - 1), v = zi / (float)(ares - 1);
            float x = origin.x + u * size.x, z = origin.z + v * size.z;
            float steep = td.GetSteepness(u, v);
            float w = WaterField(x, z);
            float glade = Glade(x, z);
            float forest = ForestFactor(x, z);

            float rock = Smooth(30f, 46f, steep) * 2.2f + (1f - Smooth(0.2f, 1.8f, w)) * 1.2f;
            float moss = 0.75f + Smooth(0.45f, 0.65f, Noise(x, z, 10f, 6.6f, 3.3f)) * 0.8f;
            float grass = 0.1f + glade * (0.9f + 0.4f * Noise(x, z, 5f, 4.4f, 1.3f));
            float litter = forest * Smooth(0.35f, 0.7f, Noise(x, z, 6f, 2.2f, 9.1f)) * 0.9f;
            float flat = 1f - Smooth(30f, 46f, steep);
            moss *= flat; grass *= flat; litter *= flat;
            if (wip)
            {
                // WIP: texture painting only done near the lookout; elsewhere one base layer over everything,
                // cliffs included (the stretched, unpainted look of a blockout).
                float done = WipProgress(new Vector2(x, z));
                moss = Mathf.Lerp(3f, moss, done); grass *= done; litter *= done; rock *= done;
            }
            float sum = moss + grass + litter + rock + 1e-4f;
            alpha[zi, xi, 0] = moss / sum;
            alpha[zi, xi, 1] = grass / sum;
            alpha[zi, xi, 2] = litter / sum;
            alpha[zi, xi, 3] = rock / sum;
        }
        td.SetAlphamaps(0, 0, alpha);

        td.detailPrototypes = new DetailPrototype[0];
        td.treeInstances = new TreeInstance[0];
        td.treePrototypes = new TreePrototype[0];
        EditorUtility.SetDirty(td);

        terrain.gameObject.layer = 0;
        terrain.drawInstanced = true;
        terrain.heightmapPixelError = 6f;
        terrain.basemapDistance = 60f;
        terrain.shadowCastingMode = ShadowCastingMode.Off;
        terrain.drawTreesAndFoliage = false;
        terrain.groupingID = 0;
        terrain.Flush();
    }

    private static TerrainLayer Layer(string name, string texPath, float tile, Color tint, string normal)
    {
        string path = Art + "/Terrain/" + name + ".terrainlayer";
        var layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(path);
        bool create = layer == null;
        if (create) layer = new TerrainLayer();
        layer.diffuseTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
        layer.normalMapTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(normal);
        layer.normalScale = 1f;
        layer.tileSize = new Vector2(tile, tile);
        layer.tileOffset = Vector2.zero;
        layer.smoothness = 0f;
        layer.metallic = 0f;
        layer.diffuseRemapMin = Vector4.zero;
        // URP Terrain Lit: rgb = colour tint; alpha 0 so the diffuse alpha never becomes smoothness streaks.
        layer.diffuseRemapMax = new Vector4(tint.r, tint.g, tint.b, 0f);
        layer.smoothnessSource = TerrainLayerSmoothnessSource.Constant;
        if (create) AssetDatabase.CreateAsset(layer, path);
        EditorUtility.SetDirty(layer);
        return layer;
    }

    private static float Ground(Terrain t, float x, float z) => t.SampleHeight(new Vector3(x, 0, z)) + t.transform.position.y;

    /// <summary>Height range of the terrain within <paramref name="r"/> m (9 samples), and which way is downhill.</summary>
    private static float Relief(Terrain t, Vector2 p, float r, out float min, out float max, out Vector2 downhill, out Vector2 top)
    {
        min = float.MaxValue; max = float.MinValue; downhill = Vector2.zero; top = p;
        Vector2 low = p;
        for (int i = -1; i < 8; i++)
        {
            var q = i < 0 ? p : p + new Vector2(Mathf.Cos(i * Mathf.PI / 4f), Mathf.Sin(i * Mathf.PI / 4f)) * r;
            float h = Ground(t, q.x, q.y);
            if (h < min) { min = h; low = q; }
            if (h > max) { max = h; top = q; }
        }
        downhill = (low - top).sqrMagnitude > 0.01f ? (low - top).normalized : Vector2.up;
        return max - min;
    }

    // ==========================================================================================
    // Water: one mesh, a flat sheet per tier, with a collider so the hover floats on it
    // ==========================================================================================

    private static void BuildWater(Terrain terrain, Transform root)
    {
        const float cell = 0.75f;
        var verts = new List<Vector3>();
        var colors = new List<Color>();
        var tris = new List<int>();
        var index = new Dictionary<(int, int, int), int>();
        float Floor(float x, float z) => Mathf.Abs(x) < MapHalf && Mathf.Abs(z) < MapHalf ? Ground(terrain, x, z) : HeightAt(x, z);
        int Vertex(int ix, int iz, float level)
        {
            var key = (ix, iz, Mathf.RoundToInt(level));
            if (index.TryGetValue(key, out int i)) return i;
            float x = ix * cell, z = iz * cell;
            float depth = Mathf.Clamp01((level - Floor(x, z)) / 1.3f);
            verts.Add(new Vector3(x, level, z));
            colors.Add(new Color(1, 1, 1, depth));
            index[key] = verts.Count - 1;
            return verts.Count - 1;
        }
        int n = Mathf.CeilToInt((MapHalf + 45f) / cell);
        for (int iz = -n; iz < n; iz++)
        for (int ix = -n; ix < n; ix++)
        {
            float x0 = ix * cell, z0 = iz * cell;
            float w = NearestWater(x0 + cell * 0.5f, z0 + cell * 0.5f, out float level);
            if (w > 3f) continue;
            float lowest = Mathf.Min(Mathf.Min(Floor(x0, z0), Floor(x0 + cell, z0)), Mathf.Min(Floor(x0, z0 + cell), Floor(x0 + cell, z0 + cell)));
            if (lowest > level + 0.3f) continue;
            int a = Vertex(ix, iz, level), b = Vertex(ix + 1, iz, level), c = Vertex(ix + 1, iz + 1, level), d = Vertex(ix, iz + 1, level);
            tris.Add(a); tris.Add(c); tris.Add(b);
            tris.Add(a); tris.Add(d); tris.Add(c);
        }

        string meshPath = Art + "/Water/V2 Water Mesh.asset";
        AssetDatabase.DeleteAsset(meshPath);
        var mesh = new Mesh { name = "V2 Water Mesh" };
        mesh.indexFormat = verts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        mesh.SetVertices(verts);
        mesh.SetColors(colors);
        mesh.SetTriangles(tris, 0);
        mesh.SetNormals(Enumerable.Repeat(Vector3.up, verts.Count).ToList());
        mesh.RecalculateBounds();
        AssetDatabase.CreateAsset(mesh, meshPath);

        string matPath = Art + "/Water/V2 River Water.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
        if (mat == null) { mat = new Material(Shader.Find(WaterShaderName)); AssetDatabase.CreateAsset(mat, matPath); }
        mat.shader = Shader.Find(WaterShaderName);
        // Jungle river under a grey sky: green-teal, pale sky sheen, no sun glint.
        mat.SetColor("_ShallowColor", new Color(0.36f, 0.5f, 0.46f, 0.6f));
        mat.SetColor("_DeepColor", new Color(0.08f, 0.21f, 0.21f, 0.9f));
        mat.SetColor("_SkyColor", new Color(0.72f, 0.78f, 0.78f, 1f));
        mat.SetFloat("_Glint", 0.12f);
        mat.SetFloat("_Fresnel", 3f);
        mat.SetFloat("_NormalStrength", 0.45f);
        mat.SetVector("_FlowSpeed", new Vector4(0.02f, -0.06f, -0.015f, -0.05f));
        var normal = AssetDatabase.FindAssets("WaterNormals_01 t:Texture2D").Select(AssetDatabase.GUIDToAssetPath).FirstOrDefault();
        if (normal != null) mat.SetTexture("_NormalMap", AssetDatabase.LoadAssetAtPath<Texture2D>(normal));
        EditorUtility.SetDirty(mat);

        var go = new GameObject("Water");
        go.transform.SetParent(root, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        mr.lightProbeUsage = LightProbeUsage.Off;
        mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
        // The river sits at three heights: the hover finds the surface by raycast (HoverLocomotion.waterLevel is one height only).
        go.AddComponent<MeshCollider>().sharedMesh = mesh;
    }

    // ==========================================================================================
    // Rune tablets (procedural: carved stone slab + glowing golden glyphs)
    // ==========================================================================================

    private static string RuneTabletPath(int i) => Art + "/Prefabs/Rune Tablet " + (char)('A' + i) + ".prefab";

    private static void MakeRuneTablets()
    {
        var runeTex = MakeRuneTexture();
        string matPath = Art + "/Materials/Rune Glow.mat";
        var rune = AssetDatabase.LoadAssetAtPath<Material>(matPath);
        if (rune == null) { rune = new Material(Shader.Find(MobileShaderName)); AssetDatabase.CreateAsset(rune, matPath); }
        rune.shader = Shader.Find(MobileShaderName);
        rune.SetTexture("_BaseMap", runeTex);
        rune.SetColor("_BaseColor", new Color(1f, 0.78f, 0.32f, 1f));
        rune.SetTexture("_EmissionMap", runeTex);
        rune.SetColor("_EmissionColor", new Color(3.6f, 2.4f, 0.6f, 1f));
        rune.SetFloat("_Emission", 1f); rune.EnableKeyword("_EMISSION");
        rune.SetFloat("_AlphaClip", 1f); rune.EnableKeyword("_ALPHATEST_ON");
        rune.SetFloat("_Cutoff", 0.4f);
        rune.SetFloat("_Cull", 2f);
        rune.SetFloat("_Saturation", 1f);
        rune.SetFloat("_Ambient", 1f);
        rune.SetFloat("_GradientMin", 1f);
        rune.renderQueue = (int)RenderQueue.AlphaTest;
        rune.enableInstancing = true;
        EditorUtility.SetDirty(rune);

        var stone = FindAsset<Material>("TSI_Stone_Ruins_1A");
        var sizes = new[] { new Vector3(1.25f, 2.1f, 0.42f), new Vector3(0.95f, 1.55f, 0.36f) };
        for (int i = 0; i < sizes.Length; i++)
        {
            var s = sizes[i];
            var slab = SaveMesh(SlabMesh(s.x, s.y, s.z, i == 0), "Rune Tablet Slab " + (char)('A' + i));
            var quad = SaveMesh(QuadMesh(s.x * 0.68f, s.y * 0.72f, new Vector3(0f, s.y * 0.47f, s.z * 0.5f + 0.012f)), "Rune Tablet Glyphs " + (char)('A' + i));

            var go = new GameObject("Rune Tablet " + (char)('A' + i));
            go.AddComponent<MeshFilter>().sharedMesh = slab;
            go.AddComponent<MeshRenderer>().sharedMaterial = stone;
            var box = go.AddComponent<BoxCollider>();
            box.center = new Vector3(0f, s.y * 0.5f, 0f); box.size = s;
            var g = new GameObject("Glyphs");
            g.transform.SetParent(go.transform, false);
            g.AddComponent<MeshFilter>().sharedMesh = quad;
            var gr = g.AddComponent<MeshRenderer>();
            gr.sharedMaterial = rune;
            gr.shadowCastingMode = ShadowCastingMode.Off;
            PrefabUtility.SaveAsPrefabAsset(go, RuneTabletPath(i));
            Object.DestroyImmediate(go);
        }
    }

    internal static Mesh SaveMesh(Mesh m, string name)
    {
        string path = Art + "/Meshes/" + name + ".asset";
        AssetDatabase.DeleteAsset(path);
        m.name = name;
        AssetDatabase.CreateAsset(m, path);
        return m;
    }

    /// <summary>A flat-shaded standing slab, slightly tapered, with a pointed (A) or rounded-off (B) top.</summary>
    private static Mesh SlabMesh(float w, float h, float d, bool pointed)
    {
        float hw = w * 0.5f, tw = w * 0.42f, hd = d * 0.5f, sh = h * 0.86f;
        // Outline (front view), counter-clockwise from bottom-left.
        var outline = pointed
            ? new[] { new Vector2(-hw, 0f), new Vector2(hw, 0f), new Vector2(tw, sh), new Vector2(0f, h), new Vector2(-tw, sh) }
            : new[] { new Vector2(-hw, 0f), new Vector2(hw, 0f), new Vector2(tw, sh), new Vector2(tw * 0.55f, h), new Vector2(-tw * 0.55f, h), new Vector2(-tw, sh) };
        var v = new List<Vector3>(); var t = new List<int>();
        void Face(params Vector3[] p)
        {
            int b = v.Count; v.AddRange(p);
            for (int i = 1; i < p.Length - 1; i++) { t.Add(b); t.Add(b + i); t.Add(b + i + 1); }
        }
        // Front (+Z) and back (-Z), as fans (normal = cross(v1 - v0, v2 - v0) points out of each face).
        Face(outline.Select(o => new Vector3(o.x, o.y, hd)).ToArray());
        Face(outline.Reverse().Select(o => new Vector3(o.x, o.y, -hd)).ToArray());
        for (int i = 0; i < outline.Length; i++)
        {
            var a = outline[i]; var b = outline[(i + 1) % outline.Length];
            Face(new Vector3(a.x, a.y, -hd), new Vector3(b.x, b.y, -hd), new Vector3(b.x, b.y, hd), new Vector3(a.x, a.y, hd));
        }
        var m = new Mesh();
        m.SetVertices(v); m.SetTriangles(t, 0);
        m.RecalculateNormals(); m.RecalculateBounds();
        // Any UV: the stone shader is triplanar.
        m.SetUVs(0, v.Select(p => new Vector2(p.x, p.y)).ToList());
        return m;
    }

    private static Mesh QuadMesh(float w, float h, Vector3 centre)
    {
        var m = new Mesh();
        float hw = w * 0.5f, hh = h * 0.5f;
        m.SetVertices(new List<Vector3> { centre + new Vector3(-hw, -hh, 0), centre + new Vector3(hw, -hh, 0), centre + new Vector3(hw, hh, 0), centre + new Vector3(-hw, hh, 0) });
        m.SetUVs(0, new List<Vector2> { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) });
        m.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0); // faces +Z
        m.SetNormals(Enumerable.Repeat(Vector3.forward, 4).ToList());
        m.RecalculateBounds();
        return m;
    }

    /// <summary>Carved glyphs in rows inside a border, white on transparent (256 x 512), seeded.</summary>
    private static Texture2D MakeRuneTexture()
    {
        string path = Art + "/Textures/Rune Glyphs.png";
        const int W = 256, H = 512;
        var cov = new float[W, H];
        void Line(Vector2 a, Vector2 b, float th)
        {
            int x0 = Mathf.Max(0, (int)(Mathf.Min(a.x, b.x) - th - 2)), x1 = Mathf.Min(W - 1, (int)(Mathf.Max(a.x, b.x) + th + 2));
            int y0 = Mathf.Max(0, (int)(Mathf.Min(a.y, b.y) - th - 2)), y1 = Mathf.Min(H - 1, (int)(Mathf.Max(a.y, b.y) + th + 2));
            for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                float d = DistToSegment(new Vector2(x, y), a, b, out _);
                cov[x, y] = Mathf.Max(cov[x, y], Mathf.Clamp01(th - d + 0.5f));
            }
        }
        var rng = new System.Random(Seed + 31);
        // Border
        const float m = 10f;
        Line(new Vector2(m, m), new Vector2(W - m, m), 3f); Line(new Vector2(W - m, m), new Vector2(W - m, H - m), 3f);
        Line(new Vector2(W - m, H - m), new Vector2(m, H - m), 3f); Line(new Vector2(m, H - m), new Vector2(m, m), 3f);
        // Glyphs: 3 columns x 6 rows, each 2-4 strokes between points of a 3x3 lattice.
        float cw = (W - 2 * m - 20) / 3f, ch = (H - 2 * m - 20) / 6f;
        for (int r = 0; r < 6; r++)
        for (int c = 0; c < 3; c++)
        {
            var o = new Vector2(m + 10 + c * cw + cw * 0.18f, m + 10 + r * ch + ch * 0.15f);
            Vector2 Pt() => o + new Vector2(rng.Next(3) * cw * 0.32f, rng.Next(3) * ch * 0.35f);
            int strokes = 2 + rng.Next(3);
            var prev = Pt();
            for (int s = 0; s < strokes; s++)
            {
                var next = Pt();
                if ((next - prev).sqrMagnitude < 1f) next = Pt();
                Line(prev, next, 4.2f);
                prev = rng.NextDouble() < 0.6 ? next : Pt();
            }
            if (rng.NextDouble() < 0.4) Line(o + new Vector2(cw * 0.32f, ch * 0.7f), o + new Vector2(cw * 0.33f, ch * 0.72f), 5f); // dot
        }
        var tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
        var px = new Color32[W * H];
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
            px[y * W + x] = new Color32(255, 255, 255, (byte)(cov[x, y] * 255f));
        tex.SetPixels32(px);
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        var ti = (TextureImporter)AssetImporter.GetAtPath(path);
        ti.alphaIsTransparency = true; ti.mipmapEnabled = true; ti.mipMapsPreserveCoverage = true; ti.alphaTestReferenceValue = 0.4f;
        ti.wrapMode = TextureWrapMode.Clamp; ti.sRGBTexture = true;
        ti.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    /// <summary>A soft vertical streak for the rain (alpha only).</summary>
    private static Texture2D MakeRainTexture()
    {
        string path = Art + "/Textures/Rain Streak.png";
        const int W = 16, H = 64;
        var tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
        {
            float u = (x + 0.5f) / W - 0.5f, v = (y + 0.5f) / H;
            float a = Mathf.Exp(-u * u * 90f) * Mathf.Sin(v * Mathf.PI);
            tex.SetPixel(x, y, new Color(1, 1, 1, a));
        }
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        var ti = (TextureImporter)AssetImporter.GetAtPath(path);
        ti.alphaIsTransparency = true; ti.wrapMode = TextureWrapMode.Clamp;
        ti.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    private static T FindAsset<T>(string name) where T : Object
    {
        var guid = AssetDatabase.FindAssets(name + " t:" + typeof(T).Name)
            .FirstOrDefault(g => Path.GetFileNameWithoutExtension(AssetDatabase.GUIDToAssetPath(g)) == name);
        return guid == null ? null : AssetDatabase.LoadAssetAtPath<T>(AssetDatabase.GUIDToAssetPath(guid));
    }

    // ==========================================================================================
    // Dressing plan
    // ==========================================================================================

    private enum Kind { Tree, Solid, Cover }

    private class Placement
    {
        public string prefab;
        public Vector3 position;
        public Quaternion rotation;
        public float scale;
        public Kind kind;
        public float[] lodEnds;
        public bool dropFirstLod;
        public bool castShadows;
        public LeafVariant variant;
        /// <summary>Recolour (green pixels) for tropical plants: crimson, magenta, teal or orange bromeliads.</summary>
        public Tint tint;
        /// <summary>Crystal glow colour.</summary>
        public Glow glow;
    }

    private class LeafVariant { public string name, material; public Color cardTint; }

    private static readonly LeafVariant[] LeafVariants =
    {
        new LeafVariant { name = "Gold", material = "EnchantedTree_Mat_01b", cardTint = new Color(2.6f, 2.0f, 0.45f) },
        new LeafVariant { name = "Flame", material = "EnchantedTree_Mat_01c", cardTint = new Color(2.7f, 1.0f, 0.45f) },
    };

    private class Tint { public string name; public Color hue; }

    private static readonly Tint[] Tints =
    {
        // Deep, rain-dark bromeliad colours (bright neon read as plastic in the grey light).
        new Tint { name = "Crimson", hue = new Color(1.9f, 0.3f, 0.36f) },
        new Tint { name = "Wine", hue = new Color(1.35f, 0.3f, 0.75f) },
        new Tint { name = "Teal", hue = new Color(0.22f, 0.85f, 0.9f) },
        new Tint { name = "Ember", hue = new Color(1.9f, 0.75f, 0.22f) },
    };

    private class Glow { public string name; public Color emission; }

    private static readonly Glow[] Glows =
    {
        // ~1.35x the first pass (the user asked for more glow): emission is free on a phone, the bloom does the rest.
        new Glow { name = "Pink", emission = new Color(3.5f, 0.68f, 2.15f) },
        new Glow { name = "Violet", emission = new Color(2.0f, 0.75f, 3.8f) },
        new Glow { name = "Blue", emission = new Color(0.6f, 1.55f, 4.0f) },
        new Glow { name = "Green", emission = new Color(0.6f, 3.5f, 1.2f) },
        new Glow { name = "Cyan", emission = new Color(0.47f, 2.85f, 3.4f) },
        new Glow { name = "Gold", emission = new Color(3.65f, 2.35f, 0.47f) },
    };

    private class Spec
    {
        public string[] prefabs;
        public float scaleMin = 1f, scaleMax = 1f;
        public Kind kind = Kind.Cover;
        public float[] lodEnds;
        public bool dropFirstLod;
        public bool shadows;
        public float tilt = 0.5f;
        public float sink;
        public Func<Vector2, float, string> pick;
    }

    private static string DriftPick(string[] palette, Vector2 p, float random, float scale, float ox)
    {
        if (random < 0.25f) return palette[Mathf.Min(palette.Length - 1, (int)(random * 4f * palette.Length))];
        float n = Mathf.PerlinNoise(p.x / scale + ox, p.y / scale + ox * 0.7f);
        float m = Mathf.PerlinNoise(p.x / (scale * 0.6f) + 13.1f, p.y / (scale * 0.6f) + ox);
        int i = Mathf.Abs(Mathf.FloorToInt((n * 1.7f + m * 0.9f) * palette.Length * 1.3f)) % palette.Length;
        return palette[i];
    }

    private static string[] P(string dir, params string[] names) => names.Select(n => dir + n + ".prefab").ToArray();

    // Trees
    private static readonly Spec Giant = new Spec { prefabs = P(EF, "SM_Env_Tree_Giant_01", "SM_Env_Tree_Giant_02"), scaleMin = 0.5f, scaleMax = 0.62f, kind = Kind.Tree, lodEnds = new[] { 25f, 72f, 300f }, dropFirstLod = true, shadows = true, sink = 0.6f };
    private static readonly Spec GiantBackForest = new Spec { prefabs = Giant.prefabs, scaleMin = 0.45f, scaleMax = 0.58f, kind = Kind.Tree, lodEnds = new[] { 20f, 55f, 300f }, dropFirstLod = true, shadows = true, sink = 0.6f };
    private static readonly Spec Large = new Spec { prefabs = P(EF, "SM_Env_Tree_Large_01", "SM_Env_Tree_Large_02"), scaleMin = 0.8f, scaleMax = 1.1f, kind = Kind.Tree, lodEnds = new[] { 24f, 62f, 230f }, dropFirstLod = true, shadows = true, sink = 0.4f };
    private static readonly Spec Medium = new Spec { prefabs = P(EF, "SM_Env_Tree_Medium_01", "SM_Env_Tree_Medium_02"), scaleMin = 0.85f, scaleMax = 1.25f, kind = Kind.Tree, lodEnds = new[] { 12f, 28f, 58f, 230f }, shadows = true, sink = 0.3f };
    private static readonly Spec Small = new Spec { prefabs = P(EF, "SM_Env_Tree_Small_01", "SM_Env_Tree_Small_02"), scaleMin = 0.9f, scaleMax = 1.3f, kind = Kind.Tree, lodEnds = new[] { 12f, 26f, 55f, 170f }, shadows = true, sink = 0.2f };
    private static readonly Spec TreeFern = new Spec { prefabs = P(EF, "SM_Env_Fern_Tree_01", "SM_Env_Fern_Tree_02"), scaleMin = 1.3f, scaleMax = 2.2f, kind = Kind.Tree, lodEnds = new[] { 10f, 22f, 50f, 110f }, shadows = true, sink = 0.15f };
    private static readonly Spec BlossomTrees = new Spec { prefabs = P(TSTrees, "TSI_Blossom_Tree_01A", "TSI_Blossom_Tree_02A", "TSI_Blossom_Tree_03A"), scaleMin = 0.6f, scaleMax = 0.8f, kind = Kind.Tree, lodEnds = new[] { 12f, 30f, 130f }, shadows = true, sink = 0.2f };

    // Rocks (ToonScapes stone with moss on top: kept on their own shader, instanced)
    private static readonly string[] CliffRocks = P(TSRocks, "TSI_Cliff_01A", "TSI_Cliff_02A", "TSI_Cliff_03A", "TSI_Cliff_04A", "TSI_Cliff_05A");
    private static readonly string[] BigRocks = P(TSRocks, "TSI_Rock_Large_01A", "TSI_Rock_Large_02A", "TSI_Rock_Large_03A", "TSI_Rock_Large_04A", "TSI_Rock_Large_05A");
    private static readonly string[] MediumRocks = P(TSRocks, "TSI_Rock_Medium_01A", "TSI_Rock_Medium_02A", "TSI_Rock_Medium_03A");
    private static readonly Spec RiverRocks = new Spec { prefabs = P(TS + "Prefabs/Props/Zen Garden Props/", "TSI_River_Rock_01A", "TSI_River_Rock_02A", "TSI_River_Rock_03A").Concat(P(TSRocks, "TSI_Rock_Small_01A", "TSI_Rock_Small_03A", "TSI_Rock_Small_05A")).ToArray(), scaleMin = 0.8f, scaleMax = 1.6f, kind = Kind.Solid, lodEnds = new[] { 14f, 40f, 110f }, shadows = false, tilt = 0.6f, sink = 0.25f };

    private static readonly Spec Logs = new Spec { prefabs = P(EF, "SM_Env_Log_02", "SM_Env_Log_01"), scaleMin = 0.9f, scaleMax = 1.2f, kind = Kind.Solid, lodEnds = new[] { 70f }, shadows = true, tilt = 1f, sink = 0.3f };
    private static readonly Spec RootClusters = new Spec { prefabs = P(EF, "SM_Env_Roots_Cluster_01", "SM_Env_Roots_Cluster_02", "SM_Env_Roots_Cluster_03", "SM_Env_Roots_01", "SM_Env_Roots_03"), scaleMin = 1.1f, scaleMax = 1.7f, kind = Kind.Solid, lodEnds = new[] { 22f }, tilt = 1f, sink = 0.2f };
    private static readonly Spec BigRoots = new Spec { prefabs = P(EF, "SM_Env_Roots_Large_01"), scaleMin = 0.75f, scaleMax = 0.9f, kind = Kind.Solid, lodEnds = new[] { 20f, 60f, 140f }, dropFirstLod = true, shadows = true, tilt = 0.3f, sink = 0.3f };
    private static readonly Spec Moss = new Spec { prefabs = P(EF, "SM_Env_Moss_Lumps_01", "SM_Env_Moss_Lumps_02", "SM_Env_Moss_Lumps_03", "SM_Env_Moss_Lumps_04"), scaleMin = 0.8f, scaleMax = 1.6f, kind = Kind.Solid, lodEnds = new[] { 50f }, tilt = 1f, sink = 0.15f };
    private static readonly Spec BigShrooms = new Spec { prefabs = P(EF, "SM_Env_Mushroom_01", "SM_Env_Mushroom_02", "SM_Env_Mushroom_03", "SM_Env_Mushroom_04", "SM_Env_Mushroom_05"), scaleMin = 0.55f, scaleMax = 0.95f, kind = Kind.Solid, lodEnds = new[] { 15f, 40f, 110f }, shadows = true, sink = 0.2f };
    private static readonly Spec SmallShrooms = new Spec { prefabs = P(EF, "SM_Env_Mushroom_Small_Group_02", "SM_Env_Mushroom_Small_Group_03", "SM_Env_Mushroom_Small_Group_05", "SM_Env_Mushroom_Small_Group_06", "SM_Env_Mushroom_Small_02", "SM_Env_Mushroom_Small_08",
        // the pack's blue glowing variants
        "SM_Env_Mushroom_Small_04_Alt_01", "SM_Env_Mushroom_Small_Group_04_Alt_01", "SM_Env_Mushroom_Small_05_Alt_01"), scaleMin = 0.8f, scaleMax = 1.4f, lodEnds = new[] { 6f, 14f, 30f } };
    // Fairy lanterns: the pack's curled vine stand with its glass lantern hanging from the curl (the glass glows
    // via GlowVariant). Few triangles, no shadows, gone past 45 m (its halo carries further).
    private static readonly Spec LanternStands = new Spec { prefabs = P(EFProps, "SM_Prop_Lantern_Stand_01"), kind = Kind.Cover, lodEnds = new[] { 45f }, tilt = 0f, sink = 0.05f };
    private static readonly Spec LanternGlass = new Spec { prefabs = P(EFProps, "SM_Prop_Lantern_01"), kind = Kind.Cover, lodEnds = new[] { 60f } };
    private static readonly Spec BigCrystals = new Spec { prefabs = P(EFProps, "SM_Prop_Crystal_01", "SM_Prop_Crystal_02", "SM_Prop_Crystal_03", "SM_Prop_Crystal_05"), scaleMin = 0.32f, scaleMax = 0.6f, kind = Kind.Solid, lodEnds = new[] { 140f }, sink = 0.15f, tilt = 0.4f };
    private static readonly Spec SmallCrystals = new Spec { prefabs = P(EFProps, "SM_Prop_Crystal_04", "SM_Prop_Crystal_07", "SM_Prop_Crystal_08", "SM_Prop_Geode_01"), scaleMin = 0.55f, scaleMax = 1.15f, kind = Kind.Cover, lodEnds = new[] { 70f }, sink = 0.08f, tilt = 0.7f };
    private static readonly Spec Pebbles = new Spec { prefabs = P(EF, "SM_Env_Rock_Pebbles_01", "SM_Env_Rock_Pebbles_02", "SM_Env_Rock_Pebbles_04", "SM_Env_Rock_Pebbles_05", "SM_Env_Rock_Pebbles_06"), scaleMin = 0.8f, scaleMax = 1.6f, lodEnds = new[] { 22f }, tilt = 1f, sink = 0.03f };
    private static readonly Spec Vines = new Spec { prefabs = P(EF, "SM_Env_Vines_01", "SM_Env_Vines_02", "SM_Env_Vines_03", "SM_Env_Vines_03_Alt", "SM_Env_Vines_04"), scaleMin = 1.5f, scaleMax = 2.6f, kind = Kind.Cover, lodEnds = new[] { 22f, 70f }, tilt = 0f };
    // Banyan (no banyan in the packs, so it is composed): a giant's wide crown on a twisted Trunk_02, a ring of
    // thin trunks as prop roots and curtains of vines as aerial roots.
    // A giant's crown at 0.3 scale is still 13-21k triangles: it switches to the card early (it reads fine in the haze).
    private static readonly Spec BanyanCrown = new Spec { prefabs = P(EF, "SM_Env_Tree_Giant_01", "SM_Env_Tree_Giant_02"), kind = Kind.Tree, lodEnds = new[] { 16f, 48f, 260f }, dropFirstLod = true, shadows = true };
    private static readonly Spec BanyanTrunk = new Spec { prefabs = P(EF, "SM_Env_Tree_Trunk_02"), kind = Kind.Solid, lodEnds = new[] { 22f, 150f }, shadows = true };
    private static readonly Spec PropRoot = new Spec { prefabs = P(EF, "SM_Env_Tree_Trunk_02"), kind = Kind.Solid, lodEnds = new[] { 40f } }; // light LOD only, gone past 40 m
    private static readonly Spec AerialRoots = new Spec { prefabs = P(EF, "SM_Env_Vines_01", "SM_Env_Vines_02", "SM_Env_Vines_03", "SM_Env_Vines_04"), kind = Kind.Cover, lodEnds = new[] { 30f, 90f } };
    private static readonly Spec WipPlaceholder = new Spec { kind = Kind.Tree, lodEnds = new[] { 220f }, shadows = true, sink = 0.2f };
    private static readonly Spec RuneTablets =new Spec { kind = Kind.Solid, lodEnds = new[] { 90f }, shadows = true, tilt = 0.15f, sink = 0.25f };

    // Ground cover
    private static readonly Spec Grass = new Spec { prefabs = P(IFN, "Grass_01", "Grass_02", "Grass_03"), scaleMin = 0.7f, scaleMax = 1.2f, lodEnds = new[] { 28f } };
    private static readonly Spec JungleFlowers = new Spec { prefabs = P(IFN, "Flower_Pink", "Flower_Red", "Flower_Purple", "Flower_Orange", "FlowerMeadow_PurpleRedPink", "FlowerMeadow_RedOrange", "Flower_Blue_01"), scaleMin = 1.2f, scaleMax = 1.9f, lodEnds = new[] { 28f } };
    private static readonly Spec FlowerBushes = new Spec { prefabs = P(TSPlants, "TSI_Flower_Bush_01A", "TSI_Flower_Bush_02A", "TSI_Blossom_Bush_01A"), scaleMin = 0.8f, scaleMax = 1.2f, lodEnds = new[] { 14f, 45f } };
    /// <summary>Broad-leaf tropical plants; most get a bromeliad colour (see <see cref="Tints"/>).</summary>
    private static readonly Spec TropicalPlants = new Spec { prefabs = P(SNB, "Plant_01", "Plant_03", "Plant_04_a", "Plant_04_c", "Plant_04_b"), scaleMin = 1.0f, scaleMax = 2.0f, lodEnds = new[] { 36f } };
    private static readonly Spec Bushes = new Spec { prefabs = P(SNB, "Bush_01_a", "Bush_02_a", "Bush_01_c", "Bush_02_c"), scaleMin = 1.0f, scaleMax = 1.7f, lodEnds = new[] { 45f } };
    private static readonly Spec Ferns = new Spec { prefabs = P(EF, "SM_Env_Fern_01", "SM_Env_Fern_02", "SM_Env_Fern_03"), scaleMin = 1.1f, scaleMax = 2.1f, lodEnds = new[] { 8f, 20f, 48f } };
    private static readonly Spec Koru = new Spec { prefabs = P(EF, "SM_Env_Fern_Koru_01", "SM_Env_Fern_Koru_02"), scaleMin = 1.0f, scaleMax = 1.6f, lodEnds = new[] { 10f, 28f } };
    private static readonly Spec Undergrowth = new Spec { prefabs = P(EF, "SM_Env_Undergrowth_Fern_01", "SM_Env_Undergrowth_Fern_03", "SM_Env_Undergrowth_Fern_05", "SM_Env_Undergrowth_Fern_06", "SM_Env_Undergrowth_Fern_07", "SM_Env_Undergrowth_Fern_08", "SM_Env_Undergrowth_Fern_09", "SM_Env_Undergrowth_Fern_10"), scaleMin = 1.2f, scaleMax = 2.1f, lodEnds = new[] { 24f } };
    private static readonly Spec LeafLitter = new Spec { prefabs = P(EF, "SM_Env_Leaves_01", "SM_Env_Leaves_02", "SM_Env_Leaves_03"), scaleMin = 0.9f, scaleMax = 1.4f, lodEnds = new[] { 22f }, tilt = 1f, sink = -0.02f };

    /// <summary>Where the glow halos and fireflies go (filled by the plan).</summary>
    private struct GlowSpot { public Vector3 position; public Color colour; public float size; }

    private static List<Placement> PlanDressing(Terrain terrain, out List<GlowSpot> glowSpots)
    {
        var rng = new System.Random(Seed);
        float R() => (float)rng.NextDouble();
        var list = new List<Placement>();
        var glows = new List<GlowSpot>();
        glowSpots = glows;
        JungleFlowers.pick = (p, r) => DriftPick(JungleFlowers.prefabs, p, r, 10f, 3.3f);
        var trunks = new List<(Vector2 p, float r)>();
        var td = terrain.terrainData;
        float Steep(Vector2 p) => td.GetSteepness((p.x - terrain.transform.position.x) / td.size.x, (p.y - terrain.transform.position.z) / td.size.z);
        bool FreeOfTrunks(Vector2 p, float r) => trunks.All(t => (t.p - p).sqrMagnitude >= (t.r + r) * (t.r + r));
        // Around a fall and down the channel in front of it (so nothing hides the falling water).
        bool NearFall(Vector2 p, float margin) => Falls().Any(f => DistToSegment(p, f.at - f.flow * 2f, f.at + f.flow * 14f, out _) < f.Span + margin);

        Placement Add(Spec s, Vector2 p, float yaw = -1f, float scale = -1f, string prefab = null)
        {
            float y = Ground(terrain, p.x, p.y);
            Vector3 normal = td.GetInterpolatedNormal((p.x - terrain.transform.position.x) / td.size.x, (p.y - terrain.transform.position.z) / td.size.z);
            var up = Vector3.Slerp(Vector3.up, normal, s.tilt * (s.kind == Kind.Tree ? 0f : 1f));
            var rot = Quaternion.FromToRotation(Vector3.up, up) * Quaternion.Euler(0, yaw < 0 ? R() * 360f : yaw, 0);
            var pl = new Placement
            {
                prefab = prefab ?? (s.pick != null ? s.pick(p, R()) : s.prefabs[rng.Next(s.prefabs.Length)]),
                position = new Vector3(p.x, y - s.sink, p.y),
                rotation = rot,
                scale = scale > 0 ? scale : Mathf.Lerp(s.scaleMin, s.scaleMax, R()),
                kind = s.kind,
                lodEnds = s.lodEnds,
                dropFirstLod = s.dropFirstLod,
                castShadows = s.shadows,
            };
            // Some pack models sit above their pivot (SM_Env_Fern_Koru_02 is modelled 3 m up): stand them on the ground.
            if (s.kind != Kind.Tree)
            {
                float lift = PrefabBounds(pl.prefab).min.y;
                if (lift > 0.05f) pl.position.y -= lift * pl.scale;
            }
            list.Add(pl);
            return pl;
        }

        Placement AddExact(Spec s, string prefab, Vector3 pos, Quaternion rot, float scale)
        {
            var pl = new Placement { prefab = prefab, position = pos, rotation = rot, scale = scale, kind = s.kind, lodEnds = s.lodEnds, dropFirstLod = s.dropFirstLod, castShadows = s.shadows };
            list.Add(pl);
            return pl;
        }

        bool InMap(Vector2 p, float margin = 0f) => Mathf.Abs(p.x) < MapHalf - 3f - margin && Mathf.Abs(p.y) < MapHalf - 3f - margin;
        const float Span = MapHalf - 3f;
        float Forest(Vector2 p) => ForestFactor(p.x, p.y);
        float Hill(Vector2 p) => Bowl(p.x, p.y);
        float Bank(Vector2 p) { float w = WaterField(p.x, p.y); return w < 1.2f ? 0f : 1f - Smooth(2f, 10f, w); }
        float GladeAt(Vector2 p) => Glade(p.x, p.y);
        float Cliffy(Vector2 p) => Relief(terrain, p, 2.5f, out _, out _, out _, out _);

        // ── Waterfall rocks: a divider between strands and a big boulder each side of every fall ──
        var rocks = new List<(Vector2 p, float r)>();
        foreach (var f in Falls())
        {
            if (wip && !f.name.StartsWith("Fall B")) continue; // WIP: only the gorge falls are dressed
            var across = new Vector2(f.flow.y, -f.flow.x);
            float drop = f.top - f.bottom;
            for (int i = 0; i < f.strandOffsets.Length - 1; i++)
            {
                float mid = (f.strandOffsets[i] + f.strandWidths[i] * 0.5f + f.strandOffsets[i + 1] - f.strandWidths[i + 1] * 0.5f) * 0.5f;
                var p = f.at + across * mid - f.flow * 0.3f;
                PlaceRock(MediumRocks[1], p, f.bottom - 0.8f, f.top + 0.9f, R() * 360f, 2.6f);
            }
            foreach (float side in new[] { -1f, 1f })
            {
                float off = side < 0 ? f.strandOffsets.Min() - f.strandWidths[Array.IndexOf(f.strandOffsets, f.strandOffsets.Min())] * 0.5f
                                     : f.strandOffsets.Max() + f.strandWidths[Array.IndexOf(f.strandOffsets, f.strandOffsets.Max())] * 0.5f;
                var p = f.at + across * (off + side * 3.2f) - f.flow * 0.6f;
                PlaceRock(drop > 10f ? CliffRocks[2] : CliffRocks[R() < 0.5f ? 0 : 3], p, f.bottom - 1.5f, f.top + 2.5f, R() * 360f, 5.4f);
                var p2 = f.at + across * (off + side * 4.2f) + f.flow * 4f;
                PlaceRock(BigRocks[3], p2, f.bottom - 1f, f.bottom + drop * 0.4f, R() * 360f, 4f);
            }
        }

        // Places a rock so its bounds span roughly yBottom..yTop (world), centred at p; optionally no wider than maxWidth.
        void PlaceRock(string prefab, Vector2 p, float yBottom, float yTop, float yaw, float maxWidth = 0f)
        {
            var b = PrefabBounds(prefab);
            float s = Mathf.Clamp((yTop - yBottom) / Mathf.Max(0.1f, b.size.y), 0.04f, 1.5f);
            if (maxWidth > 0f) s = Mathf.Min(s, maxWidth / Mathf.Max(b.size.x, b.size.z));
            float centreY = (yTop + yBottom) * 0.5f;
            var spec = prefab.Contains("TSI_Cliff")
                ? new Spec { kind = Kind.Solid, lodEnds = new[] { 14f, 45f, 215f }, dropFirstLod = true, shadows = true }
                : new Spec { kind = Kind.Solid, lodEnds = new[] { 12f, 40f, 190f }, shadows = true };
            var rot = Quaternion.Euler(R() * 8f - 4f, yaw, R() * 8f - 4f);
            AddExact(spec, prefab, new Vector3(p.x, centreY - b.center.y * s, p.y), rot, s);
            rocks.Add((p, Mathf.Max(b.size.x, b.size.z) * s * 0.4f));
            trunks.Add((p, Mathf.Max(b.size.x, b.size.z) * s * 0.4f));
        }

        // ── Cliff rocks: wherever the ground drops steeply (tier ledges, gorge walls, the bluff) ──
        int rockCount = 0;
        for (float gz = -Span; gz < Span; gz += 7.5f)
        for (float gx = -Span; gx < Span; gx += 7.5f)
        {
            var p = new Vector2(gx + R() * 7.5f, gz + R() * 7.5f);
            if (!InMap(p, 2f)) continue;
            float range = Relief(terrain, p, 4f, out float min, out float max, out Vector2 down, out Vector2 top);
            if (range < 3.1f) continue;
            if (wip && R() > WipProgress(p) * 1.4f) continue; // WIP: cliff dressing only started near the lookout
            float w = WaterField(p.x, p.y);
            if (w < -1.2f || NearFall(p, 2.5f)) continue;
            if (rocks.Any(r => (r.p - p).sqrMagnitude < 22f)) continue;
            // Far up the rim hills the slopes are just hills: fewer rocks there.
            if (Hill(p) > 0.5f && R() < 0.7f) continue;
            string prefab = range > 6.5f ? CliffRocks[rng.Next(CliffRocks.Length)] : range > 3.6f ? BigRocks[rng.Next(BigRocks.Length)] : MediumRocks[rng.Next(MediumRocks.Length)];
            PlaceRock(prefab, p, min - 0.6f, max + 0.4f + R() * 0.8f, R() * 360f);
            rockCount++;

            // Vines hanging over the lip of the bigger drops.
            // Only over real rock faces (steep just past the lip), or they stand in the open like sticks.
            if (!wip && range > 5f && R() < 0.5f && w > 1f && Steep(top + down * 2f) > 50f)
            {
                var lip = top + down * 0.9f;
                var d3 = new Vector3(down.x, 0f, down.y);
                float ly = Ground(terrain, top.x, top.y) + 0.2f;
                float sc = Mathf.Min(Mathf.Lerp(Vines.scaleMin, Vines.scaleMax, R()), (ly - min - 0.6f) / 3f);
                if (sc > 0.8f)
                    AddExact(Vines, Vines.prefabs[rng.Next(Vines.prefabs.Length)], new Vector3(lip.x, ly, lip.y), Quaternion.LookRotation(d3) * Quaternion.Euler(0, R() * 30f - 15f, 0), sc);
            }
        }
        Debug.Log($"[OuterGardenV2] {rockCount} cliff rocks.");

        // ── River boulders in the shallows and the pools ─────────────────────────────────────────
        for (float gz = -PlayHalf; gz < PlayHalf; gz += 4.5f)
        for (float gx = -PlayHalf; gx < PlayHalf; gx += 4.5f)
        {
            var p = new Vector2(gx + R() * 4.5f, gz + R() * 4.5f);
            float w = WaterField(p.x, p.y);
            if (w < -3.5f || w > 0.8f || R() > 0.3f || NearFall(p, 1.5f) || (wip && R() > WipProgress(p))) continue;
            Add(RiverRocks, p);
        }
        // A few big round boulders out in the lower pool (the reference's mid-river stones).
        foreach (var o in new[] { new Vector2(4f, -6f), new Vector2(-10f, -16f), new Vector2(-2f, -20f), new Vector2(6f, -14f) })
            PlaceRock(MediumRocks[rng.Next(MediumRocks.Length)], Pool + o * 0.6f + new Vector2(4f, 6f), -1.2f, 0.9f + R() * 0.7f, R() * 360f);

        // ── Giant trees: two framing the lookout's view, more as landmarks on the plateaus ──────
        var giants = new List<Placement>();
        // The first two frame the lookout's view (left and right edges, like the reference's foreground trees).
        var giantSpots = new List<Vector2> { new Vector2(-6f, -37f), new Vector2(26f, -36f), new Vector2(-58f, -4f), new Vector2(46f, 26f), new Vector2(-40f, 84f), new Vector2(58f, 92f), new Vector2(78f, -24f), new Vector2(-84f, -62f), new Vector2(30f, 70f) };
        // More emergent giants over the forest (a rainforest's tall layer).
        if (!wip) giantSpots.AddRange(new[] { new Vector2(-72f, 42f), new Vector2(72f, 58f), new Vector2(-22f, 100f), new Vector2(94f, 12f), new Vector2(-96f, -22f), new Vector2(52f, -64f), new Vector2(-34f, -84f), new Vector2(96f, 94f), new Vector2(-98f, 96f), new Vector2(-62f, -96f), new Vector2(90f, -86f), new Vector2(-88f, 62f) });
        foreach (var g in giantSpots)
        {
            if (WaterField(g.x, g.y) < 10f || Cliffy(g) > 3.5f) continue;
            if (wip && g.y > -20f) continue; // WIP: only the two framing giants by the lookout are in
            // The added emergent giants stand back in the forest: their heavy mid LOD hands over to the card sooner.
            var pl = Add(giantSpots.IndexOf(g) < 9 ? Giant : GiantBackForest, g);
            giants.Add(pl);
            trunks.Add((g, 9f));
            Add(BigRoots, g + new Vector2(R() - 0.5f, R() - 0.5f) * 2f);
        }

        // ── Banyans: broad crowns on twisted trunks, prop roots and curtains of aerial roots ─────
        void Banyan(Vector2 c, float size)
        {
            float gy = Ground(terrain, c.x, c.y);
            float yaw = R() * 360f;
            Quaternion Yaw(float extra) => Quaternion.Euler(0f, yaw + extra, 0f);
            Vector3 At(Vector2 local, float dy) { var w = c + (Vector2)(Quaternion.Euler(0f, 0f, -yaw) * local); return new Vector3(w.x, Ground(terrain, w.x, w.y) + dy, w.y); }
            // A wide crown: the main giant crown plus two smaller ones beside it, trunks hidden in the big trunk.
            AddExact(BanyanCrown, BanyanCrown.prefabs[0], new Vector3(c.x, gy - 3f * size, c.y), Yaw(0f), 0.3f * size);
            AddExact(BanyanCrown, BanyanCrown.prefabs[1], At(new Vector2(5f, 3f) * size, -4.5f * size), Yaw(140f), 0.27f * size);
            if (R() < 0.5f) AddExact(BanyanCrown, BanyanCrown.prefabs[R() < 0.5f ? 0 : 1], At(new Vector2(-5f, -2.5f) * size, -5f * size), Yaw(260f), 0.25f * size);
            AddExact(BanyanTrunk, BanyanTrunk.prefabs[0], new Vector3(c.x, gy - 0.3f, c.y), Yaw(30f), 0.55f * size);
            // Prop roots: thin twisted trunks under the crown's edge.
            int props = 5 + rng.Next(2);
            for (int i = 0; i < props; i++)
            {
                float a = (i + R() * 0.4f) / props * 360f;
                var local = (Vector2)(Quaternion.Euler(0f, 0f, a) * Vector2.up) * (6.5f + R() * 2.5f) * size;
                var p = At(local, -0.2f);
                if (WaterField(p.x, p.z) < 1f) continue;
                AddExact(PropRoot, PropRoot.prefabs[0], p, Quaternion.Euler(0f, R() * 360f, 0f), (0.17f + R() * 0.08f) * size);
            }
            // Aerial roots: vines from under the crown, stopping just above the ground.
            // They start up inside the leaves, so the vine models' hooked tops are hidden in the crown.
            float top = gy + 16.5f * size;
            for (int i = 0; i < 10; i++)
            {
                float a = R() * 360f;
                var local = (Vector2)(Quaternion.Euler(0f, 0f, a) * Vector2.up) * (3f + R() * 5.5f) * size;
                var w = c + (Vector2)(Quaternion.Euler(0f, 0f, -yaw) * local);
                float room = top - Ground(terrain, w.x, w.y) - 0.4f;
                float sc = Mathf.Min((4.2f + R() * 0.9f) * size, room / 3f);
                if (sc < 1.5f) continue;
                AddExact(AerialRoots, AerialRoots.prefabs[rng.Next(AerialRoots.prefabs.Length)], new Vector3(w.x, top, w.y), Quaternion.Euler(0f, a, 0f), sc);
            }
            trunks.Add((c, 11f * size));
        }
        if (!wip)
        {
            var banyans = new List<Vector2>();
            // One where the lookout sees it across the lower pool's west bank, the rest found on level forest ground.
            var heroBanyans = new[] { new Vector2(-30f, -30f), new Vector2(34f, 8f) };
            var candidates = heroBanyans.Concat(Enumerable.Range(0, 900).Select(_ => new Vector2((R() * 2f - 1f) * (PlayHalf - 12f), (R() * 2f - 1f) * (PlayHalf - 12f)))).ToList();
            foreach (var c in candidates)
            {
                if (banyans.Count >= 8) break;
                if (WaterField(c.x, c.y) < 9f || Cliffy(c) > 2.2f || Steep(c) > 18f || Hill(c) > 0.45f || ViewCorridor(c.x, c.y) > 0.2f) continue;
                if ((c - PlayerStart).sqrMagnitude < 22f * 22f || !FreeOfTrunks(c, 10f) || banyans.Any(b => (b - c).sqrMagnitude < 38f * 38f)) continue;
                Banyan(c, 0.9f + R() * 0.25f);
                banyans.Add(c);
            }
            Debug.Log($"[OuterGardenV2] {banyans.Count} banyans.");
        }

        // ── Forest ────────────────────────────────────────────────────────────────────────────
        LeafVariant Variant(Vector2 p)
        {
            float n = Noise(p.x, p.y, 24f, 77.7f, 13.3f);
            if (wip) return null; // colour pass not done yet
            if (R() < 0.03f) return LeafVariants[1];
            if (n > 0.7f && n < 0.76f) return LeafVariants[1];
            if (n > 0.76f && n < 0.79f) return LeafVariants[0];
            return null;
        }
        var bigTrees = new List<Placement>();
        void Trees(Spec s, float spacing, float keepOut, Func<Vector2, float> density, float minWater, float maxCliff)
        {
            for (float gz = -Span; gz < Span; gz += spacing)
            for (float gx = -Span; gx < Span; gx += spacing)
            {
                var p = new Vector2(gx + R() * spacing, gz + R() * spacing);
                if (!InMap(p, 1f)) continue;
                float d = density(p) * (1f - ViewCorridor(p.x, p.y));
                bool real = R() < d * WipProgress(p);
                // WIP: past the finished area, some of the big trees stand in as grey blockout shapes.
                bool placeholder = !real && WipBlockoutZone(p) && (s == Large || s == Medium) && R() < d * 0.55f;
                if (!real && !placeholder) continue;
                if (WaterField(p.x, p.y) < minWater) continue;
                if (!FreeOfTrunks(p, keepOut)) continue;
                if (Cliffy(p) > maxCliff) continue;
                if ((p - PlayerStart).sqrMagnitude < (keepOut + 5f) * (keepOut + 5f)) continue;
                if (placeholder)
                {
                    Add(WipPlaceholder, p, -1f, 0.8f + R() * 0.5f, WipPlaceholderPath(s == Large ? 0 : 1));
                    trunks.Add((p, keepOut));
                    continue;
                }
                var pl = Add(s, p);
                if (s == Large || s == Medium || s == Small) pl.variant = Variant(p);
                if (s == Large) bigTrees.Add(pl);
                trunks.Add((p, keepOut));
            }
        }
        // Denser big-tree layer than the first V2 (the user wanted more big rainforest trees); WIP keeps the old one.
        if (wip) Trees(Large, 14f, 6f, p => Forest(p) * 0.75f + Hill(p) * 0.5f, 5f, 2.2f);
        else Trees(Large, 12.5f, 5.5f, p => Forest(p) * 0.9f + Hill(p) * 0.55f, 5f, 2.2f);
        Trees(Medium, 9.5f, 4f, p => Forest(p) * 0.8f + Hill(p) * 0.95f, 3.5f, 2.0f);
        Trees(Small, 7f, 3f, p => Forest(p) * 0.4f + Bank(p) * 0.25f + Hill(p) * 0.85f, 2.5f, 1.8f);
        Trees(TreeFern, 5f, 2.2f, p => (Bank(p) * 1.0f + Forest(p) * 0.35f + GroveFactor(p.x, p.y) * 0.3f) * (1f - Hill(p) * 0.7f), 1.6f, 1.6f);
        if (!wip)
        {
            // The rim slopes the player can reach: real trees there too (the slope test above keeps most off them).
            // Past PlayHalf + 6 the forest wall of tree cards takes over (BuildForestWall).
            float RimBand(Vector2 p) => Mathf.Max(Mathf.Abs(p.x), Mathf.Abs(p.y)) < PlayHalf + 6f ? Hill(p) : 0f;
            Trees(Large, 13f, 5.5f, p => RimBand(p) * 0.8f, 5f, 7f);
            Trees(Medium, 9f, 4f, p => RimBand(p) * 0.85f, 3.5f, 7f);
        }

        // A few red-pink blossom trees (the reference's warm-coloured canopies).
        foreach (var s in new[] { new Vector2(20f, -24f), new Vector2(-40f, -40f), new Vector2(24f, 44f), new Vector2(-30f, 58f), new Vector2(-14f, 24f), new Vector2(54f, -6f) })
        {
            if (wip) break; // WIP: hero details not placed yet (blossom trees, vines, crystals, runes, glowing grove)
            if (WaterField(s.x, s.y) < 3f || !FreeOfTrunks(s, 3f) || Cliffy(s) > 2f) continue;
            Add(BlossomTrees, s);
            trunks.Add((s, 3.5f));
        }

        // ── Vines hanging from the giants and big trees (found by casting up into each tree) ────
        if (!wip) HangVines(giants.Select(g => (g, 12)).Concat(bigTrees.Where(t => R() < 0.6f).Select(t => (t, 4))), terrain, rng, list);

        // ── Glowing crystals: clusters on the ledges by the water, one colour each ─────────────
        void Cluster(Vector2 c, Glow g, int count, bool big = true)
        {
            if (wip || WaterField(c.x, c.y) < 0.6f) return;
            float baseY = Ground(terrain, c.x, c.y);
            if (big)
            {
                var pl = Add(BigCrystals, c);
                pl.glow = g;
            }
            for (int i = 0; i < count; i++)
            {
                var q = c + new Vector2(R() - 0.5f, R() - 0.5f) * 3.2f;
                if (WaterField(q.x, q.y) < 0.3f) continue;
                var pl = Add(SmallCrystals, q);
                pl.glow = R() < 0.15f ? Glows[rng.Next(Glows.Length)] : g;
            }
            glows.Add(new GlowSpot { position = new Vector3(c.x, baseY + 1.1f, c.y), colour = g.emission, size = big ? 4.2f : 2.8f });
            trunks.Add((c, 1.5f));
        }
        Glow G(string n) => Glows.First(x => x.name == n);
        var heroClusters = new (Vector2, string, int, bool)[]
        {
            (new Vector2(13f, -9f), "Pink", 5, true), (new Vector2(15f, -17f), "Green", 4, true), (new Vector2(11f, -1f), "Blue", 4, false),
            (new Vector2(8.5f, 10f), "Violet", 4, true), (new Vector2(-8f, 9f), "Cyan", 3, false), (new Vector2(-27f, 2f), "Pink", 4, true),
            (new Vector2(-20f, -20f), "Gold", 3, false), (new Vector2(12f, 30f), "Blue", 4, true), (new Vector2(-12f, 44f), "Green", 4, true),
            (new Vector2(13f, 66f), "Violet", 4, true), (new Vector2(-7f, 67f), "Pink", 3, false), (new Vector2(16f, -38f), "Cyan", 3, false),
            (new Vector2(-4f, -36f), "Violet", 3, true), (new Vector2(-50f, 22f), "Cyan", 5, true), (new Vector2(-60f, 14f), "Violet", 3, false),
            (new Vector2(-38f, 16f), "Gold", 3, false), (new Vector2(9f, 92f), "Cyan", 4, true), (new Vector2(28f, -6f), "Green", 3, false),
        };
        foreach (var (p, g, n, big) in heroClusters) Cluster(p, G(g), n, big);
        // More along the banks, scattered.
        for (int i = 0, made = 0; i < 400 && made < 22; i++)
        {
            var p = new Vector2((R() * 2f - 1f) * PlayHalf, (R() * 2f - 1f) * PlayHalf);
            float w = WaterField(p.x, p.y);
            if (w < 1.5f || w > 7f || !FreeOfTrunks(p, 2f) || Cliffy(p) > 2.5f || NearFall(p, 2f)) continue;
            Cluster(p, Glows[rng.Next(Glows.Length)], 2 + rng.Next(3), R() < 0.4f);
            made++;
        }
        // And more out in the forest, away from the water, so the glow carries through the whole valley.
        for (int i = 0, made = 0; !wip && i < 900 && made < 30; i++)
        {
            var p = new Vector2((R() * 2f - 1f) * (PlayHalf - 6f), (R() * 2f - 1f) * (PlayHalf - 6f));
            float w = WaterField(p.x, p.y);
            if (w < 7f || Hill(p) > 0.5f || !FreeOfTrunks(p, 2.5f) || Cliffy(p) > 2.2f || Steep(p) > 28f) continue;
            if (glows.Any(s => (new Vector2(s.position.x, s.position.z) - p).sqrMagnitude < 12f * 12f)) continue;
            Cluster(p, Glows[rng.Next(Glows.Length)], 2 + rng.Next(3), R() < 0.5f);
            made++;
        }

        // ── Golden rune stones ─────────────────────────────────────────────────────────────────
        var runeSpots = new List<(Vector2 p, Vector2 face)>();
        void Rune(Vector2 p, Vector2 faceTowards, int variant)
        {
            if (wip || WaterField(p.x, p.y) < 0.8f) return;
            runeSpots.Add((p, faceTowards));
            var d = faceTowards - p;
            float yaw = Mathf.Atan2(d.x, d.y) * Mathf.Rad2Deg + (R() * 16f - 8f);
            var pl = Add(RuneTablets, p, yaw, 1f + R() * 0.25f, RuneTabletPath(variant));
            pl.rotation = pl.rotation * Quaternion.Euler(R() * 6f - 3f, 0f, R() * 6f - 3f); // a little askew, ancient
            glows.Add(new GlowSpot { position = pl.position + Vector3.up * 1.2f + (Quaternion.Euler(0, yaw, 0) * Vector3.forward) * 0.5f, colour = new Color(2.4f, 1.6f, 0.4f), size = 3.2f });
            trunks.Add((p, 1.2f));
        }
        Rune(new Vector2(16f, -12f), PlayerStart, 0);
        Rune(new Vector2(-25f, 6f), Pool, 1);
        Rune(new Vector2(-11f, 12f), new Vector2(2f, 0f), 0);
        Rune(new Vector2(14f, 12f), new Vector2(0f, 0f), 1);
        Rune(new Vector2(11f, 72f), new Vector2(4f, 50f), 0);
        Rune(new Vector2(3f, -42f), new Vector2(0f, 0f), 1);
        Rune(new Vector2(-44f, 20f), Grove, 0);
        Rune(new Vector2(20f, 36f), new Vector2(2f, 30f), 1);

        // ── Glowing mushroom grove on the west bluff ───────────────────────────────────────────
        for (int i = 0; i < (wip ? 0 : 7); i++)
        {
            float a = i / 7f * Mathf.PI * 2f + R() * 0.5f;
            var p = Grove + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (4f + R() * 6f);
            if (WaterField(p.x, p.y) < 2f || !FreeOfTrunks(p, 2.5f) || Cliffy(p) > 2f) continue;
            Add(BigShrooms, p);
            trunks.Add((p, 2.5f));
        }
        // Small glowing mushroom patches through the forest floor (the pack's mushrooms have glowing caps).
        for (int i = 0, made = 0; !wip && i < 900 && made < 16; i++)
        {
            var c = new Vector2((R() * 2f - 1f) * (PlayHalf - 6f), (R() * 2f - 1f) * (PlayHalf - 6f));
            if (Forest(c) < 0.35f || WaterField(c.x, c.y) < 3f || Hill(c) > 0.5f || Cliffy(c) > 1.8f || Steep(c) > 26f || !FreeOfTrunks(c, 2.5f)) continue;
            if (glows.Any(s => (new Vector2(s.position.x, s.position.z) - c).sqrMagnitude < 10f * 10f)) continue;
            int big = 1 + rng.Next(2);
            for (int k = 0; k < big; k++)
            {
                var q = c + new Vector2(R() - 0.5f, R() - 0.5f) * 2.5f;
                if (!FreeOfTrunks(q, 1.5f)) continue;
                Add(BigShrooms, q, -1f, 0.3f + R() * 0.2f);
                trunks.Add((q, 1.6f));
            }
            for (int k = 0; k < 5; k++) Add(SmallShrooms, c + new Vector2(R() - 0.5f, R() - 0.5f) * 5f);
            glows.Add(new GlowSpot { position = new Vector3(c.x, Ground(terrain, c.x, c.y) + 1.2f, c.y), colour = new Color(0.4f, 1.6f, 2.4f), size = 3.4f });
            made++;
        }

        // ── Logs, roots at tree feet, mossy lumps, pebbles on the banks ─────────────────────────
        for (int i = 0; i < 12; i++)
        {
            var p = new Vector2(R() * 2f * PlayHalf - PlayHalf, R() * 2f * PlayHalf - PlayHalf);
            if (WaterField(p.x, p.y) < 3f || Hill(p) > 0.4f || Cliffy(p) > 1.5f || !FreeOfTrunks(p, 4f) || ViewCorridor(p.x, p.y) > 0.3f) continue;
            Add(Logs, p);
            trunks.Add((p, 3f));
        }
        // Roots at the feet of the big trees only (not at rocks or crystals).
        foreach (var t in list.Where(p => p.kind == Kind.Tree && (p.prefab.Contains("Tree_Large") || p.prefab.Contains("Tree_Medium"))).ToList())
        {
            if (R() > 0.3f) continue;
            var c = new Vector2(t.position.x, t.position.z);
            var off = new Vector2(R() - 0.5f, R() - 0.5f).normalized * (t.prefab.Contains("Large") ? 1.6f : 1.1f);
            Add(RootClusters, c + off);
        }
        for (float gz = -PlayHalf; gz < PlayHalf; gz += 7f)
        for (float gx = -PlayHalf; gx < PlayHalf; gx += 7f)
        {
            var p = new Vector2(gx + R() * 7f, gz + R() * 7f);
            if (R() > (Forest(p) * 0.5f + Bank(p) * 0.45f) * WipProgress(p)) continue;
            if (WaterField(p.x, p.y) < 1f || !FreeOfTrunks(p, 1.5f) || Steep(p) > 35f) continue;
            Add(Moss, p);
        }
        for (float gz = -PlayHalf; gz < PlayHalf; gz += 2.5f)
        for (float gx = -PlayHalf; gx < PlayHalf; gx += 2.5f)
        {
            var p = new Vector2(gx + R() * 2.5f, gz + R() * 2.5f);
            float w = WaterField(p.x, p.y);
            if (w < -0.3f || w > 1.6f || R() > 0.3f * WipProgress(p) || Steep(p) > 40f) continue;
            Add(Pebbles, p);
        }

        // ── Ground cover: one pick per cell, weighted by zone ──────────────────────────────────
        Tint TintFor(Vector2 p)
        {
            // Mostly green; colour comes in small patches, crimson most often (like the reference's red bromeliads).
            float n = Noise(p.x, p.y, 9f, 31.1f, 5.7f);
            if (R() < 0.62f) return null;
            if (n < 0.45f) return Tints[0];
            if (n < 0.58f) return Tints[1];
            if (n < 0.7f) return Tints[2];
            return R() < 0.5f ? Tints[3] : Tints[0];
        }
        var table = new (Spec spec, Func<Vector2, float> weight)[]
        {
            (Grass,          p => 1.4f * GladeAt(p) + 0.25f * Bank(p) + 0.12f * Forest(p)),
            (JungleFlowers,  p => 0.25f * GladeAt(p) + 0.2f * Bank(p) + 0.04f * Forest(p)),
            (FlowerBushes,   p => 0.03f * Bank(p) + 0.02f * Forest(p) + 0.03f * GladeAt(p)),
            (TropicalPlants, p => 0.3f * GladeAt(p) + 0.9f * Bank(p) + 0.6f * Forest(p)),
            (Bushes,         p => 0.2f * Forest(p) + 0.15f * GladeAt(p)),
            (Ferns,          p => 1.3f * Forest(p) + 1.0f * Bank(p) + 0.35f * GladeAt(p)),
            // V2 puts the fiddleheads in beside the ferns and plants instead (below); WIP keeps them scattered.
            (Koru,           p => wip ? 0.16f * Forest(p) + 0.12f * Bank(p) : 0f),
            (Undergrowth,    p => 1.5f * Forest(p) + 0.5f * Bank(p)),
            (LeafLitter,     p => 0.6f * Forest(p)),
            (SmallShrooms,   p => 0.06f * Forest(p) + 1.4f * GroveFactor(p.x, p.y)),
        };

        void CoverPass(float spacing, float emptyWeight, Func<Vector2, bool> where, (Spec, Func<Vector2, float>)[] items)
        {
            var weights = new float[items.Length];
            float reach = PlayHalf + 18f;
            for (float gz = -reach; gz < reach; gz += spacing)
            for (float gx = -reach; gx < reach; gx += spacing)
            {
                var p = new Vector2(gx + R() * spacing, gz + R() * spacing);
                if (!InMap(p) || Bowl(p.x, p.y) > 0.9f) continue;
                if (WaterField(p.x, p.y) < 0.4f) continue;
                if (Steep(p) > 42f) continue;
                if (!where(p)) continue;
                // WIP: ground cover laid in around the lookout first, sparse beyond.
                if (wip && R() > WipProgress(p) * WipProgress(p)) continue;
                float total = emptyWeight + Hill(p) * 2.5f;
                for (int i = 0; i < items.Length; i++) { weights[i] = Mathf.Max(0f, items[i].Item2(p)); total += weights[i]; }
                float pick = R() * total;
                for (int i = 0; i < items.Length; i++)
                {
                    pick -= weights[i];
                    if (pick < 0f)
                    {
                        if (items[i].Item1.kind == Kind.Cover && !FreeOfTrunks(p, 0.4f)) break;
                        if (wip && (items[i].Item1 == JungleFlowers || items[i].Item1 == FlowerBushes)) break; // flower pass not done yet
                        var pl = Add(items[i].Item1, p);
                        if (items[i].Item1 == TropicalPlants && !wip) pl.tint = TintFor(p);
                        break;
                    }
                }
            }
        }
        CoverPass(1.3f, 0.3f, p => true, table);
        // Lush banks: ferns, bromeliads and flowers crowding the water's edge (the reference's foreground).
        CoverPass(1.0f, 0.7f, p => Bank(p) > 0.3f, new (Spec, Func<Vector2, float>)[]
        {
            (TropicalPlants, p => 0.9f),
            (Ferns, p => 1.2f),
            (Undergrowth, p => 0.5f),
            (JungleFlowers, p => 0.25f),
            (FlowerBushes, p => 0.03f),
        });
        // Fiddlehead ferns (koru) unfurling out of the fern and plant clumps, never on their own.
        if (!wip)
        {
            var hosts = new HashSet<string>(Ferns.prefabs.Concat(TropicalPlants.prefabs).Concat(Undergrowth.prefabs));
            foreach (var host in list.Where(p => hosts.Contains(p.prefab)).ToList())
            {
                if (R() > 0.12f) continue;
                int n = 1 + rng.Next(3);
                for (int k = 0; k < n; k++)
                {
                    float a = R() * Mathf.PI * 2f, d = (0.15f + R() * 0.35f) * host.scale;
                    Add(Koru, new Vector2(host.position.x + Mathf.Cos(a) * d, host.position.z + Mathf.Sin(a) * d), -1f, 0.8f + R() * 0.5f);
                }
            }
        }

        // ── More glow (the user asked for more glowing things). Placed last, so everything above keeps
        // exactly the layout it had. All of it is instanced emissive geometry plus halo points in the one
        // halo particle system: no extra lights and almost no extra draws. ──────────────────────────────
        if (!wip)
        {
            // More glowing mushroom patches on the forest floor (now with the pack's blue glowing variants).
            for (int i = 0, made = 0; i < 1500 && made < 14; i++)
            {
                var c = new Vector2((R() * 2f - 1f) * (PlayHalf - 6f), (R() * 2f - 1f) * (PlayHalf - 6f));
                if (Forest(c) < 0.25f || WaterField(c.x, c.y) < 3f || Hill(c) > 0.6f || Cliffy(c) > 1.8f || Steep(c) > 26f || !FreeOfTrunks(c, 2.5f)) continue;
                if (glows.Any(s => (new Vector2(s.position.x, s.position.z) - c).sqrMagnitude < 9f * 9f)) continue;
                if (R() < 0.6f)
                {
                    var q = c + new Vector2(R() - 0.5f, R() - 0.5f) * 2f;
                    if (FreeOfTrunks(q, 1.5f)) { Add(BigShrooms, q, -1f, 0.3f + R() * 0.25f); trunks.Add((q, 1.6f)); }
                }
                for (int k = 0; k < 6; k++) Add(SmallShrooms, c + new Vector2(R() - 0.5f, R() - 0.5f) * 5f);
                glows.Add(new GlowSpot { position = new Vector3(c.x, Ground(terrain, c.x, c.y) + 1.1f, c.y), colour = R() < 0.5f ? new Color(0.4f, 1.6f, 2.4f) : new Color(0.5f, 0.9f, 2.6f), size = 3.4f });
                made++;
            }

            // More crystal clusters: along the banks, then out in the forest.
            for (int i = 0, made = 0; i < 800 && made < 10; i++)
            {
                var p = new Vector2((R() * 2f - 1f) * PlayHalf, (R() * 2f - 1f) * PlayHalf);
                float w = WaterField(p.x, p.y);
                if (w < 1.5f || w > 7f || !FreeOfTrunks(p, 2f) || Cliffy(p) > 2.5f || NearFall(p, 2f)) continue;
                if (glows.Any(s => (new Vector2(s.position.x, s.position.z) - p).sqrMagnitude < 8f * 8f)) continue;
                Cluster(p, Glows[rng.Next(Glows.Length)], 2 + rng.Next(3), R() < 0.45f);
                made++;
            }
            for (int i = 0, made = 0; i < 1500 && made < 12; i++)
            {
                var p = new Vector2((R() * 2f - 1f) * (PlayHalf - 6f), (R() * 2f - 1f) * (PlayHalf - 6f));
                float w = WaterField(p.x, p.y);
                if (w < 7f || Hill(p) > 0.5f || !FreeOfTrunks(p, 2.5f) || Cliffy(p) > 2.2f || Steep(p) > 28f) continue;
                if (glows.Any(s => (new Vector2(s.position.x, s.position.z) - p).sqrMagnitude < 11f * 11f)) continue;
                Cluster(p, Glows[rng.Next(Glows.Length)], 2 + rng.Next(3), R() < 0.5f);
                made++;
            }

            // Fairy lanterns: one beside each rune stone, a few round the lookout, more along the banks.
            var lanterns = new List<Vector2>();
            Glow[] lanternGlows = { G("Gold"), G("Gold"), G("Gold"), G("Violet"), G("Cyan"), G("Pink") };
            var why = new int[6];
            var tallCover = new HashSet<string>(Ferns.prefabs.Concat(TropicalPlants.prefabs).Concat(Undergrowth.prefabs)
                .Concat(Bushes.prefabs).Concat(FlowerBushes.prefabs).Concat(Koru.prefabs));
            bool Lantern(Vector2 p, Glow g)
            {
                if (WaterField(p.x, p.y) < 1.2f) { why[0]++; return false; }
                if (Cliffy(p) > 2.5f || Steep(p) > 34f) { why[1]++; return false; }
                if (!FreeOfTrunks(p, 0.3f)) { why[2]++; return false; }
                if (NearFall(p, 1f)) { why[3]++; return false; }
                if (lanterns.Any(l => (l - p).sqrMagnitude < 5f * 5f)) { why[4]++; return false; }
                float s = 1.9f + R() * 0.35f;
                // The ground cover went in first: clear the tall plants (ferns, bromeliads, bushes) from the
                // lantern's foot so they don't bury it. Grass and flowers stay.
                list.RemoveAll(o => o.kind == Kind.Cover && o.glow == null && tallCover.Contains(o.prefab) &&
                                    (new Vector2(o.position.x, o.position.z) - p).sqrMagnitude < 2.2f * 2.2f);
                var stand = Add(LanternStands, p, R() * 360f, s);
                // The lantern's ring hangs from the end of the stand's top curl (stand-local (-0.22, 0.79, 0)).
                Vector3 hook = stand.position + stand.rotation * (new Vector3(-0.22f, 0.79f, 0f) * s);
                var lamp = AddExact(LanternGlass, LanternGlass.prefabs[0], hook, Quaternion.Euler(0f, R() * 360f, 0f), s * 1.3f);
                lamp.glow = g;
                glows.Add(new GlowSpot { position = hook + Vector3.down * (0.09f * s), colour = g.emission, size = 2.4f });
                trunks.Add((p, 0.6f));
                lanterns.Add(p);
                return true;
            }
            foreach (var (p, face) in runeSpots)
            {
                var d = (face - p).normalized;
                var side = new Vector2(-d.y, d.x) * (R() < 0.5f ? 1f : -1f);
                if (!Lantern(p + side * 1.9f + d * 0.4f, G("Gold"))) Lantern(p - side * 1.9f + d * 0.4f, G("Gold"));
            }
            foreach (float deg in new[] { 55f, 90f, 125f, 200f })
            {
                var dir = new Vector2(Mathf.Cos(deg * Mathf.Deg2Rad), Mathf.Sin(deg * Mathf.Deg2Rad));
                Lantern(Lookout + dir * (LookoutRadius - 3.5f), G("Gold"));
            }
            for (int i = 0, made = 0; i < 1500 && made < 14; i++)
            {
                var p = new Vector2((R() * 2f - 1f) * (PlayHalf - 4f), (R() * 2f - 1f) * (PlayHalf - 4f));
                float w = WaterField(p.x, p.y);
                if (w < 1.5f || w > 7f || Hill(p) > 0.6f) continue;
                if (lanterns.Any(l => (l - p).sqrMagnitude < 14f * 14f)) continue;
                if (Lantern(p, lanternGlows[rng.Next(lanternGlows.Length)])) made++;
            }
            Debug.Log($"[OuterGardenV2] More glow: {lanterns.Count} fairy lanterns (rejected: water {why[0]}, steep {why[1]}, trunks {why[2]}, falls {why[3]}, spacing {why[4]}), {glows.Count} glow halos in all");
        }
        return list;
    }

    /// <summary>
    /// Hangs vines under the canopy of each tree: one probe copy of each tree model (with mesh colliders) is
    /// raycast from below in the tree's own space, so every vine hangs from a real branch or leaf mass.
    /// </summary>
    private static void HangVines(IEnumerable<(Placement tree, int count)> trees, Terrain terrain, System.Random rng, List<Placement> list)
    {
        float R() => (float)rng.NextDouble();
        var probes = new Dictionary<string, GameObject>();
        var holder = new GameObject("__VineProbes");
        holder.transform.position = new Vector3(0f, -5000f, 0f);
        int made = 0;
        try
        {
            foreach (var (tree, count) in trees.ToList())
            {
                if (!probes.TryGetValue(tree.prefab, out var probe))
                {
                    var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(tree.prefab);
                    if (prefab == null) continue;
                    probe = (GameObject)PrefabUtility.InstantiatePrefab(prefab, holder.transform);
                    PrefabUtility.UnpackPrefabInstance(probe, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                    probe.transform.localPosition = Vector3.zero; probe.transform.localRotation = Quaternion.identity; probe.transform.localScale = Vector3.one;
                    foreach (var c in probe.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(c);
                    // LOD1 (branches + leaf masses); not the impostor card.
                    var lg = probe.GetComponent<LODGroup>();
                    IEnumerable<Renderer> rends = lg ? lg.GetLODs()[Mathf.Min(1, lg.lodCount - 2)].renderers : probe.GetComponentsInChildren<Renderer>();
                    foreach (var r in rends.Where(r => r))
                    {
                        var mf = r.GetComponent<MeshFilter>();
                        if (mf && mf.sharedMesh) r.gameObject.AddComponent<MeshCollider>().sharedMesh = mf.sharedMesh;
                    }
                    probes[tree.prefab] = probe;
                }
                Physics.SyncTransforms();
                var bounds = probe.GetComponentsInChildren<Renderer>().Select(r => r.bounds).Aggregate((a, b) => { a.Encapsulate(b); return a; });
                float crown = Mathf.Max(bounds.extents.x, bounds.extents.z);
                Vector3 local0 = probe.transform.position;
                for (int i = 0; i < count; i++)
                {
                    float a = R() * Mathf.PI * 2f, rad = Mathf.Lerp(0.2f, 0.75f, R()) * crown;
                    var origin = local0 + new Vector3(Mathf.Cos(a) * rad, 3f, Mathf.Sin(a) * rad);
                    var hits = Physics.RaycastAll(origin, Vector3.up, 150f).Where(h => h.collider.transform.IsChildOf(probe.transform)).OrderBy(h => h.distance).ToArray();
                    if (hits.Length == 0) continue;
                    var localHit = hits[0].point - local0; // tree space at scale 1
                    var world = tree.position + tree.rotation * (localHit * tree.scale);
                    float ground = Ground(terrain, world.x, world.z);
                    float room = world.y - ground - 1.8f; // keep the vine's end above head height
                    if (room < 2.5f) continue;
                    float sc = Mathf.Min(Mathf.Lerp(Vines.scaleMin, Vines.scaleMax, R()) * 1.2f, room / 3f);
                    list.Add(new Placement
                    {
                        prefab = Vines.prefabs[rng.Next(Vines.prefabs.Length)],
                        position = world + Vector3.up * 0.3f,
                        rotation = Quaternion.Euler(0f, R() * 360f, 0f),
                        scale = sc,
                        kind = Kind.Cover,
                        lodEnds = Vines.lodEnds,
                    });
                    made++;
                }
            }
        }
        finally { Object.DestroyImmediate(holder); }
        Debug.Log($"[OuterGardenV2] {made} vines hung from trees.");
    }

    private static readonly Dictionary<string, Bounds> boundsCache = new Dictionary<string, Bounds>();

    /// <summary>Bounds of a prefab's LOD0 at scale 1, in its own space.</summary>
    private static Bounds PrefabBounds(string path)
    {
        if (boundsCache.TryGetValue(path, out var b)) return b;
        var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        b = new Bounds(Vector3.zero, Vector3.one);
        if (go)
        {
            var lg = go.GetComponent<LODGroup>();
            var rends = (lg ? lg.GetLODs()[0].renderers : go.GetComponentsInChildren<Renderer>()).Where(r => r).ToArray();
            if (rends.Length > 0) { b = rends[0].bounds; foreach (var r in rends.Skip(1)) b.Encapsulate(r.bounds); }
        }
        boundsCache[path] = b;
        return b;
    }

    // ==========================================================================================
    // Bake
    // ==========================================================================================

    private static void BakeDressing(List<Placement> plan, Transform root, string dataName = "Outer Garden V2 Scenery", string drawerName = "Scenery (GPU Instanced)",
                                     float cellSize = 8f, int ownCellClass = 4, bool colliders = true, Action<InstancedSceneryRenderer> setup = null)
    {
        var staging = new GameObject("__V2Staging").transform;
        Transform solidColliders = null;
        if (colliders)
        {
            solidColliders = new GameObject("Colliders").transform;
            solidColliders.SetParent(root, false);
        }
        var prefabCache = new Dictionary<string, GameObject>();
        int missing = 0;
        try
        {
            // The ToonScapes rocks' lightest LOD is still ~6k triangles: a simplified copy (Unity Mesh LOD) is
            // used in the far slot, where most of the cliff faces are seen from.
            var rockMeshes = plan.Select(p => p.prefab).Distinct().Where(p => p.Contains("/ToonScapes/") && p.Contains("/Rocks/"))
                .SelectMany(LastLodMeshes).Where(m => m && Enumerable.Range(0, m.subMeshCount).Sum(s => (long)m.GetIndexCount(s)) / 3 > 900).Distinct().ToList();
            var farRock = rockMeshes.Count > 0
                ? InstancedSceneryBaker.SimplifiedMeshes(rockMeshes, 0.3f, 400, Art + "/Meshes/Simplified Rocks")
                : new Dictionary<Mesh, Mesh>();
            Mesh FarMesh(Mesh m) => m != null && farRock.TryGetValue(m, out var f) && f != null ? f : m;

            var collector = new InstancedSceneryBaker.Collector { OwnCellClass = ownCellClass, CellSize = cellSize };
            int i = 0;
            foreach (var pl in plan)
            {
                if (++i % 500 == 0) EditorUtility.DisplayProgressBar("Outer Garden V2", $"Baking {i}/{plan.Count}", 0.45f + 0.35f * i / plan.Count);
                if (!prefabCache.TryGetValue(pl.prefab, out var prefab))
                {
                    prefab = AssetDatabase.LoadAssetAtPath<GameObject>(pl.prefab);
                    prefabCache[pl.prefab] = prefab;
                    if (prefab == null) Debug.LogWarning("[OuterGardenV2] Missing prefab " + pl.prefab);
                }
                if (prefab == null) { missing++; continue; }

                var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, staging);
                PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                go.transform.SetPositionAndRotation(pl.position, pl.rotation);
                go.transform.localScale = Vector3.one * pl.scale;

                foreach (var ps in go.GetComponentsInChildren<ParticleSystem>(true)) Object.DestroyImmediate(ps.gameObject);
                foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true)) Object.DestroyImmediate(mb);

                foreach (var r in go.GetComponentsInChildren<MeshRenderer>(true))
                {
                    var mats = r.sharedMaterials;
                    if (pl.variant != null) mats = mats.Select(m => VariantSource(m, pl.variant)).ToArray();
                    mats = mats.Select(MobileMaterial).ToArray();
                    if (pl.variant != null) mats = mats.Select(m => m && m.name.EndsWith("_Card") ? CardVariant(m, pl.variant) : m).ToArray();
                    if (pl.tint != null) mats = mats.Select(m => TintVariant(m, pl.tint)).ToArray();
                    if (pl.glow != null) mats = mats.Select(m => GlowVariant(m, pl.glow)).ToArray();
                    var mf = r.GetComponent<MeshFilter>();
                    if (mf && mf.sharedMesh) mats = mats.Select(m => WithCanopyCentre(m, mf.sharedMesh)).ToArray();
                    r.sharedMaterials = mats;
                    r.shadowCastingMode = pl.castShadows && r.name != "Glyphs" ? ShadowCastingMode.On : ShadowCastingMode.Off;
                }
                if (colliders && pl.kind != Kind.Cover) InstancedSceneryBaker.CopyColliders(go.transform, solidColliders);
                SetLods(go, pl);
                collector.AddHierarchy(go.transform, FarMesh);
            }

            var data = collector.BuildData(Art + "/" + dataName + ".asset");
            var drawer = new GameObject(drawerName);
            drawer.transform.SetParent(root, false);
            var rend = drawer.AddComponent<InstancedSceneryRenderer>();
            rend.data = data;
            rend.shadowCasterDistance = 26f;
            rend.minShadowCasterSize = 3f;
            rend.maxLod0Distance = 30f;
            rend.maxLod1Distance = 85f;
            rend.crossFade = true; // LOD changes dissolve into each other instead of popping
            rend.minCullDistance = 20f;
            rend.cullBeyondFog = true;
            setup?.Invoke(rend);
            rend.Load();
            Debug.Log($"[OuterGardenV2] {drawerName}: baked {data.sourceObjects} objects / {data.sourceRenderers} renderers into {data.batches.Length} batches, {data.cells.Length} cells; {(solidColliders ? solidColliders.childCount : 0)} colliders; {missing} missing prefabs.");
        }
        finally
        {
            Object.DestroyImmediate(staging.gameObject);
        }
    }

    private static IEnumerable<Mesh> LastLodMeshes(string prefabPath)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
        if (prefab == null) return Enumerable.Empty<Mesh>();
        var lg = prefab.GetComponent<LODGroup>();
        IEnumerable<Renderer> rends = lg ? lg.GetLODs()[lg.lodCount - 1].renderers : prefab.GetComponentsInChildren<Renderer>();
        return rends.Where(r => r).Select(r => r.GetComponent<MeshFilter>()).Where(f => f && f.sharedMesh).Select(f => f.sharedMesh).ToList();
    }

    private static void SetLods(GameObject go, Placement pl)
    {
        var lg = go.GetComponentInChildren<LODGroup>();
        LOD[] lods;
        if (lg == null)
        {
            lg = go.AddComponent<LODGroup>();
            lods = new[] { new LOD(0.01f, go.GetComponentsInChildren<Renderer>()) };
        }
        else lods = lg.GetLODs();

        if (pl.dropFirstLod && lods.Length > 2)
        {
            foreach (var r in lods[0].renderers) if (r) Object.DestroyImmediate(r.gameObject);
            lods = lods.Skip(1).ToArray();
        }

        var ends = pl.lodEnds;
        if (lods.Length > ends.Length)
        {
            var keep = lods.Take(ends.Length - 1).Concat(new[] { lods[lods.Length - 1] }).ToArray();
            foreach (var l in lods.Except(keep)) foreach (var r in l.renderers) if (r) Object.DestroyImmediate(r.gameObject);
            lods = keep;
        }
        lg.RecalculateBounds();
        float size = lg.size * Mathf.Max(go.transform.lossyScale.x, go.transform.lossyScale.y, go.transform.lossyScale.z);
        float prev = 1f;
        for (int i = 0; i < lods.Length; i++)
        {
            float d = ends[Mathf.Min(i, ends.Length - 1)] / MobileLodBias;
            float h = size / (2f * Mathf.Tan(30f * Mathf.Deg2Rad) * d);
            h = Mathf.Min(h, prev * 0.98f);
            lods[i].screenRelativeTransitionHeight = h;
            prev = h;
        }
        lg.SetLODs(lods);
    }

    private static readonly Dictionary<string, Material> sourceByName = new Dictionary<string, Material>();

    private static Material VariantSource(Material src, LeafVariant v)
    {
        if (src == null || !src.name.StartsWith("EnchantedTree_Mat_01a")) return src;
        if (!sourceByName.TryGetValue(v.material, out var m))
        {
            m = FindAsset<Material>(v.material);
            sourceByName[v.material] = m;
        }
        return m != null ? m : src;
    }

    private static readonly Dictionary<string, Material> cardCache = new Dictionary<string, Material>();

    private static Material CardVariant(Material card, LeafVariant v)
    {
        string path = Art + "/Materials/" + card.name + " " + v.name + ".mat";
        if (cardCache.TryGetValue(path, out var cached)) return cached;
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null) { m = new Material(card); AssetDatabase.CreateAsset(m, path); }
        else m.CopyPropertiesFromMaterial(card);
        m.shaderKeywords = card.shaderKeywords;
        var tint = v.cardTint; tint.a = 1f;
        m.SetColor("_LeafHueTint", tint);
        m.SetColor("_BaseColor", new Color(1.05f, 1.05f, 1.05f, 1f));
        EditorUtility.SetDirty(m);
        cardCache[path] = m;
        return m;
    }

    private static readonly Dictionary<string, Material> variantCache = new Dictionary<string, Material>();

    /// <summary>Tropical plant recoloured: its green leaf pixels become the bromeliad colour.</summary>
    private static Material TintVariant(Material m, Tint t)
    {
        if (m == null || !m.HasProperty("_LeafHueTint") || m.shader.name != MobileShaderName) return m;
        string path = Art + "/Materials/" + m.name + " " + t.name + ".mat";
        if (variantCache.TryGetValue(path, out var cached)) return cached;
        var v = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (v == null) { v = new Material(m); AssetDatabase.CreateAsset(v, path); }
        else v.CopyPropertiesFromMaterial(m);
        v.shaderKeywords = m.shaderKeywords;
        var hue = t.hue; hue.a = 1f;
        v.SetColor("_LeafHueTint", hue);
        v.SetFloat("_Saturation", 1.05f);
        EditorUtility.SetDirty(v);
        variantCache[path] = v;
        return v;
    }

    /// <summary>A crystal's (or a lantern's) glass in one glow colour (strong emission for the bloom).</summary>
    private static Material GlowVariant(Material m, Glow g)
    {
        if (m == null) return m;
        bool crystal = m.name.StartsWith("Synty_Crystal"), lantern = m.name.StartsWith("Glass_Mat");
        if (!crystal && !lantern) return m;
        string path = Art + "/Materials/" + (lantern ? "Lantern Glass " : "Crystal ") + g.name + ".mat";
        if (variantCache.TryGetValue(path, out var cached)) return cached;
        var v = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (v == null) { v = new Material(m); AssetDatabase.CreateAsset(v, path); }
        else v.CopyPropertiesFromMaterial(m);
        v.shaderKeywords = m.shaderKeywords;
        float peak = Mathf.Max(g.emission.r, g.emission.g, g.emission.b);
        var baseCol = new Color(g.emission.r / peak, g.emission.g / peak, g.emission.b / peak, 1f);
        v.SetColor("_BaseColor", Color.Lerp(baseCol, Color.white, 0.25f));
        v.SetTexture("_EmissionMap", null);
        // Lantern glass is the light source itself: brighter than the crystals.
        v.SetColor("_EmissionColor", g.emission * (lantern ? 1.5f : 1f));
        v.SetFloat("_Emission", 1f); v.EnableKeyword("_EMISSION");
        EditorUtility.SetDirty(v);
        variantCache[path] = v;
        return v;
    }

    // ==========================================================================================
    // Mobile materials (as V1, retuned for an overcast, rainy light)
    // ==========================================================================================

    private static readonly Dictionary<Material, Material> materialCache = new Dictionary<Material, Material>();
    private static readonly Dictionary<Material, float> canopyFraction = new Dictionary<Material, float>();
    private static readonly Dictionary<string, Material> canopyCache = new Dictionary<string, Material>();

    private static Material WithCanopyCentre(Material m, Mesh mesh)
    {
        if (m == null || mesh == null || !m.HasProperty("_SphereNormals") || m.GetFloat("_SphereNormals") <= 0f) return m;
        if (!canopyFraction.TryGetValue(m, out float frac))
            frac = canopyFraction.Where(kv => kv.Key && m.name.StartsWith(kv.Key.name)).Select(kv => kv.Value).DefaultIfEmpty(0f).First();
        var b = mesh.bounds;
        float centre = Mathf.Round((b.min.y + frac * b.size.y) * 4f) / 4f;
        string name = m.name + " @" + centre.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        string path = Art + "/Materials/Canopy/" + name + ".mat";
        if (canopyCache.TryGetValue(path, out var cached)) return cached;
        InstancedSceneryBaker.EnsureFolder(Art + "/Materials/Canopy");
        var c = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (c == null) { c = new Material(m); AssetDatabase.CreateAsset(c, path); }
        else c.CopyPropertiesFromMaterial(m);
        c.shaderKeywords = m.shaderKeywords;
        c.SetFloat("_CanopyCenter", centre);
        EditorUtility.SetDirty(c);
        canopyCache[path] = c;
        return c;
    }

    private static Material RockMaterial(Material src)
    {
        string path = Art + "/Materials/" + src.name + " (V2 Wet Rock).mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null) { m = new Material(src); AssetDatabase.CreateAsset(m, path); }
        else { m.CopyPropertiesFromMaterial(src); m.shader = src.shader; }
        // Same stone shader, in a copy that can dissolve between LODs (WetRock.shader), so rocks no longer snap.
        var dissolving = Shader.Find("Jannah/Environment/Wet Rock (LOD Dissolve)");
        if (dissolving != null) m.shader = dissolving;
        m.shaderKeywords = src.shaderKeywords;
        m.SetFloat("_EnableColorTint", 1f);
        m.SetColor("_BaseTint", new Color(0.72f, 0.76f, 0.74f, 1f));
        m.SetTexture("_OverlayTexture", AssetDatabase.LoadAssetAtPath<Texture2D>(EFTex + "Moss_Enchanted_Texture_01.png"));
        m.SetFloat("_OverlayTextureTiling", 2f);
        m.SetFloat("_OverlayCoverage", Mathf.Min(src.GetFloat("_OverlayCoverage"), 0.24f));
        m.SetFloat("_Smoothness", 0.45f); // wet sheen
        m.enableInstancing = true;
        EditorUtility.SetDirty(m);
        return m;
    }

    private static Material MobileMaterial(Material src)
    {
        if (src == null) return null;
        if (materialCache.TryGetValue(src, out var m)) return m;
        var shader = Shader.Find(MobileShaderName);
        if (src.shader == shader) { materialCache[src] = src; return src; }
        string sname = src.shader != null ? src.shader.name : "";
        // ToonScapes rock: its own instanced, fogged stone shader is kept, on a copy with darker, wetter stone
        // and only a little deep-green moss on top (the pack's bright grass coverage swamped the gorge).
        if (sname == "ToonScapes/URP/Stone") { var rock = RockMaterial(src); materialCache[src] = rock; return rock; }
        string path = Art + "/Materials/" + src.name + ".mat";
        m = AssetDatabase.LoadAssetAtPath<Material>(path);
        bool create = m == null;
        if (create) m = new Material(shader);
        m.shader = shader;
        m.shaderKeywords = new string[0];
        m.enableInstancing = true;

        Texture Tex(string p) => src.HasProperty(p) ? src.GetTexture(p) : null;
        float F(string p, float d = 0f) => src.HasProperty(p) ? src.GetFloat(p) : d;
        Color C(string p, Color d) => src.HasProperty(p) ? src.GetColor(p) : d;
        Color Opaque(Color c) { c.a = 1f; return c; }

        bool foliage = false, triplanar = false, emission = false, clip = false, wind = false;
        float cull = 2f, cutoff = 0.5f, translucency = 0f, saturation = 1.12f;
        float windStrength = 0.05f, windHeight = 1f, flutter = 0.015f;
        float sphere = 0f, canopyFrac = 0f, gradH = 1f, gradMin = 1f;
        string n = src.name;

        if (sname == "Synty/Foliage")
        {
            var leaf = Tex("_Leaf_Texture");
            var trunk = Tex("_Trunk_Texture");
            bool isCard = n.Contains("_Card");
            // Rain-soaked jungle green: a moderate lift of the pack's dark greens, a touch of extra saturation.
            string leafName = leaf ? leaf.name : "";
            Color lift = new Color(1.18f, 1.3f, 1.08f);
            if (leafName == "enchantedLeaves_01" || isCard) { lift = new Color(1.3f, 1.45f, 1.1f); saturation = 1.18f; }
            else if (leafName.StartsWith("enchantedLeaves_0")) { lift = new Color(1.12f, 1.12f, 1.12f); saturation = 1.1f; }
            Color leafTint = Opaque(C("_Leaf_Base_Color", Color.white)) * lift; leafTint.a = 1f;
            if (trunk != null && trunk != leaf && !isCard)
            {
                foliage = true;
                m.SetTexture("_BaseMap", trunk);
                m.SetColor("_BaseColor", new Color(0.8f, 0.82f, 0.8f));
                m.SetTexture("_LeafMap", leaf);
                m.SetColor("_LeafColor", leafTint);
            }
            else
            {
                m.SetTexture("_BaseMap", leaf);
                m.SetColor("_BaseColor", leafTint);
            }
            clip = true;
            cutoff = Mathf.Clamp(F("_Alpha_Clip_Threshold", 0.5f), 0.2f, 0.6f);
            cull = 0f;
            translucency = 0.2f;
            bool tree = n.Contains("EnchantedTree") || n.Contains("Branches") || n.Contains("TreeFern") || n.Contains("Willow");
            wind = !isCard && !n.StartsWith("Leaves");
            if (tree) { windStrength = 0.2f; windHeight = 18f; flutter = 0.03f; }
            if (n.Contains("TreeFern")) { windStrength = 0.08f; windHeight = 4f; }
            if (n.StartsWith("Vines")) { windStrength = 0.06f; windHeight = 3f; flutter = 0.03f; }

            if (isCard) { gradH = 12f; gradMin = 0.6f; }
            else if (n.Contains("TreeFern")) { sphere = 0.55f; canopyFrac = 0.8f; gradH = 3f; gradMin = 0.55f; translucency = 0.35f; }
            else if (tree) { sphere = 0.75f; canopyFrac = 0.7f; gradH = 10f; gradMin = 0.5f; translucency = 0.4f; }
            else if (!n.StartsWith("Leaves") && !n.StartsWith("Vines")) { sphere = 0.35f; canopyFrac = 0f; gradH = 0.9f; gradMin = 0.45f; translucency = 0.3f; }
        }
        else if (sname == "Synty/PolygonShader")
        {
            if (F("_Enable_Triplanar_Texture") > 0.5f)
            {
                triplanar = true;
                m.SetTexture("_BaseMap", Tex("_Triplanar_Texture_Side"));
                m.SetTexture("_TopMap", Tex("_Triplanar_Texture_Top"));
                m.SetFloat("_TriplanarScale", 3f);
                m.SetFloat("_TopThreshold", Mathf.Clamp01(0.5f + F("_Triplanar_Top_To_Side_Difference", 0.25f) * 0.3f));
            }
            else m.SetTexture("_BaseMap", Tex("_Base_Texture"));
            m.SetColor("_BaseColor", Opaque(C("_Color_Tint", Color.white)));
            if (F("_Enable_Emission_Texture") > 0.5f && Tex("_Emission_Texture") != null)
            {
                emission = true;
                m.SetTexture("_EmissionMap", Tex("_Emission_Texture"));
                // Only a few palette swatches are lit in the pack's emissive atlas (mushroom caps and the like),
                // so this brightens just those.
                m.SetColor("_EmissionColor", Opaque(C("_Emission_Color_Tint", Color.white)) * 2.3f);
            }
            gradH = 1.5f; gradMin = 0.65f;
        }
        else if (sname == "Synty/Generic_Basic")
        {
            m.SetTexture("_BaseMap", Tex("_Albedo_Map"));
            m.SetColor("_BaseColor", Opaque(C("_BaseColor", Color.white)));
            if (F("_Enable_Emission") > 0.5f && Tex("_Emission_Map") != null)
            {
                emission = true;
                m.SetTexture("_EmissionMap", Tex("_Emission_Map"));
                m.SetColor("_EmissionColor", Opaque(C("_Emission_Color", Color.white)));
            }
        }
        else if (sname.StartsWith("Synty/Refractive") || sname == "Synty/PolygonShaderTransparent")
        {
            // Opaque glowing crystal (no refraction on phones); each cluster gets its colour in GlowVariant.
            m.SetTexture("_BaseMap", null);
            m.SetColor("_BaseColor", new Color(0.4f, 0.72f, 0.95f, 1f));
            emission = true;
            m.SetTexture("_EmissionMap", null);
            m.SetColor("_EmissionColor", new Color(0.3f, 0.9f, 1.6f, 1f));
        }
        else if (sname == "JannahGarden/SNB_Nature_URP")
        {
            m.SetTexture("_BaseMap", Tex("_BaseMap"));
            // A shade darker than V1: the broad leaves read lime-bright against the rain-grey gorge.
            var c = Opaque(C("_BaseColor", Color.white)) * F("_Brightness", 1f) * 0.92f;
            c.a = 1f;
            m.SetColor("_BaseColor", c);
            saturation = 1.05f;
            clip = F("_AlphaClip") > 0.5f;
            cutoff = F("_Cutoff", 0.5f);
            cull = F("_Cull", 2f);
            translucency = 0.3f;
            wind = true; windStrength = 0.05f; windHeight = 1.2f;
            sphere = 0.4f; canopyFrac = 0.15f; gradH = 0.9f; gradMin = 0.4f;
        }
        else if (sname.StartsWith("Idyllic Fantasy Nature/"))
        {
            m.SetTexture("_BaseMap", Tex("_Texture"));
            Color c = new Color(1.05f, 1.05f, 1.05f, 1f);
            saturation = 1.2f;
            if (n.StartsWith("Grass")) { c = new Color(0.42f, 0.7f, 0.3f, 1f); saturation = 1f; }
            m.SetColor("_BaseColor", c);
            clip = true;
            cutoff = F("_Alpha_Cutoff", 0.5f);
            cull = 0f;
            translucency = 0.3f;
            wind = true; windStrength = 0.06f; windHeight = 0.8f;
            if (n.StartsWith("Grass")) { sphere = 0.3f; gradH = 0.55f; gradMin = 0.3f; }
            else { sphere = 0.2f; gradH = 0.6f; gradMin = 0.45f; }
        }
        else if (sname.StartsWith("ToonScapes/"))
        {
            m.SetTexture("_BaseMap", Tex("_MainTexture"));
            m.SetColor("_BaseColor", new Color(1.05f, 1.05f, 1.05f, 1f));
            saturation = 1.2f;
            clip = true;
            cutoff = Mathf.Clamp(F("_AlphaClipThreshold", F("_Cutoff", 0.5f)), 0.3f, 0.6f);
            cull = 0f;
            wind = true; windStrength = n.Contains("Tree") ? 0.15f : 0.05f; windHeight = n.Contains("Tree") ? 10f : 1.2f;
            sphere = 0.6f; canopyFrac = 0.4f; gradH = 2f; gradMin = 0.5f; translucency = 0.35f;
            if (Tex("_EmissionMap") != null)
            {
                emission = true;
                m.SetTexture("_EmissionMap", Tex("_EmissionMap"));
                m.SetColor("_EmissionColor", Opaque(C("_EmissionColor", Color.black)) * 0.35f);
            }
        }
        else
        {
            Debug.LogWarning($"[OuterGardenV2] No mobile mapping for {src.name} ({sname}); copying its main texture only.");
            if (src.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", src.GetTexture("_BaseMap"));
            else if (src.HasProperty("_MainTex")) m.SetTexture("_BaseMap", src.GetTexture("_MainTex"));
        }

        void Kw(string k, bool on, string prop)
        {
            m.SetFloat(prop, on ? 1f : 0f);
            if (on) m.EnableKeyword(k); else m.DisableKeyword(k);
        }
        Kw("_FOLIAGE", foliage, "_Foliage");
        Kw("_TRIPLANAR", triplanar, "_Triplanar");
        Kw("_EMISSION", emission, "_Emission");
        Kw("_ALPHATEST_ON", clip, "_AlphaClip");
        Kw("_WIND", wind, "_Wind");
        m.SetFloat("_Cutoff", cutoff);
        m.SetFloat("_Saturation", saturation);
        m.SetFloat("_Ambient", 1.1f);
        m.SetFloat("_Cull", cull);
        m.SetFloat("_Translucency", translucency);
        m.SetColor("_TransColor", new Color(0.85f, 1f, 0.7f, 1f));
        m.SetFloat("_SphereNormals", sphere);
        m.SetFloat("_GradientHeight", gradH);
        m.SetFloat("_GradientMin", gradMin);
        m.SetFloat("_CanopyCenter", 0f);
        m.SetFloat("_Wrap", sphere > 0f ? 0.35f : 0.45f); // soft, overcast light wraps further round
        canopyFraction[m] = canopyFrac;
        m.SetFloat("_WindStrength", windStrength);
        m.SetFloat("_WindHeight", windHeight);
        m.SetFloat("_FlutterStrength", flutter);
        m.SetFloat("_WindSpeed", 1.15f);
        m.renderQueue = clip ? (int)RenderQueue.AlphaTest : (int)RenderQueue.Geometry;
        m.SetOverrideTag("RenderType", clip ? "TransparentCutout" : "Opaque");

        if (create) AssetDatabase.CreateAsset(m, path);
        EditorUtility.SetDirty(m);
        materialCache[src] = m;
        return m;
    }

    // ==========================================================================================
    // Waterfalls, mist, rain
    // ==========================================================================================

    private static void BuildWaterfalls(Transform root)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(TS + "Prefabs/Water/TSI_Waterfall_01A.prefab");
        var spray = AssetDatabase.LoadAssetAtPath<GameObject>(TS + "Particles/TSI_Water_Particles_02A.prefab");
        if (prefab == null) { Debug.LogWarning("[OuterGardenV2] TSI_Waterfall_01A missing: no waterfalls."); return; }
        var holder = new GameObject("Waterfalls").transform;
        holder.SetParent(root, false);
        var mist = MistMaterial("V2 Fall Mist", 0.55f, new Vector4(2f, 7f, 0f, 0f));
        // White-water copy of the pack's waterfall material (the pack's is a clear tropical teal).
        Material whiteWater = null;
        var srcWater = prefab.GetComponentInChildren<MeshRenderer>().sharedMaterial;
        if (srcWater)
        {
            string wp = Art + "/Water/V2 Waterfall.mat";
            whiteWater = AssetDatabase.LoadAssetAtPath<Material>(wp);
            if (whiteWater == null) { whiteWater = new Material(srcWater); AssetDatabase.CreateAsset(whiteWater, wp); }
            else { whiteWater.CopyPropertiesFromMaterial(srcWater); whiteWater.shader = srcWater.shader; }
            whiteWater.SetColor("_WaterColor", new Color(0.6f, 0.78f, 0.76f, 1f));
            whiteWater.SetFloat("_SurfaceFoamOpacity", 0.9f);
            whiteWater.SetFloat("_VerticalFoamOpacity", 0.8f);
            whiteWater.SetFloat("_VerticalEdgeFoamOpacity", 0.7f);
            whiteWater.SetFloat("_NoiseMax", 0.16f);
            EditorUtility.SetDirty(whiteWater);
        }
        foreach (var f in Falls())
        {
            if (wip && !f.name.StartsWith("Fall B")) continue; // WIP: the other two falls are still bare steps
            var fall = new GameObject(f.name).transform;
            fall.SetParent(holder, false);
            var across = new Vector2(f.flow.y, -f.flow.x);
            var flow3 = new Vector3(f.flow.x, 0f, f.flow.y);
            float drop = f.top - f.bottom;
            const float reach = 0.55f; // horizontal throw of the sheet (x scale of the 4 m-deep model)
            for (int i = 0; i < f.strandOffsets.Length; i++)
            {
                var c = f.at + across * f.strandOffsets[i];
                var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, fall);
                go.name = "Strand " + (i + 1);
                // The model's lip is at local x = -4 (top), its foot at x = 0, flowing toward +X.
                var foot = new Vector3(c.x, f.bottom - 0.15f, c.y) + flow3 * (4f * reach - 0.3f);
                go.transform.SetPositionAndRotation(foot, Quaternion.LookRotation(flow3) * Quaternion.Euler(0f, -90f, 0f));
                go.transform.localScale = new Vector3(reach, (drop + 0.45f) / 11f, f.strandWidths[i] / 4f);
                if (whiteWater)
                    foreach (var mr in go.GetComponentsInChildren<MeshRenderer>(true))
                        if (mr.sharedMaterial == srcWater) mr.sharedMaterial = whiteWater;
                foreach (var ps in go.GetComponentsInChildren<ParticleSystem>(true))
                {
                    var em = ps.emission; em.rateOverTimeMultiplier *= 0.5f; // half the foam: plenty on a phone
                    var main = ps.main; main.maxParticles = Mathf.Min(main.maxParticles, 160); main.cullingMode = ParticleSystemCullingMode.PauseAndCatchup;
                }
                if (spray && !wip)
                {
                    var s = (GameObject)PrefabUtility.InstantiatePrefab(spray, fall);
                    s.transform.position = new Vector3(c.x, f.bottom + 0.2f, c.y) + flow3 * (4f * reach + 0.5f);
                    s.transform.localScale = Vector3.one * Mathf.Clamp(f.strandWidths[i] / 4f, 0.6f, 1.4f);
                    foreach (var ps in s.GetComponentsInChildren<ParticleSystem>(true)) { var main = ps.main; main.cullingMode = ParticleSystemCullingMode.PauseAndCatchup; }
                }
            }
            // Billowing spray mist where the water lands, rising up the face of the fall.
            var foot0 = new Vector3(f.at.x, f.bottom + 1.2f, f.at.y) + flow3 * 3f;
            float span = f.Span * 2f + 3f;
            if (!wip) MistEmitter("Fall Mist", fall, foot0, Quaternion.LookRotation(flow3), new Vector3(span, 1.5f, 4f), 16, new Vector2(3.5f, 7.5f), new Vector2(5f, 8f), new Color(0.95f, 0.98f, 1f, 0.55f), new Vector3(0.25f, 0.55f, 0.35f), mist);
            foreach (var r in fall.GetComponentsInChildren<Renderer>(true))
            {
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.lightProbeUsage = LightProbeUsage.Off;
                r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            }
        }
    }

    private static Material MistMaterial(string name, float opacity, Vector4 nearFade, Texture tex = null)
    {
        string path = Art + "/Materials/" + name + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        var sh = Shader.Find(MistShaderName);
        if (m == null) { m = new Material(sh); AssetDatabase.CreateAsset(m, path); }
        m.shader = sh;
        m.SetTexture("_BaseMap", tex != null ? tex : AssetDatabase.LoadAssetAtPath<Texture2D>(TS + "Particles/Textures/TSI_Fog_1A.png"));
        m.SetColor("_Tint", Color.white);
        m.SetFloat("_Opacity", opacity);
        m.SetVector("_NearFade", nearFade);
        m.SetFloat("_AmbientMix", 0.4f);
        EditorUtility.SetDirty(m);
        return m;
    }

    internal static ParticleSystem MistEmitter(string name, Transform parent, Vector3 pos, Quaternion rot, Vector3 box, int max, Vector2 size, Vector2 life, Color colour, Vector3 drift, Material mat)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.SetPositionAndRotation(pos, rot);
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = true; main.prewarm = true; main.playOnAwake = true;
        main.maxParticles = max;
        main.startLifetime = new ParticleSystem.MinMaxCurve(life.x, life.y);
        main.startSpeed = 0f;
        main.startSize = new ParticleSystem.MinMaxCurve(size.x, size.y);
        main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.startColor = colour;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.cullingMode = ParticleSystemCullingMode.PauseAndCatchup;
        var em = ps.emission; em.rateOverTime = max / ((life.x + life.y) * 0.5f);
        var sh = ps.shape; sh.enabled = true; sh.shapeType = ParticleSystemShapeType.Box; sh.scale = box;
        var col = ps.colorOverLifetime; col.enabled = true;
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                  new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.3f), new GradientAlphaKey(1f, 0.65f), new GradientAlphaKey(0f, 1f) });
        col.color = g;
        var sol = ps.sizeOverLifetime; sol.enabled = true; sol.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.7f, 1f, 1.25f));
        var rol = ps.rotationOverLifetime; rol.enabled = true; rol.z = new ParticleSystem.MinMaxCurve(-0.08f, 0.08f);
        var vel = ps.velocityOverLifetime; vel.enabled = true; vel.space = ParticleSystemSimulationSpace.World;
        vel.x = new ParticleSystem.MinMaxCurve(-drift.x, drift.x); vel.y = new ParticleSystem.MinMaxCurve(drift.y * 0.2f, drift.y); vel.z = new ParticleSystem.MinMaxCurve(-drift.z, drift.z);
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = mat;
        r.renderMode = ParticleSystemRenderMode.Billboard;
        r.sortMode = ParticleSystemSortMode.Distance;
        r.maxParticleSize = 2f;
        r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        ps.Play();
        return ps;
    }

    /// <summary>
    /// Mist banks lying in the gorge and drifting over the forest at several depths, so the view up the valley
    /// layers into the haze like the reference. ~10 particle systems, big faint puffs, a few each.
    /// </summary>
    private static void BuildMist(Terrain terrain, Transform root)
    {
        var holder = new GameObject("Mist Banks").transform;
        holder.SetParent(root, false);
        var mat = MistMaterial("V2 Valley Mist", 0.42f, new Vector4(4f, 16f, 0f, 0f));
        void Bank(string name, Vector2 at, float aboveGround, Vector3 box, int count, float sizeMin, float sizeMax)
        {
            float y = Mathf.Max(Ground(terrain, at.x, at.y), WaterSurfaceAt(at.x, at.y)) + aboveGround;
            MistEmitter(name, holder, new Vector3(at.x, y, at.y), Quaternion.identity, box, count, new Vector2(sizeMin, sizeMax), new Vector2(26f, 38f),
                        new Color(0.92f, 0.95f, 0.95f, 0.5f), new Vector3(0.35f, 0.05f, 0.25f), mat);
        }
        Bank("Mist (Lower Pool)", Pool + new Vector2(0f, 4f), 4f, new Vector3(30f, 4f, 22f), 9, 14f, 22f);
        Bank("Mist (Middle River)", new Vector2(1f, 32f), 5f, new Vector3(22f, 4f, 40f), 9, 14f, 24f);
        Bank("Mist (Upper Falls)", new Vector2(4f, 66f), 4f, new Vector3(30f, 5f, 18f), 8, 16f, 26f);
        Bank("Mist (Upper River)", new Vector2(0f, 104f), 6f, new Vector3(40f, 6f, 50f), 10, 20f, 32f);
        Bank("Mist (Far North)", new Vector2(0f, 140f), 10f, new Vector3(120f, 10f, 30f), 12, 26f, 40f);
        Bank("Mist (West Bluff)", new Vector2(-48f, 22f), 7f, new Vector3(44f, 5f, 40f), 9, 18f, 28f);
        Bank("Mist (East Forest)", new Vector2(54f, 16f), 8f, new Vector3(44f, 6f, 50f), 9, 18f, 28f);
        Bank("Mist (Outflow Gorge)", new Vector2(-56f, -34f), 3.5f, new Vector3(56f, 4f, 14f), 8, 14f, 22f);
        Bank("Mist (West Ridge)", new Vector2(-100f, 40f), 12f, new Vector3(40f, 8f, 120f), 10, 26f, 40f);
        Bank("Mist (East Ridge)", new Vector2(100f, 40f), 12f, new Vector3(40f, 8f, 120f), 10, 26f, 40f);
    }

    // ==========================================================================================
    // Sky, horizon, light
    // ==========================================================================================

    private static void BuildHorizon(Transform env, Transform root)
    {
        var bg = env.Find("Background");
        if (bg) bg.gameObject.SetActive(false);

        // Overcast rain sky: dark slate overhead, a bright grey band at the horizon (into the fog), heavy cloud streaks.
        string skyPath = Art + "/V2 Rain Sky.mat";
        var sky = AssetDatabase.LoadAssetAtPath<Material>(skyPath);
        var skyShader = Shader.Find("Jannah/Environment/Heavenly Sky");
        if (sky == null) { sky = new Material(skyShader); AssetDatabase.CreateAsset(sky, skyPath); }
        sky.shader = skyShader;
        sky.SetColor("_ZenithColor", new Color(0.3f, 0.34f, 0.36f));
        sky.SetColor("_SkyColor", new Color(0.46f, 0.51f, 0.52f));
        sky.SetColor("_HorizonColor", new Color(FogColor.r * 1.08f, FogColor.g * 1.06f, FogColor.b * 1.06f));
        sky.SetColor("_BelowColor", FogColor);
        sky.SetFloat("_HorizonWidth", 0.3f);
        sky.SetFloat("_ZenithStart", 0.15f);
        sky.SetVector("_GlowDirection", new Vector4(-0.3f, 0.5f, 0.8f, 0f));
        sky.SetColor("_GlowColor", new Color(0.55f, 0.58f, 0.55f));
        sky.SetFloat("_GlowTightness", 6f);
        sky.SetFloat("_GlowStrength", 0.25f);
        sky.SetFloat("_HaloTightness", 2f);
        sky.SetFloat("_HaloStrength", 0.12f);
        sky.SetFloat("_CirrusScale", 0.55f);
        sky.SetFloat("_CirrusStrength", 0.65f);
        sky.SetColor("_CirrusColor", new Color(0.36f, 0.4f, 0.42f));
        sky.SetFloat("_CirrusSpeed", 0.006f);
        EditorUtility.SetDirty(sky);
        RenderSettings.skybox = sky;
        if (wip)
        {
            // WIP: the sky pass isn't done yet: a plain default procedural sky.
            string wipSkyPath = Art + "/WIP Sky.mat";
            var wipSky = AssetDatabase.LoadAssetAtPath<Material>(wipSkyPath);
            if (wipSky == null) { wipSky = new Material(Shader.Find("Skybox/Procedural")); AssetDatabase.CreateAsset(wipSky, wipSkyPath); }
            wipSky.SetColor("_SkyTint", new Color(0.55f, 0.6f, 0.68f));
            wipSky.SetColor("_GroundColor", new Color(0.4f, 0.42f, 0.4f));
            wipSky.SetFloat("_AtmosphereThickness", 0.9f);
            wipSky.SetFloat("_Exposure", 1.05f);
            EditorUtility.SetDirty(wipSky);
            RenderSettings.skybox = wipSky;
        }

        if (wip) return; // no distant mountains yet
        const string srcDir = "Assets/Art/Jannah Garden Spring/Skyline";
        string dstDir = Art + "/Skyline";
        InstancedSceneryBaker.EnsureFolder(dstDir);
        var shader = Shader.Find("Jannah/Environment/Skyline Mountains");
        if (shader == null || !AssetDatabase.IsValidFolder(srcDir)) return;
        var holder = new GameObject("Distant Mountains").transform;
        holder.SetParent(root, false);
        holder.position = new Vector3(-100f, 0f, -100f);
        foreach (var tile in new[] { "TSI_BG_Hill_01A", "TSI_BG_Mountain_01A", "TSI_BG_Mountain_02A", "TSI_BG_Mountain_03A" })
        {
            string meshDst = $"{dstDir}/Skyline_{tile}.asset", matDst = $"{dstDir}/{tile}_Skyline.mat";
            if (AssetDatabase.LoadAssetAtPath<Mesh>(meshDst) == null) AssetDatabase.CopyAsset($"{srcDir}/Skyline_{tile}.asset", meshDst);
            if (AssetDatabase.LoadAssetAtPath<Material>(matDst) == null) AssetDatabase.CopyAsset($"{srcDir}/{tile}_Skyline.mat", matDst);
            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(meshDst);
            var mat = AssetDatabase.LoadAssetAtPath<Material>(matDst);
            if (mesh == null || mat == null) continue;
            // Barely-there silhouettes behind the rain.
            mat.SetColor("_HazeColor", FogColor);
            mat.SetFloat("_Haze", 0.85f);
            EditorUtility.SetDirty(mat);
            var go = new GameObject(tile.Replace("TSI_BG_", "Range "));
            go.transform.SetParent(holder, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            mr.allowOcclusionWhenDynamic = false;
        }
    }

    /// <summary>
    /// The jungle never ends: past the player's reach, on the rim hills and out over the far hills to the fog, rows of
    /// the forest trees' impostor cards (12 triangles each) on their own instanced renderer with big cells.
    /// </summary>
    private static void BuildForestWall(Terrain terrain, Transform root, List<Placement> plan)
    {
        var far = root.Find("Far Hills");
        MeshCollider farCol = null;
        if (far)
        {
            farCol = far.gameObject.AddComponent<MeshCollider>();
            farCol.sharedMesh = far.GetComponent<MeshFilter>().sharedMesh;
        }
        Physics.SyncTransforms();
        bool backfaces = Physics.queriesHitBackfaces;
        Physics.queriesHitBackfaces = true;
        // Keep the cards out of the real trees on the inner rim.
        var occupied = new HashSet<(int, int)>();
        foreach (var t in plan.Where(p => p.kind == Kind.Tree)) occupied.Add((Mathf.FloorToInt(t.position.x / 5f), Mathf.FloorToInt(t.position.z / 5f)));

        var rng = new System.Random(Seed + 4242);
        float R() => (float)rng.NextDouble();
        var kinds = new (string[] prefabs, float min, float max, float weight)[]
        {
            (Large.prefabs, 0.75f, 1.15f, 0.38f),
            (Medium.prefabs, 1.1f, 1.7f, 0.34f),
            (Giant.prefabs, 0.42f, 0.6f, 0.12f),
            (Small.prefabs, 1.3f, 2.0f, 0.16f),
        };
        var cards = new List<Placement>();
        const float Inner = PlayHalf + 6f; // the hover's soft boundary is PlayHalf: cards are never seen up close
        const float Outer = 345f;          // past this, everything is beyond the fog from anywhere the player can be
        const float Step = 6f;
        for (float gz = -Outer; gz < Outer; gz += Step)
        for (float gx = -Outer; gx < Outer; gx += Step)
        {
            var p = new Vector2(gx + R() * Step, gz + R() * Step);
            float linf = Mathf.Max(Mathf.Abs(p.x), Mathf.Abs(p.y));
            float r = p.magnitude;
            if (linf < Inner || r > Outer) continue;
            bool inside = linf < MapHalf - 2f;
            float density = inside ? 0.85f : Mathf.Lerp(0.65f, 0.3f, Mathf.InverseLerp(MapHalf, Outer, r));
            density *= 0.55f + 0.7f * Noise(p.x, p.y, 45f, 61.7f, 29.3f);
            if (R() > density) continue;
            if (WaterField(p.x, p.y) < 4f) continue;
            if (occupied.Contains((Mathf.FloorToInt(p.x / 5f), Mathf.FloorToInt(p.y / 5f)))) continue;
            float y;
            if (inside) y = Ground(terrain, p.x, p.y);
            else
            {
                if (farCol == null || !farCol.Raycast(new Ray(new Vector3(p.x, 2000f, p.y), Vector3.down), out var hit, 4000f)) continue;
                y = hit.point.y;
            }
            float pick = R(), acc = 0f;
            int k = 0;
            for (; k < kinds.Length - 1; k++) { acc += kinds[k].weight; if (pick < acc) break; }
            var kd = kinds[k];
            var pl = new Placement
            {
                prefab = kd.prefabs[rng.Next(kd.prefabs.Length)],
                position = new Vector3(p.x, y - 1.2f, p.y),
                rotation = Quaternion.Euler(0f, R() * 360f, 0f),
                scale = Mathf.Lerp(kd.min, kd.max, R()),
                kind = Kind.Tree,
                lodEnds = new[] { 400f }, // only the impostor card is kept
                castShadows = false,
            };
            if (R() < 0.05f) pl.variant = LeafVariants[rng.Next(LeafVariants.Length)];
            cards.Add(pl);
        }
        Physics.queriesHitBackfaces = backfaces;
        if (farCol) Object.DestroyImmediate(farCol);
        BakeDressing(cards, root, "Outer Garden V2 Forest Wall", "Forest Wall (Tree Cards)", 40f, 99, false, r =>
        {
            r.shadowCasterDistance = 0f;
            r.useSourceLodDistances = false; // one look (the card) in every slot; culled at the fog's end
            r.minCullDistance = 20f;
        });
        Debug.Log($"[OuterGardenV2] Forest wall: {cards.Count} tree cards.");
    }

    private static void BuildFarRing(Transform root)
    {
        const int segments = 180;
        var radii = new List<float>();
        for (float r = 125f; r < 3600f; r *= 1.075f) radii.Add(r);
        var verts = new List<Vector3>();
        var tris = new List<int>();
        foreach (float r in radii)
        for (int s = 0; s < segments; s++)
        {
            float a = s / (float)segments * Mathf.PI * 2f;
            float x = Mathf.Cos(a) * r, z = Mathf.Sin(a) * r;
            bool insideTerrain = Mathf.Abs(x) < MapHalf - 1f && Mathf.Abs(z) < MapHalf - 1f;
            float y;
            if (insideTerrain) y = HeightAt(x, z) - 4f;
            else
            {
                float near = Mathf.Max(HeightAt(x, z), LowestWater - 1f);
                float grow = Smooth(MapHalf, 2200f, r);
                float ridge = Mathf.PerlinNoise(a * 2.3f + 4.1f, r / 900f) * 0.7f + Mathf.PerlinNoise(a * 7.1f, r / 300f + 2f) * 0.3f;
                y = near + grow * (30f + 110f * ridge);
                y -= Smooth(2800f, 3600f, r) * 40f;
            }
            verts.Add(new Vector3(x, y, z));
        }
        for (int ri = 0; ri < radii.Count - 1; ri++)
        for (int s = 0; s < segments; s++)
        {
            int s1 = (s + 1) % segments;
            int a0 = ri * segments + s, a1 = ri * segments + s1, b0 = (ri + 1) * segments + s, b1 = (ri + 1) * segments + s1;
            tris.Add(a0); tris.Add(a1); tris.Add(b0); // facing up (it faced down until 2026-12-22, so the land past the map edge was invisible)
            tris.Add(a1); tris.Add(b1); tris.Add(b0);
        }
        string meshPath = Art + "/Water/V2 Far Hills Mesh.asset";
        AssetDatabase.DeleteAsset(meshPath);
        var mesh = new Mesh { name = "V2 Far Hills", indexFormat = IndexFormat.UInt32 };
        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        AssetDatabase.CreateAsset(mesh, meshPath);

        string matPath = Art + "/Materials/V2 Far Hills.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
        if (mat == null) { mat = new Material(Shader.Find("Jannah/Environment/Far Hills")); AssetDatabase.CreateAsset(mat, matPath); }
        mat.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(EFTex + "Moss_Enchanted_Texture_01.png"));
        mat.SetFloat("_TextureSize", 35f);
        mat.SetColor("_Tint", new Color(0.38f, 0.5f, 0.36f));
        mat.SetColor("_HazeColor", FogColor);
        mat.SetFloat("_HazeStart", FogStart);
        mat.SetFloat("_HazeEnd", FogEnd);
        mat.SetFloat("_MaxHaze", 0.96f);
        EditorUtility.SetDirty(mat);

        var go = new GameObject("Far Hills");
        go.transform.SetParent(root, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        mr.lightProbeUsage = LightProbeUsage.Off;
        mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
        mr.allowOcclusionWhenDynamic = false;
    }

    private static void MoveBoundaryWalls(UnityEngine.SceneManagement.Scene scene)
    {
        var walls = scene.GetRootGameObjects().FirstOrDefault(r => r.name == "Colliders");
        if (walls == null) return;
        var cubes = walls.GetComponentsInChildren<BoxCollider>(true).Take(4).ToArray();
        var places = new[]
        {
            (new Vector3(-MapHalf + 1f, 30f, 0f), new Vector3(2f, 100f, MapHalf * 2f)),
            (new Vector3(MapHalf - 1f, 30f, 0f), new Vector3(2f, 100f, MapHalf * 2f)),
            (new Vector3(0f, 30f, MapHalf - 1f), new Vector3(MapHalf * 2f, 100f, 2f)),
            (new Vector3(0f, 30f, -MapHalf + 1f), new Vector3(MapHalf * 2f, 100f, 2f)),
        };
        for (int i = 0; i < cubes.Length; i++)
        {
            var t = cubes[i].transform;
            t.SetPositionAndRotation(places[i].Item1, Quaternion.identity);
            t.localScale = Vector3.one;
            cubes[i].center = Vector3.zero;
            cubes[i].size = places[i].Item2;
            var mr = t.GetComponent<MeshRenderer>();
            if (mr) mr.enabled = false;
        }
    }

    private static void SetUpLightAndFog(Transform env)
    {
        var sun = env.GetComponentsInChildren<Light>(true).FirstOrDefault(l => l.type == LightType.Directional);
        if (sun)
        {
            // Sun behind the clouds: soft, cool, from high up; faint shadows.
            sun.color = new Color(0.88f, 0.92f, 0.95f);
            sun.intensity = 1.15f;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.45f;
            sun.transform.rotation = Quaternion.Euler(58f, 200f, 0f);
        }
        // Most of the light comes from the bright grey sky.
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.6f, 0.67f, 0.7f);
        RenderSettings.ambientEquatorColor = new Color(0.45f, 0.53f, 0.5f);
        RenderSettings.ambientGroundColor = new Color(0.22f, 0.27f, 0.22f);
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = FogColor;
        RenderSettings.fogStartDistance = FogStart;
        RenderSettings.fogEndDistance = FogEnd;
        if (wip)
        {
            // WIP: lighting/atmosphere pass not done: neutral sun, light distance fog only.
            if (sun)
            {
                sun.color = new Color(1f, 0.97f, 0.92f);
                sun.intensity = 1.35f;
                sun.shadowStrength = 0.7f;
                sun.transform.rotation = Quaternion.Euler(50f, 210f, 0f);
            }
            RenderSettings.ambientSkyColor = new Color(0.62f, 0.66f, 0.7f);
            RenderSettings.ambientEquatorColor = new Color(0.5f, 0.52f, 0.5f);
            RenderSettings.ambientGroundColor = new Color(0.3f, 0.3f, 0.28f);
            RenderSettings.fogColor = new Color(0.7f, 0.74f, 0.78f);
            RenderSettings.fogStartDistance = 40f;
            RenderSettings.fogEndDistance = 255f;
        }
        SetUpColourGrading();

        var cam = Camera.main;
        if (cam)
        {
            cam.farClipPlane = 260f;
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.useOcclusionCulling = false;
        }
    }

    private static void SetUpColourGrading()
    {
        var vol = Object.FindFirstObjectByType<Volume>(FindObjectsInactive.Include);
        if (vol == null || vol.sharedProfile == null) return;
        string path = Art + "/V2 Volume Profile.asset";
        var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
        if (profile == null)
        {
            AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(vol.sharedProfile), path);
            profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
        }
        if (profile.TryGet(out UnityEngine.Rendering.Universal.ColorAdjustments ca))
        {
            ca.saturation.Override(14f);
            ca.contrast.Override(16f);
            // A touch brighter than the first pass: the user asked that the glow work not make it gloomy.
            ca.postExposure.Override(0.18f);
        }
        if (profile.TryGet(out UnityEngine.Rendering.Universal.WhiteBalance wb))
        {
            wb.temperature.Override(-6f);
            wb.tint.Override(-3f);
        }
        // Glow on the crystals, runes, fireflies and the white water.
        if (!profile.TryGet(out UnityEngine.Rendering.Universal.Bloom bloom)) bloom = profile.Add<UnityEngine.Rendering.Universal.Bloom>(true);
        bloom.active = true;
        bloom.threshold.Override(0.9f);
        bloom.intensity.Override(1.1f); // same passes as before (quarter res, 4 iterations): free on a phone

        bloom.scatter.Override(0.72f);
        bloom.tint.Override(Color.white);
        bloom.highQualityFiltering.Override(false);
        bloom.downscale.Override(UnityEngine.Rendering.Universal.BloomDownscaleMode.Quarter);
        bloom.maxIterations.Override(4);
        if (!profile.TryGet(out UnityEngine.Rendering.Universal.Vignette vig)) vig = profile.Add<UnityEngine.Rendering.Universal.Vignette>(true);
        vig.active = true;
        vig.intensity.Override(0.2f); // lighter edges (0.3 read as gloomy)
        vig.smoothness.Override(0.55f);
        vig.color.Override(new Color(0.04f, 0.08f, 0.06f));
        if (wip)
        {
            // WIP: no grading yet: neutral colour, no bloom or vignette.
            if (ca != null) { ca.saturation.Override(0f); ca.contrast.Override(0f); ca.postExposure.Override(0f); }
            if (wb != null) { wb.temperature.Override(0f); wb.tint.Override(0f); }
            bloom.active = false;
            vig.active = false;
        }
        foreach (var comp in profile.components) if (!AssetDatabase.Contains(comp)) AssetDatabase.AddObjectToAsset(comp, profile);
        EditorUtility.SetDirty(profile);
        vol.sharedProfile = profile;
        // The Mobile tier renders without HDR, where this HDR-tuned bloom barely fires: swap in an LDR-tuned bloom there.
        var boost = vol.GetComponent<LdrBloomBoost>();
        if (wip) { if (boost) Object.DestroyImmediate(boost); }
        else if (!boost) vol.gameObject.AddComponent<LdrBloomBoost>();
        EditorUtility.SetDirty(vol);
    }

    private static void PaintUnderCanopies(Terrain terrain, List<Placement> plan)
    {
        var td = terrain.terrainData;
        int res = td.alphamapResolution;
        var a = td.GetAlphamaps(0, 0, res, res);
        Vector3 origin = terrain.transform.position, size = td.size;
        foreach (var pl in plan.Where(p => p.kind == Kind.Tree))
        {
            string n = Path.GetFileNameWithoutExtension(pl.prefab);
            float r = n.Contains("Giant") ? 14f : n.Contains("Large") ? 9f : n.Contains("Medium") ? 5.5f : n.Contains("Blossom") ? 5f : n.Contains("Small") ? 3.5f : 2f;
            r *= pl.scale;
            int cx = Mathf.RoundToInt((pl.position.x - origin.x) / size.x * (res - 1));
            int cz = Mathf.RoundToInt((pl.position.z - origin.z) / size.z * (res - 1));
            int rr = Mathf.CeilToInt(r / size.x * (res - 1));
            for (int z = Mathf.Max(0, cz - rr); z <= Mathf.Min(res - 1, cz + rr); z++)
            for (int x = Mathf.Max(0, cx - rr); x <= Mathf.Min(res - 1, cx + rr); x++)
            {
                float d = Mathf.Sqrt((x - cx) * (x - cx) + (z - cz) * (z - cz)) / Mathf.Max(1, rr);
                if (d >= 1f) continue;
                float w = (1f - d) * 0.7f * (1f - a[z, x, 3]); // never paint over the rock faces
                a[z, x, 0] += w * 0.6f;
                a[z, x, 2] += w * 0.8f;
                a[z, x, 1] *= 1f - w * 0.6f;
                float sum = a[z, x, 0] + a[z, x, 1] + a[z, x, 2] + a[z, x, 3];
                for (int l = 0; l < 4; l++) a[z, x, l] /= sum;
            }
        }
        td.SetAlphamaps(0, 0, a);
    }

    // ==========================================================================================
    // Glow: crystal/rune halos, fireflies, rain
    // ==========================================================================================

    private static void AddLightEffects(UnityEngine.SceneManagement.Scene scene, Terrain terrain, Transform root, List<GlowSpot> spots)
    {
        string matPath = Art + "/Materials/V2 Glow.mat";
        var glow = AssetDatabase.LoadAssetAtPath<Material>(matPath);
        if (glow == null) { glow = new Material(Shader.Find("Jannah/Environment/Glow Particle")); AssetDatabase.CreateAsset(glow, matPath); }
        glow.SetFloat("_Intensity", 2.4f);
        glow.SetFloat("_Core", 3f);
        EditorUtility.SetDirty(glow);
        string haloPath = Art + "/Materials/V2 Halo.mat";
        var halo = AssetDatabase.LoadAssetAtPath<Material>(haloPath);
        if (halo == null) { halo = new Material(Shader.Find("Jannah/Environment/Glow Particle")); AssetDatabase.CreateAsset(halo, haloPath); }
        // Additive, so it reads on the Mobile tier too (no HDR there: the halo is the glow, not the bloom).
        halo.SetFloat("_Intensity", 0.75f);
        halo.SetFloat("_Core", 2.2f);
        EditorUtility.SetDirty(halo);

        var fx = new GameObject("Light Effects").transform;
        fx.SetParent(root, false);

        // One particle system for every crystal / rune halo: a point mesh, one particle per point (Loop spawn),
        // each fading in and out, coloured from the point's vertex colour. One draw call for all of them.
        if (spots.Count > 0)
        {
            var pts = new Mesh { name = "V2 Glow Points" };
            pts.SetVertices(spots.Select(s => s.position).ToList());
            var cols = spots.Select(s => { float pk = Mathf.Max(s.colour.r, s.colour.g, s.colour.b); return new Color(s.colour.r / pk, s.colour.g / pk, s.colour.b / pk, 1f); }).ToList();
            pts.SetColors(cols);
            // The shape module wants a triangle mesh: one degenerate triangle per point.
            pts.SetTriangles(Enumerable.Range(0, spots.Count).SelectMany(i => new[] { i, i, i }).ToArray(), 0);
            pts.RecalculateBounds();
            string meshPath = Art + "/Meshes/V2 Glow Points.asset";
            AssetDatabase.DeleteAsset(meshPath);
            AssetDatabase.CreateAsset(pts, meshPath);

            var go = new GameObject("Crystal & Rune Halos");
            go.transform.SetParent(fx, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = true; main.prewarm = true; main.playOnAwake = true;
            main.maxParticles = spots.Count * 2 + 4;
            main.startLifetime = new ParticleSystem.MinMaxCurve(3.5f, 5f);
            main.startSpeed = 0f;
            main.startSize = new ParticleSystem.MinMaxCurve(2.8f, 4.2f);
            main.startColor = Color.white;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
            var em = ps.emission; em.rateOverTime = spots.Count / 2.1f;
            var sh = ps.shape; sh.enabled = true; sh.shapeType = ParticleSystemShapeType.Mesh; sh.mesh = pts;
            sh.meshShapeType = ParticleSystemMeshShapeType.Vertex; sh.useMeshColors = true; sh.meshSpawnMode = ParticleSystemShapeMultiModeValue.Loop;
            var col = ps.colorOverLifetime; col.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                      new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(0.95f, 0.35f), new GradientAlphaKey(0.95f, 0.65f), new GradientAlphaKey(0f, 1f) });
            col.color = g;
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = halo;
            r.renderMode = ParticleSystemRenderMode.Billboard;
            r.maxParticleSize = 1f;
            r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
            r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            ps.Play();
        }

        ParticleSystem Motes(string name, Transform parent, Vector3 localPos, Vector3 box, int max, Vector2 size, Color colour, float noise)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = true; main.prewarm = true; main.playOnAwake = true;
            main.maxParticles = max;
            main.startLifetime = new ParticleSystem.MinMaxCurve(5f, 9f);
            main.startSpeed = 0f;
            main.startSize = new ParticleSystem.MinMaxCurve(size.x, size.y);
            main.startColor = colour;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.cullingMode = ParticleSystemCullingMode.PauseAndCatchup;
            var em = ps.emission; em.rateOverTime = max / 7f;
            var sh = ps.shape; sh.enabled = true; sh.shapeType = ParticleSystemShapeType.Box; sh.scale = box;
            var col = ps.colorOverLifetime; col.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                      new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.2f), new GradientAlphaKey(0.5f, 0.5f), new GradientAlphaKey(1f, 0.75f), new GradientAlphaKey(0f, 1f) });
            col.color = g;
            var vel = ps.velocityOverLifetime; vel.enabled = true; vel.space = ParticleSystemSimulationSpace.World;
            vel.x = new ParticleSystem.MinMaxCurve(-0.1f, 0.1f); vel.y = new ParticleSystem.MinMaxCurve(-0.03f, 0.08f); vel.z = new ParticleSystem.MinMaxCurve(-0.1f, 0.1f);
            var nz = ps.noise; nz.enabled = true; nz.strength = noise; nz.frequency = 0.35f; nz.scrollSpeed = 0.2f; nz.quality = ParticleSystemNoiseQuality.Low;
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = glow;
            r.renderMode = ParticleSystemRenderMode.Billboard;
            r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
            r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            ps.Play();
            return ps;
        }

        void Fireflies(string name, Vector2 at, float span, Color c, int count)
        {
            float y = Mathf.Max(Ground(terrain, at.x, at.y), WaterSurfaceAt(at.x, at.y)) + 1.6f;
            // ~1.5x the first pass's counts, a little bigger: a swarm is one draw however many fly in it.
            Motes(name, fx, new Vector3(at.x, y, at.y), new Vector3(span, 3f, span), Mathf.RoundToInt(count * 1.5f), new Vector2(0.22f, 0.45f), c, 0.6f);
        }
        var gold = new Color(1f, 0.82f, 0.4f);
        var green = new Color(0.75f, 1f, 0.45f);
        var cyan = new Color(0.45f, 1f, 0.95f);
        var pink = new Color(1f, 0.5f, 0.85f);
        var violet = new Color(0.75f, 0.55f, 1f);
        Fireflies("Fireflies (Lower Pool)", Pool + new Vector2(6f, 2f), 26f, gold, 45);
        Fireflies("Fireflies (East Crystals)", new Vector2(14f, -10f), 14f, pink, 20);
        Fireflies("Fireflies (Gorge Falls)", new Vector2(4f, 12f), 22f, green, 30);
        Fireflies("Fireflies (West Bluff)", new Vector2(-30f, 6f), 18f, cyan, 25);
        Fireflies("Fireflies (Grove)", Grove, 22f, cyan, 35);
        Fireflies("Fireflies (Middle River)", new Vector2(2f, 34f), 24f, gold, 30);
        Fireflies("Fireflies (Upper Falls)", new Vector2(6f, 66f), 22f, green, 25);
        Fireflies("Fireflies (Lookout)", Lookout + new Vector2(0f, 8f), 20f, gold, 25);
        // Three more swarms where there were none: the east bank, the upper west tier and the far north.
        Fireflies("Fireflies (East Bank)", new Vector2(30f, 20f), 22f, violet, 25);
        Fireflies("Fireflies (Upper West)", new Vector2(-24f, 48f), 22f, gold, 25);
        Fireflies("Fireflies (North Falls)", new Vector2(4f, 90f), 22f, cyan, 22);

        // Around the player: a few drifting golden motes, and the rain.
        var controller = scene.GetRootGameObjects().Select(g => g.GetComponent<CharacterController>()).FirstOrDefault(c => c != null);
        if (controller != null)
        {
            foreach (var old in new[] { "Light Motes", "Light Rain" })
            {
                var t = controller.transform.Find(old);
                if (t) Object.DestroyImmediate(t.gameObject);
            }
            foreach (var old in new[] { "Spirit Wisps" })
            {
                var t = controller.transform.Find(old);
                if (t) Object.DestroyImmediate(t.gameObject);
            }
            Motes("Light Motes", controller.transform, new Vector3(0f, 1.5f, 0f), new Vector3(24f, 6f, 24f), 60, new Vector2(0.05f, 0.12f), gold, 0.15f);
            // Spirit wisps: bigger, softer orbs in the crystal colours drifting slowly round the player (one draw).
            var wisps = Motes("Spirit Wisps", controller.transform, new Vector3(0f, 2.5f, 4f), new Vector3(36f, 7f, 36f), 40, new Vector2(0.35f, 0.65f), Color.white, 0.35f);
            var wm = wisps.main;
            var wg = new Gradient();
            wg.SetKeys(new[] { new GradientColorKey(new Color(0.55f, 0.95f, 1f), 0f), new GradientColorKey(new Color(0.8f, 0.6f, 1f), 0.35f),
                               new GradientColorKey(new Color(1f, 0.6f, 0.9f), 0.65f), new GradientColorKey(new Color(1f, 0.85f, 0.45f), 1f) },
                       new[] { new GradientAlphaKey(0.75f, 0f), new GradientAlphaKey(0.75f, 1f) });
            wm.startColor = new ParticleSystem.MinMaxGradient(wg) { mode = ParticleSystemGradientMode.RandomColor };
            wm.startLifetime = new ParticleSystem.MinMaxCurve(8f, 13f);
            var wem = wisps.emission; wem.rateOverTime = 34f / 10.5f;
            BuildRain(controller.transform);
        }
    }

    /// <summary>WIP: the copied scene's player still carries V2's motes and rain; take them off.</summary>
    private static void RemovePlayerEffects(UnityEngine.SceneManagement.Scene scene)
    {
        var controller = scene.GetRootGameObjects().Select(g => g.GetComponent<CharacterController>()).FirstOrDefault(c => c != null);
        if (controller == null) return;
        foreach (var old in new[] { "Light Motes", "Light Rain", "Spirit Wisps" })
        {
            var t = controller.transform.Find(old);
            if (t) Object.DestroyImmediate(t.gameObject);
        }
    }

    /// <summary>Light rain around the player: thin stretched streaks, ~600 alive, one draw call.</summary>
    private static void BuildRain(Transform player)
    {
        var tex = MakeRainTexture();
        var mat = MistMaterial("V2 Rain", 0.55f, new Vector4(0.4f, 2.5f, 0f, 0f), tex);
        mat.SetFloat("_AmbientMix", 0.2f);
        var go = new GameObject("Light Rain");
        go.transform.SetParent(player, false);
        go.transform.localPosition = new Vector3(0f, 14f, 6f);
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = true; main.prewarm = true; main.playOnAwake = true;
        main.maxParticles = 700;
        main.startLifetime = 1.5f;
        main.startSpeed = 0f;
        main.startSize3D = true;
        main.startSizeX = new ParticleSystem.MinMaxCurve(0.025f, 0.04f);
        main.startSizeY = new ParticleSystem.MinMaxCurve(0.6f, 1.0f);
        main.startSizeZ = 1f;
        main.startColor = new Color(0.85f, 0.9f, 0.95f, 0.5f);
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.gravityModifier = 0f;
        var em = ps.emission; em.rateOverTime = 420f;
        var sh = ps.shape; sh.enabled = true; sh.shapeType = ParticleSystemShapeType.Box; sh.scale = new Vector3(34f, 1f, 34f);
        var vel = ps.velocityOverLifetime; vel.enabled = true; vel.space = ParticleSystemSimulationSpace.World;
        vel.x = new ParticleSystem.MinMaxCurve(0.6f, 1.0f); vel.y = new ParticleSystem.MinMaxCurve(-15f, -12f); vel.z = new ParticleSystem.MinMaxCurve(0.2f, 0.5f);
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = mat;
        // Vertical billboard: streaks stay upright on screen (no stretched-billboard cost or flicker).
        r.renderMode = ParticleSystemRenderMode.VerticalBillboard;
        r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        ps.Play();
    }

    // ==========================================================================================
    // Player, spawn points, old loader list
    // ==========================================================================================

    private static void SetUpPlayer(UnityEngine.SceneManagement.Scene scene, Terrain terrain)
    {
        var controller = scene.GetRootGameObjects().Select(r => r.GetComponent<CharacterController>()).FirstOrDefault(c => c != null);
        if (controller == null) { Debug.LogWarning("[OuterGardenV2] No player CharacterController found."); return; }
        var hover = controller.GetComponent<HoverLocomotion>() ?? controller.gameObject.AddComponent<HoverLocomotion>();
        hover.waterLevel = LowestWater; // the upper tiers' water is found through the water mesh's collider
        hover.hoverHeight = 0.8f;
        hover.boundaryHalfSize = PlayHalf;
        hover.boundaryCentre = Vector2.zero;
        hover.boundarySoftZone = 16f;

        float ground = Ground(terrain, PlayerStart.x, PlayerStart.y);
        float feet = controller.height * 0.5f - controller.center.y;
        controller.transform.position = new Vector3(PlayerStart.x, ground + hover.hoverHeight + feet, PlayerStart.y);
        // Look up the gorge: the pool, the gorge falls and the upper falls beyond.
        var look = new Vector2(-1f, 20f) - PlayerStart;
        controller.transform.rotation = Quaternion.Euler(0f, Mathf.Atan2(look.x, look.y) * Mathf.Rad2Deg, 0f);

        var rain = controller.transform.Find("RainHard");
        if (rain) rain.gameObject.SetActive(false); // replaced by the lighter "Light Rain"
        foreach (var ui in Object.FindObjectsByType<InspectorModeUI>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            ui.gameObject.SetActive(false);
    }

    private static void SetUpSpawnPoints(Terrain terrain)
    {
        var mgr = Object.FindFirstObjectByType<FellowshipVisualizationManager>(FindObjectsInactive.Include);
        if (mgr == null || mgr.spawnPointsParent == null) return;
        var points = mgr.spawnPointsParent.Cast<Transform>().ToList();
        mgr.spawnPointsParent.position = Vector3.zero;
        // Around the lookout, facing the gorge, and a few on the banks of the lower pool.
        var spots = new List<Vector2>();
        for (int i = 0; i < 7; i++)
        {
            float a = Mathf.Lerp(-150f, 150f, i / 6f) * Mathf.Deg2Rad;
            spots.Add(Lookout + new Vector2(Mathf.Sin(a), -Mathf.Cos(a)) * -11f);
        }
        spots.Add(new Vector2(20f, -14f));
        spots.Add(new Vector2(18f, 2f));
        spots.Add(new Vector2(-30f, -8f));
        var centre = new Vector2(0f, -4f);
        for (int i = 0; i < points.Count; i++)
        {
            var s = spots[i % spots.Count];
            float y = Ground(terrain, s.x, s.y) + FellowCardHeight;
            points[i].position = new Vector3(s.x, y, s.y);
            var toCentre = new Vector3(centre.x - s.x, 0, centre.y - s.y);
            if (toCentre.sqrMagnitude > 0.01f) points[i].rotation = Quaternion.LookRotation(toCentre);
        }
    }

    private static void DisableOldOcclusionList()
    {
        var occ = Object.FindFirstObjectByType<OcclusionCullingManager>(FindObjectsInactive.Include);
        if (occ == null) return;
        occ.managedMeshes.Clear();
        EditorUtility.SetDirty(occ);
    }

    // ==========================================================================================
    // Import settings for phones (only textures of this scene's own mobile materials)
    // ==========================================================================================

    private static void OptimizeImports()
    {
        var textures = new HashSet<string>();
        foreach (var m in materialCache.Values.Distinct().Where(m => m && m.shader && m.shader.name == MobileShaderName))
            foreach (var p in new[] { "_BaseMap", "_LeafMap", "_TopMap", "_EmissionMap" })
            {
                var t = m.GetTexture(p);
                if (t != null) textures.Add(AssetDatabase.GetAssetPath(t));
            }
        foreach (var l in AssetDatabase.FindAssets("t:TerrainLayer", new[] { Art + "/Terrain" }))
        {
            var layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(AssetDatabase.GUIDToAssetPath(l));
            if (layer && layer.diffuseTexture) textures.Add(AssetDatabase.GetAssetPath(layer.diffuseTexture));
            if (layer && layer.normalMapTexture) textures.Add(AssetDatabase.GetAssetPath(layer.normalMapTexture));
        }
        textures.Add(Art + "/Textures/Rune Glyphs.png");

        AssetDatabase.StartAssetEditing();
        int changed = 0;
        try
        {
            foreach (var path in textures)
            {
                // ToonScapes textures are shared with the main scene and already have their own phone limits.
                if (!path.StartsWith("Assets/") || path.Contains("/ToonScapes/")) continue;
                var ti = AssetImporter.GetAtPath(path) as TextureImporter;
                if (ti == null) continue;
                bool dirty = false;
                foreach (var platform in new[] { "Android", "iPhone" })
                {
                    var s = ti.GetPlatformTextureSettings(platform);
                    int max = Mathf.Min(1024, s.overridden ? s.maxTextureSize : ti.maxTextureSize);
                    if (!s.overridden || s.maxTextureSize != max || s.format != TextureImporterFormat.ASTC_6x6)
                    {
                        s.overridden = true;
                        s.maxTextureSize = max;
                        s.format = TextureImporterFormat.ASTC_6x6;
                        s.compressionQuality = 50;
                        ti.SetPlatformTextureSettings(s);
                        dirty = true;
                    }
                }
                if (dirty) { ti.SaveAndReimport(); changed++; }
            }
        }
        finally { AssetDatabase.StopAssetEditing(); }
        Debug.Log($"[OuterGardenV2] Phone import settings: {changed} of {textures.Count} textures updated.");
    }
}
