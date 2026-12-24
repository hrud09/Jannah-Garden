using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// <summary>
/// Rocks round the centre island's lake: clusters of a boulder, a few companions and pebbles along
/// the shore, a pair framing the river mouth, and some stones standing in the shallows.
///
/// All rocks are merged into two meshes (mossy and bare), with a lighter pair for the far view, so
/// the whole shoreline costs two draws.
/// </summary>
public static class JikrArea1LakeRocksBuilder
{
    private const string Menu = "Tools/Environment/Jikr Area 1/Zaman Update/";
    private const string ScenePath = "Assets/Scenes/Zaman/Jikr Area 1 Zaman Update.unity";
    private const string ArtDir = "Assets/Art/Jikr Area 1 Zaman Update";
    private const string Folder = ArtDir + "/Lake Rocks";
    private const string Rocks = "Assets/Packs and Plugins/ToonScapes/Spring Isles/Prefabs/Rocks/TSI_Rock_";
    private const string RootName = "Lake Rocks";

    private struct Placed { public string Kind; public bool Mossy; public Matrix4x4 Matrix; public Vector2 XZ; public float Radius; }

    private static readonly List<Placed> All = new List<Placed>();
    private static System.Random rng;
    private static Collider ground;
    private static Vector3 lake;
    private static List<Vector3> river; // x, z, half width
    private static Vector3 fall;

    [MenuItem(Menu + "Build Lake Rocks", priority = 49)]
    public static void BuildInOpenScene()
    {
        if (!Ready()) return;
        Build();
        Save();
    }

    [MenuItem(Menu + "Remove Lake Rocks", priority = 50)]
    public static void RemoveInOpenScene()
    {
        if (!Ready()) return;
        GameObject root = Root(RootName);
        if (root != null) Object.DestroyImmediate(root);
        Save();
    }

    private static bool Ready()
    {
        if (!Application.isPlaying && SceneManager.GetActiveScene().path == ScenePath) return true;
        Debug.LogError("[Lake Rocks] Open " + ScenePath + " outside Play mode first.");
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
        return SceneManager.GetActiveScene().GetRootGameObjects().FirstOrDefault(go => go.name == name);
    }

    private static float R(float a, float b) => a + (b - a) * (float)rng.NextDouble();
    private static string Pick(params string[] names) => names[rng.Next(names.Length)];
    private static Vector2 Dir(float bearing) => new Vector2(Mathf.Cos(bearing), Mathf.Sin(bearing));

    private static float Ground(Vector2 p)
    {
        return ground.Raycast(new Ray(new Vector3(p.x, lake.y + 30f, p.y), Vector3.down), out RaycastHit hit, 60f) ? hit.point.y : -999f;
    }

    /// <summary>Distance from the lake's centre at which the ground rises through this height; -1 up the river.</summary>
    private static float Shore(float bearing, float height)
    {
        Vector2 c = new Vector2(lake.x, lake.z);
        for (float r = 3f; r < 14f; r += 0.1f)
            if (Ground(c + Dir(bearing) * r) > height) return r;
        return -1f;
    }

    public static void Build()
    {
        if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder(ArtDir, "Lake Rocks");
        GameObject previous = Root(RootName);
        if (previous != null) Object.DestroyImmediate(previous);

        Transform island = Root("Floating Islands").transform.Find("Centre Island");
        ground = island.Find("Grass Top").GetComponent<Collider>();
        lake = island.Find("Pond Water").position;
        fall = island.Find("Waterfall Mountain/TSI_Waterfall_01A").position;
        Transform stream = island.Find("Stream");
        Vector3[] sv = stream.GetComponent<MeshFilter>().sharedMesh.vertices;
        river = new List<Vector3>();
        for (int i = 0; i + 2 < sv.Length; i += 3)
        {
            Vector3 a = stream.TransformPoint(sv[i]), b = stream.TransformPoint(sv[i + 2]);
            river.Add(new Vector3((a.x + b.x) * 0.5f, (a.z + b.z) * 0.5f, (a - b).magnitude * 0.5f));
        }

        Physics.SyncTransforms();
        rng = new System.Random(4127);
        All.Clear();
        Vector2 centre = new Vector2(lake.x, lake.z);

        // The river mouth first: a boulder on each bank where it leaves the lake.
        int mouth = river.FindIndex(p => (new Vector2(p.x, p.y) - centre).magnitude > 9.3f);
        Vector2 m = river[mouth], along = ((Vector2)river[mouth + 2] - m).normalized, side = new Vector2(-along.y, along.x);
        Cluster(m + side * (river[mouth].z + 1.35f), side, true, 0.36f);
        Cluster(m - side * (river[mouth].z + 1.15f), -side, false, 0.29f);

        // Clusters round the shore, big and small in turn, never evenly spaced.
        float bearing = R(0f, 1f), end = bearing + 2f * Mathf.PI;
        for (int i = 0; bearing < end - 0.25f; i++)
        {
            bool big = i % 3 != 1;
            float r = Shore(bearing, lake.y);
            if (r > 0f) Cluster(centre + Dir(bearing) * (r + R(-0.1f, 0.5f)), Dir(bearing), big, big ? R(0.3f, 0.44f) : R(0.2f, 0.27f));
            bearing += (big ? R(4.2f, 5.6f) : R(3f, 4f)) / Mathf.Max(r, 7f);
        }

        // Stones standing in the shallows, in twos and threes.
        for (int group = 0, tries = 0; group < 5 && tries < 60; tries++)
        {
            float b = R(0f, 2f * Mathf.PI), r = Shore(b, lake.y - 0.75f);
            if (r < 0f) continue;
            Vector2 p = centre + Dir(b) * r;
            if (!Add(Pick("Small_01", "Small_02"), rng.Next(2) == 0, p, R(0.75f, 1.05f), 0.15f, true)) continue;
            Add("Small_03", false, p + Dir(R(0f, 6.28f)) * R(1f, 1.4f), R(0.7f, 1f), 0.1f, true);
            if (group % 2 == 0) Add("Small_04", true, p + Dir(R(0f, 6.28f)) * R(1.2f, 1.9f), R(0.6f, 0.9f), 0.1f, true);
            group++;
        }

        // Loose stones along the waterline, breaking up the white ring between the clusters.
        for (float b = 0f; b < 2f * Mathf.PI; b += R(0.07f, 0.17f))
        {
            float r = Shore(b, lake.y);
            if (r > 0f) Add(Pick("Small_01", "Small_02", "Small_03", "Small_03", "Small_04"), rng.Next(5) < 2, centre + Dir(b) * (r + R(-0.25f, 0.75f)), R(0.5f, 0.95f), 0.18f, true);
        }
        // Pebbles between the clusters, thinning out into the grass.
        for (int i = 0; i < 70; i++)
        {
            float b = R(0f, 2f * Mathf.PI), r = Shore(b, lake.y);
            if (r > 0f) Add(Pick("Small_05", "Small_06", "Small_07"), rng.Next(3) == 0, centre + Dir(b) * (r + R(-0.5f, 1f) + R(0f, 0.6f)), R(0.6f, 1.3f), 0.2f, true);
        }

        BuildObjects();
    }

    /// <summary>A boulder with companions leaning on it along the shore and pebbles spilling round them.</summary>
    private static void Cluster(Vector2 p, Vector2 outward, bool big, float scale)
    {
        Vector2 tangent = new Vector2(-outward.y, outward.x);
        bool mossy = rng.Next(3) != 0;
        string kind = big ? Pick("Medium_01", "Medium_02", "Medium_02") : Pick("Small_01", "Medium_03");
        float s = kind == "Small_01" ? scale * 4.6f : scale;
        if (!Add(kind, mossy, p, s, 0.2f, false)) return;
        float reach = All[All.Count - 1].Radius;

        int companions = big ? 3 : 2;
        for (int i = 0; i < companions; i++)
        {
            float to = i % 2 == 0 ? 1f : -1f;
            Vector2 q = p + tangent * (to * reach * R(0.9f, 1.25f)) + outward * R(-0.7f, 0.5f) * reach;
            Add(Pick("Small_01", "Small_02", "Small_03", "Small_04"), rng.Next(2) == 0, q, R(0.6f, 1f) * (big ? 1.1f : 0.85f), 0.2f, true);
        }

        int pebbles = big ? 7 : 4;
        for (int i = 0; i < pebbles; i++)
        {
            Vector2 q = p + Dir(R(0f, 6.28f)) * (reach * R(1.05f, 1.9f));
            Add(Pick("Small_05", "Small_05", "Small_06", "Small_07"), rng.Next(3) == 0, q, R(0.8f, 1.6f), 0.2f, true);
        }
    }

    /// <summary>Seats a rock on the ground or lake bed unless it would block the river, the fall or something already there.</summary>
    private static bool Add(string kind, bool mossy, Vector2 p, float scale, float lift, bool mayTouch)
    {
        MeshFilter source = Lod(kind, mossy, 0);
        Vector3 size = Vector3.Scale(source.sharedMesh.bounds.size, source.transform.lossyScale) * scale;
        float radius = (size.x + size.z) * 0.25f;

        foreach (Vector3 w in river)
            if ((p - (Vector2)w).magnitude < w.z * 0.92f + radius) return false;
        // Keep the foam under the fall open.
        if (Mathf.Abs(p.x - fall.x) < 3.6f + radius && p.y > fall.z - 5f) return false;
        foreach (Placed o in All)
            if ((p - o.XZ).magnitude < (radius + o.Radius) * (mayTouch ? 0.72f : 1.15f)) return false;

        float y = Ground(p);
        if (y < -900f) return false;
        foreach (Collider c in Physics.OverlapSphere(new Vector3(p.x, y + 0.4f, p.y), radius * 0.8f))
            if (c != ground && c.name != "Rock") return false;

        // On the shore the ground is uneven under a wide rock: seat it by its lowest side.
        if (radius > 0.5f)
            for (int i = 0; i < 6; i++) y = Mathf.Min(y, Ground(p + Dir(i * Mathf.PI / 3f) * radius * 0.5f) + 0.12f);

        // Stones in the water still have to show above it.
        if (y < lake.y - 0.3f) y = Mathf.Max(y, lake.y - size.y * 0.42f);

        Quaternion turn = Quaternion.Euler(R(-7f, 7f), R(0f, 360f), R(-7f, 7f));
        Vector3 stretch = new Vector3(R(0.92f, 1.08f), R(0.95f, 1.2f), R(0.92f, 1.08f)) * scale;
        All.Add(new Placed
        {
            Kind = kind, Mossy = mossy, XZ = p, Radius = radius,
            Matrix = Matrix4x4.TRS(new Vector3(p.x, y + size.y * lift, p.y) - lake, turn, Vector3.Scale(stretch, source.transform.lossyScale)),
        });
        return true;
    }

    private static MeshFilter Lod(string kind, bool mossy, int lod)
    {
        var filters = AssetDatabase.LoadAssetAtPath<GameObject>(Rocks + kind + (mossy ? "A" : "B") + ".prefab").GetComponentsInChildren<MeshFilter>(true);
        for (; lod >= 0; lod--)
            foreach (MeshFilter f in filters)
                if (f.name.EndsWith("LOD" + lod)) return f;
        return filters[0];
    }

    private static void BuildObjects()
    {
        var root = new GameObject(RootName);
        root.transform.position = lake;
        string path = Folder + "/JA1_LakeRocks.asset";
        AssetDatabase.DeleteAsset(path);
        var lods = new LOD[2];
        string report = "";
        for (int far = 0; far < 2; far++)
        {
            var renderers = new List<Renderer>();
            foreach (bool mossy in new[] { true, false })
            {
                var v = new List<Vector3>();
                var n = new List<Vector3>();
                var t = new List<Vector4>();
                var uv = new List<Vector2>();
                var tris = new List<int>();
                foreach (Placed p in All)
                {
                    if (p.Mossy != mossy || (far == 1 && p.Radius < 0.35f)) continue;
                    // Close up the boulders use their middle detail level; they are drawn at a third of full size.
                    Mesh mesh = Lod(p.Kind, mossy, far == 1 ? 2 : p.Kind.StartsWith("Medium") ? 1 : 0).sharedMesh;
                    int first = v.Count;
                    Matrix4x4 normal = p.Matrix.inverse.transpose;
                    foreach (Vector3 q in mesh.vertices) v.Add(p.Matrix.MultiplyPoint3x4(q));
                    foreach (Vector3 q in mesh.normals) n.Add(normal.MultiplyVector(q).normalized);
                    foreach (Vector4 q in mesh.tangents)
                    {
                        Vector3 d = p.Matrix.MultiplyVector(q).normalized;
                        t.Add(new Vector4(d.x, d.y, d.z, q.w));
                    }

                    uv.AddRange(mesh.uv);
                    foreach (int i in mesh.triangles) tris.Add(first + i);
                }

                var merged = new Mesh { name = "Lake Rocks " + (mossy ? "Mossy" : "Bare") + (far == 1 ? " Far" : "") };
                merged.SetVertices(v);
                merged.SetNormals(n);
                merged.SetTangents(t);
                merged.SetUVs(0, uv);
                merged.SetTriangles(tris, 0);
                merged.RecalculateBounds();
                if (AssetDatabase.LoadAssetAtPath<Mesh>(path) == null) AssetDatabase.CreateAsset(merged, path);
                else AssetDatabase.AddObjectToAsset(merged, path);
                report += merged.name + " " + tris.Count / 3 + " triangles; ";

                var go = new GameObject(merged.name);
                go.transform.SetParent(root.transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = merged;
                var r = go.AddComponent<MeshRenderer>();
                r.sharedMaterial = Lod("Small_01", mossy, 0).GetComponent<MeshRenderer>().sharedMaterial;
                r.shadowCastingMode = far == 1 ? ShadowCastingMode.Off : ShadowCastingMode.On;
                renderers.Add(r);
            }

            lods[far] = new LOD(far == 0 ? 0.3f : 0.02f, renderers.ToArray());
        }

        var group = root.AddComponent<LODGroup>();
        group.SetLODs(lods);
        group.RecalculateBounds();
        AssetDatabase.SaveAssets();
        Debug.Log("[Lake Rocks] " + All.Count + " rocks. " + report);
    }
}
