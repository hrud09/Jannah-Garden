using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// The "before" record for the terrain redesign (Docs/Jannah_Garden_Terrain_Redesign_Plan.md), and the
/// tool that takes the same pictures and measurements again afterwards.
///
/// <para>The old ground heights are kept because saved gardens store each item's world height: when the
/// ground changes, an item is moved by new ground minus old ground, and this file is the old ground.</para>
/// </summary>
public static class GardenTerrainBaseline
{
    public const string HeightsPath = "Assets/Art/Jannah Garden Spring/Terrain/Backup/Old Ground Heights 2026-12-27.bytes";
    private const string AreaMapPath = "Assets/Resources/Placement/GardenAreaMap.asset";
    private const string ReportFolder = "Docs/Terrain_Reference";
    /// <summary>Unity stores terrain heights as 0..32766 of the terrain's height range.</summary>
    private const float HeightSteps = 32766f;
    /// <summary>A terrain patch is 16 x 16 quads at every detail level.</summary>
    private const int PatchTriangles = 512;
    /// <summary>What the main camera draws in the garden.</summary>
    private const int MainCameraMask = 1379383;

    public static string LastReport = "";

    private struct View
    {
        public string name; public float x, z, pitch, yaw;
        /// <summary>World height of the camera, or 0 for a player's eyes 1.65 m above the ground.</summary>
        public float y;
        public bool map;
        public View(string name, float x, float z, float pitch, float yaw, float y = 0f, bool map = false)
        { this.name = name; this.x = x; this.z = z; this.pitch = pitch; this.yaw = yaw; this.y = y; this.map = map; }
    }

    private static readonly View[] Views =
    {
        new View("00_map", 100, 100, 90, 0, 90, true),
        new View("01_air_from_south", 100, -20, 32, 0, 60),
        new View("02_air_from_north", 100, 220, 32, 180, 60),
        new View("03_public_space_to_lake", 120, 134, 8, 200),
        new View("04_lake_to_public_space", 124, 121, 0, 355),
        new View("05_lake_south_bank", 100, 134, 8, 180),
        new View("06_lake_from_west", 66, 112, 6, 90),
        new View("07_waterfall", 70, 101, 4, 155),
        new View("08_emerald_majlis", 60, 113, 6, 230),
        new View("09_saffron_majlis", 153, 113, 4, 115),
        new View("10_indigo_majlis", 45, 165, 4, 310),
        new View("11_jungle_road", 100, 42, 4, 0),
        new View("12_east_meadow", 160, 140, 4, 300),
        new View("13_west_garden", 42, 134, 4, 60),
    };

    /// <summary>Saves the old heights. Refuses to overwrite: after the redesign the old ground exists nowhere else.</summary>
    [MenuItem("Jannah/Environment/Terrain Redesign/Back Up Old Ground")]
    public static void BackUp()
    {
        if (!Ready(out Terrain terrain)) return;
        if (File.Exists(HeightsPath)) { Report("Old ground is already backed up; not overwriting it."); return; }
        TerrainData td = terrain.terrainData;
        int n = td.heightmapResolution;
        float[,] h = td.GetHeights(0, 0, n, n);
        using (var w = new BinaryWriter(File.Create(HeightsPath)))
        {
            w.Write(n); w.Write(td.size.x); w.Write(td.size.y); w.Write(td.size.z);
            for (int z = 0; z < n; z++) for (int x = 0; x < n; x++) w.Write((ushort)Mathf.RoundToInt(h[z, x] * HeightSteps));
        }
        AssetDatabase.ImportAsset(HeightsPath);
        Report($"Backed up {n}x{n} heights. " + Compare(terrain));
    }

    [MenuItem("Jannah/Environment/Terrain Redesign/Compare Ground With Backup")]
    public static void CompareWithBackup()
    {
        if (Ready(out Terrain terrain)) Report(Compare(terrain));
    }

    private static string Compare(Terrain terrain)
    {
        TerrainData td = terrain.terrainData;
        using (var r = new BinaryReader(File.OpenRead(HeightsPath)))
        {
            int n = r.ReadInt32(); r.ReadSingle(); float sizeY = r.ReadSingle(); r.ReadSingle();
            if (n != td.heightmapResolution) return $"Backup is {n}, terrain is {td.heightmapResolution}: different resolutions.";
            float[,] h = td.GetHeights(0, 0, n, n);
            float worst = 0f; int changed = 0;
            for (int z = 0; z < n; z++) for (int x = 0; x < n; x++)
            {
                float d = Mathf.Abs(r.ReadUInt16() / HeightSteps * sizeY - h[z, x] * td.size.y);
                worst = Mathf.Max(worst, d);
                if (d > 0.001f) changed++;
            }
            return $"Against the backup: {changed} of {n * n} points differ by more than 1 mm, largest {worst * 1000f:F2} mm.";
        }
    }

    /// <summary>
    /// Writes today's size-derived item limit into every area that has none, so a new area size cannot
    /// lower how much a player may place there. Changes no limit's value.
    /// </summary>
    [MenuItem("Jannah/Environment/Terrain Redesign/Freeze Area Item Limits")]
    public static void FreezeLimits()
    {
        var map = AssetDatabase.LoadAssetAtPath<GardenAreaMap>(AreaMapPath);
        if (map == null) { Report("No area map at " + AreaMapPath); return; }
        var sb = new StringBuilder("Item limits: ");
        foreach (GardenAreaDefinition a in map.InNumberOrder())
        {
            int before = map.PlacementLimitFor(a);
            a.placementLimit = before;
            sb.Append($"area {a.number} = {before}{(map.PlacementLimitFor(a) == before ? "" : " CHANGED")}; ");
        }
        EditorUtility.SetDirty(map);
        AssetDatabase.SaveAssetIfDirty(map);
        Report(sb.ToString());
    }

    [MenuItem("Jannah/Environment/Terrain Redesign/Capture Reference Views (Before)")]
    public static void CaptureBefore() => Capture("Before");

    [MenuItem("Jannah/Environment/Terrain Redesign/Capture Reference Views (After)")]
    public static void CaptureAfter() => Capture("After");

    /// <summary>
    /// Pictures from fixed spots, plus an estimate of the ground's own triangles in each. Estimated from
    /// Unity's per-patch height error, because the editor's render counters read zero for manual renders.
    /// </summary>
    private static void Capture(string label)
    {
        if (!Ready(out Terrain terrain)) return;
        string folder = $"{ReportFolder}/{label}";
        Directory.CreateDirectory(folder);

        var go = new GameObject("__terrain_reference") { hideFlags = HideFlags.HideAndDontSave };
        var cam = go.AddComponent<Camera>();
        cam.enabled = false; cam.fieldOfView = 60f; cam.nearClipPlane = 0.3f; cam.farClipPlane = 600f;
        bool fog = RenderSettings.fog;
        var csv = new StringBuilder("view,camera_height,ground_patches_estimate,ground_triangles_estimate\n");
        try
        {
            foreach (View v in Views)
            {
                float y = v.y > 0f ? v.y : terrain.SampleHeight(new Vector3(v.x, 0, v.z)) + terrain.transform.position.y + 1.65f;
                go.transform.SetPositionAndRotation(new Vector3(v.x, y, v.z), Quaternion.Euler(v.pitch, v.yaw, 0));
                cam.orthographic = v.map; cam.orthographicSize = 100f;
                RenderSettings.fog = fog && !v.map;
                cam.cullingMask = MainCameraMask;
                Save(cam, v.map ? 1000 : 1280, v.map ? 1000 : 720, $"{folder}/{v.name}.jpg");

                int patches = EstimatePatches(terrain, cam);
                csv.AppendLine($"{v.name},{y:F2},{patches},{patches * PatchTriangles}");
            }
        }
        finally
        {
            RenderSettings.fog = fog;
            Object.DestroyImmediate(go);
        }
        SceneViewCostProbe.Measure();
        csv.AppendLine("# " + SceneViewCostProbe.LastReport);
        File.WriteAllText($"{folder}/costs.csv", csv.ToString());
        Report($"Captured {Views.Length} views to {folder}\n{csv}");
    }

    /// <summary>
    /// Ground patches in view, choosing each patch's detail the way terrain LOD does: split it while its
    /// height error would show as more than the terrain's pixel error on a 720-pixel-high screen.
    /// </summary>
    private static int EstimatePatches(Terrain terrain, Camera cam)
    {
        TerrainData td = terrain.terrainData;
        float[] error = td.GetMaximumHeightError();
        PatchExtents[] extents = td.GetPatchMinMaxHeights();
        Plane[] planes = GeometryUtility.CalculateFrustumPlanes(cam);
        float pixelsPerRadian = 720f / (2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad));
        int finest = (td.heightmapResolution - 1) / 16;
        Vector3 eye = cam.transform.position;

        // Patches are stored finest level first, each level row by row along Z.
        int Count(int side, int x, int z)
        {
            int offset = 0;
            for (int s = finest; s > side; s /= 2) offset += s * s;
            int i = offset + z * side + x;
            float w = td.size.x / side, l = td.size.z / side;
            var b = new Bounds();
            b.SetMinMax(terrain.transform.position + new Vector3(x * w, extents[i].min * td.size.y, z * l),
                terrain.transform.position + new Vector3((x + 1) * w, extents[i].max * td.size.y, (z + 1) * l));
            if (!GeometryUtility.TestPlanesAABB(planes, b)) return 0;
            float metres = error[i] * td.size.y;
            float pixels = cam.orthographic
                ? metres * 720f / (2f * cam.orthographicSize)
                : metres * pixelsPerRadian / Mathf.Max(0.01f, Mathf.Sqrt(b.SqrDistance(eye)));
            if (side >= finest || pixels <= terrain.heightmapPixelError) return 1;
            return Count(side * 2, x * 2, z * 2) + Count(side * 2, x * 2 + 1, z * 2)
                + Count(side * 2, x * 2, z * 2 + 1) + Count(side * 2, x * 2 + 1, z * 2 + 1);
        }
        return Count(1, 0, 0);
    }

    private static void Save(Camera cam, int width, int height, string path)
    {
        RenderTexture rt = RenderTexture.GetTemporary(width, height, 24);
        RenderTexture previous = RenderTexture.active;
        cam.targetTexture = rt;
        cam.Render();
        RenderTexture.active = rt;
        var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
        RenderTexture.active = previous;
        cam.targetTexture = null;
        RenderTexture.ReleaseTemporary(rt);
        File.WriteAllBytes(path, tex.EncodeToJPG(88));
        Object.DestroyImmediate(tex);
    }

    private static bool Ready(out Terrain terrain)
    {
        GameObject go = GameObject.Find("LandTerrain");
        terrain = go != null ? go.GetComponent<Terrain>() : null;
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Report("Leave Play Mode first."); return false; }
        if (terrain == null) { Report("Open the Jannah Garden scene first."); return false; }
        return true;
    }

    private static void Report(string text)
    {
        LastReport = text;
        Debug.Log("[Terrain baseline] " + text);
    }
}
