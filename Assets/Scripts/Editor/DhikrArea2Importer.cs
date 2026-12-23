using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Puts the environment of Assets/Scenes/Zaman/Dhikr Area 2 Zaman Update.unity into the open Jannah Garden
/// scene as Dhikr Zone 2 (root <see cref="DhikrZoneVisibility.Zone2RootName"/>), replacing the previous one.
/// The artist's scene is only read. Its sun, volume and camera are left out: the game's own are used.
///
/// The artist built the zone around the world origin, and three things in it are stored in WORLD space, so they
/// are shifted along with it: the pond and lake depth-map rects (material copies), the instanced meadow
/// (data copy) and the cloud banks' keep-out circles. The copies live in <see cref="Dir"/>.
///
/// Re-run Tools > Environment > Dhikr Zones > Import Dhikr Area 2 after the artist updates the scene, then
/// Capture Previews. The scene is left unsaved so the result can be checked first.
/// </summary>
public static class DhikrArea2Importer
{
    public const string SourceScenePath = "Assets/Scenes/Zaman/Dhikr Area 2 Zaman Update.unity";
    private const string Dir = "Assets/Art/Dhikr Area 2";
    private const string EdgeWallsMeshPath = "Assets/Meshes/Generated/DhikrArea2EdgeWalls.asset";

    /// <summary>
    /// Right above the middle of Jannah Garden, high enough that the zone's cloud layer (57 m below its origin,
    /// see <see cref="OverheadZoneClouds"/>) clears the garden's own flight ceiling (~55 m).
    /// </summary>
    private static readonly Vector3 Origin = new Vector3(100f, 160f, 100f);

    /// <summary>Open grass on the centre island, relative to the zone: clear of trees, water and the mountain.</summary>
    private static readonly Vector2 Arrival = new Vector2(-5f, -12f);

    private static readonly HashSet<string> SkipRoots = new HashSet<string> { "Lighting", "Main Camera" };

    [MenuItem("Tools/Environment/Dhikr Zones/Import Dhikr Area 2")]
    public static void ImportMenu() => Debug.Log("[DhikrArea2Importer] " + Import());

    public static string Import()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return "FAILED: stop Play mode first.";
        Scene main = SceneManager.GetActiveScene();
        if (main.path == SourceScenePath) return "FAILED: open the Jannah Garden scene first.";

        Scene source = EditorSceneManager.OpenScene(SourceScenePath, OpenSceneMode.Additive);
        try
        {
            // Never swap in a scene with holes in it (e.g. the ToonScapes pack is not fully installed).
            var missing = new HashSet<string>();
            var moving = new List<GameObject>();
            foreach (GameObject g in source.GetRootGameObjects())
            {
                if (SkipRoots.Contains(g.name)) continue;
                moving.Add(g);
                foreach (Transform t in g.GetComponentsInChildren<Transform>(true))
                    if (PrefabUtility.IsPrefabAssetMissing(t.gameObject)) missing.Add(t.name);
            }
            if (moving.Count == 0) return "FAILED: the source scene has no environment roots.";
            if (missing.Count > 0) return "FAILED: missing prefabs, nothing was changed: " + string.Join(", ", missing);

            foreach (GameObject g in main.GetRootGameObjects())
                if (g.name == DhikrZoneVisibility.Zone2RootName) Object.DestroyImmediate(g);

            var root = new GameObject(DhikrZoneVisibility.Zone2RootName);
            SceneManager.MoveGameObjectToScene(root, main);
            foreach (GameObject g in moving)
            {
                SceneManager.MoveGameObjectToScene(g, main);
                g.transform.SetParent(root.transform, true);
            }
            root.transform.position = Origin;
            root.AddComponent<DhikrZoneViewDistance>();
            SetUpClouds(root);

            var report = new StringBuilder();
            ShiftWorldSpaceData(root, Origin, report);

            Transform islands = root.transform.Find("Floating Islands");
            var ground = islands.Find("Centre Island/Grass Top").GetComponent<Collider>();
            Physics.SyncTransforms();
            var from = new Vector3(Origin.x + Arrival.x, ground.bounds.max.y + 5f, Origin.z + Arrival.y);
            if (!ground.Raycast(new Ray(from, Vector3.down), out RaycastHit hit, 50f))
                return "FAILED: no ground under the arrival point. Reload the scene without saving.";
            var arrival = new GameObject("Arrival Point");
            arrival.transform.SetParent(root.transform, false);
            arrival.transform.position = hit.point;

            var walkable = new List<Collider>();
            var bridges = new HashSet<Collider>();
            foreach (Transform child in islands)
            {
                if (child.name.StartsWith("Rope Bridge"))
                {
                    foreach (Collider c in child.GetComponentsInChildren<Collider>(true)) { walkable.Add(c); bridges.Add(c); }
                    continue;
                }
                Transform top = child.Find("Grass Top");
                if (top != null && top.TryGetComponent(out Collider topCollider)) walkable.Add(topCollider);
            }
            report.Append(CloudEdgeWallBaker.Bake(root, walkable, bridges, EdgeWallsMeshPath));

            EditorSceneManager.MarkSceneDirty(main);
            Selection.activeGameObject = root;
            return $"Imported {moving.Count} roots at {Origin}. {report}";
        }
        finally { EditorSceneManager.CloseScene(source, true); }
    }

    /// <summary>Moves the zone already in the open scene to <see cref="Origin"/>, keeping every edit made to it.</summary>
    [MenuItem("Tools/Environment/Dhikr Zones/Move Dhikr Area 2 Above Garden")]
    public static void MoveMenu() => Debug.Log("[DhikrArea2Importer] " + Move());

    public static string Move()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return "FAILED: stop Play mode first.";
        GameObject root = null;
        foreach (GameObject g in SceneManager.GetActiveScene().GetRootGameObjects())
            if (g.name == DhikrZoneVisibility.Zone2RootName) root = g;
        if (root == null) return $"FAILED: no '{DhikrZoneVisibility.Zone2RootName}' root in the open scene.";

        SetUpClouds(root);
        var report = new StringBuilder();
        Vector3 delta = Origin - root.transform.position;
        if (delta.sqrMagnitude > 0.0001f)
        {
            root.transform.position = Origin;
            ShiftWorldSpaceData(root, delta, report);
        }
        EditorSceneManager.MarkSceneDirty(root.scene);
        return $"Moved by {delta} to {Origin}. {report}";
    }

    private static void SetUpClouds(GameObject root)
    {
        if (!root.TryGetComponent(out OverheadZoneClouds clouds)) clouds = root.AddComponent<OverheadZoneClouds>();
        Transform floor = root.transform.Find("Clouds/Cloud Floor");
        clouds.cloudFloor = floor != null ? floor.GetComponent<Renderer>() : null;
        if (clouds.cloudFloor == null) Debug.LogWarning("[DhikrArea2Importer] No 'Clouds/Cloud Floor' found.");
        EditorUtility.SetDirty(clouds);
    }

    private static void ShiftWorldSpaceData(GameObject root, Vector3 delta, StringBuilder report)
    {
        if (!AssetDatabase.IsValidFolder(Dir)) AssetDatabase.CreateFolder("Assets/Art", "Dhikr Area 2");

        // Water: _DepthRect is (min x, min z, 1/size x, 1/size z) of the baked depth map.
        var copies = new Dictionary<Material, Material>();
        foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
        {
            Material[] mats = r.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < mats.Length; i++)
            {
                if (mats[i] == null || !mats[i].HasProperty("_DepthRect")) continue;
                if (!copies.TryGetValue(mats[i], out Material copy))
                {
                    copy = new Material(mats[i]);
                    Vector4 rect = copy.GetVector("_DepthRect");
                    copy.SetVector("_DepthRect", new Vector4(rect.x + delta.x, rect.y + delta.z, rect.z, rect.w));
                    copy = Save(copy, $"{Dir}/{mats[i].name}.mat");
                    copies[mats[i]] = copy;
                }
                mats[i] = copy;
                changed = true;
            }
            if (changed) r.sharedMaterials = mats;
        }

        int meadows = 0;
        foreach (InstancedSceneryRenderer scenery in root.GetComponentsInChildren<InstancedSceneryRenderer>(true))
        {
            if (scenery.data == null) continue;
            InstancedSceneryData data = Object.Instantiate(scenery.data);
            var matrices = new List<Matrix4x4>(data.DecodeMatrices());
            for (int i = 0; i < matrices.Count; i++) matrices[i] = Matrix4x4.Translate(delta) * matrices[i];
            data.EncodeMatrices(matrices);
            for (int i = 0; i < data.cells.Length; i++) data.cells[i].bounds.center += delta;
            for (int i = 0; i < data.sectors.Length; i++) data.sectors[i].bounds.center += delta;
            scenery.data = Save(data, $"{Dir}/{scenery.data.name}.asset");
            scenery.Load();
            meadows++;
        }

        // Keep-outs are (world x, world z, radius).
        int banks = 0;
        foreach (CloudBank bank in root.GetComponentsInChildren<CloudBank>(true))
        {
            for (int i = 0; i < bank.keepOut.Count; i++) bank.keepOut[i] += new Vector3(delta.x, delta.z, 0f);
            bank.Rebuild();
            banks++;
        }
        AssetDatabase.SaveAssets();
        report.Append($"Shifted {copies.Count} water materials, {meadows} meadows, {banks} cloud banks. ");
    }

    /// <summary>Saves over an existing asset in place, so its GUID (and every reference to it) stays the same.</summary>
    private static T Save<T>(T asset, string path) where T : Object
    {
        var existing = AssetDatabase.LoadAssetAtPath<T>(path);
        if (existing == null)
        {
            AssetDatabase.CreateAsset(asset, path);
            return asset;
        }
        asset.name = existing.name;
        EditorUtility.CopySerialized(asset, existing);
        EditorUtility.SetDirty(existing);
        Object.DestroyImmediate(asset);
        return existing;
    }
}
