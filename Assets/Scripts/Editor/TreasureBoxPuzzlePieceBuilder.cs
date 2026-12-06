using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Builds the three treasure-box reveal pieces for every reward item from the split-mesh prefabs in
/// "Assets/3D Assets/Treasurebox Reward Items" (each tree there has Trunk / Branches / Leaves children,
/// meshes in its "Split Meshes" folder) and assigns them to <see cref="TreasureBoxRewardItemData.puzzlePieces"/>,
/// so opening box 1, 2 and 3 of a tier pops out the trunk, the branches and the leaves of the reward.
///
/// Matching is by prefab file name: the item's itemPrefabRef (Assets/Prefabs/Treasurebox Reward Items/X)
/// pairs with Assets/3D Assets/Treasurebox Reward Items/X. Items whose source has no split parts
/// (the boulder/stone) are left untouched. Safe to re-run: piece prefabs are overwritten in place.
/// </summary>
public static class TreasureBoxPuzzlePieceBuilder
{
    private const string SourceFolder = "Assets/3D Assets/Treasurebox Reward Items";
    private const string PieceFolder = SourceFolder + "/Puzzle Pieces";
    private const string DataPath = "Assets/Resources/TreasureBoxRewardItemsData.asset";

    /// <summary>Slot order: box 1 reveals the trunk, box 2 the branches, box 3 the leaves.</summary>
    private static readonly string[] PartOrder = { "Trunk", "Branches", "Leaves" };

    /// <summary>Each piece's largest side, in metres, so every part reads clearly above the box.</summary>
    private const float PieceSize = 1.6f;

    [MenuItem("Jannah/Treasure Box/Build Puzzle Pieces From Split Meshes")]
    public static void BuildAll()
    {
        var data = AssetDatabase.LoadAssetAtPath<TreasureBoxRewardItemsData>(DataPath);
        if (data == null) { Debug.LogError($"[PuzzlePieces] No data at {DataPath}"); return; }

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

            var pieces = BuildPieces(source, name);
            if (pieces == null) { skipped.Add($"{item.itemName} ({name}): no Trunk/Branches/Leaves parts"); continue; }

            item.puzzlePieces = pieces;
            assigned++;
        }

        EditorUtility.SetDirty(data);
        AssetDatabase.SaveAssets();
        Debug.Log($"[PuzzlePieces] Assigned 3 pieces to {assigned} items." +
                  (skipped.Count > 0 ? "\nSkipped:\n  " + string.Join("\n  ", skipped) : ""));
    }

    private static GameObject[] BuildPieces(GameObject source, string name)
    {
        var instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
        try
        {
            instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            instance.transform.localScale = Vector3.one;

            var parts = new Transform[PartOrder.Length];
            for (int i = 0; i < PartOrder.Length; i++)
            {
                // Some trees nest the parts under an extra "Parent"/"Messhes" object.
                foreach (var t in instance.GetComponentsInChildren<Transform>(true))
                    if (t.name == PartOrder[i]) { parts[i] = t; break; }
                if (parts[i] == null) return null;
            }

            var result = new GameObject[PartOrder.Length];
            for (int i = 0; i < PartOrder.Length; i++)
                result[i] = SavePiece(parts[i], $"{name}_{i + 1}_{PartOrder[i]}");
            return result;
        }
        finally
        {
            Object.DestroyImmediate(instance);
        }
    }

    /// <summary>One piece: a root at the part's bottom-centre holding the part's LOD0 mesh only (it is seen up close).</summary>
    private static GameObject SavePiece(Transform part, string pieceName)
    {
        MeshRenderer lod0 = null;
        foreach (var r in part.GetComponentsInChildren<MeshRenderer>())
            if (r.gameObject.name == "LOD0") { lod0 = r; break; }
        if (lod0 == null) lod0 = part.GetComponentInChildren<MeshRenderer>();
        var filter = lod0.GetComponent<MeshFilter>();

        var root = new GameObject(pieceName);
        var visual = new GameObject("Mesh");
        visual.transform.SetParent(root.transform, false);
        visual.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
        var mr = visual.AddComponent<MeshRenderer>();
        mr.sharedMaterials = lod0.sharedMaterials;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        // Size each piece on its own so a thin trunk is as eye-catching as a full canopy:
        // its largest side fills PieceSize, and it's centred so it pops and spins about its middle.
        visual.transform.localPosition = lod0.transform.position;
        visual.transform.localRotation = lod0.transform.rotation;
        visual.transform.localScale = lod0.transform.lossyScale;
        Bounds b = mr.bounds;
        float k = PieceSize / Mathf.Max(0.001f, Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z)));
        visual.transform.localScale *= k;
        visual.transform.localPosition = (visual.transform.localPosition - b.center) * k;

        // Glowing outline: a copy of the mesh drawn with outline materials built from the source materials.
        var outline = new GameObject("Outline");
        outline.transform.SetParent(visual.transform, false);
        outline.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
        var or = outline.AddComponent<MeshRenderer>();
        var srcMats = lod0.sharedMaterials;
        var outlineMats = new Material[srcMats.Length];
        for (int m = 0; m < srcMats.Length; m++) outlineMats[m] = OutlineMaterialFor(srcMats[m]);
        or.sharedMaterials = outlineMats;
        or.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        or.receiveShadows = false;

        root.AddComponent<TreasurePieceReveal>();

        string path = $"{PieceFolder}/{pieceName}.prefab";
        var saved = PrefabUtility.SaveAsPrefabAsset(root, path);
        Object.DestroyImmediate(root);
        return saved;
    }

    private const string OutlineShaderName = "Jannah/TreasurePieceOutline";

    /// <summary>
    /// One outline material per source material, cached as an asset. Alpha-cut sources (leaf cards)
    /// pass their texture and a lower cutoff so the glow hugs and slightly widens the leaf shapes.
    /// </summary>
    private static Material OutlineMaterialFor(Material src)
    {
        string folder = PieceFolder + "/Outline Materials";
        if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder(PieceFolder, "Outline Materials");

        string path = $"{folder}/{(src != null ? src.name : "Default")}_Outline.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(Shader.Find(OutlineShaderName));
            AssetDatabase.CreateAsset(mat, path);
        }
        mat.shader = Shader.Find(OutlineShaderName);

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
        mat.SetFloat("_Cutoff", Mathf.Clamp01(cutoff * 0.4f));
        mat.SetFloat("_AlphaClip", clip ? 1f : 0f);
        if (clip) mat.EnableKeyword("_ALPHATEST_ON"); else mat.DisableKeyword("_ALPHATEST_ON");
        EditorUtility.SetDirty(mat);
        return mat;
    }
}
