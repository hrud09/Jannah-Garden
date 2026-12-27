using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Butterflies over the flowers of the main garden: one mesh and one draw call for all of them (see <see cref="Butterflies"/>).
/// They replace the pack's ButterflySpawnAreas, whose 13 cm butterflies flew up to 20 m above the ground, too small and
/// high to see, for about 165 draw calls. The old object stays in the scene, switched off and left out of builds.
/// </summary>
public static class GardenButterfliesBuilder
{
    private const string ObjectName = "Butterflies";
    private const int Grid = 7, JungleHomes = 12, MeadowHomes = 20;
    private const float Radius = 4f, HomeSpacing = 13f;

    [MenuItem("Jannah/Environment/Set Up Garden Butterflies")]
    public static void Build()
    {
        if (EditorApplication.isPlaying) { Debug.LogError("[Butterflies] Leave Play mode first."); return; }
        Transform env = GameObject.Find("Environment")?.transform;
        Terrain terrain = env != null ? env.GetComponentInChildren<Terrain>() : null;
        if (terrain == null) { Debug.LogError("[Butterflies] Open the Jannah Garden scene first."); return; }

        Transform old = env.Find(ObjectName);
        if (old != null) Object.DestroyImmediate(old.gameObject);
        Physics.SyncTransforms();

        Renderer lake = env.GetComponentsInChildren<Renderer>(true)
            .FirstOrDefault(r => r.sharedMaterial != null && r.sharedMaterial.shader.name == "Jannah/Environment/Lake Water");
        float Ground(float x, float z)
        {
            float y = terrain.SampleHeight(new Vector3(x, 0f, z)) + terrain.transform.position.y;
            if (lake == null) return y;
            Bounds b = lake.bounds;
            bool overLake = x > b.min.x && x < b.max.x && z > b.min.z && z < b.max.z;
            return overLake ? Mathf.Max(y, b.center.y) : y;
        }

        bool Walkable(Vector3 f) => f.x > 22f && f.x < 179f && f.z > 20f && f.z < 175f;
        var jungle = env.GetComponentsInChildren<InstancedSceneryRenderer>()
            .Where(s => s.data != null).SelectMany(s => OuterGardenButterfliesBuilder.Flowers(s.data))
            .Where(f => Walkable(f) && Mathf.Abs(f.y - Ground(f.x, f.z)) < 1.5f).ToList();
        var meadow = PaintedFlowers(terrain).Where(Walkable).ToList();

        var rng = new System.Random(20261227);
        var flyers = new List<Butterflies.Flyer>();
        var homes = new List<Vector3>();
        void AddHomes(List<Vector3> flowers, int wanted)
        {
            int limit = homes.Count + wanted;
            foreach (var g in flowers.GroupBy(f => new Vector2Int(Mathf.FloorToInt(f.x / 5f), Mathf.FloorToInt(f.z / 5f)))
                         .OrderByDescending(g => g.Count()).ThenBy(g => g.Key.x).ThenBy(g => g.Key.y))
            {
                if (homes.Count >= limit) break;
                Vector3 centre = g.Aggregate(Vector3.zero, (a, b) => a + b) / g.Count();
                Vector3 home = g.OrderBy(f => (f - centre).sqrMagnitude).First();
                if (homes.Any(h => new Vector2(h.x - home.x, h.z - home.z).magnitude < HomeSpacing)) continue;

                const float ext = Radius + Butterflies.GridMargin;
                var ground = new float[Grid * Grid];
                int blocked = 0;
                for (int gz = 0; gz < Grid; gz++)
                for (int gx = 0; gx < Grid; gx++)
                {
                    float x = home.x - ext + 2f * ext * gx / (Grid - 1), z = home.z - ext + 2f * ext * gz / (Grid - 1);
                    float y = Ground(x, z);
                    ground[gz * Grid + gx] = y;
                    if (Physics.CheckSphere(new Vector3(x, y + 1.6f, z), 0.4f, ~0, QueryTriggerInteraction.Ignore)) blocked++;
                }
                if (blocked > 6) continue; // a trunk, tent or wall is in the way

                homes.Add(home);
                for (int i = 0; i < 4; i++)
                    flyers.Add(new Butterflies.Flyer
                    {
                        home = home, radius = Radius, wingspan = Mathf.Lerp(0.3f, 0.48f, (float)rng.NextDouble()), variant = flyers.Count % 4,
                        tint = OuterGardenButterfliesBuilder.Tints[flyers.Count % 4], ground = ground,
                    });
            }
        }
        AddHomes(jungle, JungleHomes);
        AddHomes(meadow, MeadowHomes);
        if (flyers.Count == 0) { Debug.LogError("[Butterflies] No open flower patches found; nothing changed."); return; }

        OuterGardenButterfliesBuilder.CreateFlock(env, flyers, Grid, 0.7f, 2.4f, "Assets/Art/Jannah Look/Butterfly Wings.mat");

        Transform spawnAreas = env.Find("ButterflySpawnAreas");
        if (spawnAreas != null)
        {
            spawnAreas.gameObject.SetActive(false);
            spawnAreas.gameObject.tag = "EditorOnly";
        }
        AssetDatabase.SaveAssets();
        EditorSceneManager.MarkSceneDirty(env.gameObject.scene);
        Debug.Log($"[Butterflies] {flyers.Count} butterflies at {homes.Count} flower patches ({jungle.Count} jungle and {meadow.Count} meadow flowers), one draw call.");
    }

    /// <summary>Every flower painted onto the terrain as a detail.</summary>
    private static List<Vector3> PaintedFlowers(Terrain terrain)
    {
        TerrainData data = terrain.terrainData;
        Vector3 origin = terrain.transform.position;
        int w = data.detailWidth, h = data.detailHeight;
        var found = new List<Vector3>();
        for (int d = 0; d < data.detailPrototypes.Length; d++)
        {
            GameObject prefab = data.detailPrototypes[d].prototype;
            if (prefab == null || !prefab.name.StartsWith("Flower")) continue;
            int[,] cells = data.GetDetailLayer(0, 0, w, h, d);
            for (int z = 0; z < h; z++)
            for (int x = 0; x < w; x++)
            {
                if (cells[z, x] == 0) continue;
                var p = new Vector3(origin.x + (x + 0.5f) / w * data.size.x, 0f, origin.z + (z + 0.5f) / h * data.size.z);
                p.y = terrain.SampleHeight(p) + origin.y;
                found.Add(p);
            }
        }
        return found;
    }
}
