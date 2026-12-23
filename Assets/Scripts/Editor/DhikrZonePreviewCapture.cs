using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Renders the preview picture each Dhikr zone shows on its card in the zone picker
/// (<see cref="DhikrZonePickerPanel"/>) and saves it as a sprite at
/// Assets/Resources/&lt;<see cref="DhikrZoneCatalog.Entry.Preview"/>&gt;.png.
///
/// The camera copies the scene's main camera (sky, post-processing) and frames the zone's root from a
/// raised three-quarter view. Re-run Tools > Environment > Dhikr Zones > Capture Previews after changing a zone.
/// </summary>
public static class DhikrZonePreviewCapture
{
    private const int Width = 1024, Height = 768; // 4:3, the card's preview frame
    private const string ResourcesDir = "Assets/Resources";

    /// <summary>Children left out of the framing (far-off scenery and the kilometre-wide clouds around Zone 1).</summary>
    private static readonly string[] IgnoreForFraming = { "Distant Islets", DhikrZone1Clouds.CloudsName };

    /// <summary>
    /// Per-zone framing: the child to frame instead of the whole root, and the camera's pitch. Zone 2 is
    /// framed on its centre island, leaving out the falls below it, the distant islands and the kilometre-wide cloud banks.
    /// </summary>
    private static readonly System.Collections.Generic.Dictionary<string, (string focusChild, float pitch)> Framing =
        new System.Collections.Generic.Dictionary<string, (string, float)>
        {
            { DhikrZoneVisibility.RootName, (null, 30f) },
            { DhikrZoneVisibility.Zone2RootName, ("Floating Islands/Centre Island/Grass Top", 22f) },
        };

    [MenuItem("Tools/Environment/Dhikr Zones/Capture Previews")]
    public static void CaptureAll()
    {
        foreach (DhikrZoneCatalog.Entry entry in DhikrZoneCatalog.All)
        {
            GameObject root = FindRoot(entry.RootName);
            if (root == null)
            {
                Debug.LogWarning($"[DhikrZonePreviewCapture] {entry.RootName} is not in the open scene; skipped {entry.Zone}.");
                continue;
            }
            // The zones float near each other above the garden: keep the others and the garden, which the game
            // does not draw from up there, out of the picture.
            var hidden = new System.Collections.Generic.List<GameObject>();
            var others = new System.Collections.Generic.List<string> { "Environment" };
            foreach (DhikrZoneCatalog.Entry other in DhikrZoneCatalog.All)
                if (other != entry) others.Add(other.RootName);
            foreach (string name in others)
            {
                GameObject otherRoot = FindRoot(name);
                if (otherRoot == null || !otherRoot.activeSelf) continue;
                otherRoot.SetActive(false);
                hidden.Add(otherRoot);
            }
            try { Capture(entry, root); }
            finally { foreach (GameObject g in hidden) g.SetActive(true); }
        }
        AssetDatabase.Refresh();
    }

    private static GameObject FindRoot(string name)
    {
        foreach (GameObject g in UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetRootGameObjects())
            if (g.name == name) return g;
        return null;
    }

    private static void Capture(DhikrZoneCatalog.Entry entry, GameObject root)
    {
        bool wasActive = root.activeSelf;
        root.SetActive(true);

        Framing.TryGetValue(root.name, out var framing);
        Transform focusRoot = framing.focusChild != null ? root.transform.Find(framing.focusChild) : null;
        Bounds b = FramingBounds(focusRoot != null ? focusRoot.gameObject : root);
        float radius = Mathf.Max(b.extents.x, b.extents.z);
        float pitch = framing.pitch > 0f ? framing.pitch : 30f;

        var camGo = new GameObject("Dhikr Zone Preview Camera") { hideFlags = HideFlags.HideAndDontSave };
        var cam = camGo.AddComponent<Camera>();
        if (Camera.main != null) cam.CopyFrom(Camera.main);
        cam.fieldOfView = 40f;
        cam.nearClipPlane = 0.5f;
        cam.farClipPlane = 3000f;

        // Raised three-quarter view, far enough back to hold the whole zone.
        Quaternion look = Quaternion.Euler(pitch, 25f, 0f);
        float dist = radius / Mathf.Sin(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * 0.95f;
        Vector3 focus = new Vector3(b.center.x, b.min.y + b.size.y * 0.25f, b.center.z);
        cam.transform.SetPositionAndRotation(focus - look * Vector3.forward * dist, look);

        var rt = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
        cam.targetTexture = rt;
        cam.Render();

        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = rt;
        var tex = new Texture2D(Width, Height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
        tex.Apply();
        RenderTexture.active = previous;

        string assetPath = $"{ResourcesDir}/{entry.Preview}.png";
        Directory.CreateDirectory(Path.GetDirectoryName(assetPath));
        File.WriteAllBytes(assetPath, tex.EncodeToPNG());

        cam.targetTexture = null;
        Object.DestroyImmediate(tex);
        Object.DestroyImmediate(rt);
        Object.DestroyImmediate(camGo);
        root.SetActive(wasActive);

        AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
        if (AssetImporter.GetAtPath(assetPath) is TextureImporter importer)
        {
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.mipmapEnabled = false;
            importer.maxTextureSize = 1024;
            importer.textureCompression = TextureImporterCompression.CompressedHQ;
            importer.SaveAndReimport();
        }
        Debug.Log($"[DhikrZonePreviewCapture] Saved {assetPath}");
    }

    private static Bounds FramingBounds(GameObject root)
    {
        bool any = false;
        Bounds b = new Bounds(root.transform.position, Vector3.zero);
        foreach (Renderer r in root.GetComponentsInChildren<Renderer>())
        {
            if (r is ParticleSystemRenderer) continue;
            bool skip = false;
            foreach (string n in IgnoreForFraming)
                if (r.transform.IsChildOf(root.transform) && HasAncestor(r.transform, root.transform, n)) { skip = true; break; }
            if (skip) continue;
            if (!any) { b = r.bounds; any = true; }
            else b.Encapsulate(r.bounds);
        }
        return b;
    }

    private static bool HasAncestor(Transform t, Transform stop, string name)
    {
        for (; t != null && t != stop; t = t.parent)
            if (t.name == name) return true;
        return false;
    }
}
