using System;
using System.Collections.Generic;
using System.Linq;
using HorseAsset.Editor;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AddressableAssets;

/// <summary>Creates the horse shop item and three ambient jungle rabbits from the supplied FBX assets.</summary>
public static class JungleAnimalsSetup
{
    private const string ScenePath = "Assets/Scenes/Jannah Garden.unity";
    private const string HorseBase = "Assets/3D Assets/Horse animated/Unity_Export/Horse";
    private const string HorseSource = HorseBase + "/Prefabs/Horse_Default.prefab";
    private const string HorseController = HorseBase + "/Animation/Horse.controller";
    private const string HorsePrefab = "Assets/Prefabs/Shop Animals/Horse.prefab";
    private const string RabbitBase = "Assets/3D Assets/Rabbit_Animated/Rabbit_Animated";
    private const string RabbitModel = RabbitBase + "/Rabbit.fbx";
    private const string RabbitPrefab = "Assets/Prefabs/Jungle Rabbit.prefab";
    private const string RabbitController = RabbitBase + "/Rabbit.controller";
    private const string RabbitMaterial = RabbitBase + "/Rabbit.mat";

    [MenuItem("Jannah/Animals/Install Horse and Jungle Rabbits")]
    public static void Install()
    {
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);

        HorseSetup.Build();
        ConfigureHorseController();
        GameObject horse = BuildHorsePrefab();
        Sprite horseIcon = AnimalShopItemBuilder.RenderIcon(horse, "Horse");
        AddHorseShopItem(horse, horseIcon);

        GameObject rabbit = BuildRabbitPrefab();
        PlaceRabbits(rabbit);

        RideFeatures features = UnityEngine.Object.FindFirstObjectByType<RideFeatures>(FindObjectsInactive.Include);
        if (features == null) throw new InvalidOperationException("Ride Features was not found in Jannah Garden.");
        features.horseIcon = horseIcon;
        EditorUtility.SetDirty(features);

        EditorSceneManager.MarkSceneDirty(features.gameObject.scene);
        EditorSceneManager.SaveOpenScenes();
        AssetDatabase.SaveAssets();
        Debug.Log("[JungleAnimalsSetup] Installed the horse shop item and three jungle rabbits.");
    }

    [MenuItem("Jannah/Animals/Check Animal References")]
    public static void CheckReferences()
    {
        AnimatorController rabbitController = AssetDatabase.LoadAssetAtPath<AnimatorController>(RabbitController);
        GameObject rabbitPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(RabbitPrefab);
        Animator prefabAnimator = rabbitPrefab != null ? rabbitPrefab.GetComponent<Animator>() : null;
        JungleRabbit[] rabbits = UnityEngine.Object.FindObjectsByType<JungleRabbit>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        Debug.Log($"[JungleAnimalsSetup] Rabbit controller asset: {rabbitController}; prefab controller: " +
                  $"{(prefabAnimator != null ? prefabAnimator.runtimeAnimatorController : null)}; " +
                  $"scene rabbits: {rabbits.Length}; scene controllers: " +
                  string.Join(", ", rabbits.Select(r => r.GetComponent<Animator>()?.runtimeAnimatorController?.name ?? "null")));
    }

    private static void ConfigureHorseController()
    {
        AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(HorseController);
        if (controller == null) throw new InvalidOperationException("HorseSetup did not create Horse.controller.");

        AnimationClip[] clips = AssetDatabase.LoadAllAssetsAtPath(HorseBase + "/Models/Horse_Rigged.fbx")
            .OfType<AnimationClip>().Where(c => !c.name.StartsWith("__preview__")).ToArray();
        AnimationClip Clip(string name) => clips.FirstOrDefault(c => c.name == name)
            ?? throw new InvalidOperationException("Horse animation missing: " + name);

        if (!controller.parameters.Any(p => p.name == "RideGait"))
            controller.AddParameter("RideGait", AnimatorControllerParameterType.Float);

        AnimatorStateMachine states = controller.layers[0].stateMachine;
        AnimatorState rideIdle = states.AddState("RideIdle");
        rideIdle.motion = Clip("Idle");
        AnimatorState rideBack = states.AddState("RideBack");
        rideBack.motion = Clip("Walk");
        rideBack.speed = -1f;

        BlendTree move = new BlendTree
        {
            name = "HorseRideMove",
            blendType = BlendTreeType.Simple1D,
            blendParameter = "RideGait",
            useAutomaticThresholds = false
        };
        AssetDatabase.AddObjectToAsset(move, controller);
        move.AddChild(Clip("Walk"), 0f);
        move.AddChild(Clip("Walk"), 1f);
        move.AddChild(Clip("Run"), 1.5f);
        move.AddChild(Clip("Gallop"), 2f);
        AnimatorState rideMove = states.AddState("RideMove");
        rideMove.motion = move;
        EditorUtility.SetDirty(controller);
    }

    private static GameObject BuildHorsePrefab()
    {
        GameObject source = AssetDatabase.LoadAssetAtPath<GameObject>(HorseSource);
        if (source == null) throw new InvalidOperationException("HorseSetup did not create Horse_Default.prefab.");

        GameObject root = new GameObject("Horse");
        try
        {
            GameObject body = (GameObject)PrefabUtility.InstantiatePrefab(source, root.transform);
            body.name = "Horse Body";
            body.transform.localPosition = Vector3.zero;
            body.transform.localRotation = Quaternion.identity;

            Bounds initial = RendererBounds(body);
            if (initial.size.y < 0.01f) throw new InvalidOperationException("Horse mesh has no usable bounds.");
            body.transform.localScale *= 1.8f / initial.size.y;
            Bounds scaled = RendererBounds(body);
            Debug.Log($"[JungleAnimalsSetup] Horse bounds after scaling: {scaled.size}.");

            Animator animator = body.GetComponent<Animator>();
            if (animator == null) throw new InvalidOperationException("Horse prefab has no root Animator.");
            animator.runtimeAnimatorController = AssetDatabase.LoadAssetAtPath<AnimatorController>(HorseController);
            if (animator.runtimeAnimatorController == null)
                throw new InvalidOperationException("Horse Animator controller was not assigned.");
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.CullUpdateTransforms;

            GrazingAnimal animal = body.GetComponent<GrazingAnimal>();
            if (animal == null) animal = body.AddComponent<GrazingAnimal>();
            animal.animalKind = GrazingAnimal.AnimalKind.Horse;
            animal.idleStates = new[] { "Idle", "GrassEating" };
            animal.walkState = "Walk";
            animal.rideMoveState = "RideMove";
            animal.rideIdleState = "RideIdle";
            animal.rideBackState = "RideBack";
            animal.rideGaitParameter = "RideGait";
            animal.seatBoneName = string.Empty;
            animal.autoSeatHeight = 0.74f;
            animal.autoSeatBack = 0.12f;
            animal.wanderRadius = 7f;
            animal.walkChance = 0.3f;
            animal.walkSpeed = 1.6f;
            animal.rideWalkSpeed = 2.7f;
            animal.rideRunSpeed = 6.5f;
            animal.runStrideScale = 1.7f;
            animal.rideable = true;
            animal.canFly = false;
            animal.enabled = false;

            Bounds local = LocalBounds(body.transform);
            BoxCollider bodyCollider = body.GetComponent<BoxCollider>();
            if (bodyCollider == null) bodyCollider = body.AddComponent<BoxCollider>();
            bodyCollider.center = local.center;
            bodyCollider.size = new Vector3(local.size.x * 0.65f, local.size.y * 0.85f, local.size.z * 0.78f);

            BoxCollider marker = root.AddComponent<BoxCollider>();
            marker.isTrigger = true;
            marker.center = Vector3.up * 0.05f;
            marker.size = Vector3.one * 0.05f;
            PlaceableItem placeable = root.AddComponent<PlaceableItem>();
            placeable.prefabName = "Horse";
            placeable.alignGfxToGround = false;
            root.AddComponent<PlacedAnimal>().animal = animal;

            return PrefabUtility.SaveAsPrefabAsset(root, HorsePrefab);
        }
        finally { UnityEngine.Object.DestroyImmediate(root); }
    }

    private static void AddHorseShopItem(GameObject prefab, Sprite icon)
    {
        ShopItemsData db = AssetDatabase.LoadAssetAtPath<ShopItemsData>("Assets/Resources/ShopItemsData.asset");
        if (db == null) throw new InvalidOperationException("ShopItemsData.asset was not found.");
        ShopItemCategoryGroup animals = db.categories.FirstOrDefault(g => g.category == ShopItemCategory.Animals);
        if (animals == null) throw new InvalidOperationException("The Animals shop category was not found.");

        ShopItemData item = animals.items.FirstOrDefault(i => i.itemID == "animal_horse");
        if (item == null) { item = new ShopItemData { itemID = "animal_horse" }; animals.items.Add(item); }
        item.itemName = "Horse";
        item.itemDescription = "A gentle horse that grazes near where you place it. Walk up to ride through the garden.";
        item.itemIcon = icon;
        item.acquisitionType = ShopAcquisitionType.RewardedAd;
        item.noorCoinCost = 0;
        item.noorCoinReward = 0;
        item.isDailyOffer = false;
        item.itemCategory = ShopItemCategory.Animals;
        item.itemTier = ShopItemTier.Tier2;
        item.sortOrder = 5;
        item.requiredXPLevel = 1;
        item.placementTimerDuration = 0f;
        item.footprintScale = 1f;

        GrazingAnimal animal = prefab.GetComponentInChildren<GrazingAnimal>(true);
        BoxCollider collider = animal.GetComponent<BoxCollider>();
        Vector3 size = Vector3.Scale(collider.size, animal.transform.localScale);
        item.gridFootprintOverride = new Vector2Int(
            Mathf.Max(6, Mathf.CeilToInt(size.x * 0.85f * 12f)),
            Mathf.Max(6, Mathf.CeilToInt(size.z * 0.85f * 12f)));

        AddressableAssetSettings settings = AddressableAssetSettingsDefaultObject.Settings;
        if (settings == null) throw new InvalidOperationException("Addressables settings were not found.");
        var group = AddressableItemAuthoring.GetOrCreateRemoteGroup(settings);
        if (item.itemPrefabRef == null) item.itemPrefabRef = new AssetReferenceGameObject(string.Empty);
        if (!AddressableItemAuthoring.AssignPrefab(item.itemPrefabRef, prefab, settings, group))
            throw new InvalidOperationException("Could not register the horse prefab as Addressable.");
        item.itemPlacementModelPrefabRef = new AssetReferenceGameObject(string.Empty);
        EditorUtility.SetDirty(db);
        EditorUtility.SetDirty(settings);
    }

    private static GameObject BuildRabbitPrefab()
    {
        ModelImporter importer = AssetImporter.GetAtPath(RabbitModel) as ModelImporter;
        if (importer == null) throw new InvalidOperationException("Rabbit.fbx was not imported.");
        ModelImporterClipAnimation[] clips = importer.defaultClipAnimations;
        if (clips.Length < 5) throw new InvalidOperationException($"Rabbit.fbx has {clips.Length} clips; expected five.");
        foreach (ModelImporterClipAnimation clip in clips)
        {
            string take = clip.takeName ?? clip.name;
            int last = take.LastIndexOf('|');
            string name = last >= 0 ? take.Substring(last + 1) : take;
            if (name.StartsWith("Rabbit_")) name = name.Substring("Rabbit_".Length);
            clip.name = name;
            clip.loopTime = name != "Jump";
        }
        importer.animationType = ModelImporterAnimationType.Generic;
        importer.clipAnimations = clips;
        importer.SaveAndReimport();

        AnimationClip[] imported = AssetDatabase.LoadAllAssetsAtPath(RabbitModel)
            .OfType<AnimationClip>().Where(c => !c.name.StartsWith("__preview__")).ToArray();
        foreach (string required in new[] { "Idle", "Walk", "Run", "Graze", "Jump" })
            if (!imported.Any(c => c.name == required))
                throw new InvalidOperationException("Rabbit clip missing after import: " + required);

        AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(RabbitController);
        if (controller == null) controller = AnimatorController.CreateAnimatorControllerAtPath(RabbitController);
        AnimatorStateMachine states = controller.layers[0].stateMachine;
        foreach (ChildAnimatorState old in states.states.ToArray()) states.RemoveState(old.state);
        foreach (string name in new[] { "Idle", "Walk", "Run", "Graze", "Jump" })
        {
            AnimatorState state = states.AddState(name);
            state.motion = imported.First(c => c.name == name);
            if (name == "Idle") states.defaultState = state;
        }
        EditorUtility.SetDirty(controller);
        AssetDatabase.SaveAssets();
        AssetDatabase.ImportAsset(RabbitController, ImportAssetOptions.ForceUpdate);
        controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(RabbitController);
        if (controller == null) throw new InvalidOperationException("Rabbit.controller did not import as an Animator Controller.");

        Material material = AssetDatabase.LoadAssetAtPath<Material>(RabbitMaterial);
        if (material == null)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) throw new InvalidOperationException("URP Lit shader was not found.");
            material = new Material(shader);
            AssetDatabase.CreateAsset(material, RabbitMaterial);
        }
        Texture2D diffuse = AssetDatabase.LoadAssetAtPath<Texture2D>(RabbitBase + "/Rabbit_diffuse.jpg");
        if (diffuse == null) throw new InvalidOperationException("Rabbit diffuse texture was not found.");
        material.SetTexture("_BaseMap", diffuse);
        EditorUtility.SetDirty(material);

        GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(RabbitModel);
        GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(model);
        try
        {
            // Keep the Animator on a regular prefab root. An added Animator on an FBX prefab
            // variant can serialize a controller GUID yet resolve as Missing when the scene loads.
            PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            instance.name = "Jungle Rabbit";
            foreach (Renderer renderer in instance.GetComponentsInChildren<Renderer>(true))
                renderer.sharedMaterials = Enumerable.Repeat(material, renderer.sharedMaterials.Length).ToArray();
            Animator animator = instance.GetComponentInChildren<Animator>(true);
            if (animator == null) animator = instance.AddComponent<Animator>();
            animator.runtimeAnimatorController = controller;
            if (animator.runtimeAnimatorController == null)
                throw new InvalidOperationException("Rabbit Animator controller was not assigned.");
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
            instance.AddComponent<JungleRabbit>();
            PrefabUtility.SaveAsPrefabAsset(instance, RabbitPrefab);
            AssetDatabase.SaveAssets();
            AssetDatabase.ImportAsset(RabbitPrefab, ImportAssetOptions.ForceUpdate);
            GameObject importedPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(RabbitPrefab);
            if (importedPrefab == null || importedPrefab.GetComponent<Animator>()?.runtimeAnimatorController == null)
                throw new InvalidOperationException("Rabbit prefab Animator Controller is missing after import.");
            return importedPrefab;
        }
        finally { UnityEngine.Object.DestroyImmediate(instance); }
    }

    private static void PlaceRabbits(GameObject rabbitPrefab)
    {
        GameObject environment = GameObject.Find("Environment");
        if (environment == null) throw new InvalidOperationException("Environment root was not found.");
        Transform previous = environment.transform.Find("Jungle Wildlife");
        if (previous != null) UnityEngine.Object.DestroyImmediate(previous.gameObject);

        List<Vector3> roads = RideRoutes.RoadPoints(true, 8f);
        var candidates = new List<Vector3>();
        Terrain terrain = RideRoutes.Terrain;
        AnimalRider rider = UnityEngine.Object.FindFirstObjectByType<AnimalRider>(FindObjectsInactive.Include);
        foreach (Vector3 road in roads)
        {
            foreach (Vector3 offset in new[] { new Vector3(2f, 0f, 0f), new Vector3(-2f, 0f, 0f),
                                                new Vector3(0f, 0f, 2f), new Vector3(0f, 0f, -2f) })
            {
                Vector3 p = road + offset;
                p.y = RideRoutes.GroundHeight(p);
                if (!RideRoutes.InJungle(p) || !RideRoutes.InPlayArea(p, 8f)) continue;
                if (rider != null && rider.FootHeight(p) > p.y + 0.15f) continue;
                Vector3 local = p - terrain.transform.position;
                TerrainData data = terrain.terrainData;
                if (data.GetSteepness(local.x / data.size.x, local.z / data.size.z) > 18f) continue;
                if (!RideRoutes.IsClear(p, 0.4f, 0.8f)) continue;
                candidates.Add(p);
                break;
            }
        }
        if (candidates.Count < 3) throw new InvalidOperationException("Could not find three clear rabbit spots in the jungle.");

        List<Vector3> homes = RideRoutes.Spread(candidates, 3, candidates[candidates.Count / 2]);
        GameObject parent = new GameObject("Jungle Wildlife");
        parent.transform.SetParent(environment.transform, false);
        for (int i = 0; i < 3; i++)
        {
            GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(rabbitPrefab, parent.transform);
            instance.name = "Jungle Rabbit " + (i + 1);
            instance.transform.position = homes[i];
            instance.transform.rotation = Quaternion.Euler(0f, i * 113f, 0f);
            Debug.Log($"[JungleAnimalsSetup] Rabbit {i + 1} home: {homes[i]}");
        }
    }

    private static Bounds RendererBounds(GameObject go)
    {
        Renderer[] renderers = go.GetComponentsInChildren<Renderer>(true);
        if (renderers.Length == 0) return new Bounds(Vector3.zero, Vector3.zero);
        Bounds bounds = renderers[0].bounds;
        foreach (Renderer renderer in renderers.Skip(1)) bounds.Encapsulate(renderer.bounds);
        return bounds;
    }

    private static Bounds LocalBounds(Transform root)
    {
        Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
        Bounds bounds = new Bounds(Vector3.zero, Vector3.zero);
        bool first = true;
        foreach (Renderer renderer in renderers)
        {
            Bounds b = renderer.bounds;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = b.center + Vector3.Scale(b.extents,
                    new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                Vector3 point = root.InverseTransformPoint(corner);
                if (first) { bounds = new Bounds(point, Vector3.zero); first = false; }
                else bounds.Encapsulate(point);
            }
        }
        return bounds;
    }
}
