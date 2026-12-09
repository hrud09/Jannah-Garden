using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Photographs <see cref="TreasureRewardRevealPanel"/> at each step of a tier without entering play
/// mode, so its styling can be reviewed against the rest of the UI.
///
/// <para>The panel builds itself at runtime, which means it is in no scene and no prefab for the other
/// capture tools to find. This builds a throwaway copy per step, points a camera at its canvas,
/// renders it and throws it away again - the same trick JannahUICapture uses on the authored
/// canvases. Writes to <c>Temp/reveal_shots</c>. Editor-only, never shipped.</para>
/// </summary>
public static class TreasureRevealPanelPreview
{
    private const string DataPath = "Assets/Resources/TreasureBoxRewardItemsData.asset";
    private const string OutDir = "Temp/reveal_shots";

    // The Game view's authored aspect; rendering at another one moves anchored layouts and makes the
    // review misleading.
    private const int Width = 2960;
    private const int Height = 1440;

    [MenuItem("Jannah/Treasure Box/Capture Reveal Panel")]
    public static void Capture()
    {
        var data = AssetDatabase.LoadAssetAtPath<TreasureBoxRewardItemsData>(DataPath);
        if (data == null)
        {
            Debug.LogError("[TreasureRevealPanelPreview] No reward data at " + DataPath + ".");
            return;
        }

        TreasureBoxRewardItemData reward = null;
        foreach (var item in data.AllItems())
        {
            if (TreasureRewardSilhouette.ArtFor(item) == null) continue;
            reward = item;
            break;
        }

        if (reward == null)
        {
            Debug.LogError("[TreasureRevealPanelPreview] No reward has artwork to show. " +
                           "Run Jannah/Treasure Box/Bake Reveal Sprites first.");
            return;
        }

        Directory.CreateDirectory(OutDir);

        var rt = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
        try
        {
            for (int count = 1; count <= TreasureBoxManager.SLOTS_PER_TIER; count++)
                Shoot(reward, count, rt);
        }
        finally
        {
            rt.Release();
            Object.DestroyImmediate(rt);
        }

        Debug.Log("[TreasureRevealPanelPreview] Wrote " + TreasureBoxManager.SLOTS_PER_TIER +
                  " shots of '" + reward.itemID + "' to " + OutDir + ".");
    }

    private static void Shoot(TreasureBoxRewardItemData reward, int count, RenderTexture rt)
    {
        GameObject panel = TreasureRewardRevealPanel.CreatePreview(
            reward, TreasureBoxTier.Silver, count, TreasureBoxManager.SLOTS_PER_TIER);
        if (panel == null) return;

        panel.hideFlags = HideFlags.HideAndDontSave;

        var camGo = new GameObject("~RevealPreviewCam") { hideFlags = HideFlags.HideAndDontSave };
        var cam = camGo.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        // Mid grey, so both the cream plate and the near-black silhouette stay readable in review.
        cam.backgroundColor = new Color(0.35f, 0.37f, 0.36f, 1f);
        cam.orthographic = true;
        // UI only: without this the camera photographs the open scene behind the panel.
        cam.cullingMask = 1 << LayerMask.NameToLayer("UI");
        cam.nearClipPlane = 0.1f;
        cam.farClipPlane = 1000f;

        // An overlay canvas draws straight to the screen and never to a render texture: it has to be
        // put in front of a camera for the duration of the shot.
        var canvas = panel.GetComponentInChildren<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceCamera;
        canvas.worldCamera = cam;
        canvas.planeDistance = 50f;
        Canvas.ForceUpdateCanvases();

        var png = new Texture2D(Width, Height, TextureFormat.RGB24, false);
        cam.targetTexture = rt;
        cam.Render();

        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = rt;
        png.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
        png.Apply();
        RenderTexture.active = previous;

        File.WriteAllBytes(OutDir + "/reveal_" + count + "of" + TreasureBoxManager.SLOTS_PER_TIER + ".png",
                           png.EncodeToPNG());

        cam.targetTexture = null;
        Object.DestroyImmediate(png);
        Object.DestroyImmediate(camGo);
        Object.DestroyImmediate(panel);
    }
}
