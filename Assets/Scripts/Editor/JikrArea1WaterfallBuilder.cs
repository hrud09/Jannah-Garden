using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// <summary>
/// Better water for the Zaman copy of Jikr Area 1: the falls pouring off the islands, the rivers
/// feeding them, and foam where the mountain fall lands in the lake.
///
/// Works from what the scene builder already placed. The old ribbons, ripples and foam particles
/// are switched off, not deleted, so "Restore Old Waterfalls" brings them back.
/// </summary>
public static class JikrArea1WaterfallBuilder
{
    private const string Menu = "Tools/Environment/Jikr Area 1/Zaman Update/";
    private const string ScenePath = "Assets/Scenes/Zaman/Jikr Area 1 Zaman Update.unity";
    private const string ArtDir = "Assets/Art/Jikr Area 1 Zaman Update";
    private const string Folder = ArtDir + "/Better Water";
    private const string TexturePath = Folder + "/JA1_Water.png";
    private const string RootName = "Better Waterfalls";

    private const float EndY = -41f; // where the spray clouds sit, just above the cloud sea
    private const float Gravity = 9.8f;

    [MenuItem(Menu + "Build Better Waterfalls", priority = 47)]
    public static void BuildInOpenScene()
    {
        if (!Ready()) return;
        Build();
        Save();
    }

    [MenuItem(Menu + "Restore Old Waterfalls", priority = 48)]
    public static void RestoreInOpenScene()
    {
        if (!Ready()) return;
        GameObject root = Root(RootName);
        if (root != null) Object.DestroyImmediate(root);
        SetOld(true);
        Save();
    }

    private static bool Ready()
    {
        if (!Application.isPlaying && SceneManager.GetActiveScene().path == ScenePath) return true;
        Debug.LogError("[Water] Open " + ScenePath + " outside Play mode first.");
        return false;
    }

    private static void Save()
    {
        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        EditorSceneManager.SaveOpenScenes();
        AssetDatabase.SaveAssets();
    }

    private static GameObject Root(string name)
    {
        foreach (GameObject go in SceneManager.GetActiveScene().GetRootGameObjects())
            if (go.name == name) return go;
        return null;
    }

    private static IEnumerable<Transform> OldFalls()
    {
        foreach (Transform island in Root("Floating Islands").transform)
        foreach (Transform t in island)
            if (t.name.StartsWith("Waterfall (") && t.GetComponent<MeshFilter>() != null) yield return t;
    }

    private static IEnumerable<MeshRenderer> Rivers()
    {
        foreach (Transform island in Root("Floating Islands").transform)
        {
            Transform t = island.Find("Stream");
            if (t != null) yield return t.GetComponent<MeshRenderer>();
        }
    }

    private static Transform Mountain()
    {
        return Root("Floating Islands").transform.Find("Centre Island/Waterfall Mountain");
    }

    private static void SetOld(bool on)
    {
        foreach (Transform t in OldFalls()) t.GetComponent<MeshRenderer>().enabled = on;
        var river = AssetDatabase.LoadAssetAtPath<Material>(ArtDir + "/Materials/JA1_Stream.mat");
        foreach (MeshRenderer r in Rivers()) { r.sharedMaterial = river; r.enabled = on; }
        Transform mountain = Mountain();
        if (mountain == null) return;
        foreach (Transform t in mountain.GetComponentsInChildren<Transform>(true))
            if (t.name.StartsWith("TSI_Water_Ripples") || t.name.StartsWith("TSI_Water_Particles") || t.name == "Impact Foam")
                t.gameObject.SetActive(on);
    }

    // ------------------------------------------------------------------------------------------

    public static void Build()
    {
        if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder(ArtDir, "Better Water");
        GameObject previous = Root(RootName);
        if (previous != null) Object.DestroyImmediate(previous);

        if (!File.Exists(TexturePath)) BakeTexture();

        GetMaterial("JA1_FallingWater", "Jannah/Environment/Falling Water", null);
        GetMaterial("JA1_River", "Jannah/Environment/Falling Water", m =>
        {
            m.SetFloat("_FlowScale", 0.42f);
            m.SetVector("_Tiling", new Vector4(0.24f, 0.5f, 0f, 0f));
            m.SetColor("_WaterColor", new Color(0.5f, 0.82f, 0.98f));
            m.SetColor("_DeepColor", new Color(0.2f, 0.54f, 0.88f));
            m.SetFloat("_FoamAmount", 0.24f);
            m.SetFloat("_FoamAtBrink", 0f);
            m.SetFloat("_FoamAtEdges", 0.42f);
            m.SetFloat("_SideRagged", 0.05f);
        });
        GetMaterial("JA1_LakeFoam", "Jannah/Environment/Waterfall Foam", null);
        GetMaterial("JA1_LakeSplash", "Jannah/Environment/Waterfall Foam", m =>
        {
            m.EnableKeyword("FOAM_SPLASH");
            m.SetFloat("_Splash", 1f);
            m.SetFloat("_Opacity", 1f);
            m.SetColor("_ShadeColor", new Color(0.84f, 0.94f, 1f));
            m.renderQueue = 3010;
        });
        // Load them only now: creating an asset can invalidate ones loaded before it.
        Material fall = LoadMaterial("JA1_FallingWater"), river = LoadMaterial("JA1_River");
        Material pool = LoadMaterial("JA1_LakeFoam"), splash = LoadMaterial("JA1_LakeSplash");
        var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(TexturePath);
        foreach (Material m in new[] { fall, river, pool, splash })
        {
            m.SetTexture("_WaterTex", texture);
            EditorUtility.SetDirty(m);
        }

        var root = new GameObject(RootName).transform;
        var meshes = new List<Mesh>();
        foreach (MeshRenderer r in Rivers()) BuildRiver(root, r.transform, river, meshes);
        foreach (Transform t in OldFalls()) BuildFall(root, t, fall, meshes);
        BuildLakeFoam(root, pool, splash, meshes);
        SetOld(false);

        string path = Folder + "/JA1_WaterMeshes.asset";
        AssetDatabase.DeleteAsset(path);
        AssetDatabase.CreateAsset(meshes[0], path);
        long tris = 0;
        for (int i = 0; i < meshes.Count; i++)
        {
            if (i > 0) AssetDatabase.AddObjectToAsset(meshes[i], path);
            tris += meshes[i].GetIndexCount(0) / 3;
        }

        AssetDatabase.SaveAssets();
        Debug.Log("[Water] Built " + meshes.Count + " meshes, " + tris + " triangles.");
    }

    private static Material LoadMaterial(string name) => AssetDatabase.LoadAssetAtPath<Material>(Folder + "/" + name + ".mat");

    /// <summary>Makes the material if it is missing; one that exists keeps whatever was tuned by hand.</summary>
    private static void GetMaterial(string name, string shader, System.Action<Material> setUp)
    {
        if (LoadMaterial(name) != null) return;
        var mat = new Material(Shader.Find(shader)) { name = name };
        setUp?.Invoke(mat);
        AssetDatabase.CreateAsset(mat, Folder + "/" + name + ".mat");
    }
    private static void AddRenderer(Transform parent, Mesh mesh, Material mat, Vector3 position)
    {
        var go = new GameObject(mesh.name);
        go.transform.SetParent(parent, false);
        go.transform.position = position;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off;
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
    }

    // ------------------------------------------------------------------------------------------
    // Falls
    // ------------------------------------------------------------------------------------------

    /// <summary>The old river ribbon, with the width and fade-in the new shader needs.</summary>
    private static void BuildRiver(Transform root, Transform old, Material mat, List<Mesh> meshes)
    {
        var mesh = Object.Instantiate(old.GetComponent<MeshFilter>().sharedMesh);
        mesh.name = old.parent.name + " River";
        Vector3[] v = mesh.vertices;
        Vector2[] uv = mesh.uv;
        var uv1 = new List<Vector3>();
        for (int i = 0; i < v.Length; i++)
        {
            int row = i / 3 * 3;
            uv1.Add(new Vector3(0f, Mathf.Clamp01(uv[i].y * 1.2f), (v[row] - v[row + 2]).magnitude));
        }

        mesh.SetUVs(1, uv1);
        meshes.Add(mesh);
        AddRenderer(root, mesh, mat, old.position);
    }

    private static void BuildFall(Transform root, Transform old, Material mat, List<Mesh> meshes)
    {
        const int Columns = 8, Rows = 26, Side = Columns + 1;
        // The old ribbon has three vertices a row and starts exactly at the brink.
        Vector3[] v = old.GetComponent<MeshFilter>().sharedMesh.vertices;
        Vector3 left = old.TransformPoint(v[0]), brink = old.TransformPoint(v[1]), right = old.TransformPoint(v[2]);
        Vector3 across = (right - left).normalized;
        float width = (right - left).magnitude;
        Vector3 outward = Vector3.Cross(across, Vector3.up).normalized;
        if (Vector3.Dot(outward, old.TransformPoint(v[3 * 8 + 1]) - brink) < 0f) outward = -outward;

        var centres = new List<Vector3>();
        var sides = new List<Vector3>();
        var widths = new List<float>();
        var flow = new List<float>();
        var progress = new List<float>();
        var fade = new List<float>();

        // Start back on the river and fade in over it, so there is no seam at the brink.
        Transform river = old.name.Contains("Stream") ? old.parent.Find("Stream") : null;
        if (river != null)
        {
            Vector3[] r = river.GetComponent<MeshFilter>().sharedMesh.vertices;
            const int Lead = 8;
            int last = r.Length / 3 - 1;
            float behind = 0f;
            var rows = new List<int>();
            for (int i = last - Lead; i < last; i++) rows.Add(i);
            for (int k = 0; k < rows.Count; k++)
            {
                Vector3 a = river.TransformPoint(r[rows[k] * 3]), c = river.TransformPoint(r[rows[k] * 3 + 2]);
                Vector3 m = (a + c) * 0.5f;
                behind = (m - brink).magnitude;
                Vector3 s = (c - a).normalized;
                if (Vector3.Dot(s, across) < 0f) s = -s;
                centres.Add(m + Vector3.up * 0.04f);
                sides.Add(s);
                widths.Add((c - a).magnitude);
                flow.Add(-behind / 3.6f);
                progress.Add(-behind * 0.06f);
                fade.Add(Mathf.SmoothStep(0f, 1f, k / (float)(Lead - 1)));
            }
        }

        // Then a true throw: carried outward while gravity takes over.
        const float Out = 3.9f, Launch = 4.6f;
        float total = Mathf.Sqrt(2f * (brink.y - EndY) / Gravity);
        for (int i = 0; i <= Rows; i++)
        {
            float t = total * Mathf.Pow(i / (float)Rows, 0.9f);
            float drop = 0.5f * Gravity * t * t;
            centres.Add(brink + Vector3.up * 0.04f + outward * (Out * (1f - Mathf.Exp(-t * Launch / Out))) + Vector3.down * drop);
            sides.Add(across);
            widths.Add(width * (1f + 0.55f * t / total));
            flow.Add(t);
            progress.Add(drop / (brink.y - EndY));
            fade.Add(river != null ? 1f : Mathf.Clamp01(i / 2f));
        }

        var verts = new List<Vector3>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector3>();
        var tris = new List<int>();
        for (int i = 0; i < centres.Count; i++)
        {
            // The sheet bows outward once it is clear of the brink, thinning to its sides.
            float bow = widths[i] * 0.22f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, 0.12f, progress[i]));
            for (int j = 0; j < Side; j++)
            {
                float u = j / (float)Columns, e = 2f * u - 1f;
                verts.Add(centres[i] + sides[i] * (e * 0.5f * widths[i]) + outward * (bow * (1f - e * e)) - brink);
                uv0.Add(new Vector2(u, flow[i]));
                uv1.Add(new Vector3(progress[i], fade[i], widths[i]));
            }

            if (i == 0) continue;
            for (int j = 0; j < Columns; j++)
            {
                int c = i * Side + j, a = c - Side;
                tris.AddRange(new[] { a, c, a + 1, a + 1, c, c + 1 });
            }
        }

        var mesh = new Mesh { name = old.parent.name + " " + old.name };
        mesh.SetVertices(verts);
        mesh.SetUVs(0, uv0);
        mesh.SetUVs(1, uv1);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        meshes.Add(mesh);
        AddRenderer(root, mesh, mat, brink);
    }

    // ------------------------------------------------------------------------------------------
    // Foam where the mountain fall lands
    // ------------------------------------------------------------------------------------------

    private static void BuildLakeFoam(Transform root, Material pool, Material splash, List<Mesh> meshes)
    {
        Transform mountain = Mountain();
        Transform fall = mountain != null ? mountain.Find("TSI_Waterfall_01A") : null;
        Transform lake = Root("Floating Islands").transform.Find("Centre Island/Pond Water");
        if (fall == null || lake == null)
        {
            Debug.LogWarning("[Water] No mountain waterfall found, so no lake foam was made.");
            return;
        }

        // The contact line: the foot of the fall's mesh, just above the water.
        float water = lake.position.y;
        var foot = new List<Vector3>();
        foreach (Vector3 p in fall.GetComponent<MeshFilter>().sharedMesh.vertices)
        {
            Vector3 w = fall.TransformPoint(p);
            if (w.y < water + 0.6f) foot.Add(w);
        }

        Vector3 a = foot[0], b = foot[0];
        float best = 0f;
        foreach (Vector3 p in foot)
        foreach (Vector3 q in foot)
        {
            float d = new Vector2(p.x - q.x, p.z - q.z).sqrMagnitude;
            if (d > best) { best = d; a = p; b = q; }
        }

        a.y = b.y = water + 0.04f;
        Vector3 along = (b - a).normalized, mid = (a + b) * 0.5f;
        float half = (b - a).magnitude * 0.5f;
        Vector3 front = Vector3.Cross(Vector3.up, along);
        Vector3 toLake = lake.position - mid;
        if (Vector3.Dot(front, toLake) < 0f) front = -front;

        // The sheet is curved: this is how far its foot stands out in front of the straight line.
        float bulge = 0f;
        foreach (Vector3 p in foot) bulge = Mathf.Max(bulge, Vector3.Dot(p - mid, front));
        Vector3 back = mid;
        mid += front * (bulge * 0.6f);

        // ---- Pool: a skirt round that line. Ground and rocks higher than the water hide the rest.
        float reach = pool.GetFloat("_Radius");
        const int Ends = 9, Straight = 6, Rings = 6;
        var rimPoint = new List<Vector3>();
        var rimDir = new List<Vector3>();
        for (int i = 0; i <= Straight; i++) { rimPoint.Add(along * Mathf.Lerp(-half, half, i / (float)Straight)); rimDir.Add(front); }
        for (int i = 1; i <= Ends; i++) { rimPoint.Add(along * half); rimDir.Add(Quaternion.AngleAxis(i / (float)Ends * 180f, Vector3.Cross(front, along)) * front); }
        for (int i = 1; i <= Straight; i++) { rimPoint.Add(along * Mathf.Lerp(half, -half, i / (float)Straight)); rimDir.Add(-front); }
        for (int i = 1; i <= Ends; i++) { rimPoint.Add(along * -half); rimDir.Add(Quaternion.AngleAxis(i / (float)Ends * 180f, Vector3.Cross(front, along)) * -front); }

        // Whole number of texture repeats round the skirt, so its ends join.
        float tiling = pool.GetFloat("_Tiling");
        float around = Mathf.Round((4f * half + 2f * Mathf.PI * reach * 0.45f) * tiling * 0.7f) / (tiling * 0.7f);
        around = Mathf.Round(around * tiling / 10f) * 10f / tiling; // a multiple of both lookups' periods
        if (around < 1f) around = 10f / tiling;

        var verts = new List<Vector3>();
        var norms = new List<Vector3>();
        var uv0 = new List<Vector2>();
        var tris = new List<int>();
        int count = rimPoint.Count;
        for (int i = 0; i < count; i++)
        for (int k = 0; k <= Rings; k++)
        {
            float d = reach * 1.1f * Mathf.Pow(k / (float)Rings, 1.3f);
            verts.Add(rimPoint[i] + rimDir[i] * d);
            norms.Add(Vector3.up);
            uv0.Add(new Vector2(i / (count - 1f) * around, d));
            if (i == 0 || k == 0) continue;
            int c = i * (Rings + 1) + k, p = c - Rings - 1;
            tris.AddRange(new[] { p - 1, c - 1, p, p, c - 1, c });
        }

        var mesh = new Mesh { name = "Lake Foam" };
        mesh.SetVertices(verts);
        mesh.SetNormals(norms);
        mesh.SetUVs(0, uv0);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        meshes.Add(mesh);
        AddRenderer(root, mesh, pool, mid);

        // ---- Splash: puffs born along the front of the same line.
        const int Puffs = 28;
        var rng = new System.Random(77);
        System.Func<float, float, float> R = (lo, hi) => lo + (hi - lo) * (float)rng.NextDouble();
        verts = new List<Vector3>();
        norms = new List<Vector3>();
        uv0 = new List<Vector2>();
        tris = new List<int>();
        var uv1 = new List<Vector4>();
        for (int i = 0; i < Puffs; i++)
        {
            float x = Mathf.Lerp(-1f, 1f, (i + 0.5f) / Puffs);
            Vector3 born = along * (x * half * 1.02f) + front * (bulge * (1f - 0.6f * x * x) + R(0.15f, 0.5f));
            Vector3 thrown = (front * R(0.6f, 1.1f) + along * (x * 0.7f + R(-0.3f, 0.3f))).normalized;
            // phase, size, height, drift; golden-ratio phases never bunch up
            // Two low ones that churn at the waterline for each one thrown high.
            bool high = i % 3 == 0;
            var data = new Vector4(i * 0.618034f % 1f, R(0.6f, 0.95f) * (high ? 1.3f : 1f), high ? R(0.7f, 1.2f) : R(0.1f, 0.35f), R(0.5f, 1.3f));
            int first = verts.Count;
            foreach (Vector2 c in new[] { new Vector2(-1, -1), new Vector2(-1, 1), new Vector2(1, 1), new Vector2(1, -1) })
            {
                verts.Add(born);
                norms.Add(thrown);
                uv0.Add(c);
                uv1.Add(data);
            }

            tris.AddRange(new[] { first, first + 1, first + 2, first, first + 2, first + 3 });
        }

        mesh = new Mesh { name = "Lake Splash" };
        mesh.SetVertices(verts);
        mesh.SetNormals(norms);
        mesh.SetUVs(0, uv0);
        mesh.SetUVs(1, uv1);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        Bounds bounds = mesh.bounds;
        bounds.Expand(5f);
        mesh.bounds = bounds;
        meshes.Add(mesh);
        AddRenderer(root, mesh, splash, back);
    }

    // ------------------------------------------------------------------------------------------
    // The packed texture
    // ------------------------------------------------------------------------------------------

    private static float Hash(int x, int y, int k)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + k * 1274126177);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / (float)0x1000000;
        }
    }

    /// <summary>Tiling value noise over the unit square, with its own period on each axis.</summary>
    private static float Noise(float u, float v, int px, int py, int salt)
    {
        float x = u * px, y = v * py;
        int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
        float fx = x - ix, fy = y - iy;
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);
        int x0 = (ix % px + px) % px, x1 = (x0 + 1) % px, y0 = (iy % py + py) % py, y1 = (y0 + 1) % py;
        return Mathf.Lerp(Mathf.Lerp(Hash(x0, y0, salt), Hash(x1, y0, salt), fx), Mathf.Lerp(Hash(x0, y1, salt), Hash(x1, y1, salt), fx), fy);
    }

    /// <summary>1 on the walls between bubbles, 0 inside them.</summary>
    private static float Web(float u, float v, int period, int salt)
    {
        float x = u * period, y = v * period;
        int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
        float f1 = 9f, f2 = 9f;
        for (int j = -1; j <= 1; j++)
        for (int i = -1; i <= 1; i++)
        {
            int cx = ((ix + i) % period + period) % period, cy = ((iy + j) % period + period) % period;
            float dx = ix + i + Hash(cx, cy, salt) - x, dy = iy + j + Hash(cx, cy, salt + 1) - y;
            float d = Mathf.Sqrt(dx * dx + dy * dy);
            if (d < f1) { f2 = f1; f1 = d; }
            else if (d < f2) f2 = d;
        }

        return 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((f2 - f1) / 0.42f));
    }

    private static void BakeTexture()
    {
        const int N = 512;
        var px = new Color[N * N];
        for (int y = 0; y < N; y++)
        for (int x = 0; x < N; x++)
        {
            float u = x / (float)N, v = y / (float)N;
            float wu = u + (Noise(u, v, 4, 4, 5) - 0.5f) * 0.05f, wv = v + (Noise(u, v, 4, 4, 6) - 0.5f) * 0.05f;

            float streak = Noise(wu, v, 10, 2, 11) * 0.4f + Noise(wu, v, 26, 3, 12) * 0.35f + Noise(u, v, 60, 5, 13) * 0.25f;
            streak = Mathf.Clamp01((streak - 0.5f) * 1.9f + 0.5f);
            float web = Mathf.Max(Web(wu, wv, 7, 21), Web(wu, wv, 15, 31) * 0.8f) * Mathf.Lerp(0.55f, 1f, Noise(u, v, 5, 5, 41));
            float fbm = Noise(u, v, 6, 6, 51) * 0.5f + Noise(u, v, 13, 13, 52) * 0.3f + Noise(u, v, 29, 29, 53) * 0.2f;
            fbm = Mathf.Clamp01((fbm - 0.5f) * 1.7f + 0.5f);

            // A lumpy round puff in the middle of the tile for the splash.
            float dx = u * 2f - 1f, dy = v * 2f - 1f, r = Mathf.Sqrt(dx * dx + dy * dy);
            float lumps = Noise(u, v, 8, 8, 61) * 0.6f + Noise(u, v, 18, 18, 62) * 0.4f;
            float puff = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((0.66f - r + (lumps - 0.5f) * 0.55f) / 0.4f)) * Mathf.Clamp01((0.95f - r) * 6f);
            px[y * N + x] = new Color(streak, web, fbm, puff);
        }

        var tex = new Texture2D(N, N, TextureFormat.RGBA32, false, true);
        tex.SetPixels(px);
        File.WriteAllBytes(TexturePath, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(TexturePath);
        var imp = (TextureImporter)AssetImporter.GetAtPath(TexturePath);
        imp.sRGBTexture = false;
        imp.alphaSource = TextureImporterAlphaSource.FromInput;
        imp.alphaIsTransparency = false;
        imp.mipmapEnabled = true;
        imp.wrapMode = TextureWrapMode.Repeat;
        imp.anisoLevel = 2;
        foreach (string platform in new[] { "Android", "iPhone" })
            imp.SetPlatformTextureSettings(new TextureImporterPlatformSettings
            {
                name = platform, overridden = true, maxTextureSize = 512, format = TextureImporterFormat.ASTC_5x5,
            });
        imp.SaveAndReimport();
    }
}
