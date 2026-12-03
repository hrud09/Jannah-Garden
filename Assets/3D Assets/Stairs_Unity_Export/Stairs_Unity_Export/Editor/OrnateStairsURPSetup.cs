#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// One-click Unity URP setup for SM_OrnateStairs.
/// Drop the entire Stairs_Unity_Export folder into Assets/, then run:
///   Tools -> Ornate Stairs -> Setup URP Materials & Prefab
/// </summary>
public static class OrnateStairsURPSetup
{
    [MenuItem("Tools/Ornate Stairs/Setup URP Materials & Prefab")]
    public static void Setup()
    {
        // Locate this script's parent folder (Stairs_Unity_Export) dynamically inside Assets/
        string[] guids = AssetDatabase.FindAssets("SM_OrnateStairs t:Model");
        string heroFbxPath = null;
        foreach (string g in guids)
        {
            string p = AssetDatabase.GUIDToAssetPath(g);
            if (Path.GetFileName(p) == "SM_OrnateStairs.fbx")
            {
                heroFbxPath = p;
                break;
            }
        }

        if (string.IsNullOrEmpty(heroFbxPath))
        {
            EditorUtility.DisplayDialog("Ornate Stairs Setup",
                "Could not find SM_OrnateStairs.fbx in Assets/. Make sure the Stairs_Unity_Export folder is inside Assets/.",
                "OK");
            return;
        }

        string rootDir = Path.GetDirectoryName(heroFbxPath).Replace("\\", "/");
        string texDir = rootDir + "/Textures";
        string matDir = rootDir + "/Materials";
        if (!AssetDatabase.IsValidFolder(matDir))
            AssetDatabase.CreateFolder(rootDir, "Materials");

        // 1. Configure Texture Import Settings accurately for Unity URP
        ConfigureTexture(texDir + "/T_Stair_Opaque_Albedo.png", isNormal: false, isSrgb: true, hasAlpha: false);
        ConfigureTexture(texDir + "/T_Stair_Opaque_Normal.png", isNormal: true, isSrgb: false, hasAlpha: false);
        ConfigureTexture(texDir + "/T_Stair_Opaque_MetallicSmoothness.png", isNormal: false, isSrgb: false, hasAlpha: true);
        ConfigureTexture(texDir + "/T_Stair_Opaque_AO.png", isNormal: false, isSrgb: false, hasAlpha: false);

        ConfigureTexture(texDir + "/T_Stair_Cutout_AlbedoAlpha.png", isNormal: false, isSrgb: true, hasAlpha: true, alphaIsTransparency: true);
        ConfigureTexture(texDir + "/T_Stair_Cutout_Normal.png", isNormal: true, isSrgb: false, hasAlpha: false);
        ConfigureTexture(texDir + "/T_Stair_Cutout_MetallicSmoothness.png", isNormal: false, isSrgb: false, hasAlpha: true);
        ConfigureTexture(texDir + "/T_Stair_Cutout_AO.png", isNormal: false, isSrgb: false, hasAlpha: false);

        ConfigureTexture(texDir + "/T_Stair_Glass_AlbedoAlpha.png", isNormal: false, isSrgb: true, hasAlpha: true, alphaIsTransparency: true);
        ConfigureTexture(texDir + "/T_Stair_Glass_Normal.png", isNormal: true, isSrgb: false, hasAlpha: false);
        ConfigureTexture(texDir + "/T_Stair_Glass_MetallicSmoothness.png", isNormal: false, isSrgb: false, hasAlpha: true);

        AssetDatabase.Refresh();

        Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
        if (urpLit == null)
        {
            EditorUtility.DisplayDialog("Ornate Stairs Setup",
                "Shader 'Universal Render Pipeline/Lit' not found. Please ensure URP is installed in this project.",
                "OK");
            return;
        }

        // 2. Build the 3 URP Lit Materials
        Material matOpaque = CreateOrUpdateURPLit(
            matDir + "/M_Stair_Opaque.mat", urpLit,
            albedoPath: texDir + "/T_Stair_Opaque_Albedo.png",
            normalPath: texDir + "/T_Stair_Opaque_Normal.png",
            msPath: texDir + "/T_Stair_Opaque_MetallicSmoothness.png",
            aoPath: texDir + "/T_Stair_Opaque_AO.png",
            mode: SurfaceMode.Opaque, occlusionStrength: 0.75f);

        Material matCutout = CreateOrUpdateURPLit(
            matDir + "/M_Stair_GoldFiligree_Cutout.mat", urpLit,
            albedoPath: texDir + "/T_Stair_Cutout_AlbedoAlpha.png",
            normalPath: texDir + "/T_Stair_Cutout_Normal.png",
            msPath: texDir + "/T_Stair_Cutout_MetallicSmoothness.png",
            aoPath: texDir + "/T_Stair_Cutout_AO.png",
            mode: SurfaceMode.CutoutDoubleSided, occlusionStrength: 0.65f);

        Material matGlass = CreateOrUpdateURPLit(
            matDir + "/M_Stair_LanternGlass.mat", urpLit,
            albedoPath: texDir + "/T_Stair_Glass_AlbedoAlpha.png",
            normalPath: texDir + "/T_Stair_Glass_Normal.png",
            msPath: texDir + "/T_Stair_Glass_MetallicSmoothness.png",
            aoPath: null,
            mode: SurfaceMode.TransparentDoubleSided, occlusionStrength: 0f);

        // 3. Configure FBX Model Importer & Remap Materials
        var heroImporter = AssetImporter.GetAtPath(heroFbxPath) as ModelImporter;
        if (heroImporter != null)
        {
            heroImporter.importNormals = ModelImporterNormals.Import;
            heroImporter.importTangents = ModelImporterTangents.Import;
            heroImporter.generateSecondaryUV = false; // Pre-authored non-overlapping UV2 (UVMap_Lightmap)
            heroImporter.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
            heroImporter.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "M_Stair_Opaque"), matOpaque);
            heroImporter.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "M_Stair_GoldFiligree_Cutout"), matCutout);
            heroImporter.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "M_Stair_LanternGlass"), matGlass);
            heroImporter.SaveAndReimport();
        }

        // 4. Build Ready-to-Use Prefab with Simplified Smooth Ramp MeshCollider
        string colFbxPath = rootDir + "/SM_OrnateStairs_Collider.fbx";
        Mesh colliderMesh = AssetDatabase.LoadAssetAtPath<Mesh>(colFbxPath);
        GameObject heroModel = AssetDatabase.LoadAssetAtPath<GameObject>(heroFbxPath);

        if (heroModel != null)
        {
            GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(heroModel);
            instance.name = "PF_OrnateStairs";
            if (colliderMesh != null)
            {
                MeshCollider mc = instance.GetComponent<MeshCollider>();
                if (mc == null) mc = instance.AddComponent<MeshCollider>();
                mc.sharedMesh = colliderMesh;
                mc.convex = false;
            }

            string prefabPath = rootDir + "/PF_OrnateStairs.prefab";
            PrefabUtility.SaveAsPrefabAsset(instance, prefabPath);
            Object.DestroyImmediate(instance);
            Debug.Log("[OrnateStairsURPSetup] Created URP materials and prefab at: " + prefabPath);
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        EditorUtility.DisplayDialog("Ornate Stairs Setup Complete",
            "Configured 11 URP textures, created 3 URP/Lit materials, remapped SM_OrnateStairs.fbx, and built PF_OrnateStairs.prefab with the simplified stair ramp collider!",
            "Awesome!");
    }

    private enum SurfaceMode { Opaque, CutoutDoubleSided, TransparentDoubleSided }

    private static void ConfigureTexture(string path, bool isNormal, bool isSrgb, bool hasAlpha, bool alphaIsTransparency = false)
    {
        var ti = AssetImporter.GetAtPath(path) as TextureImporter;
        if (ti == null) return;
        ti.textureType = isNormal ? TextureImporterType.NormalMap : TextureImporterType.Default;
        ti.sRGBTexture = isSrgb;
        ti.mipmapEnabled = true;
        ti.anisoLevel = 4;
        ti.alphaSource = hasAlpha ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None;
        ti.alphaIsTransparency = alphaIsTransparency;
        ti.maxTextureSize = 2048;
        ti.SaveAndReimport();
    }

    private static Material CreateOrUpdateURPLit(
        string matPath, Shader shader,
        string albedoPath, string normalPath, string msPath, string aoPath,
        SurfaceMode mode, float occlusionStrength)
    {
        Material mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
        if (mat == null)
        {
            mat = new Material(shader);
            AssetDatabase.CreateAsset(mat, matPath);
        }
        else
        {
            mat.shader = shader;
        }

        mat.SetColor("_BaseColor", Color.white);
        mat.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(albedoPath));

        Texture2D nrm = AssetDatabase.LoadAssetAtPath<Texture2D>(normalPath);
        if (nrm != null)
        {
            mat.SetTexture("_BumpMap", nrm);
            mat.SetFloat("_BumpScale", 1.0f);
            mat.EnableKeyword("_NORMALMAP");
        }

        Texture2D ms = AssetDatabase.LoadAssetAtPath<Texture2D>(msPath);
        if (ms != null)
        {
            mat.SetTexture("_MetallicGlossMap", ms);
            mat.SetFloat("_Metallic", 1.0f);
            mat.SetFloat("_Smoothness", 1.0f);
            mat.SetFloat("_SmoothnessTextureChannel", 0f); // Metallic Alpha
            mat.EnableKeyword("_METALLICSPECGLOSSMAP");
        }

        if (!string.IsNullOrEmpty(aoPath))
        {
            Texture2D ao = AssetDatabase.LoadAssetAtPath<Texture2D>(aoPath);
            if (ao != null)
            {
                mat.SetTexture("_OcclusionMap", ao);
                mat.SetFloat("_OcclusionStrength", occlusionStrength);
                mat.EnableKeyword("_OCCLUSIONMAP");
            }
        }

        if (mode == SurfaceMode.Opaque)
        {
            mat.SetFloat("_Surface", 0f);
            mat.SetFloat("_AlphaClip", 0f);
            mat.SetFloat("_Cull", 2f); // Back
            mat.SetFloat("_ZWrite", 1f);
            mat.SetFloat("_SrcBlend", (float)BlendMode.One);
            mat.SetFloat("_DstBlend", (float)BlendMode.Zero);
            mat.DisableKeyword("_ALPHATEST_ON");
            mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.SetOverrideTag("RenderType", "Opaque");
            mat.renderQueue = (int)RenderQueue.Geometry;
        }
        else if (mode == SurfaceMode.CutoutDoubleSided)
        {
            mat.SetFloat("_Surface", 0f);
            mat.SetFloat("_AlphaClip", 1f);
            mat.SetFloat("_Cutoff", 0.45f);
            mat.SetFloat("_Cull", 0f); // Both (Double-Sided)
            mat.SetFloat("_ZWrite", 1f);
            mat.SetFloat("_SrcBlend", (float)BlendMode.One);
            mat.SetFloat("_DstBlend", (float)BlendMode.Zero);
            mat.EnableKeyword("_ALPHATEST_ON");
            mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.SetOverrideTag("RenderType", "TransparentCutout");
            mat.renderQueue = (int)RenderQueue.AlphaTest;
        }
        else if (mode == SurfaceMode.TransparentDoubleSided)
        {
            mat.SetFloat("_Surface", 1f);
            mat.SetFloat("_Blend", 0f); // Alpha
            mat.SetFloat("_AlphaClip", 0f);
            mat.SetFloat("_Cull", 0f); // Both
            mat.SetFloat("_ZWrite", 0f);
            mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            mat.DisableKeyword("_ALPHATEST_ON");
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.SetOverrideTag("RenderType", "Transparent");
            mat.renderQueue = (int)RenderQueue.Transparent;
        }

        EditorUtility.SetDirty(mat);
        return mat;
    }
}
#endif
