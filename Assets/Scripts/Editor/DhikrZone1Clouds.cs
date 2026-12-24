using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Gives Dhikr Zone 1 (the "Cloud Islands") the same cloud system as Zone 2: raises it to Zone 2's height, so both
/// cloud layers are at the same level, and copies Zone 2's cloud floor, cloud sea and horizon under it.
///
/// Safe to run again, e.g. after changing Zone 2's clouds: the copies are replaced. Zone 1 keeps its own cloud
/// materials and colours (<see cref="DhikrZoneCloudColors"/>). The scene is left unsaved.
/// </summary>
public static class DhikrZone1Clouds
{
    public const string CloudsName = "Zone Clouds";
    private const string IslandBank = "Centre Island Clouds";
    private const string IsletRing = "Cumulus Ring";

    /// <summary>What is copied from Zone 2's "Clouds": everything that is not shaped to one of its own islands.</summary>
    private static readonly string[] Copied = { "Cloud Floor", "Cloud Bank", IsletRing, IslandBank };

    /// <summary>The layers of <see cref="IslandBank"/> that suit any group of islands.</summary>
    private static readonly HashSet<string> SharedLayers = new HashSet<string> { "Island Bed", "Island Wisps" };

    private static readonly string[] Isles = { "Blossom Isle", "Grove Isle", "Spring Isle", "Lily Isle" };

    [MenuItem("Tools/Environment/Dhikr Zones/Set Up Zone 1 Clouds")]
    public static void SetUpMenu() => Debug.Log("[DhikrZone1Clouds] " + SetUp());

    public static string SetUp()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return "FAILED: stop Play mode first.";
        GameObject zone1 = null, zone2 = null;
        foreach (GameObject g in SceneManager.GetActiveScene().GetRootGameObjects())
        {
            if (g.name == DhikrZoneVisibility.RootName) zone1 = g;
            if (g.name == DhikrZoneVisibility.Zone2RootName) zone2 = g;
        }
        if (zone1 == null || zone2 == null) return "FAILED: both Dhikr zones must be in the open scene.";
        Transform source = zone2.transform.Find("Clouds");
        if (source == null || !zone2.TryGetComponent(out OverheadZoneClouds clouds2)) return "FAILED: Zone 2 has no clouds.";
        foreach (string name in Copied)
            if (source.Find(name) == null) return $"FAILED: Zone 2 has no 'Clouds/{name}'.";

        float lift = zone2.transform.position.y - zone1.transform.position.y;
        zone1.transform.position += Vector3.up * lift;

        Bounds islands = default;
        bool any = false;
        foreach (string name in Isles)
        {
            Transform isle = zone1.transform.Find(name);
            if (isle == null) continue;
            foreach (Renderer r in isle.GetComponentsInChildren<MeshRenderer>())
            {
                if (!any) { islands = r.bounds; any = true; }
                else islands.Encapsulate(r.bounds);
            }
        }
        if (!any) return "FAILED: Zone 1 has no islands. Reload the scene without saving.";
        var centre = new Vector3(islands.center.x, zone2.transform.position.y, islands.center.z);

        Transform old = zone1.transform.Find(CloudsName);
        if (old != null) Object.DestroyImmediate(old.gameObject);
        var holder = new GameObject(CloudsName).transform;
        holder.position = centre;
        holder.SetParent(zone1.transform, true); // keeps world scale 1 under the scaled root: cloud sizes are in metres

        foreach (string name in Copied)
        {
            Transform from = source.Find(name);
            GameObject copy = Object.Instantiate(from.gameObject, holder);
            copy.name = name;
            copy.transform.localPosition = from.position - zone2.transform.position;
            UseOwnMaterials(copy, zone2, zone1);
            if (!copy.TryGetComponent(out CloudBank bank)) continue;

            bank.keepOut.Clear();
            if (name == IslandBank) bank.layers.RemoveAll(l => !SharedLayers.Contains(l.name));
            if (name == IsletRing) KeepOffIslets(bank, zone1.transform.Find("Distant Islets"));
            bank.Rebuild();
        }

        if (!zone1.TryGetComponent(out OverheadZoneClouds clouds)) clouds = zone1.AddComponent<OverheadZoneClouds>();
        clouds.layerHeight = clouds2.layerHeight;
        clouds.hazeDepth = clouds2.hazeDepth;
        clouds.solidDepth = clouds2.solidDepth;
        clouds.hazeColor = clouds2.hazeColor;
        clouds.centreOffset = centre - zone1.transform.position;
        clouds.cloudFloor = holder.Find("Cloud Floor").GetComponent<Renderer>();
        if (!zone1.TryGetComponent(out DhikrZoneViewDistance _)) zone1.AddComponent<DhikrZoneViewDistance>();

        EditorUtility.SetDirty(clouds);
        EditorSceneManager.MarkSceneDirty(zone1.scene);
        return $"Raised Zone 1 by {lift:0.##} m; clouds centred on {centre}, islands {islands.min} to {islands.max}.";
    }

    /// <summary>Swaps the first zone's cloud materials for the second zone's own on every cloud under an object.</summary>
    public static void UseOwnMaterials(GameObject clouds, GameObject fromZone, GameObject toZone)
    {
        if (!fromZone.TryGetComponent(out DhikrZoneCloudColors from) || !toZone.TryGetComponent(out DhikrZoneCloudColors to))
            return;
        Material Own(Material m)
        {
            if (m == null) return m;
            if (m == from.cloudsMaterial && to.cloudsMaterial != null) return to.cloudsMaterial;
            if (m == from.nearMaterial && to.nearMaterial != null) return to.nearMaterial;
            if (m == from.floorMaterial && to.floorMaterial != null) return to.floorMaterial;
            return m;
        }
        foreach (CloudBank bank in clouds.GetComponentsInChildren<CloudBank>(true))
        {
            bank.cloudMaterial = Own(bank.cloudMaterial);
            foreach (CloudBank.Layer layer in bank.layers) layer.material = Own(layer.material);
            EditorUtility.SetDirty(bank);
        }
        foreach (MeshRenderer r in clouds.GetComponentsInChildren<MeshRenderer>(true))
        {
            Material own = Own(r.sharedMaterial);
            if (own != r.sharedMaterial) r.sharedMaterial = own;
        }
    }

    private static void KeepOffIslets(CloudBank bank, Transform islets)
    {
        if (islets == null) return;
        foreach (Transform islet in islets)
        {
            var r = islet.GetComponentInChildren<MeshRenderer>();
            if (r == null) continue;
            Bounds b = r.bounds;
            bank.keepOut.Add(new Vector3(b.center.x, b.center.z, Mathf.Max(b.extents.x, b.extents.z)));
        }
    }
}
