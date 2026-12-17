using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Jannah > Environment > Set Up Pond Fish: puts animated fish in the lake of the open scene.
///
/// From the five rigged fish in Assets/3D Assets/Unity_Export_Fish it
/// <list type="number">
/// <item>sets their import settings for mobile (generic rig with optimised hierarchy, looping swim clip,
/// no imported materials, no read/write; ASTC textures);</item>
/// <item>makes two materials on Jannah/Environment/Pond Fish (goldfish, and one shared by the four tropical
/// fish), a one-state animator controller per species and a prefab per species;</item>
/// <item>(re)builds Environment/Water/Pond Fish: a <see cref="PondFishSchool"/> with the fish under it,
/// dropped at random swimmable spots in the lake.</item>
/// </list>
/// Running it again rebuilds everything in place. The materials are referenced from the scene, which keeps
/// the fish shader in the player build.
/// </summary>
public static class PondFishSetup
{
    private const string SourceFolder = "Assets/3D Assets/Unity_Export_Fish/Unity_Export_Fish";
    private const string MaterialFolder = "Assets/Materials/Pond Fish";
    private const string PrefabFolder = "Assets/Prefabs/Pond Fish";
    private const string ShaderName = "Jannah/Environment/Pond Fish";
    private const string LakeShaderName = "Jannah/Environment/Lake Water";
    // Main camera renders it, minimap camera does not: no fish blobs on the top-down map.
    private const string FishLayerName = "Culling Layer";
    private const int FishLayerFallback = 18;
    // Turn applied to each model under its prefab root so the head points along the root's forward.
    private const float ModelYaw = 180f;

    private struct Species
    {
        public string file;
        public bool goldfish;
        public int count;
        public Species(string file, bool goldfish, int count) { this.file = file; this.goldfish = goldfish; this.count = count; }
    }

    private static readonly Species[] AllSpecies =
    {
        new Species("Goldfish", true, 18),
        new Species("Clownfish", false, 9),
        new Species("Blue_Tang", false, 9),
        new Species("Moorish_Idol", false, 6),
        new Species("Yellow_Tang", false, 6),
    };

    [MenuItem("Jannah/Environment/Set Up Pond Fish")]
    public static void SetUp()
    {
        Renderer lake = FindLake();
        if (lake == null)
        {
            Debug.LogError("[Pond Fish] No renderer with the Lake Water shader in the open scene.");
            return;
        }
        float waterLevel = lake.bounds.center.y;

        EnsureFolder(MaterialFolder);
        EnsureFolder(PrefabFolder);

        ConfigureTexture($"{SourceFolder}/Textures/Goldfish BaseColor.png");
        ConfigureTexture($"{SourceFolder}/Textures/Tropical Fish Atlas.png");
        Material gold = GetOrCreateMaterial("Goldfish", $"{SourceFolder}/Textures/Goldfish BaseColor.png", waterLevel);
        Material tropical = GetOrCreateMaterial("Tropical Fish", $"{SourceFolder}/Textures/Tropical Fish Atlas.png", waterLevel);
        if (gold == null || tropical == null) return;

        var prefabs = new Dictionary<string, GameObject>();
        foreach (Species s in AllSpecies)
        {
            string fbx = $"{SourceFolder}/{s.file}.fbx";
            ConfigureModel(fbx);
            GameObject prefab = BuildPrefab(s, fbx, s.goldfish ? gold : tropical);
            if (prefab == null) return;
            prefabs[s.file] = prefab;
        }

        PlaceInScene(lake, prefabs);
        AssetDatabase.SaveAssets();
    }

    // ---------------------------------------------------------------------------------------------
    // Import settings
    // ---------------------------------------------------------------------------------------------

    private static void ConfigureModel(string path)
    {
        var mi = AssetImporter.GetAtPath(path) as ModelImporter;
        if (mi == null)
        {
            Debug.LogError($"[Pond Fish] Not a model: {path}");
            return;
        }

        mi.globalScale = 1f;
        mi.useFileUnits = true;
        mi.bakeAxisConversion = true;
        mi.isReadable = false;
        mi.meshCompression = ModelImporterMeshCompression.Medium;
        mi.importBlendShapes = false;
        mi.importCameras = false;
        mi.importLights = false;
        mi.importVisibility = false;
        mi.materialImportMode = ModelImporterMaterialImportMode.None;

        mi.animationType = ModelImporterAnimationType.Generic;
        mi.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
        mi.skinWeights = ModelImporterSkinWeights.Standard;
        mi.optimizeGameObjects = true;

        mi.importAnimation = true;
        mi.animationCompression = ModelImporterAnimationCompression.Optimal;
        ModelImporterClipAnimation[] clips = mi.clipAnimations;
        if (clips == null || clips.Length == 0) clips = mi.defaultClipAnimations;
        foreach (ModelImporterClipAnimation c in clips)
        {
            c.loopTime = true;
            c.loopPose = false; // the clips already loop exactly
        }
        mi.clipAnimations = clips;

        mi.SaveAndReimport();
    }

    private static void ConfigureTexture(string path)
    {
        var ti = AssetImporter.GetAtPath(path) as TextureImporter;
        if (ti == null)
        {
            Debug.LogError($"[Pond Fish] Not a texture: {path}");
            return;
        }

        ti.textureType = TextureImporterType.Default;
        ti.sRGBTexture = true;
        ti.mipmapEnabled = true;
        ti.maxTextureSize = 1024;
        foreach (string platform in new[] { "Android", "iPhone" })
        {
            TextureImporterPlatformSettings p = ti.GetPlatformTextureSettings(platform);
            p.overridden = true;
            p.maxTextureSize = 512;
            p.format = TextureImporterFormat.ASTC_6x6;
            ti.SetPlatformTextureSettings(p);
        }
        ti.SaveAndReimport();
    }

    // ---------------------------------------------------------------------------------------------
    // Assets
    // ---------------------------------------------------------------------------------------------

    private static Material GetOrCreateMaterial(string name, string texturePath, float waterLevel)
    {
        string path = $"{MaterialFolder}/{name}.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        Shader shader = Shader.Find(ShaderName);
        if (shader == null)
        {
            Debug.LogError($"[Pond Fish] Shader '{ShaderName}' not found — did it compile?");
            return null;
        }

        if (mat == null)
        {
            mat = new Material(shader) { name = name };
            AssetDatabase.CreateAsset(mat, path);
        }
        else if (mat.shader != shader)
        {
            mat.shader = shader;
        }

        mat.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath));
        mat.SetFloat("_WaterLevel", waterLevel);
        EditorUtility.SetDirty(mat);
        return mat;
    }

    private static GameObject BuildPrefab(Species s, string fbxPath, Material material)
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
        AnimationClip clip = AssetDatabase.LoadAllAssetRepresentationsAtPath(fbxPath)
            .OfType<AnimationClip>()
            .FirstOrDefault(c => !c.name.StartsWith("__preview__"));
        if (model == null || clip == null)
        {
            Debug.LogError($"[Pond Fish] {fbxPath}: model or swim clip missing.");
            return null;
        }

        // One-state controller: the swim loop.
        string controllerPath = $"{PrefabFolder}/{s.file} Swim.controller";
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
        if (controller == null) controller = AnimatorController.CreateAnimatorControllerAtPath(controllerPath);
        AnimatorStateMachine sm = controller.layers[0].stateMachine;
        foreach (ChildAnimatorState st in sm.states) sm.RemoveState(st.state);
        AnimatorState swim = sm.AddState("Swim");
        swim.motion = clip;
        sm.defaultState = swim;
        EditorUtility.SetDirty(controller);

        int layer = LayerMask.NameToLayer(FishLayerName);
        if (layer < 0) layer = FishLayerFallback;

        // The models face -Z once imported, so they sit under an empty root turned to face +Z: the
        // school moves the root along its forward, and the fish swims head first.
        var root = new GameObject(s.file.Replace('_', ' '));
        var modelGo = (GameObject)PrefabUtility.InstantiatePrefab(model);
        modelGo.transform.SetParent(root.transform, false);
        modelGo.transform.localRotation = Quaternion.Euler(0f, ModelYaw, 0f);
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;

        Animator animator = modelGo.GetComponent<Animator>();
        if (animator == null) animator = modelGo.AddComponent<Animator>();
        animator.runtimeAnimatorController = controller;
        animator.applyRootMotion = false;
        animator.cullingMode = AnimatorCullingMode.CullCompletely;

        foreach (SkinnedMeshRenderer r in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            r.sharedMaterial = material;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            r.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            r.skinnedMotionVectors = false;
            r.updateWhenOffscreen = false;
        }

        string prefabPath = $"{PrefabFolder}/{root.name}.prefab";
        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
        Object.DestroyImmediate(root);
        return prefab;
    }

    // ---------------------------------------------------------------------------------------------
    // Scene
    // ---------------------------------------------------------------------------------------------

    private static void PlaceInScene(Renderer lake, Dictionary<string, GameObject> prefabs)
    {
        GameObject parentGo = GameObject.Find("Environment/Water");
        Transform parent = parentGo != null ? parentGo.transform : lake.transform.parent;

        PondFishSchool school = Object.FindFirstObjectByType<PondFishSchool>(FindObjectsInactive.Include);
        if (school == null)
        {
            var go = new GameObject("Pond Fish");
            go.transform.SetParent(parent, false);
            Undo.RegisterCreatedObjectUndo(go, "Add Pond Fish");
            school = go.AddComponent<PondFishSchool>();
        }
        Undo.RecordObject(school, "Wire Pond Fish");
        school.lakeSurface = lake;
        school.gameObject.layer = LayerMask.NameToLayer(FishLayerName) >= 0 ? LayerMask.NameToLayer(FishLayerName) : FishLayerFallback;

        for (int i = school.transform.childCount - 1; i >= 0; i--)
            Undo.DestroyObjectImmediate(school.transform.GetChild(i).gameObject);

        Terrain terrain = Terrain.activeTerrain;
        Bounds b = lake.bounds;
        float surface = b.center.y;
        float minWater = school.depthRange.y + school.floorClearance;
        var rng = new System.Random(1927);
        int placed = 0;

        foreach (Species s in AllSpecies)
        {
            for (int n = 0; n < s.count; n++)
            {
                if (!TryPoint(rng, b, school.edgeMargin, terrain, surface, minWater, out Vector3 p))
                {
                    Debug.LogWarning($"[Pond Fish] Could not find deep enough water for a {s.file}.");
                    continue;
                }
                float depth = Mathf.Lerp(school.depthRange.x, school.depthRange.y, (float)rng.NextDouble());
                p.y = surface - depth;

                var fish = (GameObject)PrefabUtility.InstantiatePrefab(prefabs[s.file], school.transform);
                fish.name = $"{prefabs[s.file].name} {n + 1}";
                fish.transform.SetPositionAndRotation(p, Quaternion.Euler(0f, (float)rng.NextDouble() * 360f, 0f));
                Undo.RegisterCreatedObjectUndo(fish, "Add Pond Fish");
                placed++;
            }
        }

        EditorUtility.SetDirty(school);
        EditorSceneManager.MarkSceneDirty(school.gameObject.scene);
        Debug.Log($"[Pond Fish] {placed} fish placed under '{school.name}' in lake '{lake.name}' (water level {surface:0.00}).");
    }

    private static bool TryPoint(System.Random rng, Bounds b, float margin, Terrain terrain, float surface,
        float minWater, out Vector3 point)
    {
        for (int i = 0; i < 200; i++)
        {
            float x = Mathf.Lerp(b.min.x + margin, b.max.x - margin, (float)rng.NextDouble());
            float z = Mathf.Lerp(b.min.z + margin, b.max.z - margin, (float)rng.NextDouble());
            var p = new Vector3(x, surface, z);
            float ground = terrain != null ? terrain.SampleHeight(p) + terrain.transform.position.y : float.NegativeInfinity;
            if (surface - ground < minWater) continue;
            point = p;
            return true;
        }
        point = default;
        return false;
    }

    private static Renderer FindLake()
    {
        foreach (Renderer r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            Material m = r.sharedMaterial;
            if (m != null && m.shader != null && m.shader.name == LakeShaderName) return r;
        }
        return null;
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        int slash = path.LastIndexOf('/');
        AssetDatabase.CreateFolder(path.Substring(0, slash), path.Substring(slash + 1));
    }
}
