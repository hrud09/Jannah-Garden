using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

/// <summary>
/// Butterflies for Outer Garden V2: they live over the flower patches, and round the lookout and the ring platform.
/// All of them are one mesh and one draw call (see <see cref="Butterflies"/>).
/// Replaces the pack's ButterflySpawnArea prefabs, which showed at most 15 tiny butterflies in the whole map and hid
/// each one between flights.
/// </summary>
public static class OuterGardenButterfliesBuilder
{
    private const string ObjectName = "Butterflies";
    private const string WingAtlas = "Assets/Art/Cloud Garden/Textures/CG_Butterfly.png";
    private const int Grid = 7;
    private const int MaxFlowerHomes = 46;

    // The wing atlas is pastel and the bloom washes it out further: these deepen each of its four wings
    // (rose, blue, lemon, pearl).
    internal static readonly Color[] Tints = { new Color(1f, 0.6f, 0.8f), new Color(0.5f, 0.8f, 1f), new Color(1f, 0.72f, 0.35f), new Color(0.85f, 0.7f, 1f) };

    [MenuItem("Tools/Environment/Outer Garden V2/Build Butterflies")]
    public static void BuildInOpenScene()
    {
        var scene = EditorSceneManager.GetActiveScene();
        if (scene.path != OuterGardenV2Builder.ScenePath) { Debug.LogError("[Butterflies] Open '" + OuterGardenV2Builder.ScenePath + "' first."); return; }
        var root = scene.GetRootGameObjects().Select(r => r.transform.Find("Outer Garden V2")).FirstOrDefault(t => t != null);
        if (root == null) { Debug.LogError("[Butterflies] No 'Outer Garden V2' object: build the scene first."); return; }
        Build(root);
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
    }

    public static void Build(Transform parent)
    {
        var old = parent.Find(ObjectName);
        if (old) Object.DestroyImmediate(old.gameObject);
        Physics.SyncTransforms();

        var terrain = Terrain.activeTerrain;
        var rng = new System.Random(20261224);
        float U(float lo, float hi) => lo + (float)rng.NextDouble() * (hi - lo);
        var flyers = new List<Butterflies.Flyer>();
        var homes = new List<Vector3>();

        // rayTop: how far above the home a surface still counts as ground (rocks yes, the ring's arch no).
        bool AddHome(Vector3 home, int count, float radius, float rayTop, bool mustBeOpen)
        {
            float ext = radius + Butterflies.GridMargin;
            var ground = new float[Grid * Grid];
            int blocked = 0;
            for (int gz = 0; gz < Grid; gz++)
            for (int gx = 0; gx < Grid; gx++)
            {
                float x = home.x - ext + 2f * ext * gx / (Grid - 1), z = home.z - ext + 2f * ext * gz / (Grid - 1);
                // Over a drop they stay near the home's level instead of diving down the cliff.
                float y = Mathf.Max(Surface(terrain, x, z, home.y + rayTop), home.y - 1.5f);
                ground[gz * Grid + gx] = y;
                if (Physics.CheckSphere(new Vector3(x, y + 1.6f, z), 0.4f, ~0, QueryTriggerInteraction.Ignore)) blocked++;
            }
            if (mustBeOpen && blocked > 6) return false; // tree trunks or a rock wall in the way
            for (int i = 0; i < count; i++)
            {
                flyers.Add(new Butterflies.Flyer
                {
                    home = home, radius = radius, wingspan = U(0.6f, 0.95f), variant = flyers.Count % 4,
                    tint = Tints[flyers.Count % 4], ground = ground,
                });
            }
            homes.Add(home);
            return true;
        }

        // Where the player starts: in view straight away.
        foreach (var p in new[] { new Vector2(5f, -41f), new Vector2(10f, -40f), new Vector2(8f, -44f) })
        {
            float y = Surface(terrain, p.x, p.y, terrain.SampleHeight(new Vector3(p.x, 0f, p.y)) + terrain.transform.position.y + 3f);
            AddHome(new Vector3(p.x, y, p.y), 4, 5f, 3f, false);
        }

        var ring = parent.Find("Moss Ring Platform");
        if (ring) AddHome(ring.position, 8, 6f, 2f, false);

        // The flower patches, thickest first, close together in the gorge and sparser in the outer forest.
        var flowers = Flowers(parent.Find("Scenery (GPU Instanced)").GetComponent<InstancedSceneryRenderer>().data);
        var patches = flowers
            .Where(f => Mathf.Abs(f.x) < OuterGardenV2Builder.PlayHalf - 6f && Mathf.Abs(f.z) < OuterGardenV2Builder.PlayHalf - 6f)
            .GroupBy(f => new Vector2Int(Mathf.FloorToInt(f.x / 5f), Mathf.FloorToInt(f.z / 5f)))
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key.x).ThenBy(g => g.Key.y);
        int flowerHomes = 0;
        foreach (var g in patches)
        {
            if (flowerHomes >= MaxFlowerHomes) break;
            Vector3 centre = g.Aggregate(Vector3.zero, (a, b) => a + b) / g.Count();
            Vector3 at = g.OrderBy(f => (f - centre).sqrMagnitude).First();
            float spacing = Mathf.Abs(at.x) < 45f ? 11f : 22f;
            if (homes.Any(h => new Vector2(h.x - at.x, h.z - at.z).sqrMagnitude < spacing * spacing)) continue;
            if (AddHome(at, g.Count() > 4 ? 4 : 2, 4f, 3f, true)) flowerHomes++;
        }

        // Above the ferns, up to the player's eye level.
        CreateFlock(parent, flyers, Grid, 1.4f, 4.6f, OuterGardenV2Builder.Art + "/Materials/V2 Butterfly Wings.mat");
        AssetDatabase.SaveAssets();
        Debug.Log($"[Butterflies] {flyers.Count} butterflies at {homes.Count} homes ({flowerHomes} flower patches, from {flowers.Count} flowers), one draw call.");
    }

    /// <summary>The "Butterflies" object: one mesh, one draw call. Also used by the other gardens' builders.</summary>
    internal static void CreateFlock(Transform parent, List<Butterflies.Flyer> flyers, int grid, float minHeight, float maxHeight, string materialPath)
    {
        var go = new GameObject(ObjectName);
        go.SetActive(false); // the flock builds its mesh when enabled, once it has its flyers
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>();
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = WingMaterial(materialPath);
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        mr.lightProbeUsage = LightProbeUsage.Off;
        mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
        var flock = go.AddComponent<Butterflies>();
        flock.flyers = flyers.ToArray();
        flock.gridSize = grid;
        flock.minHeight = minHeight;
        flock.maxHeight = maxHeight;
        if (RenderSettings.sun) flock.toSun = -RenderSettings.sun.transform.forward;
        go.SetActive(true);
    }

    /// <summary>Top of the terrain, water, rocks or stairs below <paramref name="top"/>.</summary>
    private static float Surface(Terrain terrain, float x, float z, float top)
    {
        float land = terrain.SampleHeight(new Vector3(x, 0f, z)) + terrain.transform.position.y;
        if (land >= top) return land;
        if (Physics.Raycast(new Vector3(x, top, z), Vector3.down, out var hit, 60f, ~0, QueryTriggerInteraction.Ignore) && !(hit.collider is CharacterController))
            return Mathf.Max(land, hit.point.y);
        return land;
    }

    /// <summary>Positions of every flower and flowering bush in the baked scenery.</summary>
    internal static List<Vector3> Flowers(InstancedSceneryData data)
    {
        var matrices = data.DecodeMatrices();
        var found = new Dictionary<Vector3Int, Vector3>(); // the same flower is listed once per LOD and submesh
        foreach (var range in data.ranges)
        {
            var mesh = data.batches[range.batch].mesh;
            if (!mesh || !(mesh.name.StartsWith("Flower") || mesh.name.StartsWith("TSI_Flower") || mesh.name.StartsWith("TSI_Blossom_Bush"))) continue;
            for (int i = range.start; i < range.start + range.count; i++)
            {
                Vector3 p = matrices[i].GetColumn(3);
                found[Vector3Int.RoundToInt(p * 4f)] = p;
            }
        }
        return found.Values.ToList();
    }

    private static Material WingMaterial(string path)
    {
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(Shader.Find("Jannah/Environment/Sky Particle"));
            AssetDatabase.CreateAsset(mat, path);
        }
        mat.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(WingAtlas));
        mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        EditorUtility.SetDirty(mat);
        return mat;
    }
}
