using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// <summary>
/// Builds "Spring Isles Mobile", a mobile-ready version of the ToonScapes Spring Isles demo
/// (Demo_Scene_Day): the same floating isles, gardens, gazebos, waterfalls, sky and lighting, re-packaged
/// so a phone can run it.
///
/// What it changes compared with the demo (which has about 63k renderers, about 6.8M LOD0 triangles on
/// Island_1 alone, 4 Unity terrains and ~2 GB of textures in the editor):
///  * All static scenery (cliffs, rocks, trees, bamboo, bushes, plants, flowers, buildings) is baked into
///    one InstancedSceneryData asset and drawn by InstancedSceneryRenderer with GPU instancing. Meshes
///    stay shared, so memory does not grow. Cells cull by frustum and by distance per object size, and
///    each cell picks LOD0 / LOD1 / LOD-last.
///  * Colliders are kept on collider-only GameObjects, so the player still walks on everything.
///  * Unity Terrains become plain meshes with a baked albedo map on the pack's toon Surface shader.
///    The pack's terrain shader also goes over the 16-sampler limit (it renders magenta on D3D and on many
///    mobile GPUs), so this removes a real bug as well as the cost.
///  * Fog-card particles (full-screen transparent overdraw), the animated fish and the occlusion area are
///    left out. The realtime reflection probes (they re-render the whole scene on load) become baked ones.
///  * Android texture overrides (Tools > ... > Apply Android Texture Limits): the 4K atlases go to 2K,
///    the uncompressed 2K skybox cubemaps go to compressed 1K, and normals and masks are capped.
///
/// Tools > Environment > Spring Isles Mobile > Build Scene regenerates the scene and its assets in
/// Assets/Art/Spring Isles Mobile. The demo scene is only read, never modified.
/// </summary>
public static class SpringIslesMobileBuilder
{
    private const string DemoPath = "Assets/Packs and Plugins/ToonScapes/Spring Isles/Demo/Demo_Scene_Day.unity";
    private const string ScenePath = "Assets/Scenes/Spring Isles Mobile.unity";
    private const string Dir = "Assets/Art/Spring Isles Mobile";
    private const string TerrainDir = Dir + "/Terrain";
    private const string DataPath = Dir + "/SpringIslesMobile_Scenery.asset";
    private const string LightingPath = Dir + "/SpringIslesMobile_Lighting.lighting";
    private const string PackDir = "Assets/Packs and Plugins/ToonScapes";
    private const string SurfaceTemplateMaterial = PackDir + "/Spring Isles/Models/Materials/TSI_Atlas_1A.mat";

    private static readonly string[] SceneryRoots = { "Island_1", "Island_2", "Background_Cliffs" };
    private static readonly string[] DroppedParticlePrefixes = { "TSI_Fog_" };
    private static readonly string[] DroppedCategories = { "Fish" };

    private const int TerrainGrid = 129;     // vertices per side of a converted terrain (513 heightmap / 4)
    private const int TerrainTexture = 1024; // baked albedo resolution

    public static string LastReport = "";

    // ==========================================================================================
    // Entry points
    // ==========================================================================================

    [MenuItem("Tools/Environment/Spring Isles Mobile/Build Scene")]
    public static void Build()
    {
        var report = new StringBuilder();
        var t0 = System.DateTime.Now;

        Scene demo = OpenDemo(out bool openedDemo);
        EnsureFolder(Dir);
        EnsureFolder(TerrainDir);

        // Read the demo's environment settings while it is the active scene.
        SceneManager.SetActiveScene(demo);
        var env = EnvSettings.Capture();

        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
        SceneManager.SetActiveScene(scene);
        env.Apply();

        // --- Settings: sun, wind, camera -----------------------------------------------------------
        var settings = new GameObject("Settings").transform;
        var sun = CloneInto(Find(demo, "Settings/Directional Light"), settings);
        CloneInto(Find(demo, "Settings/WindManager"), settings);
        RenderSettings.sun = sun ? sun.GetComponent<Light>() : null;
        var cam = CloneInto(Find(demo, "Camera"), null);
        if (cam) cam.name = "Camera";

        // The demo's reflection probes are realtime and re-render the whole scene when it loads (too
        // expensive on a phone). Here they are baked 128px probes: no runtime cost, and the water and
        // toon materials still reflect the green isles and not just the pale sky.
        int probes = 0;
        foreach (var probeGroup in new[] { "Settings/Reflection Probes_1", "Settings/Reflection Probes_2" })
        {
            var g = CloneInto(Find(demo, probeGroup), settings);
            if (!g) continue;
            foreach (var p in g.GetComponentsInChildren<ReflectionProbe>(true))
            {
                p.mode = ReflectionProbeMode.Baked;
                p.resolution = 128;
                p.hdr = true;
                p.timeSlicingMode = ReflectionProbeTimeSlicingMode.NoTimeSlicing;
                probes++;
            }
        }

        // --- Terrains -> meshes ----------------------------------------------------------------------
        var terrainRoot = new GameObject("Terrain").transform;
        int terrainTris = 0;
        foreach (var rootName in SceneryRoots)
        {
            var root = Find(demo, rootName);
            if (!root) continue;
            foreach (var t in root.GetComponentsInChildren<Terrain>(false))
                terrainTris += ConvertTerrain(t, terrainRoot);
        }
        report.AppendLine($"Terrains: converted to meshes, {terrainTris:N0} triangles total, {TerrainTexture}px baked albedo each");

        // --- Scenery -> instancing data; water, effects and colliders as GameObjects ---------------
        var collect = new InstancedSceneryBaker.Collector();
        var waterRoot = new GameObject("Water").transform;
        var fxRoot = new GameObject("Effects").transform;
        var colliderRoot = new GameObject("Colliders").transform;
        int colliderObjects = 0, droppedParticles = 0;

        foreach (var rootName in SceneryRoots)
        {
            var root = Find(demo, rootName);
            if (!root) continue;
            var islandColliders = new GameObject(rootName).transform;
            islandColliders.SetParent(colliderRoot, false);

            // Background_Cliffs has its objects directly under the root; the islands have categories.
            var categories = root.GetComponentsInChildren<LODGroup>(false).Any(l => l.transform.parent == root)
                ? new List<Transform> { root }
                : root.Cast<Transform>().ToList();

            foreach (var cat in categories)
            {
                if (!cat.gameObject.activeInHierarchy) continue;
                if (cat.GetComponent<Terrain>()) continue;
                if (DroppedCategories.Contains(cat.name)) continue;
                if (cat.name == "Water")
                {
                    var w = CloneInto(cat, waterRoot);
                    w.name = rootName + " Water";
                    continue;
                }

                collect.AddHierarchy(cat);

                var catColliders = new GameObject(cat == root ? "Objects" : cat.name).transform;
                catColliders.SetParent(islandColliders, false);
                colliderObjects += InstancedSceneryBaker.CopyColliders(cat, catColliders);

                foreach (var ps in cat.GetComponentsInChildren<ParticleSystem>(false))
                {
                    if (ps.transform.parent && ps.transform.parent.GetComponentInParent<ParticleSystem>()) continue;
                    CloneInto(ps.transform, fxRoot);
                }
            }
        }

        var particles = Find(demo, "Particles");
        if (particles)
        {
            var p = CloneInto(particles, fxRoot);
            p.name = "Atmosphere";
            foreach (Transform c in p.Cast<Transform>().ToList())
                if (DroppedParticlePrefixes.Any(pre => c.name.StartsWith(pre))) { Object.DestroyImmediate(c.gameObject); droppedParticles++; }
        }
        var background = Find(demo, "Background");
        if (background) CloneInto(background, null).name = "Background";

        // Sun shafts point at the sun: re-target them at this scene's light (not the demo's).
        foreach (var fx in fxRoot.GetComponentsInChildren<ToonScapes.tools.SunFacingFX>(true))
            fx.sunLight = RenderSettings.sun;

        var data = collect.BuildData(DataPath);
        var sceneryGo = new GameObject("Scenery (GPU Instanced)");
        var renderer = sceneryGo.AddComponent<InstancedSceneryRenderer>();
        renderer.data = data;
        renderer.Load();

        report.AppendLine($"Scenery: {collect.SourceObjects:N0} source objects / {collect.SourceRenderers:N0} renderers -> " +
                          $"{data.batches.Length:N0} mesh+material batches, {data.cells.Length:N0} cells in {data.sectors.Length} sectors, {data.matrixCount:N0} instances");
        report.AppendLine($"Scenery data asset: {new FileInfo(DataPath).Length / 1024:N0} KB on disk");
        report.AppendLine($"Colliders: {colliderObjects:N0} collider-only GameObjects");
        report.AppendLine($"Reflection probes: {probes} (realtime -> baked 128px)");
        report.AppendLine($"Dropped: {droppedParticles} fog particle systems, fish, occlusion area");

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);

        // Reopen the new scene on its own (the demo is closed unsaved; nothing in it was changed), so the
        // environment bake below only touches the new scene.
        scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        BakeEnvironmentLighting();
        EditorSceneManager.SaveScene(scene, ScenePath);

        report.AppendLine($"Saved {ScenePath} in {(System.DateTime.Now - t0).TotalSeconds:F1}s");
        LastReport = report.ToString();
        Debug.Log("[Spring Isles Mobile] Build done\n" + LastReport);
    }

    [MenuItem("Tools/Environment/Spring Isles Mobile/Apply Android Texture Limits")]
    public static void ApplyAndroidTextureLimits()
    {
        var sb = new StringBuilder();
        var guids = AssetDatabase.FindAssets("t:Texture", new[] { PackDir });
        AssetDatabase.StartAssetEditing();
        int changed = 0;
        try
        {
            foreach (var g in guids)
            {
                var path = AssetDatabase.GUIDToAssetPath(g);
                // Note: "Terrain Textures" are NOT terrain-only: the rock/cliff Stone materials use the stone, grass
                // and earth ones as triplanar surface/overlay maps, so they are capped like everything else.
                var ti = AssetImporter.GetAtPath(path) as TextureImporter;
                if (ti == null) continue;
                string name = Path.GetFileNameWithoutExtension(path);

                int max;
                if (name.StartsWith("TSI_Skybox_")) max = name.Contains("Noise") ? 256 : 1024;
                else if (name.Contains("Atlas_Vegetation_1A") || name == "TSI_Atlas_1A") max = 2048;
                else if (ti.textureType == TextureImporterType.NormalMap) max = path.Contains("/Background/") ? 512 : 1024;
                else if (name.EndsWith("1E")) max = 512;
                else if (name.StartsWith("TS_Noise")) max = 512;
                else max = 1024;

                // Toon ramps are 128x4 lighting gradients: block compression bands them, and raw they are 2 KB.
                bool ramp = name.Contains("Toon_Ramp");
                var s = ti.GetPlatformTextureSettings("Android");
                var want = new TextureImporterPlatformSettings
                {
                    name = "Android",
                    overridden = true,
                    maxTextureSize = ramp ? 256 : Mathf.Min(max, s.overridden ? s.maxTextureSize : 8192),
                    format = ramp ? TextureImporterFormat.RGBA32 : TextureImporterFormat.ASTC_6x6,
                    compressionQuality = 50,
                    resizeAlgorithm = TextureResizeAlgorithm.Mitchell,
                    textureCompression = TextureImporterCompression.Compressed,
                };
                if (s.overridden && s.maxTextureSize == want.maxTextureSize && s.format == want.format) continue;
                ti.SetPlatformTextureSettings(want);
                ti.SaveAndReimport();
                changed++;
                sb.AppendLine($"{name}: Android {want.maxTextureSize} {want.format}");
            }
        }
        finally { AssetDatabase.StopAssetEditing(); }
        LastReport = $"Android texture limits: {changed} textures changed\n" + sb;
        Debug.Log("[Spring Isles Mobile] " + LastReport);
    }

    // ==========================================================================================
    // Terrain -> mesh + baked albedo
    // ==========================================================================================

    private static int ConvertTerrain(Terrain t, Transform parent)
    {
        var td = t.terrainData;
        string id = t.name;
        int hr = td.heightmapResolution;
        int step = Mathf.Max(1, (hr - 1) / (TerrainGrid - 1));
        int g = (hr - 1) / step + 1;
        Vector3 size = td.size;
        float[,] heights = td.GetHeights(0, 0, hr, hr);
        bool[,] solid = td.GetHoles(0, 0, hr - 1, hr - 1); // true = surface present

        var verts = new Vector3[g * g];
        var normals = new Vector3[g * g];
        var uvs = new Vector2[g * g];
        for (int z = 0; z < g; z++)
            for (int x = 0; x < g; x++)
            {
                int hx = x * step, hz = z * step;
                float u = hx / (float)(hr - 1), v = hz / (float)(hr - 1);
                int i = z * g + x;
                verts[i] = new Vector3(u * size.x, heights[hz, hx] * size.y, v * size.z);
                normals[i] = td.GetInterpolatedNormal(u, v);
                uvs[i] = new Vector2(u, v);
            }

        var tris = new List<int>((g - 1) * (g - 1) * 6);
        for (int z = 0; z < g - 1; z++)
            for (int x = 0; x < g - 1; x++)
            {
                int cx = Mathf.Min(hr - 2, x * step + step / 2), cz = Mathf.Min(hr - 2, z * step + step / 2);
                if (!solid[cz, cx]) continue;
                int a = z * g + x, b = a + 1, c = a + g, d = c + 1;
                tris.Add(a); tris.Add(c); tris.Add(b);
                tris.Add(b); tris.Add(c); tris.Add(d);
            }

        var mesh = new UnityEngine.Mesh { name = id + "_Mesh" };
        mesh.indexFormat = verts.Length > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        mesh.vertices = verts;
        mesh.normals = normals;
        mesh.uv = uvs;
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateTangents();
        mesh.RecalculateBounds();
        string meshPath = $"{TerrainDir}/{id}_Mesh.asset";
        AssetDatabase.DeleteAsset(meshPath);
        AssetDatabase.CreateAsset(mesh, meshPath);

        var albedo = BakeTerrainAlbedo(td, $"{TerrainDir}/{id}_Albedo.png");
        var mat = TerrainMaterial(t.materialTemplate, albedo, $"{TerrainDir}/{id}.mat");

        var go = new GameObject(id);
        go.transform.SetParent(parent, false);
        go.transform.SetPositionAndRotation(t.transform.position, Quaternion.identity);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = t.shadowCastingMode;
        mr.receiveShadows = true;
        mr.lightProbeUsage = LightProbeUsage.Off;
        go.AddComponent<MeshCollider>().sharedMesh = mesh;
        go.layer = t.gameObject.layer;
        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic);
        return tris.Count / 3;
    }

    private class LayerPixels
    {
        public Color[] px;
        public int w, h;
        public Vector2 tileSize, tileOffset;
        public Color tint;

        public Color Sample(float u, float v)
        {
            u = (u - Mathf.Floor(u)) * w - 0.5f;
            v = (v - Mathf.Floor(v)) * h - 0.5f;
            int x0 = Mathf.FloorToInt(u), y0 = Mathf.FloorToInt(v);
            float fx = u - x0, fy = v - y0;
            int x1 = ((x0 + 1) % w + w) % w, y1 = ((y0 + 1) % h + h) % h;
            x0 = (x0 % w + w) % w; y0 = (y0 % h + h) % h;
            Color a = px[y0 * w + x0], b = px[y0 * w + x1], c = px[y1 * w + x0], d = px[y1 * w + x1];
            return Color.Lerp(Color.Lerp(a, b, fx), Color.Lerp(c, d, fx), fy);
        }
    }

    private static Texture2D BakeTerrainAlbedo(TerrainData td, string path)
    {
        int W = TerrainTexture, H = TerrainTexture;
        var size = td.size;
        var layers = td.terrainLayers;
        int aw = td.alphamapWidth, ah = td.alphamapHeight;
        float[,,] alpha = td.GetAlphamaps(0, 0, aw, ah);
        int L = Mathf.Min(layers.Length, alpha.GetLength(2));

        // Read each layer at about twice the output texel density; reading more would only alias.
        var lp = new LayerPixels[L];
        float outPerMetre = W / size.x;
        for (int l = 0; l < L; l++)
        {
            var layer = layers[l];
            int want = Mathf.ClosestPowerOfTwo(Mathf.CeilToInt(outPerMetre * layer.tileSize.x * 2f));
            want = Mathf.Clamp(want, 16, 2048);
            var tex = layer.diffuseTexture;
            lp[l] = new LayerPixels
            {
                tileSize = layer.tileSize,
                tileOffset = layer.tileOffset,
                tint = (Color)layer.diffuseRemapMax,
            };
            if (tex) ReadDownsampled(tex, want, out lp[l].px, out lp[l].w, out lp[l].h);
            else { lp[l].px = new[] { Color.gray }; lp[l].w = lp[l].h = 1; }
        }

        var outPx = new Color32[W * H];
        for (int py = 0; py < H; py++)
        {
            float v = (py + 0.5f) / H;
            float ay = v * ah - 0.5f;
            int ay0 = Mathf.Clamp(Mathf.FloorToInt(ay), 0, ah - 1), ay1 = Mathf.Min(ay0 + 1, ah - 1);
            float fy = Mathf.Clamp01(ay - ay0);
            for (int px = 0; px < W; px++)
            {
                float u = (px + 0.5f) / W;
                float ax = u * aw - 0.5f;
                int ax0 = Mathf.Clamp(Mathf.FloorToInt(ax), 0, aw - 1), ax1 = Mathf.Min(ax0 + 1, aw - 1);
                float fx = Mathf.Clamp01(ax - ax0);
                float wx = u * size.x, wz = v * size.z;
                Color acc = Color.black;
                float wsum = 0f;
                for (int l = 0; l < L; l++)
                {
                    float w = Mathf.Lerp(Mathf.Lerp(alpha[ay0, ax0, l], alpha[ay0, ax1, l], fx),
                                         Mathf.Lerp(alpha[ay1, ax0, l], alpha[ay1, ax1, l], fx), fy);
                    if (w <= 0.001f) continue;
                    var lay = lp[l];
                    var c = lay.Sample((wx + lay.tileOffset.x) / lay.tileSize.x, (wz + lay.tileOffset.y) / lay.tileSize.y);
                    acc += c * lay.tint * w;
                    wsum += w;
                }
                if (wsum > 0f) acc /= wsum;
                acc.a = 1f;
                outPx[py * W + px] = acc;
            }
        }

        var outTex = new Texture2D(W, H, TextureFormat.RGB24, false);
        outTex.SetPixels32(outPx);
        outTex.Apply();
        File.WriteAllBytes(path, outTex.EncodeToPNG());
        Object.DestroyImmediate(outTex);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);

        var ti = (TextureImporter)AssetImporter.GetAtPath(path);
        ti.textureType = TextureImporterType.Default;
        ti.sRGBTexture = true;
        ti.mipmapEnabled = true;
        ti.wrapMode = TextureWrapMode.Clamp;
        ti.anisoLevel = 2;
        ti.maxTextureSize = TerrainTexture;
        ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings
        {
            name = "Android", overridden = true, maxTextureSize = TerrainTexture,
            format = TextureImporterFormat.ASTC_6x6, compressionQuality = 50,
        });
        ti.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    /// <summary>Reads any (non-readable) texture through the GPU and box-downsamples it on the CPU.</summary>
    private static void ReadDownsampled(Texture src, int maxSize, out Color[] px, out int w, out int h)
    {
        w = src.width; h = src.height;
        var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var prev = RenderTexture.active;
        Graphics.Blit(src, rt);
        RenderTexture.active = rt;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, false);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        tex.Apply();
        RenderTexture.active = prev;
        RenderTexture.ReleaseTemporary(rt);
        px = tex.GetPixels();
        Object.DestroyImmediate(tex);

        while (w > maxSize || h > maxSize)
        {
            int nw = Mathf.Max(1, w / 2), nh = Mathf.Max(1, h / 2);
            var n = new Color[nw * nh];
            for (int y = 0; y < nh; y++)
                for (int x = 0; x < nw; x++)
                {
                    int x0 = x * 2, y0 = y * 2, x1 = Mathf.Min(x0 + 1, w - 1), y1 = Mathf.Min(y0 + 1, h - 1);
                    n[y * nw + x] = (px[y0 * w + x0] + px[y0 * w + x1] + px[y1 * w + x0] + px[y1 * w + x1]) * 0.25f;
                }
            px = n; w = nw; h = nh;
        }
    }

    private static Material TerrainMaterial(Material terrainMat, Texture2D albedo, string path)
    {
        var template = AssetDatabase.LoadAssetAtPath<Material>(SurfaceTemplateMaterial);
        var mat = template ? new Material(template) : new Material(Shader.Find("ToonScapes/URP/Surface"));
        mat.name = Path.GetFileNameWithoutExtension(path);
        mat.SetTexture("_MainTexture", albedo);
        mat.SetTexture("_NormalMap", null);
        mat.SetTexture("_EmissionMap", null);
        mat.SetFloat("_EnableEmission", 0f);
        mat.DisableKeyword("_ENABLEEMISSION_ON");
        if (terrainMat)
        {
            void CopyF(string from, string to) { if (terrainMat.HasProperty(from) && mat.HasProperty(to)) mat.SetFloat(to, terrainMat.GetFloat(from)); }
            void CopyC(string from, string to) { if (terrainMat.HasProperty(from) && mat.HasProperty(to)) mat.SetColor(to, terrainMat.GetColor(from)); }
            if (terrainMat.HasProperty("_TextureRamp3") && terrainMat.GetTexture("_TextureRamp3"))
                mat.SetTexture("_TextureRamp", terrainMat.GetTexture("_TextureRamp3"));
            CopyF("_RampScale", "_RampScale");
            CopyF("_RampOffset", "_RampOffset");
            CopyC("_SpecularColor", "_SpecularColor");
            CopyF("_SpecularIntensity1", "_SpecularIntensity");
            CopyF("_Smoothness", "_Smoothness");
            CopyF("_SecondarySpecularIntensity", "_SecondarySpecularIntensity");
            CopyF("_SecondarySpecularSize", "_SecondarySpecularSize");
            CopyF("_SecondarySmoothness", "_SecondarySmoothness");
            CopyF("_Occlusion1", "_Occlusion");
            CopyF("_AdditionalLightInfluence", "_AdditionalLightInfluence");
            CopyF("_AdditionalLightFalloff", "_AdditionalLightFalloff");
        }
        mat.enableInstancing = false;
        AssetDatabase.DeleteAsset(path);
        AssetDatabase.CreateAsset(mat, path);
        return mat;
    }

    // ==========================================================================================
    // Lighting / environment
    // ==========================================================================================

    private class EnvSettings
    {
        public Material skybox;
        public AmbientMode ambientMode;
        public Color ambientSky, ambientEquator, ambientGround, ambientLight;
        public float ambientIntensity, reflectionIntensity;
        public bool fog;
        public FogMode fogMode;
        public Color fogColor;
        public float fogDensity, fogStart, fogEnd;
        public DefaultReflectionMode reflectionMode;
        public Color subtractiveShadowColor;

        public static EnvSettings Capture() => new EnvSettings
        {
            skybox = RenderSettings.skybox,
            ambientMode = RenderSettings.ambientMode,
            ambientSky = RenderSettings.ambientSkyColor,
            ambientEquator = RenderSettings.ambientEquatorColor,
            ambientGround = RenderSettings.ambientGroundColor,
            ambientLight = RenderSettings.ambientLight,
            ambientIntensity = RenderSettings.ambientIntensity,
            reflectionIntensity = RenderSettings.reflectionIntensity,
            fog = RenderSettings.fog,
            fogMode = RenderSettings.fogMode,
            fogColor = RenderSettings.fogColor,
            fogDensity = RenderSettings.fogDensity,
            fogStart = RenderSettings.fogStartDistance,
            fogEnd = RenderSettings.fogEndDistance,
            reflectionMode = RenderSettings.defaultReflectionMode,
            subtractiveShadowColor = RenderSettings.subtractiveShadowColor,
        };

        public void Apply()
        {
            RenderSettings.skybox = skybox;
            RenderSettings.ambientMode = ambientMode;
            RenderSettings.ambientSkyColor = ambientSky;
            RenderSettings.ambientEquatorColor = ambientEquator;
            RenderSettings.ambientGroundColor = ambientGround;
            RenderSettings.ambientLight = ambientLight;
            RenderSettings.ambientIntensity = ambientIntensity;
            RenderSettings.reflectionIntensity = reflectionIntensity;
            RenderSettings.fog = fog;
            RenderSettings.fogMode = fogMode;
            RenderSettings.fogColor = fogColor;
            RenderSettings.fogDensity = fogDensity;
            RenderSettings.fogStartDistance = fogStart;
            RenderSettings.fogEndDistance = fogEnd;
            RenderSettings.defaultReflectionMode = reflectionMode;
            RenderSettings.subtractiveShadowColor = subtractiveShadowColor;
        }
    }

    /// <summary>No lightmaps: only the ambient probe and the skybox reflection cubemap get baked.</summary>
    private static void BakeEnvironmentLighting()
    {
        var ls = AssetDatabase.LoadAssetAtPath<LightingSettings>(LightingPath);
        if (ls == null)
        {
            ls = new LightingSettings { name = "SpringIslesMobile_Lighting" };
            AssetDatabase.CreateAsset(ls, LightingPath);
        }
        ls.bakedGI = false;
        ls.realtimeGI = false;
        EditorUtility.SetDirty(ls);
        Lightmapping.lightingSettings = ls;
        Lightmapping.Bake();
    }

    // ==========================================================================================
    // Helpers
    // ==========================================================================================

    private static Scene OpenDemo(out bool openedHere)
    {
        // Rebuilding while the generated scene is open: swap it for the demo (it is regenerated anyway).
        for (int i = 0; i < SceneManager.sceneCount; i++)
            if (SceneManager.GetSceneAt(i).path == ScenePath)
            {
                openedHere = true;
                return EditorSceneManager.OpenScene(DemoPath, OpenSceneMode.Single);
            }
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            var s = SceneManager.GetSceneAt(i);
            if (s.path == DemoPath && s.isLoaded) { openedHere = false; return s; }
        }
        openedHere = true;
        return EditorSceneManager.OpenScene(DemoPath, OpenSceneMode.Additive);
    }

    private static Transform Find(Scene scene, string path)
    {
        var parts = path.Split(new[] { '/' }, 2);
        var root = scene.GetRootGameObjects().FirstOrDefault(g => g.name == parts[0]);
        if (!root) return null;
        return parts.Length == 1 ? root.transform : root.transform.Find(parts[1]);
    }

    private static Transform CloneInto(Transform src, Transform parent)
    {
        if (!src) return null;
        var go = Object.Instantiate(src.gameObject, src.position, src.rotation);
        go.name = src.name;
        if (parent) go.transform.SetParent(parent, true);
        go.transform.localScale = parent ? src.lossyScale : src.localScale;
        return go.transform;
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        var parent = Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }
}
