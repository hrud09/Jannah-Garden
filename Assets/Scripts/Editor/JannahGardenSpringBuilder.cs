using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;
using Random = System.Random;

/// <summary>
/// Dresses the main game scene (Jannah Garden) with the ToonScapes Spring Isles art, mobile-first:
///
///  * GROUND: the terrain gets its own copy of the terrain data (the original asset, the backup scene and
///    the Zaman working scene keep the old one) with Spring Isles textures. 7 layers become 4 (grass,
///    path earth, sand, stone), so URP draws the terrain in one pass, not two. The painted grass / path /
///    sand weights are kept exactly, so GardenPathfinder's road layer (index 1) and the editor region
///    tools (indices 0-2) still work.
///  * RIM: the "Outer Wilds" fir rows outside the boundary walls are replaced by Spring Isles groves
///    (green springleaf/broadleaf, pink blossom, amber accents), shrubs, bushes and rock outcrops. They
///    are outside the walls, so they need no colliders.
///  * LAKE: water lilies; shore trees/stones only where the shore is free (today it is all build area,
///    paths or jungle, so the planner places none there). Any shore item keeps its colliders.
///  * MOUNTAINS: eight Spring Isles background massifs 6.5-12.5 km out close the horizon around the island
///    (Jannah/Environment/Skyline Mountains: depth from FarLandsDepth.hlsl, so the phone's 170 m far clip
///    never cuts them; merged per texture, ~5.6k triangles and 4 draw calls in total).
///  * FAR LANDS (JannahGardenFarLands): foothills, a mountain ring and a 2D-sprite background forest from
///    the terrain edge out to ~3.3 km, so the map never looks cut off from the air (Pegasus).
///  * PERFORMANCE: all new scenery is GPU-instanced (InstancedSceneryRenderer), with simplified "far"
///    meshes made by Unity's Mesh LOD generator. It follows the AdaptivePerformanceController tiers.
///  * EXISTING FOLIAGE (separate, one-way menu "Convert Existing Foliage To GPU Instancing"): the jungle
///    and scattered foliage render through one InstancedSceneryRenderer using their original LOD switch
///    distances; colliders, triggers, particles, lights and animated objects stay as they were.
///
/// Nothing is placed in a GardenAreaMap build area, on a path, in the water or on an existing collider.
/// Tools > Environment > Jannah Garden Spring > Apply To Main Scene rebuilds the dressing (deterministic);
/// it replaces only "Environment/Spring Isles Dressing" and its own assets in Assets/Art/Jannah Garden Spring.
/// Backup of the original scene: Assets/Scenes/Backups/Jannah Garden (Backup 2026-12-10, before Spring Isles).unity
/// </summary>
public static class JannahGardenSpringBuilder
{
    private const string ScenePath = "Assets/Scenes/Jannah Garden.unity";
    private const string Dir = "Assets/Art/Jannah Garden Spring";
    private const string TerrainDir = Dir + "/Terrain";
    private const string FarDir = Dir + "/Far Meshes";
    private const string SkyDir = Dir + "/Skyline";
    private const string DataPath = Dir + "/JannahGardenSpring_Scenery.asset";
    private const string OriginalTerrainData = "Assets/3D Assets/Idyllic Fantasy Nature/Demo/Settings/Jannah Garden Terrain Data.asset";
    private const string SpringTerrainData = TerrainDir + "/Jannah Garden Terrain Data (Spring).asset";
    private const string AreaMapPath = "Assets/Resources/Placement/GardenAreaMap.asset";
    private const string TS = "Assets/Packs and Plugins/ToonScapes/Spring Isles/";
    private const string TSPrefabs = TS + "Prefabs/";
    private const string TSTerrain = TS + "Terrain/Terrain Textures/";
    private const string TSBackground = TS + "Textures/Background/";
    private const string RootName = "Spring Isles Dressing";
    private const int Seed = 1210;

    public static string LastReport = "";

    // ==========================================================================================
    // Palettes
    // ==========================================================================================

    private static readonly string[] GreenTrees =
    {
        "Vegetation/Trees/TSI_Springleaf_Tree_02A", "Vegetation/Trees/TSI_Springleaf_Tree_03A", "Vegetation/Trees/TSI_Springleaf_Tree_04A",
        "Vegetation/Trees/TSI_Broadleaf_Tree_02A", "Vegetation/Trees/TSI_Broadleaf_Tree_03A", "Vegetation/Trees/TSI_Broadleaf_Tree_05A",
        "Vegetation/Trees/TSI_Broadleaf_Tree_06A",
    };
    private static readonly string[] BlossomTrees =
    {
        "Vegetation/Trees/TSI_Blossom_Tree_01A", "Vegetation/Trees/TSI_Blossom_Tree_02A", "Vegetation/Trees/TSI_Blossom_Tree_03A",
    };
    private static readonly string[] AmberTrees =
    {
        "Vegetation/Trees/TSI_Amberleaf_Tree_02A", "Vegetation/Trees/TSI_Amberleaf_Tree_03A",
    };
    private static readonly string[] GreenShrubs =
    {
        "Vegetation/Trees/TSI_Springleaf_Shrub_01A", "Vegetation/Trees/TSI_Broadleaf_Shrub_01A",
        "Vegetation/Plants & Flowers/TSI_Bush_01A", "Vegetation/Plants & Flowers/TSI_Bush_02A", "Vegetation/Plants & Flowers/TSI_Flower_Bush_01A",
    };
    private static readonly string[] BlossomShrubs =
    {
        "Vegetation/Trees/TSI_Blossom_Shrub_01A", "Vegetation/Plants & Flowers/TSI_Blossom_Bush_01A", "Vegetation/Plants & Flowers/TSI_Flower_Bush_02A",
        "Vegetation/Plants & Flowers/TSI_Bush_01B",
    };
    private static readonly string[] AmberShrubs =
    {
        "Vegetation/Trees/TSI_Amberleaf_Shrub_01A", "Vegetation/Plants & Flowers/TSI_Amberleaf_Bush_01A", "Vegetation/Plants & Flowers/TSI_Bush_02B",
    };
    private static readonly string[] MediumRocks =
    {
        "Rocks/TSI_Rock_Medium_01A", "Rocks/TSI_Rock_Medium_02A", "Rocks/TSI_Rock_Medium_03A", "Rocks/TSI_Rock_Small_01A", "Rocks/TSI_Rock_Small_02A",
    };
    private static readonly string[] LargeRocks =
    {
        "Rocks/TSI_Rock_Large_02A", "Rocks/TSI_Rock_Large_03A", "Rocks/TSI_Rock_Large_04A", "Rocks/TSI_Rock_Large_05A",
    };
    private static readonly string[] Lilies =
    {
        "Vegetation/Water Vegetation/TSI_Water_Lily_01A", "Vegetation/Water Vegetation/TSI_Water_Lily_02A", "Vegetation/Water Vegetation/TSI_Water_Lily_03A",
        "Vegetation/Water Vegetation/TSI_Water_Lily_04A", "Vegetation/Water Vegetation/TSI_Water_Lily_08A", "Vegetation/Water Vegetation/TSI_Water_Lily_09A",
        "Vegetation/Water Vegetation/TSI_Water_Lily_Flower_01A", "Vegetation/Water Vegetation/TSI_Water_Lily_Flower_02A",
    };

    /// <summary>
    /// Mountain massifs around the horizon. Each Spring Isles background tile is a ~10 km massif, highest at
    /// its centre and falling to nothing at its edge, so the island sits OUTSIDE them: each copy is placed
    /// at (angle, distance) from the island centre. Same tile type appears on opposite sides, so the merged
    /// mesh per texture always encloses the island (never frustum-culled) and the horizon is closed.
    /// </summary>
    private static readonly (string prefab, float angle, float distance, float xz, float y, float yaw, float haze)[] Massifs =
    {
        ("Background/TSI_BG_Mountain_02A", 30f, 12000f, 1.0f, 0.65f, 0f, 0.50f),
        ("Background/TSI_BG_Mountain_02A", 210f, 12500f, 1.0f, 0.60f, 140f, 0.50f),
        ("Background/TSI_BG_Mountain_03A", 75f, 10500f, 1.0f, 0.75f, 40f, 0.44f),
        ("Background/TSI_BG_Mountain_03A", 255f, 10000f, 0.9f, 0.75f, 200f, 0.44f),
        ("Background/TSI_BG_Mountain_01A", 120f, 9000f, 1.0f, 0.90f, 90f, 0.38f),
        ("Background/TSI_BG_Mountain_01A", 300f, 9500f, 1.0f, 0.85f, 260f, 0.38f),
        ("Background/TSI_BG_Hill_01A", 165f, 6500f, 0.8f, 1.10f, 10f, 0.30f),
        ("Background/TSI_BG_Hill_01A", 345f, 6800f, 0.8f, 1.10f, 170f, 0.30f),
    };
    public static Color HazeColor = new Color(0.62f, 0.79f, 0.93f);
    public static float SkylineBaseY = -150f;
    public static Color GrassHealthy = new Color(0.45f, 0.80f, 0.32f);
    public static Color GrassDry = new Color(0.60f, 0.78f, 0.30f);

    // ==========================================================================================
    // Entry point
    // ==========================================================================================

    [MenuItem("Tools/Environment/Jannah Garden Spring/Apply To Main Scene")]
    public static void Apply()
    {
        if (EditorApplication.isPlaying) { Debug.LogError("[Jannah Garden Spring] Exit Play mode first."); return; }
        var report = new StringBuilder();
        var t0 = DateTime.Now;

        var scene = SceneManager.GetActiveScene();
        if (scene.path != ScenePath) scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        InstancedSceneryBaker.EnsureFolder(TerrainDir);
        InstancedSceneryBaker.EnsureFolder(FarDir);
        InstancedSceneryBaker.EnsureFolder(SkyDir);

        var env = scene.GetRootGameObjects().First(g => g.name == "Environment").transform;
        var terrain = Object.FindFirstObjectByType<Terrain>();

        ApplyTerrain(terrain, report);

        var outer = env.Find("Scattered Foliage/Outer Wilds");
        if (outer)
        {
            report.AppendLine($"Removed 'Outer Wilds' ({outer.GetComponentsInChildren<Renderer>(true).Length} renderers: IFN firs, willows, bushes, rocks)");
            Object.DestroyImmediate(outer.gameObject);
        }

        int cleared = ClearWaterfallArea(env);
        if (cleared > 0) report.AppendLine($"Waterfall clearing: removed {cleared} jungle objects standing in the pool / inside the gorge rocks");

        var old = env.Find(RootName);
        if (old) Object.DestroyImmediate(old.gameObject);
        foreach (var stray in scene.GetRootGameObjects().Where(g => g.name.StartsWith("__"))) Object.DestroyImmediate(stray); // editor prototypes / temp objects
        var root = new GameObject(RootName).transform;
        root.SetParent(env, false);

        // ---- plan placements ---------------------------------------------------------------------
        Physics.SyncTransforms();
        var ctx = new Ctx(terrain, AssetDatabase.LoadAssetAtPath<GardenAreaMap>(AreaMapPath), env);
        var plan = new List<Placement>();
        PlanRim(ctx, plan);
        PlanLake(ctx, plan);
        float waterfallLip = PlanWaterfall(ctx, plan);
        ctx.Dispose();
        foreach (var g in plan.GroupBy(p => p.group)) report.AppendLine($"  {g.Key}: {g.Count()}");

        // ---- simplified far meshes for every prefab used -----------------------------------------
        var prefabs = plan.Select(p => p.prefab).Distinct().ToList();
        var lastLodMeshes = prefabs.SelectMany(LastLodMeshes).Distinct().ToList();
        var far = InstancedSceneryBaker.SimplifiedMeshes(lastLodMeshes, 0.3f, 120, FarDir + "/Rim");
        var farByName = new Dictionary<string, Mesh>();
        foreach (var kv in far) if (kv.Key && kv.Value) farByName[kv.Key.name] = kv.Value;

        // ---- instantiate temporarily, bake to instancing data ------------------------------------
        var temp = new GameObject("__SpringTemp").transform;
        var colliderRoot = new GameObject("Colliders").transform;
        colliderRoot.SetParent(root, false);
        int colliders = 0;
        var collector = new InstancedSceneryBaker.Collector { MiddleSlotLastLod = true }; // rim scenery is only seen from beyond the walls
        var castLookup = new Dictionary<Transform, bool>();
        foreach (var p in plan)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(p.prefab, temp);
            go.transform.SetPositionAndRotation(p.position, p.rotation);
            go.transform.localScale = Vector3.one * p.scale;
            castLookup[go.transform] = p.castShadows;
            if (p.colliders)
            {
                var holder = new GameObject(p.prefab.name).transform;
                holder.SetParent(colliderRoot, false);
                colliders += InstancedSceneryBaker.CopyColliders(go.transform, holder);
                if (holder.childCount == 0) Object.DestroyImmediate(holder.gameObject);
            }
        }
        collector.AddHierarchy(temp,
            m => m && farByName.TryGetValue(m.name, out var f) ? f : null,
            r =>
            {
                var t = r.transform;
                while (t.parent != temp) t = t.parent;
                return castLookup.TryGetValue(t, out bool c) && c && r.shadowCastingMode != ShadowCastingMode.Off;
            });
        var data = collector.BuildData(DataPath);
        Object.DestroyImmediate(temp.gameObject);

        var sceneryGo = new GameObject("Scenery (GPU Instanced)");
        sceneryGo.transform.SetParent(root, false);
        var renderer = sceneryGo.AddComponent<InstancedSceneryRenderer>();
        renderer.data = data;
        renderer.shadowCasterDistance = 25f;
        renderer.minShadowCasterSize = 2.5f;
        renderer.maxLod0Distance = 15f;  // rim trees are only ever seen from beyond the walls
        renderer.maxLod1Distance = 45f;  // then the Mesh-LOD-simplified far meshes
        renderer.lod1PerMetre = 2.5f;
        renderer.Load();

        report.AppendLine($"Instanced scenery: {collector.SourceObjects} objects -> {data.batches.Length} batches, {data.cells.Length} cells, {data.matrixCount} instances");
        report.AppendLine($"Far meshes: {farByName.Count} simplified (Mesh LOD) in {FarDir}");
        report.AppendLine($"Colliders (lake shore only): {colliders}");

        // ---- jungle waterfall water (animated / transparent, so ordinary GameObjects) -----------
        BuildWaterfallWater(root, ctx.water, waterfallLip);
        report.AppendLine("Jungle waterfall: gorge rocks + plants (instanced, rocks with colliders), falling water, ripples, mist");

        // ---- mountains --------------------------------------------------------------------------
        int ringTris = BuildSkyline(root, report);
        report.AppendLine($"Skyline mountains: {Massifs.Length} massifs around the horizon, {ringTris} triangles total");

        // ---- surroundings: foothills, mountain ring and 2D background forest (JannahGardenFarLands) --
        JannahGardenFarLands.Build(root, terrain, report);

        // Current outputs live in Far Meshes/Rim, /Skyline and /Existing; anything directly in Far Meshes is
        // left over from earlier tuning passes and no longer referenced.
        int stale = 0;
        foreach (var guid in AssetDatabase.FindAssets("t:Mesh", new[] { FarDir }))
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            if (System.IO.Path.GetDirectoryName(path).Replace('\\', '/') != FarDir) continue;
            if (AssetDatabase.DeleteAsset(path)) stale++;
        }
        if (stale > 0) report.AppendLine($"Deleted {stale} stale mesh assets from earlier passes");

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        report.AppendLine($"Saved {ScenePath} in {(DateTime.Now - t0).TotalSeconds:F1}s");
        LastReport = report.ToString();
        Debug.Log("[Jannah Garden Spring] Done\n" + LastReport);
    }

    // ==========================================================================================
    // Existing foliage -> GPU instancing (one-time)
    // ==========================================================================================

    private const string FoliageDataPath = Dir + "/JannahGarden_ExistingFoliage_Scenery.asset";
    private const string FoliageRendererName = "Foliage (GPU Instanced)";
    private static readonly string[] FoliageRoots =
    {
        "Jungle/Path Trees", "Jungle/Forest Trees", "Jungle/Rocks", "Jungle/Undergrowth", "Jungle/Mushrooms", "Jungle/Lanterns",
        "Jungle/Dense Forest Trees", "Jungle/Dense Forest Undergrowth", "Jungle/Variety Trees", "Scattered Foliage",
    };

    private const string BackupScenePath = "Assets/Scenes/Backups/Jannah Garden (Backup 2026-12-10, before Spring Isles).unity";

    /// <summary>
    /// Moves the rendering of the existing jungle and scattered foliage (about 4,900 renderers and 2,700
    /// LODGroups that the CPU culls and LOD-selects every frame) to one InstancedSceneryRenderer. Colliders,
    /// triggers (BushLeafTrigger), particle systems, lights, impostor markers and every GameObject stay where
    /// they are; only MeshRenderer, MeshFilter and LODGroup components are removed. Objects with an Animator
    /// keep their renderers (their animation needs them).
    /// The instancing data is always (re)built from the untouched backup scene, so this can be re-run to
    /// retune; undo = restore the backup scene.
    /// </summary>
    [MenuItem("Tools/Environment/Jannah Garden Spring/Convert Existing Foliage To GPU Instancing")]
    public static void ConvertExistingFoliage()
    {
        if (EditorApplication.isPlaying) { Debug.LogError("[Jannah Garden Spring] Exit Play mode first."); return; }
        var scene = SceneManager.GetActiveScene();
        if (scene.path != ScenePath) { Debug.LogError("[Jannah Garden Spring] Open " + ScenePath + " first."); return; }
        var env = scene.GetRootGameObjects().First(g => g.name == "Environment").transform;

        // 1) Instancing data from the ORIGINAL objects in the backup scene (read-only, closed unsaved).
        var backup = EditorSceneManager.OpenScene(BackupScenePath, OpenSceneMode.Additive);
        InstancedSceneryData data;
        InstancedSceneryBaker.Collector collector;
        int animated;
        try
        {
            var benv = backup.GetRootGameObjects().First(g => g.name == "Environment").transform;
            var roots = FoliageRoots.Select(p => benv.Find(p)).Where(t => t).ToList();
            var skipped = new List<Renderer>();
            foreach (var root in roots)
                foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
                    if (r.enabled && r.GetComponentInParent<Animator>(true)) { r.enabled = false; skipped.Add(r); }
            animated = skipped.Count;

            var lastLods = roots.SelectMany(root => root.GetComponentsInChildren<LODGroup>(true))
                .SelectMany(lg => { var l = lg.GetLODs(); return l.Length > 0 ? l[l.Length - 1].renderers : new Renderer[0]; })
                .Where(r => r && r is MeshRenderer).Select(r => r.GetComponent<MeshFilter>()).Where(f => f && f.sharedMesh).Select(f => f.sharedMesh).Distinct().ToList();
            var far = InstancedSceneryBaker.SimplifiedMeshes(lastLods, 0.45f, 120, FarDir + "/Existing");
            var farByName = new Dictionary<string, Mesh>();
            foreach (var kv in far) if (kv.Key && kv.Value && kv.Value != kv.Key) farByName[kv.Key.name] = kv.Value;

            collector = new InstancedSceneryBaker.Collector { MiddleSlotSecondToLast = true };
            // The backup still has the 'Outer Wilds' fir rows that the Spring dressing replaced: leave them out.
            var outerWilds = benv.Find("Scattered Foliage/Outer Wilds");
            if (outerWilds) outerWilds.gameObject.SetActive(false);
            // ...and the jungle objects that stood where the waterfall gorge is now.
            foreach (var path in FoliageRoots.Where(p => p.StartsWith("Jungle/")))
            {
                var r = benv.Find(path);
                if (!r) continue;
                foreach (Transform o in r) if (InWaterfallClearing(o.position)) o.gameObject.SetActive(false);
            }
            foreach (var root in roots)
                collector.AddHierarchy(root, m => m && farByName.TryGetValue(m.name, out var f) ? f : null);
            data = collector.BuildData(FoliageDataPath);
        }
        finally { EditorSceneManager.CloseScene(backup, true); }
        SceneManager.SetActiveScene(scene);

        // 2) First run only: strip rendering components from the live objects.
        int removedR = 0, removedL = 0;
        var liveRoots = FoliageRoots.Select(p => env.Find(p)).Where(t => t).ToList();
        foreach (var root in liveRoots)
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (PrefabUtility.IsOutermostPrefabInstanceRoot(t.gameObject))
                    PrefabUtility.UnpackPrefabInstance(t.gameObject, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        foreach (var root in liveRoots)
        {
            foreach (var lg in root.GetComponentsInChildren<LODGroup>(true))
            {
                if (lg.GetComponentInParent<Animator>(true) || lg.GetComponentInChildren<Animator>(true)) continue;
                Object.DestroyImmediate(lg); removedL++;
            }
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.GetComponentInParent<Animator>(true)) continue;
                var mf = r.GetComponent<MeshFilter>();
                Object.DestroyImmediate(r);
                if (mf) Object.DestroyImmediate(mf);
                removedR++;
            }
        }

        ClearWaterfallArea(env); // keep the waterfall clearing empty in the live scene too

        // 3) The renderer, tuned to match the original LODGroups (LOD bias 0.6) and MobileEnvironmentOptimizer's
        //    bands (small ~28 m, medium ~50 m, large ~125 m; no shadows for small and medium objects).
        var holder = env.Find("Jungle/" + FoliageRendererName);
        var go = holder ? holder.gameObject : new GameObject(FoliageRendererName);
        go.transform.SetParent(env.Find("Jungle"), false);
        var ir = go.GetComponent<InstancedSceneryRenderer>() ?? go.AddComponent<InstancedSceneryRenderer>();
        ir.data = data;
        ir.lod0PerMetre = 0.9f;
        ir.lod1PerMetre = 5f;
        ir.cullPerMetre = 8f;
        ir.minLod0Distance = 3f;
        ir.minLod1Distance = 10f;
        ir.minCullDistance = 26f;
        ir.maxLod0Distance = 15f;
        ir.maxLod1Distance = 80f;
        ir.shadowCasterDistance = 25f;
        ir.minShadowCasterSize = 4f;
        ir.Load();

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        LastReport = $"Existing foliage -> GPU instancing: {collector.SourceObjects} objects, {collector.SourceRenderers} renderers -> " +
                     $"{data.batches.Length} batches / {data.cells.Length} cells (data from the backup scene). " +
                     $"Removed now: {removedR} MeshRenderers, {removedL} LODGroups. Animated renderers kept as GameObjects: {animated}.";
        Debug.Log("[Jannah Garden Spring] " + LastReport);
    }
    // ==========================================================================================
    // Terrain
    // ==========================================================================================

    private static void ApplyTerrain(Terrain terrain, StringBuilder report)
    {
        var original = AssetDatabase.LoadAssetAtPath<TerrainData>(OriginalTerrainData);
        var td = terrain.terrainData;
        if (AssetDatabase.GetAssetPath(td) != SpringTerrainData)
        {
            if (!AssetDatabase.LoadAssetAtPath<TerrainData>(SpringTerrainData))
                AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(td), SpringTerrainData);
            td = AssetDatabase.LoadAssetAtPath<TerrainData>(SpringTerrainData);
            terrain.terrainData = td;
            var tc = terrain.GetComponent<TerrainCollider>();
            if (tc) tc.terrainData = td;
            report.AppendLine($"Terrain now uses its own copy: {SpringTerrainData} (original untouched)");
        }

        var layers = new[]
        {
            Layer("Spring Grass", "TSI_Terrain_Grass_01D", "TSI_Terrain_Grass_01N", 5f, new Color(1.2f, 1.24f, 1.0f)),
            Layer("Spring Path Earth", "TSI_Terrain_Earth_01D", "TSI_Terrain_Earth_01N", 6f, new Color(1.55f, 1.18f, 0.86f)),
            Layer("Spring Sand", "TSI_Terrain_Sand_01D", "TSI_Terrain_Sand_01N", 3f, new Color(1.45f, 1.25f, 0.92f)),
            Layer("Spring Stone", "TSI_Terrain_Stone_01D", "TSI_Terrain_Stone_01N", 6f, new Color(1.1f, 1.08f, 1.02f)),
        };

        // Always rebuild the 4-channel paint from the ORIGINAL 7-layer paint, so re-running is exact.
        int w = original.alphamapWidth, h = original.alphamapHeight;
        var src = original.GetAlphamaps(0, 0, w, h);
        int L = src.GetLength(2);
        var dst = new float[h, w, 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float A(int l) => l < L ? src[y, x, l] : 0f;
                dst[y, x, 0] = A(0) + A(4);          // grass + forest floor
                dst[y, x, 1] = A(1) + A(3);          // path dirt + dirt-stone (both count as road)
                dst[y, x, 2] = A(2);                 // sand
                dst[y, x, 3] = A(5) + A(6);          // cobble + rock
            }
        td.terrainLayers = layers;
        td.alphamapResolution = original.alphamapResolution;
        td.SetAlphamaps(0, 0, dst);

        // Grass and flower details: retint toward the Spring grass so the blades sit on the new ground.
        var protos = td.detailPrototypes;
        for (int i = 0; i < protos.Length; i++)
        {
            if (!protos[i].prototype || !protos[i].prototype.name.StartsWith("Grass_")) continue; // flowers keep their colours
            protos[i].healthyColor = GrassHealthy;
            protos[i].dryColor = GrassDry;
        }
        td.detailPrototypes = protos;
        EditorUtility.SetDirty(td);
        AssetDatabase.SaveAssets();
        report.AppendLine("Terrain: 7 -> 4 layers (one URP terrain pass), Spring Isles grass / path earth / sand / stone; grass details retinted");
    }

    private static TerrainLayer Layer(string name, string diffuse, string normal, float tile, Color tint)
    {
        string path = $"{TerrainDir}/{name}.terrainlayer";
        var l = AssetDatabase.LoadAssetAtPath<TerrainLayer>(path);
        if (!l) { l = new TerrainLayer(); AssetDatabase.CreateAsset(l, path); }
        l.diffuseTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(TSTerrain + diffuse + ".tga");
        l.normalMapTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(TSTerrain + normal + ".tga");
        l.normalScale = 0.6f;
        l.tileSize = new Vector2(tile, tile);
        l.tileOffset = Vector2.zero;
        l.diffuseRemapMin = Vector4.zero;
        l.diffuseRemapMax = new Vector4(tint.r, tint.g, tint.b, 1f);
        l.metallic = 0f;
        l.smoothness = 0f;
        EditorUtility.SetDirty(l);
        return l;
    }

    // ==========================================================================================
    // Placement
    // ==========================================================================================

    private class Placement
    {
        public GameObject prefab;
        public Vector3 position;
        public Quaternion rotation;
        public float scale;
        public bool colliders;
        public bool castShadows;
        public string group;
    }

    private class Ctx
    {
        public readonly Terrain terrain;
        public readonly TerrainData td;
        public readonly GardenAreaMap map;
        public readonly float[,,] alpha;
        public readonly int aw, ah;
        public readonly Rect play;
        public readonly Bounds lake;
        public readonly float water;
        public readonly Random rng = new Random(Seed);
        public readonly List<(Vector3 p, float r)> taken = new List<(Vector3, float)>();
        private readonly Transform boundary;
        private readonly Collider[] hits = new Collider[64];

        public Ctx(Terrain t, GardenAreaMap areaMap, Transform env)
        {
            terrain = t;
            td = t.terrainData;
            map = areaMap;
            aw = td.alphamapWidth; ah = td.alphamapHeight;
            alpha = td.GetAlphamaps(0, 0, aw, ah);
            boundary = env.Find("Boundary Colliders");
            float minX = 0, maxX = 200, minZ = 0, maxZ = 200;
            if (boundary)
            {
                var walls = boundary.GetComponentsInChildren<BoxCollider>();
                // Only the long edge walls: short ones (the notch round Public Space's north arm) don't move the edge.
                var xs = walls.Where(b => b.bounds.size.x < 5f && b.bounds.size.z > 50f).Select(b => b.bounds.center.x).OrderBy(v => v).ToList();
                var zs = walls.Where(b => b.bounds.size.z < 5f && b.bounds.size.x > 50f).Select(b => b.bounds.center.z).OrderBy(v => v).ToList();
                if (xs.Count >= 2) { minX = xs.First(); maxX = xs.Last(); }
                if (zs.Count >= 2) { minZ = zs.First(); maxZ = zs.Last(); }
            }
            play = Rect.MinMaxRect(minX, minZ, maxX, maxZ);
            var lakeR = env.Find("Water/Lake")?.GetComponent<Renderer>();
            lake = lakeR ? lakeR.bounds : new Bounds();
            water = lakeR ? lakeR.bounds.max.y : -999f;
            // Exact water footprint: a temporary collider on the lake surface mesh (the bounding box would also
            // cover most of the beach). Removed again in Dispose().
            var lakeMesh = lakeR ? lakeR.GetComponent<MeshFilter>()?.sharedMesh : null;
            if (lakeMesh)
            {
                var probe = new GameObject("__LakeProbe") { hideFlags = HideFlags.HideAndDontSave, layer = 2 };
                probe.transform.SetPositionAndRotation(lakeR.transform.position, lakeR.transform.rotation);
                probe.transform.localScale = lakeR.transform.lossyScale;
                lakeProbe = probe.AddComponent<MeshCollider>();
                lakeProbe.sharedMesh = lakeMesh;
                Physics.SyncTransforms();
            }
        }

        private readonly MeshCollider lakeProbe;

        public void Dispose()
        {
            if (lakeProbe) Object.DestroyImmediate(lakeProbe.gameObject);
        }

        public float Rand(float a, float b) => a + (float)rng.NextDouble() * (b - a);
        public T Pick<T>(IList<T> list) => list[rng.Next(list.Count)];
        public Vector3 Size => td.size;
        public float Height(float x, float z) => terrain.SampleHeight(new Vector3(x, 0, z)) + terrain.transform.position.y;
        public float Steepness(float x, float z) => td.GetSteepness(x / td.size.x, z / td.size.z);

        public float Road(float x, float z)
        {
            int ax = Mathf.Clamp((int)(x / td.size.x * aw), 0, aw - 1), ay = Mathf.Clamp((int)(z / td.size.z * ah), 0, ah - 1);
            return alpha[ay, ax, 1];
        }

        public bool NearRoad(float x, float z, float r)
        {
            if (Road(x, z) > 0.2f) return true;
            for (int i = 0; i < 8; i++)
            {
                float a = i * Mathf.PI / 4f;
                if (Road(x + Mathf.Cos(a) * r, z + Mathf.Sin(a) * r) > 0.2f) return true;
            }
            return false;
        }

        public bool InLakeBox(float x, float z, float pad) =>
            x > lake.min.x - pad && x < lake.max.x + pad && z > lake.min.z - pad && z < lake.max.z + pad;

        public bool IsWater(float x, float z)
        {
            if (!InLakeBox(x, z, 0f)) return false;
            if (lakeProbe) return lakeProbe.Raycast(new Ray(new Vector3(x, water + 20f, z), Vector3.down), out _, 40f) && Height(x, z) < water - 0.02f;
            return Height(x, z) < water - 0.05f;
        }

        public bool BuildArea(float x, float z) => map != null && map.SlotAt(new Vector3(x, 0, z)) != GardenAreaMap.NoArea;

        public bool InPlay(float x, float z, float pad) => x > play.xMin - pad && x < play.xMax + pad && z > play.yMin - pad && z < play.yMax + pad;

        /// <summary>True if an existing (non-terrain, non-boundary) collider is within r of the ground point.</summary>
        public bool Occupied(Vector3 p, float r)
        {
            int n = Physics.OverlapCapsuleNonAlloc(p + Vector3.up * 0.3f, p + Vector3.up * 3f, r, hits, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var c = hits[i];
                if (c is TerrainCollider) continue;
                if (boundary && c.transform.IsChildOf(boundary)) continue;
                if (c == lakeProbe) continue;
                return true;
            }
            return false;
        }

        public bool Spaced(Vector3 p, float r)
        {
            foreach (var (q, qr) in taken)
            {
                float d = Mathf.Max(r, qr);
                if ((new Vector2(p.x - q.x, p.z - q.z)).sqrMagnitude < d * d) return false;
            }
            return true;
        }

        public float Grove(float x, float z) => Mathf.PerlinNoise(x * 0.022f + 13.1f, z * 0.022f + 7.7f);
    }

    private static GameObject P(string rel)
    {
        var go = AssetDatabase.LoadAssetAtPath<GameObject>(TSPrefabs + rel + ".prefab");
        if (!go) throw new Exception("Missing prefab " + rel);
        return go;
    }

    private static float PrefabHeight(GameObject prefab)
    {
        var rs = prefab.GetComponentsInChildren<Renderer>();
        if (rs.Length == 0) return 1f;
        var b = rs[0].bounds; foreach (var r in rs) b.Encapsulate(r.bounds);
        return b.size.y;
    }

    private static void Add(Ctx c, List<Placement> plan, GameObject prefab, Vector3 ground, float scale, float sink, bool colliders, bool shadows, string group, float spacing)
    {
        var pos = ground - Vector3.up * sink;
        plan.Add(new Placement
        {
            prefab = prefab, position = pos, rotation = Quaternion.Euler(0, c.Rand(0, 360), 0), scale = scale,
            colliders = colliders, castShadows = shadows, group = group,
        });
        c.taken.Add((ground, spacing));
    }

    /// <summary>Groves, shrubs and rock outcrops on the decorative rim outside the boundary walls.</summary>
    private static void PlanRim(Ctx c, List<Placement> plan)
    {
        var size = c.Size;
        const float edge = 1.5f;

        bool RimPoint(float x, float z, float r, out Vector3 g)
        {
            g = default;
            if (x < edge || z < edge || x > size.x - edge || z > size.z - edge) return false;
            if (c.InPlay(x, z, 0.5f)) return false;
            if (c.BuildArea(x, z) || c.NearRoad(x, z, r * 0.6f) || c.InLakeBox(x, z, 2f)) return false;
            if (c.Steepness(x, z) > 48f) return false;
            g = new Vector3(x, c.Height(x, z), z);
            if (c.Occupied(g, r * 0.6f)) return false;
            return c.Spaced(g, r);
        }

        // Rock outcrops along the outer edge: big boulders sunk into the rim hills.
        for (float z = 6; z < size.z; z += 16f)
            for (float x = 6; x < size.x; x += 16f)
            {
                float px = x + c.Rand(-7f, 7f), pz = z + c.Rand(-7f, 7f);
                float toEdge = Mathf.Min(Mathf.Min(px, size.x - px), Mathf.Min(pz, size.z - pz));
                if (toEdge > 12f || c.rng.NextDouble() > 0.8) continue;
                if (!RimPoint(px, pz, 7f, out var g)) continue;
                var prefab = P(c.Pick(LargeRocks));
                float scale = c.Rand(0.38f, 0.62f);
                float hgt = PrefabHeight(prefab) * scale;
                Add(c, plan, prefab, g, scale, hgt * 0.22f, false, true, "Rim rock outcrops", 7f);
            }

        // Trees: jittered 9 m grid, groves chosen by low-frequency noise so colours come in clumps.
        for (float z = 4; z < size.z; z += 8f)
            for (float x = 4; x < size.x; x += 8f)
            {
                float px = x + c.Rand(-3f, 3f), pz = z + c.Rand(-3f, 3f);
                if (c.rng.NextDouble() > 0.9) continue;
                if (!RimPoint(px, pz, 6.5f, out var g)) continue;
                float grove = c.Grove(px, pz);
                string[] pal = grove < 0.45f ? GreenTrees : grove < 0.64f ? BlossomTrees : grove < 0.72f ? GreenTrees : AmberTrees;
                var prefab = P(c.Pick(pal));
                float hgt = PrefabHeight(prefab);
                float scale = Mathf.Clamp(c.Rand(11f, 16f) / Mathf.Max(6f, hgt), 0.55f, 1.15f);
                Add(c, plan, prefab, g, scale, 0.25f + c.Steepness(px, pz) * 0.02f, false, true, "Rim trees", 6.5f);
            }

        // Shrubs and bushes, matching the grove colour, filling between trees.
        for (float z = 3; z < size.z; z += 5.5f)
            for (float x = 3; x < size.x; x += 5.5f)
            {
                float px = x + c.Rand(-2f, 2f), pz = z + c.Rand(-2f, 2f);
                if (c.rng.NextDouble() > 0.42) continue;
                if (!RimPoint(px, pz, 2.6f, out var g)) continue;
                float grove = c.Grove(px, pz);
                string[] pal = grove < 0.45f ? GreenShrubs : grove < 0.64f ? BlossomShrubs : grove < 0.72f ? GreenShrubs : AmberShrubs;
                Add(c, plan, P(c.Pick(pal)), g, c.Rand(0.8f, 1.15f), 0.1f, false, false, "Rim shrubs", 2.6f);
            }

        // Scattered medium / small rocks.
        for (float z = 5; z < size.z; z += 10f)
            for (float x = 5; x < size.x; x += 10f)
            {
                float px = x + c.Rand(-4f, 4f), pz = z + c.Rand(-4f, 4f);
                if (c.rng.NextDouble() > 0.3) continue;
                if (!RimPoint(px, pz, 2.2f, out var g)) continue;
                Add(c, plan, P(c.Pick(MediumRocks)), g, c.Rand(0.7f, 1.2f), 0.25f, false, true, "Rim rocks", 2.2f);
            }
    }

    /// <summary>Blossom trees, flower bushes and stones on the no-build lake shore; lilies on the water.</summary>
    private static void PlanLake(Ctx c, List<Placement> plan)
    {
        if (c.water < -100f) return;
        var lb = c.lake;

        bool NearWater(float x, float z, float within)
        {
            for (int i = 0; i < 12; i++)
            {
                float a = i * Mathf.PI / 6f;
                for (float d = 2f; d <= within; d += 2f)
                    if (c.IsWater(x + Mathf.Cos(a) * d, z + Mathf.Sin(a) * d)) return true;
            }
            return false;
        }

        bool ShorePoint(float x, float z, float r, float within, out Vector3 g)
        {
            g = default;
            if (!c.InLakeBox(x, z, 16f) || c.IsWater(x, z)) return false;
            float hgt = c.Height(x, z);
            // (IsWater above already rejects points under the water surface; dry beach right at water level is fine)
            for (int i = 0; i < 6; i++) { float a = i * Mathf.PI / 3f; if (c.IsWater(x + Mathf.Cos(a) * 1.5f, z + Mathf.Sin(a) * 1.5f)) return false; }
            if (c.BuildArea(x, z) || c.NearRoad(x, z, Mathf.Min(r, 4.5f))) return false;
            if (c.Steepness(x, z) > 30f) return false;
            if (!NearWater(x, z, within)) return false;
            g = new Vector3(x, hgt, z);
            if (c.Occupied(g, r)) return false;
            return c.Spaced(g, r);
        }

        int trees = 0, bushes = 0, stones = 0, lilies = 0;
        var pts = new List<Vector2>();
        for (float z = lb.min.z - 16f; z < lb.max.z + 16f; z += 3f)
            for (float x = lb.min.x - 16f; x < lb.max.x + 16f; x += 3f)
                pts.Add(new Vector2(x + c.Rand(-1.2f, 1.2f), z + c.Rand(-1.2f, 1.2f)));
        pts = pts.OrderBy(_ => c.rng.Next()).ToList();

        foreach (var p in pts)
        {
            if (trees >= 7) break;
            if (!ShorePoint(p.x, p.y, 7f, 14f, out var g)) continue;
            var prefab = P(c.Pick(new[] { "Vegetation/Trees/TSI_Blossom_Tree_02A", "Vegetation/Trees/TSI_Blossom_Tree_03A" }));
            Add(c, plan, prefab, g, c.Rand(0.55f, 0.72f), 0.2f, true, true, "Lake blossom trees", 7f);
            trees++;
        }
        foreach (var p in pts)
        {
            if (bushes >= 18) break;
            if (!ShorePoint(p.x, p.y, 2.4f, 9f, out var g)) continue;
            var prefab = P(c.Pick(new[] { "Vegetation/Plants & Flowers/TSI_Flower_Bush_01A", "Vegetation/Plants & Flowers/TSI_Flower_Bush_02A", "Vegetation/Plants & Flowers/TSI_Blossom_Bush_01A" }));
            Add(c, plan, prefab, g, c.Rand(0.75f, 1.05f), 0.1f, false, false, "Lake flower bushes", 2.4f);
            bushes++;
        }
        foreach (var p in pts)
        {
            if (stones >= 12) break;
            if (!ShorePoint(p.x, p.y, 1.8f, 4f, out var g)) continue;
            Add(c, plan, P(c.Pick(new[] { "Rocks/TSI_Rock_Medium_03A", "Rocks/TSI_Rock_Small_01A", "Rocks/TSI_Rock_Small_02A", "Rocks/TSI_Rock_Small_03A" })),
                g, c.Rand(0.6f, 1.0f), 0.2f, true, true, "Lake stones", 1.8f);
            stones++;
        }

        // Lilies: on open water within ~8 m of the shore, in loose clusters.
        foreach (var p in pts)
        {
            if (lilies >= 45) break;
            if (!c.IsWater(p.x, p.y) || c.Height(p.x, p.y) > c.water - 0.35f) continue;
            if (new Vector2(p.x - FallX, p.y - (FallZ + 1f)).sqrMagnitude < 5.5f * 5.5f) continue; // keep the waterfall's landing clear
            bool nearShore = false;
            for (int i = 0; i < 8 && !nearShore; i++)
            {
                float a = i * Mathf.PI / 4f;
                for (float d = 2f; d <= 8f; d += 2f)
                    if (!c.IsWater(p.x + Mathf.Cos(a) * d, p.y + Mathf.Sin(a) * d)) { nearShore = true; break; }
            }
            if (!nearShore || Mathf.PerlinNoise(p.x * 0.15f, p.y * 0.15f) < 0.45f) continue;
            var g = new Vector3(p.x, c.water + 0.015f, p.y);
            if (!c.Spaced(g, 1.4f)) continue;
            Add(c, plan, P(c.Pick(Lilies)), g, c.Rand(1.0f, 1.5f), 0f, false, false, "Water lilies", 1.4f);
            lilies++;
        }
    }

    // ==========================================================================================
    // Jungle waterfall (the lake's south-west lily inlet, at the jungle edge)
    // ==========================================================================================

    // The inlet's pool sits at ~4 m (water 3.94); the jungle bank south of it at ~7 m. A gorge of three
    // Spring Isles boulders stands on the bank and the waterfall drops ~11 m from the back boulder's cleft into
    // the pool. Nothing touches a build area (the area east of x~84 is one) or a path.
    private const float FallX = 76.2f, FallZ = 87.6f;

    /// <summary>
    /// Jungle objects whose base is here are removed (from the scene and from the instancing data): the open
    /// water in front of the fall, and the footprints of the three gorge boulders, where old trees would
    /// otherwise stand in the falling water or have their trunks buried in rock (canopies floating).
    /// </summary>
    private static bool InWaterfallClearing(Vector3 p)
    {
        if (p.x > 70.5f && p.x < 82f && p.z > 85.5f && p.z < 92f) return true;           // pool in front of the fall
        bool InCircle(float cx, float cz, float r) => (p.x - cx) * (p.x - cx) + (p.z - cz) * (p.z - cz) < r * r;
        return InCircle(76.9f, 81.2f, 6.0f) || InCircle(72.3f, 86.0f, 3.5f) || InCircle(79.5f, 83.8f, 4.0f); // boulders
    }

    /// <summary>Deletes the jungle objects standing in the waterfall clearing (direct children of the Jungle groups).</summary>
    private static int ClearWaterfallArea(Transform env)
    {
        int removed = 0;
        foreach (var path in FoliageRoots.Where(p => p.StartsWith("Jungle/")))
        {
            var root = env.Find(path);
            if (!root) continue;
            foreach (var o in root.Cast<Transform>().ToList())
                if (InWaterfallClearing(o.position)) { Object.DestroyImmediate(o.gameObject); removed++; }
        }
        return removed;
    }

    private static Bounds PrefabBoundsAt(GameObject prefab, Vector3 pos, float yaw, float scale)
    {
        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        go.transform.SetPositionAndRotation(pos, Quaternion.Euler(0, yaw, 0));
        go.transform.localScale = Vector3.one * scale;
        var rs = go.GetComponentsInChildren<Renderer>().Where(r => !(r is ParticleSystemRenderer)).ToList();
        var b = rs[0].bounds; foreach (var r in rs) b.Encapsulate(r.bounds);
        Object.DestroyImmediate(go);
        return b;
    }

    /// <summary>Places a prefab with its lowest point <paramref name="sink"/> m below the terrain.</summary>
    private static Placement Grounded(Ctx c, GameObject prefab, float x, float z, float yaw, float scale, float sink, bool colliders, bool shadows, string group)
    {
        var probe = new Vector3(x, 0, z);
        var b = PrefabBoundsAt(prefab, probe, yaw, scale);
        float ground = c.Height(x, z);
        var p = new Placement
        {
            prefab = prefab, position = probe + Vector3.up * (ground - sink - b.min.y), rotation = Quaternion.Euler(0, yaw, 0),
            scale = scale, colliders = colliders, castShadows = shadows, group = group,
        };
        return p;
    }

    private static Placement Exact(GameObject prefab, Vector3 pos, float yaw, float scale, bool colliders, bool shadows, string group) =>
        new Placement { prefab = prefab, position = pos, rotation = Quaternion.Euler(0, yaw, 0), scale = scale, colliders = colliders, castShadows = shadows, group = group };

    /// <summary>Rocks and plants of the waterfall gorge (instanced). Returns the height the water falls from.</summary>
    private static float PlanWaterfall(Ctx c, List<Placement> plan)
    {
        var back = Grounded(c, P("Rocks/TSI_Rock_Large_02A"), 76.5f, 81.5f, 15f, 0.7f, 2.0f, true, true, "Waterfall gorge");
        plan.Add(back);
        plan.Add(Grounded(c, P("Rocks/TSI_Rock_Large_01A"), 72.2f, 86.0f, 60f, 0.36f, 1.5f, true, true, "Waterfall gorge"));
        plan.Add(Grounded(c, P("Rocks/TSI_Rock_Large_03A"), 79.2f, 84.2f, 200f, 0.4f, 1.2f, true, true, "Waterfall gorge"));
        float rockTop = PrefabBoundsAt(back.prefab, back.position, 15f, back.scale).max.y;
        float lip = rockTop - 2.2f; // the lip sits in the boulder's cleft, so only the falling sheet shows

        plan.Add(Exact(P("Vegetation/Plants & Flowers/TSI_Ivy_04A"), new Vector3(73.9f, lip - 2.0f, FallZ - 0.4f), 180f, 1.3f, false, false, "Waterfall plants"));
        plan.Add(Exact(P("Vegetation/Plants & Flowers/TSI_Ivy_05A"), new Vector3(78.6f, lip - 2.6f, FallZ - 0.8f), 160f, 1.3f, false, false, "Waterfall plants"));
        plan.Add(Exact(P("Vegetation/Plants & Flowers/TSI_Ivy_03A"), new Vector3(72.6f, lip - 4.9f, FallZ + 0.6f), 200f, 1.2f, false, false, "Waterfall plants"));
        plan.Add(Exact(P("Vegetation/Trees/TSI_Blossom_Tree_03A"), new Vector3(78.4f, rockTop - 1.2f, 79.6f), 30f, 0.62f, false, true, "Waterfall plants"));
        plan.Add(Grounded(c, P("Vegetation/Plants & Flowers/TSI_Flower_Bush_01A"), 69.6f, 88.4f, 40f, 0.9f, 0.1f, false, false, "Waterfall plants"));
        plan.Add(Grounded(c, P("Vegetation/Plants & Flowers/TSI_Blossom_Bush_01A"), 81.4f, 89.0f, 120f, 0.85f, 0.1f, false, false, "Waterfall plants"));
        return lip;
    }

    /// <summary>The water itself: falling sheet (with its foam particles), ripples where it lands, and mist.</summary>
    private static void BuildWaterfallWater(Transform root, float water, float lip)
    {
        var holder = new GameObject("Jungle Waterfall").transform;
        holder.SetParent(root, false);

        var fall = (GameObject)PrefabUtility.InstantiatePrefab(P("Water/TSI_Waterfall_01A"), holder);
        fall.transform.SetPositionAndRotation(new Vector3(FallX, water - 0.1f, FallZ), Quaternion.Euler(0, -90, 0)); // local +X (flow) -> world +Z (north, into the pool)
        fall.transform.localScale = new Vector3(0.85f, (lip - water) / 11f, 1.1f);

        // Foam where the water lands: a tight bright ring at the impact, a wider ring, and a ripple trail
        // drifting out across the pool. (The pack's ripple/foam materials draw before the lake surface and
        // vanish under it, so they use copies that draw after it; see AboveLake.)
        GameObject Ripple(string prefab, Vector3 pos, float yaw, float scale)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(P(prefab), holder);
            go.transform.SetPositionAndRotation(pos, Quaternion.Euler(0, yaw, 0));
            go.transform.localScale = Vector3.one * scale;
            return go;
        }
        Ripple("Water/TSI_Water_Ripples_01A", new Vector3(FallX, water + 0.03f, FallZ + 0.9f), 0f, 0.28f);
        Ripple("Water/TSI_Water_Ripples_01A", new Vector3(FallX, water + 0.025f, FallZ + 1.6f), 70f, 0.5f);
        Ripple("Water/TSI_Water_Ripples_02A", new Vector3(FallX - 0.3f, water + 0.02f, FallZ + 5.5f), 0f, 0.42f);

        CreateImpactFoam(holder, new Vector3(FallX, water + 0.08f, FallZ + 0.8f));
        var mistPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(TS + "Particles/TSI_Water_Particles_02A.prefab");
        if (mistPrefab)
        {
            var mist = (GameObject)PrefabUtility.InstantiatePrefab(mistPrefab, holder);
            mist.transform.position = new Vector3(FallX, water + 0.2f, FallZ + 0.6f);
        }

        foreach (var r in holder.GetComponentsInChildren<Renderer>(true))
        {
            r.shadowCastingMode = ShadowCastingMode.Off; // transparent water: no shadow passes
            r.lightProbeUsage = LightProbeUsage.Off;
            // Only the flat ripple rings must draw after the lake surface. The sheet already does (queue 3000), and
            // the spray / mist particles reach below the waterline, where the lake should keep covering them.
            if (r is MeshRenderer && r.sharedMaterial && r.sharedMaterial.name.Contains("Ripples"))
                r.sharedMaterials = r.sharedMaterials.Select(AboveLake).ToArray();
        }
        foreach (var ps in holder.GetComponentsInChildren<ParticleSystem>(true))
        {
            var main = ps.main;
            main.cullingMode = ParticleSystemCullingMode.PauseAndCatchup; // no simulation while off screen
        }
    }

    /// <summary>
    /// Flat white foam spreading over the water where the fall lands: horizontal billboards (lying on the
    /// surface) emitted from a small ring across the fall's width, drifting outward, growing and fading.
    /// ~25 particles alive; pauses when off screen.
    /// </summary>
    private static void CreateImpactFoam(Transform parent, Vector3 pos)
    {
        var go = new GameObject("Impact Foam");
        go.transform.SetParent(parent, false);
        go.transform.position = pos;
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.duration = 4f;
        main.loop = true;
        main.prewarm = true;
        main.startLifetime = new ParticleSystem.MinMaxCurve(1.4f, 2.2f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.5f, 1.3f);
        main.startSize = new ParticleSystem.MinMaxCurve(1.0f, 1.9f);
        main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.startColor = Color.white; // full alpha: the foam material is alpha-CLIPPED (toon blobs), so fading alpha would clip it all away
        main.gravityModifier = 0f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 60;
        main.cullingMode = ParticleSystemCullingMode.PauseAndCatchup;
        main.scalingMode = ParticleSystemScalingMode.Hierarchy;

        var emission = ps.emission;
        emission.rateOverTime = 20f;

        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Circle;
        shape.radius = 1.3f;
        shape.radiusThickness = 0.4f;
        shape.rotation = new Vector3(90f, 0f, 0f); // ring lies flat on the water, particles move outward over it
        shape.arc = 200f;                            // mostly toward the pool (north), not back into the rock

        // Blobs pop up, spread, then shrink away (instead of fading, which the alpha-clipped material can't do).
        var sol = ps.sizeOverLifetime;
        sol.enabled = true;
        sol.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
            new Keyframe(0f, 0.3f), new Keyframe(0.2f, 1.1f), new Keyframe(0.65f, 1.3f), new Keyframe(1f, 0f)));

        var rot = ps.rotationOverLifetime;
        rot.enabled = true;
        rot.z = new ParticleSystem.MinMaxCurve(-0.4f, 0.4f);

        var r = go.GetComponent<ParticleSystemRenderer>();
        r.renderMode = ParticleSystemRenderMode.HorizontalBillboard; // lie flat on the water
        r.sharedMaterial = SurfaceFoamMaterial();
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.sortingFudge = -10f; // in front of the water it lies on
        // Rotate the emitter so the open side of the arc faces north (+Z, into the pool).
        go.transform.rotation = Quaternion.Euler(0f, -10f, 0f);
        ps.Play();
    }

    /// <summary>White foam for the water surface at the waterfall's foot (the pack's foam is tinted pale blue).</summary>
    private static Material SurfaceFoamMaterial()
    {
        var src = AssetDatabase.LoadAssetAtPath<Material>(TS + "Models/Materials/TSI_Foam_1A.mat");
        string dir = Dir + "/Waterfall";
        InstancedSceneryBaker.EnsureFolder(dir);
        string path = dir + "/Waterfall Surface Foam.mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (!m) { m = new Material(src); AssetDatabase.CreateAsset(m, path); }
        else { m.CopyPropertiesFromMaterial(src); m.shader = src.shader; }
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", new Color(1f, 1f, 1f, 1f));
        if (m.HasProperty("_EmissionColor")) { m.SetColor("_EmissionColor", new Color(0.35f, 0.38f, 0.4f)); m.EnableKeyword("_EMISSION"); }
        if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", 0.55f); // fuller blobs than the spray's 0.85
        // Cut-out (opaque, depth-writing) foam just above the water draws over the lake by depth, whatever the queue.
        EditorUtility.SetDirty(m);
        return m;
    }

    /// <summary>
    /// A copy of a transparent material that draws AFTER the lake surface (LakeWater is queue 2990), so foam and
    /// ripples sit on top of the water instead of being painted over by it. Cached in Assets/Art/.../Waterfall.
    /// </summary>
    private static Material AboveLake(Material src)
    {
        if (!src) return src;
        string dir = Dir + "/Waterfall";
        InstancedSceneryBaker.EnsureFolder(dir);
        string path = $"{dir}/{src.name} (Above Lake).mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (!m) { m = new Material(src); AssetDatabase.CreateAsset(m, path); }
        else { m.CopyPropertiesFromMaterial(src); m.shader = src.shader; }
        // URP re-derives the queue from the surface type unless the material says the queue is user-controlled.
        if (m.HasProperty("_QueueControl")) m.SetFloat("_QueueControl", 1f);
        m.renderQueue = 3005;
        EditorUtility.SetDirty(m);
        return m;
    }

    private static IEnumerable<Mesh> LastLodMeshes(GameObject prefab)
    {
        var lg = prefab.GetComponent<LODGroup>();
        if (lg)
        {
            var lods = lg.GetLODs();
            return lods[lods.Length - 1].renderers.Where(r => r).Select(r => r.GetComponent<MeshFilter>()).Where(f => f && f.sharedMesh).Select(f => f.sharedMesh);
        }
        return prefab.GetComponentsInChildren<MeshFilter>().Where(f => f.sharedMesh).Select(f => f.sharedMesh);
    }

    // ==========================================================================================
    // Skyline mountains
    // ==========================================================================================

    private static int BuildSkyline(Transform root, StringBuilder report)
    {
        var shader = Shader.Find("Jannah/Environment/Skyline Mountains");
        if (!shader) { report.AppendLine("Skyline shader missing!"); return 0; }
        var sky = new GameObject("Skyline Mountains").transform;
        sky.SetParent(root, false);

        var sources = Massifs.Select(m => P(m.prefab).GetComponentInChildren<MeshFilter>().sharedMesh).Distinct().ToList();
        var simplified = InstancedSceneryBaker.SimplifiedMeshes(sources, 0.035f, 450, FarDir + "/Skyline", true, keepReadable: true);
        var byName = simplified.Where(kv => kv.Key && kv.Value).ToDictionary(kv => kv.Key.name, kv => kv.Value);

        int tris = 0;
        var centre = new Vector3(100f, 0f, 100f);
        foreach (var group in Massifs.GroupBy(m => m.prefab))
        {
            var prefab = P(group.Key);
            var srcMesh = prefab.GetComponentInChildren<MeshFilter>().sharedMesh;
            var mesh = byName.TryGetValue(srcMesh.name, out var sm) ? sm : srcMesh;
            var srcMat = prefab.GetComponentInChildren<MeshRenderer>().sharedMaterial;

            // Merge every copy of this tile into one world-space mesh around the island.
            var verts = new List<Vector3>(); var normals = new List<Vector3>(); var uvs = new List<Vector2>(); var idx = new List<int>();
            var mv = mesh.vertices; var mn = mesh.normals; var mu = mesh.uv; var mi = mesh.triangles;
            foreach (var m in group)
            {
                float a = m.angle * Mathf.Deg2Rad;
                var pos = centre + new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a)) * m.distance + Vector3.up * SkylineBaseY;
                var trs = Matrix4x4.TRS(pos, Quaternion.Euler(0f, m.yaw, 0f), new Vector3(m.xz, m.y, m.xz));
                var nrm = trs.inverse.transpose;
                int baseIndex = verts.Count;
                for (int i = 0; i < mv.Length; i++)
                {
                    verts.Add(trs.MultiplyPoint3x4(mv[i]));
                    normals.Add(mn.Length > 0 ? nrm.MultiplyVector(mn[i]).normalized : Vector3.up);
                    uvs.Add(mu.Length > 0 ? mu[i] : Vector2.zero);
                }
                for (int i = 0; i < mi.Length; i++) idx.Add(baseIndex + mi[i]);
            }
            var merged = new Mesh { name = "Skyline " + prefab.name };
            merged.indexFormat = verts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            merged.SetVertices(verts); merged.SetNormals(normals); merged.SetUVs(0, uvs); merged.SetTriangles(idx, 0);
            merged.RecalculateBounds();
            string meshPath = $"{SkyDir}/Skyline_{prefab.name}.asset";
            AssetDatabase.DeleteAsset(meshPath);
            AssetDatabase.CreateAsset(merged, meshPath);
            var so = new SerializedObject(merged); so.FindProperty("m_IsReadable").boolValue = false; so.ApplyModifiedPropertiesWithoutUndo();

            string matPath = $"{SkyDir}/{prefab.name}_Skyline.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (!mat) { mat = new Material(shader); AssetDatabase.CreateAsset(mat, matPath); }
            mat.shader = shader;
            mat.SetTexture("_BaseMap", srcMat.GetTexture("_MainTexture"));
            mat.SetColor("_HazeColor", HazeColor);
            mat.SetFloat("_Haze", group.Average(m => m.haze));
            mat.SetFloat("_BaseHaze", 0.45f);
            mat.SetFloat("_BaseY", SkylineBaseY);
            mat.SetFloat("_BaseFadeHeight", 900f);
            mat.renderQueue = -1;
            EditorUtility.SetDirty(mat);

            var go = new GameObject(prefab.name.Replace("TSI_BG_", "Massifs ") + " x" + group.Count());
            go.transform.SetParent(sky, false);
            go.AddComponent<MeshFilter>().sharedMesh = merged;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            mr.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            mr.allowOcclusionWhenDynamic = false;
            tris += idx.Count / 3;
        }
        AssetDatabase.SaveAssets();
        return tris;
    }
}
