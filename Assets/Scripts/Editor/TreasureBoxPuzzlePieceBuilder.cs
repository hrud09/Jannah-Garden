using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Builds one whole-model reveal prefab per reward item from the split-mesh prefabs in
/// "Assets/3D Assets/Treasurebox Reward Items" (each tree there has Trunk / Branches / Leaves children)
/// and assigns it to <see cref="TreasureBoxRewardItemData.revealModel"/>.
///
/// Every box of a tier shows the SAME complete, assembled model: opening box 1 draws the trunk in its
/// real materials and the branches and leaves as ghosts, box 2 adds the branches, box 3 the leaves. So
/// the player always sees what the reward actually is, and the material tells them how far along they
/// are - instead of a bare trunk floating in mid-air with no tree around it.
///
/// Matching is by prefab file name: the item's itemPrefabRef (Assets/Prefabs/Treasurebox Reward Items/X)
/// pairs with Assets/3D Assets/Treasurebox Reward Items/X. Items whose source has no split parts
/// (the boulder/stone) are left untouched and keep showing their model whole. Safe to re-run:
/// reveal prefabs are overwritten in place.
/// </summary>
public static class TreasureBoxPuzzlePieceBuilder
{
    private const string SourceFolder = "Assets/3D Assets/Treasurebox Reward Items";
    private const string PieceFolder = SourceFolder + "/Puzzle Pieces";
    private const string DataPath = "Assets/Resources/TreasureBoxRewardItemsData.asset";

    /// <summary>Stage order: box 1 colours in the trunk, box 2 the branches, box 3 the leaves.</summary>
    private static readonly string[] PartOrder = { "Trunk", "Branches", "Leaves" };

    /// <summary>The assembled model's largest side, in metres, as it hovers above the opened box.</summary>
    private const float RevealSize = 2.4f;

    [MenuItem("Jannah/Treasure Box/Build Reveal Models From Split Meshes")]
    public static void BuildAll()
    {
        var data = AssetDatabase.LoadAssetAtPath<TreasureBoxRewardItemsData>(DataPath);
        if (data == null) { Debug.LogError($"[Reveal] No data at {DataPath}"); return; }

        if (!AssetDatabase.IsValidFolder(PieceFolder))
            AssetDatabase.CreateFolder(SourceFolder, "Puzzle Pieces");

        int assigned = 0;
        var skipped = new List<string>();
        foreach (var item in data.AllItems())
        {
            string prefabPath = AssetDatabase.GUIDToAssetPath(item.itemPrefabRef?.AssetGUID ?? "");
            if (string.IsNullOrEmpty(prefabPath)) { skipped.Add($"{item.itemName}: no prefab ref"); continue; }

            string name = Path.GetFileNameWithoutExtension(prefabPath);
            var source = AssetDatabase.LoadAssetAtPath<GameObject>($"{SourceFolder}/{name}.prefab");
            if (source == null) { skipped.Add($"{item.itemName} ({name}): no split source prefab"); continue; }

            var model = BuildRevealModel(source, name);
            if (model == null) { skipped.Add($"{item.itemName} ({name}): no Trunk/Branches/Leaves parts"); continue; }

            item.revealModel = model;
            assigned++;
        }

        EditorUtility.SetDirty(data);
        AssetDatabase.SaveAssets();
        Debug.Log($"[Reveal] Built whole-model reveals for {assigned} items." +
                  (skipped.Count > 0 ? "\nSkipped:\n  " + string.Join("\n  ", skipped) : ""));
    }

    /// <summary>
    /// One prefab holding the complete model, its parts kept in their authored places relative to each
    /// other, with the whole thing normalised to <see cref="RevealSize"/> and centred on its own pivot so
    /// it spins about its middle. Each part carries both a real-material renderer and a ghost renderer;
    /// <see cref="TreasurePieceReveal"/> picks which of the two is on for the stage being shown.
    /// </summary>
    private static GameObject BuildRevealModel(GameObject source, string name)
    {
        var instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
        GameObject root = null;
        try
        {
            instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            instance.transform.localScale = Vector3.one;

            // Some trees nest the parts under an extra "Parent"/"Messhes" object, so search the whole tree.
            var parts = new Transform[PartOrder.Length];
            var lods = new MeshRenderer[PartOrder.Length];
            for (int i = 0; i < PartOrder.Length; i++)
            {
                foreach (var t in instance.GetComponentsInChildren<Transform>(true))
                    if (t.name == PartOrder[i]) { parts[i] = t; break; }
                if (parts[i] == null) return null;
                lods[i] = Lod0Of(parts[i]);
                if (lods[i] == null || lods[i].GetComponent<MeshFilter>() == null) return null;
            }

            // The model is sized and centred as a whole, so the parts stay in register with each other.
            Bounds whole = lods[0].bounds;
            for (int i = 1; i < lods.Length; i++) whole.Encapsulate(lods[i].bounds);
            float k = RevealSize / Mathf.Max(0.001f, Mathf.Max(whole.size.x, Mathf.Max(whole.size.y, whole.size.z)));

            root = new GameObject($"{name}_Reveal");
            for (int i = 0; i < PartOrder.Length; i++)
                BuildPart(root.transform, lods[i], $"Part_{i + 1}_{PartOrder[i]}", whole.center, k);

            root.AddComponent<TreasurePieceReveal>();

            string path = $"{PieceFolder}/{name}_Reveal.prefab";
            return PrefabUtility.SaveAsPrefabAsset(root, path);
        }
        finally
        {
            if (root != null) Object.DestroyImmediate(root);
            Object.DestroyImmediate(instance);
        }
    }

    /// <summary>The part's close-up mesh: pieces are seen from a metre away, so never a lower LOD.</summary>
    private static MeshRenderer Lod0Of(Transform part)
    {
        foreach (var r in part.GetComponentsInChildren<MeshRenderer>())
            if (r.gameObject.name == "LOD0") return r;
        return part.GetComponentInChildren<MeshRenderer>();
    }

    /// <summary>
    /// One stage of the model: a container placed where the part sits in the assembled tree, holding
    /// "Real" (the part's own materials, plus its glow "Outline" for the stage just earned) and
    /// "Ghost" (the same mesh in the ghost material, for stages not earned yet).
    /// </summary>
    private static void BuildPart(Transform parent, MeshRenderer lod0, string partName, Vector3 center, float k)
    {
        var mesh = lod0.GetComponent<MeshFilter>().sharedMesh;
        var srcMats = lod0.sharedMaterials;

        var part = new GameObject(partName);
        part.transform.SetParent(parent, false);
        part.transform.localRotation = lod0.transform.rotation;
        part.transform.localScale = lod0.transform.lossyScale * k;
        part.transform.localPosition = (lod0.transform.position - center) * k;

        var real = new GameObject("Real");
        real.transform.SetParent(part.transform, false);
        real.AddComponent<MeshFilter>().sharedMesh = mesh;
        var rr = real.AddComponent<MeshRenderer>();
        rr.sharedMaterials = srcMats;
        rr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        rr.receiveShadows = false;

        // Glowing outline on the real mesh: TreasurePieceReveal turns it on only for the part this box
        // just earned, so the newly-coloured stage is still called out on its own.
        var outline = new GameObject("Outline");
        outline.transform.SetParent(real.transform, false);
        outline.AddComponent<MeshFilter>().sharedMesh = mesh;
        var or = outline.AddComponent<MeshRenderer>();
        or.sharedMaterials = MaterialsFor(srcMats, ghost: false);
        or.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        or.receiveShadows = false;

        var ghost = new GameObject("Ghost");
        ghost.transform.SetParent(part.transform, false);
        ghost.AddComponent<MeshFilter>().sharedMesh = mesh;
        var gr = ghost.AddComponent<MeshRenderer>();
        gr.sharedMaterials = MaterialsFor(srcMats, ghost: true);
        gr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        gr.receiveShadows = false;
    }

    private const string OutlineShaderName = "Jannah/TreasurePieceOutline";
    private const string GhostShaderName = "Jannah/TreasurePieceGhost";

    private static Material[] MaterialsFor(Material[] srcMats, bool ghost)
    {
        var result = new Material[srcMats.Length];
        for (int m = 0; m < srcMats.Length; m++) result[m] = DerivedMaterialFor(srcMats[m], ghost);
        return result;
    }

    /// <summary>
    /// One outline/ghost material per source material, cached as an asset. Alpha-cut sources (leaf cards)
    /// pass their texture and cutoff on, so both the glow and the ghost follow the leaf shapes rather
    /// than the card quads.
    /// </summary>
    private static Material DerivedMaterialFor(Material src, bool ghost)
    {
        string folderName = ghost ? "Ghost Materials" : "Outline Materials";
        string folder = $"{PieceFolder}/{folderName}";
        if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder(PieceFolder, folderName);

        string suffix = ghost ? "_Ghost" : "_Outline";
        string path = $"{folder}/{(src != null ? src.name : "Default")}{suffix}.mat";
        var shader = Shader.Find(ghost ? GhostShaderName : OutlineShaderName);
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(shader);
            AssetDatabase.CreateAsset(mat, path);
        }
        mat.shader = shader;

        Texture tex = null;
        bool clip = false;
        float cutoff = 0.5f;
        if (src != null)
        {
            foreach (var prop in new[] { "_BaseMap", "_MainTex", "_Texture" })
                if (src.HasProperty(prop) && src.GetTexture(prop) != null) { tex = src.GetTexture(prop); break; }
            clip = src.IsKeywordEnabled("_ALPHATEST_ON") || (src.HasProperty("_AlphaClip") && src.GetFloat("_AlphaClip") > 0.5f);
            foreach (var prop in new[] { "_AlphaCutoff", "_Alpha_Cutoff", "_Cutoff" })
                if (src.HasProperty(prop)) { cutoff = src.GetFloat(prop); break; }
        }
        clip &= tex != null;
        mat.SetTexture("_BaseMap", tex);
        if (ghost)
        {
            // Set explicitly, not left to the shader defaults: these materials are cached as assets, so a
            // material built before a default changed would keep the old value for good.
            mat.SetFloat("_Opacity", 0.3f);
            mat.SetFloat("_RimStrength", 0.45f);
        }
        else
        {
            // A canopy is thousands of leaf cards, so an outline wide enough to read on a trunk is drawn
            // around every single leaf and buries the blossom colour. Keep it hairline on alpha-cut parts.
            mat.SetFloat("_OutlineWidth", clip ? 0.0035f : 0.012f);
        }
        // The outline widens the shape, so it cuts looser than the source; the ghost traces it exactly.
        mat.SetFloat("_Cutoff", Mathf.Clamp01(ghost ? cutoff : cutoff * 0.4f));
        mat.SetFloat("_AlphaClip", clip ? 1f : 0f);
        if (clip) mat.EnableKeyword("_ALPHATEST_ON"); else mat.DisableKeyword("_ALPHATEST_ON");
        EditorUtility.SetDirty(mat);
        return mat;
    }
}
