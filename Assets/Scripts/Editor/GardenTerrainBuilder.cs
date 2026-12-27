using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// Builds the Jannah Garden ground from <see cref="GardenTerrainDesign"/>: land shape, roads, paint and
/// plants, then moves everything that stands on the ground by the same amount the ground moved.
///
/// <para>Always starts from the untouched old terrain asset, so running it again never piles changes up.
/// The result goes to its own asset; the old one is still used by Zaman's working scene and is the way
/// back. Objects move by new ground minus the ground they stand on now, so a second run moves nothing.</para>
///
/// <para>The area map is updated here and not with Areas/Bake Area Map: the plain bake knows nothing of the
/// jungle being closed to building, nor of the Public Space standing between three areas.</para>
/// </summary>
public static class GardenTerrainBuilder
{
    private const string Dir = "Assets/Art/Jannah Garden Spring/Terrain";
    public const string OldTerrain = Dir + "/Jannah Garden Terrain Data (Spring).asset";
    public const string NewTerrain = Dir + "/Jannah Garden Terrain Data (Redesign).asset";
    private const string DesignPath = Dir + "/Garden Terrain Design.asset";
    private const string AreaMapPath = "Assets/Resources/Placement/GardenAreaMap.asset";
    private const string OldAreaCellsPath = Dir + "/Backup/Old Area Cells 2026-12-27.bytes";

    /// <summary>Metres the 16-bit heights are spread over. The old terrain used 600, which made 1.8 cm steps.</summary>
    private const float HeightRange = 40f;
    private const float Water = 3.94f;
    /// <summary>Ground this low inside the lake counts as water for building and walking.</summary>
    private const float WetLine = 4.39f;
    private const float Shoulder = 3f;
    // Inner faces of the boundary walls.
    private const float WallW = 22.9f, WallE = 178f, WallS = 20.9f, WallN = 175.4f;
    private static readonly Vector2 Waterfall = new Vector2(76.2f, 88f);

    public static string LastReport = "";

    private static int N;           // height points per side
    private static float C;         // metres between them
    private static float[] _roadEdge;   // metres outside the nearest road's edge (negative = on it)
    private static int[] _roadIndex;
    private static float[] _lakeOut, _lakeIn, _plazaOut, _plazaIn;

    [MenuItem("Jannah/Environment/Terrain Redesign/Rebuild Garden Terrain")]
    public static void Rebuild()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogError("[Garden terrain] Leave Play Mode first."); return; }
        GameObject land = GameObject.Find("LandTerrain");
        GameObject env = GameObject.Find("Environment");
        if (land == null || env == null) { Debug.LogError("[Garden terrain] Open the Jannah Garden scene first."); return; }

        var terrain = land.GetComponent<Terrain>();
        var old = AssetDatabase.LoadAssetAtPath<TerrainData>(OldTerrain);
        GardenTerrainDesign design = LoadDesign();
        var report = new StringBuilder();
        try
        {
            EditorUtility.DisplayProgressBar("Garden terrain", "Shaping the land", 0.1f);
            N = old.heightmapResolution; C = old.size.x / (N - 1);
            float[] before = Heights(terrain.terrainData);
            float[] source = Heights(old);
            float[] h = Shape(design, source, env.transform);

            TerrainData td = AssetDatabase.LoadAssetAtPath<TerrainData>(NewTerrain);
            if (td == null)
            {
                AssetDatabase.CopyAsset(OldTerrain, NewTerrain);
                td = AssetDatabase.LoadAssetAtPath<TerrainData>(NewTerrain);
            }
            td.size = new Vector3(old.size.x, HeightRange, old.size.z);
            var grid = new float[N, N];
            for (int i = 0; i < h.Length; i++) grid[i / N, i % N] = Mathf.Clamp01(h[i] / HeightRange);
            td.SetHeights(0, 0, grid);

            EditorUtility.DisplayProgressBar("Garden terrain", "Painting", 0.4f);
            Paint(design, td, h);
            report.AppendLine(Plants(old, td, h));
            terrain.terrainData = td;
            land.GetComponent<TerrainCollider>().terrainData = td;
            terrain.Flush();
            Physics.SyncTransforms();
            EditorUtility.SetDirty(td);

            EditorUtility.DisplayProgressBar("Garden terrain", "Re-seating the scenery", 0.6f);
            float[] after = Heights(td);
            var delta = new float[after.Length];
            for (int i = 0; i < delta.Length; i++) delta[i] = after[i] - before[i];
            report.AppendLine(Reseat(env.transform, before, delta));

            EditorUtility.DisplayProgressBar("Garden terrain", "Updating the area map", 0.8f);
            report.AppendLine(UpdateAreas(design, old, after));
            report.AppendLine(Measure(design, td));
            EditorSceneManager.MarkSceneDirty(land.scene);
            AssetDatabase.SaveAssets();
        }
        finally { EditorUtility.ClearProgressBar(); }
        LastReport = report.ToString();
        Debug.Log("[Garden terrain] " + LastReport);
    }

    [MenuItem("Jannah/Environment/Terrain Redesign/Reset Design To Defaults")]
    public static void ResetDesign()
    {
        GardenTerrainDesign d = LoadDesign();
        d.SetDefaults();
        EditorUtility.SetDirty(d);
        AssetDatabase.SaveAssetIfDirty(d);
    }

    private static GardenTerrainDesign LoadDesign()
    {
        var d = AssetDatabase.LoadAssetAtPath<GardenTerrainDesign>(DesignPath);
        if (d != null) return d;
        d = ScriptableObject.CreateInstance<GardenTerrainDesign>();
        d.SetDefaults();
        AssetDatabase.CreateAsset(d, DesignPath);
        return d;
    }

    // ------------------------------------------------------------------ land shape

    private static float[] Shape(GardenTerrainDesign design, float[] old, Transform env)
    {
        int n = N * N;
        FindPlaza(env);
        FindLake(old);

        // 1. The land without water: heights, hills, a little noise, the rim outside the walls.
        var softOld = new float[n];
        for (int i = 0; i < n; i++) softOld[i] = Mathf.Max(old[i], 4.5f);
        softOld = Blur(softOld, 5f);
        var land = new float[n];
        for (int i = 0; i < n; i++)
        {
            float x = X(i), z = Z(i);
            float sum = 0f, weight = 0f, far = 0f, farWeight = 0f;
            foreach (Vector3 a in design.heights)
            {
                float d2 = Sq(a.x - x) + Sq(a.y - z);
                float w = Mathf.Exp(-d2 / (2f * Sq(design.heightReach * 0.5f)));
                sum += w * a.z; weight += w;
                w = 1f / (Sq(d2) + 1e4f);
                far += w * a.z; farWeight += w;
            }
            float v = Mathf.Lerp(far / farWeight, sum / Mathf.Max(weight, 1e-6f), weight / (weight + 0.15f));
            foreach (Vector4 hill in design.hills) v += hill.z * Mathf.Exp(-(Sq(hill.x - x) + Sq(hill.y - z)) / (2f * Sq(hill.w * 0.75f)));
            v += (Mathf.PerlinNoise(x / 17f + 31f, z / 17f + 7f) - 0.5f) * 2f * design.noiseHeight;

            float outside = Mathf.Max(Mathf.Max(WallW - x, x - WallE), Mathf.Max(WallS - z, z - WallN));
            if (outside > 0f)
            {
                float ridge = design.rimHeight * (0.65f + 0.7f * Mathf.PerlinNoise(x / 26f + 5f, z / 26f + 3f))
                    * Smooth(outside / 11f) * (1f - 0.55f * Smooth((outside - 12f) / 10f));
                ridge *= Smooth((_plazaOut[i] - 5f) / 14f);
                float rim = Mathf.Max(v + ridge, softOld[i]);
                v = Mathf.Lerp(v, rim, Smooth(outside / 9f) * Smooth((_plazaOut[i] - 5f) / 10f));
            }
            land[i] = v;
        }
        land = Blur(land, 2f);
        for (int i = 0; i < n; i++)
        {
            land[i] = Mathf.Lerp(5.33f, land[i], Smooth((_plazaOut[i] - 1.2f) / 7f));
            foreach (Vector4 p in design.pads)
            {
                float d = Mathf.Sqrt(Sq(p.x - X(i)) + Sq(p.y - Z(i)));
                land[i] = Mathf.Lerp(p.z, land[i], Smooth((d - p.w) / 7f));
            }
        }

        // 2. Water: banks down to the old shoreline, and a soft bed.
        var h = (float[])land.Clone();
        float[] gorge = Blur(old, 0.5f);
        for (int i = 0; i < n; i++)
        {
            if (_lakeIn[i] > 0f) h[i] = Water - 3.75f * Shelf(_lakeIn[i] / 11f);
            else if (_lakeOut[i] < 11f)
            {
                float reach = Mathf.Lerp(8f, 11f, Smooth((Z(i) - 98f) / 14f));
                h[i] = Mathf.Lerp(Water, land[i], Shelf(_lakeOut[i] / reach));
            }
            float g = Mathf.Sqrt(Sq(X(i) - Waterfall.x) + Sq(Z(i) - Waterfall.y));
            if (g < 14f) h[i] = Mathf.Lerp(gorge[i], h[i], Smooth((g - 7.5f) / 6f));
        }

        // 3. Roads: level across, following the land without its bumps.
        float[] grade = Blur(land, 3.5f);
        NearestRoads(design, out Vector2[] centre);
        for (int i = 0; i < n; i++)
        {
            if (_roadEdge[i] >= Shoulder) continue;
            h[i] = Mathf.Lerp(Sample(grade, centre[i].x, centre[i].y), h[i], Smooth(_roadEdge[i] / Shoulder));
        }

        // 4. Hard facts: tents, the Public Space, and stairs that must not be buried.
        for (int i = 0; i < n; i++)
            foreach (Vector4 p in design.pads)
            {
                float d = Mathf.Sqrt(Sq(p.x - X(i)) + Sq(p.y - Z(i)));
                if (d < p.w + 2f) h[i] = Mathf.Lerp(p.z, h[i], Smooth((d - p.w) / 2f));
            }
        h = Blur(h, 0.45f);
        for (int i = 0; i < n; i++)
        {
            if (_plazaIn[i] > 1.2f) h[i] = old[i];      // hidden inside the building, as before
            else if (_plazaIn[i] > 0f || _plazaOut[i] < 1f) h[i] = 5.34f;
        }
        foreach (string stairs in new[] { "Water/Lake Stairs West", "Water/Lake Stairs East" }) KeepBelow(h, env.Find(stairs));
        return h;
    }

    /// <summary>Starts at a gentle slope and eases out: a beach, not a step.</summary>
    private static float Shelf(float t) { t = Mathf.Clamp01(t); return 0.5f * (t * t * (3f - 2f * t)) + 0.5f * t * (2f - t); }

    private static void FindPlaza(Transform env)
    {
        var walls = env.Find("Existing Decorations/Public Space").GetComponent<MeshCollider>();
        Bounds b = walls.bounds;
        var inside = new bool[N * N];
        for (int i = 0; i < inside.Length; i++)
        {
            float x = X(i), z = Z(i);
            if (x < b.min.x || x > b.max.x || z < b.min.z || z > b.max.z) continue;
            inside[i] = walls.Raycast(new Ray(new Vector3(x, b.max.y + 5f, z), Vector3.down), out _, 60f);
        }
        _plazaOut = Distance(inside);
        _plazaIn = Distance(inside.Select(v => !v).ToArray());
    }

    /// <summary>The lake is the old hollow below the water line, with its outline smoothed.</summary>
    private static void FindLake(float[] old)
    {
        var wet = new bool[N * N];
        var queue = new Queue<int>();
        int start = Index(97f, 112f);
        wet[start] = true; queue.Enqueue(start);
        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            foreach (int k in new[] { i - 1, i + 1, i - N, i + N })
                if (k >= 0 && k < wet.Length && !wet[k] && old[k] < Water) { wet[k] = true; queue.Enqueue(k); }
        }
        float[] soft = Blur(wet.Select(v => v ? 1f : 0f).ToArray(), 1f);
        wet = soft.Select(v => v > 0.5f).ToArray();
        _lakeOut = Distance(wet);
        _lakeIn = Distance(wet.Select(v => !v).ToArray());
    }

    private static void NearestRoads(GardenTerrainDesign design, out Vector2[] centre)
    {
        const float reach = 7f;
        _roadEdge = Enumerable.Repeat(999f, N * N).ToArray();
        _roadIndex = new int[N * N];
        centre = new Vector2[N * N];
        for (int r = 0; r < design.roads.Count; r++)
        {
            GardenTerrainDesign.Road road = design.roads[r];
            foreach (Vector2 p in GardenTerrainDesign.Centreline(road))
            {
                float span = road.width * 0.5f + reach;
                int x0 = Mathf.Max(0, Mathf.CeilToInt((p.x - span) / C)), x1 = Mathf.Min(N - 1, Mathf.FloorToInt((p.x + span) / C));
                int z0 = Mathf.Max(0, Mathf.CeilToInt((p.y - span) / C)), z1 = Mathf.Min(N - 1, Mathf.FloorToInt((p.y + span) / C));
                for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++)
                {
                    float e = Mathf.Sqrt(Sq(x * C - p.x) + Sq(z * C - p.y)) - road.width * 0.5f;
                    int i = z * N + x;
                    if (e >= _roadEdge[i]) continue;
                    _roadEdge[i] = e; centre[i] = p; _roadIndex[i] = r;
                }
            }
        }
    }

    /// <summary>Keeps the ground under a staircase's treads, falling away gently beside it.</summary>
    private static void KeepBelow(float[] h, Transform stairs)
    {
        Collider[] parts = stairs.GetComponentsInChildren<Collider>().Where(c => c.enabled && !c.isTrigger).ToArray();
        Bounds b = parts[0].bounds;
        foreach (Collider c in parts) b.Encapsulate(c.bounds);
        var tops = new List<Vector3>();
        for (float z = b.min.z; z <= b.max.z; z += 0.3f) for (float x = b.min.x; x <= b.max.x; x += 0.3f)
        {
            float top = float.NegativeInfinity;
            foreach (Collider c in parts)
                if (c.Raycast(new Ray(new Vector3(x, b.max.y + 1f, z), Vector3.down), out RaycastHit hit, 60f)) top = Mathf.Max(top, hit.point.y);
            if (!float.IsInfinity(top)) tops.Add(new Vector3(x, top, z));
        }
        for (int i = 0; i < h.Length; i++)
        {
            float x = X(i), z = Z(i);
            if (x < b.min.x - 4f || x > b.max.x + 4f || z < b.min.z - 4f || z > b.max.z + 4f) continue;
            float cap = float.MaxValue;
            foreach (Vector3 t in tops)
                cap = Mathf.Min(cap, t.y - 0.14f + 0.75f * Mathf.Max(0f, Mathf.Sqrt(Sq(t.x - x) + Sq(t.z - z)) - 0.45f));
            h[i] = Mathf.Max(0f, Mathf.Min(h[i], cap));
        }
    }

    // ------------------------------------------------------------------ paint and plants

    private static void Paint(GardenTerrainDesign design, TerrainData td, float[] h)
    {
        int res = td.alphamapResolution;
        float cell = td.size.x / res;
        var paint = new float[res, res, 4];
        for (int j = 0; j < res; j++) for (int i = 0; i < res; i++)
        {
            float x = (i + 0.5f) * cell, z = (j + 0.5f) * cell;
            int near = Index(x, z);
            float rough = Mathf.PerlinNoise(x * 0.9f, z * 0.9f) - 0.5f, broad = Mathf.PerlinNoise(x / 6f + 11f, z / 6f + 4f);
            float slope = td.GetSteepness((i + 0.5f) / res, (j + 0.5f) / res);
            float height = Sample(h, x, z);

            // Jungle floor and steep banks show some earth: always below the 0.35 that means "road".
            float jungle = Smooth((84f - z) / 14f) * Smooth((broad - 0.42f) / 0.3f) * 0.26f;
            float earth = Mathf.Max(jungle, 0.3f * Smooth((slope - 26f) / 12f));
            float sand = 0f, stone = 0f;

            float shore = Sample(_lakeOut, x, z), gorge = Vector2.Distance(new Vector2(x, z), Waterfall);
            bool south = z < 100f;
            float beach = south ? 1.2f : 2.6f;
            if (shore < beach + 2.5f)
            {
                sand = 1f - Smooth((shore + rough * 1.4f - beach * 0.4f) / (beach * 0.9f));
                if (south && height > Water - 0.3f) stone = 0.75f * Smooth((broad - 0.35f) / 0.25f) * (1f - Smooth((shore - 1.5f) / 2.5f));
            }
            if (gorge < 9f) sand *= 0.6f;

            // The Public Space stands on a stone apron.
            stone = Mathf.Max(stone, 1f - Smooth((Sample(_plazaOut, x, z) + rough * 0.5f - 0.7f) / 1.1f));

            float edge = Sample(_roadEdge, x, z);
            if (edge < 2f)
            {
                GardenTerrainDesign.Road road = design.roads[_roadIndex[near]];
                float w = 1f - Smooth((edge + rough * 0.45f + 0.35f) / 0.85f);
                if (road.surface == GardenTerrainDesign.Surface.Stone) { stone = Mathf.Max(stone, w); earth *= 1f - w; sand *= 1f - w; }
                else { earth = Mathf.Max(earth * (1f - w), w * (1f - stone)); sand *= 1f - w; }
            }

            float total = earth + sand + stone;
            if (total > 1f) { earth /= total; sand /= total; stone /= total; total = 1f; }
            paint[j, i, 0] = 1f - total; paint[j, i, 1] = earth; paint[j, i, 2] = sand; paint[j, i, 3] = stone;
        }
        td.SetAlphamaps(0, 0, paint);
    }

    /// <summary>
    /// Keeps the authored plants wherever they can still grow, fills the ground the old roads left bare, and
    /// lines the new roads with drifts of the flowers already growing nearby.
    /// </summary>
    private static string Plants(TerrainData old, TerrainData td, float[] h)
    {
        int res = td.detailResolution, kinds = old.detailPrototypes.Length;
        float cell = td.size.x / res;
        var rng = new System.Random(20261227);
        string[] names = old.detailPrototypes.Select(p => p.prototype != null ? p.prototype.name : "").ToArray();
        var layers = new int[kinds][,];
        for (int k = 0; k < kinds; k++) layers[k] = old.GetDetailLayer(0, 0, res, res, k);
        int[] grasses = Enumerable.Range(0, kinds).Where(k => names[k].StartsWith("Grass_")).ToArray();
        int[] flowers = Enumerable.Range(0, kinds).Where(k => names[k].StartsWith("Flower")).ToArray();
        float[,,] oldPaint = old.GetAlphamaps(0, 0, old.alphamapResolution, old.alphamapResolution);
        long beforeCount = 0, afterCount = 0; int added = 0;

        // Which flowers grow in each 20 m square, so new drifts match their surroundings.
        var local = new Dictionary<int, List<int>>();
        for (int k = 0; k < kinds; k++) for (int j = 0; j < res; j++) for (int i = 0; i < res; i++)
        {
            int v = layers[k][j, i];
            if (v == 0) continue;
            beforeCount += v;
            if (!flowers.Contains(k)) continue;
            int key = (int)(j * cell / 20f) * 100 + (int)(i * cell / 20f);
            if (!local.TryGetValue(key, out List<int> list)) local[key] = list = new List<int>();
            list.Add(k);
        }

        for (int j = 0; j < res; j++) for (int i = 0; i < res; i++)
        {
            float x = (i + 0.5f) * cell, z = (j + 0.5f) * cell;
            float edge = Sample(_roadEdge, x, z), height = Sample(h, x, z);
            bool wet = Sample(_lakeOut, x, z) < 1.2f && height < Water + 0.25f;
            bool blocked = edge < 0.25f || Sample(_plazaOut, x, z) < 1.2f;
            for (int k = 0; k < kinds; k++)
                if (layers[k][j, i] != 0 && (blocked || (wet && !names[k].StartsWith("Reeds")))) layers[k][j, i] = 0;
            if (blocked || wet) continue;

            bool wasRoad = oldPaint[Mathf.Min(j / 2, 511), Mathf.Min(i / 2, 511), 1] > 0.3f || oldPaint[Mathf.Min(j / 2, 511), Mathf.Min(i / 2, 511), 3] > 0.3f;
            double roll = rng.NextDouble();
            if (edge < 2.2f && z > 75f && Mathf.PerlinNoise(x / 4.5f + 50f, z / 4.5f + 20f) > 0.56f && roll < 0.05)
            {
                int key = (int)(z / 20f) * 100 + (int)(x / 20f);
                if (local.TryGetValue(key, out List<int> list)) { layers[list[rng.Next(list.Count)]][j, i] = 1; added++; continue; }
            }
            if ((wasRoad || edge < 1.6f) && roll < 0.055) { layers[grasses[rng.Next(grasses.Length)]][j, i] = 1; added++; }
        }
        for (int k = 0; k < kinds; k++)
        {
            foreach (int v in layers[k]) afterCount += v;
            td.SetDetailLayer(0, 0, k, layers[k]);
        }
        return $"Plants: {beforeCount} -> {afterCount} ({added} new along roads and on old road ground).";
    }

    // ------------------------------------------------------------------ everything standing on the ground

    private static string Reseat(Transform env, float[] before, float[] delta)
    {
        if (delta.Max(d => Mathf.Abs(d)) < 0.0005f) return "Scenery: the ground did not move.";
        int objects = 0, instances = 0;

        void Shift(Transform t)
        {
            foreach (Transform k in t)
            {
                Vector3 p = k.position;
                // Groups sit at the origin; what stands on the ground is inside them.
                if (p.sqrMagnitude < 0.01f) { Shift(k); continue; }
                if (!OnTerrain(p.x, p.z)) continue;
                k.position = p + Vector3.up * Sample(delta, p.x, p.z);
                objects++;
            }
        }
        foreach (string group in new[] { "Jungle", "Scattered Foliage", "Spring Isles Dressing/Colliders" })
        {
            Transform t = env.Find(group);
            if (t != null) Shift(t);
        }
        foreach (Transform rabbit in env.Find("Jungle Wildlife"))
        {
            Vector3 p = rabbit.position;
            rabbit.position = new Vector3(p.x, Sample(before, p.x, p.z) + Sample(delta, p.x, p.z), p.z);
        }
        Transform look = env.Find("Jannah Look");
        if (look != null)
            foreach (Transform k in look)
                if (k.name.Contains("Giant Tree") && k.position.sqrMagnitude > 0.01f)
                    k.position += Vector3.up * Sample(delta, k.position.x, k.position.z);

        foreach (InstancedSceneryRenderer r in env.GetComponentsInChildren<InstancedSceneryRenderer>(true))
        {
            if (r.data == null) continue;
            instances += ShiftInstances(r.data, before, delta);
            if (r.isActiveAndEnabled) r.Load();
        }

        // Meshes baked in world space.
        if (look != null)
        {
            ShiftMesh(look.Find("Spring"), p => OnTerrain(p.x, p.z) ? Sample(delta, p.x, p.z) : 0f);
            Transform tree = look.Find("Giant Tree"), glow = look.Find("Giant Tree Glow");
            if (tree != null) ShiftMesh(glow, p => Sample(delta, tree.position.x, tree.position.z));
        }
        // The far lands start from the terrain's edge height and let go of it over 70 m.
        Transform far = env.Find("Spring Isles Dressing/Far Lands");
        if (far != null)
            foreach (MeshFilter f in far.GetComponentsInChildren<MeshFilter>(true))
                ShiftMesh(f.transform, p =>
                {
                    float vx = p.x - 100f, vz = p.z - 100f, reach = Mathf.Max(Mathf.Abs(vx), Mathf.Abs(vz));
                    if (reach < 100f) return Sample(delta, p.x, p.z);
                    float k = 100f / reach, s = new Vector2(vx, vz).magnitude * (1f - k);
                    return Sample(delta, 100f + vx * k, 100f + vz * k) * (1f - Mathf.SmoothStep(0f, 1f, s / 70f));
                });
        return $"Scenery: moved {objects} objects and {instances} instanced plants, trees and rocks with the ground.";
    }

    private static int ShiftInstances(InstancedSceneryData data, float[] before, float[] delta)
    {
        Matrix4x4[] m = data.DecodeMatrices();
        if (m == null) return 0;
        var moved = new float[m.Length];
        int count = 0;
        for (int i = 0; i < m.Length; i++)
        {
            float x = m[i].m03, z = m[i].m23;
            if (!OnTerrain(x, z)) continue;
            // Water lilies float: they stay with the water, not the bed.
            if (Mathf.Abs(m[i].m13 - Water) < 0.35f && Sample(before, x, z) < Water - 0.15f) continue;
            moved[i] = Sample(delta, x, z);
            m[i].m13 += moved[i];
            count++;
        }
        for (int c = 0; c < data.cells.Length; c++)
        {
            InstancedSceneryData.Cell cell = data.cells[c];
            float lo = float.MaxValue, hi = float.MinValue;
            for (int slot = 0; slot < 4; slot++)
                for (int r = cell.First(slot); r < cell.First(slot) + cell.Count(slot); r++)
                    for (int i = data.ranges[r].start; i < data.ranges[r].start + data.ranges[r].count; i++)
                    { lo = Mathf.Min(lo, moved[i]); hi = Mathf.Max(hi, moved[i]); }
            if (lo > hi) continue;
            Vector3 min = cell.bounds.min, max = cell.bounds.max;
            min.y += lo; max.y += hi;
            cell.bounds.SetMinMax(min, max);
            data.cells[c] = cell;
        }
        for (int s = 0; data.sectors != null && s < data.sectors.Length; s++)
        {
            InstancedSceneryData.Sector sector = data.sectors[s];
            if (sector.cellCount == 0) continue;
            sector.bounds = data.cells[sector.firstCell].bounds;
            for (int c = 1; c < sector.cellCount; c++) sector.bounds.Encapsulate(data.cells[sector.firstCell + c].bounds);
            data.sectors[s] = sector;
        }
        data.EncodeMatrices(new List<Matrix4x4>(m));
        EditorUtility.SetDirty(data);
        return count;
    }

    private static void ShiftMesh(Transform holder, Func<Vector3, float> shift)
    {
        MeshFilter f = holder != null ? holder.GetComponent<MeshFilter>() : null;
        if (f == null || f.sharedMesh == null) return;
        Mesh mesh = f.sharedMesh;
        bool readable = mesh.isReadable;
        if (!readable) SetReadable(mesh, true);
        Vector3[] v = mesh.vertices;
        Bounds bounds = mesh.bounds; // the far lands' are oversized on purpose: only ever grow them
        for (int i = 0; i < v.Length; i++) { v[i].y += shift(v[i]); bounds.Encapsulate(v[i]); }
        mesh.vertices = v;
        mesh.bounds = bounds;
        if (!readable) SetReadable(mesh, false);
        EditorUtility.SetDirty(mesh);
    }

    private static void SetReadable(Mesh mesh, bool on)
    {
        var so = new SerializedObject(mesh);
        so.FindProperty("m_IsReadable").boolValue = on;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    // ------------------------------------------------------------------ unlockable areas

    /// <summary>
    /// Refills the area grid from the new roads. Every pocket goes to the area that covered most of it
    /// before, so ids, numbers, names, limits and players' unlocks stay as they are.
    /// </summary>
    private static string UpdateAreas(GardenTerrainDesign design, TerrainData old, float[] h)
    {
        var map = AssetDatabase.LoadAssetAtPath<GardenAreaMap>(AreaMapPath);
        int res = map.resolution, n = res * res;
        if (!File.Exists(OldAreaCellsPath)) { File.WriteAllBytes(OldAreaCellsPath, map.cells); AssetDatabase.ImportAsset(OldAreaCellsPath); }
        byte[] was = File.ReadAllBytes(OldAreaCellsPath);
        float cell = map.size.x / res;
        float[,,] oldPaint = old.GetAlphamaps(0, 0, res, res);
        float[] oldHeights = Heights(old);

        var barrier = new bool[n]; var jungle = new bool[n];
        for (int i = 0; i < n; i++)
        {
            float x = (i % res + 0.5f) * cell, z = (i / res + 0.5f) * cell;
            GardenTerrainDesign.Road road = design.roads[_roadIndex[Index(x, z)]];
            bool onRoad = Sample(_roadEdge, x, z) < 0.05f && road.dividesAreas;
            bool water = Sample(_lakeOut, x, z) < 12f && Sample(h, x, z) <= WetLine;
            barrier[i] = onRoad || water || Sample(_plazaOut, x, z) < 0.3f;
            // The jungle is ground that was closed to building without being road or water.
            jungle[i] = was[i] == 0 && z < 104f && oldPaint[i / res, i % res, 1] <= 0.35f && Sample(oldHeights, x, z) > WetLine;
        }

        var label = new int[n];
        var votes = new List<int[]> { null };
        var edge = new List<bool> { false };
        var queue = new Queue<int>();
        for (int s = 0; s < n; s++)
        {
            if (barrier[s] || label[s] != 0) continue;
            int id = votes.Count;
            votes.Add(new int[map.areas.Count + 1]); edge.Add(false);
            label[s] = id; queue.Enqueue(s);
            while (queue.Count > 0)
            {
                int c = queue.Dequeue(), cx = c % res, cz = c / res;
                votes[id][was[c]]++;
                if (cx == 0 || cz == 0 || cx == res - 1 || cz == res - 1) edge[id] = true;
                if (cx > 0) Visit(c - 1); if (cx < res - 1) Visit(c + 1); if (cz > 0) Visit(c - res); if (cz < res - 1) Visit(c + res);
                void Visit(int k) { if (!barrier[k] && label[k] == 0) { label[k] = id; queue.Enqueue(k); } }
            }
        }

        var cells = new byte[n];
        var count = new int[map.areas.Count + 1];
        var sum = new Vector2[map.areas.Count + 1];
        for (int i = 0; i < n; i++)
        {
            int l = label[i];
            if (l == 0 || edge[l] || jungle[i]) continue;
            int best = 0;
            for (int a = 1; a < votes[l].Length; a++) if (votes[l][a] > (best == 0 ? 0 : votes[l][best])) best = a;
            cells[i] = (byte)best;
            count[best]++;
            sum[best] += new Vector2((i % res + 0.5f) * cell, (i / res + 0.5f) * cell);
        }

        var report = new StringBuilder("Areas: ");
        for (int a = 1; a <= map.areas.Count; a++)
        {
            GardenAreaDefinition def = map.areas[a - 1];
            if (count[a] == 0) { report.Append($"AREA {def.number} IS LOST; "); continue; }
            float[] inside = Distance(cells.Select(v => v != a).ToArray(), res, cell);
            int deepest = Array.IndexOf(inside, inside.Max());
            Vector2 centroid = sum[a] / count[a];
            float size = count[a] * cell * cell;
            report.Append($"{def.number}: {def.squareMetres:F0}->{size:F0} m2, centre moved {Vector2.Distance(def.centroid, centroid):F1} m; ");
            def.centroid = centroid;
            def.squareMetres = size;
            def.labelAnchor = new Vector2((deepest % res + 0.5f) * cell, (deepest / res + 0.5f) * cell);
        }
        map.cells = cells;
        EditorUtility.SetDirty(map);
        return report.ToString();
    }

    // ------------------------------------------------------------------ measuring

    [MenuItem("Jannah/Environment/Terrain Redesign/Measure Garden Terrain")]
    public static void MeasureMenu()
    {
        LastReport = Measure(LoadDesign(), GameObject.Find("LandTerrain").GetComponent<Terrain>().terrainData);
        Debug.Log("[Garden terrain] " + LastReport);
    }

    private static string Measure(GardenTerrainDesign design, TerrainData td)
    {
        var s = new StringBuilder();
        float worst = 0f; string where = "";
        foreach (GardenTerrainDesign.Road road in design.roads)
        {
            List<Vector2> line = GardenTerrainDesign.Centreline(road);
            for (int i = 0; i + 6 < line.Count; i++)
            {
                Vector2 a = line[i], b = line[i + 6];
                float run = Vector2.Distance(a, b);
                if (run < 0.5f) continue;
                float g = Mathf.Atan(Mathf.Abs(At(td, a) - At(td, b)) / run) * Mathf.Rad2Deg;
                if (g > worst) { worst = g; where = $"{road.name} at ({a.x:F0}, {a.y:F0})"; }
                if (a.x < WallW || a.x > WallE || a.y < WallS || (a.y > WallN && (a.x < 114f || a.x > 126f))) s.AppendLine($"OUTSIDE THE WALLS: {road.name} at {a}");
            }
        }
        int res = td.alphamapResolution, roads = 0, steepRoads = 0, open = 0, steepOpen = 0;
        float[,,] p = td.GetAlphamaps(0, 0, res, res);
        for (int j = 0; j < res; j++) for (int i = 0; i < res; i++)
        {
            float u = (i + 0.5f) / res, v = (j + 0.5f) / res, x = u * td.size.x, z = v * td.size.z;
            if (x < 23f || x > 178f || z < 21f || z > 175f) continue;
            float slope = td.GetSteepness(u, v);
            if (p[j, i, 1] > 0.35f) { roads++; if (slope > 15f) steepRoads++; }
            else if (p[j, i, 2] < 0.5f && p[j, i, 3] < 0.3f && td.GetInterpolatedHeight(u, v) > 4.4f) { open++; if (slope > 30f) steepOpen++; }
        }
        s.Append($"Steepest walk along a road {worst:F1} deg ({where}); road steeper than 15 deg {100f * steepRoads / roads:F1}%; open ground over 30 deg {100f * steepOpen / open:F1}%.");
        return s.ToString();
    }

    private static float At(TerrainData td, Vector2 p) => td.GetInterpolatedHeight(p.x / td.size.x, p.y / td.size.z);

    // ------------------------------------------------------------------ grid helpers

    private static float X(int i) => i % N * C;
    private static float Z(int i) => i / N * C;
    private static float Sq(float v) => v * v;
    private static float Smooth(float t) { t = Mathf.Clamp01(t); return t * t * (3f - 2f * t); }
    private static bool OnTerrain(float x, float z) => x >= 0f && z >= 0f && x <= (N - 1) * C && z <= (N - 1) * C;
    private static int Index(float x, float z) =>
        Mathf.Clamp(Mathf.RoundToInt(z / C), 0, N - 1) * N + Mathf.Clamp(Mathf.RoundToInt(x / C), 0, N - 1);

    private static float[] Heights(TerrainData td)
    {
        int n = td.heightmapResolution;
        float[,] g = td.GetHeights(0, 0, n, n);
        var h = new float[n * n];
        for (int i = 0; i < h.Length; i++) h[i] = g[i / n, i % n] * td.size.y;
        return h;
    }

    private static float Sample(float[] g, float x, float z)
    {
        float fx = Mathf.Clamp(x / C, 0f, N - 1.001f), fz = Mathf.Clamp(z / C, 0f, N - 1.001f);
        int i = (int)fx, j = (int)fz;
        fx -= i; fz -= j;
        int k = j * N + i;
        return Mathf.Lerp(Mathf.Lerp(g[k], g[k + 1], fx), Mathf.Lerp(g[k + N], g[k + N + 1], fx), fz);
    }

    private static float[] Blur(float[] src, float sigmaMetres)
    {
        float sigma = sigmaMetres / C;
        int r = Mathf.Max(1, Mathf.CeilToInt(sigma * 2.5f));
        var w = new float[2 * r + 1];
        float total = 0f;
        for (int k = -r; k <= r; k++) total += w[k + r] = Mathf.Exp(-k * k / (2f * sigma * sigma));
        var tmp = new float[src.Length]; var dst = new float[src.Length];
        for (int z = 0; z < N; z++) for (int x = 0; x < N; x++)
        {
            float s = 0f;
            for (int k = -r; k <= r; k++) s += w[k + r] * src[z * N + Mathf.Clamp(x + k, 0, N - 1)];
            tmp[z * N + x] = s / total;
        }
        for (int z = 0; z < N; z++) for (int x = 0; x < N; x++)
        {
            float s = 0f;
            for (int k = -r; k <= r; k++) s += w[k + r] * tmp[Mathf.Clamp(z + k, 0, N - 1) * N + x];
            dst[z * N + x] = s / total;
        }
        return dst;
    }

    private static float[] Distance(bool[] seeds) => Distance(seeds, N, C);

    /// <summary>Metres from each point to the nearest seed: each point inherits its neighbours' nearest seed.</summary>
    private static float[] Distance(bool[] seeds, int n, float cell)
    {
        var from = new int[n * n]; var d = new float[n * n];
        for (int i = 0; i < d.Length; i++) { from[i] = seeds[i] ? i : -1; d[i] = seeds[i] ? 0f : 1e6f; }
        for (int pass = 0; pass < 2; pass++)
        {
            int step = pass == 0 ? 1 : -1, first = pass == 0 ? 0 : n - 1;
            for (int z = first; z >= 0 && z < n; z += step) for (int x = first; x >= 0 && x < n; x += step)
            {
                int i = z * n + x;
                for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++)
                {
                    int xx = x + dx, zz = z + dz;
                    if (xx < 0 || zz < 0 || xx >= n || zz >= n) continue;
                    int s = from[zz * n + xx];
                    if (s < 0) continue;
                    float m = Mathf.Sqrt(Sq(x - s % n) + Sq(z - s / n)) * cell;
                    if (m < d[i]) { d[i] = m; from[i] = s; }
                }
            }
        }
        return d;
    }
}
