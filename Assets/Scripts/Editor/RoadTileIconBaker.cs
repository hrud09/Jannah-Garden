using System.IO;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// Bakes a tray icon for every Garden Tile from the tile's own mesh, so the card the player taps
/// shows the stone they are about to lay rather than its name.
///
/// <para>Each icon is rendered at neutral white with the real stone material, lit from the side at a
/// shallow three-quarter angle so the slab reads as a solid object with thickness instead of a flat
/// silhouette. White is the point: the laid tile is the same mesh tinted by a palette swatch, so the
/// UI can tint this one sprite to any of the thirteen colours and be exactly right, instead of
/// thirteen sprites per tile sitting in memory.</para>
///
/// <para>Safe to re-run — it overwrites the PNGs and re-assigns <see cref="RoadTileLayout.tileIcons"/>.</para>
/// </summary>
public static class RoadTileIconBaker
{
    private const string IconFolder = "Assets/2D Assets/UI/Asset Icons/Tiles";
    private const int IconSize = 256;

    /// <summary>Camera pitch, degrees. Flat-on reads as a sticker; this shows the tile's edge.</summary>
    private const float Pitch = 52f;

    /// <summary>Camera yaw, degrees. Off-axis so square tiles do not look like plain rectangles.</summary>
    private const float Yaw = 24f;

    /// <summary>Slack around the mesh inside the frame, as a fraction of its size.</summary>
    private const float Padding = 1.14f;

    [MenuItem("Jannah/Roads/Bake Tile Icons")]
    public static void BakeMenu()
    {
        RoadDecorationManager roads = Object.FindFirstObjectByType<RoadDecorationManager>(FindObjectsInactive.Include);
        RoadTileLayout layout = roads != null ? roads.Layout : null;
        if (layout == null)
        {
            Debug.LogError("[Roads] No RoadDecorationManager with a layout in the scene — open the garden scene first.");
            return;
        }
        Bake(layout);
    }

    public static void Bake(RoadTileLayout layout)
    {
        if (layout == null || layout.nearMeshes == null || layout.nearMeshes.Length == 0)
        {
            Debug.LogError("[Roads] The layout has no tile meshes to bake icons from.");
            return;
        }

        Directory.CreateDirectory(IconFolder);

        int layer = FreeLayer();
        bool fogWas = RenderSettings.fog;
        RenderSettings.fog = false;

        GameObject rig = new GameObject("~TileIconRig") { hideFlags = HideFlags.HideAndDontSave };
        // Parked far from the garden so nothing in the scene can wander into frame.
        rig.transform.position = new Vector3(0f, 10000f, 0f);

        Material white = layout.material != null ? new Material(layout.material) : null;
        if (white != null)
        {
            white.hideFlags = HideFlags.HideAndDontSave;
            white.SetColor("_BaseColor", Color.white);
            white.SetColor("_Color", Color.white);
        }

        Camera cam = BuildCamera(rig.transform, layer);
        Light key = BuildLight(rig.transform, layer);

        var subject = new GameObject("Subject", typeof(MeshFilter), typeof(MeshRenderer)) { layer = layer };
        subject.transform.SetParent(rig.transform, false);
        var filter = subject.GetComponent<MeshFilter>();
        var renderer = subject.GetComponent<MeshRenderer>();
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        if (white != null) renderer.sharedMaterial = white;

        var paths = new string[layout.nearMeshes.Length];

        try
        {
            for (int i = 0; i < layout.nearMeshes.Length; i++)
            {
                Mesh mesh = layout.nearMeshes[i];
                if (mesh == null) continue;

                filter.sharedMesh = mesh;
                FrameMesh(cam, rig.transform, mesh);

                Texture2D png = Render(cam);
                string path = $"{IconFolder}/TileIcon_{Sanitise(layout.NameOf(i))}.png";
                File.WriteAllBytes(path, png.EncodeToPNG());
                Object.DestroyImmediate(png);
                paths[i] = path;
            }
        }
        finally
        {
            Object.DestroyImmediate(rig);
            if (white != null) Object.DestroyImmediate(white);
            RenderSettings.fog = fogWas;
        }

        AssetDatabase.Refresh();

        var sprites = new Sprite[paths.Length];
        for (int i = 0; i < paths.Length; i++)
        {
            if (string.IsNullOrEmpty(paths[i])) continue;
            ImportAsSprite(paths[i]);
            sprites[i] = AssetDatabase.LoadAssetAtPath<Sprite>(paths[i]);
        }

        layout.tileIcons = sprites;
        EditorUtility.SetDirty(layout);
        AssetDatabase.SaveAssets();

        int baked = 0;
        foreach (Sprite s in sprites) if (s != null) baked++;
        Debug.Log($"[Roads] Baked {baked} tile icons into {IconFolder} and assigned them to {layout.name}.");
    }

    // ─── Rig ───────────────────────────────────────────────────────────────────

    private static Camera BuildCamera(Transform parent, int layer)
    {
        var go = new GameObject("Icon Camera", typeof(Camera)) { layer = layer };
        go.transform.SetParent(parent, false);

        Camera cam = go.GetComponent<Camera>();
        cam.orthographic = true;
        cam.clearFlags = CameraClearFlags.SolidColor;
        // Alpha 0: the icon sits on whatever card colour the UI puts behind it.
        cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
        cam.cullingMask = 1 << layer;
        cam.nearClipPlane = 0.01f;
        cam.farClipPlane = 50f;
        cam.allowHDR = false;
        cam.allowMSAA = true;
        cam.enabled = false;

        var urp = go.GetComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>();
        if (urp != null)
        {
            urp.renderPostProcessing = false;
            urp.renderShadows = false;
            urp.requiresColorOption = UnityEngine.Rendering.Universal.CameraOverrideOption.Off;
            urp.requiresDepthOption = UnityEngine.Rendering.Universal.CameraOverrideOption.Off;
        }
        return cam;
    }

    private static Light BuildLight(Transform parent, int layer)
    {
        var go = new GameObject("Icon Key Light", typeof(Light)) { layer = layer };
        go.transform.SetParent(parent, false);
        // Down and across from the camera's left: the near edge of the slab catches the light, the
        // far one falls away, and the tile reads as something you could pick up.
        go.transform.rotation = Quaternion.Euler(48f, Yaw - 42f, 0f);

        Light l = go.GetComponent<Light>();
        l.type = LightType.Directional;
        l.intensity = 1.25f;
        l.color = new Color(1f, 0.98f, 0.94f);
        l.shadows = LightShadows.None;
        l.cullingMask = 1 << layer;
        return l;
    }

    /// <summary>Points the camera at the mesh and zooms it so the tile fills the frame.</summary>
    private static void FrameMesh(Camera cam, Transform rig, Mesh mesh)
    {
        Bounds b = mesh.bounds;
        Vector3 centre = rig.position + b.center;

        Quaternion rot = Quaternion.Euler(Pitch, Yaw, 0f);
        float radius = Mathf.Max(0.02f, b.extents.magnitude);

        cam.transform.rotation = rot;
        cam.transform.position = centre - rot * Vector3.forward * (radius * 4f);
        cam.orthographicSize = radius * Padding;
        cam.nearClipPlane = 0.01f;
        cam.farClipPlane = radius * 10f;
    }

    private static Texture2D Render(Camera cam)
    {
        // Rendered at 2x and downsampled by the importer's mip chain would soften it; supersampling
        // here instead keeps the tile's edge crisp against transparency, which is where a baked icon
        // usually falls apart.
        const int super = 2;
        var rt = new RenderTexture(IconSize * super, IconSize * super, 24, RenderTextureFormat.ARGB32)
        {
            antiAliasing = 4,
        };

        RenderTexture previous = RenderTexture.active;
        cam.targetTexture = rt;
        cam.Render();

        RenderTexture.active = rt;
        var full = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false, true);
        full.ReadPixels(new Rect(0f, 0f, rt.width, rt.height), 0, 0);
        full.Apply();

        RenderTexture.active = previous;
        cam.targetTexture = null;
        rt.Release();
        Object.DestroyImmediate(rt);

        Texture2D small = Downsample(full, IconSize, IconSize);
        Object.DestroyImmediate(full);
        return small;
    }

    /// <summary>
    /// Box-filters the supersampled render down to the icon size, averaging in straight (un-premultiplied)
    /// colour weighted by alpha. Averaging RGB without that weight drags the transparent background's
    /// black into every edge pixel, which is what gives baked icons their dark fringe.
    /// </summary>
    private static Texture2D Downsample(Texture2D src, int width, int height)
    {
        int fx = src.width / width, fy = src.height / height;
        Color[] source = src.GetPixels();
        var result = new Color[width * height];

        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            float r = 0f, g = 0f, b = 0f, a = 0f;
            for (int sy = 0; sy < fy; sy++)
            for (int sx = 0; sx < fx; sx++)
            {
                Color c = source[(y * fy + sy) * src.width + (x * fx + sx)];
                r += c.r * c.a;
                g += c.g * c.a;
                b += c.b * c.a;
                a += c.a;
            }
            int n = fx * fy;
            float alpha = a / n;
            result[y * width + x] = alpha > 0.0001f
                ? new Color(r / a, g / a, b / a, alpha)
                : new Color(1f, 1f, 1f, 0f);
        }

        var dst = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
        dst.SetPixels(result);
        dst.Apply();
        return dst;
    }

    private static void ImportAsSprite(string path)
    {
        var importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer == null) return;
        importer.textureType = TextureImporterType.Sprite;
        importer.spriteImportMode = SpriteImportMode.Single;
        importer.alphaIsTransparency = true;
        importer.mipmapEnabled = false;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.filterMode = FilterMode.Bilinear;
        importer.textureCompression = TextureImporterCompression.CompressedHQ;
        importer.SaveAndReimport();
    }

    /// <summary>A layer nothing in the project uses, so the bake camera can see only its own subject.</summary>
    private static int FreeLayer()
    {
        for (int i = 31; i >= 8; i--)
            if (string.IsNullOrEmpty(LayerMask.LayerToName(i))) return i;
        return 31;
    }

    private static string Sanitise(string name)
    {
        var sb = new System.Text.StringBuilder(name.Length);
        foreach (char c in name)
            sb.Append(char.IsLetterOrDigit(c) ? c : '_');
        return sb.ToString();
    }
}
