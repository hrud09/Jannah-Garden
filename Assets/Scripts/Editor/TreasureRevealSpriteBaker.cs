using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Bakes a flat sprite of every treasure-box reward from its <c>revealModel</c>, for
/// <see cref="TreasureRewardRevealPanel"/> to fill in as the tier's boxes are opened.
///
/// <para>The panel draws the reward twice - once near-black as the locked silhouette, once in colour
/// clipped to the unlocked fraction - so both readings come from this one PNG. It is rendered in a
/// scratch rig on its own culling layer, lit by two directional lights and shot by an orthographic
/// camera framed to the model's bounds, so every reward lands at the same size and angle no matter how
/// the source model was authored. The background is transparent: the alpha is the silhouette, which is
/// what lets the dark copy read as a shape rather than a box.</para>
///
/// <para>Run it from <c>Jannah/Treasure Box/Bake Reveal Sprites</c>. It writes to
/// <c>Assets/UI/TreasureReveal/</c>, imports each PNG as a sprite with alpha-is-transparency, and
/// assigns it to the reward's <c>revealSprite</c>. Editor-only; rewards with no model are skipped and
/// fall back to their <c>itemIcon</c> at runtime.</para>
/// </summary>
public static class TreasureRevealSpriteBaker
{
    private const string DataPath = "Assets/Resources/TreasureBoxRewardItemsData.asset";
    private const string OutFolder = "Assets/UI/TreasureReveal";
    private const int Size = 512;

    /// <summary>Angle the reward is shot from: a three-quarter view, slightly above eye level.</summary>
    private static readonly Quaternion ViewRotation = Quaternion.Euler(18f, 150f, 0f);

    [MenuItem("Jannah/Treasure Box/Bake Reveal Sprites")]
    public static void Bake()
    {
        var data = AssetDatabase.LoadAssetAtPath<TreasureBoxRewardItemsData>(DataPath);
        if (data == null)
        {
            Debug.LogError("[TreasureRevealSpriteBaker] No reward data at " + DataPath + ".");
            return;
        }

        Directory.CreateDirectory(OutFolder);

        int baked = 0;
        int skipped = 0;

        try
        {
            foreach (TreasureBoxRewardItemData item in data.AllItems())
            {
                if (item == null || item.revealModel == null || string.IsNullOrEmpty(item.itemID))
                {
                    skipped++;
                    continue;
                }

                EditorUtility.DisplayProgressBar("Baking reveal sprites", item.itemID, baked / 40f);

                string path = OutFolder + "/Reveal_" + item.itemID + ".png";
                if (!Render(item.revealModel, path))
                {
                    skipped++;
                    continue;
                }

                Import(path);
                item.revealSprite = AssetDatabase.LoadAssetAtPath<Sprite>(path);
                baked++;
            }
        }
        finally
        {
            EditorUtility.ClearProgressBar();
        }

        EditorUtility.SetDirty(data);
        AssetDatabase.SaveAssets();
        Debug.Log("[TreasureRevealSpriteBaker] Baked " + baked + " reveal sprites into " + OutFolder +
                  " (" + skipped + " skipped for having no revealModel).");
    }

    /// <summary>
    /// Renders one model to a transparent PNG. Everything is built, shot and destroyed inside this
    /// call, far from the origin and on a dedicated culling mask, so an open scene is never disturbed.
    /// Returns false when the model has nothing to draw.
    /// </summary>
    private static bool Render(GameObject model, string pngPath)
    {
        const int layer = 31;
        Vector3 stage = new Vector3(0f, 10000f, 0f);

        GameObject instance = Object.Instantiate(model, stage, ViewRotation);
        instance.hideFlags = HideFlags.HideAndDontSave;
        StripGhosts(instance);
        SetLayerDeep(instance.transform, layer);

        Bounds bounds;
        if (!TryGetBounds(instance, out bounds))
        {
            Object.DestroyImmediate(instance);
            return false;
        }

        var camGo = new GameObject("RevealBakeCamera") { hideFlags = HideFlags.HideAndDontSave };
        var cam = camGo.AddComponent<Camera>();
        cam.transform.position = bounds.center - ViewRotation * Vector3.forward * (bounds.extents.magnitude * 4f);
        cam.transform.rotation = ViewRotation;
        cam.orthographic = true;
        // Framed to what the camera actually sees of the bounds, not to their diagonal: sizing by the
        // diagonal leaves a tall reward swimming in empty pixels, and the panel then fills a third of
        // mostly nothing. A twentieth of headroom keeps the silhouette's edge off the texture border.
        cam.orthographicSize = ViewHalfExtent(bounds, cam.transform) * 1.05f;
        cam.nearClipPlane = 0.01f;
        cam.farClipPlane = bounds.extents.magnitude * 12f;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(1f, 1f, 1f, 0f);
        cam.cullingMask = 1 << layer;
        cam.allowHDR = false;

        GameObject key = MakeLight(new Vector3(40f, -35f, 0f), 1.25f, layer);
        GameObject fill = MakeLight(new Vector3(12f, 160f, 0f), 0.45f, layer);

        var rt = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
        var png = new Texture2D(Size, Size, TextureFormat.RGBA32, false);

        cam.targetTexture = rt;
        cam.Render();

        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = rt;
        png.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
        png.Apply();
        RenderTexture.active = previous;

        Texture2D cropped = CropToArtwork(png);
        File.WriteAllBytes(pngPath, cropped.EncodeToPNG());

        cam.targetTexture = null;
        if (cropped != png) Object.DestroyImmediate(cropped);
        Object.DestroyImmediate(png);
        rt.Release();
        Object.DestroyImmediate(rt);
        Object.DestroyImmediate(camGo);
        Object.DestroyImmediate(key);
        Object.DestroyImmediate(fill);
        Object.DestroyImmediate(instance);
        return true;
    }

    /// <summary>
    /// Drops the ghost stand-ins and outline shells the retired puzzle-piece reveal left on these
    /// models. They are translucent copies sitting exactly on top of the real meshes, so baking them in
    /// would wash the whole sprite out.
    /// </summary>
    private static void StripGhosts(GameObject instance)
    {
        foreach (Transform t in instance.GetComponentsInChildren<Transform>(true))
        {
            if (t == null) continue;
            if (t.name == "Ghost" || t.name == "Outline") Object.DestroyImmediate(t.gameObject);
        }

        // Stage-driven parts are authored switched off; the bake wants the finished reward entire.
        foreach (Transform t in instance.GetComponentsInChildren<Transform>(true))
            if (t != null) t.gameObject.SetActive(true);
    }

    /// <summary>
    /// Trims the transparent margin off a render, leaving a sprite whose rect is exactly the reward.
    ///
    /// <para>This is what makes the reveal's percentage honest. The panel uncovers a fraction of the
    /// image's rect, so any transparent padding baked into that rect is counted as reward: a tree
    /// centred in a square render with empty sky above and ground below reads as a third uncovered
    /// while barely any of the trunk has appeared. Cropping to the artwork makes a third of the rect a
    /// third of the reward.</para>
    /// </summary>
    private static Texture2D CropToArtwork(Texture2D source)
    {
        Color32[] pixels = source.GetPixels32();
        int w = source.width, h = source.height;

        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                // Anti-aliased edges fade to nearly nothing; anything this faint is a stray fringe,
                // not artwork, and letting it set the bounds would put the padding back.
                if (pixels[row + x].a <= 8) continue;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        if (maxX < minX || maxY < minY) return source;

        const int margin = 2;
        minX = Mathf.Max(0, minX - margin);
        minY = Mathf.Max(0, minY - margin);
        maxX = Mathf.Min(w - 1, maxX + margin);
        maxY = Mathf.Min(h - 1, maxY + margin);

        int cw = maxX - minX + 1, ch = maxY - minY + 1;
        if (cw == w && ch == h) return source;

        var cropped = new Texture2D(cw, ch, TextureFormat.RGBA32, false);
        cropped.SetPixels(source.GetPixels(minX, minY, cw, ch));
        cropped.Apply();
        return cropped;
    }

    /// <summary>
    /// Half the height the bounds need on screen from <paramref name="view"/>, which for a square
    /// render target is also half the width they need: the eight corners are taken into the camera's
    /// own space and the largest offset in either axis wins.
    /// </summary>
    private static float ViewHalfExtent(Bounds bounds, Transform view)
    {
        Vector3 c = bounds.center, e = bounds.extents;
        float half = 0f;

        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3(
                c.x + ((i & 1) == 0 ? -e.x : e.x),
                c.y + ((i & 2) == 0 ? -e.y : e.y),
                c.z + ((i & 4) == 0 ? -e.z : e.z));

            Vector3 local = view.InverseTransformPoint(corner);
            half = Mathf.Max(half, Mathf.Abs(local.x), Mathf.Abs(local.y));
        }

        return Mathf.Max(half, 0.0001f);
    }

    private static bool TryGetBounds(GameObject instance, out Bounds bounds)
    {
        bounds = default;
        bool any = false;
        foreach (Renderer r in instance.GetComponentsInChildren<Renderer>())
        {
            if (r == null || !r.enabled || r is ParticleSystemRenderer) continue;
            if (!any) { bounds = r.bounds; any = true; }
            else bounds.Encapsulate(r.bounds);
        }
        return any;
    }

    private static GameObject MakeLight(Vector3 euler, float intensity, int layer)
    {
        var go = new GameObject("RevealBakeLight") { hideFlags = HideFlags.HideAndDontSave };
        go.transform.rotation = Quaternion.Euler(euler);
        var light = go.AddComponent<Light>();
        light.type = LightType.Directional;
        light.intensity = intensity;
        light.cullingMask = 1 << layer;
        light.shadows = LightShadows.None;
        return go;
    }

    private static void SetLayerDeep(Transform t, int layer)
    {
        t.gameObject.layer = layer;
        for (int i = 0; i < t.childCount; i++) SetLayerDeep(t.GetChild(i), layer);
    }

    private static void Import(string path)
    {
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        var importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer == null) return;

        importer.textureType = TextureImporterType.Sprite;
        importer.spriteImportMode = SpriteImportMode.Single;
        importer.alphaIsTransparency = true;
        importer.mipmapEnabled = false;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.filterMode = FilterMode.Bilinear;
        importer.SaveAndReimport();
    }

}
