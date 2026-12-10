using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Editor tool that bakes a one-time top-down orthographic image of the Jannah Garden terrain
/// (plus water, paths, and any chosen environment layers) into a Sprite, places it in the scene
/// on the Minimap layer aligned 1:1 with the terrain, and configures the Minimap & Main cameras
/// so the Minimap camera only renders lightweight 2D sprites.
/// </summary>
public class MinimapMapBaker : EditorWindow
{
    private const string MinimapLayerName = "Minimap";
    private const string DefaultOutputPath = "Assets/Minimap/JannahGarden_BakedMap.png";
    private const string DefaultIllustratedPath = "Assets/Minimap/JannahGarden_IllustratedMinimap.png";
    private const string BakedMapObjectName = "Minimap Baked Map";

    private Terrain targetTerrain;
    private int textureResolution = 1024;
    private LayerMask bakeLayers = ~0;
    private float cameraHeightPadding = 120f;
    private float mapSpriteY = 0.5f;
    private int mapSortingOrder = -100;
    private string outputPath = DefaultOutputPath;
    private Color backgroundColor = new Color(0.18f, 0.34f, 0.22f, 1f);

    [MenuItem("Tools/Jannah Garden/Minimap/Bake Terrain Map & Optimize Cameras")]
    public static void OpenWindow()
    {
        var window = GetWindow<MinimapMapBaker>("Minimap Map Baker");
        window.minSize = new Vector2(380f, 360f);
        window.InitializeDefaults();
    }

    [MenuItem("Tools/Jannah Garden/Minimap/Apply Illustrated Minimap")]
    public static void ApplyIllustratedMinimap()
    {
        ApplyTextureAsset(DefaultIllustratedPath, 0.5f, -100);
        OptimizeSceneCameras();
    }

    public static void ApplyTextureAsset(string assetPath, float spriteY = 0.5f, int sortingOrder = -100)
    {
        int minimapLayer = LayerMask.NameToLayer(MinimapLayerName);
        if (minimapLayer < 0)
        {
            Debug.LogError($"[MinimapMapBaker] Layer '{MinimapLayerName}' does not exist in TagManager.");
            return;
        }

        Terrain terrain = Terrain.activeTerrain != null
            ? Terrain.activeTerrain
            : Object.FindFirstObjectByType<Terrain>();
        if (terrain == null || terrain.terrainData == null)
        {
            Debug.LogError("[MinimapMapBaker] No active Terrain found in the scene.");
            return;
        }

        var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
        if (importer == null)
        {
            Debug.LogError($"[MinimapMapBaker] Texture asset not found at '{assetPath}'.");
            return;
        }

        importer.textureType = TextureImporterType.Sprite;
        importer.spriteImportMode = SpriteImportMode.Single;
        importer.spritePixelsPerUnit = 100f;
        importer.mipmapEnabled = true;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.filterMode = FilterMode.Bilinear;
        importer.maxTextureSize = 2048;
        importer.SaveAndReimport();

        Sprite sprite = AssetDatabase.LoadAssetAtPath<Sprite>(assetPath);
        if (sprite == null)
        {
            Debug.LogError($"[MinimapMapBaker] Failed to load sprite at '{assetPath}'.");
            return;
        }

        Vector3 terrainPos = terrain.transform.position;
        Vector3 terrainSize = terrain.terrainData.size;
        Vector3 center = terrainPos + new Vector3(terrainSize.x * 0.5f, 0f, terrainSize.z * 0.5f);
        float maxSide = Mathf.Max(terrainSize.x, terrainSize.z);

        PlaceBakedSpriteInScene(sprite, center, maxSide, minimapLayer, spriteY, sortingOrder);
        Debug.Log($"[MinimapMapBaker] Applied '{assetPath}' to '{BakedMapObjectName}' aligned with terrain (center={center}, size={maxSide}).");
    }

    private void OnEnable()
    {
        InitializeDefaults();
    }

    private void InitializeDefaults()
    {
        if (targetTerrain == null)
        {
            targetTerrain = Terrain.activeTerrain != null
                ? Terrain.activeTerrain
                : Object.FindFirstObjectByType<Terrain>();
        }

        // Default bake layers: everything except UI, Minimap, TreasureBox, QuestionMark
        int mask = ~0;
        mask &= ~(1 << LayerMask.NameToLayer("UI"));
        int minimapLayer = LayerMask.NameToLayer(MinimapLayerName);
        if (minimapLayer >= 0) mask &= ~(1 << minimapLayer);
        int treasureLayer = LayerMask.NameToLayer("TreasureBox");
        if (treasureLayer >= 0) mask &= ~(1 << treasureLayer);
        int questionLayer = LayerMask.NameToLayer("QuestionMark");
        if (questionLayer >= 0) mask &= ~(1 << questionLayer);
        bakeLayers = mask;
    }

    private void OnGUI()
    {
        EditorGUILayout.LabelField("1. Bake Top-Down Terrain Map Sprite", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox(
            "Captures a one-time top-down image of your terrain, water, and environment, saves it as a Sprite, " +
            "and places it in the scene on the 'Minimap' layer aligned 1:1 with the terrain.",
            MessageType.Info);

        targetTerrain = (Terrain)EditorGUILayout.ObjectField("Target Terrain", targetTerrain, typeof(Terrain), true);
        textureResolution = EditorGUILayout.IntPopup(
            "Texture Resolution",
            textureResolution,
            new[] { "512 x 512", "1024 x 1024", "2048 x 2048" },
            new[] { 512, 1024, 2048 });

        bakeLayers = LayerMaskField("Layers to Bake", bakeLayers);
        backgroundColor = EditorGUILayout.ColorField("Background Color", backgroundColor);
        cameraHeightPadding = EditorGUILayout.FloatField("Bake Camera Height", cameraHeightPadding);
        mapSpriteY = EditorGUILayout.FloatField("Map Sprite World Y", mapSpriteY);
        mapSortingOrder = EditorGUILayout.IntField("Map Sorting Order", mapSortingOrder);
        outputPath = EditorGUILayout.TextField("Output PNG Path", outputPath);

        EditorGUILayout.Space(6f);

        using (new EditorGUI.DisabledScope(targetTerrain == null || targetTerrain.terrainData == null))
        {
            if (GUILayout.Button("Bake Map Sprite & Place in Scene", GUILayout.Height(32f)))
            {
                BakeAndPlace();
            }
        }

        EditorGUILayout.Space(14f);
        EditorGUILayout.LabelField("2. Optimize Minimap & Main Cameras", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox(
            "Sets the Minimap Camera to render ONLY the 'Minimap' layer (disabling shadows, post-processing, " +
            "HDR, MSAA, and opaque/depth copies) and hides the 'Minimap' layer from the Main Camera.",
            MessageType.None);

        if (GUILayout.Button("Optimize Scene Cameras", GUILayout.Height(28f)))
        {
            OptimizeSceneCameras();
        }
    }

    private void BakeAndPlace()
    {
        int minimapLayer = LayerMask.NameToLayer(MinimapLayerName);
        if (minimapLayer < 0)
        {
            EditorUtility.DisplayDialog("Missing Layer", $"Layer '{MinimapLayerName}' does not exist in TagManager.", "OK");
            return;
        }

        Vector3 terrainPos = targetTerrain.transform.position;
        Vector3 terrainSize = targetTerrain.terrainData.size;
        Vector3 center = terrainPos + new Vector3(terrainSize.x * 0.5f, 0f, terrainSize.z * 0.5f);
        float maxSide = Mathf.Max(terrainSize.x, terrainSize.z);

        // Create temporary top-down orthographic camera
        var camGo = new GameObject("__TempMinimapBakerCamera");
        camGo.hideFlags = HideFlags.HideAndDontSave;
        Camera cam = camGo.AddComponent<Camera>();
        cam.orthographic = true;
        cam.orthographicSize = maxSide * 0.5f;
        cam.aspect = 1f;
        cam.cullingMask = bakeLayers;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = backgroundColor;
        cam.nearClipPlane = 0.5f;
        cam.farClipPlane = terrainSize.y + cameraHeightPadding * 2f;
        cam.allowHDR = false;
        cam.allowMSAA = false;
        cam.useOcclusionCulling = false;

        camGo.transform.position = new Vector3(center.x, terrainPos.y + terrainSize.y + cameraHeightPadding, center.z);
        camGo.transform.rotation = Quaternion.Euler(90f, 0f, 0f);

        var urpData = camGo.GetComponent<UniversalAdditionalCameraData>();
        if (urpData == null) urpData = camGo.AddComponent<UniversalAdditionalCameraData>();
        urpData.renderShadows = false;
        urpData.renderPostProcessing = false;
        urpData.requiresColorOption = CameraOverrideOption.Off;
        urpData.requiresDepthOption = CameraOverrideOption.Off;

        RenderTexture rt = new RenderTexture(textureResolution, textureResolution, 24, RenderTextureFormat.ARGB32);
        rt.Create();
        cam.targetTexture = rt;

        RenderTexture prevActive = RenderTexture.active;
        try
        {
            cam.Render();
            RenderTexture.active = rt;

            var tex = new Texture2D(textureResolution, textureResolution, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, textureResolution, textureResolution), 0, 0);
            tex.Apply();

            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllBytes(outputPath, tex.EncodeToPNG());
            DestroyImmediate(tex);
        }
        finally
        {
            RenderTexture.active = prevActive;
            cam.targetTexture = null;
            rt.Release();
            DestroyImmediate(rt);
            DestroyImmediate(camGo);
        }

        AssetDatabase.ImportAsset(outputPath, ImportAssetOptions.ForceUpdate);

        // Configure texture importer as a crisp Sprite
        var importer = AssetImporter.GetAtPath(outputPath) as TextureImporter;
        if (importer != null)
        {
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.spritePixelsPerUnit = 100f;
            importer.mipmapEnabled = true;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.filterMode = FilterMode.Bilinear;
            importer.maxTextureSize = textureResolution;
            importer.SaveAndReimport();
        }

        Sprite bakedSprite = AssetDatabase.LoadAssetAtPath<Sprite>(outputPath);
        if (bakedSprite == null)
        {
            Debug.LogError($"[MinimapMapBaker] Failed to load baked sprite at '{outputPath}'.");
            return;
        }

        PlaceBakedSpriteInScene(bakedSprite, center, maxSide, minimapLayer, mapSpriteY, mapSortingOrder);
        Debug.Log($"[MinimapMapBaker] Baked map sprite to '{outputPath}' and placed '{BakedMapObjectName}' in scene.");
    }

    private static void PlaceBakedSpriteInScene(Sprite sprite, Vector3 worldCenter, float worldSize, int minimapLayer, float spriteY, int sortingOrder)
    {
        GameObject mapGo = GameObject.Find(BakedMapObjectName);
        if (mapGo == null)
        {
            mapGo = new GameObject(BakedMapObjectName);
            Undo.RegisterCreatedObjectUndo(mapGo, "Create Minimap Baked Map");
        }
        else
        {
            Undo.RecordObject(mapGo.transform, "Update Minimap Baked Map");
        }

        mapGo.layer = minimapLayer;
        mapGo.transform.position = new Vector3(worldCenter.x, spriteY, worldCenter.z);
        mapGo.transform.rotation = Quaternion.Euler(90f, 0f, 0f);

        SpriteRenderer sr = mapGo.GetComponent<SpriteRenderer>();
        if (sr == null) sr = mapGo.AddComponent<SpriteRenderer>();
        sr.sprite = sprite;
        sr.sortingOrder = sortingOrder;
        sr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        sr.receiveShadows = false;

        // Scale the sprite so its world-space width & height match the terrain bounds 1:1
        Vector2 spriteSize = sprite.bounds.size;
        if (spriteSize.x > 0f && spriteSize.y > 0f)
        {
            mapGo.transform.localScale = new Vector3(worldSize / spriteSize.x, worldSize / spriteSize.y, 1f);
        }

        EditorSceneManager.MarkSceneDirty(mapGo.scene);
        Selection.activeGameObject = mapGo;
    }

    private static void OptimizeSceneCameras()
    {
        int minimapLayer = LayerMask.NameToLayer(MinimapLayerName);
        if (minimapLayer < 0)
        {
            EditorUtility.DisplayDialog("Missing Layer", $"Layer '{MinimapLayerName}' does not exist in TagManager.", "OK");
            return;
        }

        int minimapMask = 1 << minimapLayer;
        int updated = 0;

        MinimapBehaviour minimap = Object.FindFirstObjectByType<MinimapBehaviour>();
        if (minimap != null && minimap.MinimapCamera != null)
        {
            Camera cam = minimap.MinimapCamera;
            Undo.RecordObject(cam, "Optimize Minimap Camera");
            cam.cullingMask = minimapMask;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            cam.useOcclusionCulling = false;

            var urp = cam.GetComponent<UniversalAdditionalCameraData>();
            if (urp != null)
            {
                Undo.RecordObject(urp, "Optimize Minimap Camera URP Data");
                urp.renderShadows = false;
                urp.renderPostProcessing = false;
                urp.requiresColorOption = CameraOverrideOption.Off;
                urp.requiresDepthOption = CameraOverrideOption.Off;
            }

            EditorUtility.SetDirty(cam);
            updated++;
        }

        Camera mainCam = Camera.main;
        if (mainCam != null)
        {
            Undo.RecordObject(mainCam, "Exclude Minimap Layer from Main Camera");
            mainCam.cullingMask &= ~minimapMask;
            EditorUtility.SetDirty(mainCam);
            updated++;
        }

        if (updated > 0)
        {
            EditorSceneManager.MarkAllScenesDirty();
            Debug.Log($"[MinimapMapBaker] Optimized {updated} camera(s): Minimap camera now renders ONLY '{MinimapLayerName}' layer; Main camera excludes it.");
        }
        else
        {
            Debug.LogWarning("[MinimapMapBaker] Could not find MinimapBehaviour or Main Camera in the active scene.");
        }
    }

    private static LayerMask LayerMaskField(string label, LayerMask selected)
    {
        string[] layers = new string[32];
        for (int i = 0; i < 32; i++)
        {
            layers[i] = LayerMask.LayerToName(i);
        }
        return EditorGUILayout.MaskField(label, selected, layers);
    }
}
