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
/// Builds the "Outer Garden rainforest": a mobile-friendly rebuild of the Outer Garden scene with the Synty
/// POLYGON Nature Biomes (Enchanted Forest) pack, in the Zaman copy of the scene only.
///
/// Menu: Tools > Environment > Outer Garden Rainforest > Build In Open Scene  (re-runnable, ~1 min)
///
/// What it does:
///  * Mobile materials: every pack material used is copied onto "Jannah/Environment/Rainforest Mobile"
///    (no normal maps, no PBR, GPU instancing), into Assets/Art/Outer Garden Rainforest/Materials.
///  * Terrain: its own TerrainData copy, re-sculpted as a rolling rainforest floor in a valley (hills hide the
///    map edge), a stream from a spring in the north-east to a pond in the south-west, a sunny clearing in
///    the middle. 4 terrain layers (one URP pass), no normal maps, instanced terrain drawing.
///  * Dressing: trees, tree ferns, ferns, undergrowth, grass, flowers, mushrooms, logs, ruins, placed by
///    seeded rules, then baked into one InstancedSceneryData (GPU instancing, cells, LODs, cull distances
///    tuned for the Mobile quality level's LOD bias). Colliders only on solid things, as collider-only objects.
///  * Water: one mesh following the carved stream/pond, cheap transparent shader.
///  * Player: HoverLocomotion (floats above the ground), spawn points re-seated, Inspector Mode button hidden.
///  * Light, fog and camera far plane for a humid rainforest look and fog-based culling.
///  * Android/iOS texture overrides on the textures used (max 1024, ASTC 6x6) and mesh compression.
/// The original Outer Garden scene is never touched (the builder refuses to run in any other scene).
/// </summary>
public static class OuterGardenRainforestBuilder
{
    public const string ScenePath = "Assets/Scenes/Zaman/Outer Garden Zaman Update.unity";
    public const string Art = "Assets/Art/Outer Garden Rainforest";
    private const string EF = "Assets/Packs and Plugins/Synty/PolygonNatureBiomes/PNB_Enchanted_Forest/Prefabs/";
    private const string EFProps = EF + "Props/";
    private const string EFTex = "Assets/Packs and Plugins/Synty/PolygonNatureBiomes/PNB_Enchanted_Forest/Textures/";
    private const string SNB = "Assets/Packs and Plugins/StylizedNatureBundle/Prefabs/Vegetation/";
    private const string IFN = "Assets/3D Assets/Idyllic Fantasy Nature/Prefabs/";
    private const string MobileShaderName = "Jannah/Environment/Rainforest Mobile";
    private const string WaterShaderName = "Jannah/Environment/Rainforest Water";
    private const int Seed = 20261214;
    private static readonly Color FogColor = new Color(0.78f, 0.84f, 0.8f);
    private const float FogStart = 40f, FogEnd = 380f;
    /// <summary>Height of the other players' profile cards above the ground (m).</summary>
    public const float FellowCardHeight = 7.5f;

    /// <summary>The game's Mobile quality level uses this LOD bias; distances below are what the phone sees.</summary>
    private const float MobileLodBias = 0.6f;

    // ── Layout (world metres) ─────────────────────────────────────────────────────────────────────
    // The terrain spans -MapHalf..MapHalf. The player roams the valley inside PlayHalf (a soft boundary in
    // HoverLocomotion eases them back). Between the two, the ground rises GENTLY into rolling wooded hills
    // with low saddles, and the river leaves through a gap; past the terrain, distant mountains on the horizon.
    public const float MapHalf = 150f;
    public const float PlayHalf = 112f;
    private const float FloorY = 0.8f;
    public const float WaterLevel = -0.6f;
    private const float BedDepth = 1.3f;
    private const float StreamHalfWidth = 2.6f;
    private static readonly Vector2 Clearing = new Vector2(3f, 3f);
    private const float ClearingRadius = 22f;
    private static readonly Vector2 Pond = new Vector2(-48f, -44f);
    private const float PondRadius = 14f;
    private static readonly Vector2 Spring = new Vector2(50f, 70f);
    private const float SpringRadius = 6f;
    private static readonly Vector2 Grove = new Vector2(-60f, 22f);
    private const float GroveRadius = 16f;
    /// <summary>A gentle hill with the ruins on top: a lookout over the valley.</summary>
    private static readonly Vector2 LookoutHill = new Vector2(-18f, 70f);
    private const float LookoutHeight = 8f, LookoutRadius = 20f;
    /// <summary>A second, lower rise in the east, crowned by a giant tree.</summary>
    private static readonly Vector2 EastRise = new Vector2(72f, -28f);
    private static readonly Vector2 RuinSite = LookoutHill;
    private static readonly Vector2 PlayerStart = new Vector2(8f, -0.6f);
    private static readonly Vector2[] StreamPath =
    {
        new Vector2(50f, 70f), new Vector2(42f, 54f), new Vector2(46f, 33f), new Vector2(35f, 15f),
        new Vector2(38f, -4f), new Vector2(26f, -24f), new Vector2(7f, -37f), new Vector2(-15f, -45f),
        new Vector2(-34f, -45f), new Vector2(-48f, -44f),
        // The pond spills over to the south-west and the river leaves the valley through a gap in the hills.
        new Vector2(-66f, -60f), new Vector2(-88f, -74f), new Vector2(-112f, -96f), new Vector2(-136f, -112f), new Vector2(-170f, -135f),
    };

    // ==========================================================================================
    // Entry
    // ==========================================================================================

    [MenuItem("Tools/Environment/Outer Garden Rainforest/Build In Open Scene")]
    public static void Build()
    {
        var scene = EditorSceneManager.GetActiveScene();
        if (scene.path != ScenePath)
        {
            EditorUtility.DisplayDialog("Outer Garden Rainforest",
                "Open '" + ScenePath + "' first. The builder only works on the Zaman copy, never on the original Outer Garden.", "OK");
            return;
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            EditorUtility.DisplayProgressBar("Outer Garden Rainforest", "Materials", 0.05f);
            InstancedSceneryBaker.EnsureFolder(Art + "/Materials");
            InstancedSceneryBaker.EnsureFolder(Art + "/Terrain");
            InstancedSceneryBaker.EnsureFolder(Art + "/Water");
            materialCache.Clear();
            canopyFraction.Clear();
            canopyCache.Clear();
            cardCache.Clear();
            sourceByName.Clear();

            var env = scene.GetRootGameObjects().FirstOrDefault(r => r.name == "Environemnt" || r.name == "Environment");
            if (env == null) throw new Exception("No Environment root found.");

            EditorUtility.DisplayProgressBar("Outer Garden Rainforest", "Removing the old dressing", 0.1f);
            ClearOldDressing(env.transform);

            EditorUtility.DisplayProgressBar("Outer Garden Rainforest", "Terrain", 0.2f);
            var terrain = env.GetComponentInChildren<Terrain>(true);
            BuildTerrain(terrain);

            var root = new GameObject("Rainforest").transform;
            root.SetParent(env.transform, false);

            EditorUtility.DisplayProgressBar("Outer Garden Rainforest", "Water", 0.3f);
            BuildWater(terrain, root);

            EditorUtility.DisplayProgressBar("Outer Garden Rainforest", "Planning the dressing", 0.35f);
            var plan = PlanDressing(terrain);
            PaintUnderCanopies(terrain, plan);

            EditorUtility.DisplayProgressBar("Outer Garden Rainforest", "Baking " + plan.Count + " objects", 0.5f);
            BakeDressing(plan, root);
            AddButterflies(terrain, root);

            EditorUtility.DisplayProgressBar("Outer Garden Rainforest", "Background, light and player", 0.85f);
            RestyleBackground(env.transform);
            BuildHorizon(env.transform, root);
            BuildFarRing(root);
            MoveBoundaryWalls(scene);
            SetUpLightAndFog(env.transform);
            BuildSunShafts(terrain, root);
            AddLightParticles(scene, terrain, root);
            SetUpPlayer(scene, terrain);
            SetUpSpawnPoints(scene, terrain);
            DisableOldOcclusionList(scene);

            EditorUtility.DisplayProgressBar("Outer Garden Rainforest", "Texture and mesh import settings", 0.92f);
            OptimizeImports();

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log($"[OuterGardenRainforest] Built in {sw.Elapsed.TotalSeconds:0.0}s: {plan.Count} objects, {materialCache.Count} mobile materials.");
        }
        finally
        {
            EditorUtility.ClearProgressBar();
        }
    }

    /// <summary>
    /// Phone-side cost of the instanced scenery: 36 views at hover eye height in the valley, Mobile LOD bias.
    /// Terrain (1 pass, 4 layers) and water (1 draw) come on top.
    /// </summary>
    [MenuItem("Tools/Environment/Outer Garden Rainforest/Measure View Cost")]
    public static string MeasureViewCost()
    {
        var r = Object.FindFirstObjectByType<InstancedSceneryRenderer>();
        var t = Terrain.activeTerrain;
        if (r == null || r.data == null || t == null) return "Nothing to measure (open the rainforest scene).";
        var d = r.data;
        var camGo = new GameObject("__probe") { hideFlags = HideFlags.HideAndDontSave };
        var cam = camGo.AddComponent<Camera>();
        cam.enabled = false; cam.fieldOfView = 60f; cam.farClipPlane = 340f; cam.aspect = 16f / 9f;
        var tris = new List<long>(); var draws = new List<int>();
        for (int gx = -1; gx <= 1; gx++)
        for (int gz = -1; gz <= 1; gz++)
        {
            var p = new Vector3(gx * 60 + 3, 0, gz * 60 + 3);
            p.y = Mathf.Max(Ground(t, p.x, p.z), WaterLevel) + 4.4f;
            foreach (float yaw in new[] { 0f, 90f, 180f, 270f })
            {
                camGo.transform.SetPositionAndRotation(p, Quaternion.Euler(8f, yaw, 0f));
                var planes = GeometryUtility.CalculateFrustumPlanes(cam);
                r.BeginFrame(cam.fieldOfView, cam.farClipPlane, MobileLodBias);
                var used = new HashSet<int>(); long tr = 0;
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
                tris.Add(tr); draws.Add(used.Count);
            }
        }
        Object.DestroyImmediate(camGo);
        string report = $"Outer Garden rainforest, 36 hover-height views (Mobile LOD bias {MobileLodBias}): instanced triangles avg {(long)tris.Average():N0} / max {tris.Max():N0}, " +
                        $"instanced draws avg {draws.Average():0} / max {draws.Max()}; + terrain (1 pass) + water (1 draw). " +
                        $"Data: {d.sourceObjects} objects, {d.batches.Length} batches, {d.cells.Length} cells.";
        Debug.Log("[OuterGardenRainforest] " + report);
        return report;
    }

    // ==========================================================================================
    // Old dressing
    // ==========================================================================================

    private static void ClearOldDressing(Transform env)
    {
        // Everything the old scene hand-placed (18k renderers), and a previous build of this one.
        foreach (var name in new[] { "Nature", "Rainforest" })
        {
            var t = env.Find(name);
            if (t) Object.DestroyImmediate(t.gameObject);
        }
        var terrainT = env.Find("Terrain");
        if (terrainT)
        {
            for (int i = terrainT.childCount - 1; i >= 0; i--) Object.DestroyImmediate(terrainT.GetChild(i).gameObject);
        }
        var bg = env.Find("Background");
        if (bg)
        {
            for (int i = bg.childCount - 1; i >= 0; i--)
            {
                var c = bg.GetChild(i);
                if (c.name.StartsWith("SM_Env_Ground_Grass")) Object.DestroyImmediate(c.gameObject);
            }
        }
    }

    // ==========================================================================================
    // Shape fields
    // ==========================================================================================

    private static float Smooth(float a, float b, float x) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(a, b, x));

    private static float Noise(float x, float z, float scale, float ox, float oz) => Mathf.PerlinNoise(x / scale + ox, z / scale + oz);

    /// <summary>Rounded-square distance from the map centre, so the hills ring the map without corners.</summary>
    private static float RingDistance(float x, float z) => Mathf.Pow(Mathf.Pow(Mathf.Abs(x), 4f) + Mathf.Pow(Mathf.Abs(z), 4f), 0.25f);

    /// <summary>0 in the playable valley, rising to 1 across the wide band of rolling hills at the map's rim.</summary>
    private static float Bowl(float x, float z) => Smooth(PlayHalf - 14f, MapHalf - 2f, RingDistance(x, z) + (Noise(x, z, 26f, 3.1f, 7.7f) - 0.5f) * 22f);

    /// <summary>
    /// How tall the rim hills are in this direction (0.3..1): a few low saddles let the eye travel out to the
    /// distant mountains, so the valley never reads as a pit.
    /// </summary>
    private static float RimHeight(float x, float z)
    {
        float a = Mathf.Atan2(z, x);
        float s = 0.5f + 0.25f * Mathf.Sin(a * 3f + 0.8f) + 0.25f * Mathf.Sin(a * 5f + 2.1f);
        return Mathf.Lerp(0.3f, 1f, s);
    }

    private static float DistToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
        return Vector2.Distance(p, a + ab * t);
    }

    /// <summary>Signed distance to the water's edge: negative in the water.</summary>
    private static float WaterField(float x, float z)
    {
        var p = new Vector2(x, z);
        float wobble = (Noise(x, z, 7f, 9.3f, 1.1f) - 0.5f) * 1.6f;
        float d = float.MaxValue;
        for (int i = 0; i < StreamPath.Length - 1; i++) d = Mathf.Min(d, DistToSegment(p, StreamPath[i], StreamPath[i + 1]));
        d -= StreamHalfWidth + wobble;
        d = Mathf.Min(d, Vector2.Distance(p, Pond) - PondRadius - wobble * 2f);
        d = Mathf.Min(d, Vector2.Distance(p, Spring) - SpringRadius - wobble);
        return d;
    }

    /// <summary>1 in the middle of the sunny clearing, 0 in the forest.</summary>
    private static float ClearingFactor(float x, float z)
    {
        float d = Vector2.Distance(new Vector2(x, z), Clearing) + (Noise(x, z, 9f, 5.5f, 2.2f) - 0.5f) * 7f;
        return 1f - Smooth(ClearingRadius * 0.6f, ClearingRadius * 1.15f, d);
    }

    /// <summary>Small sunny meadow patches scattered through the forest.</summary>
    private static float MeadowPatch(float x, float z) => Smooth(0.66f, 0.78f, Noise(x, z, 18f, 41.3f, 17.9f));

    private static float GroveFactor(float x, float z) => 1f - Smooth(GroveRadius * 0.5f, GroveRadius * 1.1f, Vector2.Distance(new Vector2(x, z), Grove));

    /// <summary>How forested a spot is (0..1): low in clearings and meadows, high elsewhere.</summary>
    private static float ForestFactor(float x, float z)
    {
        float f = Mathf.Clamp01(0.55f + (Noise(x, z, 30f, 12.7f, 3.4f) - 0.5f) * 1.6f);
        f *= 1f - ClearingFactor(x, z);
        f *= 1f - 0.85f * MeadowPatch(x, z);
        return Mathf.Clamp01(f);
    }

    /// <summary>World height of the rebuilt terrain.</summary>
    private static float HeightAt(float x, float z)
    {
        // Rolling valley floor: broad swells plus small bumps.
        float n = (Noise(x, z, 46f, 1.7f, 4.2f) - 0.5f) * 3.2f + (Noise(x, z, 14f, 7.3f, 2.9f) - 0.5f) * 0.9f;
        float h = FloorY + n;
        // The clearing is a gentle, slightly raised lawn.
        float c = ClearingFactor(x, z);
        h = Mathf.Lerp(h, FloorY + 0.4f + n * 0.3f, c);
        // Two soft rises inside the valley to float up and look around from.
        float dl = Vector2.Distance(new Vector2(x, z), LookoutHill);
        h += LookoutHeight * Mathf.Exp(-(dl * dl) / (2f * LookoutRadius * LookoutRadius * 0.45f));
        float de = Vector2.Distance(new Vector2(x, z), EastRise);
        h += 5f * Mathf.Exp(-(de * de) / (2f * 16f * 16f));
        // Rolling wooded hills at the rim: a long gentle climb (no cliffs), uneven crests, low saddles.
        float bowl = Bowl(x, z);
        float crest = Noise(x, z, 34f, 21.1f, 8.6f);
        h += Mathf.Pow(bowl, 1.6f) * (12f + 14f * crest) * RimHeight(x, z) + bowl * (Noise(x, z, 12f, 5.5f, 9.9f) - 0.5f) * 3f;
        // Carve the river, pond and spring. Through the hills the river valley opens out wide.
        float w = WaterField(x, z);
        float bank = 3.5f + bowl * 30f;
        if (w < 0f) h = WaterLevel - 0.15f - BedDepth * Mathf.Clamp01(-w / 2.2f);
        else if (w < bank) h = Mathf.Lerp(WaterLevel + 0.12f, h, Smooth(0f, bank, w));
        return h;
    }

    // ==========================================================================================
    // Terrain
    // ==========================================================================================

    private static void BuildTerrain(Terrain terrain)
    {
        string path = Art + "/Terrain/Outer Garden Rainforest Terrain.asset";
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
        // 300 x 300 m (the old scene was 150 x 150). ~0.3 m height samples, ~0.3 m splat texels.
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

        // Layers: moss floor, dark grass (clearings), leaf litter (under trees), mud (banks, steep).
        td.terrainLayers = new[]
        {
            // Tints lift the pack's dark ground textures to a sunny, saturated green.
            // Normal maps back on (they give the ground its relief under the low sun); moderate tints.
            Layer("Rainforest Moss", EFTex + "Moss_Enchanted_Texture_01.png", 7f, new Color(1.0f, 1.05f, 0.85f), EFTex + "Moss_Enchanted_Normals_01.png"),
            Layer("Rainforest Grass", EFTex + "Grass_Enchanted_01.png", 9f, new Color(1.3f, 1.5f, 0.95f), EFTex + "Grass_Enchanted_normals.png"),
            Layer("Rainforest Leaf Litter", EFTex + "Leaves_Multicoloured_Texture_01.png", 5f, new Color(1.25f, 1.15f, 1.0f), "Leaves_Normals_01"),
            Layer("Rainforest Mud", EFTex + "Mud_Enchanted_01.png", 4f, new Color(1.1f, 1.0f, 0.9f), EFTex + "Mud_Enchanted_Normals_01.png"),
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
            float clearing = ClearingFactor(x, z);
            float meadow = MeadowPatch(x, z);
            float forest = ForestFactor(x, z);
            float litterNoise = Noise(x, z, 6f, 2.2f, 9.1f);

            float mud = (1f - Smooth(0.3f, 2.2f, w)) + Smooth(28f, 42f, steep);
            // Flat dark-green grass is the base everywhere; lumpy moss only in patches (it reads as cobbles
            // when it covers everything), leaf litter under the trees.
            float grass = 0.6f + Mathf.Max(clearing, meadow) * (0.75f + 0.5f * Noise(x, z, 5f, 4.4f, 1.3f));
            float litter = forest * Smooth(0.35f, 0.7f, litterNoise) * 0.9f;
            float moss = Smooth(0.5f, 0.68f, Noise(x, z, 11f, 6.6f, 3.3f)) * (1f - clearing) * 1.2f;
            float sum = mud + grass + litter + moss;
            alpha[zi, xi, 0] = moss / sum;
            alpha[zi, xi, 1] = grass / sum;
            alpha[zi, xi, 2] = litter / sum;
            alpha[zi, xi, 3] = mud / sum;
        }
        td.SetAlphamaps(0, 0, alpha);

        // Nothing is drawn through the terrain's own detail/tree systems (the dressing is instanced).
        td.detailPrototypes = new DetailPrototype[0];
        td.treeInstances = new TreeInstance[0];
        td.treePrototypes = new TreePrototype[0];
        EditorUtility.SetDirty(td);

        // The old scene kept its terrain on Ignore Raycast, which the camera does not render (its ground was
        // cliff meshes). The rainforest floor IS the terrain, so it goes on Default.
        terrain.gameObject.layer = 0;
        terrain.drawInstanced = true;
        terrain.heightmapPixelError = 8f;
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
        layer.normalMapTexture = normal.Contains("/") ? AssetDatabase.LoadAssetAtPath<Texture2D>(normal) : FindTexture(normal);
        layer.normalScale = 1f;
        layer.tileSize = new Vector2(tile, tile);
        layer.tileOffset = Vector2.zero;
        layer.smoothness = 0f;
        layer.metallic = 0f;
        layer.diffuseRemapMin = Vector4.zero;
        // URP Terrain Lit: rgb = "Color Tint". Alpha 0: the diffuse alpha must not become smoothness, or the
        // moss texture's alpha turns into bright specular streaks on the hills.
        layer.diffuseRemapMax = new Vector4(tint.r, tint.g, tint.b, 0f);
        layer.smoothnessSource = TerrainLayerSmoothnessSource.Constant;
        if (create) AssetDatabase.CreateAsset(layer, path);
        EditorUtility.SetDirty(layer);
        return layer;
    }

    private static float Ground(Terrain t, float x, float z) => t.SampleHeight(new Vector3(x, 0, z)) + t.transform.position.y;

    // ==========================================================================================
    // Water
    // ==========================================================================================

    private static void BuildWater(Terrain terrain, Transform root)
    {
        const float cell = 0.75f;
        var verts = new List<Vector3>();
        var colors = new List<Color>();
        var tris = new List<int>();
        var index = new Dictionary<(int, int), int>();
        // Past the terrain edge the river runs on in the Far Hills ring, which follows HeightAt.
        float Floor(float x, float z) => Mathf.Abs(x) < MapHalf && Mathf.Abs(z) < MapHalf ? Ground(terrain, x, z) : HeightAt(x, z);
        int Vertex(int ix, int iz)
        {
            if (index.TryGetValue((ix, iz), out int i)) return i;
            float x = ix * cell, z = iz * cell;
            float depth = Mathf.Clamp01((WaterLevel - Floor(x, z)) / 1.1f);
            verts.Add(new Vector3(x, WaterLevel, z));
            colors.Add(new Color(1, 1, 1, depth));
            index[(ix, iz)] = verts.Count - 1;
            return verts.Count - 1;
        }
        int n = Mathf.CeilToInt((MapHalf + 40f) / cell);
        for (int iz = -n; iz < n; iz++)
        for (int ix = -n; ix < n; ix++)
        {
            float x0 = ix * cell, z0 = iz * cell;
            if (WaterField(x0 + cell * 0.5f, z0 + cell * 0.5f) > 3f) continue;
            float lowest = Mathf.Min(Mathf.Min(Floor(x0, z0), Floor(x0 + cell, z0)),
                                     Mathf.Min(Floor(x0, z0 + cell), Floor(x0 + cell, z0 + cell)));
            // Reach under the banks: the terrain hides the overlap, so the shoreline is where terrain and
            // water meet (smooth), not the edge of the mesh (stair-stepped).
            if (lowest > WaterLevel + 0.35f) continue;
            int a = Vertex(ix, iz), b = Vertex(ix + 1, iz), c = Vertex(ix + 1, iz + 1), d = Vertex(ix, iz + 1);
            tris.Add(a); tris.Add(c); tris.Add(b);
            tris.Add(a); tris.Add(d); tris.Add(c);
        }

        string meshPath = Art + "/Water/Rainforest Water Mesh.asset";
        AssetDatabase.DeleteAsset(meshPath); // CopySerialized onto an existing mesh does not refresh it
        var mesh = new Mesh { name = "Rainforest Water Mesh" };
        mesh.indexFormat = verts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        mesh.SetVertices(verts);
        mesh.SetColors(colors);
        mesh.SetTriangles(tris, 0);
        mesh.SetNormals(Enumerable.Repeat(Vector3.up, verts.Count).ToList());
        mesh.RecalculateBounds();
        AssetDatabase.CreateAsset(mesh, meshPath);

        string matPath = Art + "/Water/Rainforest Water.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
        if (mat == null)
        {
            mat = new Material(Shader.Find(WaterShaderName));
            AssetDatabase.CreateAsset(mat, matPath);
        }
        mat.shader = Shader.Find(WaterShaderName);
        mat.SetColor("_ShallowColor", new Color(0.2f, 0.43f, 0.38f, 0.45f));
        mat.SetColor("_DeepColor", new Color(0.04f, 0.17f, 0.16f, 0.88f));
        mat.SetColor("_SkyColor", new Color(0.42f, 0.62f, 0.7f, 1f));
        mat.SetFloat("_Glint", 0.5f);
        mat.SetFloat("_Fresnel", 4.5f);
        mat.SetTexture("_NormalMap", AssetDatabase.LoadAssetAtPath<Texture2D>(EFTex + "WaterNormals_01.png") ?? FindTexture("WaterNormals_01"));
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
    }

    private static Texture2D FindTexture(string name)
    {
        var guid = AssetDatabase.FindAssets(name + " t:Texture2D").FirstOrDefault(g => Path.GetFileNameWithoutExtension(AssetDatabase.GUIDToAssetPath(g)) == name);
        return guid == null ? null : AssetDatabase.LoadAssetAtPath<Texture2D>(AssetDatabase.GUIDToAssetPath(guid));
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
        /// <summary>Phone-visible distances (m): end of LOD0, LOD1, ... and the cull distance last.</summary>
        public float[] lodEnds;
        public bool dropFirstLod;
        public bool castShadows;
        /// <summary>Leaf colour for Synty trees: null = green, else one of <see cref="LeafVariants"/>.</summary>
        public LeafVariant variant;
    }

    /// <summary>The pack's coloured leaf sets, and a matching tint for the (green) impostor cards.</summary>
    private class LeafVariant
    {
        public string name, material;
        public Color cardTint;
    }

    private static readonly LeafVariant[] LeafVariants =
    {
        new LeafVariant { name = "Gold", material = "EnchantedTree_Mat_01b", cardTint = new Color(2.6f, 2.0f, 0.45f) },
        new LeafVariant { name = "Flame", material = "EnchantedTree_Mat_01c", cardTint = new Color(2.7f, 1.0f, 0.45f) },
        new LeafVariant { name = "Teal", material = "EnchantedTree_Mat_01d", cardTint = new Color(0.7f, 1.9f, 2.0f) },
    };

    private class Spec
    {
        public string[] prefabs;
        public float scaleMin = 1f, scaleMax = 1f;
        public Kind kind = Kind.Cover;
        public float[] lodEnds;
        public bool dropFirstLod;
        public bool shadows;
        public float tilt = 0.5f; // how much cover leans with the slope
        public float sink;        // pushed into the ground (m) so roots/trunks never float
        /// <summary>Optional: chooses the prefab from the position (flower colour drifts) instead of at random.</summary>
        public Func<Vector2, float, string> pick;
    }

    /// <summary>
    /// Flowers grow in drifts of one colour (like a real meadow) rather than as random confetti: the colour comes
    /// from a low-frequency noise field, with a few strays of other colours mixed in.
    /// </summary>
    private static string DriftPick(string[] palette, Vector2 p, float random, float scale, float ox)
    {
        if (random < 0.25f) return palette[Mathf.Min(palette.Length - 1, (int)(random * 4f * palette.Length))];
        float n = Mathf.PerlinNoise(p.x / scale + ox, p.y / scale + ox * 0.7f);
        float m = Mathf.PerlinNoise(p.x / (scale * 0.6f) + 13.1f, p.y / (scale * 0.6f) + ox);
        int i = Mathf.Abs(Mathf.FloorToInt((n * 1.7f + m * 0.9f) * palette.Length * 1.3f)) % palette.Length;
        return palette[i];
    }

    private static string[] P(string dir, params string[] names) => names.Select(n => dir + n + ".prefab").ToArray();

    // Trees: LOD0 is skipped for the heavy ones (their LOD1 looks the same in this low-poly style).
    private static readonly Spec Giant = new Spec { prefabs = P(EF, "SM_Env_Tree_Giant_01", "SM_Env_Tree_Giant_02"), scaleMin = 0.7f, scaleMax = 0.85f, kind = Kind.Tree, lodEnds = new[] { 25f, 55f, 400f }, dropFirstLod = true, shadows = true, sink = 0.6f };
    private static readonly Spec Large = new Spec { prefabs = P(EF, "SM_Env_Tree_Large_01", "SM_Env_Tree_Large_02"), scaleMin = 0.8f, scaleMax = 1.05f, kind = Kind.Tree, lodEnds = new[] { 22f, 55f, 280f }, dropFirstLod = true, shadows = true, sink = 0.4f };
    // Tree cards (12 triangles) are kept out to ~280 m so the rim hills stay wooded from anywhere in the valley.
    private static readonly Spec Medium = new Spec { prefabs = P(EF, "SM_Env_Tree_Medium_01", "SM_Env_Tree_Medium_02"), scaleMin = 0.85f, scaleMax = 1.2f, kind = Kind.Tree, lodEnds = new[] { 10f, 25f, 50f, 280f }, shadows = true, sink = 0.3f };
    private static readonly Spec Small = new Spec { prefabs = P(EF, "SM_Env_Tree_Small_01", "SM_Env_Tree_Small_02"), scaleMin = 0.9f, scaleMax = 1.3f, kind = Kind.Tree, lodEnds = new[] { 12f, 26f, 50f, 200f }, shadows = true, sink = 0.2f };
    private static readonly Spec TreeFern = new Spec { prefabs = P(EF, "SM_Env_Fern_Tree_01", "SM_Env_Fern_Tree_02"), scaleMin = 1.3f, scaleMax = 2.1f, kind = Kind.Tree, lodEnds = new[] { 10f, 22f, 45f, 100f }, shadows = true, sink = 0.15f };

    private static readonly Spec Logs = new Spec { prefabs = P(EF, "SM_Env_Log_02", "SM_Env_Log_02", "SM_Env_Log_01"), scaleMin = 0.9f, scaleMax = 1.2f, kind = Kind.Solid, lodEnds = new[] { 70f }, shadows = true, tilt = 1f, sink = 0.3f };
    private static readonly Spec RootClusters = new Spec { prefabs = P(EF, "SM_Env_Roots_Cluster_01", "SM_Env_Roots_Cluster_02", "SM_Env_Roots_Cluster_03", "SM_Env_Roots_01", "SM_Env_Roots_03"), scaleMin = 1.1f, scaleMax = 1.6f, kind = Kind.Solid, lodEnds = new[] { 28f }, shadows = false, tilt = 1f, sink = 0.2f };
    private static readonly Spec Moss = new Spec { prefabs = P(EF, "SM_Env_Moss_Lumps_01", "SM_Env_Moss_Lumps_02", "SM_Env_Moss_Lumps_03", "SM_Env_Moss_Lumps_04"), scaleMin = 0.8f, scaleMax = 1.6f, kind = Kind.Solid, lodEnds = new[] { 50f }, tilt = 1f, sink = 0.15f };
    private static readonly Spec BigShrooms = new Spec { prefabs = P(EF, "SM_Env_Mushroom_01", "SM_Env_Mushroom_02", "SM_Env_Mushroom_03", "SM_Env_Mushroom_04", "SM_Env_Mushroom_05"), scaleMin = 0.6f, scaleMax = 1.0f, kind = Kind.Solid, lodEnds = new[] { 15f, 40f, 110f }, shadows = true, sink = 0.2f };
    private static readonly Spec SmallShrooms = new Spec { prefabs = P(EF, "SM_Env_Mushroom_Small_Group_02", "SM_Env_Mushroom_Small_Group_03", "SM_Env_Mushroom_Small_Group_05", "SM_Env_Mushroom_Small_Group_06", "SM_Env_Mushroom_Small_02", "SM_Env_Mushroom_Small_03", "SM_Env_Mushroom_Small_08", "SM_Env_Mushroom_Small_07"), scaleMin = 0.8f, scaleMax = 1.4f, lodEnds = new[] { 6f, 14f, 30f } };
    private static readonly Spec Crystals = new Spec { prefabs = P(EFProps, "SM_Prop_Crystal_02", "SM_Prop_Crystal_03", "SM_Prop_Crystal_05", "SM_Prop_Geode_01"), scaleMin = 0.8f, scaleMax = 1.3f, kind = Kind.Solid, lodEnds = new[] { 55f }, sink = 0.2f };
    private static readonly Spec Pebbles = new Spec { prefabs = P(EF, "SM_Env_Rock_Pebbles_01", "SM_Env_Rock_Pebbles_02", "SM_Env_Rock_Pebbles_04", "SM_Env_Rock_Pebbles_05", "SM_Env_Rock_Pebbles_06"), scaleMin = 0.8f, scaleMax = 1.6f, lodEnds = new[] { 22f }, tilt = 1f, sink = 0.03f };

    // Ground cover.
    private static readonly Spec Grass = new Spec { prefabs = P(IFN, "Grass_01", "Grass_02", "Grass_03"), scaleMin = 0.7f, scaleMax = 1.2f, lodEnds = new[] { 26f } };
    private static readonly Spec MeadowFlowers = new Spec
    {
        prefabs = P(IFN, "Flower_Yellow", "Flower_Pink", "Flower_Blue_01", "Flower_Orange", "Flower_Purple", "Flower_Red", "Flower_White", "Flower_Blue_02", "FlowerMeadow_PurpleRedPink", "FlowerMeadow_RedOrange", "FlowerMeadow_BluePurple", "FlowerMeadow_White"),
        scaleMin = 1.2f, scaleMax = 1.9f, lodEnds = new[] { 30f },
    };
    private static readonly Spec BigFlowers = new Spec { prefabs = P(SNB, "Flower_11_LOD", "Flower_13_LOD", "Flower_15_LOD", "Flower_17_LOD", "Flower_01_a", "Flower_03_a", "Flower_05_a", "Flower_07_a"), scaleMin = 0.9f, scaleMax = 1.4f, lodEnds = new[] { 34f } };
    private const string TSPlants = "Assets/Packs and Plugins/ToonScapes/Spring Isles/Prefabs/Vegetation/Plants & Flowers/";
    private const string TSTrees = "Assets/Packs and Plugins/ToonScapes/Spring Isles/Prefabs/Vegetation/Trees/";
    private static readonly Spec ToonFlowers = new Spec { prefabs = P(TSPlants, "TSI_Flower_01A", "TSI_Flower_02A", "TSI_Flower_03A", "TSI_Flower_04A", "TSI_Flower_05A", "TSI_Flower_06A", "TSI_Flower_Patch_01A", "TSI_Flower_Patch_02A", "TSI_Flower_Patch_03A", "TSI_Flower_Patch_01B", "TSI_Flower_Patch_02B", "TSI_Flower_Patch_03B"), scaleMin = 1.2f, scaleMax = 1.8f, lodEnds = new[] { 26f } };
    private static readonly Spec FlowerBushes = new Spec { prefabs = P(TSPlants, "TSI_Flower_Bush_01A", "TSI_Flower_Bush_01B", "TSI_Flower_Bush_02A", "TSI_Flower_Bush_02B", "TSI_Blossom_Bush_01A"), scaleMin = 0.8f, scaleMax = 1.25f, lodEnds = new[] { 14f, 45f } };
    private static readonly Spec BlossomTrees = new Spec { prefabs = P(TSTrees, "TSI_Blossom_Tree_01A", "TSI_Blossom_Tree_02A", "TSI_Blossom_Tree_03A"), scaleMin = 0.65f, scaleMax = 0.85f, kind = Kind.Tree, lodEnds = new[] { 12f, 30f, 120f }, shadows = true, sink = 0.2f };
    private static readonly Spec TropicalPlants = new Spec { prefabs = P(SNB, "Plant_01", "Plant_03", "Plant_04_a", "Plant_04_c", "Plant_04_b"), scaleMin = 1.0f, scaleMax = 1.9f, lodEnds = new[] { 36f } };
    private static readonly Spec Bushes = new Spec { prefabs = P(SNB, "Bush_01_a", "Bush_02_a", "Bush_01_c", "Bush_02_c"), scaleMin = 1.0f, scaleMax = 1.7f, lodEnds = new[] { 45f } };
    private static readonly Spec Ferns = new Spec { prefabs = P(EF, "SM_Env_Fern_01", "SM_Env_Fern_02", "SM_Env_Fern_03"), scaleMin = 1.1f, scaleMax = 2.0f, lodEnds = new[] { 8f, 18f, 40f } };
    private static readonly Spec Koru = new Spec { prefabs = P(EF, "SM_Env_Fern_Koru_01", "SM_Env_Fern_Koru_02"), scaleMin = 1.0f, scaleMax = 1.6f, lodEnds = new[] { 8f, 20f } };
    private static readonly Spec Undergrowth = new Spec { prefabs = P(EF, "SM_Env_Undergrowth_Fern_01", "SM_Env_Undergrowth_Fern_03", "SM_Env_Undergrowth_Fern_05", "SM_Env_Undergrowth_Fern_06", "SM_Env_Undergrowth_Fern_07", "SM_Env_Undergrowth_Fern_08", "SM_Env_Undergrowth_Fern_09", "SM_Env_Undergrowth_Fern_10"), scaleMin = 1.2f, scaleMax = 2.0f, lodEnds = new[] { 24f } };
    private static readonly Spec LeafLitter = new Spec { prefabs = P(EF, "SM_Env_Leaves_01", "SM_Env_Leaves_02", "SM_Env_Leaves_03"), scaleMin = 0.9f, scaleMax = 1.4f, lodEnds = new[] { 22f }, tilt = 1f, sink = -0.02f };

    private static List<Placement> PlanDressing(Terrain terrain)
    {
        var rng = new System.Random(Seed);
        float R() => (float)rng.NextDouble();
        var list = new List<Placement>();
        MeadowFlowers.pick = (p, r) => DriftPick(MeadowFlowers.prefabs, p, r, 11f, 3.3f);
        ToonFlowers.pick = (p, r) => DriftPick(ToonFlowers.prefabs, p, r, 9f, 8.8f);
        var trunks = new List<(Vector2 p, float r)>();

        bool FreeOfTrunks(Vector2 p, float r) => trunks.All(t => (t.p - p).sqrMagnitude >= (t.r + r) * (t.r + r));

        Placement Add(Spec s, Vector2 p, float yaw = -1f, float scale = -1f, string prefab = null)
        {
            float y = Ground(terrain, p.x, p.y);
            Vector3 normal = terrain.terrainData.GetInterpolatedNormal((p.x - terrain.transform.position.x) / terrain.terrainData.size.x, (p.y - terrain.transform.position.z) / terrain.terrainData.size.z);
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
            list.Add(pl);
            return pl;
        }

        // Dressing covers the whole terrain (the rim hills are forested too); ground cover stays where it is seen.
        bool InPlayArea(Vector2 p, float margin = 0f) => Mathf.Abs(p.x) < MapHalf - 3f - margin && Mathf.Abs(p.y) < MapHalf - 3f - margin;
        const float Span = MapHalf - 3f;
        bool NearStart(Vector2 p, float r) => (p - PlayerStart).sqrMagnitude < r * r;

        // ── Giant trees: a few landmarks at the valley's rim ───────────────────────────────
        foreach (float ang in new[] { 15f, 75f, 140f, 200f, 255f, 320f })
        {
            float a = ang * Mathf.Deg2Rad;
            var p = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (90f + R() * 14f);
            if (WaterField(p.x, p.y) < 8f) p *= 0.9f;
            Add(Giant, p);
            trunks.Add((p, 9f));
        }
        Add(Giant, EastRise + new Vector2(3f, 2f));
        trunks.Add((EastRise, 9f));

        // ── Big trees: jittered grids, density from the forest field ───────────────────────
        // Coloured canopy: groves of gold, flame and teal trees among the greens (about 4 in 10 trees).
        LeafVariant Variant(Vector2 p)
        {
            float n = Noise(p.x, p.y, 26f, 77.7f, 13.3f);
            float r = R();
            // Mostly green rainforest; a gold or flame grove here and there, teal only rarely (~1 tree in 4 coloured).
            if (r < 0.05f) return LeafVariants[rng.Next(2)];
            if (n < 0.55f) return null;
            if (n < 0.63f) return LeafVariants[0];
            if (n < 0.7f) return LeafVariants[1];
            return n < 0.725f ? LeafVariants[2] : null;
        }

        void Trees(Spec s, float spacing, float keepOut, Func<Vector2, float> density, float minWater, float maxClearing)
        {
            for (float gz = -Span; gz < Span; gz += spacing)
            for (float gx = -Span; gx < Span; gx += spacing)
            {
                var p = new Vector2(gx + R() * spacing, gz + R() * spacing);
                if (!InPlayArea(p, 1f)) continue;
                if (R() > density(p)) continue;
                if (WaterField(p.x, p.y) < minWater) continue;
                if (ClearingFactor(p.x, p.y) > maxClearing) continue;
                if (NearStart(p, keepOut + 4f)) continue;
                if (!FreeOfTrunks(p, keepOut)) continue;
                var pl = Add(s, p);
                if (s == Large || s == Medium || s == Small) pl.variant = Variant(p);
                trunks.Add((p, keepOut));
            }
        }
        float Hill(Vector2 p) => Bowl(p.x, p.y);
        float Forest(Vector2 p) => ForestFactor(p.x, p.y);
        float Bank(Vector2 p) { float w = WaterField(p.x, p.y); return w < 1.5f ? 0f : 1f - Smooth(2f, 9f, w); }
        float ClearingEdge(Vector2 p) { float c = ClearingFactor(p.x, p.y); return c * (1f - c) * 4f; }

        // The rim hills are wooded right over their crests, so the forest visibly carries on past the valley.
        Trees(Large, 15f, 6f, p => Forest(p) * 0.7f + Hill(p) * 0.5f, 5f, 0.1f);
        Trees(Medium, 10f, 4f, p => Forest(p) * 0.75f + Hill(p) * 0.95f, 3.5f, 0.2f);
        Trees(Small, 7f, 3f, p => Forest(p) * 0.35f + ClearingEdge(p) * 0.35f + Hill(p) * 0.85f, 2.5f, 0.5f);
        Trees(TreeFern, 5f, 2.2f, p => (Bank(p) * 0.95f + Forest(p) * 0.35f + ClearingEdge(p) * 0.4f + GroveFactor(p.x, p.y) * 0.3f) * (1f - Hill(p) * 0.7f), 1.8f, 0.6f);

        // ── Pink blossom trees: around the clearing, by the pond and along the stream ─────────
        {
            var spots = new List<Vector2>();
            for (int i = 0; i < 6; i++)
            {
                float a = (i / 6f) * Mathf.PI * 2f + 0.5f;
                spots.Add(Clearing + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (ClearingRadius + 2f + R() * 3f));
            }
            spots.Add(Pond + new Vector2(PondRadius + 5f, 6f));
            spots.Add(Pond + new Vector2(-3f, PondRadius + 5f));
            spots.Add(new Vector2(22f, 42f));
            spots.Add(new Vector2(48f, 6f));
            spots.Add(LookoutHill + new Vector2(14f, -12f));
            spots.Add(EastRise + new Vector2(-14f, 10f));
            spots.Add(new Vector2(-30f, 50f));
            spots.Add(new Vector2(60f, -62f));
            spots.Add(Spring + new Vector2(-8f, -3f));
            foreach (var s in spots)
            {
                if (WaterField(s.x, s.y) < 3f || NearStart(s, 6f) || !FreeOfTrunks(s, 3f)) continue;
                Add(BlossomTrees, s);
                trunks.Add((s, 3.5f));
            }
        }

        // ── Landmarks ───────────────────────────────────────────────────────────────────────
        {
            var ruin = new Spec { prefabs = P(EFProps, "SM_Prop_Ruins_01"), kind = Kind.Solid, lodEnds = new[] { 160f }, shadows = true, sink = 0.5f };
            Add(ruin, RuinSite, 200f, 1f);
            var wall = new Spec { prefabs = P(EFProps, "SM_Prop_Ruins_02", "SM_Prop_Ruins_03"), kind = Kind.Solid, lodEnds = new[] { 120f }, shadows = true, sink = 0.4f };
            Add(wall, RuinSite + new Vector2(11f, -4f), 70f, 1f);
            Add(wall, RuinSite + new Vector2(-10f, -6f), 125f, 1f);
            var arch = new Spec { prefabs = P(EFProps, "SM_Prop_Archway_01"), kind = Kind.Solid, lodEnds = new[] { 120f }, shadows = true, sink = 0.2f };
            Add(arch, new Vector2(-14f, -14f), 45f, 1.4f);
            var ruin4 = new Spec { prefabs = P(EFProps, "SM_Prop_Ruins_04"), kind = Kind.Solid, lodEnds = new[] { 140f }, shadows = true, sink = 0.4f };
            Add(ruin4, Grove + new Vector2(-9f, 7f), 30f, 1f);
            trunks.Add((RuinSite, 7f));
            trunks.Add((Grove + new Vector2(-9f, 7f), 5f));
        }

        // ── Glowing mushroom grove ──────────────────────────────────────────────────────────
        for (int i = 0; i < 7; i++)
        {
            float a = i / 7f * Mathf.PI * 2f + R() * 0.5f;
            var p = Grove + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (4f + R() * 6f);
            if (WaterField(p.x, p.y) < 2f || !FreeOfTrunks(p, 2.5f)) continue;
            Add(BigShrooms, p);
            trunks.Add((p, 2.5f));
        }
        for (int i = 0; i < 9; i++)
        {
            var p = Grove + new Vector2(R() - 0.5f, R() - 0.5f) * GroveRadius * 1.6f;
            if (WaterField(p.x, p.y) < 1.5f || !FreeOfTrunks(p, 1.2f)) continue;
            Add(Crystals, p);
        }

        // ── Logs, roots at tree feet, mossy lumps, pebbles on the banks ─────────────────────
        for (int i = 0; i < 14; i++)
        {
            var p = new Vector2(R() * 2f * PlayHalf - PlayHalf, R() * 2f * PlayHalf - PlayHalf);
            if (WaterField(p.x, p.y) < 3f || ClearingFactor(p.x, p.y) > 0.3f || Hill(p) > 0.4f || NearStart(p, 8f) || !FreeOfTrunks(p, 4f)) continue;
            Add(Logs, p);
            trunks.Add((p, 3f));
        }
        foreach (var t in trunks.ToArray())
        {
            if (t.r < 3f || t.r > 7f || R() > 0.4f) continue;
            var off = new Vector2(R() - 0.5f, R() - 0.5f).normalized * (t.r * 0.35f);
            Add(RootClusters, t.p + off);
        }
        for (float gz = -PlayHalf; gz < PlayHalf; gz += 8f)
        for (float gx = -PlayHalf; gx < PlayHalf; gx += 8f)
        {
            var p = new Vector2(gx + R() * 8f, gz + R() * 8f);
            if (R() > Forest(p) * 0.45f + Bank(p) * 0.35f) continue;
            if (WaterField(p.x, p.y) < 1f || ClearingFactor(p.x, p.y) > 0.4f || NearStart(p, 4f) || !FreeOfTrunks(p, 1.5f)) continue;
            Add(Moss, p);
        }
        for (float gz = -PlayHalf; gz < PlayHalf; gz += 2.5f)
        for (float gx = -PlayHalf; gx < PlayHalf; gx += 2.5f)
        {
            var p = new Vector2(gx + R() * 2.5f, gz + R() * 2.5f);
            float w = WaterField(p.x, p.y);
            if (w < -0.3f || w > 1.6f || R() > 0.35f) continue;
            Add(Pebbles, p);
        }

        // ── Ground cover: one pick per 1.3 m cell, weighted by zone ─────────────────────────
        var table = new (Spec spec, Func<Vector2, float> weight)[]
        {
            (Grass,          p => 2.6f * Meadow(p) + 1.2f * Bank(p) + 0.35f * Forest(p)),
            (MeadowFlowers,  p => 3.0f * Meadow(p) + 1.3f * Bank(p) + 0.3f * Forest(p)),
            (ToonFlowers,    p => 1.4f * Meadow(p) + 0.8f * Bank(p) + 0.25f * Forest(p)),
            (BigFlowers,     p => 1.2f * Meadow(p) + 0.6f * Bank(p) + 0.12f * Forest(p)),
            (FlowerBushes,   p => 0.35f * ClearingEdge(p) + 0.18f * Bank(p) + 0.1f * Forest(p)),
            (TropicalPlants, p => 0.25f * Meadow(p) + 0.9f * Bank(p) + 0.7f * Forest(p)),
            (Bushes,         p => 0.2f * ClearingEdge(p) + 0.15f * Forest(p)),
            (Ferns,          p => 0.9f * Forest(p) + 0.6f * Bank(p) + 0.1f * Meadow(p)),
            (Koru,           p => 0.12f * Forest(p) + 0.1f * Bank(p)),
            (Undergrowth,    p => 1.4f * Forest(p) + 0.4f * Bank(p)),
            (LeafLitter,     p => 0.9f * Forest(p)),
            (SmallShrooms,   p => 0.05f * Forest(p) + 1.4f * GroveFactor(p.x, p.y)),
        };
        float Meadow(Vector2 p) => Mathf.Max(ClearingFactor(p.x, p.y), MeadowPatch(p.x, p.y));

        void CoverPass(float spacing, float emptyWeight, Func<Vector2, bool> where, (Spec, Func<Vector2, float>)[] items)
        {
            var weights = new float[items.Length];
            float reach = PlayHalf + 18f; // a little past the boundary, onto the lower slopes
            for (float gz = -reach; gz < reach; gz += spacing)
            for (float gx = -reach; gx < reach; gx += spacing)
            {
                var p = new Vector2(gx + R() * spacing, gz + R() * spacing);
                if (!InPlayArea(p) || Bowl(p.x, p.y) > 0.9f) continue;
                if (WaterField(p.x, p.y) < 0.4f) continue;
                if (!where(p)) continue;
                float hill = Hill(p);
                float total = emptyWeight + hill * 2.5f;
                for (int i = 0; i < items.Length; i++) { weights[i] = Mathf.Max(0f, items[i].Item2(p)); total += weights[i]; }
                float pick = R() * total;
                for (int i = 0; i < items.Length; i++)
                {
                    pick -= weights[i];
                    if (pick < 0f)
                    {
                        if (items[i].Item1.kind == Kind.Cover && !FreeOfTrunks(p, 0.4f)) break;
                        Add(items[i].Item1, p);
                        break;
                    }
                }
            }
        }
        CoverPass(1.3f, 0.35f, p => true, table);
        // A second, denser pass of grass and flowers where it is sunny, so the clearing reads as a lush lawn.
        CoverPass(0.75f, 0.45f, p => Meadow(p) > 0.3f, new (Spec, Func<Vector2, float>)[]
        {
            (Grass, p => 1.8f * Meadow(p)),
            (MeadowFlowers, p => 2.6f * Meadow(p)),
            (ToonFlowers, p => 1.0f * Meadow(p)),
            (BigFlowers, p => 0.5f * Meadow(p)),
        });
        // Flowering stream banks and forest-edge drifts.
        CoverPass(1.0f, 0.8f, p => Bank(p) > 0.25f || ClearingEdge(p) > 0.4f, new (Spec, Func<Vector2, float>)[]
        {
            (MeadowFlowers, p => 1.6f),
            (ToonFlowers, p => 1.0f),
            (FlowerBushes, p => 0.12f),
        });
        return list;
    }

    // ==========================================================================================
    // Bake: instantiate, swap materials, set LODs, collect into instanced data, keep colliders
    // ==========================================================================================

    private static void BakeDressing(List<Placement> plan, Transform root)
    {
        var staging = new GameObject("__RainforestStaging").transform;
        var solidColliders = new GameObject("Colliders").transform;
        solidColliders.SetParent(root, false);
        var prefabCache = new Dictionary<string, GameObject>();
        int missing = 0;
        try
        {
            var collector = new InstancedSceneryBaker.Collector { OwnCellClass = 4 };
            int i = 0;
            foreach (var pl in plan)
            {
                if (++i % 500 == 0) EditorUtility.DisplayProgressBar("Outer Garden Rainforest", $"Baking {i}/{plan.Count}", 0.5f + 0.3f * i / plan.Count);
                if (!prefabCache.TryGetValue(pl.prefab, out var prefab))
                {
                    prefab = AssetDatabase.LoadAssetAtPath<GameObject>(pl.prefab);
                    prefabCache[pl.prefab] = prefab;
                    if (prefab == null) Debug.LogWarning("[OuterGardenRainforest] Missing prefab " + pl.prefab);
                }
                if (prefab == null) { missing++; continue; }

                var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, staging);
                PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                go.transform.SetPositionAndRotation(pl.position, pl.rotation);
                go.transform.localScale = Vector3.one * pl.scale;

                // Drop particle systems, lights and scripts some vegetation prefabs carry.
                foreach (var ps in go.GetComponentsInChildren<ParticleSystem>(true)) Object.DestroyImmediate(ps.gameObject);
                foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true)) Object.DestroyImmediate(mb);

                foreach (var r in go.GetComponentsInChildren<MeshRenderer>(true))
                {
                    var mats = r.sharedMaterials;
                    if (pl.variant != null) mats = mats.Select(m => VariantSource(m, pl.variant)).ToArray();
                    mats = mats.Select(MobileMaterial).ToArray();
                    if (pl.variant != null) mats = mats.Select(m => m && m.name.EndsWith("_Card") ? CardVariant(m, pl.variant) : m).ToArray();
                    var mf = r.GetComponent<MeshFilter>();
                    if (mf && mf.sharedMesh) mats = mats.Select(m => WithCanopyCentre(m, mf.sharedMesh)).ToArray();
                    r.sharedMaterials = mats;
                    r.shadowCastingMode = pl.castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
                }
                // Colliders first: some prefabs keep theirs on the LOD0 object, which SetLods may remove.
                if (pl.kind != Kind.Cover) InstancedSceneryBaker.CopyColliders(go.transform, solidColliders);
                SetLods(go, pl);
                collector.AddHierarchy(go.transform);
            }

            var data = collector.BuildData(Art + "/Outer Garden Rainforest Scenery.asset");
            var drawer = new GameObject("Scenery (GPU Instanced)");
            drawer.transform.SetParent(root, false);
            var rend = drawer.AddComponent<InstancedSceneryRenderer>();
            rend.data = data;
            rend.shadowCasterDistance = 28f;
            rend.minShadowCasterSize = 3f;
            rend.maxLod0Distance = 30f;
            rend.maxLod1Distance = 80f;
            rend.minCullDistance = 20f;
            rend.cullBeyondFog = true;
            rend.Load();
            Debug.Log($"[OuterGardenRainforest] Baked {data.sourceObjects} objects / {data.sourceRenderers} renderers into {data.batches.Length} batches, {data.cells.Length} cells; {solidColliders.childCount} colliders; {missing} missing prefabs.");
        }
        finally
        {
            Object.DestroyImmediate(staging.gameObject);
        }
    }

    /// <summary>
    /// Rewrites (or adds) the instance's LODGroup so the phone switches at <see cref="Placement.lodEnds"/>.
    /// The renderer scales source distances by QualitySettings.lodBias (0.6 on Mobile), so they are divided by it here.
    /// </summary>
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
        // Match the number of levels: keep the last levels (lightest) if there are fewer ends than LODs.
        if (lods.Length > ends.Length)
        {
            // Never drop the tree cards (last level); drop the middle detail levels instead.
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

    /// <summary>The pack's green leaf material swapped for the variant's coloured one (source, before conversion).</summary>
    private static Material VariantSource(Material src, LeafVariant v)
    {
        if (src == null || !src.name.StartsWith("EnchantedTree_Mat_01a")) return src;
        if (!sourceByName.TryGetValue(v.material, out var m))
        {
            var guid = AssetDatabase.FindAssets(v.material + " t:Material")
                .FirstOrDefault(g => Path.GetFileNameWithoutExtension(AssetDatabase.GUIDToAssetPath(g)) == v.material);
            m = guid == null ? null : AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid));
            sourceByName[v.material] = m;
        }
        return m != null ? m : src;
    }

    /// <summary>An impostor card tinted to the variant's colour (greyscale x tint), so distant trees keep their colour.</summary>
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
        m.SetColor("_LeafHueTint", tint); // recolours the green leaves only; trunks stay brown
        m.SetColor("_BaseColor", new Color(1.15f, 1.15f, 1.15f, 1f));
        EditorUtility.SetDirty(m);
        cardCache[path] = m;
        return m;
    }

    // ==========================================================================================
    // Mobile materials
    // ==========================================================================================

    private static readonly Dictionary<Material, Material> materialCache = new Dictionary<Material, Material>();
    /// <summary>Where the round-canopy centre sits, as a fraction of each mesh's height (set per mobile material).</summary>
    private static readonly Dictionary<Material, float> canopyFraction = new Dictionary<Material, float>();
    private static readonly Dictionary<string, Material> canopyCache = new Dictionary<string, Material>();

    /// <summary>
    /// A copy of <paramref name="m"/> with the canopy centre for this mesh (round shading needs to know where the
    /// middle of the leaf mass is). Batches are per mesh + material anyway, so this adds no draw calls.
    /// </summary>
    private static Material WithCanopyCentre(Material m, Mesh mesh)
    {
        if (m == null || mesh == null || !m.HasProperty("_SphereNormals") || m.GetFloat("_SphereNormals") <= 0f) return m;
        Material key = m;
        if (!canopyFraction.TryGetValue(m, out float frac))
        {
            // Variant / card copies inherit their source material's setting.
            frac = canopyFraction.Where(kv => kv.Key && m.name.StartsWith(kv.Key.name)).Select(kv => kv.Value).DefaultIfEmpty(0f).First();
        }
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

    private static Material MobileMaterial(Material src)
    {
        if (src == null) return null;
        if (materialCache.TryGetValue(src, out var m)) return m;
        var shader = Shader.Find(MobileShaderName);
        if (src.shader == shader) { materialCache[src] = src; return src; } // already converted (re-run)
        string sname = src.shader != null ? src.shader.name : "";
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
        float cull = 2f, cutoff = 0.5f, translucency = 0f, saturation = 1.15f;
        float windStrength = 0.05f, windHeight = 1f, flutter = 0.015f;
        // Volume shading (see the shader): round canopy normals, and contact shade at the foot of each object.
        float sphere = 0f, canopyFrac = 0f, gradH = 1f, gradMin = 1f;
        string n = src.name;

        if (sname == "Synty/Foliage")
        {
            var leaf = Tex("_Leaf_Texture");
            var trunk = Tex("_Trunk_Texture");
            bool isCard = n.Contains("_Card");
            // The pack's greens are very dark (made for a moody enchanted forest): lift them to a lush,
            // sunny rainforest green. The coloured leaf sets (_01b/c/d) only need a small lift.
            string leafName = leaf ? leaf.name : "";
            Color lift = new Color(1.25f, 1.32f, 1.12f);
            if (leafName == "enchantedLeaves_01" || isCard) { lift = new Color(1.45f, 1.55f, 1.15f); saturation = 1.15f; }
            else if (leafName.StartsWith("enchantedLeaves_0")) { lift = new Color(1.15f, 1.15f, 1.15f); saturation = 1.1f; }
            Color leafTint = Opaque(C("_Leaf_Base_Color", Color.white)) * lift; leafTint.a = 1f;
            if (trunk != null && trunk != leaf && !isCard)
            {
                foliage = true;
                m.SetTexture("_BaseMap", trunk);
                m.SetColor("_BaseColor", new Color(0.85f, 0.85f, 0.85f)); // the trunk colour lives in the atlas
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
            translucency = 0.35f;
            bool tree = n.Contains("EnchantedTree") || n.Contains("Branches") || n.Contains("TreeFern") || n.Contains("Willow");
            wind = !isCard && !n.StartsWith("Leaves");
            if (tree) { windStrength = 0.2f; windHeight = 18f; flutter = 0.03f; }
            if (n.Contains("TreeFern")) { windStrength = 0.08f; windHeight = 4f; }
            if (n.StartsWith("Vines")) { windStrength = 0.04f; windHeight = 3f; }

            if (isCard) { gradH = 12f; gradMin = 0.6f; }
            else if (n.Contains("TreeFern")) { sphere = 0.55f; canopyFrac = 0.8f; gradH = 3f; gradMin = 0.55f; translucency = 0.6f; }
            else if (tree) { sphere = 0.75f; canopyFrac = 0.7f; gradH = 10f; gradMin = 0.5f; translucency = 0.7f; }
            else if (!n.StartsWith("Leaves")) { sphere = 0.35f; canopyFrac = 0f; gradH = 0.9f; gradMin = 0.45f; translucency = 0.5f; }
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
                // Glowing mushrooms bright enough to catch the bloom.
                m.SetColor("_EmissionColor", Opaque(C("_Emission_Color_Tint", Color.white)) * 0.9f);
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
        else if (sname.StartsWith("Synty/Refractive"))
        {
            // Glass-like crystals: opaque with a cool glow instead of refraction (no opaque texture on phones).
            m.SetTexture("_BaseMap", null);
            m.SetColor("_BaseColor", new Color(0.35f, 0.72f, 0.95f, 1f));
            emission = true;
            m.SetTexture("_EmissionMap", null);
            m.SetColor("_EmissionColor", new Color(0.12f, 0.42f, 0.7f, 1f));
        }
        else if (sname == "JannahGarden/SNB_Nature_URP")
        {
            m.SetTexture("_BaseMap", Tex("_BaseMap"));
            var c = Opaque(C("_BaseColor", Color.white)) * F("_Brightness", 1f) * 1.15f;
            c.a = 1f;
            m.SetColor("_BaseColor", c);
            saturation = 1.15f;
            clip = F("_AlphaClip") > 0.5f;
            cutoff = F("_Cutoff", 0.5f);
            cull = F("_Cull", 2f);
            translucency = 0.5f;
            wind = true; windStrength = 0.05f; windHeight = 1.2f;
            sphere = 0.4f; canopyFrac = 0.15f; gradH = 0.9f; gradMin = 0.4f;
        }
        else if (sname.StartsWith("Idyllic Fantasy Nature/"))
        {
            m.SetTexture("_BaseMap", Tex("_Texture"));
            Color c = new Color(1.1f, 1.1f, 1.1f, 1f);
            saturation = 1.2f;
            if (n.StartsWith("Grass")) { c = new Color(0.5f, 0.82f, 0.32f, 1f); saturation = 1f; }
            m.SetColor("_BaseColor", c);
            clip = true;
            cutoff = F("_Alpha_Cutoff", 0.5f);
            cull = 0f;
            translucency = 0.45f;
            wind = true; windStrength = 0.06f; windHeight = 0.8f;
            // Dark roots, sunlit tips: gives the grass and flower carpet real depth.
            if (n.StartsWith("Grass")) { sphere = 0.3f; gradH = 0.55f; gradMin = 0.3f; }
            else { sphere = 0.2f; gradH = 0.6f; gradMin = 0.45f; }
        }
        else if (sname.StartsWith("ToonScapes/"))
        {
            // Flowering bushes and blossom trees: the atlas, with its flower emission (pink glow) kept but softened.
            m.SetTexture("_BaseMap", Tex("_MainTexture"));
            m.SetColor("_BaseColor", new Color(1.1f, 1.1f, 1.1f, 1f));
            saturation = 1.25f;
            clip = true;
            cutoff = Mathf.Clamp(F("_AlphaClipThreshold", F("_Cutoff", 0.5f)), 0.3f, 0.6f);
            cull = 0f;
            translucency = 0.35f;
            wind = true; windStrength = n.Contains("Tree") ? 0.15f : 0.05f; windHeight = n.Contains("Tree") ? 10f : 1.2f;
            sphere = 0.6f; canopyFrac = 0.4f; gradH = 2f; gradMin = 0.5f; translucency = 0.6f;
            if (Tex("_EmissionMap") != null)
            {
                emission = true;
                m.SetTexture("_EmissionMap", Tex("_EmissionMap"));
                m.SetColor("_EmissionColor", Opaque(C("_EmissionColor", Color.black)) * 0.35f);
            }
        }
        else
        {
            Debug.LogWarning($"[OuterGardenRainforest] No mobile mapping for {src.name} ({sname}); copying its main texture only.");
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
        m.SetFloat("_Ambient", 1f);
        m.SetFloat("_Cull", cull);
        m.SetFloat("_Translucency", translucency);
        m.SetColor("_TransColor", new Color(1f, 0.9f, 0.55f, 1f));
        m.SetFloat("_SphereNormals", sphere);
        m.SetFloat("_GradientHeight", gradH);
        m.SetFloat("_GradientMin", gradMin);
        m.SetFloat("_CanopyCenter", 0f);
        m.SetFloat("_Wrap", sphere > 0f ? 0.25f : 0.35f);
        canopyFraction[m] = canopyFrac;
        m.SetFloat("_WindStrength", windStrength);
        m.SetFloat("_WindHeight", windHeight);
        m.SetFloat("_FlutterStrength", flutter);
        m.SetFloat("_WindSpeed", 1f);
        m.renderQueue = clip ? (int)RenderQueue.AlphaTest : (int)RenderQueue.Geometry;
        m.SetOverrideTag("RenderType", clip ? "TransparentCutout" : "Opaque");

        if (create) AssetDatabase.CreateAsset(m, path);
        EditorUtility.SetDirty(m);
        materialCache[src] = m;
        return m;
    }

    // ==========================================================================================
    // Background, light, fog
    // ==========================================================================================

    /// <summary>
    /// The horizon: a real sky (procedural skybox, drawn behind everything) and distant mountain ranges on the
    /// project's "Skyline Mountains" shader, which never gets cut by the camera far plane. The mountain meshes are
    /// copies of the main scene's (Assets/Art/Jannah Garden Spring/Skyline), so rebuilding either scene never
    /// changes the other. Their merged meshes were built around (100, 0, 100), the main island's centre.
    /// </summary>
    private static void BuildHorizon(Transform env, Transform root)
    {
        // The pack's skydome (radius ~213 m) is smaller than the new map and would hide the mountains.
        var bg = env.Find("Background");
        if (bg) bg.gameObject.SetActive(false);

        string skyPath = Art + "/Rainforest Sky.mat";
        var sky = AssetDatabase.LoadAssetAtPath<Material>(skyPath);
        if (sky == null) { sky = new Material(Shader.Find("Skybox/Procedural")); AssetDatabase.CreateAsset(sky, skyPath); }
        sky.SetColor("_SkyTint", new Color(0.42f, 0.6f, 0.92f));
        sky.SetColor("_GroundColor", new Color(0.4f, 0.46f, 0.38f));
        sky.SetFloat("_AtmosphereThickness", 0.85f);
        sky.SetFloat("_Exposure", 1.2f);
        sky.SetFloat("_SunSize", 0.035f);
        sky.SetFloat("_SunSizeConvergence", 6f);
        EditorUtility.SetDirty(sky);
        RenderSettings.skybox = sky;

        const string srcDir = "Assets/Art/Jannah Garden Spring/Skyline";
        string dstDir = Art + "/Skyline";
        InstancedSceneryBaker.EnsureFolder(dstDir);
        var shader = Shader.Find("Jannah/Environment/Skyline Mountains");
        if (shader == null || !AssetDatabase.IsValidFolder(srcDir)) { Debug.LogWarning("[OuterGardenRainforest] Skyline assets not found; no distant mountains."); return; }
        var holder = new GameObject("Distant Mountains").transform;
        holder.SetParent(root, false);
        holder.position = new Vector3(-100f, 0f, -100f); // their centre (100, 0, 100) onto this map's centre
        foreach (var tile in new[] { "TSI_BG_Hill_01A", "TSI_BG_Mountain_01A", "TSI_BG_Mountain_02A", "TSI_BG_Mountain_03A" })
        {
            string meshDst = $"{dstDir}/Skyline_{tile}.asset", matDst = $"{dstDir}/{tile}_Skyline.mat";
            if (AssetDatabase.LoadAssetAtPath<Mesh>(meshDst) == null) AssetDatabase.CopyAsset($"{srcDir}/Skyline_{tile}.asset", meshDst);
            if (AssetDatabase.LoadAssetAtPath<Material>(matDst) == null) AssetDatabase.CopyAsset($"{srcDir}/{tile}_Skyline.mat", matDst);
            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(meshDst);
            var mat = AssetDatabase.LoadAssetAtPath<Material>(matDst);
            if (mesh == null || mat == null) continue;
            mat.SetColor("_HazeColor", FogColor);
            mat.SetFloat("_Haze", Mathf.Max(mat.GetFloat("_Haze"), 0.5f));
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
    /// Forested foothills from the terrain edge out to ~3.5 km, so the land visibly carries on past the map
    /// (through the low saddles and the river gap) and climbs gently toward the distant mountains, instead of
    /// stopping at an edge. One mesh, one draw call. Inside the terrain square it sits just under the terrain.
    /// </summary>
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
            if (insideTerrain) y = HeightAt(x, z) - 4f; // hidden under the terrain
            else
            {
                // Continue the rim hills (HeightAt is defined everywhere), then rise slowly into long ridges.
                float near = Mathf.Max(HeightAt(x, z), WaterLevel - 1f);
                float grow = Smooth(MapHalf, 2200f, r);
                float ridge = Mathf.PerlinNoise(a * 2.3f + 4.1f, r / 900f) * 0.7f + Mathf.PerlinNoise(a * 7.1f, r / 300f + 2f) * 0.3f;
                y = near + grow * (30f + 110f * ridge);
                // Far edge sinks a little so the ring never draws a hard line against the mountains.
                y -= Smooth(2800f, 3600f, r) * 40f;
            }
            verts.Add(new Vector3(x, y, z));
        }
        for (int ri = 0; ri < radii.Count - 1; ri++)
        for (int s = 0; s < segments; s++)
        {
            int s1 = (s + 1) % segments;
            int a0 = ri * segments + s, a1 = ri * segments + s1, b0 = (ri + 1) * segments + s, b1 = (ri + 1) * segments + s1;
            tris.Add(a0); tris.Add(b0); tris.Add(a1);
            tris.Add(a1); tris.Add(b0); tris.Add(b1);
        }
        string meshPath = Art + "/Water/Far Hills Mesh.asset";
        AssetDatabase.DeleteAsset(meshPath);
        var mesh = new Mesh { name = "Far Hills", indexFormat = IndexFormat.UInt32 };
        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        AssetDatabase.CreateAsset(mesh, meshPath);

        string matPath = Art + "/Materials/Far Hills.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
        if (mat == null) { mat = new Material(Shader.Find("Jannah/Environment/Far Hills")); AssetDatabase.CreateAsset(mat, matPath); }
        mat.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(EFTex + "Moss_Enchanted_Texture_01.png"));
        mat.SetFloat("_TextureSize", 35f);
        mat.SetColor("_Tint", new Color(0.5f, 0.66f, 0.4f));
        mat.SetColor("_HazeColor", FogColor);
        mat.SetFloat("_HazeStart", FogStart);
        mat.SetFloat("_HazeEnd", FogEnd);
        mat.SetFloat("_MaxHaze", 0.85f);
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

    /// <summary>The old scene's four boundary walls stood at the old 75 m edge: move them to the new map edge (invisible).</summary>
    private static void MoveBoundaryWalls(UnityEngine.SceneManagement.Scene scene)
    {
        var walls = scene.GetRootGameObjects().FirstOrDefault(r => r.name == "Colliders");
        if (walls == null) return;
        var cubes = walls.GetComponentsInChildren<BoxCollider>(true).Take(4).ToArray();
        var places = new[]
        {
            (new Vector3(-MapHalf + 1f, 20f, 0f), new Vector3(2f, 80f, MapHalf * 2f)),
            (new Vector3(MapHalf - 1f, 20f, 0f), new Vector3(2f, 80f, MapHalf * 2f)),
            (new Vector3(0f, 20f, MapHalf - 1f), new Vector3(MapHalf * 2f, 80f, 2f)),
            (new Vector3(0f, 20f, -MapHalf + 1f), new Vector3(MapHalf * 2f, 80f, 2f)),
        };
        for (int i = 0; i < cubes.Length; i++)
        {
            var t = cubes[i].transform;
            Undo.RecordObject(t, "Boundary wall");
            t.SetPositionAndRotation(places[i].Item1, Quaternion.identity);
            t.localScale = Vector3.one;
            cubes[i].center = Vector3.zero;
            cubes[i].size = places[i].Item2;
            var mr = t.GetComponent<MeshRenderer>();
            if (mr) mr.enabled = false;
        }
    }

    private static void RestyleBackground(Transform env)
    {
        var bg = env.Find("Background");
        if (!bg) return;
        foreach (var r in bg.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (r.name.StartsWith("SM_Env_Skydome"))
            {
                // Own copy of the pack's sky (unlit, cheap): daytime blue fading into the fog colour at the horizon.
                string path = Art + "/Materials/Skydome Rainforest.mat";
                var src = r.sharedMaterial;
                if (src != null && src.name != "Skydome Rainforest")
                {
                    var sky = AssetDatabase.LoadAssetAtPath<Material>(path);
                    if (sky == null) { sky = new Material(src); AssetDatabase.CreateAsset(sky, path); }
                    sky.SetColor("_Top_Color", new Color(0.36f, 0.62f, 0.95f));
                    sky.SetColor("_Bottom_Color", FogColor);
                    EditorUtility.SetDirty(sky);
                    r.sharedMaterial = sky;
                }
                r.shadowCastingMode = ShadowCastingMode.Off;
                continue;
            }
            r.sharedMaterials = r.sharedMaterials.Select(MobileMaterial).ToArray();
            r.shadowCastingMode = ShadowCastingMode.Off;
        }
    }

    private static void SetUpLightAndFog(Transform env)
    {
        var sun = env.GetComponentsInChildren<Light>(true).FirstOrDefault(l => l.type == LightType.Directional);
        if (sun)
        {
            Undo.RecordObject(sun, "Rainforest sun");
            // Warm late-morning sun, lower in the sky: long shadows, strong side light and back-lit leaves.
            sun.color = new Color(1f, 0.88f, 0.68f);
            sun.intensity = 2.1f;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.85f;
            sun.transform.rotation = Quaternion.Euler(36f, 235f, 0f);
        }
        // Cooler, lower fill so the sunlit side and the shade side differ (the old fill flattened everything).
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.5f, 0.62f, 0.8f);
        RenderSettings.ambientEquatorColor = new Color(0.4f, 0.48f, 0.42f);
        RenderSettings.ambientGroundColor = new Color(0.2f, 0.22f, 0.15f);
        // A soft sunlit haze in the distance.
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = FogColor;
        // Long and light: the valley is twice as wide and the rim hills and far foothills should read as
        // landscape fading into haze, not a fog wall. The Far Hills ring uses the same range.
        RenderSettings.fogStartDistance = FogStart;
        RenderSettings.fogEndDistance = FogEnd;
        SetUpColourGrading();

        var cam = Camera.main;
        if (cam)
        {
            Undo.RecordObject(cam, "Rainforest camera");
            // Covers the 300 m terrain from anywhere in the valley. Scenery is culled at the fog end by the instanced
            // renderer; the distant mountains are drawn past the far plane by their own shader.
            cam.farClipPlane = 400f;
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.useOcclusionCulling = false; // the old occlusion data describes the removed scene
        }
    }

    /// <summary>
    /// The scene's own copy of the shared "Vibrant" post profile (the main scene keeps the original), tuned for a
    /// bright, saturated garden: more saturation and a touch of exposure and warmth.
    /// </summary>
    private static void SetUpColourGrading()
    {
        var vol = Object.FindFirstObjectByType<UnityEngine.Rendering.Volume>(FindObjectsInactive.Include);
        if (vol == null || vol.sharedProfile == null) return;
        string path = Art + "/Rainforest Volume Profile.asset";
        var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
        if (profile == null)
        {
            AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(vol.sharedProfile), path);
            profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
        }
        if (profile.TryGet(out UnityEngine.Rendering.Universal.ColorAdjustments ca))
        {
            ca.saturation.Override(8f);
            ca.contrast.Override(18f);
            ca.postExposure.Override(0.15f);
        }
        if (profile.TryGet(out UnityEngine.Rendering.Universal.WhiteBalance wb))
        {
            wb.temperature.Override(8f);
            wb.tint.Override(0f);
        }
        // Soft glow on sunlit leaves, sunbeams, glowing mushrooms and fireflies. Quarter-resolution, few
        // iterations: the cheap setting for phones.
        if (!profile.TryGet(out UnityEngine.Rendering.Universal.Bloom bloom)) bloom = profile.Add<UnityEngine.Rendering.Universal.Bloom>(true);
        bloom.active = true;
        bloom.threshold.Override(0.82f);
        bloom.intensity.Override(0.55f);
        bloom.scatter.Override(0.68f);
        bloom.tint.Override(new Color(1f, 0.93f, 0.8f));
        bloom.highQualityFiltering.Override(false);
        bloom.downscale.Override(UnityEngine.Rendering.Universal.BloomDownscaleMode.Quarter);
        bloom.maxIterations.Override(4);
        if (!profile.TryGet(out UnityEngine.Rendering.Universal.Vignette vig)) vig = profile.Add<UnityEngine.Rendering.Universal.Vignette>(true);
        vig.active = true;
        vig.intensity.Override(0.2f);
        vig.smoothness.Override(0.5f);
        vig.color.Override(new Color(0.08f, 0.12f, 0.06f));
        foreach (var comp in profile.components) if (!AssetDatabase.Contains(comp)) AssetDatabase.AddObjectToAsset(comp, profile);
        EditorUtility.SetDirty(profile);
        Undo.RecordObject(vol, "Rainforest volume");
        vol.sharedProfile = profile;
        EditorUtility.SetDirty(vol);
    }

    /// <summary>
    /// Shade under every canopy painted into the terrain (leaf litter and moss, less bright grass), so the
    /// forest floor has light and dark pools instead of one flat green, also beyond the real-time shadow range.
    /// </summary>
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
                float w = (1f - d) * 0.7f;
                a[z, x, 0] += w * 0.6f;   // moss
                a[z, x, 2] += w * 0.8f;   // leaf litter
                a[z, x, 1] *= 1f - w * 0.6f; // less sunny grass
                float sum = a[z, x, 0] + a[z, x, 1] + a[z, x, 2] + a[z, x, 3];
                for (int l = 0; l < 4; l++) a[z, x, l] /= sum;
            }
        }
        td.SetAlphamaps(0, 0, a);
    }

    /// <summary>
    /// Sunbeams slanting through the canopy along the sun's direction: one mesh, one draw call, on the project's
    /// existing "Light Shaft" axial-billboard shader. Beams start above the canopy and fade out just past the
    /// ground (the terrain hides the rest).
    /// </summary>
    private static void BuildSunShafts(Terrain terrain, Transform root)
    {
        var sun = Object.FindObjectsByType<Light>(FindObjectsInactive.Include, FindObjectsSortMode.None).FirstOrDefault(l => l.type == LightType.Directional);
        if (sun == null) return;
        Vector3 toSun = -sun.transform.forward;

        string matPath = Art + "/Materials/Sun Shafts.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
        if (mat == null) { mat = new Material(Shader.Find("Jannah/Environment/Light Shaft")); AssetDatabase.CreateAsset(mat, matPath); }
        mat.SetColor("_Color", new Color(1f, 0.9f, 0.62f));
        mat.SetFloat("_Intensity", 0.085f);
        mat.SetTexture("_NoiseTex", FindTexture("Noise_Small"));
        mat.SetFloat("_Shimmer", 0.5f);
        mat.SetFloat("_ShimmerSpeed", 0.015f);
        mat.SetVector("_NearFade", new Vector4(2f, 12f, 0f, 0f));
        EditorUtility.SetDirty(mat);

        var rng = new System.Random(Seed + 7);
        float U(float lo, float hi) => lo + (float)rng.NextDouble() * (hi - lo);
        var verts = new List<Vector3>(); var norms = new List<Vector3>(); var uv0 = new List<Vector2>(); var uv1 = new List<Vector2>(); var tris = new List<int>();
        int placed = 0;
        for (int tries = 0; tries < 900 && placed < 48; tries++)
        {
            var p = new Vector2(U(-PlayHalf + 8f, PlayHalf - 8f), U(-PlayHalf + 8f, PlayHalf - 8f));
            float clearing = ClearingFactor(p.x, p.y), forest = ForestFactor(p.x, p.y);
            // Beams read best at the edges of open ground: clearing rims, meadow patches, stream banks.
            float want = clearing * (1f - clearing) * 4f + MeadowPatch(p.x, p.y) * 0.6f + (WaterField(p.x, p.y) is float w && w > 0f && w < 6f ? 0.5f : 0f) + forest * 0.15f;
            if (U(0f, 1f) > want || Bowl(p.x, p.y) > 0.3f) continue;
            var ground = new Vector3(p.x, Mathf.Max(Ground(terrain, p.x, p.y), WaterLevel), p.y);
            Vector3 s = ground + toSun * U(34f, 46f);
            Vector3 e = ground - toSun * 38f;
            Vector3 axis = (e - s).normalized;
            float w0 = U(0.7f, 1.6f), w1 = U(2.2f, 4.5f);
            int bi = verts.Count;
            verts.AddRange(new[] { s, s, e, e });
            norms.AddRange(new[] { axis, axis, axis, axis });
            uv0.AddRange(new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) });
            uv1.AddRange(Enumerable.Repeat(new Vector2(w0, w1), 4));
            tris.AddRange(new[] { bi, bi + 2, bi + 1, bi + 1, bi + 2, bi + 3 });
            placed++;
        }
        string meshPath = Art + "/Water/Sun Shafts Mesh.asset";
        AssetDatabase.DeleteAsset(meshPath);
        var mesh = new Mesh { name = "Sun Shafts" };
        mesh.SetVertices(verts); mesh.SetNormals(norms); mesh.SetUVs(0, uv0); mesh.SetUVs(1, uv1); mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        var bounds = mesh.bounds; bounds.Expand(10f); mesh.bounds = bounds;
        AssetDatabase.CreateAsset(mesh, meshPath);

        var go = new GameObject("Sun Shafts");
        go.transform.SetParent(root, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        mr.lightProbeUsage = LightProbeUsage.Off;
        mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
    }

    /// <summary>Floating light motes around the player, and fireflies at the grove and the water.</summary>
    private static void AddLightParticles(UnityEngine.SceneManagement.Scene scene, Terrain terrain, Transform root)
    {
        string matPath = Art + "/Materials/Glow Mote.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
        if (mat == null) { mat = new Material(Shader.Find("Jannah/Environment/Glow Particle")); AssetDatabase.CreateAsset(mat, matPath); }
        mat.SetFloat("_Intensity", 1.3f);
        mat.SetFloat("_Core", 3f);
        EditorUtility.SetDirty(mat);

        Gradient Fade(Color c)
        {
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(c, 0f), new GradientColorKey(c, 1f) },
                      new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.2f), new GradientAlphaKey(0.6f, 0.5f), new GradientAlphaKey(1f, 0.75f), new GradientAlphaKey(0f, 1f) });
            return g;
        }

        ParticleSystem Make(string name, Transform parent, Vector3 localPos, Vector3 box, int max, float rate, Vector2 life, Vector2 size, Color colour, float noise, Vector3 drift)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = true;
            main.prewarm = true;
            main.playOnAwake = true;
            main.maxParticles = max;
            main.startLifetime = new ParticleSystem.MinMaxCurve(life.x, life.y);
            main.startSpeed = 0f;
            main.startSize = new ParticleSystem.MinMaxCurve(size.x, size.y);
            main.startColor = colour;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.gravityModifier = 0f;
            var em = ps.emission; em.rateOverTime = rate;
            var sh = ps.shape; sh.enabled = true; sh.shapeType = ParticleSystemShapeType.Box; sh.scale = box;
            var col = ps.colorOverLifetime; col.enabled = true; col.color = Fade(Color.white);
            var vel = ps.velocityOverLifetime; vel.enabled = true; vel.space = ParticleSystemSimulationSpace.World;
            vel.x = new ParticleSystem.MinMaxCurve(-drift.x, drift.x); vel.y = new ParticleSystem.MinMaxCurve(-drift.y * 0.3f, drift.y); vel.z = new ParticleSystem.MinMaxCurve(-drift.z, drift.z);
            if (noise > 0f)
            {
                var nz = ps.noise; nz.enabled = true; nz.strength = noise; nz.frequency = 0.35f; nz.scrollSpeed = 0.2f; nz.quality = ParticleSystemNoiseQuality.Low;
            }
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = mat;
            r.renderMode = ParticleSystemRenderMode.Billboard;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            ps.Play();
            return ps;
        }

        // Motes drifting in the sunlight around the player (the emitter travels with the player; the motes stay put).
        var controller = scene.GetRootGameObjects().Select(g => g.GetComponent<CharacterController>()).FirstOrDefault(c => c != null);
        if (controller != null)
        {
            var old = controller.transform.Find("Light Motes");
            if (old) Object.DestroyImmediate(old.gameObject);
            Make("Light Motes", controller.transform, new Vector3(0f, 1.5f, 0f), new Vector3(26f, 7f, 26f), 90, 9f, new Vector2(7f, 11f), new Vector2(0.05f, 0.13f), new Color(1f, 0.93f, 0.7f), 0.15f, new Vector3(0.15f, 0.12f, 0.15f));
        }

        var fx = new GameObject("Light Effects").transform;
        fx.SetParent(root, false);
        void Fireflies(string name, Vector2 at, float span, Color c, int count)
        {
            float y = Mathf.Max(Ground(terrain, at.x, at.y), WaterLevel) + 1.4f;
            Make(name, fx, new Vector3(at.x, y, at.y), new Vector3(span, 2.2f, span), count, count / 6f, new Vector2(5f, 8f), new Vector2(0.12f, 0.22f), c, 0.6f, new Vector3(0.1f, 0.08f, 0.1f));
        }
        Fireflies("Fireflies (Grove)", Grove, 20f, new Color(0.45f, 1f, 0.95f), 40);
        Fireflies("Fireflies (Pond)", Pond, 22f, new Color(0.85f, 1f, 0.45f), 30);
        Fireflies("Fireflies (Spring)", Spring, 14f, new Color(0.85f, 1f, 0.45f), 20);
        Fireflies("Fireflies (Ruins)", RuinSite + new Vector2(0f, -6f), 18f, new Color(1f, 0.85f, 0.45f), 20);
    }

    /// <summary>Butterflies (Idyllic Fantasy Nature, 68 triangles each) flitting over the flowers.</summary>
    private static void AddButterflies(Terrain terrain, Transform root)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(IFN + "ButterflySpawnArea.prefab");
        if (prefab == null) return;
        var parent = new GameObject("Butterflies").transform;
        parent.SetParent(root, false);
        var spots = new[]
        {
            Clearing, Clearing + new Vector2(-12f, 10f), Clearing + new Vector2(11f, -9f), new Vector2(32f, 22f), Pond + new Vector2(13f, 12f),
            new Vector2(6f, -34f), Grove + new Vector2(8f, -6f), LookoutHill + new Vector2(10f, -14f), EastRise + new Vector2(-12f, 8f), Spring + new Vector2(-8f, -8f),
        };
        foreach (var s in spots)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
            go.transform.position = new Vector3(s.x, Ground(terrain, s.x, s.y) + 1.2f, s.y);
            foreach (var col in go.GetComponentsInChildren<Collider>(true))
            {
                col.isTrigger = true; // spawn volume only: the hover and the player must pass through it
                if (col is BoxCollider box) box.size = new Vector3(12f, 1.8f, 12f);
            }
            foreach (var sk in go.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                sk.shadowCastingMode = ShadowCastingMode.Off;
                sk.updateWhenOffscreen = false;
            }
            foreach (var an in go.GetComponentsInChildren<Animator>(true)) an.cullingMode = AnimatorCullingMode.CullUpdateTransforms; // keeps the end-of-flight event firing
        }
    }

    // ==========================================================================================
    // Player, spawn points, old loader list
    // ==========================================================================================

    private static void SetUpPlayer(UnityEngine.SceneManagement.Scene scene, Terrain terrain)
    {
        var controller = scene.GetRootGameObjects().Select(r => r.GetComponent<CharacterController>()).FirstOrDefault(c => c != null);
        if (controller == null) { Debug.LogWarning("[OuterGardenRainforest] No player CharacterController found."); return; }
        var hover = controller.GetComponent<HoverLocomotion>() ?? controller.gameObject.AddComponent<HoverLocomotion>();
        hover.waterLevel = WaterLevel;
        hover.hoverHeight = 0.8f;
        // Soft edge: the player can drift a little way up the rim hills, then is eased back into the valley.
        hover.boundaryHalfSize = PlayHalf;
        hover.boundaryCentre = Vector2.zero;
        hover.boundarySoftZone = 16f;

        float ground = Ground(terrain, PlayerStart.x, PlayerStart.y);
        float feet = controller.height * 0.5f - controller.center.y;
        controller.transform.position = new Vector3(PlayerStart.x, ground + hover.hoverHeight + feet, PlayerStart.y);
        // Face the clearing and the stream beyond it.
        controller.transform.rotation = Quaternion.Euler(0f, 250f, 0f);

        // The player's heavy-rain particles read as white streaks in a sunny garden.
        var rain = controller.transform.Find("RainHard");
        if (rain) rain.gameObject.SetActive(false);

        // The Inspector Mode (fly 25 m up) button does not apply to a hover-only scene.
        foreach (var ui in Object.FindObjectsByType<InspectorModeUI>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            ui.gameObject.SetActive(false);
    }

    private static void SetUpSpawnPoints(UnityEngine.SceneManagement.Scene scene, Terrain terrain)
    {
        var mgr = Object.FindFirstObjectByType<FellowshipVisualizationManager>(FindObjectsInactive.Include);
        if (mgr == null || mgr.spawnPointsParent == null) return;
        var points = mgr.spawnPointsParent.Cast<Transform>().ToList();
        mgr.spawnPointsParent.position = new Vector3(0, 0, 0);
        // Around the clearing, facing its centre, and a few along the stream banks.
        var spots = new List<Vector2>();
        for (int i = 0; i < 8; i++)
        {
            float a = (i / 8f) * Mathf.PI * 2f + 0.3f;
            spots.Add(Clearing + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * 15f);
        }
        spots.Add(new Vector2(22f, 28f));
        spots.Add(new Vector2(-6f, -27f));
        spots.Add(new Vector2(-32f, -29f));
        for (int i = 0; i < points.Count; i++)
        {
            var s = spots[i % spots.Count];
            // The cards float ABOVE the hovering player: the player's eye is ~4.5 m up, and a card reaches
            // ~2.2 m below its pivot (coin row), so 7.5 m keeps the whole card clear over their head.
            float y = Ground(terrain, s.x, s.y) + FellowCardHeight;
            points[i].position = new Vector3(s.x, y, s.y);
            var toCentre = new Vector3(Clearing.x - s.x, 0, Clearing.y - s.y);
            if (toCentre.sqrMagnitude > 0.01f) points[i].rotation = Quaternion.LookRotation(toCentre);
        }
    }

    private static void DisableOldOcclusionList(UnityEngine.SceneManagement.Scene scene)
    {
        var occ = Object.FindFirstObjectByType<OcclusionCullingManager>(FindObjectsInactive.Include);
        if (occ == null) return;
        Undo.RecordObject(occ, "Clear occlusion list");
        occ.managedMeshes.Clear(); // pointed at the removed objects; the instanced scenery needs no staged activation
        EditorUtility.SetDirty(occ);
    }

    // ==========================================================================================
    // Import settings for phones
    // ==========================================================================================

    private static void OptimizeImports()
    {
        var textures = new HashSet<string>();
        foreach (var m in materialCache.Values.Distinct())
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

        AssetDatabase.StartAssetEditing();
        int changed = 0;
        try
        {
            foreach (var path in textures)
            {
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
                if (ti.DoesSourceTextureHaveAlpha() && ti.alphaIsTransparency && !ti.mipMapsPreserveCoverage && path.Contains("PNB_Enchanted_Forest"))
                {
                    // Cut-out leaves keep their density in the distance instead of thinning to nothing.
                    ti.mipMapsPreserveCoverage = true;
                    ti.alphaTestReferenceValue = 0.4f;
                    dirty = true;
                }
                if (dirty) { ti.SaveAndReimport(); changed++; }
            }
        }
        finally { AssetDatabase.StopAssetEditing(); }

        // Mesh compression on the pack's models (vertex data is most of the bundle after textures).
        var models = new HashSet<string>();
        var data = AssetDatabase.LoadAssetAtPath<InstancedSceneryData>(Art + "/Outer Garden Rainforest Scenery.asset");
        if (data != null)
            foreach (var b in data.batches)
                if (b.mesh) models.Add(AssetDatabase.GetAssetPath(b.mesh));
        int meshChanged = 0;
        AssetDatabase.StartAssetEditing();
        try
        {
            foreach (var path in models)
            {
                if (!path.Contains("PNB_Enchanted_Forest")) continue;
                var mi = AssetImporter.GetAtPath(path) as ModelImporter;
                if (mi == null) continue;
                if (mi.meshCompression == ModelImporterMeshCompression.Off || mi.isReadable)
                {
                    if (mi.meshCompression == ModelImporterMeshCompression.Off) mi.meshCompression = ModelImporterMeshCompression.Low;
                    mi.isReadable = false;
                    mi.SaveAndReimport();
                    meshChanged++;
                }
            }
        }
        finally { AssetDatabase.StopAssetEditing(); }
        Debug.Log($"[OuterGardenRainforest] Phone import settings: {changed} of {textures.Count} textures updated, {meshChanged} models compressed.");
    }
}
