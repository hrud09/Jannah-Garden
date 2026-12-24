using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// The centrepiece of Outer Garden V2, from the user's reference image: a glowing white round platform on a mossy,
/// ivy-hung base standing in the lower pool, with a big leafy ring rising behind it.
/// Everything is generated into a few combined meshes (moss, leaves, disc) that use the scene's own textures.
/// Run on its own from the menu (replaces only the centrepiece), or as part of the V2 build.
/// Local space: origin on the water surface, +Z faces the lookout where the player starts.
/// </summary>
public static class OuterGardenMossRingBuilder
{
    private const string RootName = "Moss Ring Platform";
    private const string EFTex = "Assets/Packs and Plugins/Synty/PolygonNatureBiomes/PNB_Enchanted_Forest/Textures/";
    private const string MobileShaderName = "Jannah/Environment/Rainforest Mobile";
    private const int Seed = 20261222;

    // ── Layout (metres) ────────────────────────────────────────────────────────────────────────────
    // Where the user placed it by hand (2026-12-22): floating over the lower pool, level with the lookout.
    private static readonly Vector3 Centre = new Vector3(-5.8266f, 11.5f, -12.955f);
    private const float Yaw = 145.9f;
    internal const float DiscRadius = 4.85f, DiscTop = 1.5f, DiscBottom = 0.95f;
    private const float RingRadius = 4.4f, TubeRadius = 0.5f, RingZ = -3.1f, RingY = DiscTop + 2.6f;

    /// <summary>Leaf clusters in Leaves_TGA (uMin, vMin, uMax, vMax).</summary>
    private static readonly Vector4[] Clusters =
    {
        new Vector4(0.086f, 0.703f, 0.297f, 0.966f), new Vector4(0.367f, 0.606f, 0.610f, 0.863f),
        new Vector4(0.0625f, 0.253f, 0.255f, 0.445f), new Vector4(0.633f, 0.328f, 0.914f, 0.523f),
        new Vector4(0.466f, 0.047f, 0.711f, 0.250f), new Vector4(0.711f, 0.039f, 0.977f, 0.253f),
        new Vector4(0.195f, 0.055f, 0.367f, 0.234f), new Vector4(0.023f, 0.0625f, 0.156f, 0.250f),
    };
    /// <summary>A point inside a leaf: an opaque green texel for the stems.</summary>
    private static readonly Vector2 StemUV = new Vector2(0.567f, 0.75f);

    internal class Geo
    {
        public readonly List<Vector3> v = new List<Vector3>(), n = new List<Vector3>();
        public readonly List<Vector2> uv = new List<Vector2>();
        public readonly List<int> t = new List<int>();
        /// <summary>Second submesh: the lighter, younger leaves.</summary>
        public readonly List<int> t2 = new List<int>();

        public Mesh ToMesh(bool recalcNormals)
        {
            var m = new Mesh();
            if (v.Count > 65000) m.indexFormat = IndexFormat.UInt32;
            m.SetVertices(v); m.SetUVs(0, uv);
            if (t2.Count > 0) m.subMeshCount = 2;
            m.SetTriangles(t, 0);
            if (t2.Count > 0) m.SetTriangles(t2, 1);
            if (recalcNormals) m.RecalculateNormals(); else m.SetNormals(n);
            m.RecalculateBounds();
            return m;
        }
    }

    [MenuItem("Tools/Environment/Outer Garden V2/Build Moss Ring Platform (Centrepiece)")]
    public static void BuildInOpenScene()
    {
        var scene = EditorSceneManager.GetActiveScene();
        if (scene.path != OuterGardenV2Builder.ScenePath)
        {
            Debug.LogError("[MossRing] Open '" + OuterGardenV2Builder.ScenePath + "' first.");
            return;
        }
        var root = scene.GetRootGameObjects().Select(r => r.transform.Find("Outer Garden V2")).FirstOrDefault(t => t != null);
        if (root == null) { Debug.LogError("[MossRing] No 'Outer Garden V2' object: build the scene first."); return; }
        Build(root);
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
    }

    public static void Build(Transform parent)
    {
        var old = parent.Find(RootName);
        // Rebuilt where it stands now, so a move made by hand in the scene is kept.
        var pos = old ? old.position : Centre;
        var rot = old ? old.rotation : Quaternion.Euler(0f, Yaw, 0f);
        if (old) Object.DestroyImmediate(old.gameObject);

        var root = new GameObject(RootName).transform;
        root.SetParent(parent, false);
        root.SetPositionAndRotation(pos, rot);

        var rng = new System.Random(Seed);
        var moss = MossMaterial();
        var leafMat = LeafMaterial("Moss Ring Leaves", new Color(0.82f, 1.0f, 0.72f), 0.85f);
        var youngLeafMat = LeafMaterial("Moss Ring Leaves Young", new Color(1.55f, 1.6f, 0.95f), 0.9f);

        Part("Moss Base", root, Vector3.zero, BaseMesh(), moss, true);
        Part("Moss Ring", root, new Vector3(0f, RingY, RingZ), RingMesh(), moss, true);

        var ringLeaves = new Geo();
        RingLeaves(ringLeaves, rng);
        Part("Ring Leaves", root, Vector3.zero, ringLeaves.ToMesh(false), leafMat, false, youngLeafMat);
        var baseLeaves = new Geo();
        BaseLeaves(baseLeaves, rng);
        Part("Base Leaves", root, Vector3.zero, baseLeaves.ToMesh(false), leafMat, false, youngLeafMat);

        Part("Disc Side", root, Vector3.zero, Lathe(new[] { new Vector2(DiscRadius - 0.12f, DiscBottom - 0.1f), new Vector2(DiscRadius, DiscBottom), new Vector2(DiscRadius, DiscTop - 0.07f), new Vector2(DiscRadius - 0.07f, DiscTop) }, 72, 0f), StoneMaterial("Moss Ring Disc Side", new Color(0.86f, 0.9f, 0.9f), new Color(0.05f, 0.07f, 0.075f)), true);
        Part("Disc Top", root, Vector3.zero, Lathe(new[] { new Vector2(DiscRadius - 0.07f, DiscTop), new Vector2(0f, DiscTop) }, 72, 0f), StoneMaterial("Moss Ring Disc Top", new Color(0.78f, 0.82f, 0.82f), new Color(0.52f, 0.58f, 0.58f), DiscGlowTexture()), false);

        Colliders(root);
        Effects(root);

        long tris = root.GetComponentsInChildren<MeshFilter>().Sum(f => Enumerable.Range(0, f.sharedMesh.subMeshCount).Sum(s => (long)f.sharedMesh.GetIndexCount(s)) / 3);
        AssetDatabase.SaveAssets();
        Debug.Log($"[MossRing] Built at {pos}: {tris:N0} triangles in {root.GetComponentsInChildren<MeshRenderer>().Length} renderers.");
    }

    private static void Part(string name, Transform parent, Vector3 localPos, Mesh mesh, Material mat, bool shadows, Material second = null)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;
        go.AddComponent<MeshFilter>().sharedMesh = OuterGardenV2Builder.SaveMesh(mesh, "Moss Ring - " + name);
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterials = second != null ? new[] { mat, second } : new[] { mat };
        r.shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
        r.lightProbeUsage = LightProbeUsage.Off;
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
    }

    // ==========================================================================================
    // Solid shapes
    // ==========================================================================================

    /// <summary>Surface of revolution round Y. The profile runs bottom to top on the outside; bump = noise in metres.</summary>
    private static Mesh Lathe(Vector2[] profile, int segments, float bump)
    {
        var g = new Geo();
        for (int s = 0; s <= segments; s++)
        {
            float a = s % segments * Mathf.PI * 2f / segments;
            for (int p = 0; p < profile.Length; p++)
            {
                float r = profile[p].x, y = profile[p].y;
                if (bump > 0f)
                {
                    r += (Mathf.PerlinNoise(20f + Mathf.Cos(a) * 5f + y, 20f + Mathf.Sin(a) * 5f + p * 0.7f) - 0.5f) * 2f * bump;
                    y += (Mathf.PerlinNoise(50f + Mathf.Cos(a) * 6f, 50f + Mathf.Sin(a) * 6f + p) - 0.5f) * bump;
                }
                g.v.Add(new Vector3(Mathf.Cos(a) * r, y, Mathf.Sin(a) * r));
                g.uv.Add(new Vector2((float)s / segments, (float)p / (profile.Length - 1)));
            }
        }
        int n = profile.Length;
        for (int s = 0; s < segments; s++)
        for (int p = 0; p < n - 1; p++)
        {
            int i = s * n + p, j = i + n;
            g.t.AddRange(new[] { i, i + 1, j, j, i + 1, j + 1 });
        }
        var m = g.ToMesh(true);
        WeldSeam(m, n, segments);
        return m;
    }

    /// <summary>Same normals on the first and last column, so the seam does not show.</summary>
    private static void WeldSeam(Mesh m, int column, int segments)
    {
        var nn = m.normals;
        for (int p = 0; p < column; p++)
        {
            var avg = (nn[p] + nn[segments * column + p]).normalized;
            nn[p] = avg; nn[segments * column + p] = avg;
        }
        m.normals = nn;
    }

    private static readonly Vector2[] BaseProfile =
    {
        // Tapering underside: it hangs in the air like a small floating island.
        new Vector2(0f, -4.6f), new Vector2(0.9f, -4.1f), new Vector2(1.9f, -3.1f), new Vector2(3.1f, -2.1f), new Vector2(4.1f, -1.1f), new Vector2(4.6f, -0.3f), new Vector2(5.0f, 0.12f), new Vector2(5.4f, 0.38f),
        new Vector2(5.55f, 0.68f), new Vector2(5.4f, 0.95f), new Vector2(5.05f, 1.08f), new Vector2(4.6f, 1.06f),
    };

    private static Mesh BaseMesh() => Lathe(BaseProfile, 72, 0.2f);

    private static float Tube(float u) => TubeRadius * (0.85f + 0.5f * Mathf.PerlinNoise(30f + Mathf.Cos(u) * 2.6f, 30f + Mathf.Sin(u) * 2.6f));

    /// <summary>Point on the ring's surface (ring space, in the XY plane) and its outward normal.</summary>
    private static Vector3 RingPoint(float u, float v, out Vector3 normal)
    {
        var radial = new Vector3(Mathf.Cos(u), Mathf.Sin(u), 0f);
        normal = radial * Mathf.Cos(v) + Vector3.forward * Mathf.Sin(v);
        return radial * RingRadius + normal * Tube(u);
    }

    private static Mesh RingMesh()
    {
        const int U = 72, V = 10;
        var g = new Geo();
        for (int i = 0; i <= U; i++)
        for (int k = 0; k <= V; k++)
        {
            float u = i % U * Mathf.PI * 2f / U, v = k % V * Mathf.PI * 2f / V;
            var p = RingPoint(u, v, out var n);
            float lump = Mathf.PerlinNoise(p.x * 1.7f + 40f, p.y * 1.7f + p.z * 2f + 40f) - 0.5f;
            g.v.Add(p + n * (lump * 0.22f)); g.n.Add(n); g.uv.Add(new Vector2((float)i / U, (float)k / V));
        }
        for (int i = 0; i < U; i++)
        for (int k = 0; k < V; k++)
        {
            int a = i * (V + 1) + k, b = a + V + 1;
            g.t.AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
        }
        return g.ToMesh(false);
    }

    // ==========================================================================================
    // Leaves
    // ==========================================================================================

    private static float Range(System.Random rng, float a, float b) => a + (b - a) * (float)rng.NextDouble();

    /// <summary>One card of ivy leaves lying on a surface, tilted a little at random; shaded with the surface's normal.</summary>
    internal static void LeafCard(Geo g, System.Random rng, Vector3 p, Vector3 normal, float size, float tilt)
    {
        var jitter = new Vector3(Range(rng, -1f, 1f), Range(rng, -1f, 1f), Range(rng, -1f, 1f)) * tilt;
        var face = (normal + jitter).normalized;
        var up = Vector3.ProjectOnPlane(Vector3.up, face);
        if (up.sqrMagnitude < 0.02f) up = Vector3.ProjectOnPlane(Vector3.forward, face);
        up = Quaternion.AngleAxis(Range(rng, -75f, 75f), face) * up.normalized;
        var right = Vector3.Cross(up, face);
        var c = Clusters[rng.Next(Clusters.Length)];
        float aspect = (c.z - c.x) / (c.w - c.y);
        var hr = right * (size * 0.5f * Mathf.Sqrt(aspect)); var hu = up * (size * 0.5f / Mathf.Sqrt(aspect));
        int b = g.v.Count;
        g.v.Add(p - hr - hu); g.v.Add(p + hr - hu); g.v.Add(p + hr + hu); g.v.Add(p - hr + hu);
        g.uv.Add(new Vector2(c.x, c.y)); g.uv.Add(new Vector2(c.z, c.y)); g.uv.Add(new Vector2(c.z, c.w)); g.uv.Add(new Vector2(c.x, c.w));
        // Normals follow the shape below (a bit of each card's own tilt keeps the leaves from blending into one).
        var n = (normal + face * 0.6f).normalized;
        for (int i = 0; i < 4; i++) g.n.Add(n);
        // Wound so the front face looks along +face; the material is two-sided and flips normals on back faces.
        var tris = rng.NextDouble() < 0.28 ? g.t2 : g.t;
        if (Vector3.Dot(Vector3.Cross(g.v[b + 1] - g.v[b], g.v[b + 2] - g.v[b]), face) > 0f) tris.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
        else tris.AddRange(new[] { b, b + 2, b + 1, b, b + 3, b + 2 });
    }

    /// <summary>A hanging stem with (optionally) small leaves down its length.</summary>
    internal static void Strand(Geo g, System.Random rng, Vector3 top, float length, Vector3 outward, bool leafy)
    {
        int segs = Mathf.Max(2, Mathf.CeilToInt(length / 0.45f));
        float phase = Range(rng, 0f, 6f), sway = Range(rng, 0.02f, 0.07f);
        var side = Vector3.Cross(Vector3.up, outward).normalized;
        Vector3 At(float t) => top + Vector3.down * (length * t) + side * (Mathf.Sin(phase + t * 5f) * sway) + outward * (Mathf.Cos(phase + t * 4f) * sway);
        float w = leafy ? 0.012f : 0.016f;
        for (int i = 0; i < segs; i++)
        {
            var a = At((float)i / segs); var c = At((float)(i + 1) / segs);
            int b = g.v.Count;
            float wa = w, wc = i == segs - 1 ? w * 0.3f : w;
            g.v.Add(a - side * wa); g.v.Add(a + side * wa); g.v.Add(c + side * wc); g.v.Add(c - side * wc);
            for (int k = 0; k < 4; k++) { g.uv.Add(StemUV); g.n.Add(outward); }
            g.t.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
        }
        if (!leafy) return;
        for (float d = 0.08f; d < length; d += Range(rng, 0.14f, 0.24f))
        {
            float t = d / length;
            LeafCard(g, rng, At(t), outward, Mathf.Lerp(0.46f, 0.2f, t) * Range(rng, 0.85f, 1.15f), 0.6f);
        }
    }

    private static void RingLeaves(Geo g, System.Random rng)
    {
        var o = new Vector3(0f, RingY, RingZ);
        for (int i = 0; i < 1500; i++)
        {
            float u = Range(rng, 0f, Mathf.PI * 2f), v = Range(rng, 0f, Mathf.PI * 2f);
            var p = o + RingPoint(u, v, out var n);
            if (p.y < DiscTop - 1.2f) continue; // inside the platform
            LeafCard(g, rng, p + n * Range(rng, 0.02f, 0.24f), n, Range(rng, 0.45f, 0.85f), 0.55f);
        }
        // Ivy hanging from the arch, into the opening and down the outside.
        for (int i = 0; i < 46; i++)
        {
            float u = Mathf.PI * Range(rng, 0.02f, 0.98f);
            bool leafy = i % 3 != 0;
            var line = o + new Vector3(Mathf.Cos(u), Mathf.Sin(u), 0f) * (RingRadius + Range(rng, -0.35f, 0.4f));
            line.z += Range(rng, -0.4f, 0.4f);
            float room = line.y - DiscTop - 1f;
            float len = Mathf.Min(room, Range(rng, 0.7f, leafy ? 2.1f : 2.7f) * (0.6f + 0.4f * Mathf.Sin(u)));
            if (len < 0.5f) continue;
            Strand(g, rng, line + Vector3.down * 0.25f, len, Vector3.forward, leafy);
        }
    }

    private static void BaseLeaves(Geo g, System.Random rng)
    {
        Vector3 Rim(float a, float t, out Vector3 n)
        {
            // t 0..1 runs along the visible part of the profile, from just over the water to the disc.
            float f = Mathf.Lerp(3.6f, BaseProfile.Length - 1.4f, Mathf.Pow(t, 0.75f));
            int k = Mathf.Min(BaseProfile.Length - 2, (int)f);
            var q = Vector2.Lerp(BaseProfile[k], BaseProfile[k + 1], f - k);
            var d = BaseProfile[k + 1] - BaseProfile[k];
            var pn = new Vector2(d.y, -d.x).normalized;
            var radial = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
            n = radial * pn.x + Vector3.up * pn.y;
            return radial * q.x + Vector3.up * q.y;
        }
        for (int i = 0; i < 1700; i++)
        {
            var p = Rim(Range(rng, 0f, Mathf.PI * 2f), Mathf.Pow((float)rng.NextDouble(), 0.8f), out var n);
            LeafCard(g, rng, p + n * Range(rng, 0.03f, 0.17f), n, Range(rng, 0.35f, 0.62f), 0.45f);
        }
        const int strands = 84;
        for (int i = 0; i < strands; i++)
        {
            float a = (i + Range(rng, -0.4f, 0.4f)) * Mathf.PI * 2f / strands;
            var p = Rim(a, Range(rng, 0.35f, 0.6f), out _);
            var outward = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
            float len = Range(rng, 0.7f, 3.4f);
            Strand(g, rng, p + outward * Range(rng, 0.08f, 0.2f), len, outward, i % 2 == 0);
        }
    }

    // ==========================================================================================
    // Materials
    // ==========================================================================================

    private static Material Mat(string name)
    {
        string path = OuterGardenV2Builder.Art + "/Materials/" + name + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null) { m = new Material(Shader.Find(MobileShaderName)); AssetDatabase.CreateAsset(m, path); }
        m.shader = Shader.Find(MobileShaderName);
        m.shaderKeywords = new string[0];
        m.SetFloat("_Ambient", 1.1f);
        m.SetFloat("_Wrap", 0.45f);
        EditorUtility.SetDirty(m);
        return m;
    }

    internal static Material MossMaterial()
    {
        var m = Mat("Moss Ring Moss");
        var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(EFTex + "Moss_Enchanted_Texture_01.png");
        m.SetTexture("_BaseMap", tex); m.SetTexture("_TopMap", tex);
        m.SetColor("_BaseColor", new Color(0.55f, 0.68f, 0.5f)); m.SetColor("_TopColor", new Color(0.8f, 0.95f, 0.7f));
        m.SetFloat("_TriplanarScale", 2f);
        m.SetFloat("_Triplanar", 1f); m.EnableKeyword("_TRIPLANAR");
        return m;
    }

    internal static Material LeafMaterial(string name, Color colour, float saturation)
    {
        var m = Mat(name);
        m.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(EFTex + "Leaves_TGA.tga"));
        m.SetColor("_BaseColor", colour);
        m.SetFloat("_Saturation", saturation);
        m.SetFloat("_AlphaClip", 1f); m.EnableKeyword("_ALPHATEST_ON"); m.SetFloat("_Cutoff", 0.4f);
        m.SetFloat("_Cull", 0f);
        m.SetFloat("_Translucency", 0.35f); m.SetColor("_TransColor", new Color(0.85f, 1f, 0.7f));
        m.SetFloat("_Wind", 1f); m.EnableKeyword("_WIND");
        m.SetFloat("_WindStrength", 0.03f); m.SetFloat("_WindHeight", 8f); m.SetFloat("_FlutterStrength", 0.03f);
        m.renderQueue = (int)RenderQueue.AlphaTest;
        m.SetOverrideTag("RenderType", "TransparentCutout");
        return m;
    }

    private static Material StoneMaterial(string name, Color colour, Color emission, Texture glow = null)
    {
        var m = Mat(name);
        m.SetColor("_BaseColor", colour);
        m.SetColor("_EmissionColor", emission);
        m.SetTexture("_EmissionMap", glow);
        m.SetFloat("_Emission", 1f); m.EnableKeyword("_EMISSION");
        return m;
    }

    /// <summary>Radial glow for the disc: v 0 = rim, 1 = centre. Bright middle, softer towards a thin lit rim.</summary>
    private static Texture2D DiscGlowTexture()
    {
        string path = OuterGardenV2Builder.Art + "/Textures/Moss Ring Disc Glow.png";
        const int H = 128;
        var tex = new Texture2D(4, H, TextureFormat.RGB24, false);
        for (int y = 0; y < H; y++)
        {
            float v = (y + 0.5f) / H;
            float g = Mathf.Lerp(0.3f, 1f, Mathf.SmoothStep(0f, 1f, v * 1.15f)) + 0.45f * Mathf.Exp(-v * v * 1800f);
            for (int x = 0; x < 4; x++) tex.SetPixel(x, y, new Color(g, g, g));
        }
        System.IO.File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        var ti = (TextureImporter)AssetImporter.GetAtPath(path);
        ti.wrapMode = TextureWrapMode.Clamp; ti.textureCompression = TextureImporterCompression.Uncompressed;
        ti.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    // ==========================================================================================
    // Colliders and effects
    // ==========================================================================================

    private static void Colliders(Transform root)
    {
        var holder = new GameObject("Colliders").transform;
        holder.SetParent(root, false);
        // The platform: a drum the player floats up onto.
        var drum = new GameObject("Platform");
        drum.transform.SetParent(holder, false);
        var mc = drum.AddComponent<MeshCollider>();
        mc.sharedMesh = OuterGardenV2Builder.SaveMesh(Lathe(new[] { new Vector2(0f, -1.7f), new Vector2(5.1f, -1.7f), new Vector2(5.4f, 0.6f), new Vector2(DiscRadius, DiscTop), new Vector2(0f, DiscTop) }, 24, 0f), "Moss Ring - Collider");
        mc.convex = true;
        // The ring: capsules along its curve, so the player can pass through the opening.
        const int n = 14;
        for (int i = 0; i < n; i++)
        {
            float u = (i + 0.5f) * Mathf.PI * 2f / n;
            var p = new Vector3(Mathf.Cos(u) * RingRadius, RingY + Mathf.Sin(u) * RingRadius, RingZ);
            if (p.y < DiscTop - 0.8f) continue;
            var go = new GameObject("Ring " + i);
            go.transform.SetParent(holder, false);
            go.transform.localPosition = p;
            go.transform.localRotation = Quaternion.Euler(0f, 0f, u * Mathf.Rad2Deg);
            var c = go.AddComponent<CapsuleCollider>();
            c.direction = 1; c.radius = TubeRadius + 0.1f;
            c.height = 2f * Mathf.PI * RingRadius / n + c.radius * 1.4f;
        }
    }

    private static void Effects(Transform root)
    {
        Material Load(string n) => AssetDatabase.LoadAssetAtPath<Material>(OuterGardenV2Builder.Art + "/Materials/" + n + ".mat");
        var fx = new GameObject("Effects").transform;
        fx.SetParent(root, false);

        var mist = Load("V2 Fall Mist");
        if (mist)
        {
            // Bright mist behind the ring, so it stands out as a dark wreath, and a thin veil on the water.
            OuterGardenV2Builder.MistEmitter("Mist Behind Ring", fx, root.TransformPoint(0f, 3.2f, -6.5f), root.rotation, new Vector3(7f, 3.5f, 1.5f), 12, new Vector2(6f, 9.5f), new Vector2(9f, 14f), new Color(0.95f, 1f, 1f, 0.3f), new Vector3(0.2f, 0.12f, 0.1f), mist);
            OuterGardenV2Builder.MistEmitter("Mist On Water", fx, root.TransformPoint(0f, 0.5f, 0f), root.rotation, new Vector3(17f, 0.4f, 15f), 14, new Vector2(3.5f, 6f), new Vector2(8f, 12f), new Color(0.9f, 0.97f, 1f, 0.16f), new Vector3(0.25f, 0.05f, 0.25f), mist);
        }

        // Blue lights on the waterline under the moss.
        var halo = Load("V2 Halo");
        if (halo)
        {
            var ps = CircleEmitter("Water Lights", fx, 0.1f, 5.45f, halo);
            var main = ps.main;
            main.maxParticles = 30; main.startLifetime = new ParticleSystem.MinMaxCurve(4f, 7f); main.startSpeed = 0f;
            main.startSize = new ParticleSystem.MinMaxCurve(0.6f, 1.2f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(0.2f, 0.55f, 1f, 1f), new Color(0.35f, 0.85f, 1f, 1f));
            var em = ps.emission; em.rateOverTime = 5f;
            var col = ps.colorOverLifetime; col.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                      new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.3f), new GradientAlphaKey(1f, 0.7f), new GradientAlphaKey(0f, 1f) });
            col.color = g;
            ps.Play();
        }

        // Water dripping off the moss in thin threads.
        var rain = Load("V2 Rain");
        if (rain)
        {
            var ps = CircleEmitter("Drips", fx, 0.5f, 5.6f, rain);
            var main = ps.main;
            main.maxParticles = 60; main.startLifetime = 0.34f; main.startSpeed = 0f; main.gravityModifier = 0.8f;
            main.startSize = new ParticleSystem.MinMaxCurve(0.025f, 0.045f);
            main.startColor = new Color(0.85f, 0.95f, 1f, 0.9f);
            var em = ps.emission; em.rateOverTime = 110f;
            var r = ps.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch; r.lengthScale = 5f; r.velocityScale = 0.08f;
            ps.Play();
        }
    }

    private static ParticleSystem CircleEmitter(string name, Transform parent, float y, float radius, Material mat)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = new Vector3(0f, y, 0f);
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = true; main.prewarm = true; main.playOnAwake = true;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.cullingMode = ParticleSystemCullingMode.PauseAndCatchup;
        var sh = ps.shape; sh.enabled = true; sh.shapeType = ParticleSystemShapeType.Circle;
        sh.radius = radius; sh.radiusThickness = 0.02f; sh.rotation = new Vector3(90f, 0f, 0f);
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        return ps;
    }
}
