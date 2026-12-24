using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Butterflies over the flowers of the four islands of the Zaman Jikr Area 1 scene: one mesh and one draw call for
/// all of them (see <see cref="Butterflies"/>). They stay over their island and above its lake.
/// </summary>
public static class JikrArea1ButterfliesBuilder
{
    private const string Menu = "Tools/Environment/Jikr Area 1/Zaman Update/";
    private const string ScenePath = "Assets/Scenes/Zaman/Jikr Area 1 Zaman Update.unity";
    private const string ArtDir = "Assets/Art/Jikr Area 1 Zaman Update";
    private const string RootName = "Butterflies";
    private const int Grid = 7;
    private const float Radius = 3.5f, HomeSpacing = 6.5f;

    private static readonly (string island, int homes)[] Islands =
    {
        ("Centre Island", 16), ("West Island", 7), ("East Island", 6), ("Waterfall Island", 9),
    };

    [MenuItem(Menu + "Build Butterflies", priority = 51)]
    public static void BuildInOpenScene()
    {
        if (!Ready()) return;
        Build();
        Save();
    }

    [MenuItem(Menu + "Remove Butterflies", priority = 52)]
    public static void RemoveInOpenScene()
    {
        if (!Ready()) return;
        Remove();
        Save();
    }

    private static bool Ready()
    {
        if (!Application.isPlaying && SceneManager.GetActiveScene().path == ScenePath) return true;
        Debug.LogError("[Butterflies] Open " + ScenePath + " outside Play mode first.");
        return false;
    }

    private static void Save()
    {
        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        EditorSceneManager.SaveOpenScenes();
        AssetDatabase.SaveAssets();
    }

    private static GameObject Root(string name) => SceneManager.GetActiveScene().GetRootGameObjects().FirstOrDefault(go => go.name == name);

    private static void Remove()
    {
        GameObject old = Root(RootName);
        if (old != null) Object.DestroyImmediate(old);
    }

    public static void Build()
    {
        Remove();
        Physics.SyncTransforms();
        Transform islands = Root("Floating Islands").transform;
        var flowers = OuterGardenButterfliesBuilder.Flowers(islands.GetComponentInChildren<InstancedSceneryRenderer>().data);

        var rng = new System.Random(20261224);
        float U(float lo, float hi) => lo + (float)rng.NextDouble() * (hi - lo);
        var flyers = new List<Butterflies.Flyer>();
        string report = "";

        foreach (var (name, wanted) in Islands)
        {
            Collider grass = islands.Find(name + "/Grass Top").GetComponent<Collider>();
            bool OnGrass(Vector3 p, out float y)
            {
                bool hit = grass.Raycast(new Ray(new Vector3(p.x, grass.bounds.max.y + 1f, p.z), Vector3.down), out RaycastHit h, 20f);
                y = hit ? h.point.y : 0f;
                return hit;
            }

            // The thickest flower patches first, spread over the island.
            var patches = flowers.Where(f => OnGrass(f, out float y) && Mathf.Abs(f.y - y) < 1.5f)
                .GroupBy(f => new Vector2Int(Mathf.FloorToInt(f.x / 4f), Mathf.FloorToInt(f.z / 4f)))
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key.x).ThenBy(g => g.Key.y);
            var homes = new List<Vector3>();
            int before = flyers.Count;
            foreach (var g in patches)
            {
                if (homes.Count >= wanted) break;
                Vector3 centre = g.Aggregate(Vector3.zero, (a, b) => a + b) / g.Count();
                Vector3 home = g.OrderBy(f => (f - centre).sqrMagnitude).First();
                if (homes.Any(h => new Vector2(h.x - home.x, h.z - home.z).magnitude < HomeSpacing)) continue;

                float ext = Radius + Butterflies.GridMargin;
                var ground = new float[Grid * Grid];
                int blocked = 0;
                for (int gz = 0; gz < Grid; gz++)
                for (int gx = 0; gx < Grid; gx++)
                {
                    var p = new Vector3(home.x - ext + 2f * ext * gx / (Grid - 1), 0f, home.z - ext + 2f * ext * gz / (Grid - 1));
                    // Past the rim, and over the lake and river (whose beds are carved into the grass), keep the home's level.
                    float y = OnGrass(p, out float top) ? Mathf.Max(top, home.y - 0.4f) : home.y;
                    ground[gz * Grid + gx] = y;
                    if (Physics.CheckSphere(new Vector3(p.x, y + 1.6f, p.z), 0.4f, ~0, QueryTriggerInteraction.Ignore)) blocked++;
                }
                if (blocked > 6) continue; // a tree or the mountain is in the way

                homes.Add(home);
                int count = g.Count() > 4 ? 4 : 3;
                for (int i = 0; i < count; i++)
                {
                    flyers.Add(new Butterflies.Flyer
                    {
                        home = home, radius = Radius, wingspan = U(0.85f, 1.3f), variant = flyers.Count % 4,
                        tint = OuterGardenButterfliesBuilder.Tints[flyers.Count % 4], ground = ground,
                    });
                }
            }
            report += $"{name}: {flyers.Count - before} at {homes.Count} homes; ";
        }

        OuterGardenButterfliesBuilder.CreateFlock(null, flyers, Grid, 1.5f, 4.8f, ArtDir + "/Materials/JA1_Butterfly Wings.mat");
        Debug.Log($"[Butterflies] {flyers.Count} butterflies, one draw call. {report}{flowers.Count} flowers in the scene.");
    }
}
