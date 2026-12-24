using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Puts the islands of Assets/Scenes/Zaman/Cloud Garden Zaman Update.unity into the open Jannah Garden scene as
/// Dhikr Zone 1 (root <see cref="DhikrZoneVisibility.RootName"/>), replacing the previous ones.
///
/// Only the artist's "Cloud Islands" root is taken. The zone keeps its place, scale, own clouds
/// (<see cref="DhikrZone1Clouds.CloudsName"/>) and every component on its root, such as its cloud colours.
/// The zone is scaled, so the instanced grass and the soft puffs, which ignore the root's transform or scale, are
/// converted into copies in <see cref="Dir"/>. The scene is left unsaved so the result can be checked first.
/// </summary>
public static class DhikrZone1Importer
{
    public const string SourceScenePath = "Assets/Scenes/Zaman/Cloud Garden Zaman Update.unity";
    private const string Dir = "Assets/Art/Dhikr Zone 1";

    /// <summary>
    /// Where the Pegasus lands, relative to Blossom Isle's middle in the artist's metres: open grass clear of the
    /// pond, the stream, the trees and the sitting area.
    /// </summary>
    private static readonly Vector2 Arrival = new Vector2(2f, 7f);

    [MenuItem("Tools/Environment/Dhikr Zones/Import Dhikr Zone 1")]
    public static void ImportMenu() => Debug.Log("[DhikrZone1Importer] " + Import());

    public static string Import()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return "FAILED: stop Play mode first.";
        Scene main = SceneManager.GetActiveScene();
        if (main.path == SourceScenePath) return "FAILED: open the Jannah Garden scene first.";
        GameObject old = Root(main);
        if (old == null) return $"FAILED: no '{DhikrZoneVisibility.RootName}' root in the open scene.";

        Scene source = EditorSceneManager.OpenScene(SourceScenePath, OpenSceneMode.Additive);
        try
        {
            GameObject root = Root(source);
            if (root == null) return $"FAILED: the source scene has no '{DhikrZoneVisibility.RootName}' root.";
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                if (PrefabUtility.IsPrefabAssetMissing(t.gameObject)) return "FAILED: missing prefab, nothing was changed: " + t.name;

            SceneManager.MoveGameObjectToScene(root, main);
            bool active = old.activeSelf;
            int sibling = old.transform.GetSiblingIndex();
            Vector3 position = old.transform.position;
            Quaternion rotation = old.transform.rotation;
            Vector3 scale = old.transform.localScale;
            old.SetActive(true);

            Matrix4x4 before = root.transform.localToWorldMatrix;
            root.transform.SetPositionAndRotation(position, rotation);
            root.transform.localScale = scale;
            Matrix4x4 change = root.transform.localToWorldMatrix * before.inverse;

            Transform clouds = old.transform.Find(DhikrZone1Clouds.CloudsName);
            if (clouds != null) clouds.SetParent(root.transform, true);
            DhikrArea2Importer.CopyComponents(old, root);
            Object.DestroyImmediate(old);
            root.transform.SetSiblingIndex(sibling);

            var report = new StringBuilder();
            DhikrArea2Importer.ConvertWorldSpaceData(root, change, Dir, report);
            if (root.TryGetComponent(out DhikrZoneCloudColors colors))
            {
                colors.nearCardsMaterial = DhikrArea2Importer.OwnMaterial(root.transform.Find("Hero Cloud/Soft Puffs"), Dir, "Hero_Puffs");
                colors.ApplyToMaterials();
                EditorUtility.SetDirty(colors);
            }

            Physics.SyncTransforms();
            Collider ground = root.transform.Find("Blossom Isle/Cloud_Blossom Isle").GetComponent<Collider>();
            Vector3 middle = ground.bounds.center;
            var from = new Vector3(middle.x + Arrival.x * scale.x, ground.bounds.max.y + 5f, middle.z + Arrival.y * scale.z);
            if (!ground.Raycast(new Ray(from, Vector3.down), out RaycastHit hit, 100f))
                return "FAILED: no ground under the arrival point. Reload the scene without saving.";
            var arrival = new GameObject(CloudIslandTravel.ArrivalPointName);
            arrival.transform.SetParent(root.transform, false);
            arrival.transform.position = hit.point;

            report.Append(CloudEdgeWallBaker.Bake());
            root.SetActive(active);
            EditorSceneManager.MarkSceneDirty(main);
            Selection.activeGameObject = root;
            return $"Imported at {position}, scale {scale.x}. Arrival {hit.point}. {report}";
        }
        finally { EditorSceneManager.CloseScene(source, true); }
    }

    private static GameObject Root(Scene scene)
    {
        foreach (GameObject g in scene.GetRootGameObjects())
            if (g.name == DhikrZoneVisibility.RootName) return g;
        return null;
    }
}
