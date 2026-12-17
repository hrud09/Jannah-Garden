using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/// <summary>
/// One-click import of Zaman's environment update into the main scene, for a project where the
/// ToonScapes "Spring Isles" pack was imported fresh from the Asset Store.
///
/// Tools > Zaman > Import Environment Update does, in order:
///  1. Pack: finds ToonScapes wherever the Asset Store put it, moves it to Assets/Packs and Plugins/ToonScapes
///     (where the builders expect it, and which git ignores), then re-applies Zaman's three fixes: the
///     WindManager.cs build guard, GPU instancing on 32 materials, and Android limits on 69 textures.
///  2. Scene: backs up Assets/Scenes/Jannah Garden.unity, replaces its "Environment" root with the one from
///     Assets/Scenes/Zaman/Jannah Garden Zaman Update.unity, and reconnects every link between Environment and
///     the rest of the scene (managers -> terrain, optimizer -> jungle, Road Tiles -> crosshair, ...) by
///     hierarchy path. Nothing outside Environment is touched. The scene is saved and a report is shown.
///
/// Running it twice is safe: step 1 changes nothing the second time, and step 2 just swaps again.
/// </summary>
public static class ZamanEnvironmentImporter
{
    public const string PackRoot = "Assets/Packs and Plugins/ToonScapes";
    public const string MainScenePath = "Assets/Scenes/Jannah Garden.unity";
    public const string SourceScenePath = "Assets/Scenes/Zaman/Jannah Garden Zaman Update.unity";
    public const string BackupFolder = "Assets/Scenes/Backups";
    public const string EnvironmentRoot = "Environment";
    private const string Title = "Import Zaman's Environment Update";

    [MenuItem("Tools/Zaman/Import Environment Update (One Click)", false, 0)]
    public static void RunFromMenu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            EditorUtility.DisplayDialog(Title, "Stop Play mode first.", "OK");
            return;
        }
        if (!EditorUtility.DisplayDialog(Title,
                "This will:\n\n" +
                "1. Set up the ToonScapes Spring Isles pack (move it to Packs and Plugins and apply Zaman's fixes).\n" +
                "2. Back up your Jannah Garden scene to Assets/Scenes/Backups.\n" +
                "3. Replace ONLY the 'Environment' group in Jannah Garden with Zaman's, and reconnect its links.\n\n" +
                "Your UI, managers, player and everything else outside 'Environment' stay as they are.",
                "Import", "Cancel"))
            return;
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

        var log = new StringBuilder();
        bool ok;
        try
        {
            ok = PreparePack(log);
            if (ok) ok = SwapEnvironment(MainScenePath, SourceScenePath, true, log);
        }
        catch (Exception e)
        {
            log.AppendLine("FAILED: " + e);
            ok = false;
        }
        finally { EditorUtility.ClearProgressBar(); }

        LastReport = log.ToString();
        Debug.Log("[Zaman Import]\n" + LastReport);
        EditorUtility.DisplayDialog(Title,
            (ok ? "Done. Jannah Garden now has Zaman's Environment and was saved.\n\n"
                : "Stopped before finishing. Nothing in your scene was saved.\n\n") +
            Summarize(LastReport) + "\n\nThe full report is in the Console.", "OK");
    }

    [MenuItem("Tools/Zaman/Set Up ToonScapes Pack Only", false, 1)]
    public static void PreparePackFromMenu()
    {
        var log = new StringBuilder();
        bool ok;
        try { ok = PreparePack(log); }
        finally { EditorUtility.ClearProgressBar(); }
        LastReport = log.ToString();
        Debug.Log("[Zaman Import]\n" + LastReport);
        EditorUtility.DisplayDialog(Title, (ok ? "ToonScapes is set up.\n\n" : "Problem:\n\n") + Summarize(LastReport), "OK");
    }

    /// <summary>The last run's report (also logged to the Console).</summary>
    public static string LastReport = "";

    private static string Summarize(string report)
    {
        var lines = report.Split('\n').Where(l => l.StartsWith("* ") || l.StartsWith("FAILED") || l.StartsWith("PROBLEM")).ToArray();
        string s = string.Join("\n", lines.Take(14));
        if (lines.Length > 14) s += "\n...";
        return s;
    }

    // =====================================================================================================
    // 1. ToonScapes pack
    // =====================================================================================================

    public static bool PreparePack(StringBuilder log)
    {
        string veg = AssetDatabase.GUIDToAssetPath(ZamanEnvironmentImporterData.VegetationMaterialGuid);
        string shader = AssetDatabase.GUIDToAssetPath(ZamanEnvironmentImporterData.SurfaceShaderGuid);
        string tree = AssetDatabase.GUIDToAssetPath(ZamanEnvironmentImporterData.TreePrefabGuid);
        if (string.IsNullOrEmpty(veg) || string.IsNullOrEmpty(shader) || string.IsNullOrEmpty(tree))
        {
            log.AppendLine("PROBLEM: the ToonScapes Spring Isles pack is not imported (or only partly).");
            log.AppendLine("* Open Window > Package Manager > My Assets, find 'ToonScapes: Spring Isles', click Download, then Import (keep everything ticked). Then run this menu again.");
            return false;
        }

        // --- Move the pack to PackRoot, wherever the Asset Store put it (merging with any files already there).
        EditorUtility.DisplayProgressBar(Title, "Moving ToonScapes into Packs and Plugins...", 0.05f);
        // The pack's own root (normally Assets/ToonScapes) holds "Spring Isles" and "Shared Assets". The default
        // Asset Store location is checked too, in case only part of the pack landed there.
        var roots = new HashSet<string> { PackRootOf(veg, "Spring Isles"), PackRootOf(shader, "Shared Assets") };
        if (AssetDatabase.IsValidFolder("Assets/ToonScapes")) roots.Add("Assets/ToonScapes");
        int moved = 0, conflicts = 0;
        foreach (var root in roots)
        {
            if (string.IsNullOrEmpty(root) || root == PackRoot) continue;
            EnsureFolder(PackRoot);
            MergeFolder(root, PackRoot, log, ref moved, ref conflicts);
            log.AppendLine($"* Moved ToonScapes from {root} to {PackRoot} ({moved} items).");
        }
        if (conflicts > 0)
        {
            log.AppendLine($"PROBLEM: {conflicts} ToonScapes files exist twice (see the lines above). Delete the extra copy outside {PackRoot}, then run this again.");
            return false;
        }
        AssetDatabase.Refresh();

        int fixes = 0;

        // --- WindManager.cs: an unguarded 'using UnityEditor;' breaks player (Android) builds.
        string wind = AssetDatabase.GUIDToAssetPath(ZamanEnvironmentImporterData.WindManagerGuid);
        if (!string.IsNullOrEmpty(wind) && File.Exists(wind))
        {
            if (GuardEditorUsing(wind))
            {
                AssetDatabase.ImportAsset(wind);
                fixes++;
                log.AppendLine("* Patched WindManager.cs (Android build fix).");
            }
        }
        else log.AppendLine("Note: WindManager.cs not found; skipped its build fix.");

        // --- GPU instancing on the materials InstancedSceneryRenderer draws.
        EditorUtility.DisplayProgressBar(Title, "Turning on GPU instancing...", 0.15f);
        int mats = 0, missingMats = 0;
        foreach (var guid in ZamanEnvironmentImporterData.InstancedMaterials)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid));
            if (mat == null) { missingMats++; continue; }
            if (mat.enableInstancing) continue;
            mat.enableInstancing = true;
            EditorUtility.SetDirty(mat);
            mats++;
        }
        if (mats > 0) AssetDatabase.SaveAssets();
        fixes += mats;
        log.AppendLine($"* GPU instancing: turned on for {mats} materials ({ZamanEnvironmentImporterData.InstancedMaterials.Length - mats - missingMats} already on).");
        if (missingMats > 0) log.AppendLine($"PROBLEM: {missingMats} ToonScapes materials are missing; re-import the pack with everything ticked.");

        // --- Android texture limits (memory on phones).
        int texs = 0, missingTex = 0;
        var list = ZamanEnvironmentImporterData.AndroidTextures;
        AssetDatabase.StartAssetEditing();
        try
        {
            for (int i = 0; i < list.Length; i++)
            {
                var t = list[i];
                EditorUtility.DisplayProgressBar(Title, "Android texture limits...", 0.2f + 0.3f * i / list.Length);
                var ti = AssetImporter.GetAtPath(AssetDatabase.GUIDToAssetPath(t.Guid)) as TextureImporter;
                if (ti == null) { missingTex++; continue; }
                var s = ti.GetPlatformTextureSettings("Android");
                bool same = s.overridden && s.maxTextureSize == t.MaxSize && (int)s.format == t.Format &&
                            (int)s.textureCompression == t.Compression && s.compressionQuality == t.Quality &&
                            (int)s.resizeAlgorithm == t.Resize && ti.ignoreMipmapLimit == t.IgnoreMipmapLimit;
                if (same) continue;
                s.name = "Android";
                s.overridden = true;
                s.maxTextureSize = t.MaxSize;
                s.format = (TextureImporterFormat)t.Format;
                s.textureCompression = (TextureImporterCompression)t.Compression;
                s.compressionQuality = t.Quality;
                s.resizeAlgorithm = (TextureResizeAlgorithm)t.Resize;
                ti.SetPlatformTextureSettings(s);
                ti.ignoreMipmapLimit = t.IgnoreMipmapLimit;
                ti.SaveAndReimport();
                texs++;
            }
        }
        finally { AssetDatabase.StopAssetEditing(); }
        fixes += texs;
        log.AppendLine($"* Android texture limits: set on {texs} textures ({list.Length - texs - missingTex} already set).");
        if (missingTex > 0) log.AppendLine($"PROBLEM: {missingTex} ToonScapes textures are missing; re-import the pack with everything ticked.");

        log.AppendLine(fixes == 0 ? "* ToonScapes pack: already set up, nothing to change." : $"* ToonScapes pack: {fixes} fixes applied.");
        return missingMats == 0 && missingTex == 0;
    }

    /// <summary>Wraps a file's 'using UnityEditor;' in #if UNITY_EDITOR, keeping its encoding and line endings.
    /// Returns false when it is already guarded or has no such line.</summary>
    internal static bool GuardEditorUsing(string file)
    {
        byte[] bytes = File.ReadAllBytes(file);
        bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        string text = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
        if (Regex.IsMatch(text, @"#if UNITY_EDITOR[ \t]*\r?\n[ \t]*using UnityEditor;")) return false;
        var rx = new Regex(@"^using UnityEditor;[^\r\n]*?(?=\r?$)", RegexOptions.Multiline);
        if (!rx.IsMatch(text)) return false;
        string nl = text.Contains("\r\n") ? "\r\n" : "\n";
        text = rx.Replace(text, "#if UNITY_EDITOR" + nl +
            "using UnityEditor; // guarded: an unguarded UnityEditor import breaks player (Android) builds" + nl +
            "#endif", 1);
        File.WriteAllBytes(file, new UTF8Encoding(bom).GetPreamble().Concat(new UTF8Encoding(false).GetBytes(text)).ToArray());
        return true;
    }

    /// <summary>The folder that holds <paramref name="folderName"/> in <paramref name="assetPath"/>
    /// ("Assets/ToonScapes" for "Assets/ToonScapes/Spring Isles/...").</summary>
    private static string PackRootOf(string assetPath, string folderName)
    {
        int i = assetPath.IndexOf("/" + folderName + "/", StringComparison.Ordinal);
        return i < 0 ? "" : assetPath.Substring(0, i);
    }

    private static string ParentOf(string path)
    {
        int i = path.LastIndexOf('/');
        return i <= 0 ? "" : path.Substring(0, i);
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = ParentOf(path);
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, path.Substring(parent.Length + 1));
    }

    /// <summary>Moves everything in <paramref name="src"/> into <paramref name="dst"/>, keeping GUIDs (so every
    /// reference survives) and merging into folders that already exist. Deletes <paramref name="src"/> when empty.</summary>
    internal static void MergeFolder(string src, string dst, StringBuilder log, ref int moved, ref int conflicts)
    {
        if (!AssetDatabase.IsValidFolder(dst))
        {
            EnsureFolder(ParentOf(dst));
            string err = AssetDatabase.MoveAsset(src, dst);
            if (string.IsNullOrEmpty(err)) moved++;
            else { conflicts++; log.AppendLine($"  could not move {src}: {err}"); }
            return;
        }
        foreach (var sub in AssetDatabase.GetSubFolders(src))
            MergeFolder(sub, dst + "/" + sub.Substring(src.Length + 1), log, ref moved, ref conflicts);
        foreach (var file in Directory.GetFiles(src))
        {
            if (file.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
            string from = file.Replace('\\', '/');
            string to = dst + "/" + Path.GetFileName(from);
            if (File.Exists(to))
            {
                if (AssetDatabase.AssetPathToGUID(to) == AssetDatabase.AssetPathToGUID(from)) continue;
                conflicts++;
                log.AppendLine($"  duplicate: {from} and {to}");
                continue;
            }
            string err = AssetDatabase.MoveAsset(from, to);
            if (string.IsNullOrEmpty(err)) moved++;
            else { conflicts++; log.AppendLine($"  could not move {from}: {err}"); }
        }
        if (Directory.GetFiles(src).All(f => f.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) &&
            Directory.GetDirectories(src).Length == 0)
            AssetDatabase.DeleteAsset(src);
    }

    // =====================================================================================================
    // 2. Environment swap
    // =====================================================================================================

    /// <summary>A reference found on a component, to be pointed at the equivalent object after the swap.</summary>
    private class Link
    {
        public Component Owner;      // the component holding the field
        public string Property;      // its serialized property path
        public string TargetPath;    // where the referenced object sits (see PathOf)
        public string TargetType;    // "GameObject", or the component type's full name
        public int TargetIndex;      // which component of that type on the object
        public string Describe;      // for the report
    }

    /// <summary>
    /// Replaces the <see cref="EnvironmentRoot"/> root of <paramref name="targetScenePath"/> with the one in
    /// <paramref name="sourceScenePath"/> and reconnects every link across the Environment boundary.
    /// </summary>
    public static bool SwapEnvironment(string targetScenePath, string sourceScenePath, bool backup, StringBuilder log)
    {
        if (!File.Exists(targetScenePath)) { log.AppendLine($"PROBLEM: {targetScenePath} not found."); return false; }
        if (!File.Exists(sourceScenePath)) { log.AppendLine($"PROBLEM: {sourceScenePath} not found. Merge the zaman-environment-update branch first."); return false; }

        if (backup)
        {
            EnsureFolder(BackupFolder);
            string name = Path.GetFileNameWithoutExtension(targetScenePath);
            string dest = $"{BackupFolder}/{name} (before Zaman Environment import {DateTime.Now:yyyy-MM-dd HHmm}).unity";
            if (!AssetDatabase.CopyAsset(targetScenePath, dest)) { log.AppendLine("PROBLEM: could not back up the scene; nothing changed."); return false; }
            log.AppendLine($"* Backup of your scene: {dest}");
        }

        EditorUtility.DisplayProgressBar(Title, "Opening scenes...", 0.55f);
        var target = EditorSceneManager.OpenScene(targetScenePath, OpenSceneMode.Single);
        var source = EditorSceneManager.OpenScene(sourceScenePath, OpenSceneMode.Additive);
        var oldEnv = target.GetRootGameObjects().FirstOrDefault(g => g.name == EnvironmentRoot);
        var newEnv = source.GetRootGameObjects().FirstOrDefault(g => g.name == EnvironmentRoot);
        if (newEnv == null || oldEnv == null)
        {
            EditorSceneManager.CloseScene(source, true);
            log.AppendLine($"PROBLEM: no root '{EnvironmentRoot}' in {(newEnv == null ? sourceScenePath : targetScenePath)}; nothing changed.");
            return false;
        }

        // Links INTO Environment from the rest of the target scene (managers -> terrain, optimizer -> jungle, ...).
        EditorUtility.DisplayProgressBar(Title, "Recording links into Environment...", 0.6f);
        var inbound = new List<Link>();
        foreach (var root in target.GetRootGameObjects())
        {
            if (root == oldEnv) continue;
            foreach (var c in root.GetComponentsInChildren<Component>(true))
                CollectLinks(c, o => IsUnder(o, oldEnv.transform), oldEnv.transform, inbound);
        }

        // Links OUT of the new Environment to the rest of its own scene (Road Tiles -> crosshair, ...).
        EditorUtility.DisplayProgressBar(Title, "Recording links out of Zaman's Environment...", 0.7f);
        var outbound = new List<Link>();
        foreach (var c in newEnv.GetComponentsInChildren<Component>(true))
            CollectLinks(c, o => SceneOf(o) == source && !IsUnder(o, newEnv.transform), null, outbound);

        // Swap. Moving (not copying) keeps prefab instances connected to their prefabs.
        EditorUtility.DisplayProgressBar(Title, "Swapping Environment...", 0.8f);
        int sibling = oldEnv.transform.GetSiblingIndex();
        int oldCount = oldEnv.GetComponentsInChildren<Transform>(true).Length;
        Object.DestroyImmediate(oldEnv);
        SceneManager.MoveGameObjectToScene(newEnv, target);
        newEnv.transform.SetSiblingIndex(sibling);
        int newCount = newEnv.GetComponentsInChildren<Transform>(true).Length;
        log.AppendLine($"* Replaced Environment ({oldCount} objects) with Zaman's ({newCount} objects).");

        // Reconnect.
        EditorUtility.DisplayProgressBar(Title, "Reconnecting links...", 0.9f);
        int fixedIn = 0, fixedOut = 0;
        var unresolved = new List<string>();
        foreach (var l in inbound)
        {
            var obj = Resolve(newEnv.transform, l);
            if (obj != null && Assign(l, obj)) { fixedIn++; log.AppendLine($"  linked {l.Describe}"); }
            else unresolved.Add(l.Describe);
        }
        var targetRoots = target.GetRootGameObjects();
        foreach (var l in outbound)
        {
            Object obj = null;
            int slash = l.TargetPath.IndexOf('/');
            string rootSeg = slash < 0 ? l.TargetPath : l.TargetPath.Substring(0, slash);
            var root = FindBySegment(targetRoots.Select(g => g.transform), rootSeg);
            if (root != null && root != newEnv.transform)
                obj = Resolve(root, new Link { TargetPath = slash < 0 ? "" : l.TargetPath.Substring(slash + 1), TargetType = l.TargetType, TargetIndex = l.TargetIndex });
            if (obj != null && Assign(l, obj)) { fixedOut++; log.AppendLine($"  linked {l.Describe}"); }
            else unresolved.Add(l.Describe);
        }

        EditorSceneManager.CloseScene(source, true); // Zaman's copy is not saved: it stays as it was on disk.
        EditorSceneManager.MarkSceneDirty(target);
        bool saved = EditorSceneManager.SaveScene(target);

        log.AppendLine($"* Reconnected {fixedIn + fixedOut} links ({fixedIn} into Environment, {fixedOut} out of it).");
        if (unresolved.Count > 0)
        {
            log.AppendLine($"PROBLEM: {unresolved.Count} links could not be reconnected; set these by hand:");
            foreach (var u in unresolved) log.AppendLine("* " + u);
        }
        log.AppendLine(saved ? $"* Saved {targetScenePath}." : $"PROBLEM: could not save {targetScenePath}.");
        return saved;
    }

    private static readonly HashSet<string> SkipProps = new HashSet<string>
    {
        "m_GameObject", "m_Father", "m_Children", "m_Script", "m_PrefabInstance",
        "m_CorrespondingSourceObject", "m_PrefabAsset",
    };

    private static readonly HashSet<string> PlainArrayTypes = new HashSet<string>
    {
        "float", "int", "bool", "char", "UInt8", "SInt8", "UInt16", "SInt16", "UInt32", "SInt32", "unsigned int",
        "UInt64", "SInt64", "double", "Vector2f", "Vector3f", "Vector4f", "ColorRGBA", "Quaternionf", "Matrix4x4f",
        "Keyframe", "string", "BoneWeights4",
    };

    /// <summary>Records every object field on <paramref name="c"/> whose value matches <paramref name="pick"/>.
    /// With <paramref name="relativeTo"/>, paths are stored relative to it; otherwise from the scene root.</summary>
    private static void CollectLinks(Component c, Func<Object, bool> pick, Transform relativeTo, List<Link> into)
    {
        if (c == null || c is Transform) return; // missing script, or hierarchy-only data
        var so = new SerializedObject(c);
        var p = so.GetIterator();
        bool enter = true;
        while (p.Next(enter))
        {
            enter = true;
            if (p.propertyType == SerializedPropertyType.ObjectReference)
            {
                enter = false;
                if (SkipProps.Contains(p.name)) continue;
                var o = p.objectReferenceValue;
                if (o == null || !pick(o)) continue;
                var go = o as GameObject ?? (o as Component)?.gameObject;
                if (go == null) continue;
                string type = o is GameObject ? "GameObject" : o.GetType().FullName;
                int index = o is Component comp ? Array.IndexOf(go.GetComponents(comp.GetType()), comp) : 0;
                string path = PathOf(go.transform, relativeTo);
                into.Add(new Link
                {
                    Owner = c, Property = p.propertyPath, TargetPath = path, TargetType = type, TargetIndex = index,
                    Describe = $"{PathOf(c.transform, null)} [{c.GetType().Name}].{p.propertyPath.Replace(".Array.data[", "[")} -> " +
                               (relativeTo != null ? relativeTo.name + (path.Length > 0 ? "/" + path : "") : path),
                });
            }
            else if (p.propertyType == SerializedPropertyType.String) enter = false;
            else if (p.isArray && PlainArrayTypes.Contains(p.arrayElementType)) enter = false;
        }
    }

    private static bool IsUnder(Object o, Transform root)
    {
        var t = (o as GameObject)?.transform ?? (o as Component)?.transform;
        return t != null && (t == root || t.IsChildOf(root));
    }

    private static Scene SceneOf(Object o)
    {
        var go = o as GameObject ?? (o as Component)?.gameObject;
        return go != null ? go.scene : default;
    }

    /// <summary>"Parent/Child#2" path: names from <paramref name="relativeTo"/> (exclusive) or the scene root,
    /// with "#n" when earlier siblings share the name.</summary>
    private static string PathOf(Transform t, Transform relativeTo)
    {
        var parts = new List<string>();
        while (t != null && t != relativeTo)
        {
            parts.Add(Segment(t));
            t = t.parent;
        }
        parts.Reverse();
        return string.Join("/", parts);
    }

    private static string Segment(Transform t)
    {
        IEnumerable<Transform> siblings = t.parent != null
            ? t.parent.Cast<Transform>()
            : t.gameObject.scene.GetRootGameObjects().Select(g => g.transform);
        int n = 0;
        foreach (var s in siblings)
        {
            if (s == t) break;
            if (s.name == t.name) n++;
        }
        return n == 0 ? Escape(t.name) : Escape(t.name) + "#" + n;
    }

    private static string Escape(string name) => name.Replace("/", "%2F").Replace("#", "%23");

    private static Transform FindBySegment(IEnumerable<Transform> candidates, string segment)
    {
        int n = 0;
        int hash = segment.LastIndexOf('#');
        string name = segment;
        if (hash >= 0 && int.TryParse(segment.Substring(hash + 1), out var k)) { name = segment.Substring(0, hash); n = k; }
        name = name.Replace("%23", "#").Replace("%2F", "/");
        foreach (var c in candidates)
            if (c.name == name && n-- == 0) return c;
        return null;
    }

    private static Object Resolve(Transform root, Link l)
    {
        var t = root;
        if (!string.IsNullOrEmpty(l.TargetPath))
            foreach (var seg in l.TargetPath.Split('/'))
            {
                t = FindBySegment(t.Cast<Transform>(), seg);
                if (t == null) return null;
            }
        if (l.TargetType == "GameObject") return t.gameObject;
        var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(l.TargetType)).FirstOrDefault(x => x != null);
        if (type == null) return null;
        var comps = t.GetComponents(type);
        return l.TargetIndex < comps.Length ? comps[l.TargetIndex] : null;
    }

    private static bool Assign(Link l, Object value)
    {
        if (l.Owner == null) return false;
        var so = new SerializedObject(l.Owner);
        var p = so.FindProperty(l.Property);
        if (p == null) return false;
        p.objectReferenceValue = value;
        so.ApplyModifiedPropertiesWithoutUndo();
        return p.objectReferenceValue == value;
    }
}
