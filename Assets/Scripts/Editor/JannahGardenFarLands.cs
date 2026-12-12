using System.Collections.Generic;
using System.IO;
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
/// "Far Lands": the world around the playable terrain, so the map never looks cut off, even from the air
/// (Pegasus flies up to ~35 m over the ground inside the boundary walls).
///
///  * GROUND: a ring from just under the terrain edge out to ~3.3 km: it continues the terrain's
///    edge heights, rolls into wooded foothills and rises into a ring of mountains (ridged noise). The
///    Spring Isles skyline massifs 6.5-12.5 km out still show above it. Vertex-coloured meadow / forest
///    floor / rock over the terrain's own grass texture. Next to the terrain the shader reproduces the
///    terrain's edge layer exactly (texture, tiling, colour remap, lighting), so there is no seam.
///  * FOREST: thousands of 2D tree sprites (camera-facing quads). The sprites are baked once from the
///    Spring Isles trees used inside the garden (green, blossom, amber) into a 1024x768 atlas, so the
///    background forest matches the real trees in front of it.
///  * MOBILE: ground and forest are each cut into 8 angular sectors; FarLandsCuller (on the root) draws
///    only the sectors in the camera's view (usually 3-4) and none for the orthographic minimap. ~23k +
///    ~19k triangles in total, roughly half of that drawn; no shadows, no extra passes, 2 materials, one
///    texture each. Shaders (Jannah/Environment/Far Lands *) use FarLandsDepth.hlsl: never cut by the
///    170 m mobile far plane, always behind the playable area, ordered with the skyline mountains behind.
///
/// Built by Tools > Environment > Jannah Garden Spring > Apply To Main Scene, or on its own with
/// "Build Far Lands". "Rebake Far Tree Sprites" re-renders the sprite atlas (e.g. after changing the sun).
/// Deterministic; replaces only "Environment/Spring Isles Dressing/Far Lands" and Assets/Art/Jannah Garden Spring/Far Lands.
/// </summary>
public static class JannahGardenFarLands
{
    private const string ScenePath = "Assets/Scenes/Jannah Garden.unity";
    private const string Dir = "Assets/Art/Jannah Garden Spring/Far Lands";
    private const string AtlasPath = Dir + "/Far Tree Sprites.png";
    private const string TSPrefabs = "Assets/Packs and Plugins/ToonScapes/Spring Isles/Prefabs/";
    private const string GrassTexture = "Assets/Packs and Plugins/ToonScapes/Spring Isles/Terrain/Terrain Textures/TSI_Terrain_Grass_01D.tga";
    private const string RootName = "Far Lands";
    private const int Seed = 4417;

    // Playable terrain square (world XZ) and the ring around it.
    private static readonly Vector2 SquareMin = new Vector2(0f, 0f), SquareMax = new Vector2(200f, 200f);
    private static Vector2 Centre => (SquareMin + SquareMax) * 0.5f;
    private const int AngularSegments = 288;
    // The ring is cut into this many angular sectors so FarLandsCuller can skip the ones out of view.
    private const int Sectors = 8;
    // Seam with the terrain: fully terrain-matched up to SeamStart metres out, stylised from SeamEnd.
    private const float SeamStart = 10f, SeamEnd = 140f;
    // Distance out from the terrain edge of each ring row (negative = tucked under the terrain edge).
    private static readonly float[] Rows =
    {
        -4f, 0f, 3f, 7f, 12f, 18f, 26f, 36f, 48f, 63f, 80f, 100f, 125f, 155f, 190f, 230f, 280f, 340f, 410f,
        490f, 580f, 680f, 790f, 900f, 1010f, 1120f, 1230f, 1340f, 1450f, 1560f, 1670f, 1780f, 1890f, 2000f,
        2120f, 2250f, 2400f, 2580f, 2800f, 3050f, 3350f,
    };

    // Sprite atlas: 4 x 3 cells. Mostly green, some blossom and amber, like the garden's own rim groves.
    private const int AtlasCols = 4, AtlasRows = 3, Cell = 256, Supersample = 2;
    private static readonly string[] SpriteTrees =
    {
        "Vegetation/Trees/TSI_Springleaf_Tree_02A", "Vegetation/Trees/TSI_Springleaf_Tree_03A", "Vegetation/Trees/TSI_Springleaf_Tree_04A",
        "Vegetation/Trees/TSI_Broadleaf_Tree_02A", "Vegetation/Trees/TSI_Broadleaf_Tree_03A", "Vegetation/Trees/TSI_Broadleaf_Tree_05A",
        "Vegetation/Trees/TSI_Broadleaf_Tree_06A", "Vegetation/Trees/TSI_Springleaf_Tree_02A",
        "Vegetation/Trees/TSI_Blossom_Tree_01A", "Vegetation/Trees/TSI_Blossom_Tree_02A",
        "Vegetation/Trees/TSI_Amberleaf_Tree_02A", "Vegetation/Trees/TSI_Amberleaf_Tree_03A",
    };
    private static readonly int[] GreenCells = { 0, 1, 2, 3, 4, 5, 6, 7 }, BlossomCells = { 8, 9 }, AmberCells = { 10, 11 };

    public static Color HazeColor = new Color(0.62f, 0.79f, 0.93f);
    public static string LastReport = "";
    /// <summary>Optional file prefix: when set, the seam calibration saves its test renders there.</summary>
    public static string DebugSeamCapture;

    private struct Sprite { public Rect uv; public float half, centreY; }

    // ==========================================================================================
    // Menus
    // ==========================================================================================

    [MenuItem("Tools/Environment/Jannah Garden Spring/Build Far Lands")]
    public static void BuildMenu()
    {
        if (EditorApplication.isPlaying) { Debug.LogError("[Far Lands] Exit Play mode first."); return; }
        var scene = SceneManager.GetActiveScene();
        if (scene.path != ScenePath) scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        var dressing = scene.GetRootGameObjects().First(g => g.name == "Environment").transform.Find("Spring Isles Dressing");
        if (!dressing) { Debug.LogError("[Far Lands] Run 'Apply To Main Scene' first."); return; }
        var report = new StringBuilder();
        Build(dressing, Object.FindFirstObjectByType<Terrain>(), report);
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        LastReport = report.ToString();
        Debug.Log("[Far Lands] Done\n" + LastReport);
    }

    [MenuItem("Tools/Environment/Jannah Garden Spring/Rebake Far Tree Sprites")]
    public static void RebakeMenu()
    {
        if (EditorApplication.isPlaying) { Debug.LogError("[Far Lands] Exit Play mode first."); return; }
        AssetDatabase.DeleteAsset(AtlasPath);
        BuildMenu();
    }

    // ==========================================================================================
    // Build
    // ==========================================================================================

    public static void Build(Transform dressing, Terrain terrain, StringBuilder report)
    {
        InstancedSceneryBaker.EnsureFolder(Dir);
        var old = dressing.Find(RootName);
        if (old) Object.DestroyImmediate(old.gameObject);
        var root = new GameObject(RootName).transform;
        root.SetParent(dressing, false);

        var land = new Land(terrain);
        var culler = root.gameObject.AddComponent<FarLandsCuller>();
        var cullRenderers = new List<Renderer>();
        var cullBounds = new List<Bounds>();

        // The terrain's edge layer (grass): the ring uses the same texture, tiling and colour at the seam.
        var edgeLayer = terrain.terrainData.terrainLayers[EdgeLayerIndex(terrain)];
        var groundTex = edgeLayer.diffuseTexture ? edgeLayer.diffuseTexture : AssetDatabase.LoadAssetAtPath<Texture2D>(GrassTexture);
        if (edgeLayer.tileOffset != Vector2.zero)
            report.AppendLine($"Far Lands: warning, terrain layer '{edgeLayer.name}' has a tile offset; the seam texture will not line up exactly.");
        // URP Terrain/Lit: albedo = texture x diffuse remap; a non-metal keeps ~96% for diffuse (+~1% sky specular).
        var r = edgeLayer.diffuseRemapMax;
        var seamTint = new Color(r.x * 0.97f, r.y * 0.97f, r.z * 0.97f, 1f);

        // ---- ground ring ----------------------------------------------------------------------------
        var groundMeshes = SaveMeshes(BuildGround(land, out var heights, out int groundTris), Dir + "/Far Lands Ground.asset");
        var groundMat = LoadOrCreateMaterial(Dir + "/Far Lands Ground.mat", "Jannah/Environment/Far Lands Ground");
        groundMat.SetTexture("_BaseMap", groundTex);
        groundMat.SetFloat("_TileSize", edgeLayer.tileSize.x);
        groundMat.SetFloat("_Ambient", 0.7f);
        groundMat.SetFloat("_LightWrap", 0.35f);
        groundMat.SetColor("_Tint", new Color(0.92f, 0.96f, 0.8f));
        groundMat.SetColor("_SeamTint", seamTint);
        groundMat.SetColor("_SeamTintFar", seamTint);
        SetHaze(groundMat);
        // Calibrate under the quality level the phone runs (its URP asset and terrain overrides).
        int prevQuality = QualitySettings.GetQualityLevel();
        int mobileQuality = System.Array.FindIndex(QualitySettings.names, n => n.ToLowerInvariant().Contains("mobile"));
        try
        {
            if (mobileQuality >= 0 && mobileQuality != prevQuality) QualitySettings.SetQualityLevel(mobileQuality, false);
            float basemapDistance = (QualitySettings.terrainQualityOverrides & TerrainQualityOverrides.BasemapDistance) != 0
                ? QualitySettings.terrainBasemapDistance : terrain.basemapDistance;
            groundMat.SetFloat("_SeamSwitchDistance", basemapDistance);
            CalibrateSeam(terrain, edgeLayer, groundMat, basemapDistance, report);
        }
        finally
        {
            if (QualitySettings.GetQualityLevel() != prevQuality) QualitySettings.SetQualityLevel(prevQuality, false);
        }
        EditorUtility.SetDirty(groundMat);
        var groundRoot = Child(root, "Ground");
        for (int i = 0; i < groundMeshes.Count; i++)
            AddSector(groundRoot, $"Ground {i}", groundMeshes[i].mesh, groundMeshes[i].realBounds, groundMat, cullRenderers, cullBounds);

        // ---- forest of tree sprites ----------------------------------------------------------------
        var sprites = PrepareSprites(report);
        var treeMeshes = SaveMeshes(BuildForest(land, sprites, out int trees), Dir + "/Far Lands Forest.asset");
        var treeMat = LoadOrCreateMaterial(Dir + "/Far Lands Forest.mat", "Jannah/Environment/Far Lands Trees");
        treeMat.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(AtlasPath));
        treeMat.SetFloat("_Cutoff", 0.5f);
        treeMat.SetFloat("_Brightness", 1f);
        SetHaze(treeMat);
        EditorUtility.SetDirty(treeMat);
        var forestRoot = Child(root, "Forest (2D Tree Sprites)");
        for (int i = 0; i < treeMeshes.Count; i++)
            AddSector(forestRoot, $"Forest {i}", treeMeshes[i].mesh, treeMeshes[i].realBounds, treeMat, cullRenderers, cullBounds);

        culler.renderers = cullRenderers.ToArray();
        culler.worldBounds = cullBounds.ToArray();
        culler.cullDistance = Rows[Rows.Length - 1] + 2500f;

        AssetDatabase.SaveAssets();
        report.AppendLine($"Far Lands: ground ring {groundTris:N0} tris out to {Rows[Rows.Length - 1]:N0} m (peaks {heights.y:F0} m), " +
                          $"forest {trees:N0} tree sprites ({trees * 2:N0} tris); {Sectors} sectors x 2 materials, view-culled by FarLandsCuller " +
                          $"(seam matched to terrain layer '{edgeLayer.name}', tile {edgeLayer.tileSize.x} m)");
    }

    /// <summary>
    /// Matches the ring's edge colour to the real terrain. A flat test terrain (the scene terrain's material
    /// and edge layer) and a flat patch of the ring material sit side by side high above the map, under the
    /// scene's own sun and sky; both are rendered from a near view (terrain in full shading) and from a far
    /// view (terrain on its basemap), and the ring's _SeamTint / _SeamTintFar are scaled until the two halves
    /// read the same. A few passes, since the output goes through post-processing.
    /// </summary>
    private static void CalibrateSeam(Terrain terrain, TerrainLayer layer, Material groundMat, float basemapDistance, StringBuilder report)
    {
        const float y = 1500f, half = 60f;
        var centre = new Vector3(Centre.x, y, Centre.y);
        var objects = new List<Object>();
        try
        {
            var td = new TerrainData { heightmapResolution = 33, alphamapResolution = 16, size = new Vector3(half, 10f, half * 2f) };
            td.terrainLayers = new[] { layer };
            objects.Add(td);
            var tgo = Terrain.CreateTerrainGameObject(td);
            tgo.hideFlags = HideFlags.DontSave;
            objects.Add(tgo);
            tgo.transform.position = centre + new Vector3(-half, 0f, -half);
            var tt = tgo.GetComponent<Terrain>();
            tt.materialTemplate = terrain.materialTemplate;
            tt.basemapDistance = basemapDistance;
            tt.drawInstanced = terrain.drawInstanced;
            tt.shadowCastingMode = ShadowCastingMode.Off;
            tt.drawTreesAndFoliage = false;

            var patch = new Mesh { name = "__SeamPatch" };
            objects.Add(patch);
            patch.vertices = new[] { centre + new Vector3(0, 0, -half), centre + new Vector3(half, 0, -half), centre + new Vector3(0, 0, half), centre + new Vector3(half, 0, half) };
            patch.triangles = new[] { 0, 2, 1, 1, 2, 3 };
            patch.normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
            patch.colors = new[] { Color.white, Color.white, Color.white, Color.white };
            patch.uv = new[] { Vector2.right, Vector2.right, Vector2.right, Vector2.right };
            patch.bounds = new Bounds(centre, Vector3.one * 2000f);
            var pgo = new GameObject("__SeamPatch") { hideFlags = HideFlags.DontSave };
            objects.Add(pgo);
            pgo.AddComponent<MeshFilter>().sharedMesh = patch;
            var pr = pgo.AddComponent<MeshRenderer>();
            pr.sharedMaterial = groundMat;
            pr.shadowCastingMode = ShadowCastingMode.Off;

            var cgo = new GameObject("__SeamCamera") { hideFlags = HideFlags.HideAndDontSave };
            objects.Add(cgo);
            var cam = cgo.AddComponent<Camera>();
            if (Camera.main) cam.CopyFrom(Camera.main);
            cam.enabled = false; cam.aspect = 2f; cam.orthographic = false;
            cam.farClipPlane = 1000f; cam.nearClipPlane = 0.3f;
            var rt = new RenderTexture(256, 128, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var read = new Texture2D(256, 128, TextureFormat.RGBA32, false);
            objects.Add(rt); objects.Add(read);
            cam.targetTexture = rt;

            // Near: well inside the basemap distance. Far: well beyond it (skipped if the terrain never uses it).
            float bmd = basemapDistance;
            float nearDist = Mathf.Clamp(bmd * 0.6f, 20f, 45f);
            bool hasFar = bmd < 400f;
            float farDist = bmd + 60f;
            var near = groundMat.GetColor("_SeamTint");
            var far = groundMat.GetColor("_SeamTintFar");
            Vector3 nearRatio = Vector3.one, farRatio = Vector3.one;
            // Each pass renders with a fresh material copy: within one editor update, re-tinting the same
            // material between Render() calls does not reliably reach the GPU.
            // The response is not linear (colour grading), so step half-way (in log space) each pass.
            for (int pass = 0; pass < 12; pass++)
            {
                var probe = new Material(groundMat) { hideFlags = HideFlags.HideAndDontSave };
                probe.SetColor("_SeamTint", near);
                probe.SetColor("_SeamTintFar", far);
                pr.sharedMaterial = probe;
                if (!string.IsNullOrEmpty(DebugSeamCapture)) Debug.Log($"[Far Lands] seam pass {pass}: near tint {near}, far tint {far}");
                nearRatio = MeasureSeam(cam, rt, read, centre, 35f, nearDist);
                if (hasFar) farRatio = MeasureSeam(cam, rt, read, centre, 18f, farDist);
                pr.sharedMaterial = null;
                Object.DestroyImmediate(probe);
                if (Err(nearRatio) < 0.01f && (!hasFar || Err(farRatio) < 0.01f)) break;
                near = Scale(near, Damp(nearRatio));
                far = hasFar ? Scale(far, Damp(farRatio)) : near;
            }
            groundMat.SetColor("_SeamTint", near);
            groundMat.SetColor("_SeamTintFar", far);
            report.AppendLine($"Far Lands: seam calibrated against the terrain: near tint ({near.r:F2}, {near.g:F2}, {near.b:F2}), " +
                              $"far tint ({far.r:F2}, {far.g:F2}, {far.b:F2}); last pass error near {Err(nearRatio):P1}, far {Err(farRatio):P1}");
        }
        finally
        {
            foreach (var o in objects)
            {
                if (o is RenderTexture r) r.Release();
                if (o) Object.DestroyImmediate(o);
            }
        }
    }

    private static Color Scale(Color c, Vector3 r) =>
        new Color(Mathf.Clamp(c.r * r.x, 0.05f, 4f), Mathf.Clamp(c.g * r.y, 0.05f, 4f), Mathf.Clamp(c.b * r.z, 0.05f, 4f), 1f);

    private static Vector3 Damp(Vector3 r) => new Vector3(Mathf.Sqrt(r.x), Mathf.Sqrt(r.y), Mathf.Sqrt(r.z));

    private static float Err(Vector3 r) => Mathf.Max(Mathf.Abs(r.x - 1f), Mathf.Abs(r.y - 1f), Mathf.Abs(r.z - 1f));

    /// <summary>Renders the seam rig from the south and returns terrain / ring colour (linear, per channel).</summary>
    private static Vector3 MeasureSeam(Camera cam, RenderTexture rt, Texture2D read, Vector3 seamPoint, float elevation, float distance)
    {
        var rot = Quaternion.Euler(elevation, 0f, 0f);
        cam.transform.SetPositionAndRotation(seamPoint - rot * Vector3.forward * distance, rot);
        cam.fieldOfView = 2f * Mathf.Atan(12f / distance) * Mathf.Rad2Deg;
        cam.Render();
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        read.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        read.Apply();
        RenderTexture.active = prev;
        Color t = Color.black, g = Color.black; int n = 0;
        for (int py = 40; py < 88; py++)
            for (int px = 20; px < 100; px++)
            {
                t += read.GetPixel(px, py).linear;          // left half: terrain
                g += read.GetPixel(255 - px, py).linear;    // right half: ring patch
                n++;
            }
        if (!string.IsNullOrEmpty(DebugSeamCapture))
        {
            File.WriteAllBytes(DebugSeamCapture + $"_{elevation:F0}_{distance:F0}.png", read.EncodeToPNG());
            Debug.Log($"[Far Lands] seam probe elev {elevation} dist {distance}: terrain {((Vector4)(t / n)).ToString("F4")} ring {((Vector4)(g / n)).ToString("F4")}");
        }
        return new Vector3(t.r / Mathf.Max(1e-4f, g.r), t.g / Mathf.Max(1e-4f, g.g), t.b / Mathf.Max(1e-4f, g.b));
    }

    /// <summary>The terrain layer that dominates along the terrain's outer edge.</summary>
    private static int EdgeLayerIndex(Terrain terrain)
    {
        var td = terrain.terrainData;
        int res = td.alphamapResolution, layers = td.alphamapLayers, band = Mathf.Max(1, res / 32);
        var a = td.GetAlphamaps(0, 0, res, res);
        var sum = new float[layers];
        for (int y = 0; y < res; y++)
            for (int x = 0; x < res; x++)
            {
                if (x >= band && y >= band && x < res - band && y < res - band) continue;
                for (int l = 0; l < layers; l++) sum[l] += a[y, x, l];
            }
        int best = 0;
        for (int l = 1; l < layers; l++) if (sum[l] > sum[best]) best = l;
        return best;
    }

    private static Transform Child(Transform parent, string name)
    {
        var t = new GameObject(name).transform;
        t.SetParent(parent, false);
        return t;
    }

    private struct SectorMesh { public Mesh mesh; public Bounds realBounds; }

    private static void SetHaze(Material m)
    {
        m.SetColor("_HazeColor", HazeColor);
        m.SetFloat("_HazeStart", 180f);
        m.SetFloat("_HazeHalfDistance", 2200f);
        m.SetFloat("_MaxHaze", 0.62f);
    }

    private static void AddSector(Transform parent, string name, Mesh mesh, Bounds realBounds, Material mat, List<Renderer> renderers, List<Bounds> bounds)
    {
        var mr = AddRenderer(parent, name, mesh, mat);
        renderers.Add(mr);
        bounds.Add(realBounds);
    }

    private static MeshRenderer AddRenderer(Transform root, string name, Mesh mesh, Material mat)
    {
        var go = new GameObject(name);
        go.transform.SetParent(root, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        mr.lightProbeUsage = LightProbeUsage.Off;
        mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
        mr.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        mr.allowOcclusionWhenDynamic = false;
        GameObjectUtility.SetStaticEditorFlags(go, 0); // never static-batched: the culler toggles each sector
        return mr;
    }

    private static Material LoadOrCreateMaterial(string path, string shaderName)
    {
        var shader = Shader.Find(shaderName);
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (!mat) { mat = new Material(shader); AssetDatabase.CreateAsset(mat, path); }
        mat.shader = shader;
        mat.renderQueue = -1;
        return mat;
    }

    /// <summary>
    /// Stores the sector meshes in one asset (first = main asset, the rest as sub-assets), replacing any
    /// earlier build. Each mesh's own bounds are enlarged to also hold the whole playable area, so Unity's
    /// culling (limited by the short far plane) always passes it and FarLandsCuller decides instead.
    /// </summary>
    private static List<SectorMesh> SaveMeshes(List<SectorMesh> meshes, string path)
    {
        AssetDatabase.DeleteAsset(path);
        for (int i = 0; i < meshes.Count; i++)
        {
            var m = meshes[i].mesh;
            var b = meshes[i].realBounds;
            b.Encapsulate(new Vector3(SquareMin.x, -50f, SquareMin.y));
            b.Encapsulate(new Vector3(SquareMax.x, 650f, SquareMax.y));
            m.bounds = b;
            if (i == 0) AssetDatabase.CreateAsset(m, path); else AssetDatabase.AddObjectToAsset(m, path);
            // GPU-only on device: no CPU copy of the vertices in memory.
            var so = new SerializedObject(m);
            so.FindProperty("m_IsReadable").boolValue = false;
            so.ApplyModifiedPropertiesWithoutUndo();
        }
        return meshes;
    }

    private static int SectorOf(Vector2 p)
    {
        var d = p - Centre;
        float a = Mathf.Atan2(d.x, d.y); // same convention as RayDir: 0 = +Z, clockwise toward +X
        if (a < 0f) a += Mathf.PI * 2f;
        return Mathf.Min(Sectors - 1, (int)(a / (Mathf.PI * 2f / Sectors)));
    }

    // ==========================================================================================
    // Landscape shape
    // ==========================================================================================

    private class Land
    {
        private readonly Terrain terrain;
        private readonly Vector2 noiseOffset = new Vector2(317.3f, 911.7f);
        public Land(Terrain t) { terrain = t; }

        public static Vector2 Clamp(Vector2 p) => new Vector2(Mathf.Clamp(p.x, SquareMin.x, SquareMax.x), Mathf.Clamp(p.y, SquareMin.y, SquareMax.y));
        public static float OutDistance(Vector2 p) => (p - Clamp(p)).magnitude;

        public float EdgeHeight(Vector2 q) => terrain.SampleHeight(new Vector3(q.x, 0f, q.y)) + terrain.transform.position.y;

        public float Noise(Vector2 p, float scale, int octaves)
        {
            float sum = 0f, amp = 1f, norm = 0f; var q = p / scale + noiseOffset;
            for (int i = 0; i < octaves; i++) { sum += Mathf.PerlinNoise(q.x, q.y) * amp; norm += amp; amp *= 0.5f; q = q * 2.03f + new Vector2(19.1f, 7.7f); }
            return sum / norm; // ~0..1, mean 0.5
        }

        public float Ridged(Vector2 p, float scale)
        {
            float sum = 0f, amp = 1f, norm = 0f; var q = p / scale + noiseOffset * 1.7f;
            for (int i = 0; i < 4; i++)
            {
                float n = 1f - Mathf.Abs(Mathf.PerlinNoise(q.x, q.y) * 2f - 1f);
                sum += n * n * amp; norm += amp; amp *= 0.5f; q = q * 2.1f + new Vector2(3.3f, 11.9f);
            }
            return sum / norm;
        }

        /// <summary>Landscape height at a point outside (or on) the terrain square.</summary>
        public float Height(Vector2 p)
        {
            var q = Clamp(p);
            float s = (p - q).magnitude;
            float edge = EdgeHeight(q);
            if (s <= 0f) return edge - 1.5f; // skirt under the terrain edge

            // Rolling foothills: a rise plus hills that grow with distance (relief so it never reads as a flat plain).
            float hills = (Noise(p, 210f, 3) - 0.38f) * 2f;
            float foot = 6f + s * 0.05f + Mathf.Max(-0.4f, hills) * Mathf.Lerp(6f, 55f, Mathf.SmoothStep(0f, 1f, s / 500f));
            // Mountain ring: soft ridges (toon massif shapes, not saw-teeth), fading in from ~0.7 km, full from
            // ~1.9 km, low enough that the big skyline massifs still rise behind it.
            float env = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(650f, 1900f, s));
            float ridge = Mathf.Lerp(Noise(p, 1300f, 3), Ridged(p, 1700f), 0.55f);
            float variety = Mathf.Lerp(0.7f, 1.15f, Noise(p, 2600f, 2));
            float mountains = env * (55f + 430f * ridge * ridge) * variety;
            float h = foot + mountains;
            return Mathf.Lerp(edge - 0.3f, h, Mathf.SmoothStep(0f, 1f, s / 70f));
        }

        public float ForestDensity(Vector2 p, float height, float slope)
        {
            float s = OutDistance(p);
            if (s < 30f) return 0f;
            float clumps = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.3f, 0.5f, Noise(p, 230f, 3)));
            float treeline = Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(190f, 270f, height + (Noise(p, 150f, 2) - 0.5f) * 60f));
            float steep = Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(0.45f, 0.75f, slope));
            float nearFade = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(30f, 60f, s));
            return clumps * treeline * steep * nearFade;
        }
    }

    private static Vector2 RayDir(int i) { float a = i * Mathf.PI * 2f / AngularSegments; return new Vector2(Mathf.Sin(a), Mathf.Cos(a)); }

    /// <summary>Where the ray from the centre in direction d leaves the terrain square.</summary>
    private static Vector2 EdgePoint(Vector2 d)
    {
        var half = (SquareMax - SquareMin) * 0.5f;
        float tx = Mathf.Abs(d.x) > 1e-5f ? half.x / Mathf.Abs(d.x) : float.MaxValue;
        float tz = Mathf.Abs(d.y) > 1e-5f ? half.y / Mathf.Abs(d.y) : float.MaxValue;
        return Centre + d * Mathf.Min(tx, tz);
    }

    private static List<SectorMesh> BuildGround(Land land, out Vector2 heightRange, out int triangles)
    {
        int cols = AngularSegments, rows = Rows.Length;
        var verts = new Vector3[cols * rows];
        float minH = float.MaxValue, maxH = float.MinValue;
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                var d = RayDir(c);
                var p = EdgePoint(d) + d * Rows[r];
                float h = land.Height(p);
                verts[r * cols + c] = new Vector3(p.x, h, p.y);
                if (r > 1) { minH = Mathf.Min(minH, h); maxH = Mathf.Max(maxH, h); }
            }
        heightRange = new Vector2(minH, maxH);

        // Rows outward; within each row the quad strip wraps around (no seam).
        var idx = new List<int>((rows - 1) * cols * 6);
        for (int r = 0; r < rows - 1; r++)
            for (int c = 0; c < cols; c++)
            {
                int c1 = (c + 1) % cols;
                int a = r * cols + c, b = r * cols + c1, a2 = (r + 1) * cols + c, b2 = (r + 1) * cols + c1;
                idx.Add(a); idx.Add(a2); idx.Add(b);
                idx.Add(b); idx.Add(a2); idx.Add(b2);
            }

        // Whole ring first, so normals are continuous across the sector cuts.
        var mesh = new Mesh { name = "Far Lands Ground (whole)", indexFormat = verts.Length > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
        mesh.vertices = verts;
        mesh.SetTriangles(idx, 0);
        mesh.RecalculateNormals();
        // Winding check: normals must point up.
        bool flipWinding = mesh.normals[cols * 5].y < 0f;
        if (flipWinding)
        {
            for (int i = 0; i < idx.Count; i += 3) { int t = idx[i + 1]; idx[i + 1] = idx[i + 2]; idx[i + 2] = t; }
            mesh.SetTriangles(idx, 0);
            mesh.RecalculateNormals();
        }

        // Colours: rgb = albedo multiplier, a = how much of the grass texture shows (rock is flat colour).
        // uv.x = seam: 1 next to the terrain, where the shader reproduces the terrain's own look.
        var normals = mesh.normals;
        var colors = new Color[verts.Length];
        var seamUv = new Vector2[verts.Length];
        var meadowLight = new Color(1.3f, 1.22f, 0.72f);   // sunny, yellow-green patches (like the terrain's flower meadows)
        var meadowDeep = new Color(0.74f, 0.86f, 0.76f);
        var slopes = new Color(0.62f, 0.74f, 0.6f);         // mountain flanks: muted green
        var forestFloor = new Color(0.36f, 0.5f, 0.38f);    // forests read as dark masses even where sprites thin out
        var rock = new Color(0.26f, 0.3f, 0.32f);
        var highRock = new Color(0.36f, 0.39f, 0.43f);
        for (int i = 0; i < verts.Length; i++)
        {
            var p = new Vector2(verts[i].x, verts[i].z);
            float h = verts[i].y, slope = 1f - normals[i].y;
            float forest = land.ForestDensity(p, h, slope);
            float patches = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.4f, 0.62f, land.Noise(p + new Vector2(900f, 300f), 70f, 3)));
            var meadow = Color.Lerp(meadowDeep, meadowLight, patches) * Mathf.Lerp(0.9f, 1.03f, land.Noise(p, 25f, 2));
            meadow = Color.Lerp(meadow, slopes, Mathf.InverseLerp(60f, 180f, h));
            var c = Color.Lerp(meadow, forestFloor, forest);
            c.a = 1f;
            float rockiness = Mathf.Max(Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.32f, 0.62f, slope)),
                                        Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(250f, 360f, h + (land.Noise(p, 120f, 2) - 0.5f) * 70f))) * 0.85f;
            var rockCol = Color.Lerp(rock, highRock, Mathf.InverseLerp(280f, 420f, h));
            rockCol.a = 0.15f;
            c = Color.Lerp(c, rockCol, rockiness);
            // Next to the terrain: plain texture (white multiplier), the shader then matches the terrain exactly.
            float seam = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(SeamStart, SeamEnd, Land.OutDistance(p)));
            colors[i] = Color.Lerp(c, Color.white, seam);
            seamUv[i] = new Vector2(seam, 0f);
        }
        Object.DestroyImmediate(mesh);

        // Cut into sectors (shared edge columns duplicated, with the whole ring's normals).
        var result = new List<SectorMesh>();
        int per = cols / Sectors;
        triangles = 0;
        for (int k = 0; k < Sectors; k++)
        {
            int width = per + 1;
            var sv = new Vector3[rows * width]; var sn = new Vector3[sv.Length]; var sc = new Color[sv.Length]; var su = new Vector2[sv.Length];
            for (int rr = 0; rr < rows; rr++)
                for (int j = 0; j < width; j++)
                {
                    int src = rr * cols + (k * per + j) % cols, dst = rr * width + j;
                    sv[dst] = verts[src]; sn[dst] = normals[src]; sc[dst] = colors[src]; su[dst] = seamUv[src];
                }
            var si = new List<int>((rows - 1) * per * 6);
            for (int rr = 0; rr < rows - 1; rr++)
                for (int j = 0; j < per; j++)
                {
                    int a = rr * width + j, b = a + 1, a2 = a + width, b2 = a2 + 1;
                    if (!flipWinding) { si.Add(a); si.Add(a2); si.Add(b); si.Add(b); si.Add(a2); si.Add(b2); }
                    else { si.Add(a); si.Add(b); si.Add(a2); si.Add(b); si.Add(b2); si.Add(a2); }
                }
            var sm = new Mesh { name = $"Far Lands Ground {k}", indexFormat = IndexFormat.UInt16 };
            sm.vertices = sv; sm.normals = sn; sm.colors = sc; sm.uv = su;
            sm.SetTriangles(si, 0);
            sm.RecalculateBounds();
            triangles += si.Count / 3;
            result.Add(new SectorMesh { mesh = sm, realBounds = sm.bounds });
        }
        return result;
    }

    // ==========================================================================================
    // Forest of tree sprites
    // ==========================================================================================

    private class SpriteBatch
    {
        public readonly List<Vector3> verts = new List<Vector3>();
        public readonly List<Vector2> uv0 = new List<Vector2>(), uv1 = new List<Vector2>();
        public readonly List<Color> cols = new List<Color>();
        public readonly List<int> idx = new List<int>();
        public Bounds bounds;
        public bool any;
    }

    private static List<SectorMesh> BuildForest(Land land, Sprite[] sprites, out int count)
    {
        var rng = new Random(Seed);
        float R() => (float)rng.NextDouble();
        var batches = new SpriteBatch[Sectors];
        for (int k = 0; k < Sectors; k++) batches[k] = new SpriteBatch();
        count = 0;

        // Sample rings outward from the terrain edge, spacing growing with distance.
        float o = 32f;
        while (o < 1500f)
        {
            float spacing = 6.5f + o * 0.026f;
            // Perimeter of the offset square at this distance.
            float perimeter = (SquareMax.x - SquareMin.x) * 2f + (SquareMax.y - SquareMin.y) * 2f + 2f * Mathf.PI * o;
            int n = Mathf.Max(8, Mathf.RoundToInt(perimeter / spacing));
            for (int i = 0; i < n; i++)
            {
                float a = (i + R() * 0.8f) / n * Mathf.PI * 2f;
                var d = new Vector2(Mathf.Sin(a), Mathf.Cos(a));
                var p = EdgePoint(d) + d * (o + (R() - 0.5f) * spacing * 0.9f);
                float h = land.Height(p);
                // Slope from neighbouring heights.
                float step = 4f;
                float hx = land.Height(p + new Vector2(step, 0f)), hz = land.Height(p + new Vector2(0f, step));
                var nrm = new Vector3(h - hx, step, h - hz).normalized;
                float density = land.ForestDensity(p, h, 1f - nrm.y);
                if (R() > density) continue;

                // Tree type: green woods, with blossom and amber groves where the noise says so.
                float grove = land.Noise(p + new Vector2(5000f, 0f), 140f, 2);
                int[] pool = grove > 0.66f ? BlossomCells : grove < 0.27f ? AmberCells : GreenCells;
                if (pool != GreenCells && R() < 0.45f) pool = GreenCells;
                var sp = sprites[pool[rng.Next(pool.Length)]];

                float size = (9f + R() * 6f) * Mathf.Lerp(1f, 2.3f, Mathf.InverseLerp(100f, 1500f, o)); // bigger far away: fewer, still dense
                float scale = size / Mathf.Max(0.1f, sp.half * 2f);
                float half = sp.half * scale, cy = sp.centreY * scale;
                var basePos = new Vector3(p.x, h - 0.6f, p.y);
                float tint = Mathf.Lerp(0.86f, 1.06f, R());
                var col = new Color(tint, tint * Mathf.Lerp(0.97f, 1.03f, R()), tint, 1f);
                bool flip = R() < 0.5f;
                Rect u = sp.uv;
                float uL = flip ? u.xMax : u.xMin, uR = flip ? u.xMin : u.xMax;

                var bt = batches[SectorOf(p)];
                int b = bt.verts.Count;
                for (int k = 0; k < 4; k++) { bt.verts.Add(basePos); bt.cols.Add(col); }
                bt.uv1.Add(new Vector2(-half, cy - half)); bt.uv0.Add(new Vector2(uL, u.yMin));
                bt.uv1.Add(new Vector2(half, cy - half)); bt.uv0.Add(new Vector2(uR, u.yMin));
                bt.uv1.Add(new Vector2(half, cy + half)); bt.uv0.Add(new Vector2(uR, u.yMax));
                bt.uv1.Add(new Vector2(-half, cy + half)); bt.uv0.Add(new Vector2(uL, u.yMax));
                bt.idx.Add(b); bt.idx.Add(b + 2); bt.idx.Add(b + 1);
                bt.idx.Add(b); bt.idx.Add(b + 3); bt.idx.Add(b + 2);
                // Real extent of the camera-facing quad, whichever way it turns.
                var lo = basePos + new Vector3(-half, Mathf.Min(0f, cy - half), -half);
                var hi = basePos + new Vector3(half, cy + half, half);
                if (!bt.any) { bt.bounds = new Bounds(lo, Vector3.zero); bt.any = true; }
                bt.bounds.Encapsulate(lo); bt.bounds.Encapsulate(hi);
                count++;
            }
            o += spacing;
        }

        var result = new List<SectorMesh>();
        for (int k = 0; k < Sectors; k++)
        {
            var bt = batches[k];
            if (!bt.any) continue;
            var mesh = new Mesh { name = $"Far Lands Forest {k}", indexFormat = bt.verts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(bt.verts);
            mesh.SetUVs(0, bt.uv0);
            mesh.SetUVs(1, bt.uv1);
            mesh.SetColors(bt.cols);
            mesh.SetTriangles(bt.idx, 0);
            result.Add(new SectorMesh { mesh = mesh, realBounds = bt.bounds });
        }
        return result;
    }

    // ==========================================================================================
    // Sprite atlas (baked from the real Spring Isles trees)
    // ==========================================================================================

    private static Sprite[] PrepareSprites(StringBuilder report)
    {
        var sprites = new Sprite[SpriteTrees.Length];
        bool bake = !File.Exists(AtlasPath);
        Texture2D atlas = null;
        Color[] atlasPixels = null;
        int aw = AtlasCols * Cell, ah = AtlasRows * Cell;
        if (bake) { atlas = new Texture2D(aw, ah, TextureFormat.RGBA32, false); atlasPixels = new Color[aw * ah]; }

        const int layer = 31;
        var camGo = new GameObject("__FarLandsBakeCamera") { hideFlags = HideFlags.HideAndDontSave };
        var cam = camGo.AddComponent<Camera>();
        cam.enabled = false; cam.orthographic = true; cam.aspect = 1f; cam.clearFlags = CameraClearFlags.SolidColor;
        cam.cullingMask = 1 << layer; cam.nearClipPlane = 0.05f; cam.farClipPlane = 200f; cam.allowHDR = false; cam.allowMSAA = false;
        int rtSize = Cell * Supersample;
        var rt = new RenderTexture(rtSize, rtSize, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var read = new Texture2D(rtSize, rtSize, TextureFormat.RGBA32, false);

        // Front-lit from slightly to the side: the camera looks the way the sun shines.
        var sun = RenderSettings.sun ? RenderSettings.sun : Object.FindObjectsByType<Light>(FindObjectsSortMode.None).FirstOrDefault(l => l.type == LightType.Directional);
        var sunDir = sun ? sun.transform.forward : new Vector3(0.3f, -0.7f, 0.6f);
        var view = Quaternion.Euler(0f, 35f, 0f) * new Vector3(sunDir.x, 0f, sunDir.z).normalized;
        if (view.sqrMagnitude < 0.5f) view = Vector3.forward;

        var stage = new Vector3(-5000f, 0f, -5000f);
        for (int i = 0; i < SpriteTrees.Length; i++)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(TSPrefabs + SpriteTrees[i] + ".prefab");
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            go.hideFlags = HideFlags.DontSave;
            go.transform.position = stage;
            foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
            var lg = go.GetComponent<LODGroup>();
            var rends = lg ? lg.GetLODs()[0].renderers.Where(r => r).ToArray() : go.GetComponentsInChildren<Renderer>();
            if (lg) lg.ForceLOD(0);
            var b = rends[0].bounds; foreach (var r in rends) b.Encapsulate(r.bounds);
            float half = Mathf.Max(b.extents.y, Mathf.Max(b.extents.x, b.extents.z)) * 1.04f;

            int col = i % AtlasCols, row = AtlasRows - 1 - i / AtlasCols;
            sprites[i] = new Sprite
            {
                uv = new Rect((col * Cell + 1f) / aw, (row * Cell + 1f) / ah, (Cell - 2f) / aw, (Cell - 2f) / ah),
                half = half,
                centreY = b.center.y - stage.y,
            };

            if (bake)
            {
                cam.orthographicSize = half;
                cam.transform.SetPositionAndRotation(b.center - view * (half * 2f + 10f), Quaternion.LookRotation(view));
                cam.targetTexture = rt;
                var black = RenderPixels(cam, rt, read, Color.clear);
                var white = RenderPixels(cam, rt, read, Color.white);
                cam.targetTexture = null;

                // Alpha from the black/white difference; colour un-premultiplied; supersampled down.
                var cellPix = new Color[Cell * Cell];
                Color sum = Color.clear; float sumA = 0f;
                for (int y = 0; y < Cell; y++)
                    for (int x = 0; x < Cell; x++)
                    {
                        Color acc = Color.clear; float aAcc = 0f;
                        for (int sy = 0; sy < Supersample; sy++)
                            for (int sx = 0; sx < Supersample; sx++)
                            {
                                int k = (y * Supersample + sy) * rtSize + x * Supersample + sx;
                                var cb = black[k]; var cw = white[k];
                                float a = Mathf.Clamp01(1f - ((cw.r - cb.r) + (cw.g - cb.g) + (cw.b - cb.b)) / 3f);
                                acc += new Color(cb.r, cb.g, cb.b, 0f); aAcc += a;
                            }
                        float n = Supersample * Supersample;
                        float alpha = aAcc / n;
                        var c = alpha > 0.001f ? new Color(acc.r / n / alpha, acc.g / n / alpha, acc.b / n / alpha, alpha) : new Color(0, 0, 0, 0);
                        cellPix[y * Cell + x] = c;
                        if (alpha > 0.5f) { sum += c; sumA += 1f; }
                    }
                // Transparent texels take the sprite's average colour, so mip-maps don't fringe dark.
                var avg = sumA > 0 ? sum / sumA : Color.gray;
                for (int k = 0; k < cellPix.Length; k++) if (cellPix[k].a < 0.5f) cellPix[k] = new Color(avg.r, avg.g, avg.b, cellPix[k].a);
                for (int y = 0; y < Cell; y++)
                    for (int x = 0; x < Cell; x++)
                        atlasPixels[(row * Cell + y) * aw + col * Cell + x] = cellPix[y * Cell + x];
            }
            Object.DestroyImmediate(go);
        }
        Object.DestroyImmediate(camGo);
        rt.Release(); Object.DestroyImmediate(rt); Object.DestroyImmediate(read);

        if (bake)
        {
            atlas.SetPixels(atlasPixels);
            atlas.Apply();
            File.WriteAllBytes(AtlasPath, atlas.EncodeToPNG());
            Object.DestroyImmediate(atlas);
            AssetDatabase.ImportAsset(AtlasPath, ImportAssetOptions.ForceSynchronousImport);
            var imp = (TextureImporter)AssetImporter.GetAtPath(AtlasPath);
            imp.textureType = TextureImporterType.Default;
            imp.sRGBTexture = true;
            imp.alphaIsTransparency = true;
            imp.mipmapEnabled = true;
            imp.mipMapsPreserveCoverage = true;
            imp.alphaTestReferenceValue = 0.5f;
            imp.wrapMode = TextureWrapMode.Clamp;
            imp.maxTextureSize = 1024;
            imp.isReadable = false;
            imp.SaveAndReimport();
            report.AppendLine($"Far Lands: baked {SpriteTrees.Length} tree sprites into {AtlasPath}");
        }
        return sprites;
    }

    private static Color[] RenderPixels(Camera cam, RenderTexture rt, Texture2D read, Color background)
    {
        cam.backgroundColor = background;
        cam.Render();
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        read.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        read.Apply();
        RenderTexture.active = prev;
        return read.GetPixels();
    }
}
