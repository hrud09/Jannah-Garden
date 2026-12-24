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

            var root = new GameObject(DhikrZoneVisibility.Zone2RootName);
            int sibling = -1;
            foreach (GameObject g in main.GetRootGameObjects())
            {
                if (g == root || g.name != DhikrZoneVisibility.Zone2RootName) continue;
                CopyComponents(g, root); // cloud colours, haze and view distance as set in the game
                sibling = g.transform.GetSiblingIndex();
                Object.DestroyImmediate(g);
            }
            SceneManager.MoveGameObjectToScene(root, main);
            foreach (GameObject g in moving)
            {
                SceneManager.MoveGameObjectToScene(g, main);
                g.transform.SetParent(root.transform, true);
            }
            root.transform.position = Origin;
            if (sibling >= 0) root.transform.SetSiblingIndex(sibling);
            if (!root.TryGetComponent(out DhikrZoneViewDistance _)) root.AddComponent<DhikrZoneViewDistance>();
            SetUpClouds(root);

            var report = new StringBuilder();
            ConvertWorldSpaceData(root, Matrix4x4.Translate(Origin), Dir, report);
            SetUpCloudColors(root);

            Transform islands = root.transform.Find("Floating Islands");
            var ground = islands.Find("Centre Island/Grass Top").GetComponent<Collider>();
            Physics.SyncTransforms();
            var from = new Vector3(Origin.x + Arrival.x, ground.bounds.max.y + 5f, Origin.z + Arrival.y);
            if (!ground.Raycast(new Ray(from, Vector3.down), out RaycastHit hit, 50f))
                return "FAILED: no ground under the arrival point. Reload the scene without saving.";
            var arrival = new GameObject(CloudIslandTravel.ArrivalPointName);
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
            ConvertWorldSpaceData(root, Matrix4x4.Translate(delta), Dir, report);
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

    /// <summary>Puts the artist's baked clouds under the zone's own colours.</summary>
    private static void SetUpCloudColors(GameObject root)
    {
        if (!root.TryGetComponent(out DhikrZoneCloudColors colors)) return;
        Transform baked = root.transform.Find("Baked Clouds");
        if (baked == null) return;
        colors.seaMaterial = OwnMaterial(baked.Find("Cloud Sea"), Dir, "JA1_CloudSea");
        colors.farCardsMaterial = OwnMaterial(baked.Find("Horizon Cumulus"), Dir, "JA1_CloudCards_Far");
        colors.nearCardsMaterial = OwnMaterial(baked.Find("Near Clouds"), Dir, "JA1_CloudCards_Near");
        colors.ApplyToMaterials();
        EditorUtility.SetDirty(colors);
    }

    /// <summary>Copies every component on one zone root to another: view distance, cloud layer, cloud colours...</summary>
    public static void CopyComponents(GameObject from, GameObject to)
    {
        foreach (Component c in from.GetComponents<Component>())
        {
            if (c == null || c is Transform) continue;
            UnityEditorInternal.ComponentUtility.CopyComponent(c);
            if (to.TryGetComponent(c.GetType(), out Component existing)) UnityEditorInternal.ComponentUtility.PasteComponentValues(existing);
            else UnityEditorInternal.ComponentUtility.PasteComponentAsNew(to);
        }
    }

    /// <summary>
    /// Gives every renderer under <paramref name="group"/> a copy of its (single) material in <paramref name="dir"/>,
    /// for <see cref="DhikrZoneCloudColors"/> to colour without touching the artist's own.
    /// </summary>
    public static Material OwnMaterial(Transform group, string dir, string name)
    {
        if (group == null) return null;
        Material own = null;
        foreach (MeshRenderer r in group.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (own == null) own = Save(new Material(r.sharedMaterial), $"{dir}/{name}.mat");
            r.sharedMaterial = own;
        }
        return own;
    }

    /// <summary>
    /// Applies a zone's move (and uniform scale) to what is stored outside its transforms: water depth-map rects,
    /// instanced scenery, cloud keep-outs, and baked cloud cards, whose sizes are in metres whatever their scale.
    /// </summary>
    public static void ConvertWorldSpaceData(GameObject root, Matrix4x4 change, string dir, StringBuilder report)
    {
        if (!AssetDatabase.IsValidFolder(dir))
            AssetDatabase.CreateFolder(System.IO.Path.GetDirectoryName(dir).Replace('\\', '/'), System.IO.Path.GetFileName(dir));
        float scale = change.lossyScale.x;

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
                    Vector3 min = change.MultiplyPoint3x4(new Vector3(rect.x, 0f, rect.y));
                    copy.SetVector("_DepthRect", new Vector4(min.x, min.z, rect.z / scale, rect.w / scale));
                    copy = Save(copy, $"{dir}/{mats[i].name}.mat");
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
            for (int i = 0; i < matrices.Count; i++) matrices[i] = change * matrices[i];
            data.EncodeMatrices(matrices);
            for (int i = 0; i < data.cells.Length; i++)
            {
                InstancedSceneryData.Cell cell = data.cells[i];
                cell.bounds = Moved(cell.bounds, change, scale);
                cell.size *= scale;
                cell.lod0Dist *= scale;
                cell.lod1Dist *= scale;
                cell.lod2Dist *= scale;
                cell.cullDist *= scale;
                data.cells[i] = cell;
            }
            for (int i = 0; i < data.sectors.Length; i++)
            {
                data.sectors[i].bounds = Moved(data.sectors[i].bounds, change, scale);
                data.sectors[i].maxSize *= scale;
            }
            scenery.data = Save(data, $"{dir}/{scenery.data.name}.asset");
            scenery.Load();
            meadows++;
        }

        // Keep-outs are (world x, world z, radius).
        int banks = 0;
        foreach (CloudBank bank in root.GetComponentsInChildren<CloudBank>(true))
        {
            if (bank.GetComponentInParent<OverheadZoneClouds>(true) != null && bank.transform.parent != null &&
                bank.transform.parent.name == DhikrZone1Clouds.CloudsName) continue; // the zone's own, already in place
            for (int i = 0; i < bank.keepOut.Count; i++)
            {
                Vector3 k = bank.keepOut[i], p = change.MultiplyPoint3x4(new Vector3(k.x, 0f, k.y));
                bank.keepOut[i] = new Vector3(p.x, p.z, k.z * scale);
            }
            bank.Rebuild();
            banks++;
        }

        int cards = 0;
        if (!Mathf.Approximately(scale, 1f))
            foreach (MeshFilter f in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (f.sharedMesh == null || !f.TryGetComponent(out MeshRenderer r) || r.sharedMaterial == null ||
                    r.sharedMaterial.shader.name != "Jannah/Environment/Baked Cloud Card") continue;
                Mesh mesh = Object.Instantiate(f.sharedMesh);
                // corner (xy metres), island (x, z, radius, bottom), fades (top, sea height, fade distance)
                ScaleUv(mesh, 1, new Vector4(scale, scale, 1f, 1f));
                ScaleUv(mesh, 2, Vector4.one * scale);
                ScaleUv(mesh, 3, new Vector4(scale, scale, scale, 1f));
                f.sharedMesh = Save(mesh, $"{dir}/{f.sharedMesh.name}.asset");
                cards++;
            }
        AssetDatabase.SaveAssets();
        report.Append($"Converted {copies.Count} water materials, {meadows} meadows, {banks} cloud banks, {cards} cloud card meshes. ");
    }

    private static Bounds Moved(Bounds b, Matrix4x4 change, float scale) =>
        new Bounds(change.MultiplyPoint3x4(b.center), b.size * scale);

    private static void ScaleUv(Mesh mesh, int channel, Vector4 by)
    {
        var uv = new List<Vector4>();
        mesh.GetUVs(channel, uv);
        for (int i = 0; i < uv.Count; i++) uv[i] = Vector4.Scale(uv[i], by);
        mesh.SetUVs(channel, uv);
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
