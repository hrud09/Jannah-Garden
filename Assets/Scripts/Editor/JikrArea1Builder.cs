using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

/// <summary>
/// Builds the "Jikr Area 1" scene: a floating grassy rock island with one tree and a small pond,
/// hanging above a sea of clouds, with smaller islets and rock spires in the distance.
///
/// Every island is the hand-modelled rock (Models/JA1_FloatingRock.fbx, exported from
/// "Stylized_Floating_Rock.blend" with its flat top cap removed) plus a generated grass top. The
/// grass top's outline is measured from the rock's own rim, so the two always meet exactly at any
/// scale or rotation, and a short turf lip folds down into the rim prisms to hide the seam.
///
/// Tools > Environment > Jikr Area 1 > Rebuild Scene wipes and regenerates the scene's contents and
/// the generated assets in Assets/Art/Jikr Area 1.
///
/// The pond reuses the Jannah Garden lake shader (Jannah/Environment/Lake Water). That shader
/// reads water depth from a baked texture in WORLD space, so if the island is moved the pond
/// depth map must be rebuilt (run Rebuild Scene again).
/// </summary>
public static class JikrArea1Builder
{
    private const string ScenePath = "Assets/Scenes/Jikr Area 1.unity";
    private const string Dir = "Assets/Art/Jikr Area 1";
    private const string RockModelPath = Dir + "/Models/JA1_FloatingRock.fbx";
    private const string RockTex = Dir + "/Textures/T_FloatingRock_";
    private const string IFN = "Assets/3D Assets/Idyllic Fantasy Nature/";
    private const string SkyboxPath = IFN + "Materials/Skybox/Skybox.mat";
    private const string LakeMaterialPath = "Assets/Materials/Water/LakeWater.mat";
    private const string CloudMaterialPath = "Assets/Materials/Environment/CloudBank.mat";
    private const string VolumeProfilePath = "Assets/Settings/VibrantVolumeProfile.asset";
    private const string SNBVeg = "Assets/StylizedNatureBundle/Prefabs/Vegetation/";
    private static readonly Vector3 HeroCameraPosition = new Vector3(13f, 6f, -56f);
    private const string TwistedTreePath ="Assets/StylizedNatureBundle/Prefabs/Trees/LODs/Tree_04_a_LOD.prefab";

    // Android texture cap for the generated/hand-made island textures. The island fills at most
    // ~half a phone screen at 0.75 render scale, so 2048 maps are never sampled at mip 0 there.
    private const int AndroidMaxTexture = 1024;

    private static readonly string[] GreenBushes =
    {
        SNBVeg + "Bush_01_a.prefab", SNBVeg + "Bush_01_c.prefab", SNBVeg + "Bush_02_a.prefab", SNBVeg + "Bush_02_c.prefab",
    };

    // Angular resolution of the grass top and of the rim measurement.
    private const int Bins = 192;

    // ------------------------------------------------------------------------------------------
    // Grass top shape
    // ------------------------------------------------------------------------------------------

    private class Island
    {
        /// <summary>Rim radius per angular bin, measured from the rock.</summary>
        public float[] RimTable;
        /// <summary>Average rim radius.</summary>
        public float R;
        public bool Pond;
        public Vector2 PondCentre;
        public float PondRadius;
        public float PondDepth;
        public float WaterY;

        private readonly float pondPhase0;
        private readonly float pondPhase1;
        private readonly float off;

        public Island(int seed, float[] rimTable)
        {
            RimTable = rimTable;
            float sum = 0f;
            foreach (float r in rimTable) sum += r;
            R = sum / rimTable.Length;

            var rng = new System.Random(seed);
            pondPhase0 = (float)(rng.NextDouble() * 6.283);
            pondPhase1 = (float)(rng.NextDouble() * 6.283);
            off = (float)(rng.NextDouble() * 500);
        }

        public float Rim(float th)
        {
            float f = Mathf.Repeat(th / (Mathf.PI * 2f), 1f) * RimTable.Length;
            int i0 = Mathf.FloorToInt(f) % RimTable.Length;
            int i1 = (i0 + 1) % RimTable.Length;
            return Mathf.Lerp(RimTable[i0], RimTable[i1], f - Mathf.Floor(f));
        }

        /// <summary>
        /// Gentle dome plus noise - the meadow before the pond is carved. Lifted so the grass sits
        /// just above the rock's prism tops (y = 0); the noise lets a few of them break through.
        /// </summary>
        public float Ground(float x, float z)
        {
            float r = Mathf.Sqrt(x * x + z * z) / R;
            float dome = 0.6f * Mathf.Clamp(R / 22f, 0.3f, 1.2f) * (1f - Mathf.Clamp01(r * r));
            float n = 0.3f * (Mathf.PerlinNoise(x * 0.09f + off, z * 0.09f + off) - 0.5f)
                    + 0.1f * (Mathf.PerlinNoise(x * 0.3f + off, z * 0.3f - off) - 0.5f);
            return 0.22f + dome + n;
        }

        /// <summary>1 at the pond centre, 0 at its shoreline, negative outside.</summary>
        public float PondP(float x, float z)
        {
            Vector2 d = new Vector2(x, z) - PondCentre;
            float phi = Mathf.Atan2(d.y, d.x);
            float pr = PondRadius * (1f + 0.16f * Mathf.Sin(3 * phi + pondPhase0) + 0.08f * Mathf.Sin(5 * phi + pondPhase1));
            return 1f - d.magnitude / pr;
        }

        public float Height(float x, float z)
        {
            float g = Ground(x, z);
            if (!Pond)
            {
                return g;
            }

            float p = PondP(x, z);
            if (p >= 0f)
            {
                return WaterY - 0.05f - PondDepth * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(p / 0.7f));
            }

            if (p > -0.3f)
            {
                return Mathf.Lerp(WaterY - 0.05f, g, Mathf.SmoothStep(0f, 1f, -p / 0.3f));
            }

            return g;
        }

        /// <summary>Fraction of the way from the centre to the rim (1 = on the rim).</summary>
        public float RimFraction(float x, float z)
        {
            return Mathf.Sqrt(x * x + z * z) / Mathf.Max(0.01f, Rim(Mathf.Atan2(z, x)));
        }

        /// <summary>
        /// The actual grass-top surface: Height plus the rounded lip the mesh adds over the last
        /// few percent before the rim (see BuildTopMesh). Use this to seat anything near the edge.
        /// </summary>
        public float Surface(float x, float z)
        {
            float e = RimFraction(x, z);
            return Height(x, z) - 0.15f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.93f, 1f, e));
        }

        /// <summary>Water sits just under the lowest point of the bank so it never spills over.</summary>
        public void SetupWater()
        {
            float min = float.MaxValue;
            for (int i = 0; i < 64; i++)
            {
                float a = i / 64f * Mathf.PI * 2f;
                for (float d = 0; d < PondRadius * 2f; d += 0.1f)
                {
                    float x = PondCentre.x + Mathf.Cos(a) * d;
                    float z = PondCentre.y + Mathf.Sin(a) * d;
                    if (PondP(x, z) <= -0.3f)
                    {
                        min = Mathf.Min(min, Ground(x, z));
                        break;
                    }
                }
            }

            WaterY = min - 0.15f;
        }

        public Vector2 RandomTopPoint(System.Random rng, float minE, float maxE)
        {
            float th = (float)(rng.NextDouble() * Mathf.PI * 2f);
            float e = Mathf.Sqrt(Mathf.Lerp(minE * minE, maxE * maxE, (float)rng.NextDouble()));
            float r = Rim(th) * e;
            return new Vector2(Mathf.Cos(th) * r, Mathf.Sin(th) * r);
        }
    }

    // ------------------------------------------------------------------------------------------
    // Entry point
    // ------------------------------------------------------------------------------------------

    [MenuItem("Tools/Environment/Jikr Area 1/Rebuild Scene", priority = 40)]
    public static void Rebuild()
    {
        if (AssetDatabase.LoadAssetAtPath<GameObject>(RockModelPath) == null)
        {
            Debug.LogError("[Jikr Area 1] Rock model missing at " + RockModelPath);
            return;
        }

        Scene scene = SceneManager.GetActiveScene();
        if (scene.path != ScenePath)
        {
            if (scene.isDirty && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                return;
            }

            scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        }

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            Object.DestroyImmediate(root);
        }

        EnsureFolder(Dir + "/Meshes");
        EnsureFolder(Dir + "/Materials");
        EnsureFolder(Dir + "/Textures");

        ConfigureRockImports();

        Material grass = LitMaterial("JA1_IslandGrass",
            IFN + "Textures/Ground/Grass/Grass_Albedo.png", IFN + "Textures/Ground/Grass/Grass_Normal.png",
            new Color(0.58f, 0.78f, 0.48f), 0.08f);
        Material rock = RockMaterial();

        BuildLighting();
        BuildCamera();
        BuildMainIsland(grass, rock);
        BuildDistantIslands(grass, rock);
        BuildClouds();

        // The old procedural cliff material is no longer used.
        if (AssetDatabase.LoadAssetAtPath<Material>(Dir + "/Materials/JA1_IslandRock.mat") != null)
        {
            AssetDatabase.DeleteAsset(Dir + "/Materials/JA1_IslandRock.mat");
        }

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();

        // Frame the Scene view on the hero shot.
        if (SceneView.lastActiveSceneView != null && Camera.main != null)
        {
            SceneView.lastActiveSceneView.AlignViewToObject(Camera.main.transform);
        }

        Debug.Log("[Jikr Area 1] Scene rebuilt.");
    }

    // ------------------------------------------------------------------------------------------
    // Scene parts
    // ------------------------------------------------------------------------------------------

    private static void BuildLighting()
    {
        var lighting = new GameObject("Lighting");

        var sunGO = new GameObject("Sun");
        sunGO.transform.SetParent(lighting.transform);
        sunGO.transform.rotation = Quaternion.Euler(42f, 35f, 0f);
        var sun = sunGO.AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.color = new Color(1f, 0.98f, 0.93f);
        sun.intensity = 1.2f;
        sun.shadows = LightShadows.Soft;
        sunGO.AddComponent<UniversalAdditionalLightData>();

        var volumeGO = new GameObject("Global Volume");
        volumeGO.transform.SetParent(lighting.transform);
        var volume = volumeGO.AddComponent<Volume>();
        volume.isGlobal = true;
        volume.sharedProfile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath);

        // Same skybox as the Jannah Garden scene.
        RenderSettings.skybox = AssetDatabase.LoadAssetAtPath<Material>(SkyboxPath);
        RenderSettings.sun = sun;
        RenderSettings.ambientMode = AmbientMode.Skybox;
        RenderSettings.ambientIntensity = 1f;
        RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;

        // Long linear fog in the sky's horizon colour softens the far cloud walls into the sky.
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = new Color(0.80f, 0.89f, 1f);
        RenderSettings.fogStartDistance = 150f;
        RenderSettings.fogEndDistance = 1100f;

        DynamicGI.UpdateEnvironment();
    }

    private static void BuildCamera()
    {
        var camGO = new GameObject("Main Camera") { tag = "MainCamera" };
        var cam = camGO.AddComponent<Camera>();
        cam.fieldOfView = 50f;
        cam.nearClipPlane = 0.3f;
        cam.farClipPlane = 2000f;
        cam.clearFlags = CameraClearFlags.Skybox;
        camGO.AddComponent<AudioListener>();
        camGO.AddComponent<UniversalAdditionalCameraData>().renderPostProcessing = true;
        camGO.transform.position = HeroCameraPosition;
        camGO.transform.LookAt(new Vector3(0f, -9f, 0f));
    }

    private static void BuildMainIsland(Material grass, Material rock)
    {
        var root = new GameObject("Floating Island");

        // Rock is 12.7 x 14.7 x 6.5 m as modelled; stretch it taller so the island reads as a
        // deep floating cliff like the reference rather than a shallow dish.
        float[] rim = PlaceRock(root.transform, Vector3.zero, 0f, 3.2f, 4.4f, rock, true);

        var island = new Island(1234, rim)
        {
            Pond = true,
            PondCentre = new Vector2(3f, -3f),
            PondRadius = 6.5f,
            PondDepth = 1.6f,
        };
        island.SetupWater();

        CreateTopObject(island, "JA1_MainIsland_Top", root.transform, Vector3.zero, grass, 48, true);
        BuildPond(island, root.transform);

        // The single tree, behind the pond as seen from the camera: the twisted tree from the
        // Jannah Garden jungle (6m as modelled, pivot at the root flare).
        Vector2 treeXZ = new Vector2(-5f, 7f);
        GameObject tree = Place(TwistedTreePath, root.transform,
            new Vector3(treeXZ.x, island.Height(treeXZ.x, treeXZ.y) - 0.15f, treeXZ.y), 200f, 2.3f);
        if (tree != null)
        {
            tree.name = "The Tree";

            // It is the scene's focal point and only 2.1k triangles at LOD0, but the prefab's
            // transitions plus the Mobile tier's 0.6 LOD bias drop it to the blocky LOD1 canopy
            // from the hero camera. Hold full detail until it is genuinely small on screen.
            var lodGroup = tree.GetComponent<LODGroup>();
            if (lodGroup != null)
            {
                LOD[] lods = lodGroup.GetLODs();
                float[] heights = { 0.05f, 0.015f, 0.002f };
                for (int i = 0; i < lods.Length && i < heights.Length; i++)
                {
                    lods[i].screenRelativeTransitionHeight = heights[i];
                }

                lodGroup.SetLODs(lods);
            }
        }

        DressIsland(island, root.transform, treeXZ);
    }

    private static void BuildPond(Island island, Transform parent)
    {
        // Bake the pond's depth into a texture laid over its footprint, exactly as the Jannah
        // Garden lake does, so the shader's shallow/deep bands, caustics and shore foam all work.
        float size = island.PondRadius * 2f * 1.5f;
        float minX = island.PondCentre.x - size * 0.5f;
        float minZ = island.PondCentre.y - size * 0.5f;
        float depthMax = island.PondDepth + 0.2f;

        const int N = 128;
        var tex = new Texture2D(N, N, TextureFormat.RGBA32, false, true);
        var px = new Color32[N * N];
        for (int y = 0; y < N; y++)
        {
            for (int x = 0; x < N; x++)
            {
                float wx = minX + (x + 0.5f) / N * size;
                float wz = minZ + (y + 0.5f) / N * size;
                float d = Mathf.Clamp01(Mathf.Max(0f, island.WaterY - island.Height(wx, wz)) / depthMax);
                byte b = (byte)(d * 255f);
                px[y * N + x] = new Color32(b, b, b, 255);
            }
        }

        tex.SetPixels32(px);
        tex.Apply();
        string depthPath = Dir + "/Textures/JA1_PondDepth.png";
        File.WriteAllBytes(depthPath, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(depthPath, ImportAssetOptions.ForceUpdate);
        var importer = (TextureImporter)AssetImporter.GetAtPath(depthPath);
        importer.sRGBTexture = false;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.mipmapEnabled = false;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.alphaSource = TextureImporterAlphaSource.None;
        importer.SaveAndReimport();

        var lake = AssetDatabase.LoadAssetAtPath<Material>(LakeMaterialPath);
        var pond = new Material(lake) { name = "JA1_PondWater" };
        pond.SetTexture("_DepthMap", AssetDatabase.LoadAssetAtPath<Texture2D>(depthPath));
        pond.SetVector("_DepthRect", new Vector4(minX, minZ, 1f / size, 1f / size));
        pond.SetFloat("_DepthMax", depthMax);
        // A pond is far shallower than the lake, so pull the colour bands up to match.
        pond.SetFloat("_MidDepth", 0.45f);
        pond.SetFloat("_DeepDepth", 1.2f);
        pond.SetFloat("_CausticMaxDepth", 1.4f);
        pond.SetColor("_DeepColor", new Color(0.10f, 0.42f, 0.82f, 0.82f));
        pond.SetColor("_MidColor", new Color(0.18f, 0.70f, 0.88f, 0.45f));
        pond = SaveAsset(pond, Dir + "/Materials/JA1_PondWater.mat");

        var water = GameObject.CreatePrimitive(PrimitiveType.Plane);
        water.name = "Pond Water";
        Object.DestroyImmediate(water.GetComponent<Collider>());
        water.transform.SetParent(parent, false);
        water.transform.position = new Vector3(island.PondCentre.x, island.WaterY, island.PondCentre.y);
        water.transform.localScale = new Vector3(size / 10f, 1f, size / 10f);
        var renderer = water.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = pond;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
    }

    private static void DressIsland(Island island, Transform parent, Vector2 treeXZ)
    {
        var rng = new System.Random(99);
        Transform dress = new GameObject("Dressing").transform;
        dress.SetParent(parent, false);

        // The twisted tree's roots flare ~2.5m at the scale it is placed at.
        System.Func<Vector2, bool> clear = p => island.PondP(p.x, p.y) < -0.45f && (p - treeXZ).magnitude > 4.5f;
        System.Func<Vector2, float, Vector3> at = (p, sink) => new Vector3(p.x, island.Surface(p.x, p.y) - sink, p.y);
        System.Func<float> rand = () => (float)rng.NextDouble();

        // Pale flat stones near the rim. Each Stones_* prefab is a cluster of several stones
        // spread ~1.5m around its pivot, and at 2-3.5x scale the outer ones used to hang past the
        // rim in mid-air. So every stone is checked on its own: dropped if its footprint reaches
        // the rim, otherwise seated on the ground under it. Then they are merged into one mesh
        // per material (see CombineByMaterial): ~65 tiny draw calls otherwise.
        Transform stones = new GameObject("Stones (merging)").transform;
        stones.SetParent(dress, false);
        string[] slabs = { "Stones_01", "Stones_02" };
        for (int i = 0, placed = 0; i < 400 && placed < 14; i++)
        {
            Vector2 p = island.RandomTopPoint(rng, 0.72f, 0.9f);
            if (!clear(p)) continue;
            GameObject cluster = Place(slabs[rng.Next(slabs.Length)], stones, at(p, 0.04f), rand() * 360f, 2.2f + rand() * 1.4f);
            if (cluster != null) SeatStones(island, cluster, clear);
            placed++;
        }

        CombineByMaterial(stones, dress, "JA1_Stones");

        // Grass: a general scatter, then a denser band along the rim so the edge reads lush
        // rather than as a bare cut-off line.
        string[] grassTufts = { "Grass_01", "Grass_02", "Grass_03" };
        for (int i = 0, placed = 0; i < 3000 && placed < 110; i++)
        {
            Vector2 p = island.RandomTopPoint(rng, 0f, 0.9f);
            if (island.PondP(p.x, p.y) > -0.25f) continue;
            Place(grassTufts[rng.Next(grassTufts.Length)], dress, at(p, 0.05f), rand() * 360f, 0.9f + rand() * 0.7f);
            placed++;
        }

        for (int i = 0, placed = 0; i < 3000 && placed < 34; i++)
        {
            Vector2 p = island.RandomTopPoint(rng, 0.88f, 0.95f);
            if (!clear(p)) continue;
            Place(grassTufts[rng.Next(grassTufts.Length)], dress, at(p, 0.06f), rand() * 360f, 1.1f + rand() * 0.6f);
            placed++;
        }

        // Small leafy plants between the tufts.
        for (int i = 0, placed = 0; i < 3000 && placed < 30; i++)
        {
            Vector2 p = island.RandomTopPoint(rng, 0.05f, 0.92f);
            if (!clear(p)) continue;
            Place("Plant_0" + (1 + rng.Next(8)), dress, at(p, 0.02f), rand() * 360f, 1.3f + rand() * 0.7f);
            placed++;
        }

        // Flowers in patches of one soft colour each - drifts of white, pink, lilac, blue and gold
        // read as a tended heavenly meadow, where a uniform random scatter reads as noise.
        string[][] palettes =
        {
            new[] { "FlowerMeadow_White", "Flower_White", "FlowerMeadow_White" },
            new[] { "FlowerMeadow_Pink", "Flower_Pink", "FlowerMeadow_RedPink" },
            new[] { "FlowerMeadow_Purple", "FlowerMeadow_BluePurple", "Flower_Purple" },
            new[] { "FlowerMeadow_Blue", "Flower_Blue_01", "Flower_Blue_02" },
            new[] { "Flower_Yellow", "FlowerMeadow_White", "Flower_Yellow" },
            new[] { "FlowerMeadow_White", "FlowerMeadow_Pink", "FlowerMeadow_PurpleRedPink" },
        };
        for (int i = 0, patches = 0; i < 1000 && patches < 17; i++)
        {
            Vector2 centre = island.RandomTopPoint(rng, 0.1f, 0.85f);
            if (!clear(centre)) continue;
            string[] palette = palettes[patches % palettes.Length];
            int count = 6 + rng.Next(4);
            float patchRadius = 1.3f + rand() * 1.2f;
            for (int k = 0, tries = 0; k < count && tries < 40; tries++)
            {
                float a = rand() * Mathf.PI * 2f;
                Vector2 p = centre + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (patchRadius * Mathf.Sqrt(rand()));
                if (!clear(p) || island.RimFraction(p.x, p.y) > 0.94f) continue;
                string name = palette[rng.Next(palette.Length)];
                float scale = name.StartsWith("FlowerMeadow") ? 1.7f + rand() * 0.6f : 1.2f + rand() * 0.4f;
                Place(name, dress, at(p, 0.03f), rand() * 360f, scale);
                k++;
            }

            patches++;
        }

        // A ring of white and pink flowers around the tree, just outside its root flare.
        string[] halo = { "FlowerMeadow_White", "FlowerMeadow_White", "Flower_White", "FlowerMeadow_Pink" };
        for (int k = 0; k < 14; k++)
        {
            float a = (k + rand() * 0.6f) / 14f * Mathf.PI * 2f;
            Vector2 p = treeXZ + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (3.4f + rand() * 1.0f);
            if (island.PondP(p.x, p.y) > -0.45f || island.RimFraction(p.x, p.y) > 0.94f) continue;
            Place(halo[rng.Next(halo.Length)], dress, at(p, 0.03f), rand() * 360f, 1.3f + rand() * 0.5f);
        }

        for (int i = 0, placed = 0; i < 400 && placed < 8; i++)
        {
            Vector2 p = island.RandomTopPoint(rng, 0.7f, 0.9f);
            if (!clear(p)) continue;
            Place(GreenBushes[rng.Next(GreenBushes.Length)], dress, at(p, 0.1f), rand() * 360f, 0.8f + rand() * 0.5f);
            placed++;
        }

        // Reeds just outside the waterline.
        string[] reeds = { "Reeds_01", "Reeds_02", "Cattail_01", "Cattail_02", "Reeds_03" };
        for (int i = 0, placed = 0; i < 3000 && placed < 9; i++)
        {
            float a = rand() * Mathf.PI * 2f;
            float d = island.PondRadius * (0.9f + rand() * 0.6f);
            Vector2 p = island.PondCentre + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * d;
            float pp = island.PondP(p.x, p.y);
            if (pp > -0.02f || pp < -0.22f) continue;
            Place(reeds[rng.Next(reeds.Length)], dress, at(p, 0.1f), rand() * 360f, 0.7f + rand() * 0.3f);
            placed++;
        }

        // Mobile: grass, flowers and reeds are ankle-high; their shadows are invisible under the
        // tree and grass-top shading but each one is a second draw in the shadow pass. Only the
        // bushes keep casting.
        foreach (var r in dress.GetComponentsInChildren<Renderer>())
        {
            if (r.sharedMaterial != null && r.sharedMaterial.name.StartsWith("M_SNB"))
            {
                continue;
            }

            r.shadowCastingMode = ShadowCastingMode.Off;
        }
    }

    /// <summary>
    /// Seats each stone of a Stones_* cluster on the grass under it, and removes any whose
    /// footprint reaches the rim or lands in the pond or tree clearing.
    /// </summary>
    private static void SeatStones(Island island, GameObject cluster, System.Func<Vector2, bool> clear)
    {
        foreach (LODGroup stone in cluster.GetComponentsInChildren<LODGroup>())
        {
            LOD[] lods = stone.GetLODs();
            Renderer[] lod0 = lods.Length > 0 ? lods[0].renderers : stone.GetComponentsInChildren<Renderer>();
            Bounds b = default;
            bool any = false;
            foreach (Renderer r in lod0)
            {
                if (r == null) continue;
                if (!any) { b = r.bounds; any = true; }
                else b.Encapsulate(r.bounds);
            }

            if (!any) continue;

            var c = new Vector2(b.center.x, b.center.z);
            float reach = Mathf.Max(b.extents.x, b.extents.z);
            float th = Mathf.Atan2(c.y, c.x);
            bool offEdge = (c.magnitude + reach) / island.Rim(th) > 0.95f;
            if (offEdge || !clear(c))
            {
                Object.DestroyImmediate(stone.gameObject);
                continue;
            }

            // Lowest ground under the footprint, so no corner hangs over a dip; then sink the
            // slab ~30% of its height so it reads as bedded in rather than dropped on top.
            float ground = island.Surface(c.x, c.y);
            for (int k = 0; k < 4; k++)
            {
                float a = k * Mathf.PI * 0.5f;
                ground = Mathf.Min(ground, island.Surface(c.x + Mathf.Cos(a) * b.extents.x, c.y + Mathf.Sin(a) * b.extents.z));
            }

            stone.transform.position += Vector3.up * (ground - b.min.y - b.size.y * 0.3f);
        }
    }

    private static void BuildDistantIslands(Material grass, Material rock)
    {
        var root = new GameObject("Distant Islands");

        // Small floating islets: the same rock, smaller, turned, a little taller than modelled.
        // Spires: the rock stretched far down so its prisms read as columnar cliffs rising out of
        // the cloud sea; their bottoms are lost in the clouds.
        int[] seeds = { 11, 12, 13, 14, 21, 22, 23, 24, 25 };
        float[] scales = { 1.3f, 1.0f, 0.8f, 1.5f, 2.2f, 1.9f, 2.5f, 2.0f, 1.8f };
        float[] heights = { 1.8f, 1.4f, 1.1f, 2.0f, 11f, 10f, 11f, 9f, 9f };
        float[] yaws = { 40f, 130f, 250f, 300f, 15f, 95f, 170f, 220f, 330f };
        Vector3[] positions =
        {
            new Vector3(-120f, -6f, 90f), new Vector3(140f, 12f, 160f), new Vector3(-190f, 30f, 330f), new Vector3(175f, -15f, 40f),
            new Vector3(-330f, -8f, 280f), new Vector3(290f, -14f, 380f), new Vector3(-380f, 6f, 40f), new Vector3(60f, -18f, 470f),
            new Vector3(380f, -4f, 150f),
        };

        for (int s = 0; s < seeds.Length; s++)
        {
            string name = (s >= 4 ? "Spire_" : "Islet_") + seeds[s];
            var holder = new GameObject(name).transform;
            holder.SetParent(root.transform, false);
            holder.position = positions[s];

            float[] rim = PlaceRock(holder, positions[s], yaws[s], scales[s], heights[s], rock, false);
            var island = new Island(seeds[s], rim);
            // 100-500m away: a 64-segment, 8-ring top is indistinguishable from the hero
            // island's 192x48 and is ~1.3k triangles instead of ~6k.
            CreateTopObject(island, "JA1_" + name + "_Top", holder, positions[s], grass, 8, false, 64);

            var rng = new System.Random(seeds[s]);
            for (int i = 0; i < 4; i++)
            {
                Vector2 p = island.RandomTopPoint(rng, 0.1f, 0.75f);
                Place(GreenBushes[rng.Next(GreenBushes.Length)], holder,
                    positions[s] + new Vector3(p.x, island.Height(p.x, p.y) - 0.1f, p.y),
                    (float)rng.NextDouble() * 360f, scales[s] * 1.6f);
            }
        }

        // All of these sit far outside any shadow distance; keep them out of the shadow pass.
        foreach (var r in root.GetComponentsInChildren<Renderer>())
        {
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
        }
    }

    private static void BuildClouds()
    {
        var root = new GameObject("Clouds");

        var baseCloud = AssetDatabase.LoadAssetAtPath<Material>(CloudMaterialPath);
        if (baseCloud == null)
        {
            EditorApplication.ExecuteMenuItem("Tools/Environment/Cloud Bank/Regenerate Noise Texture");
            baseCloud = AssetDatabase.LoadAssetAtPath<Material>(CloudMaterialPath);
        }

        var cloudMat = new Material(baseCloud) { name = "JA1_Clouds" };
        // More camera-facing than the garden's horizon wall: here the cloud sea is mostly seen
        // from above, where upright cards would show their edges.
        cloudMat.SetFloat("_VerticalBillboard", 0.7f);
        cloudMat.SetFloat("_FogInfluence", 0.25f);
        // Fuller, rounder cumulus than the garden's thin horizon bank.
        cloudMat.SetFloat("_Coverage", 0.08f);
        cloudMat.SetFloat("_DensityScale", 3.6f);
        cloudMat.SetFloat("_Opacity", 2.2f);
        cloudMat.SetFloat("_SoftEdge", 0.9f);
        cloudMat.SetFloat("_BottomFade", 0.25f);
        cloudMat.SetFloat("_Turbulence", 0f);
        cloudMat.DisableKeyword("CLOUD_TURBULENCE");
        cloudMat = SaveAsset(cloudMat, Dir + "/Materials/JA1_Clouds.mat");

        // The clouds hugging the island get their own material: they pass right beside (and in
        // front of) the camera, so they dissolve as it closes on them instead of filling the
        // screen, and are a little more upright since they're seen side-on rather than from above.
        var nearMat = new Material(cloudMat) { name = "JA1_CloudsNear" };
        nearMat.SetVector("_NearFade", new Vector4(6f, 22f, 0f, 0f));
        // Fully upright (Y-locked). Intermediate values are a trap with this shader: its
        // camera-facing "up" is the negated camera up, so a blend around 0.3-0.6 swings the
        // card's up axis toward the view direction and the puff collapses into an edge-on sliver
        // whenever the camera looks down on it.
        nearMat.SetFloat("_VerticalBillboard", 0f);
        nearMat.SetFloat("_FogInfluence", 0.1f);
        // Softer than the sea: seen up close against the blue cliff, the sea's high contrast
        // gives each puff a flat, cut-out top edge.
        nearMat.SetFloat("_DensityScale", 2.6f);
        nearMat.SetFloat("_SoftEdge", 1.35f);
        nearMat.SetFloat("_Opacity", 2f);
        // Brighter tops and deeper blue-grey undersides than the sea, so the clouds beside the
        // island read as solid billows in front of it rather than dissolving into it.
        nearMat.SetColor("_LightTint", new Color(1f, 1f, 0.98f));
        nearMat.SetColor("_ShadowTint", new Color(0.6f, 0.67f, 0.8f));
        nearMat.SetFloat("_Absorption", 2.8f);
        nearMat.SetFloat("_BottomFade", 0.35f);
        nearMat.SetVector("_Sway", new Vector4(0.8f, 0.2f, 1.5f, 0.06f));
        nearMat = SaveAsset(nearMat, Dir + "/Materials/JA1_CloudsNear.mat");

        // A flat, unlit sheet under the cloud sea so no gap between puffs ever shows the void.
        var floorMat = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { name = "JA1_CloudFloor" };
        floorMat.SetColor("_BaseColor", new Color(0.86f, 0.92f, 1f));
        floorMat = SaveAsset(floorMat, Dir + "/Materials/JA1_CloudFloor.mat");
        var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
        floor.name = "Cloud Floor";
        Object.DestroyImmediate(floor.GetComponent<Collider>());
        floor.transform.SetParent(root.transform, false);
        // Well below the cloud sea so puffs never intersect it (that shows as a hard line).
        floor.transform.position = new Vector3(0f, -115f, 0f);
        floor.transform.localScale = new Vector3(400f, 1f, 400f);
        var floorRenderer = floor.GetComponent<MeshRenderer>();
        floorRenderer.sharedMaterial = floorMat;
        floorRenderer.shadowCastingMode = ShadowCastingMode.Off;
        floorRenderer.receiveShadows = false;

        var bankGO = new GameObject("Cloud Bank");
        bankGO.transform.SetParent(root.transform, false);
        bankGO.SetActive(false);
        var bank = bankGO.AddComponent<CloudBank>();
        bank.cloudMaterial = cloudMat;
        bank.sectors = 16;
        bank.seed = 4242;
        // Island geometry the near layers are fitted around: the rock's top is at y = 0, its
        // bottom tip at about -29, and its widest (top) rim is ~24m from the centre. The cloud
        // shader has no soft-particle fade (no depth texture on mobile), so a puff card that
        // crosses the rock shows a hard line - the near layers keep the dense middle of each card
        // clear of the rock at that card's height (only the transparent corners can touch it),
        // and the bed under the island keeps its upper edge below the tip.
        bank.layers = new List<CloudBank.Layer>
        {
            // Raised from -72..-52 so the island sits just above the sea instead of high over a
            // distant floor. The hole in the middle is filled by the smaller Island Bed below.
            new CloudBank.Layer
            {
                name = "Cloud Sea", placement = CloudBank.Placement.Disc, radius = 700f, innerRadius = 60f, discCount = 320,
                followTerrain = false, baseHeight = -64f, topHeight = -50f, minWidth = 70f, maxWidth = 130f, heightRatio = 0.5f,
                // Slightly cooler than the island's own clouds - a sea lying in shade far below -
                // so the bright near clouds stand out against it.
                opacity = 1f, innerDensity = 1f, tint = new Color(0.85f, 0.9f, 0.97f), tintVariation = 0.08f, opacityVariation = 0.15f,
            },
            // A thick pillow right under the rock: the island rests on it.
            new CloudBank.Layer
            {
                name = "Island Bed", placement = CloudBank.Placement.Disc, radius = 55f, innerRadius = 0f, discCount = 22,
                followTerrain = false, baseHeight = -52f, topHeight = -43f, minWidth = 38f, maxWidth = 56f, heightRatio = 0.5f,
                opacity = 1f, innerDensity = 1f, tint = Color.white, tintVariation = 0.06f, opacityVariation = 0.1f,
            },
            // The "floating in the clouds" layers: billows hugging the rock, sized from its
            // measured profile (radius ~24m down to y = -18, then tapering to ~6m at -28). Seen
            // from the hero camera the camera-side puffs pass in front of the lower cliff, which
            // is what sinks the island into the cloud rather than hanging it above a floor.
            // Collar: thick, around the tapering underside.
            new CloudBank.Layer
            {
                name = "Island Collar", placement = CloudBank.Placement.Ring, radius = 33f, radiusJitter = 4f,
                baseHeight = -27f, topHeight = -20f, rows = 2, minWidth = 16f, maxWidth = 24f, heightRatio = 0.5f,
                angularSpacing = 0.75f, opacity = 1f, innerDensity = 0.8f, tint = Color.white,
                tintVariation = 0.05f, opacityVariation = 0.2f, material = nearMat,
            },
            // Skirt: around the straight cliff above it, just clear of the face (inner card edge
            // >= 24m). From the hero camera its near side veils the lower half of the cliff - the
            // white-on-blue overlap is what reads as "in" the clouds, since everywhere else these
            // puffs sit against the equally white sea. Its top stays well under the grass edge.
            new CloudBank.Layer
            {
                name = "Island Skirt", placement = CloudBank.Placement.Ring, radius = 36f, radiusJitter = 2f,
                baseHeight = -17f, topHeight = -10f, rows = 2, minWidth = 16f, maxWidth = 24f, heightRatio = 0.62f,
                angularSpacing = 0.8f, opacity = 0.9f, innerDensity = 0.8f, tint = Color.white,
                tintVariation = 0.05f, opacityVariation = 0.3f, material = nearMat,
            },
            // Thin wisps drifting past at and just below the grass, a bit further out.
            new CloudBank.Layer
            {
                name = "Island Wisps", placement = CloudBank.Placement.Disc, radius = 130f, innerRadius = 55f, discCount = 34,
                followTerrain = false, baseHeight = -24f, topHeight = 6f, minWidth = 24f, maxWidth = 44f, heightRatio = 0.45f,
                opacity = 0.6f, innerDensity = 0.7f, tint = Color.white, tintVariation = 0.05f, opacityVariation = 0.4f,
                material = nearMat,
            },
            new CloudBank.Layer
            {
                name = "Horizon Wall", placement = CloudBank.Placement.Ring, radius = 650f, radiusJitter = 60f,
                baseHeight = -70f, topHeight = 20f, rows = 4, minWidth = 120f, maxWidth = 200f, heightRatio = 0.6f,
                angularSpacing = 0.3f, opacity = 1f, innerDensity = 0.8f, tint = Color.white, tintVariation = 0.07f, opacityVariation = 0.15f,
            },
            new CloudBank.Layer
            {
                name = "Far Towers", placement = CloudBank.Placement.Ring, radius = 820f, radiusJitter = 60f,
                baseHeight = -30f, topHeight = 90f, rows = 3, minWidth = 160f, maxWidth = 260f, heightRatio = 0.85f,
                angularSpacing = 0.45f, opacity = 0.9f, innerDensity = 1f, tint = new Color(1f, 0.99f, 0.97f),
                tintVariation = 0.1f, opacityVariation = 0.2f,
            },
            // Big, gappy cumulus rising out of the sea at mid distance, framing the island.
            new CloudBank.Layer
            {
                name = "Cumulus Ring", placement = CloudBank.Placement.Ring, radius = 320f, radiusJitter = 80f,
                baseHeight = -55f, topHeight = 0f, rows = 2, minWidth = 90f, maxWidth = 150f, heightRatio = 0.75f,
                angularSpacing = 0.9f, opacity = 1f, innerDensity = 1f, tint = Color.white, tintVariation = 0.06f, opacityVariation = 0.1f,
            },
            new CloudBank.Layer
            {
                name = "Drifting Puffs", placement = CloudBank.Placement.Disc, radius = 260f, innerRadius = 70f, discCount = 40,
                followTerrain = false, baseHeight = -35f, topHeight = 25f, minWidth = 30f, maxWidth = 60f, heightRatio = 0.6f,
                opacity = 0.9f, innerDensity = 1f, tint = Color.white, tintVariation = 0.06f, opacityVariation = 0.3f,
            },
        };
        bankGO.SetActive(true);
        bank.Rebuild();

        // The side banks sit against the bright cloud sea with the sun behind the camera, so the
        // soft near material dissolves into it. Crisper edges and deeper self-shadow give them
        // readable silhouettes.
        var sideMat = new Material(nearMat) { name = "JA1_CloudsSide" };
        sideMat.SetFloat("_DensityScale", 3.4f);
        sideMat.SetFloat("_SoftEdge", 0.95f);
        sideMat.SetFloat("_Opacity", 2.4f);
        sideMat.SetColor("_ShadowTint", new Color(0.55f, 0.62f, 0.78f));
        sideMat.SetFloat("_Absorption", 3.2f);
        sideMat.SetFloat("_SelfShadowStep", 0.18f);
        sideMat = SaveAsset(sideMat, Dir + "/Materials/JA1_CloudsSide.mat");

        BuildSideClouds(root.transform, sideMat);
    }

    /// <summary>
    /// Cloud banks on the left and right of the main island as framed by the hero camera. The
    /// rings above are symmetric around the island, so from the hero view most of their side
    /// puffs sit against the equally white cloud sea; these are placed for that view.
    ///  * Upper: beside the cliff at island height, rising a little past the grass. Every card's
    ///    inner edge stays >= 25m from the island axis, outside the rock's widest rim (24.8m).
    ///  * Corner: in front of the platform's left and right ends, overlapping the cliff and grass
    ///    edge so they read white-on-blue/green. Kept >= 26m in front of the axis - beyond the
    ///    rock's widest rim - so they can't cross the rock or grass at any lateral position.
    /// </summary>
    private static void BuildSideClouds(Transform parent, Material sideMat)
    {
        Vector3 forward = new Vector3(-HeroCameraPosition.x, 0f, -HeroCameraPosition.z).normalized;
        Vector3 right = new Vector3(forward.z, 0f, -forward.x);

        for (int side = -1; side <= 1; side += 2)
        {
            string label = side < 0 ? "Left" : "Right";
            AddCloudBank(parent, "Side Clouds " + label + " (Upper)", right * (side * 44f), sideMat, 610 + side, new CloudBank.Layer
            {
                name = "Side Upper", placement = CloudBank.Placement.Disc, radius = 7f, innerRadius = 0f, discCount = 7,
                followTerrain = false, baseHeight = -14f, topHeight = 3f, minWidth = 18f, maxWidth = 26f, heightRatio = 0.6f,
                opacity = 1f, innerDensity = 1f, tint = Color.white, tintVariation = 0.06f, opacityVariation = 0.15f,
            });
            // 30m in front of the axis is ~28m from the camera, so the platform's edge (24m out at
            // ~58m) projects at ~12m lateral here: centred there, each cluster straddles the edge.
            AddCloudBank(parent, "Side Clouds " + label + " (Corner)", right * (side * 12.5f) - forward * 30f, sideMat, 620 + side, new CloudBank.Layer
            {
                name = "Side Corner", placement = CloudBank.Placement.Disc, radius = 4f, innerRadius = 0f, discCount = 5,
                followTerrain = false, baseHeight = -15f, topHeight = -4f, minWidth = 8f, maxWidth = 12f, heightRatio = 0.65f,
                opacity = 1f, innerDensity = 1f, tint = Color.white, tintVariation = 0.05f, opacityVariation = 0.2f,
            });
        }
    }

    private static void AddCloudBank(Transform parent, string name, Vector3 position, Material material, int seed,
                                     CloudBank.Layer layer)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.position = position;
        go.SetActive(false);
        var bank = go.AddComponent<CloudBank>();
        bank.cloudMaterial = material;
        bank.sectors = 2;
        bank.seed = seed;
        bank.layers = new List<CloudBank.Layer> { layer };
        go.SetActive(true);
    }

    // ------------------------------------------------------------------------------------------
    // Rock
    // ------------------------------------------------------------------------------------------

    /// <summary>
    /// Instantiates the modelled rock under <paramref name="parent"/> with its prism tops at the
    /// parent's height, and returns its rim outline (radius per angular bin, relative to
    /// <paramref name="origin"/>) for the grass top to follow.
    /// </summary>
    private static float[] PlaceRock(Transform parent, Vector3 origin, float yaw, float scale, float heightScale,
                                     Material material, bool collider)
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(RockModelPath);
        var rock = (GameObject)PrefabUtility.InstantiatePrefab(model, parent);
        rock.name = "Rock";
        rock.transform.position = origin;
        rock.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        rock.transform.localScale = new Vector3(scale, heightScale, scale);

        foreach (var r in rock.GetComponentsInChildren<MeshRenderer>())
        {
            r.sharedMaterial = material;
        }

        // Gather world-space vertices to measure the rim and to seat the rock's top at y = origin.
        var points = new List<Vector3>();
        foreach (var mf in rock.GetComponentsInChildren<MeshFilter>())
        {
            Matrix4x4 m = mf.transform.localToWorldMatrix;
            foreach (Vector3 v in mf.sharedMesh.vertices)
            {
                points.Add(m.MultiplyPoint3x4(v) - origin);
            }

            if (collider)
            {
                mf.gameObject.AddComponent<MeshCollider>().sharedMesh = mf.sharedMesh;
            }
        }

        float top = float.MinValue;
        foreach (Vector3 p in points) top = Mathf.Max(top, p.y);
        rock.transform.position -= new Vector3(0f, top, 0f);

        // Rim = furthest rock vertex per bearing within the top band of the rock.
        float band = 0.9f * heightScale;
        var rim = new float[Bins];
        foreach (Vector3 p in points)
        {
            if (p.y < top - band) continue;
            float th = Mathf.Atan2(p.z, p.x);
            int bin = Mathf.FloorToInt(Mathf.Repeat(th / (Mathf.PI * 2f), 1f) * Bins) % Bins;
            rim[bin] = Mathf.Max(rim[bin], Mathf.Sqrt(p.x * p.x + p.z * p.z));
        }

        // Fill empty bins, then smooth: a short max filter bridges the gaps between prisms so the
        // grass never shows a sawtooth edge, and the blur keeps the turf lip from kinking.
        for (int pass = 0; pass < Bins; pass++)
        {
            bool any = false;
            for (int i = 0; i < Bins; i++)
            {
                if (rim[i] > 0f) continue;
                float a = rim[(i + Bins - 1) % Bins], b = rim[(i + 1) % Bins];
                if (a > 0f || b > 0f) { rim[i] = Mathf.Max(a, b); any = true; }
            }

            if (!any) break;
        }

        var maxed = new float[Bins];
        for (int i = 0; i < Bins; i++)
        {
            float m = 0f;
            for (int k = -2; k <= 2; k++) m = Mathf.Max(m, rim[(i + k + Bins) % Bins]);
            maxed[i] = m;
        }

        var smooth = new float[Bins];
        for (int i = 0; i < Bins; i++)
        {
            float s = 0f;
            for (int k = -3; k <= 3; k++) s += maxed[(i + k + Bins) % Bins];
            // Overhang slightly: the prisms' tops are open (the modelled cap was removed), so the
            // turf must reach past them and drape down over their outer faces.
            smooth[i] = s / 7f * 1.03f;
        }

        GameObjectUtility.SetStaticEditorFlags(rock, StaticEditorFlags.BatchingStatic);
        return smooth;
    }

    private static void ConfigureRockImports()
    {
        var model = (ModelImporter)AssetImporter.GetAtPath(RockModelPath);
        if (model != null && (model.materialImportMode != ModelImporterMaterialImportMode.None || model.importAnimation))
        {
            model.materialImportMode = ModelImporterMaterialImportMode.None;
            model.importAnimation = false;
            model.meshCompression = ModelImporterMeshCompression.Off;
            model.SaveAndReimport();
        }

        SetTextureImport(RockTex + "BaseColor.png", TextureImporterType.Default, true);
        SetTextureImport(RockTex + "Normal.png", TextureImporterType.NormalMap, false);
        SetTextureImport(RockTex + "AO.png", TextureImporterType.Default, false);

        // URP Lit wants smoothness in the alpha of a metallic map; derive it from the roughness bake.
        string msPath = RockTex + "MetalSmooth.png";
        if (!File.Exists(msPath) && File.Exists(RockTex + "Roughness.png"))
        {
            var rough = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            rough.LoadImage(File.ReadAllBytes(RockTex + "Roughness.png"));
            Color32[] src = rough.GetPixels32();
            var dst = new Color32[src.Length];
            for (int i = 0; i < src.Length; i++) dst[i] = new Color32(0, 0, 0, (byte)(255 - src[i].r));
            var ms = new Texture2D(rough.width, rough.height, TextureFormat.RGBA32, false, true);
            ms.SetPixels32(dst);
            ms.Apply();
            File.WriteAllBytes(msPath, ms.EncodeToPNG());
            Object.DestroyImmediate(rough);
            Object.DestroyImmediate(ms);
            AssetDatabase.ImportAsset(msPath, ImportAssetOptions.ForceUpdate);
        }

        SetTextureImport(msPath, TextureImporterType.Default, false);

        SetAndroidTexture(RockTex + "BaseColor.png", TextureImporterFormat.ASTC_6x6);
        SetAndroidTexture(RockTex + "Normal.png", TextureImporterFormat.ASTC_5x5);
        SetAndroidTexture(RockTex + "AO.png", TextureImporterFormat.ASTC_8x8);
        SetAndroidTexture(msPath, TextureImporterFormat.ASTC_8x8);
    }

    private static void SetAndroidTexture(string path, TextureImporterFormat format)
    {
        var importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer == null) return;
        TextureImporterPlatformSettings s = importer.GetPlatformTextureSettings("Android");
        if (s.overridden && s.maxTextureSize == AndroidMaxTexture && s.format == format) return;
        s.overridden = true;
        s.maxTextureSize = AndroidMaxTexture;
        s.format = format;
        importer.SetPlatformTextureSettings(s);
        importer.SaveAndReimport();
    }

    /// <summary>
    /// Merges every LOD0 (or LOD-less) renderer under <paramref name="source"/> into one static
    /// mesh per material under <paramref name="parent"/>, then deletes <paramref name="source"/>.
    /// For small, non-animated props only (no wind): the merged mesh draws with one call per
    /// material and never casts shadows.
    /// </summary>
    private static void CombineByMaterial(Transform source, Transform parent, string prefix)
    {
        var groups = new Dictionary<Material, List<CombineInstance>>();
        var vertexCounts = new Dictionary<Material, int>();
        Matrix4x4 toParent = parent.worldToLocalMatrix;
        foreach (var mr in source.GetComponentsInChildren<MeshRenderer>())
        {
            var lodGroup = mr.GetComponentInParent<LODGroup>();
            if (lodGroup != null)
            {
                LOD[] lods = lodGroup.GetLODs();
                if (lods.Length > 0 && System.Array.IndexOf(lods[0].renderers, mr) < 0) continue;
            }

            var mf = mr.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) continue;
            Material[] mats = mr.sharedMaterials;
            for (int sub = 0; sub < mf.sharedMesh.subMeshCount && sub < mats.Length; sub++)
            {
                if (mats[sub] == null) continue;
                if (!groups.TryGetValue(mats[sub], out var list))
                {
                    groups[mats[sub]] = list = new List<CombineInstance>();
                    vertexCounts[mats[sub]] = 0;
                }

                list.Add(new CombineInstance
                {
                    mesh = mf.sharedMesh, subMeshIndex = sub, transform = toParent * mf.transform.localToWorldMatrix,
                });
                vertexCounts[mats[sub]] += mf.sharedMesh.vertexCount;
            }
        }

        foreach (var pair in groups)
        {
            string name = prefix + "_" + pair.Key.name;
            var mesh = new Mesh
            {
                name = name,
                indexFormat = vertexCounts[pair.Key] > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16,
            };
            mesh.CombineMeshes(pair.Value.ToArray(), true, true);
            mesh.RecalculateBounds();
            mesh = SaveAsset(mesh, Dir + "/Meshes/" + name + ".asset");

            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = pair.Key;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic);
        }

        Object.DestroyImmediate(source.gameObject);
    }

    private static Material RockMaterial()
    {
        var m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "JA1_FloatingRock" };
        m.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(RockTex + "BaseColor.png"));
        m.SetColor("_BaseColor", Color.white);
        m.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>(RockTex + "Normal.png"));
        m.EnableKeyword("_NORMALMAP");
        m.SetTexture("_OcclusionMap", AssetDatabase.LoadAssetAtPath<Texture2D>(RockTex + "AO.png"));
        m.SetFloat("_OcclusionStrength", 1f);
        m.EnableKeyword("_OCCLUSIONMAP");
        var ms = AssetDatabase.LoadAssetAtPath<Texture2D>(RockTex + "MetalSmooth.png");
        if (ms != null)
        {
            m.SetTexture("_MetallicGlossMap", ms);
            m.EnableKeyword("_METALLICSPECGLOSSMAP");
        }

        m.SetFloat("_Metallic", 0f);
        m.SetFloat("_Smoothness", 0.6f);
        return SaveAsset(m, Dir + "/Materials/JA1_FloatingRock.mat");
    }

    // ------------------------------------------------------------------------------------------
    // Grass top mesh
    // ------------------------------------------------------------------------------------------

    private static GameObject CreateTopObject(Island island, string name, Transform parent, Vector3 position,
                                              Material grass, int rings, bool collider, int segments = Bins)
    {
        Mesh mesh = SaveAsset(BuildTopMesh(island, name, segments, rings), Dir + "/Meshes/" + name + ".asset");

        var go = new GameObject("Grass Top");
        go.transform.SetParent(parent, false);
        go.transform.position = position;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = grass;
        if (collider)
        {
            go.AddComponent<MeshCollider>().sharedMesh = mesh;
        }

        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic);
        return go;
    }

    /// <summary>
    /// A radial grid following the island's height field out to the rock's rim, then a short turf
    /// lip that folds down and slightly inward so its lower edge is buried in the rim prisms.
    /// </summary>
    private static Mesh BuildTopMesh(Island island, string name, int NA, int NR)
    {
        var verts = new List<Vector3>();
        var uvs = new List<Vector2>();
        var tris = new List<int>();

        float[] rim = new float[NA];
        float[] rimY = new float[NA];
        for (int j = 0; j < NA; j++)
        {
            rim[j] = island.Rim(j / (float)NA * Mathf.PI * 2f);
        }

        verts.Add(new Vector3(0f, island.Height(0f, 0f), 0f));
        uvs.Add(Vector2.zero);
        for (int i = 1; i <= NR; i++)
        {
            float e = i / (float)NR;
            for (int j = 0; j < NA; j++)
            {
                float th = j / (float)NA * Mathf.PI * 2f;
                float r = rim[j] * e;
                float x = Mathf.Cos(th) * r;
                float z = Mathf.Sin(th) * r;
                // Round the lip over the last few rings.
                float y = island.Height(x, z) - 0.15f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.93f, 1f, e));
                if (i == NR) rimY[j] = y;
                verts.Add(new Vector3(x, y, z));
                uvs.Add(new Vector2(x, z) / 4f);
            }
        }

        // Turf lip. The rock's prisms are open on top (their modelled cap was removed) and their
        // tops sit at y = 0, so the lip first drops straight down past that level at the full rim
        // radius - hiding the open tops from every outside angle - and only then tucks inward, where
        // its lower edge is buried inside the rock.
        float lip = Mathf.Clamp(island.R * 0.05f, 0.4f, 1.2f);
        for (int k = 1; k <= 2; k++)
        {
            for (int j = 0; j < NA; j++)
            {
                float th = j / (float)NA * Mathf.PI * 2f;
                float y1 = Mathf.Min(rimY[j] - 0.25f, -0.5f * lip);
                float y = k == 1 ? y1 : y1 - lip;
                float r = rim[j] * (k == 1 ? 1f : 0.9f);
                float x = Mathf.Cos(th) * r;
                float z = Mathf.Sin(th) * r;
                verts.Add(new Vector3(x, y, z));
                uvs.Add(new Vector2(x, z) / 4f + new Vector2(0f, (rimY[j] - y) / 4f));
            }
        }

        int totalRings = NR + 2;
        System.Func<int, int, int> T = (i, j) => 1 + (i - 1) * NA + (j % NA);
        for (int j = 0; j < NA; j++)
        {
            tris.Add(0); tris.Add(T(1, j + 1)); tris.Add(T(1, j));
        }

        for (int i = 1; i < totalRings; i++)
        {
            for (int j = 0; j < NA; j++)
            {
                int a = T(i, j), b = T(i, j + 1), c = T(i + 1, j), d = T(i + 1, j + 1);
                tris.Add(a); tris.Add(b); tris.Add(c);
                tris.Add(b); tris.Add(d); tris.Add(c);
            }
        }

        Vector3 n = Vector3.Cross(verts[tris[1]] - verts[tris[0]], verts[tris[2]] - verts[tris[0]]);
        if (n.y < 0f)
        {
            for (int i = 0; i < tris.Count; i += 3) (tris[i + 1], tris[i + 2]) = (tris[i + 2], tris[i + 1]);
        }

        var mesh = new Mesh { name = name };
        mesh.SetVertices(verts);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        mesh.RecalculateBounds();
        return mesh;
    }

    // ------------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------------

    private static void SetTextureImport(string path, TextureImporterType type, bool sRGB)
    {
        var importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer == null) return;
        if (importer.textureType == type && importer.sRGBTexture == sRGB) return;
        importer.textureType = type;
        importer.sRGBTexture = sRGB;
        importer.SaveAndReimport();
    }

    private static Material LitMaterial(string name, string albedo, string normal, Color tint, float smoothness)
    {
        var m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = name };
        m.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(albedo));
        m.SetColor("_BaseColor", tint);
        m.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>(normal));
        m.EnableKeyword("_NORMALMAP");
        m.SetFloat("_BumpScale", 1f);
        m.SetFloat("_Smoothness", smoothness);
        return SaveAsset(m, Dir + "/Materials/" + name + ".mat");
    }

    /// <summary>
    /// Writes into an existing asset in place when there is one, so rebuilding keeps GUIDs and
    /// anything else referencing these assets stays connected.
    /// </summary>
    private static T SaveAsset<T>(T obj, string path) where T : Object
    {
        var existing = AssetDatabase.LoadAssetAtPath<T>(path);
        if (existing == null)
        {
            AssetDatabase.CreateAsset(obj, path);
            return obj;
        }

        if (existing is Material existingMat && obj is Material newMat)
        {
            existingMat.shader = newMat.shader;
            existingMat.CopyPropertiesFromMaterial(newMat);
            existingMat.shaderKeywords = newMat.shaderKeywords;
        }
        else if (existing is Mesh existingMesh && obj is Mesh newMesh)
        {
            // Through the Mesh API, not CopySerialized: CopySerialized rewrites the asset data but
            // leaves the GPU copy stale, so the scene keeps drawing the previous shape.
            existingMesh.Clear();
            existingMesh.indexFormat = newMesh.indexFormat;
            existingMesh.SetVertices(newMesh.vertices);
            var uvList = new List<Vector4>();
            for (int ch = 0; ch < 4; ch++)
            {
                newMesh.GetUVs(ch, uvList);
                if (uvList.Count > 0) existingMesh.SetUVs(ch, uvList);
            }

            if (newMesh.colors32.Length > 0) existingMesh.colors32 = newMesh.colors32;
            existingMesh.subMeshCount = newMesh.subMeshCount;
            for (int i = 0; i < newMesh.subMeshCount; i++)
            {
                existingMesh.SetTriangles(newMesh.GetTriangles(i), i);
            }

            existingMesh.normals = newMesh.normals;
            existingMesh.tangents = newMesh.tangents;
            existingMesh.RecalculateBounds();
        }
        else
        {
            EditorUtility.CopySerialized(obj, existing);
        }

        existing.name = Path.GetFileNameWithoutExtension(path);
        EditorUtility.SetDirty(existing);
        Object.DestroyImmediate(obj);
        return existing;
    }

    private static GameObject Place(string prefabName, Transform parent, Vector3 position, float yaw, float scale)
    {
        string path = prefabName.StartsWith("Assets/") ? prefabName : IFN + "Prefabs/" + prefabName + ".prefab";
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (prefab == null)
        {
            Debug.LogWarning("[Jikr Area 1] Missing prefab " + path);
            return null;
        }

        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
        go.transform.position = position;
        go.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        go.transform.localScale = prefab.transform.localScale * scale;
        return go;
    }

    private static void EnsureFolder(string folder)
    {
        if (AssetDatabase.IsValidFolder(folder)) return;
        string[] parts = folder.Split('/');
        string current = parts[0];
        for (int i = 1; i < parts.Length; i++)
        {
            string next = current + "/" + parts[i];
            if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(current, parts[i]);
            current = next;
        }
    }
}
