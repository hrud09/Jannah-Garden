using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.AddressableAssets;

/// <summary>
/// Turns the Islamic girih metal fence (3D Assets/UnityExport fence) into a shop item.
///
/// <para>Fixes the texture imports the export shipped with (everything came in as sRGB colour), builds
/// two OmniShade materials (so the selection outline and the ghost's greyscale work like every other
/// shop item), remaps the FBX materials onto them, and builds two prefabs: the placeable 1.5 m section
/// — a <see cref="PlaceableItem"/> + <see cref="FenceSegment"/> root with the model as a child, shifted so
/// the pivot sits at the centre of the span — and the end cap <see cref="FenceNetwork"/> puts on open
/// ends. Then it renders the card icon, registers the section in the remote Addressables group and adds
/// or updates the Noor Coin entry in the shop database. Safe to re-run: the item is matched by id.</para>
///
/// <para>The model, as Unity imports it, has its post at the pivot and the panel running along -X (the
/// export's +X, mirrored by the FBX axis conversion). Shifted +0.75 m, the post lands at local +0.75 —
/// the <see cref="FenceSegment.PostEnd"/> — and the open end at -0.75.</para>
/// </summary>
public static class FenceShopItemBuilder
{
    public const string ItemId = "fence_islamic_section";

    private const string ShopPrefabPath = "Assets/Prefabs/UI/In-Game Shop.prefab";
    private const string SourceFolder = "Assets/3D Assets/UnityExport fence/UnityExport";
    private const string TextureFolder = SourceFolder + "/Textures";
    private const string MaterialFolder = SourceFolder + "/Materials";
    private const string PrefabFolder = "Assets/Prefabs/Shop Items/Architecture";
    private const string IconFolder = "Assets/2D Assets/UI/Shop Fence Icons";

    private const string SectionFbx = SourceFolder + "/SM_IslamicFence_Section.fbx";
    private const string EndPostFbx = SourceFolder + "/SM_IslamicFence_EndPost.fbx";
    private const string PanelFbx = SourceFolder + "/SM_IslamicFence_PanelOnly.fbx";

    private const string SectionPrefabPath = PrefabFolder + "/Islamic_Fence_Section.prefab";
    private const string CapPrefabPath = PrefabFolder + "/Islamic_Fence_End_Cap.prefab";

    private const float HalfLength = 0.75f;
    private const int Price = 50;

    private const string ItemName = "Girih Garden Fence";
    private const string ItemDescription =
        "A 1.5 m section of wrought girih lattice. Sections join up post to post as you place them, " +
        "straight on or round a corner, and a closing post caps every open end.";

    [MenuItem("Jannah/Shop/Build Fence Shop Item")]
    public static void Build()
    {
        Shader shader = Shader.Find("OmniShade/Standard URP");
        if (shader == null)
        {
            Debug.LogError("[FenceShop] OmniShade/Standard URP not found.");
            return;
        }

        EnsureFolder(MaterialFolder);
        EnsureFolder(PrefabFolder);
        EnsureFolder(IconFolder);

        FixTextureImports();

        Material body = BuildMaterial(shader, "M_IslamicFence", cutout: false,
            "T_IslamicFence_Albedo", "T_IslamicFence_Normal", "T_IslamicFence_MetallicSmoothness");
        Material card = BuildMaterial(shader, "M_IslamicFence_LODCard", cutout: true,
            "T_IslamicFence_LODCard_AlbedoAlpha", "T_IslamicFence_LODCard_Normal", "T_IslamicFence_LODCard_MetallicSmoothness");

        foreach (string fbx in new[] { SectionFbx, EndPostFbx, PanelFbx }) RemapMaterials(fbx, body, card);

        GameObject cap = BuildCapPrefab();
        GameObject section = BuildSectionPrefab(cap);
        if (section == null) return;

        Sprite icon = AnimalShopItemBuilder.RenderIcon(section, "Islamic_Fence_Section", IconFolder, 200f);

        AddressableAssetSettings settings = AddressableAssetSettingsDefaultObject.Settings;
        AddressableAssetGroup group = settings != null ? AddressableItemAuthoring.GetOrCreateRemoteGroup(settings) : null;
        if (group == null) Debug.LogWarning("[FenceShop] No Addressables settings — the prefab will not be registered.");

        ShopItemsData database = LoadDatabase();
        if (database == null) return;

        ShopItemCategoryGroup architecture = database.categories.FirstOrDefault(g => g.category == ShopItemCategory.Architecture);
        if (architecture == null)
        {
            architecture = new ShopItemCategoryGroup { category = ShopItemCategory.Architecture };
            database.categories.Add(architecture);
        }

        ShopItemData item = null;
        foreach (ShopItemCategoryGroup g in database.categories)
        {
            ShopItemData existing = g.items.FirstOrDefault(i => i != null && i.itemID == ItemId);
            if (existing == null) continue;
            if (g != architecture)
            {
                g.items.Remove(existing);
                architecture.items.Add(existing);
            }
            item = existing;
            break;
        }
        if (item == null)
        {
            item = new ShopItemData { itemID = ItemId };
            architecture.items.Add(item);
        }

        // The cheapest thing in the tab, so it leads it.
        int minSort = architecture.items.Where(i => i != null && i != item).Select(i => i.sortOrder).DefaultIfEmpty(0).Min();

        item.itemName = ItemName;
        item.itemDescription = ItemDescription;
        item.itemIcon = icon;
        item.acquisitionType = ShopAcquisitionType.NoorCoins;
        item.noorCoinCost = Price;
        item.noorCoinReward = 0;
        item.isDailyOffer = false;
        item.itemCategory = ShopItemCategory.Architecture;
        item.itemTier = ShopItemTier.Tier1;
        item.sortOrder = minSort - 1;
        item.requiredXPLevel = 1;
        item.placementTimerDuration = 0f;
        // 18 cells = 1.5 m along the run; 2 cells thick so the centre line sits on a grid line and every
        // joint lands on a lattice corner (see FenceSegment).
        item.gridFootprintOverride = new Vector2Int(18, 2);
        item.footprintScale = 1f;
        item.alignToTerrain = false;
        if (group != null)
        {
            if (item.itemPrefabRef == null) item.itemPrefabRef = new AssetReferenceGameObject(string.Empty);
            AddressableItemAuthoring.AssignPrefab(item.itemPrefabRef, section, settings, group);
        }
        item.itemPlacementModelPrefabRef = new AssetReferenceGameObject(string.Empty);

        EditorUtility.SetDirty(database);
        if (settings != null) EditorUtility.SetDirty(settings);
        AssetDatabase.SaveAssets();

        ShopCategoryTabBuilder.RefreshShopItemList();

        Debug.Log($"[FenceShop] Built '{ItemName}' ({ItemId}) for {Price} Noor → {SectionPrefabPath}");
    }

    // ---------------------------------------------------------------------------------------------
    // Textures & materials
    // ---------------------------------------------------------------------------------------------

    private static void FixTextureImports()
    {
        Configure("T_IslamicFence_Albedo", srgb: true, normal: false, alpha: false, maxSize: 1024);
        Configure("T_IslamicFence_Normal", srgb: false, normal: true, alpha: false, maxSize: 1024);
        Configure("T_IslamicFence_MetallicSmoothness", srgb: false, normal: false, alpha: false, maxSize: 1024);
        Configure("T_IslamicFence_AO", srgb: false, normal: false, alpha: false, maxSize: 512);
        Configure("T_IslamicFence_LODCard_AlbedoAlpha", srgb: true, normal: false, alpha: true, maxSize: 512);
        Configure("T_IslamicFence_LODCard_Normal", srgb: false, normal: true, alpha: false, maxSize: 512);
        Configure("T_IslamicFence_LODCard_MetallicSmoothness", srgb: false, normal: false, alpha: false, maxSize: 512);
    }

    private static void Configure(string name, bool srgb, bool normal, bool alpha, int maxSize)
    {
        string path = $"{TextureFolder}/{name}.png";
        var importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer == null)
        {
            Debug.LogWarning($"[FenceShop] Missing texture {path}");
            return;
        }

        importer.textureType = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
        importer.sRGBTexture = srgb;
        importer.alphaIsTransparency = alpha;
        importer.alphaSource = alpha ? TextureImporterAlphaSource.FromInput : importer.alphaSource;
        importer.mipmapEnabled = true;
        importer.maxTextureSize = maxSize;
        importer.SaveAndReimport();
    }

    private static Material BuildMaterial(Shader shader, string name, bool cutout, string albedo, string normal, string spec)
    {
        string path = $"{MaterialFolder}/{name}.mat";
        Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(shader) { name = name };
            AssetDatabase.CreateAsset(mat, path);
        }
        mat.shader = shader;

        mat.SetTexture("_MainTex", LoadTexture(albedo));
        mat.SetTexture("_NormalTex", LoadTexture(normal));
        // R = metallic, A = smoothness: OmniShade reads .r as specular strength and .a as tightness,
        // which is close enough for polished metal.
        mat.SetTexture("_SpecularTex", LoadTexture(spec));
        mat.SetFloat("_Specular", 1f);
        mat.SetFloat("_SpecularBrightness", 0.8f);
        mat.SetFloat("_SpecularSmoothness", 0.6f);
        mat.SetColor("_SpecularColor", new Color(1f, 0.93f, 0.78f));

        mat.SetFloat("_IgnoreMainTexAlpha", cutout ? 0f : 1f);
        mat.SetFloat("_Cutout", cutout ? 1f : 0f);
        mat.SetFloat("_CutoutCutoff", 0.5f);
        mat.SetFloat("_Preset", cutout ? 4f : 0f);
        mat.SetFloat("_Outline", 0f);
        mat.SetColor("_Emissive", new Color(0f, 0f, 0f, 0f));
        mat.renderQueue = cutout ? (int)UnityEngine.Rendering.RenderQueue.AlphaTest : -1;
        mat.enableInstancing = true;

        JannahGardenMaterialGenerator.SyncKeywords(mat);
        EditorUtility.SetDirty(mat);
        return mat;
    }

    private static Texture2D LoadTexture(string name) =>
        AssetDatabase.LoadAssetAtPath<Texture2D>($"{TextureFolder}/{name}.png");

    private static void RemapMaterials(string fbxPath, Material body, Material card)
    {
        var importer = AssetImporter.GetAtPath(fbxPath) as ModelImporter;
        if (importer == null) return;

        importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "M_IslamicFence"), body);
        importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "M_IslamicFence_LODCard"), card);
        importer.importAnimation = false;
        importer.importCameras = false;
        importer.importLights = false;
        importer.SaveAndReimport();
    }

    // ---------------------------------------------------------------------------------------------
    // Prefabs
    // ---------------------------------------------------------------------------------------------

    private static GameObject BuildCapPrefab()
    {
        GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(EndPostFbx);
        var root = new GameObject("Islamic_Fence_End_Cap");
        try
        {
            var gfx = (GameObject)PrefabUtility.InstantiatePrefab(model, root.transform);
            gfx.name = "GFX";
            gfx.transform.localPosition = Vector3.zero;
            gfx.transform.localRotation = Quaternion.identity;
            SetLods(gfx, 0.25f, 0.02f);
            return PrefabUtility.SaveAsPrefabAsset(root, CapPrefabPath);
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    private static GameObject BuildSectionPrefab(GameObject cap)
    {
        GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(SectionFbx);
        if (model == null)
        {
            Debug.LogError($"[FenceShop] Could not load {SectionFbx}");
            return null;
        }

        var root = new GameObject("Islamic_Fence_Section");
        try
        {
            var gfx = (GameObject)PrefabUtility.InstantiatePrefab(model, root.transform);
            gfx.name = "GFX";
            gfx.transform.localPosition = new Vector3(HalfLength, 0f, 0f);
            gfx.transform.localRotation = Quaternion.identity;
            SetLods(gfx, 0.30f, 0.12f, 0.02f);

            // One solid box along the run: the player bumps into it and can aim at it to move or store it.
            var box = root.AddComponent<BoxCollider>();
            box.center = new Vector3(0f, 0.5f, 0f);
            box.size = new Vector3(HalfLength * 2f, 1f, 0.08f);

            PlaceableItem placeable = root.AddComponent<PlaceableItem>();
            placeable.itemGFX = gfx.transform;
            placeable.alignGfxToGround = false; // Placement already stands the run on its lowest ground.
            placeable.isBuilding = false;
            placeable.isTree = false;
            placeable.prefabName = "Islamic_Fence_Section";

            FenceSegment segment = root.AddComponent<FenceSegment>();
            segment.halfLength = HalfLength;
            segment.endCapPrefab = cap;

            return PrefabUtility.SaveAsPrefabAsset(root, SectionPrefabPath);
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    /// <summary>Sets the screen-height transitions of the model's imported LODGroup.</summary>
    private static void SetLods(GameObject gfx, params float[] heights)
    {
        LODGroup group = gfx.GetComponent<LODGroup>();
        if (group == null) return;

        LOD[] lods = group.GetLODs();
        for (int i = 0; i < lods.Length && i < heights.Length; i++) lods[i].screenRelativeTransitionHeight = heights[i];
        group.SetLODs(lods);
        group.RecalculateBounds();
    }

    // ---------------------------------------------------------------------------------------------

    private static ShopItemsData LoadDatabase()
    {
        GameObject root = PrefabUtility.LoadPrefabContents(ShopPrefabPath);
        if (root == null)
        {
            Debug.LogError($"[FenceShop] Could not open \"{ShopPrefabPath}\".");
            return null;
        }
        try
        {
            var manager = root.GetComponentInChildren<InGameShopManager>(true);
            if (manager == null || manager.shopItemsDatabase == null)
            {
                Debug.LogError("[FenceShop] The shop prefab has no InGameShopManager with a shopItemsDatabase.");
                return null;
            }
            return manager.shopItemsDatabase;
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }
}
