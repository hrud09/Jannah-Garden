using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

/// <summary>
/// Zaman's expanded copy of "Jikr Area 1" (Assets/Scenes/Zaman/Jikr Area 1 Zaman Update.unity).
/// The original scene and JikrArea1Builder are left untouched.
///
/// Compared with the original:
///  * the centre island is ~30% wider, with a grove of extra trees around the hero tree;
///  * two smaller islands, west and east, each dressed with trees, flowers and grass, joined to
///    the centre island by rope-and-plank bridges (the Cloud Garden bridge, rebuilt here);
///  * the near cloud layers are refitted to the bigger island, and each new island gets its own
///    cloud collar so all three float in the clouds;
///  * the grass and flower dressing is GPU-instanced (InstancedSceneryRenderer).
///
/// Every island is the hand-modelled rock (Assets/Art/Jikr Area 1/Models/JA1_FloatingRock.fbx,
/// read-only here) plus a generated grass top whose outline is measured from the rock's own rim.
///
/// Tools > Environment > Jikr Area 1 > Zaman Update > Rebuild Scene wipes and regenerates the
/// scene's contents and the generated assets in Assets/Art/Jikr Area 1 Zaman Update.
///
/// The pond reuses the Jannah Garden lake shader, which reads water depth from a baked texture in
/// WORLD space: moving the centre island needs a rebuild.
/// </summary>
public static class JikrArea1ZamanBuilder
{
    private const string ScenePath = "Assets/Scenes/Zaman/Jikr Area 1 Zaman Update.unity";
    private const string Dir = "Assets/Art/Jikr Area 1 Zaman Update";
    private const string SourceDir = "Assets/Art/Jikr Area 1";
    private const string RockModelPath = SourceDir + "/Models/JA1_FloatingRock.fbx";
    private const string RockTex = SourceDir + "/Textures/T_FloatingRock_";
    private const string IFN = "Assets/3D Assets/Idyllic Fantasy Nature/";
    private const string SkyboxPath = IFN + "Materials/Skybox/Skybox.mat";
    private const string LakeMaterialPath = "Assets/Materials/Water/LakeWater.mat";
    private const string CloudMaterialPath = "Assets/Materials/Environment/CloudBank.mat";
    private const string VolumeProfilePath = "Assets/Settings/VibrantVolumeProfile.asset";
    private const string SNB = "Assets/Packs and Plugins/StylizedNatureBundle/Prefabs/";
    private const string SNBVeg = SNB + "Vegetation/";
    private const string SNBTrees = SNB + "Trees/LODs/";
    private const string TwistedTreePath = SNBTrees + "Tree_04_a_LOD.prefab";
    private const string Log = "[Jikr Area 1 Zaman] ";

    // Size of the centre island relative to the original scene (rock scale 3.2 -> 5.3). It was
    // 4.2 until the waterfall mountain, lake and river moved onto it.
    private const float MainScale = 5.3f;
    private const float MainHeight = 5.8f;
    // Growth since the 4.2 / 5.0 layout the side islands, clouds and camera were tuned for.
    private const float GrowXZ = MainScale / 4.2f;
    private const float GrowY = MainHeight / 5.0f;
    // How far the side islands moved out so the bridges keep their length.
    private const float SideIslandPush = 7.5f;

    // The hero view, pulled back from the original (13, 6, -56) so the islands fit in.
    private static readonly Vector3 HeroCameraPosition = new Vector3(28.8f, 28.1f, -130.4f);
    private static readonly Vector3 HeroLookAt = new Vector3(0f, -10f, 8f);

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
                return CarveStream(x, z, Mathf.Lerp(WaterY - 0.05f, g, Mathf.SmoothStep(0f, 1f, -p / 0.3f)));
            }

            return CarveStream(x, z, g);
        }

        // ---- Stream: a channel from the pond to the rim, where it pours off as a waterfall ----

        public List<Vector2> Stream;
        public float StreamHalfWidth = 1.2f;
        private float[] streamS, streamWater;
        public float StreamLength => streamS == null ? 0f : streamS[streamS.Length - 1];

        /// <summary>
        /// Water level along the stream: the pond's level until it leaves the pond, then falling
        /// steadily to just under the rim, never above the natural bank beside it.
        /// </summary>
        public void SetupStream()
        {
            int n = Stream.Count;
            streamS = new float[n];
            streamWater = new float[n];
            for (int i = 1; i < n; i++) streamS[i] = streamS[i - 1] + (Stream[i] - Stream[i - 1]).magnitude;

            int exit = 0;
            while (exit < n - 1 && PondP(Stream[exit].x, Stream[exit].y) > -0.3f) exit++;
            Vector2 end = Stream[n - 1];
            float endLevel = Ground(end.x, end.y) - 0.15f - 0.3f;
            for (int i = 0; i < n; i++)
            {
                float w;
                if (i <= exit) w = WaterY;
                else w = Mathf.Lerp(WaterY, endLevel, (streamS[i] - streamS[exit]) / Mathf.Max(0.01f, streamS[n - 1] - streamS[exit]));
                if (i > exit) w = Mathf.Min(w, Ground(Stream[i].x, Stream[i].y) - 0.3f);
                if (i > 0) w = Mathf.Min(w, streamWater[i - 1]);
                streamWater[i] = w;
            }
        }

        public float StreamWater(float s)
        {
            if (s <= 0f) return streamWater[0];
            for (int i = 1; i < streamS.Length; i++)
            {
                if (s <= streamS[i])
                    return Mathf.Lerp(streamWater[i - 1], streamWater[i], (s - streamS[i - 1]) / Mathf.Max(1e-4f, streamS[i] - streamS[i - 1]));
            }

            return streamWater[streamWater.Length - 1];
        }

        public Vector2 StreamPoint(float s, out Vector2 dir)
        {
            for (int i = 1; i < streamS.Length; i++)
            {
                if (s <= streamS[i] || i == streamS.Length - 1)
                {
                    dir = (Stream[i] - Stream[i - 1]).normalized;
                    float f = Mathf.Clamp01((s - streamS[i - 1]) / Mathf.Max(1e-4f, streamS[i] - streamS[i - 1]));
                    return Vector2.Lerp(Stream[i - 1], Stream[i], f);
                }
            }

            dir = Vector2.right;
            return Stream[0];
        }

        /// <summary>Distance to the stream's centre line and the arc length of the nearest point.</summary>
        public float StreamDistance(float x, float z, out float s)
        {
            s = 0f;
            float best = float.MaxValue;
            var p = new Vector2(x, z);
            for (int i = 1; i < Stream.Count; i++)
            {
                Vector2 a = Stream[i - 1], ab = Stream[i] - a;
                float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(1e-6f, ab.sqrMagnitude));
                float d = (a + ab * t - p).sqrMagnitude;
                if (d < best) { best = d; s = streamS[i - 1] + t * (streamS[i] - streamS[i - 1]); }
            }

            return Mathf.Sqrt(best);
        }

        private float CarveStream(float x, float z, float h)
        {
            if (streamS == null) return h;
            float bank = StreamHalfWidth * 2f;
            float d = StreamDistance(x, z, out float s);
            if (d >= bank) return h;
            float bed = StreamWater(s) - 0.38f;
            float carved = Mathf.Lerp(bed, h, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(StreamHalfWidth * 0.6f, bank, d)));
            return Mathf.Min(h, carved);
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

        // ---- World-space helpers (the island's local frame is its Centre, unrotated) ----

        public string Name;
        public Vector3 Centre;
        /// <summary>Lowest point of the rock, world y (measured when the rock is placed).</summary>
        public float BottomY;

        public float RimW(float th) => Rim(th);

        /// <summary>World grass height, or float.MinValue off the island.</summary>
        public float SurfaceW(float x, float z)
        {
            float lx = x - Centre.x, lz = z - Centre.z;
            if (RimFraction(lx, lz) > 1f) return float.MinValue;
            return Centre.y + Surface(lx, lz);
        }
    }

    private static Island mainIsland, westIsland, eastIsland, lakeIsland;

    // ------------------------------------------------------------------------------------------
    // Entry point
    // ------------------------------------------------------------------------------------------

    [MenuItem("Tools/Environment/Jikr Area 1/Zaman Update/Rebuild Scene", priority = 41)]
    public static void Rebuild()
    {
        if (AssetDatabase.LoadAssetAtPath<GameObject>(RockModelPath) == null)
        {
            Debug.LogError(Log + "Rock model missing at " + RockModelPath);
            return;
        }

        Scene scene = SceneManager.GetActiveScene();
        if (scene.path != ScenePath)
        {
            if (scene.isDirty && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                return;
            }

            if (File.Exists(ScenePath))
            {
                scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            }
            else
            {
                scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                EditorSceneManager.SaveScene(scene, ScenePath);
            }
        }

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            Object.DestroyImmediate(root);
        }

        EnsureFolder(Dir + "/Meshes");
        EnsureFolder(Dir + "/Materials");
        EnsureFolder(Dir + "/Textures");
        ClearZones.Clear();
        Falls.Clear();
        DistantKeepOut.Clear();
        woodMat = ropeMat = null;
        waterfallMat = streamMat = nearCloudMat = null;

        ConfigureRockImports();

        Material grass = LitMaterial("JA1_IslandGrass",
            IFN + "Textures/Ground/Grass/Grass_Albedo.png", IFN + "Textures/Ground/Grass/Grass_Normal.png",
            new Color(0.58f, 0.78f, 0.48f), 0.08f);
        Material rock = RockMaterial();

        BuildLighting();
        BuildCamera();

        var islandsRoot = new GameObject("Floating Islands").transform;
        BuildIslands(islandsRoot, grass, rock);
        // Springs out of the cliffs on the camera-facing sides, clear of the bridges and the
        // stream's own fall.
        PlanSpring(mainIsland, mainRoot, "Waterfall (Spring Left)", -0.9f, 4f, 1.9f, 911);
        PlanSpring(westIsland, westRoot, "Waterfall (West)", -0.75f, 3f, 1.5f, 921);
        PlanSpring(eastIsland, eastRoot, "Waterfall (East)", 0.6f, 3f, 1.35f, 931);
        BuildRopeBridge(islandsRoot, "Rope Bridge West", mainIsland, westIsland, 31);
        BuildRopeBridge(islandsRoot, "Rope Bridge East", mainIsland, eastIsland, 32);
        BuildRopeBridge(islandsRoot, "Rope Bridge Waterfall Island", mainIsland, lakeIsland, 33);
        BuildRiverBridge(mainIsland, mainRoot);
        DressAll();
        BuildLakeMountain(mainIsland, mainRoot, MountainSize);
        InstanceDressing(islandsRoot);

        BuildDistantIslands(grass, rock);
        BuildClouds();
        BuildWaterfalls();
        JikrArea1CloudBuilder.Build(); // replaces the CloudBank clouds above, which stay in the scene switched off
        JikrArea1WaterfallBuilder.Build(); // likewise replaces the look of the falls, rivers and lake foam built above
        JikrArea1LakeRocksBuilder.Build();
        JikrArea1ButterfliesBuilder.Build(); // over the flowers planted above
        JikrArea1TreeGlowBuilder.Build(); // last: it changes the leaves of trees already planted

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();

        // Frame the Scene view on the hero shot.
        if (SceneView.lastActiveSceneView != null && Camera.main != null)
        {
            SceneView.lastActiveSceneView.AlignViewToObject(Camera.main.transform);
        }

        int renderers = 0, tris = 0;
        foreach (var mf in islandsRoot.GetComponentsInChildren<MeshFilter>())
        {
            var mr = mf.GetComponent<MeshRenderer>();
            if (mr == null || mf.sharedMesh == null) continue;
            var lod = mr.GetComponentInParent<LODGroup>();
            if (lod != null && System.Array.IndexOf(lod.GetLODs()[0].renderers, mr) < 0) continue;
            renderers++;
            tris += (int)(mf.sharedMesh.GetIndexCount(0) / 3);
        }

        Debug.Log(Log + "Scene rebuilt. Islands: " + renderers + " LOD0 renderers (+ instanced dressing), ~" + tris + " tris.");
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
        cam.fieldOfView = 55f;
        cam.nearClipPlane = 0.3f;
        cam.farClipPlane = 2000f;
        cam.clearFlags = CameraClearFlags.Skybox;
        camGO.AddComponent<AudioListener>();
        camGO.AddComponent<UniversalAdditionalCameraData>().renderPostProcessing = true;
        camGO.transform.position = HeroCameraPosition;
        camGO.transform.LookAt(HeroLookAt);
        // The island layout is placed on the HeroLookAt axes; turn the view a few degrees right
        // so the four islands (the waterfall island sits front-right) are centred in frame.
        camGO.transform.Rotate(0f, 4f, 0f, Space.World);
    }

    private static Transform mainRoot, westRoot, eastRoot, lakeRoot;
    private static Vector2 heroTreeXZ;

    /// <summary>The camera's view axes in the ground plane, for placing things in the hero frame.</summary>
    private static void HeroAxes(out Vector3 forward, out Vector3 right)
    {
        forward = HeroLookAt - HeroCameraPosition;
        forward.y = 0f;
        forward.Normalize();
        right = new Vector3(forward.z, 0f, -forward.x);
    }

    /// <summary>
    /// The three islands' rocks and grass tops (no dressing yet: the bridges must claim their
    /// landings first, see DressAll).
    /// </summary>
    private static void BuildIslands(Transform islandsRoot, Material grass, Material rock)
    {
        // ---- Centre island: the original, ~30% wider. The rock is 12.7 x 14.7 x 6.5 m as
        // modelled, stretched taller so it reads as a deep floating cliff.
        mainRoot = new GameObject("Centre Island").transform;
        mainRoot.SetParent(islandsRoot, false);
        float[] rim = PlaceRock(mainRoot, Vector3.zero, 0f, MainScale, MainHeight, rock, true);
        // The user's layout (top view, camera at the bottom): (1) the waterfall mountain across
        // the back, (2) the lake it pours into in front of it, (3) the river from the lake to the
        // camera-facing rim, where it pours off as the main waterfall, with a footbridge over it.
        mainIsland = new Island(1234, rim)
        {
            Name = "Centre Island",
            Pond = true,
            PondDepth = 2.0f,
            StreamHalfWidth = 1.6f,
        };
        Vector2 mainToCam = new Vector2(HeroCameraPosition.x, HeroCameraPosition.z).normalized;
        mainIsland.PondCentre = -mainToCam * mainIsland.R * 0.2f + new Vector2(-mainToCam.y, mainToCam.x) * 1.0f;
        mainIsland.PondRadius = mainIsland.R * 0.27f;
        mainIsland.BottomY = RockBottom(mainRoot);
        mainIsland.SetupWater();
        PlanStream(mainIsland, 0.22f, 2.5f);
        PlanLakeMountain(mainIsland, MountainSize);
        CreateTopObject(mainIsland, "JA1_MainIsland_Top", mainRoot, Vector3.zero, grass, 64, true);
        BuildPond(mainIsland, mainRoot);
        BuildStreamWater(mainIsland, mainRoot);

        // ---- Two smaller islands to the left and right of the hero view, a little behind the
        // centre island so all three read in one frame, with the bridges running across it.
        // Each is pushed out by as much as the centre island grew, so the bridges keep their span.
        HeroAxes(out Vector3 fwd, out Vector3 right);
        System.Func<Vector3, Vector3> push = p => p + new Vector3(p.x, 0f, p.z).normalized * SideIslandPush;
        westIsland = BuildSideIsland(islandsRoot, "West Island", push(right * -64f + fwd * 24f + Vector3.up * 2.5f),
            2.45f, 3.5f, 70f, 2101, grass, rock, out westRoot);
        eastIsland = BuildSideIsland(islandsRoot, "East Island", push(right * 66f + fwd * 30f + Vector3.down * 2f),
            2.15f, 3.1f, 205f, 2202, grass, rock, out eastRoot);

        // ---- The waterfall island: in front of the centre island and to the right, lower than
        // the others so the hero camera looks down into its lake. The lake sits at the back of
        // the island and drains through a wide stream into a big waterfall facing the camera.
        lakeIsland = BuildSideIsland(islandsRoot, "Waterfall Island", push(right * 40f + fwd * -50f + Vector3.down * 6f),
            2.65f, 3.7f, 140f, 2303, grass, rock, out lakeRoot, isl =>
            {
                Vector2 toCam = new Vector2(HeroCameraPosition.x - isl.Centre.x, HeroCameraPosition.z - isl.Centre.z).normalized;
                isl.Pond = true;
                isl.PondCentre = -toCam * isl.R * 0.3f + new Vector2(-toCam.y, toCam.x) * 1.5f;
                isl.PondRadius = isl.R * 0.36f;
                isl.PondDepth = 1.9f;
                isl.StreamHalfWidth = 1.55f;
                isl.SetupWater();
                PlanStream(isl, -0.12f, 2.5f);
            });
        BuildPond(lakeIsland, lakeRoot, "_Lake");
        BuildStreamWater(lakeIsland, lakeRoot, "_Lake", 941);
    }

    // ------------------------------------------------------------------------------------------
    // Stream and waterfalls
    // ------------------------------------------------------------------------------------------

    private struct FallSpec
    {
        public string Name;
        public Transform Parent;
        public Vector3 Start, Outward;
        public float Width, UvStart;
        public int Seed;
    }

    private static readonly List<FallSpec> Falls = new List<FallSpec>();
    private static Material waterfallMat, streamMat, nearCloudMat;
    private const float FallEndY = -43f;
    private const string NoisePath = "Assets/Textures/Environment/CloudBankNoise.png";

    /// <summary>Bearing (radians, atan2 z/x) from an island's centre toward the hero camera.</summary>
    private static float CameraBearing(Island isl)
    {
        return Mathf.Atan2(HeroCameraPosition.z - isl.Centre.z, HeroCameraPosition.x - isl.Centre.x);
    }

    /// <summary>
    /// The pond overflows into a gently curving stream that runs to the front-right rim of the
    /// centre island (the side facing the hero camera) and pours off it as the main waterfall.
    /// </summary>
    private static void PlanStream(Island isl, float bearingOffset = 0.3f, float bend = 3.5f)
    {
        float th = CameraBearing(isl) + bearingOffset;
        Vector2 start = isl.PondCentre;
        Vector2 end = new Vector2(Mathf.Cos(th), Mathf.Sin(th)) * (isl.Rim(th) * 0.995f);
        Vector2 mid = (start + end) * 0.5f;
        Vector2 perp = new Vector2(-(end - start).y, (end - start).x).normalized;
        Vector2 ctrl = mid + perp * bend;
        isl.Stream = new List<Vector2>();
        const int N = 48;
        for (int i = 0; i <= N; i++)
        {
            float t = i / (float)N;
            isl.Stream.Add((1 - t) * (1 - t) * start + 2 * (1 - t) * t * ctrl + t * t * end);
        }

        isl.SetupStream();

        // Keep the meadow, stones and trees off the stream and its banks.
        for (float s = 0f; s <= isl.StreamLength; s += 1.2f)
        {
            Vector2 p = isl.StreamPoint(s, out _);
            ClearZones.Add(new Vector3(isl.Centre.x + p.x, isl.Centre.z + p.y, isl.StreamHalfWidth * 1.6f));
        }
    }

    private static void EnsureWaterMaterials()
    {
        if (waterfallMat != null) return;
        var noise = AssetDatabase.LoadAssetAtPath<Texture2D>(NoisePath);
        if (noise == null)
        {
            EditorApplication.ExecuteMenuItem("Tools/Environment/Cloud Bank/Regenerate Noise Texture");
            noise = AssetDatabase.LoadAssetAtPath<Texture2D>(NoisePath);
        }

        var shader = Shader.Find("Jannah/Environment/Sky Waterfall");
        var m = new Material(shader) { name = "JA1_Waterfall" };
        m.SetTexture("_NoiseTex", noise);
        m.SetColor("_Color", new Color(0.88f, 0.96f, 1f));
        m.SetColor("_DeepColor", new Color(0.5f, 0.74f, 0.95f));
        m.SetFloat("_Speed", 8f);
        m.SetFloat("_Opacity", 1.25f);
        m.SetFloat("_DissolveStart", 0.6f);
        m.SetFloat("_FogInfluence", 0.4f);
        waterfallMat = SaveAsset(m, Dir + "/Materials/JA1_Waterfall.mat");

        // The stream: the same flowing streaks, slower, bluer and denser so it reads as water
        // over the channel bed rather than white spray.
        m = new Material(shader) { name = "JA1_Stream" };
        m.SetTexture("_NoiseTex", noise);
        m.SetColor("_Color", new Color(0.62f, 0.86f, 0.98f));
        m.SetColor("_DeepColor", new Color(0.18f, 0.5f, 0.82f));
        m.SetColor("_FoamColor", new Color(0.92f, 0.98f, 1f));
        m.SetFloat("_Speed", 2.2f);
        m.SetVector("_StreakTiling", new Vector4(1.4f, 0.09f, 0f, 0f));
        m.SetFloat("_Opacity", 1.7f);
        m.SetFloat("_EdgeSoftness", 0.3f);
        m.SetFloat("_DissolveStart", 1f);
        m.SetFloat("_FogInfluence", 0.4f);
        streamMat = SaveAsset(m, Dir + "/Materials/JA1_Stream.mat");
    }

    /// <summary>
    /// The stream's water: a ribbon at the water level from just inside the pond to the rim,
    /// tucked under the channel banks at both sides. Its end becomes the main waterfall.
    /// </summary>
    private static void BuildStreamWater(Island isl, Transform parent, string tag = "", int fallSeed = 901)
    {
        EnsureWaterMaterials();
        float s0 = 0f;
        while (s0 < isl.StreamLength)
        {
            Vector2 q = isl.StreamPoint(s0, out _);
            if (isl.PondP(q.x, q.y) < 0.2f) break;
            s0 += 0.25f;
        }

        var verts = new List<Vector3>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector2>();
        var tris = new List<int>();
        float half = isl.StreamHalfWidth * 1.3f;
        int rows = 0;
        float len = isl.StreamLength;
        for (float s = s0; ; s += 0.5f)
        {
            if (s > len) s = len;
            Vector2 p = isl.StreamPoint(s, out Vector2 dir);
            Vector2 side = new Vector2(-dir.y, dir.x);
            float y = isl.StreamWater(s) + 0.03f;
            for (int j = 0; j <= 2; j++)
            {
                float u = j / 2f;
                Vector2 q = p + side * ((u - 0.5f) * 2f * half);
                verts.Add(new Vector3(isl.Centre.x + q.x, isl.Centre.y + y, isl.Centre.z + q.y) - parent.position);
                // Measured from the pond end, so the shader's first-metre fade-in blends the start into the pond.
                uv0.Add(new Vector2(u, s - s0));
                uv1.Add(Vector2.zero);
            }

            if (rows > 0)
            {
                int a = (rows - 1) * 3;
                for (int j = 0; j < 2; j++)
                {
                    int b = a + j;
                    tris.AddRange(new[] { b, b + 3, b + 1, b + 1, b + 3, b + 4 });
                }
            }

            rows++;
            if (s >= len) break;
        }

        var mesh = new Mesh { name = "JA1_Stream" + tag };
        mesh.SetVertices(verts);
        mesh.SetUVs(0, uv0);
        mesh.SetUVs(1, uv1);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        mesh = SaveAsset(mesh, Dir + "/Meshes/JA1_Stream" + tag + ".asset");

        var go = new GameObject("Stream");
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = streamMat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;

        // The main waterfall continues the stream over the rim.
        Vector2 endP = isl.StreamPoint(len, out Vector2 endDir);
        Falls.Add(new FallSpec
        {
            Name = "Waterfall (Stream" + tag + ")", Parent = parent,
            Start = isl.Centre + new Vector3(endP.x, isl.StreamWater(len) + 0.03f, endP.y),
            Outward = new Vector3(endDir.x, 0f, endDir.y), Width = half * 2f, UvStart = len - s0, Seed = fallSeed,
        });
    }

    /// <summary>
    /// A spring gushing out of an island's cliff face at <paramref name="bearing"/> (relative to
    /// the hero-camera bearing), <paramref name="below"/> metres under the grass. The face is
    /// found by raycasting the rock's colliders, and the ribbon starts just inside it.
    /// </summary>
    private static void PlanSpring(Island isl, Transform parent, string name, float bearing, float below, float width, int seed)
    {
        float th = CameraBearing(isl) + bearing;
        var outward = new Vector3(Mathf.Cos(th), 0f, Mathf.Sin(th));
        Vector3 from = isl.Centre + outward * (isl.Rim(th) + 20f) + Vector3.down * below;
        Physics.SyncTransforms();
        foreach (RaycastHit hit in Physics.RaycastAll(from, -outward, 60f))
        {
            if (hit.collider.name == "Grass Top" || !hit.collider.transform.IsChildOf(parent)) continue;
            // RaycastAll is unordered: take the outermost rock face.
            Vector3 face = hit.point;
            foreach (RaycastHit h2 in Physics.RaycastAll(from, -outward, 60f))
            {
                if (h2.collider.name == "Grass Top" || !h2.collider.transform.IsChildOf(parent)) continue;
                if (h2.distance < (from - face).magnitude) face = h2.point;
            }

            Falls.Add(new FallSpec
            {
                Name = name, Parent = parent, Start = face - outward * 0.6f, Outward = outward,
                Width = width, UvStart = 0f, Seed = seed,
            });
            return;
        }

        Debug.LogWarning(Log + "No cliff face found for " + name);
    }

    /// <summary>
    /// Every planned waterfall: an arcing ribbon (a broad main sheet and a thinner one beside it,
    /// the Cloud Garden fall) that drops to just above the cloud bed and dissolves into spray.
    /// </summary>
    private static void BuildWaterfalls()
    {
        EnsureWaterMaterials();
        foreach (FallSpec f in Falls)
        {
            Vector3 outward = f.Outward.normalized;
            Vector3 across = Vector3.Cross(Vector3.up, outward);
            float length = f.Start.y - FallEndY + 3.5f;
            var verts = new List<Vector3>();
            var uv0 = new List<Vector2>();
            var uv1 = new List<Vector2>();
            var tris = new List<int>();
            var rng = new System.Random(f.Seed);
            Vector3 origin = f.Parent.position;

            for (int sheet = 0; sheet < 2; sheet++)
            {
                float w0 = sheet == 0 ? f.Width : f.Width * 0.45f;
                Vector3 offset = sheet == 0 ? Vector3.zero : across * (f.Width * 0.55f * (rng.Next(2) == 0 ? -1f : 1f)) + outward * 0.35f;
                float vOffset = f.UvStart + (sheet == 0 ? 0f : 13f + (float)rng.NextDouble() * 10f);
                float len = sheet == 0 ? length : length * 0.8f;
                const int Seg = 36;
                int baseIndex = verts.Count;
                float arc = 0f;
                Vector3 start = f.Start + offset;
                Vector3 prev = start;
                for (int i = 0; i <= Seg; i++)
                {
                    float s = i / (float)Seg * len;
                    float outD = 3.4f * (1f - Mathf.Exp(-s / 3f));
                    float drop = s * s / (s + 3.5f);
                    Vector3 c = start + outward * outD + Vector3.down * drop;
                    arc += (c - prev).magnitude;
                    prev = c;
                    float w = w0 * (1f + 0.8f * s / len);
                    for (int j = 0; j <= 2; j++)
                    {
                        float u = j / 2f;
                        // The middle bows outward, but only once the water has left the brink: a
                        // bulge at the top row would make the sheet's top edge a V that no longer
                        // meets the straight end of the stream, opening a gap that shows the turf
                        // lip beneath.
                        float bulge = j == 1 ? w * 0.18f * Mathf.SmoothStep(0f, 1f, s / 2.5f) : 0f;
                        verts.Add(c + across * ((u - 0.5f) * w) + outward * bulge - origin);
                        uv0.Add(new Vector2(u, arc + vOffset));
                        uv1.Add(new Vector2(i / (float)Seg, 0f));
                    }
                }

                for (int i = 0; i < Seg; i++)
                {
                    for (int j = 0; j < 2; j++)
                    {
                        int a = baseIndex + i * 3 + j, b = a + 1, c = a + 3, d = a + 4;
                        tris.AddRange(new[] { a, c, b, b, c, d });
                    }
                }
            }

            string assetName = "JA1_" + f.Name.Replace(' ', '_').Replace("(", "").Replace(")", "");
            var mesh = new Mesh { name = assetName };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uv0);
            mesh.SetUVs(1, uv1);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh = SaveAsset(mesh, Dir + "/Meshes/" + assetName + ".asset");

            var go = new GameObject(f.Name);
            go.transform.SetParent(f.Parent, false);
            go.transform.position = origin;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = waterfallMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;

            // Spray where it dissolves, and a softer veil of mist a little higher.
            Vector3 end = f.Start + outward * 3.4f + Vector3.down * (f.Start.y - FallEndY);
            float sw = f.Width;
            AddCloudBank(go.transform, "Spray", end, nearCloudMat, f.Seed, new CloudBank.Layer
            {
                name = "Spray", placement = CloudBank.Placement.Disc, radius = sw * 1.3f, innerRadius = 0f, discCount = 4,
                followTerrain = false, baseHeight = -3f, topHeight = 3f, minWidth = sw * 3.2f, maxWidth = sw * 5.2f, heightRatio = 0.6f,
                opacity = 0.7f, innerDensity = 1f, tint = Color.white, tintVariation = 0.04f, opacityVariation = 0.2f,
            });
            AddCloudBank(go.transform, "Mist", end + Vector3.up * 9f, nearCloudMat, f.Seed + 50, new CloudBank.Layer
            {
                name = "Mist", placement = CloudBank.Placement.Disc, radius = sw * 0.8f, innerRadius = 0f, discCount = 2,
                followTerrain = false, baseHeight = -2f, topHeight = 2f, minWidth = sw * 2.4f, maxWidth = sw * 3.4f, heightRatio = 0.7f,
                opacity = 0.35f, innerDensity = 1f, tint = Color.white, tintVariation = 0.03f, opacityVariation = 0.2f,
            });
        }

        Debug.Log(Log + "Waterfalls: " + Falls.Count);
    }

    // ------------------------------------------------------------------------------------------
    // Waterfall mountain (the Jannah Garden jungle waterfall, rebuilt on the Waterfall Island)
    // ------------------------------------------------------------------------------------------

    private const string TS = "Assets/Packs and Plugins/ToonScapes/Spring Isles/";
    private const string TSPrefabs = TS + "Prefabs/";

    // Island-local: where the fall lands in the lake, and the direction away from the camera.
    private static Vector2 mtnFall, mtnAway;
    // The mountain's size relative to the first build on the (smaller) Waterfall Island.
    private const float MountainSize = 1.3f;

    /// <summary>
    /// Island-local centres of the ridge boulders that carry the mountain round the back rim on
    /// both sides of the fall (the user's area "1"): (angle from the away direction in degrees,
    /// fraction of the rim radius).
    /// </summary>
    private static readonly Vector2[] RidgeSlots =
    {
        new Vector2(22f, 0.7f), new Vector2(-24f, 0.7f), new Vector2(40f, 0.76f), new Vector2(-42f, 0.76f),
    };

    private static Vector2 RidgePoint(Island isl, Vector2 slot)
    {
        float th = Mathf.Atan2(mtnAway.y, mtnAway.x) + slot.x * Mathf.Deg2Rad;
        return new Vector2(Mathf.Cos(th), Mathf.Sin(th)) * (isl.Rim(th) * slot.y);
    }

    /// <summary>
    /// A small rocky mountain at the back of the lake (the side away from the hero camera), with
    /// a waterfall pouring off it into the lake - the same build as the Jannah Garden jungle
    /// waterfall: ToonScapes boulders forming a gorge, the pack's waterfall sheet, ripples, foam
    /// and mist - and a lower ridge running round the back rim to either side. Here only the
    /// plan: the footprint is claimed so trees and meadow keep off it.
    /// </summary>
    private static void PlanLakeMountain(Island isl, float f)
    {
        Vector2 toCam = new Vector2(HeroCameraPosition.x - isl.Centre.x, HeroCameraPosition.z - isl.Centre.z).normalized;
        mtnAway = -toCam;
        Vector2 side = new Vector2(-mtnAway.y, mtnAway.x);
        mtnFall = isl.PondCentre + mtnAway * (isl.PondRadius * 0.62f);
        System.Action<Vector2, float> claim = (p, r) => ClearZones.Add(new Vector3(isl.Centre.x + p.x, isl.Centre.z + p.y, r));
        claim(mtnFall + mtnAway * 5.5f * f, 6.5f * f);
        claim(mtnFall + mtnAway * 8f * f, 6.5f * f);
        claim(mtnFall + mtnAway * 2.5f * f + side * 6f * f, 4.5f * f);
        claim(mtnFall + mtnAway * 2.5f * f - side * 6f * f, 4.5f * f);
        foreach (Vector2 slot in RidgeSlots) claim(RidgePoint(isl, slot), 4.6f);
    }

    private static GameObject PlaceTS(string rel, Transform parent, Vector3 pos, float yaw, float scale)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(TSPrefabs + rel + ".prefab");
        if (prefab == null)
        {
            Debug.LogWarning(Log + "Missing ToonScapes prefab " + rel);
            return null;
        }

        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
        go.transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, yaw, 0f));
        go.transform.localScale = Vector3.one * scale;
        return go;
    }

    /// <summary>
    /// Places a boulder so its top is at <paramref name="topY"/>, then lowers it if its foot
    /// would hang above the grass anywhere under it. Returns its world bounds.
    /// </summary>
    private static Bounds PlaceBoulder(string rel, Transform parent, Vector3 xz, float topY, float yaw, float scale, Island isl)
    {
        GameObject go = PlaceTS(rel, parent, xz, yaw, scale);
        if (go == null) return new Bounds(xz, Vector3.one);
        Bounds b = WorldBounds(go);
        go.transform.position += Vector3.up * (topY - b.max.y);
        b = WorldBounds(go);
        float ground = float.MaxValue;
        for (int k = 0; k < 5; k++)
        {
            float a = k * Mathf.PI * 0.5f;
            Vector2 p = new Vector2(b.center.x - isl.Centre.x, b.center.z - isl.Centre.z);
            if (k > 0) p += new Vector2(Mathf.Cos(a) * b.extents.x, Mathf.Sin(a) * b.extents.z) * 0.6f;
            ground = Mathf.Min(ground, isl.Centre.y + isl.Height(p.x, p.y));
        }

        if (b.min.y > ground - 0.6f) go.transform.position += Vector3.down * (b.min.y - (ground - 0.6f));
        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic);
        return WorldBounds(go);
    }

    private static Bounds WorldBounds(GameObject go)
    {
        var rs = go.GetComponentsInChildren<Renderer>();
        Bounds b = rs[0].bounds;
        foreach (var r in rs) b.Encapsulate(r.bounds);
        return b;
    }

    private static void BuildLakeMountain(Island isl, Transform parent, float f)
    {
        var holder = new GameObject("Waterfall Mountain").transform;
        holder.SetParent(parent, false);
        Vector2 a = mtnAway, side = new Vector2(-a.y, a.x);
        float water = isl.Centre.y + isl.WaterY;
        // World position at height 0 (every caller adds an absolute world height).
        System.Func<Vector2, Vector3> W = p => new Vector3(isl.Centre.x + p.x, 0f, isl.Centre.z + p.y);
        // Unity yaw of the flow direction (toward the camera, into the lake).
        float flowYaw = Mathf.Atan2(-a.x, -a.y) * Mathf.Rad2Deg;
        // Offsets from the impact point, scaled with the mountain.
        System.Func<float, float, Vector2> M = (along, across) => mtnFall + a * (along * f) + side * (across * f);

        // The gorge: a tall boulder behind the fall (its front face just behind the impact) and
        // two lower ones flanking it, then small boulders at the lake's back corners.
        Bounds back = PlaceBoulder("Rocks/TSI_Rock_Large_01A", holder, W(M(5.6f, 0f)), water + 12.5f * f, flowYaw + 15f, 0.44f * f, isl);
        // Two more masses behind and to either side, so it reads as a small mountain, not one pillar.
        PlaceBoulder("Rocks/TSI_Rock_Large_02A", holder, W(M(7.8f, 3.4f)), water + 9.5f * f, flowYaw + 110f, 0.5f * f, isl);
        PlaceBoulder("Rocks/TSI_Rock_Large_01C", holder, W(M(7.6f, -4.0f)), water + 10.5f * f, flowYaw - 70f, 0.36f * f, isl);
        PlaceBoulder("Rocks/TSI_Rock_Large_02A", holder, W(M(2.8f, 5.8f)), water + 6.5f * f, flowYaw + 60f, 0.42f * f, isl);
        PlaceBoulder("Rocks/TSI_Rock_Large_03A", holder, W(M(2.4f, -6.0f)), water + 5.2f * f, flowYaw + 200f, 0.4f * f, isl);
        PlaceBoulder("Rocks/TSI_Rock_Large_05A", holder, W(M(0.4f, 3.6f)), water + 1.3f * f, flowYaw + 40f, 0.32f * f, isl);
        PlaceBoulder("Rocks/TSI_Rock_Large_05A", holder, W(M(0.2f, -3.9f)), water + 1.0f * f, flowYaw + 150f, 0.28f * f, isl);
        float lip = back.max.y - 2.2f * f; // the lip sits in the boulder's cleft, so only the falling sheet shows

        // The ridge: lower boulders stepping down round the back rim to either side, each
        // pulled in until its whole footprint is on the grass, with a few scree rocks in front.
        string[] ridgeRocks = { "Rocks/TSI_Rock_Large_02B", "Rocks/TSI_Rock_Large_03B", "Rocks/TSI_Rock_Large_04A", "Rocks/TSI_Rock_Large_03C" };
        float[] ridgeTops = { 8.5f, 7.5f, 5f, 4.5f };
        float[] ridgeScales = { 0.52f, 0.55f, 0.6f, 0.5f };
        var ridgeTopsXZ = new List<Vector2>();
        for (int i = 0; i < RidgeSlots.Length; i++)
        {
            Vector2 p = RidgePoint(isl, RidgeSlots[i]);
            GameObject probe = PlaceTS(ridgeRocks[i], holder, W(p), flowYaw + 37f * i, ridgeScales[i]);
            if (probe == null) continue;
            float reach = Mathf.Max(WorldBounds(probe).extents.x, WorldBounds(probe).extents.z) * 0.8f;
            Object.DestroyImmediate(probe);
            for (int k = 0; k < 20 && (p.magnitude + reach) / isl.Rim(Mathf.Atan2(p.y, p.x)) > 0.94f; k++) p *= 0.97f;
            float g = isl.Centre.y + isl.Surface(p.x, p.y);
            PlaceBoulder(ridgeRocks[i], holder, W(p), g + ridgeTops[i], flowYaw + 37f * i, ridgeScales[i], isl);
            ridgeTopsXZ.Add(p);
            Vector2 scree = p - p.normalized * (reach + 1.5f) + side * (i % 2 == 0 ? 2f : -2f);
            PlaceBoulder("Rocks/TSI_Rock_Medium_0" + (1 + i % 2) + "A", holder, W(scree),
                isl.Centre.y + isl.Surface(scree.x, scree.y) + 1.2f, flowYaw + 80f * i, 0.8f, isl);
        }

        // Plants: ivy down the rock beside the fall, a blossom tree on the summit, flowering
        // bushes at the mountain's foot.
        Physics.SyncTransforms();
        System.Func<Vector2, float> rockTop = p =>
        {
            Vector3 from = W(p) + Vector3.up * 60f;
            foreach (RaycastHit h in Physics.RaycastAll(from, Vector3.down, 120f))
            {
                if (h.collider.transform.IsChildOf(holder)) return h.point.y;
            }

            return back.max.y;
        };
        PlaceTS("Vegetation/Plants & Flowers/TSI_Ivy_04A", holder, W(M(2.6f, 2.6f)) + Vector3.up * (lip - 1.6f * f), flowYaw + 180f, 1.3f * f);
        PlaceTS("Vegetation/Plants & Flowers/TSI_Ivy_05A", holder, W(M(2.6f, -2.4f)) + Vector3.up * (lip - 2.4f * f), flowYaw + 160f, 1.3f * f);
        PlaceTS("Vegetation/Plants & Flowers/TSI_Ivy_03A", holder, W(M(2.3f, 3.4f)) + Vector3.up * (lip - 5f * f), flowYaw + 200f, 1.2f * f);
        PlaceTS("Vegetation/Plants & Flowers/TSI_Ivy_04A", holder, W(M(2.3f, -3.6f)) + Vector3.up * (lip - 5.5f * f), flowYaw + 150f, 1.2f * f);
        Vector2 summit = M(6.4f, 1.2f);
        PlaceTS("Vegetation/Trees/TSI_Blossom_Tree_03A", holder, W(summit) + Vector3.up * (rockTop(summit) - 0.4f), flowYaw + 30f, 0.62f * f);
        // Trees on the ridge tops and the second masses, so the mountain reads as a green hill.
        string[] ridgeTrees =
        {
            "Vegetation/Trees/TSI_Blossom_Tree_02A", "Vegetation/Trees/TSI_Springleaf_Tree_04A",
            "Vegetation/Trees/TSI_Springleaf_Tree_03A", "Vegetation/Trees/TSI_Blossom_Tree_03A",
        };
        for (int i = 0; i < ridgeTopsXZ.Count; i++)
        {
            Vector2 p = ridgeTopsXZ[i];
            PlaceTS(ridgeTrees[i % ridgeTrees.Length], holder, W(p) + Vector3.up * (rockTop(p) - 0.4f), flowYaw + 70f * i, 0.5f + 0.06f * i);
        }

        Vector2 secondTop = M(7.6f, -4.0f);
        PlaceTS("Vegetation/Trees/TSI_Springleaf_Tree_04A", holder, W(secondTop) + Vector3.up * (rockTop(secondTop) - 0.4f), flowYaw - 40f, 0.55f);
        foreach (var (rel, p, yaw) in new[]
        {
            ("Vegetation/Plants & Flowers/TSI_Flower_Bush_01A", M(1.2f, 6.6f), 40f),
            ("Vegetation/Plants & Flowers/TSI_Blossom_Bush_01A", M(1.0f, -6.9f), 120f),
            ("Vegetation/Plants & Flowers/TSI_Flower_Bush_01A", M(-0.6f, -5.4f), 220f),
            ("Vegetation/Plants & Flowers/TSI_Blossom_Bush_01A", M(-0.4f, 5.6f), 300f),
        })
        {
            PlaceTS(rel, holder, W(p) + Vector3.up * (isl.Centre.y + isl.Surface(p.x, p.y) - 0.1f), yaw, 1.0f * f);
        }

        // The water: the pack's falling sheet (local +X is the flow), ripples where it lands,
        // foam and mist - as the Jannah Garden jungle waterfall.
        Vector3 impact = W(mtnFall);
        GameObject fall = PlaceTS("Water/TSI_Waterfall_01A", holder, new Vector3(impact.x, water - 0.1f, impact.z), flowYaw - 90f, 1f);
        if (fall != null) fall.transform.localScale = new Vector3(0.85f * f, (lip - water) / 11f, 1.1f * f);

        Vector3 toCam3 = new Vector3(-a.x, 0f, -a.y);
        PlaceTS("Water/TSI_Water_Ripples_01A", holder, impact + toCam3 * 0.9f * f + Vector3.up * (water + 0.03f - impact.y), 0f, 0.28f * f);
        PlaceTS("Water/TSI_Water_Ripples_01A", holder, impact + toCam3 * 1.6f * f + Vector3.up * (water + 0.025f - impact.y), 70f, 0.5f * f);
        PlaceTS("Water/TSI_Water_Ripples_02A", holder, impact + toCam3 * 4.5f * f + Vector3.up * (water + 0.02f - impact.y), flowYaw, 0.38f * f);
        GameObject foam = CreateImpactFoam(holder, impact + toCam3 * 0.8f * f + Vector3.up * (water + 0.08f - impact.y), flowYaw);
        foam.transform.localScale = Vector3.one * f;
        var mistPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(TS + "Particles/TSI_Water_Particles_02A.prefab");
        if (mistPrefab != null)
        {
            var mist = (GameObject)PrefabUtility.InstantiatePrefab(mistPrefab, holder);
            mist.transform.position = impact + toCam3 * 0.6f * f + Vector3.up * (water + 0.2f - impact.y);
            mist.transform.localScale = Vector3.one * f;
        }

        foreach (Renderer r in holder.GetComponentsInChildren<Renderer>(true))
        {
            bool waterPart = r is ParticleSystemRenderer || (r.sharedMaterial != null &&
                (r.sharedMaterial.name.Contains("Waterfall") || r.sharedMaterial.name.Contains("Ripples") || r.sharedMaterial.name.Contains("Foam")));
            if (waterPart) r.shadowCastingMode = ShadowCastingMode.Off;
            r.lightProbeUsage = LightProbeUsage.Off;
            // The flat ripple rings must draw after the lake surface (LakeWater is queue 2990).
            if (r is MeshRenderer && r.sharedMaterial != null && r.sharedMaterial.name.Contains("Ripples"))
            {
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++) mats[i] = AboveLake(mats[i]);
                r.sharedMaterials = mats;
            }
        }

        foreach (ParticleSystem ps in holder.GetComponentsInChildren<ParticleSystem>(true))
        {
            var main = ps.main;
            main.cullingMode = ParticleSystemCullingMode.PauseAndCatchup;
        }

        Debug.Log(Log + "Waterfall mountain: lip " + (lip - water).ToString("F1") + " m above the lake");
    }

    /// <summary>
    /// Flat white foam spreading over the lake where the fall lands (the Jannah Garden build):
    /// horizontal billboards from a small ring, drifting outward, growing then shrinking away.
    /// </summary>
    private static GameObject CreateImpactFoam(Transform parent, Vector3 pos, float flowYaw)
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
        // Full alpha: the foam material is alpha-CLIPPED, so fading alpha would clip it all away.
        main.startColor = Color.white;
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
        shape.rotation = new Vector3(90f, 0f, 0f);
        shape.arc = 200f;

        var sol = ps.sizeOverLifetime;
        sol.enabled = true;
        sol.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
            new Keyframe(0f, 0.3f), new Keyframe(0.2f, 1.1f), new Keyframe(0.65f, 1.3f), new Keyframe(1f, 0f)));

        var rot = ps.rotationOverLifetime;
        rot.enabled = true;
        rot.z = new ParticleSystem.MinMaxCurve(-0.4f, 0.4f);

        var r = go.GetComponent<ParticleSystemRenderer>();
        r.renderMode = ParticleSystemRenderMode.HorizontalBillboard;
        r.sharedMaterial = SurfaceFoamMaterial();
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.sortingFudge = -10f;
        // The arc's open side faces the flow (toward the camera, across the lake).
        go.transform.rotation = Quaternion.Euler(0f, flowYaw - 10f, 0f);
        ps.Play();
        return go;
    }

    private static Material SurfaceFoamMaterial()
    {
        var src = AssetDatabase.LoadAssetAtPath<Material>(TS + "Models/Materials/TSI_Foam_1A.mat");
        EnsureFolder(Dir + "/Waterfall");
        string path = Dir + "/Waterfall/Waterfall Surface Foam.mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (!m) { m = new Material(src); AssetDatabase.CreateAsset(m, path); }
        else { m.CopyPropertiesFromMaterial(src); m.shader = src.shader; }
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", Color.white);
        if (m.HasProperty("_EmissionColor")) { m.SetColor("_EmissionColor", new Color(0.35f, 0.38f, 0.4f)); m.EnableKeyword("_EMISSION"); }
        if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", 0.55f);
        EditorUtility.SetDirty(m);
        return m;
    }

    /// <summary>A copy of a transparent material that draws after the lake surface (queue 2990).</summary>
    private static Material AboveLake(Material src)
    {
        if (!src) return src;
        EnsureFolder(Dir + "/Waterfall");
        string path = Dir + "/Waterfall/" + src.name + " (Above Lake).mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (!m) { m = new Material(src); AssetDatabase.CreateAsset(m, path); }
        else { m.CopyPropertiesFromMaterial(src); m.shader = src.shader; }
        if (m.HasProperty("_QueueControl")) m.SetFloat("_QueueControl", 1f);
        m.renderQueue = 3005;
        EditorUtility.SetDirty(m);
        return m;
    }

    private static Island BuildSideIsland(Transform islandsRoot, string name, Vector3 centre, float scale, float height,
                                          float yaw, int seed, Material grass, Material rock, out Transform holder,
                                          System.Action<Island> beforeTop = null)
    {
        holder = new GameObject(name).transform;
        holder.SetParent(islandsRoot, false);
        holder.position = centre;
        float[] rim = PlaceRock(holder, centre, yaw, scale, height, rock, true);
        var island = new Island(seed, rim) { Name = name, Centre = centre };
        island.BottomY = RockBottom(holder);
        // A lake and its stream must be carved before the grass top is built.
        beforeTop?.Invoke(island);
        bool lake = island.Pond;
        CreateTopObject(island, "JA1_" + name.Replace(' ', '_') + "_Top", holder, centre, grass,
            lake ? 48 : 32, true, lake ? Bins : 128);
        return island;
    }

    /// <summary>
    /// A wooden footbridge (the ToonScapes arched bridge, with its collider) over the centre
    /// island's river, where the walk between the West and East rope bridges crosses it, so the
    /// player can get from one half of the island to the other. Its ends and the approaches are
    /// kept clear of plants.
    /// </summary>
    private static void BuildRiverBridge(Island isl, Transform parent)
    {
        System.Func<Island, Vector2> landing = other =>
        {
            Vector2 d = new Vector2(other.Centre.x - isl.Centre.x, other.Centre.z - isl.Centre.z).normalized;
            return d * (isl.Rim(Mathf.Atan2(d.y, d.x)) * 0.8f);
        };
        Vector2 w = landing(westIsland), e = landing(eastIsland);

        float bestS = -1f, best = float.MaxValue;
        for (float s = 0f; s < isl.StreamLength; s += 0.5f)
        {
            Vector2 p = isl.StreamPoint(s, out _);
            if (isl.PondP(p.x, p.y) > -0.85f || isl.RimFraction(p.x, p.y) > 0.7f) continue;
            Vector2 we = e - w;
            float t = Mathf.Clamp01(Vector2.Dot(p - w, we) / we.sqrMagnitude);
            float d = (w + we * t - p).magnitude;
            if (d < best) { best = d; bestS = s; }
        }

        if (bestS < 0f)
        {
            Debug.LogWarning(Log + "No place found for the river footbridge");
            return;
        }

        Vector2 c = isl.StreamPoint(bestS, out Vector2 dir);
        Vector2 across = new Vector2(-dir.y, dir.x);
        const float Scale = 1.35f;
        float half = 6.38f * Scale * 0.5f;
        Vector2 e0 = c + across * half, e1 = c - across * half;
        float y = Mathf.Min(isl.Surface(e0.x, e0.y), isl.Surface(e1.x, e1.y)) - 0.12f;
        float yaw = Mathf.Atan2(-across.y, across.x) * Mathf.Rad2Deg;
        GameObject go = PlaceTS("Props/Wood Props/TSI_Wood_Bridge_01A", parent, isl.Centre + new Vector3(c.x, y, c.y), yaw, Scale);
        if (go == null) return;
        go.name = "River Footbridge";
        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic);

        // The prefab's deck ends stand on legs ~1.2 m up; sink it until the lower-lying end of
        // the deck meets its bank, so it can be walked onto (the legs disappear into the ground).
        Physics.SyncTransforms();
        float rise = float.MaxValue;
        foreach (float sg in new[] { -1f, 1f })
        {
            Vector2 q = c + across * sg * (half - 0.45f);
            var ray = new Ray(isl.Centre + new Vector3(q.x, 30f, q.y), Vector3.down);
            float deckY = float.MinValue;
            foreach (Collider col in go.GetComponentsInChildren<Collider>())
            {
                if (col.Raycast(ray, out RaycastHit hit, 60f)) deckY = Mathf.Max(deckY, hit.point.y);
            }

            if (deckY > float.MinValue) rise = Mathf.Min(rise, deckY - (isl.Centre.y + isl.Surface(q.x, q.y)));
        }

        if (rise < float.MaxValue && rise > 0.08f) go.transform.position += Vector3.down * (rise - 0.08f);

        foreach (float sg in new[] { -1f, 1f })
        {
            for (float k = 0.8f; k <= 4.6f; k += 1.9f)
            {
                Vector2 p = c + across * sg * (half + k);
                ClearZones.Add(new Vector3(isl.Centre.x + p.x, isl.Centre.z + p.y, 2.2f));
            }
        }

        Debug.Log(Log + "River footbridge at s = " + bestS.ToString("F1") + " of " + isl.StreamLength.ToString("F1") + " m");
    }

    private static float RockBottom(Transform holder)
    {
        float min = float.MaxValue;
        foreach (var r in holder.GetComponentsInChildren<MeshRenderer>()) min = Mathf.Min(min, r.bounds.min.y);
        return min;
    }

    /// <summary>Trees first (so the meadow keeps clear of their roots), then the meadow dressing.</summary>
    private static void DressAll()
    {
        // The hero tree, left of the river as seen from the camera (the back is the waterfall
        // mountain now): the twisted tree from the Jannah Garden jungle (6m as modelled, pivot
        // at the root flare).
        Vector2 mainSide = new Vector2(-mtnAway.y, mtnAway.x); // camera-left
        heroTreeXZ = mainSide * (mainIsland.R * 0.4f) - mtnAway * (mainIsland.R * 0.06f);
        GameObject tree = Place(TwistedTreePath, mainRoot,
            new Vector3(heroTreeXZ.x, mainIsland.Height(heroTreeXZ.x, heroTreeXZ.y) - 0.15f, heroTreeXZ.y), 200f, 2.7f);
        if (tree != null)
        {
            tree.name = "The Tree";
            HoldLod(tree);
        }

        var mainTrees = new List<Vector2> { heroTreeXZ };
        // A grove around the hero tree and along the back and sides of the centre island; the
        // camera-facing third stays open so the pond and the hero tree read from the hero view.
        PlantTrees(mainIsland, mainRoot, new System.Random(501), mainTrees, new[]
        {
            new TreeSpec(SNBTrees + "Tree_01_a_LOD.prefab", 1.25f, 1.5f),
            new TreeSpec(IFN + "Prefabs/BroadleafTree_02_Blue.prefab", 1.35f, 1.6f),
            new TreeSpec(SNBTrees + "Tree_04_c_LOD.prefab", 1.8f, 2.2f),
            new TreeSpec(SNBTrees + "Tree_01_c_LOD.prefab", 1.2f, 1.45f),
            new TreeSpec(IFN + "Prefabs/BroadleafTree_04_Blue.prefab", 1.3f, 1.55f),
            new TreeSpec(SNBTrees + "Tree_02_b_LOD.prefab", 1.7f, 2.1f),
            new TreeSpec(IFN + "Prefabs/BroadleafTree_03_Green.prefab", 1.3f, 1.5f),
            new TreeSpec(SNBTrees + "Tree_04_b_LOD.prefab", 1.7f, 2.0f),
            new TreeSpec(SNBTrees + "Tree_02_d_LOD.prefab", 1.6f, 2.0f),
            new TreeSpec(SNBTrees + "Tree_03_b_LOD.prefab", 1.8f, 2.2f),
            new TreeSpec(SNBTrees + "Tree_01_b_LOD.prefab", 1.2f, 1.45f),
            new TreeSpec(IFN + "Prefabs/BroadleafTree_05_Blue.prefab", 1.25f, 1.5f),
            new TreeSpec(SNBTrees + "Tree_04_d_LOD.prefab", 1.7f, 2.1f),
            new TreeSpec(SNBTrees + "Tree_02_e_LOD.prefab", 1.6f, 1.9f),
            new TreeSpec(IFN + "Prefabs/BroadleafTree_03_Green.prefab", 1.2f, 1.4f),
            new TreeSpec(SNBTrees + "Tree_03_d_LOD.prefab", 1.7f, 2.1f),
            new TreeSpec(SNBTrees + "Tree_01_d_LOD.prefab", 1.15f, 1.4f),
            new TreeSpec(IFN + "Prefabs/BroadleafTree_02_Blue.prefab", 1.2f, 1.4f),
            new TreeSpec(SNBTrees + "Tree_03_a_LOD.prefab", 1.7f, 2.0f),
            new TreeSpec(IFN + "Prefabs/BroadleafTree_04_Blue.prefab", 1.2f, 1.45f),
            new TreeSpec(SNBTrees + "Tree_02_a_LOD.prefab", 1.6f, 1.9f),
            new TreeSpec(SNBTrees + "Tree_01_e_LOD.prefab", 1.2f, 1.4f),
        }, 0.3f, 0.86f, 7f, true);
        // A willow leaning over the lake's right-hand shore (camera view).
        PlantNear(mainIsland, mainRoot, IFN + "Prefabs/WillowTree_01_Green.prefab", mainTrees,
            mainIsland.PondCentre - mainSide * (mainIsland.PondRadius + 3.4f) - mtnAway * 1.5f, 1.5f, 120f);
        // The bigger island's camera-facing half: a looser scatter of smaller trees either side
        // of the river (the stream's clear zones keep them off its banks), so the front isn't
        // bare lawn but the river, the lake and the mountain still read over them.
        PlantTrees(mainIsland, mainRoot, new System.Random(511), mainTrees, new[]
        {
            new TreeSpec(SNBTrees + "Tree_01_a_LOD.prefab", 1.0f, 1.2f),
            new TreeSpec(IFN + "Prefabs/BroadleafTree_05_Blue.prefab", 1.05f, 1.2f),
            new TreeSpec(SNBTrees + "Tree_03_c_LOD.prefab", 1.3f, 1.5f),
            new TreeSpec(IFN + "Prefabs/BroadleafTree_03_Green.prefab", 1.0f, 1.15f),
            new TreeSpec(SNBTrees + "Tree_02_c_LOD.prefab", 1.3f, 1.5f),
            new TreeSpec(SNBTrees + "Tree_01_b_LOD.prefab", 1.0f, 1.2f),
        }, 0.45f, 0.84f, 9f, false);

        var westTrees = new List<Vector2>();
        PlantTrees(westIsland, westRoot, new System.Random(502), westTrees, new[]
        {
            new TreeSpec(IFN + "Prefabs/WillowTree_01_Green.prefab", 1.3f, 1.45f),
            new TreeSpec(SNBTrees + "Tree_04_d_LOD.prefab", 1.9f, 2.2f),
            new TreeSpec(IFN + "Prefabs/BroadleafTree_05_Blue.prefab", 1.2f, 1.4f),
            new TreeSpec(SNBTrees + "Tree_02_a_LOD.prefab", 1.6f, 1.9f),
            new TreeSpec(SNBTrees + "Tree_03_c_LOD.prefab", 1.7f, 2.0f),
            new TreeSpec(SNBTrees + "Tree_01_a_LOD.prefab", 1.1f, 1.3f),
            new TreeSpec(IFN + "Prefabs/BroadleafTree_03_Green.prefab", 1.15f, 1.35f),
            new TreeSpec(SNBTrees + "Tree_02_c_LOD.prefab", 1.5f, 1.8f),
            new TreeSpec(SNBTrees + "Tree_03_e_LOD.prefab", 1.6f, 1.9f),
        }, 0.15f, 0.82f, 6.5f, false);

        var eastTrees = new List<Vector2>();
        PlantTrees(eastIsland, eastRoot, new System.Random(503), eastTrees, new[]
        {
            new TreeSpec(SNBTrees + "Tree_01_e_LOD.prefab", 1.15f, 1.35f),
            new TreeSpec(IFN + "Prefabs/BroadleafTree_02_Blue.prefab", 1.25f, 1.45f),
            new TreeSpec(SNBTrees + "Tree_04_e_LOD.prefab", 1.8f, 2.1f),
            new TreeSpec(SNBTrees + "Tree_02_c_LOD.prefab", 1.6f, 1.9f),
            new TreeSpec(IFN + "Prefabs/WillowTree_01_Green.prefab", 1.2f, 1.35f),
            new TreeSpec(SNBTrees + "Tree_03_a_LOD.prefab", 1.6f, 1.9f),
            new TreeSpec(IFN + "Prefabs/BroadleafTree_04_Blue.prefab", 1.1f, 1.3f),
            new TreeSpec(SNBTrees + "Tree_02_e_LOD.prefab", 1.5f, 1.8f),
        }, 0.15f, 0.82f, 6.5f, false);

        // The waterfall island: a ring of trees round the back and sides of the lake, leaving
        // the lake, the stream and the fall open to the hero camera; a willow over the water.
        var lakeTrees = new List<Vector2>();
        Vector2 lakeAway = lakeIsland.PondCentre.normalized;
        PlantNear(lakeIsland, lakeRoot, IFN + "Prefabs/WillowTree_01_Green.prefab", lakeTrees,
            lakeIsland.PondCentre + (new Vector2(-lakeAway.y, lakeAway.x) * 0.5f + lakeAway).normalized * (lakeIsland.PondRadius + 2.4f), 1.35f, 40f);
        PlantTrees(lakeIsland, lakeRoot, new System.Random(504), lakeTrees, new[]
        {
            new TreeSpec(SNBTrees + "Tree_04_a_LOD.prefab", 1.9f, 2.2f),
            new TreeSpec(IFN + "Prefabs/BroadleafTree_02_Blue.prefab", 1.25f, 1.45f),
            new TreeSpec(SNBTrees + "Tree_01_c_LOD.prefab", 1.1f, 1.3f),
            new TreeSpec(IFN + "Prefabs/BroadleafTree_05_Blue.prefab", 1.15f, 1.35f),
            new TreeSpec(SNBTrees + "Tree_02_b_LOD.prefab", 1.5f, 1.8f),
            new TreeSpec(SNBTrees + "Tree_04_c_LOD.prefab", 1.6f, 1.9f),
            new TreeSpec(IFN + "Prefabs/BroadleafTree_03_Green.prefab", 1.1f, 1.3f),
            new TreeSpec(SNBTrees + "Tree_03_b_LOD.prefab", 1.6f, 1.9f),
        }, 0.3f, 0.84f, 6.5f, true);

        DressIsland(mainIsland, mainRoot, mainTrees, 2.3f, 99);
        DressIsland(westIsland, westRoot, westTrees, 0.85f, 98);
        DressIsland(eastIsland, eastRoot, eastTrees, 0.75f, 97);
        DressIsland(lakeIsland, lakeRoot, lakeTrees, 1.0f, 96);

        int under = Undergrowth(mainIsland, mainRoot, mainTrees, 601)
                  + Undergrowth(westIsland, westRoot, westTrees, 602)
                  + Undergrowth(eastIsland, eastRoot, eastTrees, 603)
                  + Undergrowth(lakeIsland, lakeRoot, lakeTrees, 604);
        Debug.Log(Log + "Undergrowth round the trees: " + under + " plants");
        Debug.Log(Log + "Trees: centre " + mainTrees.Count + ", west " + westTrees.Count + ", east " + eastTrees.Count +
                  ", waterfall island " + lakeTrees.Count);
    }

    // Green variants only: the other SNB bush variants are autumn orange/red and jump out of the
    // spring palette.
    private static readonly string[] UnderBushes = { "Bush_01_a", "Bush_01_c", "Bush_02_a", "Bush_02_c" };
    private static readonly string[] UnderFerns = { "Plant_01", "Plant_02_a", "Plant_02_b", "Plant_04_a", "Plant_04_c", "Plant_04_d" };
    private static readonly string[] UnderBlooms = { "Flower_11_LOD", "Flower_13_LOD", "Flower_15_LOD", "Flower_16_LOD" };

    /// <summary>
    /// A bed of undergrowth round each tree's foot, so the trees stand in a planted garden
    /// rather than on bare lawn: two or three leafy bushes just outside the canopy line, fern
    /// clumps and tall grass between them and the trunk, and now and then a pair of flowering
    /// plants. All of it joins the GPU-instanced meadow dressing. Returns the number placed.
    /// </summary>
    private static int Undergrowth(Island isl, Transform parent, List<Vector2> trees, int seed)
    {
        var rng = new System.Random(seed);
        System.Func<float> rand = () => (float)rng.NextDouble();
        Transform group = new GameObject("Dressing (instanced)").transform;
        group.SetParent(parent, false);
        int placed = 0;

        System.Func<Vector2, Vector2, bool> ok = (p, trunk) =>
        {
            if (isl.Pond && isl.PondP(p.x, p.y) > -0.35f) return false;
            if (isl.RimFraction(p.x, p.y) > 0.92f) return false;
            if (InClearZone(isl.Centre.x + p.x, isl.Centre.z + p.y, 0.3f)) return false;
            foreach (Vector2 t in trees) if ((p - t).magnitude < 1.1f) return false;
            return true;
        };
        System.Action<string, Vector2, float, float> put = (path, p, sink, scale) =>
        {
            Place(path, group, isl.Centre + new Vector3(p.x, isl.Surface(p.x, p.y) - sink, p.y), rand() * 360f, scale);
            placed++;
        };

        foreach (Vector2 trunk in trees)
        {
            float phase = rand() * Mathf.PI * 2f;

            int bushes = 3 + rng.Next(2);
            for (int i = 0; i < bushes; i++)
            {
                float a = phase + (i + rand() * 0.5f) / bushes * Mathf.PI * 2f;
                Vector2 p = trunk + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (2.0f + rand() * 2.0f);
                if (ok(p, trunk)) put(SNBVeg + UnderBushes[rng.Next(UnderBushes.Length)] + ".prefab", p, 0.15f, 1.1f + rand() * 0.7f);
            }

            for (int i = 0; i < 5; i++)
            {
                float a = rand() * Mathf.PI * 2f;
                Vector2 p = trunk + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (1.3f + rand() * 1.4f);
                if (!ok(p, trunk)) continue;
                if (rand() < 0.6f) put(SNBVeg + UnderFerns[rng.Next(UnderFerns.Length)] + ".prefab", p, 0.05f, 1.0f + rand() * 0.6f);
                else put("Plant_0" + (1 + rng.Next(8)), p, 0.03f, 1.4f + rand() * 0.6f);
            }

            for (int i = 0; i < 7; i++)
            {
                float a = rand() * Mathf.PI * 2f;
                Vector2 p = trunk + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (1.1f + rand() * 3.0f);
                if (ok(p, trunk)) put("Grass_0" + (1 + rng.Next(3)), p, 0.05f, 1.3f + rand() * 0.6f);
            }

            if (rand() < 0.55f)
            {
                float a = rand() * Mathf.PI * 2f;
                Vector2 c = trunk + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (2.6f + rand() * 1.4f);
                string kind = UnderBlooms[rng.Next(UnderBlooms.Length)];
                for (int k = 0; k < 2; k++)
                {
                    Vector2 p = c + new Vector2(rand() - 0.5f, rand() - 0.5f) * 1.4f;
                    if (ok(p, trunk)) put(SNBVeg + kind + ".prefab", p, 0.05f, 0.9f + rand() * 0.4f);
                }
            }
        }

        foreach (Renderer r in group.GetComponentsInChildren<Renderer>(true))
        {
            r.shadowCastingMode = ShadowCastingMode.Off;
        }

        return placed;
    }

    private struct TreeSpec
    {
        public string Path;
        public float MinScale, MaxScale;
        public TreeSpec(string path, float min, float max) { Path = path; MinScale = min; MaxScale = max; }
    }

    /// <summary>
    /// Places each spec once, on the island top between rim fractions minE and maxE, at least
    /// <paramref name="spacing"/> from every other tree, out of the pond, the bridge landings and
    /// (with keepFrontOpen) the camera-facing third of the island.
    /// </summary>
    private static void PlantTrees(Island isl, Transform parent, System.Random rng, List<Vector2> trees, TreeSpec[] specs,
                                   float minE, float maxE, float spacing, bool keepFrontOpen)
    {
        Vector2 toCam = new Vector2(HeroCameraPosition.x - isl.Centre.x, HeroCameraPosition.z - isl.Centre.z).normalized;
        foreach (TreeSpec spec in specs)
        {
            for (int tries = 0; tries < 400; tries++)
            {
                Vector2 p = isl.RandomTopPoint(rng, minE, maxE);
                if (isl.Pond && isl.PondP(p.x, p.y) > -0.7f) continue;
                if (keepFrontOpen && p.magnitude > 4f && Vector2.Dot(p.normalized, toCam) > 0.35f) continue;
                if (InClearZone(isl.Centre.x + p.x, isl.Centre.z + p.y, 3f)) continue;
                bool crowded = false;
                foreach (Vector2 t in trees) if ((t - p).magnitude < spacing) { crowded = true; break; }
                if (crowded) continue;

                float scale = Mathf.Lerp(spec.MinScale, spec.MaxScale, (float)rng.NextDouble());
                GameObject go = Place(spec.Path, parent,
                    new Vector3(isl.Centre.x + p.x, isl.Centre.y + isl.Surface(p.x, p.y) - 0.15f, isl.Centre.z + p.y),
                    (float)rng.NextDouble() * 360f, scale);
                if (go != null) HoldLod(go);
                trees.Add(p);
                break;
            }
        }
    }

    private static void PlantNear(Island isl, Transform parent, string path, List<Vector2> trees, Vector2 p, float scale, float yaw)
    {
        GameObject go = Place(path, parent,
            new Vector3(isl.Centre.x + p.x, isl.Centre.y + isl.Surface(p.x, p.y) - 0.15f, isl.Centre.z + p.y), yaw, scale);
        if (go != null) HoldLod(go);
        trees.Add(p);
    }

    /// <summary>
    /// The island trees are the focal points and 1-3.5k triangles at LOD0, but the prefabs'
    /// transitions plus the Mobile tier's 0.6 LOD bias drop them to the blocky LOD1 canopy from
    /// the hero camera. Hold full detail until they are genuinely small on screen.
    /// </summary>
    private static void HoldLod(GameObject tree)
    {
        var lodGroup = tree.GetComponent<LODGroup>();
        if (lodGroup == null) return;
        LOD[] lods = lodGroup.GetLODs();
        float[] heights = { 0.05f, 0.015f, 0.002f };
        for (int i = 0; i < lods.Length && i < heights.Length; i++)
        {
            lods[i].screenRelativeTransitionHeight = heights[i];
        }

        lodGroup.SetLODs(lods);
    }

    /// <summary>
    /// The grass and flower dressing (hundreds of tiny renderers) is baked into one GPU-instanced
    /// InstancedSceneryRenderer; the source GameObjects are removed. Bushes and the merged stones
    /// stay as ordinary renderers so the bushes keep their shadows.
    /// </summary>
    private static void InstanceDressing(Transform islandsRoot)
    {
        var sources = new List<Transform>();
        foreach (Transform t in islandsRoot.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == "Dressing (instanced)") sources.Add(t);
        }

        var collector = new InstancedSceneryBaker.Collector();
        foreach (Transform s in sources) collector.AddHierarchy(s, null, r => false);
        InstancedSceneryData data = collector.BuildData(Dir + "/JA1_Dressing_Instanced.asset");

        var holder = new GameObject("Meadow Dressing (GPU Instanced)");
        holder.transform.SetParent(islandsRoot, false);
        foreach (Transform s in sources)
        {
            InstancedSceneryBaker.CopyColliders(s, holder.transform);
            Object.DestroyImmediate(s.gameObject);
        }

        var renderer = holder.AddComponent<InstancedSceneryRenderer>();
        renderer.data = data;
        // The hero view looks at the islands from 60-130 m: keep the meadow drawn that far.
        renderer.minCullDistance = 180f;
        renderer.cullPerMetre = 60f;
        renderer.minShadowCasterSize = 1000f;
        // OnEnable ran when the component was added, before it had data.
        renderer.Load();
        Debug.Log(Log + "Dressing instanced: " + collector.SourceRenderers + " renderers -> " + data.batches.Length + " batches");
    }

    /// <param name="tag">Suffix for the generated depth map and material ("" for the centre pond).</param>
    private static void BuildPond(Island island, Transform parent, string tag = "")
    {
        // Bake the pond's depth into a texture laid over its footprint, exactly as the Jannah
        // Garden lake does, so the shader's shallow/deep bands, caustics and shore foam all work.
        // minX/minZ are island-local; the shader's rect is in world space (offset by Centre).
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
                // Only the pond itself: the stream channel leaving it has its own water, and the
                // pond quad's square edge would otherwise cut straight across the channel.
                d *= Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.42f, -0.12f, island.PondP(wx, wz)));
                byte b = (byte)(d * 255f);
                px[y * N + x] = new Color32(b, b, b, 255);
            }
        }

        tex.SetPixels32(px);
        tex.Apply();
        string depthPath = Dir + "/Textures/JA1_PondDepth" + tag + ".png";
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
        var pond = new Material(lake) { name = "JA1_PondWater" + tag };
        pond.SetTexture("_DepthMap", AssetDatabase.LoadAssetAtPath<Texture2D>(depthPath));
        pond.SetVector("_DepthRect", new Vector4(island.Centre.x + minX, island.Centre.z + minZ, 1f / size, 1f / size));
        pond.SetFloat("_DepthMax", depthMax);
        // A pond is far shallower than the lake, so pull the colour bands up to match.
        pond.SetFloat("_MidDepth", 0.45f);
        pond.SetFloat("_DeepDepth", 1.2f);
        pond.SetFloat("_CausticMaxDepth", 1.4f);
        pond.SetColor("_DeepColor", new Color(0.10f, 0.42f, 0.82f, 0.82f));
        pond.SetColor("_MidColor", new Color(0.18f, 0.70f, 0.88f, 0.45f));
        pond = SaveAsset(pond, Dir + "/Materials/JA1_PondWater" + tag + ".mat");

        var water = GameObject.CreatePrimitive(PrimitiveType.Plane);
        water.name = tag == "" ? "Pond Water" : "Lake Water";
        Object.DestroyImmediate(water.GetComponent<Collider>());
        water.transform.SetParent(parent, false);
        water.transform.position = island.Centre + new Vector3(island.PondCentre.x, island.WaterY, island.PondCentre.y);
        water.transform.localScale = new Vector3(size / 10f, 1f, size / 10f);
        var renderer = water.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = pond;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
    }

    /// <summary>
    /// Meadow dressing for one island. Coordinates are island-local (relative to its Centre).
    /// <paramref name="density"/> scales every count (1 = the original centre island).
    /// </summary>
    private static void DressIsland(Island island, Transform parent, List<Vector2> trees, float density, int seed)
    {
        var rng = new System.Random(seed);
        Transform dress = new GameObject("Dressing (instanced)").transform;
        dress.SetParent(parent, false);
        Transform bushes = new GameObject("Bushes").transform;
        bushes.SetParent(parent, false);
        Vector2 treeXZ = trees.Count > 0 ? trees[0] : new Vector2(1e5f, 1e5f);
        System.Func<int, int> N = n => Mathf.Max(1, Mathf.RoundToInt(n * density));

        // Tree roots flare ~2.5m at the scales they are placed at; bridge landings stay clear.
        System.Func<Vector2, bool> clear = p =>
        {
            if (island.Pond && island.PondP(p.x, p.y) >= -0.45f) return false;
            foreach (Vector2 t in trees) if ((p - t).magnitude < 4.5f) return false;
            return !InClearZone(island.Centre.x + p.x, island.Centre.z + p.y, 0.4f);
        };
        System.Func<Vector2, float, Vector3> at = (p, sink) =>
            island.Centre + new Vector3(p.x, island.Surface(p.x, p.y) - sink, p.y);
        System.Func<float> rand = () => (float)rng.NextDouble();

        // Pale flat stones near the rim. Each Stones_* prefab is a cluster of several stones
        // spread ~1.5m around its pivot, and at 2-3.5x scale the outer ones used to hang past the
        // rim in mid-air. So every stone is checked on its own: dropped if its footprint reaches
        // the rim, otherwise seated on the ground under it. Then they are merged into one mesh
        // per material (see CombineByMaterial): ~65 tiny draw calls otherwise.
        Transform stones = new GameObject("Stones (merging)").transform;
        stones.SetParent(parent, false);
        string[] slabs = { "Stones_01", "Stones_02" };
        for (int i = 0, placed = 0; i < 400 && placed < N(14); i++)
        {
            Vector2 p = island.RandomTopPoint(rng, 0.72f, 0.9f);
            if (!clear(p)) continue;
            GameObject cluster = Place(slabs[rng.Next(slabs.Length)], stones, at(p, 0.04f), rand() * 360f, 2.2f + rand() * 1.4f);
            if (cluster != null) SeatStones(island, cluster, clear);
            placed++;
        }

        CombineByMaterial(stones, parent, "JA1_Stones_" + island.Name.Replace(' ', '_'));

        // Grass: a general scatter, then a denser band along the rim so the edge reads lush
        // rather than as a bare cut-off line.
        string[] grassTufts = { "Grass_01", "Grass_02", "Grass_03" };
        for (int i = 0, placed = 0; i < 3000 && placed < N(120); i++)
        {
            Vector2 p = island.RandomTopPoint(rng, 0f, 0.9f);
            if (island.Pond && island.PondP(p.x, p.y) > -0.25f) continue;
            if (InClearZone(island.Centre.x + p.x, island.Centre.z + p.y)) continue;
            Place(grassTufts[rng.Next(grassTufts.Length)], dress, at(p, 0.05f), rand() * 360f, 0.9f + rand() * 0.7f);
            placed++;
        }

        for (int i = 0, placed = 0; i < 3000 && placed < N(40); i++)
        {
            Vector2 p = island.RandomTopPoint(rng, 0.88f, 0.95f);
            if (!clear(p)) continue;
            Place(grassTufts[rng.Next(grassTufts.Length)], dress, at(p, 0.06f), rand() * 360f, 1.1f + rand() * 0.6f);
            placed++;
        }

        // Small leafy plants between the tufts.
        for (int i = 0, placed = 0; i < 3000 && placed < N(34); i++)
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
        for (int i = 0, patches = 0; i < 1000 && patches < N(18); i++)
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

        // A ring of white and pink flowers around the first (hero) tree, just outside its root flare.
        string[] halo = { "FlowerMeadow_White", "FlowerMeadow_White", "Flower_White", "FlowerMeadow_Pink" };
        for (int k = 0; k < 14 && trees.Count > 0; k++)
        {
            float a = (k + rand() * 0.6f) / 14f * Mathf.PI * 2f;
            Vector2 p = treeXZ + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (3.4f + rand() * 1.0f);
            if ((island.Pond && island.PondP(p.x, p.y) > -0.45f) || island.RimFraction(p.x, p.y) > 0.94f) continue;
            if (InClearZone(island.Centre.x + p.x, island.Centre.z + p.y)) continue;
            Place(halo[rng.Next(halo.Length)], dress, at(p, 0.03f), rand() * 360f, 1.3f + rand() * 0.5f);
        }

        for (int i = 0, placed = 0; i < 400 && placed < N(9); i++)
        {
            Vector2 p = island.RandomTopPoint(rng, 0.7f, 0.9f);
            if (!clear(p)) continue;
            Place(GreenBushes[rng.Next(GreenBushes.Length)], bushes, at(p, 0.1f), rand() * 360f, 0.8f + rand() * 0.5f);
            placed++;
        }

        // Reeds just outside the waterline.
        string[] reeds = { "Reeds_01", "Reeds_02", "Cattail_01", "Cattail_02", "Reeds_03" };
        for (int i = 0, placed = 0; island.Pond && i < 3000 && placed < 12; i++)
        {
            float a = rand() * Mathf.PI * 2f;
            float d = island.PondRadius * (0.9f + rand() * 0.6f);
            Vector2 p = island.PondCentre + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * d;
            float pp = island.PondP(p.x, p.y);
            if (pp > -0.02f || pp < -0.22f) continue;
            Place(reeds[rng.Next(reeds.Length)], dress, at(p, 0.1f), rand() * 360f, 0.7f + rand() * 0.3f);
            placed++;
        }

        // Reeds, ferns and flowers along the stream banks.
        if (island.Stream != null)
        {
            string[] bank = { "Reeds_01", "Reeds_02", "Plant_03", "Plant_05", "FlowerMeadow_White", "Flower_Blue_01", "Reeds_03", "FlowerMeadow_Blue" };
            for (float s = 3f; s < island.StreamLength - 2f; s += 1.1f + rand() * 1.2f)
            {
                Vector2 c = island.StreamPoint(s, out Vector2 dir);
                if (island.PondP(c.x, c.y) > -0.3f) continue;
                float sideSign = rng.Next(2) == 0 ? -1f : 1f;
                Vector2 p = c + new Vector2(-dir.y, dir.x) * sideSign * island.StreamHalfWidth * (1.75f + rand() * 0.5f);
                if (island.RimFraction(p.x, p.y) > 0.93f) continue;
                string pick = bank[rng.Next(bank.Length)];
                float sc = pick.StartsWith("Reeds") ? 0.65f + rand() * 0.3f : pick.StartsWith("Plant") ? 1.2f + rand() * 0.5f : 1.5f + rand() * 0.5f;
                Place(pick, dress, at(p, 0.06f), rand() * 360f, sc);
            }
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

            var c = new Vector2(b.center.x - island.Centre.x, b.center.z - island.Centre.z);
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

            stone.transform.position += Vector3.up * (island.Centre.y + ground - b.min.y - b.size.y * 0.3f);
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
            DistantKeepOut.Add(new Vector3(positions[s].x, positions[s].z, island.R + 6f));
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

            // The small islets get a couple of trees too, so the distance reads as more garden.
            if (s < 4)
            {
                string[] small = { SNBTrees + "Tree_02_a_LOD.prefab", SNBTrees + "Tree_03_c_LOD.prefab", SNBTrees + "Tree_04_b_LOD.prefab" };
                for (int i = 0; i < 2; i++)
                {
                    Vector2 p = island.RandomTopPoint(rng, 0.05f, 0.5f);
                    Place(small[rng.Next(small.Length)], holder,
                        positions[s] + new Vector3(p.x, island.Height(p.x, p.y) - 0.1f, p.y),
                        (float)rng.NextDouble() * 360f, scales[s] * 1.1f);
                }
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
        nearCloudMat = nearMat;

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
                name = "Cloud Sea", placement = CloudBank.Placement.Disc, radius = 700f, innerRadius = 95f, discCount = 320,
                followTerrain = false, baseHeight = -64f, topHeight = -50f, minWidth = 70f, maxWidth = 130f, heightRatio = 0.5f,
                // Slightly cooler than the island's own clouds - a sea lying in shade far below -
                // so the bright near clouds stand out against it.
                opacity = 1f, innerDensity = 1f, tint = new Color(0.85f, 0.9f, 0.97f), tintVariation = 0.08f, opacityVariation = 0.15f,
            },
            // A thick pillow right under the rock: the island rests on it.
            new CloudBank.Layer
            {
                name = "Island Bed", placement = CloudBank.Placement.Disc, radius = 80f, innerRadius = 0f, discCount = 34,
                followTerrain = false, baseHeight = -54f, topHeight = -44f, minWidth = 44f, maxWidth = 62f, heightRatio = 0.5f,
                opacity = 1f, innerDensity = 1f, tint = Color.white, tintVariation = 0.06f, opacityVariation = 0.1f,
            },
            // The "floating in the clouds" layers: billows hugging the rock, sized from its
            // measured profile (radius ~24m down to y = -18, then tapering to ~6m at -28). Seen
            // from the hero camera the camera-side puffs pass in front of the lower cliff, which
            // is what sinks the island into the cloud rather than hanging it above a floor.
            // Collar: thick, around the tapering underside.
            new CloudBank.Layer
            {
                name = "Island Collar", placement = CloudBank.Placement.Ring, radius = 43f * GrowXZ, radiusJitter = 5f,
                baseHeight = -31f * GrowY, topHeight = -23f * GrowY, rows = 2, minWidth = 19f * GrowXZ, maxWidth = 28f * GrowXZ, heightRatio = 0.5f,
                angularSpacing = 0.75f, opacity = 1f, innerDensity = 0.8f, tint = Color.white,
                tintVariation = 0.05f, opacityVariation = 0.2f, material = nearMat,
            },
            // Skirt: around the straight cliff above it, just clear of the face (inner card edge
            // >= 24m). From the hero camera its near side veils the lower half of the cliff - the
            // white-on-blue overlap is what reads as "in" the clouds, since everywhere else these
            // puffs sit against the equally white sea. Its top stays well under the grass edge.
            new CloudBank.Layer
            {
                name = "Island Skirt", placement = CloudBank.Placement.Ring, radius = 47f * GrowXZ, radiusJitter = 2.5f,
                baseHeight = -19.5f * GrowY, topHeight = -11.5f * GrowY, rows = 2, minWidth = 19f * GrowXZ, maxWidth = 28f * GrowXZ, heightRatio = 0.62f,
                angularSpacing = 0.8f, opacity = 0.9f, innerDensity = 0.8f, tint = Color.white,
                tintVariation = 0.05f, opacityVariation = 0.3f, material = nearMat,
            },
            // Thin wisps drifting past at and just below the grass, a bit further out.
            new CloudBank.Layer
            {
                name = "Island Wisps", placement = CloudBank.Placement.Disc, radius = 200f, innerRadius = 110f, discCount = 40,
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
                name = "Drifting Puffs", placement = CloudBank.Placement.Disc, radius = 280f, innerRadius = 125f, discCount = 40,
                followTerrain = false, baseHeight = -35f, topHeight = 25f, minWidth = 30f, maxWidth = 60f, heightRatio = 0.6f,
                opacity = 0.9f, innerDensity = 1f, tint = Color.white, tintVariation = 0.06f, opacityVariation = 0.3f,
            },
        };
        // The layers hugging the centre island (bed, collar, skirt, wisps) go in their own bank
        // with keep-out circles round the other islands, so none of their cards cut through a
        // neighbour's rock. The far layers (sea, walls, towers, cumulus) stay whole.
        List<CloudBank.Layer> near = bank.layers.FindAll(l => l.name.StartsWith("Island"));
        bank.layers.RemoveAll(l => l.name.StartsWith("Island"));
        // Likewise the big cumulus heads rising round the scene: kept clear of the distant islets
        // and rock spires, whose columns otherwise slice the cards into hard-edged rectangles.
        List<CloudBank.Layer> cumulus = bank.layers.FindAll(l => l.name == "Cumulus Ring");
        bank.layers.RemoveAll(l => l.name == "Cumulus Ring");
        bankGO.SetActive(true);
        bank.Rebuild();

        var cumulusGO = new GameObject("Cumulus Ring");
        cumulusGO.transform.SetParent(root.transform, false);
        cumulusGO.SetActive(false);
        var cumulusBank = cumulusGO.AddComponent<CloudBank>();
        cumulusBank.cloudMaterial = cloudMat;
        cumulusBank.sectors = 16;
        cumulusBank.seed = 4244;
        cumulusBank.layers = cumulus;
        cumulusBank.keepOut = new List<Vector3>(DistantKeepOut);
        cumulusGO.SetActive(true);
        cumulusBank.Rebuild();

        var nearGO = new GameObject("Centre Island Clouds");
        nearGO.transform.SetParent(root.transform, false);
        nearGO.SetActive(false);
        var nearBank = nearGO.AddComponent<CloudBank>();
        nearBank.cloudMaterial = cloudMat;
        nearBank.sectors = 16;
        nearBank.seed = 4243;
        nearBank.layers = near;
        nearBank.keepOut = KeepOutFor(mainIsland);
        nearGO.SetActive(true);
        nearBank.Rebuild();

        BuildIslandCollars(root.transform, nearMat);
    }

    /// <summary>
    /// The "floating in the clouds" layers for the two side islands, fitted to each island's
    /// measured rim and depth the way the centre island's Collar and Skirt are: a thick collar
    /// round the tapering underside, a lighter skirt round the cliff above it (its top well under
    /// the grass and the bridge decks), and a small pillow under the tip.
    /// </summary>
    private static void BuildIslandCollars(Transform parent, Material nearMat)
    {
        int seed = 700;
        foreach (Island isl in new[] { westIsland, eastIsland, lakeIsland })
        {
            float R = isl.R, D = isl.Centre.y - isl.BottomY, top = isl.Centre.y;
            float w = R / 24f;
            var pos = new Vector3(isl.Centre.x, 0f, isl.Centre.z);
            currentKeepOut = KeepOutFor(isl);
            AddCloudBank(parent, isl.Name + " Clouds (Collar)", pos, nearMat, seed++, new CloudBank.Layer
            {
                name = "Collar", placement = CloudBank.Placement.Ring, radius = R * 1.4f, radiusJitter = R * 0.12f,
                baseHeight = top - 0.95f * D, topHeight = top - 0.7f * D, rows = 2, minWidth = 16f * w, maxWidth = 24f * w,
                heightRatio = 0.5f, angularSpacing = 0.75f, opacity = 1f, innerDensity = 0.8f, tint = Color.white,
                tintVariation = 0.05f, opacityVariation = 0.2f,
            });
            AddCloudBank(parent, isl.Name + " Clouds (Skirt)", pos, nearMat, seed++, new CloudBank.Layer
            {
                name = "Skirt", placement = CloudBank.Placement.Ring, radius = R * 1.5f, radiusJitter = R * 0.08f,
                baseHeight = top - 0.62f * D, topHeight = top - 0.4f * D, rows = 2, minWidth = 16f * w, maxWidth = 24f * w,
                heightRatio = 0.62f, angularSpacing = 0.85f, opacity = 0.9f, innerDensity = 0.8f, tint = Color.white,
                tintVariation = 0.05f, opacityVariation = 0.3f,
            });
            AddCloudBank(parent, isl.Name + " Clouds (Bed)", pos, nearMat, seed++, new CloudBank.Layer
            {
                name = "Bed", placement = CloudBank.Placement.Disc, radius = R * 1.1f, innerRadius = 0f, discCount = 8,
                followTerrain = false, baseHeight = isl.BottomY - 12f, topHeight = isl.BottomY - 6f,
                minWidth = R * 1.3f, maxWidth = R * 1.9f, heightRatio = 0.5f, opacity = 1f, innerDensity = 1f,
                tint = Color.white, tintVariation = 0.06f, opacityVariation = 0.1f,
            });
        }

        currentKeepOut = null;
    }

    /// <summary>Keep-out circles (x, z, radius) round every island except <paramref name="except"/>.</summary>
    private static List<Vector3> KeepOutFor(Island except)
    {
        var list = new List<Vector3>();
        foreach (Island isl in new[] { mainIsland, westIsland, eastIsland, lakeIsland })
        {
            if (isl == null || isl == except) continue;
            list.Add(new Vector3(isl.Centre.x, isl.Centre.z, isl.R + 3f));
        }

        return list;
    }

    // Applied to the banks AddCloudBank creates while it is set (the island collars).
    private static List<Vector3> currentKeepOut;

    // The distant islets and spires, (x, z, radius), filled by BuildDistantIslands.
    private static readonly List<Vector3> DistantKeepOut = new List<Vector3>();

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
        if (currentKeepOut != null) bank.keepOut = new List<Vector3>(currentKeepOut);
        bank.layers = new List<CloudBank.Layer> { layer };
        go.SetActive(true);
    }

    // Places on island tops kept free of plants: bridge landings and the paths leading in from
    // them. World x, z and radius.
    private static readonly List<Vector3> ClearZones = new List<Vector3>();

    private static bool InClearZone(float x, float z, float pad = 0f)
    {
        foreach (Vector3 c in ClearZones)
        {
            float dx = x - c.x, dz = z - c.y;
            if (dx * dx + dz * dz < (c.z + pad) * (c.z + pad)) return true;
        }

        return false;
    }

    private static Material woodMat, ropeMat;

    private const float DeckWidth = 1.7f;
    private const float RailHeight = 1.15f;

    /// <summary>
    /// A hanging rope-and-plank bridge from island <paramref name="from"/> to <paramref name="to"/>.
    /// Two posts and a lintel at each landing, a plank deck sagging between them, rope handrails
    /// and stringers, and vertical rope hangers. One mesh: a wood submesh and a rope submesh, so
    /// one renderer, plus a simple invisible collider (deck and waist-high side walls).
    /// </summary>
    private static void BuildRopeBridge(Transform root, string name, Island from, Island to, int seed)
    {
        var rng = new System.Random(seed);
        System.Func<float, float, float> U = (lo, hi) => lo + (float)rng.NextDouble() * (hi - lo);
        EnsureBridgeMaterials();

        Vector3 dir = to.Centre - from.Centre;
        dir.y = 0f;
        dir.Normalize();
        Vector3 side = Vector3.Cross(Vector3.up, dir);

        // Landings: on the meadow a little inside each island's rim.
        System.Func<Island, Vector3, Vector3> landing = (isl, outward) =>
        {
            float th = Mathf.Atan2(outward.z, outward.x);
            Vector3 p = isl.Centre + outward * (isl.Rim(th) * 0.8f);
            p.y = isl.SurfaceW(p.x, p.z) + 0.05f;
            return p;
        };
        Vector3 A = landing(from, dir);
        Vector3 B = landing(to, -dir);
        float span = new Vector2(B.x - A.x, B.z - A.z).magnitude;
        float sag = span * 0.05f + 0.4f;
        Vector3 origin = (A + B) * 0.5f;

        // Keep the landings and the walk in from them clear of flowers and bushes.
        foreach (var end in new[] { new KeyValuePair<Island, Vector3>(from, A), new KeyValuePair<Island, Vector3>(to, B) })
        {
            Vector3 inward = end.Key.Centre - end.Value;
            inward.y = 0f;
            float len = inward.magnitude;
            inward /= len;
            for (float s = -1f; s <= len * 0.45f; s += 1.6f)
            {
                Vector3 p = end.Value + inward * s;
                ClearZones.Add(new Vector3(p.x, p.z, 1.9f));
            }
        }

        // Deck centre line: a hanging curve between the landings, lifted to lie on the grass
        // where it crosses an island top. Where it leaves the grass it must not step straight
        // down to the curve (between islands at different heights that step is over a metre and
        // reads as a gap in the deck), so the height is limited to a gentle slope from either
        // side and the deck eases off the rim.
        const int DeckSamples = 240;
        const float MaxSlope = 0.32f;
        var deckY = new float[DeckSamples + 1];
        for (int i = 0; i <= DeckSamples; i++)
        {
            float t = i / (float)DeckSamples;
            Vector3 p = Vector3.Lerp(A, B, t) + Vector3.down * (sag * 4f * t * (1f - t));
            float ground = Mathf.Max(from.SurfaceW(p.x, p.z), to.SurfaceW(p.x, p.z));
            deckY[i] = ground > float.MinValue ? Mathf.Max(p.y, ground + 0.06f) : p.y;
        }

        float step = span / DeckSamples * MaxSlope;
        for (int i = 1; i <= DeckSamples; i++) deckY[i] = Mathf.Max(deckY[i], deckY[i - 1] - step);
        for (int i = DeckSamples - 1; i >= 0; i--) deckY[i] = Mathf.Max(deckY[i], deckY[i + 1] - step);

        System.Func<float, Vector3> deck = t =>
        {
            Vector3 p = Vector3.Lerp(A, B, t);
            float f = Mathf.Clamp01(t) * DeckSamples;
            int i0 = Mathf.Min(DeckSamples - 1, Mathf.FloorToInt(f));
            p.y = Mathf.Lerp(deckY[i0], deckY[i0 + 1], f - i0);
            return p;
        };

        var verts = new List<Vector3>();
        var norms = new List<Vector3>();
        var uvs = new List<Vector2>();
        var woodTris = new List<int>();
        var ropeTris = new List<int>();
        System.Func<Vector3, Vector3> L = p => p - origin;

        // Planks.
        const float Pitch = 0.36f;
        int planks = Mathf.FloorToInt(span / Pitch);
        for (int i = 0; i <= planks; i++)
        {
            float t = i / (float)planks;
            Vector3 c = deck(t);
            Vector3 ahead = deck(Mathf.Min(1f, t + 0.01f)) - deck(Mathf.Max(0f, t - 0.01f));
            Quaternion rot = Quaternion.LookRotation(ahead.normalized, Vector3.up)
                           * Quaternion.Euler(U(-1.5f, 1.5f), U(-2.5f, 2.5f), U(-1.2f, 1.2f));
            var size = new Vector3(DeckWidth + U(-0.1f, 0.06f), 0.07f, 0.27f + U(-0.02f, 0.02f));
            AddBox(verts, norms, uvs, woodTris, L(c + Vector3.up * U(-0.01f, 0.01f) + side * U(-0.04f, 0.04f)), rot, size, rng.Next(6), false);
        }

        // Posts and lintels at both landings.
        Vector3[] postTops = new Vector3[4];
        for (int e = 0; e < 2; e++)
        {
            Vector3 land = e == 0 ? A : B;
            Island isl = e == 0 ? from : to;
            Vector3 back = e == 0 ? -dir : dir;
            for (int s = 0; s < 2; s++)
            {
                Vector3 p = land + back * 0.25f + side * ((s == 0 ? -1f : 1f) * (DeckWidth * 0.5f + 0.16f));
                float ground = isl.SurfaceW(p.x, p.z);
                if (ground < land.y - 3f) ground = land.y;
                Vector3 bottom = new Vector3(p.x, ground - 0.6f, p.z);
                Vector3 top = new Vector3(p.x, land.y + 2.35f, p.z);
                AddBox(verts, norms, uvs, woodTris, L((bottom + top) * 0.5f), Quaternion.LookRotation(dir) * Quaternion.Euler(0f, U(-3f, 3f), 0f),
                    new Vector3(0.2f, top.y - bottom.y, 0.2f), 6 + s, true);
                // A rounded cap so the post doesn't end as a flat-topped box.
                AddBox(verts, norms, uvs, woodTris, L(top + Vector3.up * 0.04f), Quaternion.LookRotation(dir) * Quaternion.Euler(0f, 45f, 0f),
                    new Vector3(0.17f, 0.08f, 0.17f), 7, true);
                postTops[e * 2 + s] = new Vector3(p.x, land.y + RailHeight + 0.05f, p.z);
                // Rope lashing where the handrail meets the post.
                AddRing(verts, norms, uvs, ropeTris, L(postTops[e * 2 + s]), 0.14f, 0.035f);
                AddRing(verts, norms, uvs, ropeTris, L(new Vector3(p.x, land.y + 0.12f, p.z)), 0.14f, 0.035f);
            }

            // Lintel across the post tops: a little gateway at each end.
            Vector3 mid = land + back * 0.25f + Vector3.up * 2.2f;
            AddBox(verts, norms, uvs, woodTris, L(mid), Quaternion.LookRotation(dir), new Vector3(DeckWidth + 0.75f, 0.16f, 0.18f), 3, false);
        }

        // Ropes: two handrails, two deck stringers under the plank ends, and hangers between.
        const int Seg = 48;
        for (int s = 0; s < 2; s++)
        {
            float sg = s == 0 ? -1f : 1f;
            var rail = new List<Vector3>();
            var stringer = new List<Vector3>();
            Vector3 railA = postTops[s], railB = postTops[2 + s];
            for (int k = 0; k <= Seg; k++)
            {
                float t = k / (float)Seg;
                // The rail sags a touch more than the deck: about waist height in the middle.
                Vector3 r = Vector3.Lerp(railA, railB, t) + Vector3.down * ((sag + 0.18f) * 4f * t * (1f - t));
                Vector3 dk = deck(t);
                r.y = Mathf.Max(r.y, dk.y + 0.95f);
                rail.Add(L(r));
                stringer.Add(L(dk + side * (sg * (DeckWidth * 0.5f - 0.1f)) + Vector3.down * 0.07f));
            }

            AddTube(verts, norms, uvs, ropeTris, rail, 0.04f, 6);
            AddTube(verts, norms, uvs, ropeTris, stringer, 0.045f, 6);

            for (int k = 2; k < Seg - 1; k += 2)
            {
                Vector3 hi = rail[k], lo = stringer[k] + Vector3.up * 0.08f;
                AddTube(verts, norms, uvs, ropeTris, new List<Vector3> { lo, Vector3.Lerp(lo, hi, 0.5f) + dir * 0.015f, hi }, 0.022f, 4);
            }
        }

        var mesh = new UnityEngine.Mesh { name = "JA1_" + name };
        mesh.indexFormat = verts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        mesh.SetVertices(verts);
        mesh.SetNormals(norms);
        mesh.SetUVs(0, uvs);
        mesh.subMeshCount = 2;
        mesh.SetTriangles(woodTris, 0);
        mesh.SetTriangles(ropeTris, 1);
        mesh.RecalculateBounds();
        mesh.RecalculateTangents();
        mesh = SaveAsset(mesh, Dir + "/Meshes/JA1_" + name.Replace(' ', '_') + ".asset");

        var go = new GameObject(name);
        go.transform.SetParent(root, false);
        go.transform.position = origin;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterials = new[] { woodMat, ropeMat };
        mr.shadowCastingMode = ShadowCastingMode.On;
        mr.lightProbeUsage = LightProbeUsage.Off;
        mr.reflectionProbeUsage = ReflectionProbeUsage.Off;

        // Collider: the deck ribbon and a wall on each side up to the rails.
        var cv = new List<Vector3>();
        var ct = new List<int>();
        for (int k = 0; k <= Seg; k++)
        {
            Vector3 dk = deck(k / (float)Seg);
            cv.Add(L(dk - side * (DeckWidth * 0.5f) + Vector3.up * 0.04f));
            cv.Add(L(dk + side * (DeckWidth * 0.5f) + Vector3.up * 0.04f));
            cv.Add(L(dk - side * (DeckWidth * 0.5f) + Vector3.up * 1.0f));
            cv.Add(L(dk + side * (DeckWidth * 0.5f) + Vector3.up * 1.0f));
            if (k == 0) continue;
            int a = (k - 1) * 4, b = k * 4;
            ct.AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
            ct.AddRange(new[] { a, a + 2, b, b, a + 2, b + 2, a, b, a + 2, b, b + 2, a + 2 });
            ct.AddRange(new[] { a + 1, b + 1, a + 3, b + 1, b + 3, a + 3, a + 1, a + 3, b + 1, b + 1, a + 3, b + 3 });
        }

        var colMesh = new UnityEngine.Mesh { name = "JA1_" + name + "_Collider" };
        colMesh.SetVertices(cv);
        colMesh.SetTriangles(ct, 0);
        colMesh.RecalculateNormals();
        colMesh = SaveAsset(colMesh, Dir + "/Meshes/JA1_" + name.Replace(' ', '_') + "_Collider.asset");
        go.AddComponent<MeshCollider>().sharedMesh = colMesh;
        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic);
    }

    /// <summary>
    /// Stylized wood (a strip atlas: six plank tones and two post tones, grain along U) and a
    /// twisted rope texture, both generated, so the bridge needs no outside assets.
    /// </summary>
    private static void EnsureBridgeMaterials()
    {
        if (woodMat != null && ropeMat != null) return;
        Shader lit = Shader.Find("Universal Render Pipeline/Simple Lit");

        const int W = 256, H = 256;
        var px = new Color32[W * H];
        var tones = new[]
        {
            new Color(0.66f, 0.46f, 0.3f), new Color(0.6f, 0.41f, 0.27f), new Color(0.72f, 0.52f, 0.34f),
            new Color(0.63f, 0.45f, 0.31f), new Color(0.69f, 0.48f, 0.3f), new Color(0.58f, 0.4f, 0.28f),
            new Color(0.5f, 0.35f, 0.25f), new Color(0.55f, 0.38f, 0.26f),
        };
        var rng = new System.Random(5);
        for (int band = 0; band < 8; band++)
        {
            float ph = (float)rng.NextDouble() * 50f;
            for (int y = band * 32; y < band * 32 + 32; y++)
            {
                float v = (y - band * 32) / 31f;
                // Rounded plank edges: darker toward the strip borders.
                float edge = Mathf.SmoothStep(0f, 1f, Mathf.Min(v, 1f - v) * 6f);
                for (int x = 0; x < W; x++)
                {
                    float u = x / (float)W;
                    float grain = Mathf.PerlinNoise(u * 3f + ph, y * 0.35f) * 0.6f + Mathf.PerlinNoise(u * 22f + ph, y * 0.9f) * 0.4f;
                    float streak = Mathf.Sin((y * 0.9f + grain * 9f) * 1.3f) * 0.5f + 0.5f;
                    float k = Mathf.Lerp(0.78f, 1.08f, grain) * Mathf.Lerp(0.93f, 1f, streak) * Mathf.Lerp(0.72f, 1f, edge);
                    Color c = tones[band] * k;
                    px[y * W + x] = new Color32((byte)(Mathf.Clamp01(c.r) * 255f), (byte)(Mathf.Clamp01(c.g) * 255f), (byte)(Mathf.Clamp01(c.b) * 255f), 255);
                }
            }
        }

        Texture2D woodTex = SaveTexture(new Texture2D(W, H, TextureFormat.RGBA32, true), px, Dir + "/Textures/JA1_Wood.png");
        SetRepeat(woodTex, false);

        const int R = 64;
        px = new Color32[R * R];
        for (int y = 0; y < R; y++)
        {
            for (int x = 0; x < R; x++)
            {
                // Three twisted strands: diagonal bands with darker grooves between them.
                float s = Mathf.Repeat((x + y) / (R / 3f), 1f);
                float strand = Mathf.Sin(s * Mathf.PI);
                float fib = Mathf.PerlinNoise(x * 0.4f, y * 0.4f);
                float k = Mathf.Lerp(0.62f, 1.05f, Mathf.Pow(strand, 0.6f)) * Mathf.Lerp(0.92f, 1.04f, fib);
                var c = new Color(0.86f, 0.74f, 0.54f) * k;
                px[y * R + x] = new Color32((byte)(Mathf.Clamp01(c.r) * 255f), (byte)(Mathf.Clamp01(c.g) * 255f), (byte)(Mathf.Clamp01(c.b) * 255f), 255);
            }
        }

        Texture2D ropeTex = SaveTexture(new Texture2D(R, R, TextureFormat.RGBA32, true), px, Dir + "/Textures/JA1_Rope.png");
        SetRepeat(ropeTex, true);

        var m = new Material(lit) { name = "JA1_Wood" };
        m.SetTexture("_BaseMap", woodTex);
        m.SetColor("_BaseColor", new Color(1f, 0.97f, 0.94f));
        m.SetFloat("_Smoothness", 0.1f);
        m.SetColor("_SpecColor", new Color(0.05f, 0.05f, 0.05f));
        m.enableInstancing = true;
        woodMat = SaveAsset(m, Dir + "/Materials/JA1_Wood.mat");

        m = new Material(lit) { name = "JA1_Rope" };
        m.SetTexture("_BaseMap", ropeTex);
        m.SetColor("_BaseColor", Color.white);
        m.SetFloat("_Smoothness", 0.05f);
        m.SetColor("_SpecColor", new Color(0.03f, 0.03f, 0.03f));
        ropeMat = SaveAsset(m, Dir + "/Materials/JA1_Rope.mat");
    }

    private static void SetRepeat(Texture2D tex, bool both)
    {
        var importer = (TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(tex));
        importer.alphaIsTransparency = false;
        importer.wrapModeU = TextureWrapMode.Repeat;
        importer.wrapModeV = both ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
        importer.maxTextureSize = 256;
        importer.SaveAndReimport();
    }

    /// <summary>
    /// A box (no bottom face) whose texture is one strip of the wood atlas. Grain runs along the
    /// box's local X, or along Y for upright posts.
    /// </summary>
    private static void AddBox(List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris,
                               Vector3 centre, Quaternion rot, Vector3 size, int strip, bool upright)
    {
        Vector3 h = size * 0.5f;
        float v0 = strip / 8f + 0.01f, v1 = (strip + 1) / 8f - 0.01f;
        float uOff = (strip * 0.37f) % 1f;
        // Each face: normal, then the two in-plane axes (a, b) and their half extents.
        var faces = new[]
        {
            (Vector3.up, Vector3.right, Vector3.forward, h.x, h.z, h.y),
            (Vector3.forward, Vector3.right, Vector3.up, h.x, h.y, h.z),
            (Vector3.back, Vector3.left, Vector3.up, h.x, h.y, h.z),
            (Vector3.right, Vector3.back, Vector3.up, h.z, h.y, h.x),
            (Vector3.left, Vector3.forward, Vector3.up, h.z, h.y, h.x),
        };
        foreach (var f in faces)
        {
            Vector3 n = f.Item1, a = f.Item2, b = f.Item3;
            float ea = f.Item4, eb = f.Item5, en = f.Item6;
            int bi = verts.Count;
            for (int k = 0; k < 4; k++)
            {
                float sa = (k & 1) == 0 ? -1f : 1f, sb = (k & 2) == 0 ? -1f : 1f;
                Vector3 lp = n * en + a * (sa * ea) + b * (sb * eb);
                verts.Add(centre + rot * lp);
                norms.Add(rot * n);
                // Grain direction: the box's longest horizontal (or vertical for posts) axis.
                float along = upright ? lp.y / Mathf.Max(0.01f, size.y) : lp.x / Mathf.Max(0.01f, size.x);
                float across = upright ? (Mathf.Abs(n.x) > 0.5f ? lp.z / size.z : lp.x / size.x) : (Mathf.Abs(n.z) > 0.5f ? lp.y / size.y : lp.z / size.z);
                if (Mathf.Abs(n.y) > 0.5f && upright) across = lp.x / size.x;
                uvs.Add(new Vector2(uOff + along * (upright ? size.y : size.x) * 0.35f, Mathf.Lerp(v0, v1, across + 0.5f)));
            }

            // Wind each quad so it faces along n.
            Vector3 c0 = rot * (a * -ea + b * -eb), c1 = rot * (a * ea + b * -eb), c2 = rot * (a * -ea + b * eb);
            // Unity's front face normal is Cross(b - a, c - a).
            bool alongN = Vector3.Dot(Vector3.Cross(c1 - c0, c2 - c0), rot * n) > 0f;
            if (alongN) tris.AddRange(new[] { bi, bi + 1, bi + 2, bi + 1, bi + 3, bi + 2 });
            else tris.AddRange(new[] { bi, bi + 2, bi + 1, bi + 1, bi + 2, bi + 3 });
        }
    }

    /// <summary>A rope tube along a polyline; texture repeats every ~0.25m along it.</summary>
    private static void AddTube(List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris,
                                List<Vector3> path, float radius, int sides)
    {
        int bi = verts.Count;
        float dist = 0f;
        for (int i = 0; i < path.Count; i++)
        {
            if (i > 0) dist += (path[i] - path[i - 1]).magnitude;
            Vector3 t = (path[Mathf.Min(i + 1, path.Count - 1)] - path[Mathf.Max(i - 1, 0)]).normalized;
            Vector3 refUp = Mathf.Abs(Vector3.Dot(t, Vector3.up)) > 0.95f ? Vector3.forward : Vector3.up;
            Vector3 x = Vector3.Cross(refUp, t).normalized;
            Vector3 y = Vector3.Cross(t, x);
            for (int s = 0; s <= sides; s++)
            {
                float a = s / (float)sides * Mathf.PI * 2f;
                Vector3 n = x * Mathf.Cos(a) + y * Mathf.Sin(a);
                verts.Add(path[i] + n * radius);
                norms.Add(n);
                uvs.Add(new Vector2(s / (float)sides, dist / 0.25f));
            }
        }

        int ring = sides + 1;
        for (int i = 0; i < path.Count - 1; i++)
        {
            for (int s = 0; s < sides; s++)
            {
                int a = bi + i * ring + s, b = a + ring;
                tris.AddRange(new[] { a, a + 1, b, a + 1, b + 1, b });
            }
        }
    }

    /// <summary>A rope lashing: a short fat ring around a post.</summary>
    private static void AddRing(List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris,
                                Vector3 centre, float ringRadius, float rope)
    {
        var path = new List<Vector3>();
        for (int k = 0; k <= 10; k++)
        {
            float a = k / 10f * Mathf.PI * 2f;
            path.Add(centre + new Vector3(Mathf.Cos(a) * ringRadius, (k / 10f - 0.5f) * 0.06f, Mathf.Sin(a) * ringRadius));
        }

        AddTube(verts, norms, uvs, tris, path, rope, 5);
    }

    private static Texture2D SaveTexture(Texture2D tex, Color32[] px, string path)
    {
        tex.SetPixels32(px);
        tex.Apply();
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.alphaIsTransparency = true;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.mipmapEnabled = true;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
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
            // Clear(false) drops the old vertex layout too, and the UVs are copied at their own
            // dimension: with the old layout kept, 2-component UVs written as Vector4 came out
            // scrambled on rebuild (the stream and waterfalls drew as broken shards).
            existingMesh.Clear(false);
            existingMesh.indexFormat = newMesh.indexFormat;
            existingMesh.SetVertices(newMesh.vertices);
            for (int ch = 0; ch < 4; ch++)
            {
                int dim = newMesh.GetVertexAttributeDimension(VertexAttribute.TexCoord0 + ch);
                if (dim == 0) continue;
                if (dim == 2)
                {
                    var uv2 = new List<Vector2>();
                    newMesh.GetUVs(ch, uv2);
                    existingMesh.SetUVs(ch, uv2);
                }
                else if (dim == 3)
                {
                    var uv3 = new List<Vector3>();
                    newMesh.GetUVs(ch, uv3);
                    existingMesh.SetUVs(ch, uv3);
                }
                else
                {
                    var uv4 = new List<Vector4>();
                    newMesh.GetUVs(ch, uv4);
                    existingMesh.SetUVs(ch, uv4);
                }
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
