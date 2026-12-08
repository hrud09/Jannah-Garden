using System.Collections;
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Play-mode preview for the treasure-box reward reveal: spawns one reward's whole-model reveal in front
/// of the player, in the real garden, plays it once per box stage and writes a PNG of each, so the
/// ghost-to-colour staging and the scrim behind it can be eyeballed without opening three real boxes.
/// It shoots against the live scene on purpose - over bright sand and lit canopy is exactly where the
/// showcase was washing out, and a studio backdrop would hide that. Editor-only, never shipped.
/// </summary>
public static class TreasureRevealPreviewCapture
{
    private const string DataPath = "Assets/Resources/TreasureBoxRewardItemsData.asset";
    private const string OutFolder = "Temp/RevealPreview";
    private const string PendingKey = "Jannah.RevealPreview.Pending";

    [MenuItem("Jannah/Treasure Box/Capture Reveal Stages (Play Mode)")]
    public static void Capture()
    {
        // Entering play mode reloads the domain, so remember the request and pick it up on the way in.
        if (!Application.isPlaying)
        {
            SessionState.SetBool(PendingKey, true);
            EditorApplication.EnterPlaymode();
            return;
        }
        Run();
    }

    [InitializeOnLoadMethod]
    private static void Hook()
    {
        EditorApplication.playModeStateChanged += state =>
        {
            if (state != PlayModeStateChange.EnteredPlayMode) return;
            if (!SessionState.GetBool(PendingKey, false)) return;
            SessionState.SetBool(PendingKey, false);
            // Let the scene finish waking up before spawning into it.
            EditorApplication.delayCall += Run;
        };
    }

    private static void Run()
    {
        var data = AssetDatabase.LoadAssetAtPath<TreasureBoxRewardItemsData>(DataPath);
        GameObject model = null;
        foreach (var item in data.AllItems())
            if (item.revealModel != null) { model = item.revealModel; break; }
        if (model == null) { Debug.LogError("[RevealPreview] No item has a revealModel."); return; }

        var runner = new GameObject("__RevealPreviewRunner").AddComponent<Runner>();
        runner.StartCoroutine(runner.Run(model));
    }

    private class Runner : MonoBehaviour
    {
        public IEnumerator Run(GameObject modelPrefab)
        {
            Directory.CreateDirectory(OutFolder);

            // Camera.main is whichever tagged camera is found first, so stand the game's own one down
            // for the duration or the glow billboards would face it instead of the preview camera.
            var gameCam = Camera.main;
            if (gameCam == null) { Debug.LogError("[RevealPreview] No main camera."); Destroy(gameObject); yield break; }
            Vector3 camPos = gameCam.transform.position;
            Quaternion camRot = gameCam.transform.rotation;
            float fov = gameCam.fieldOfView, far = gameCam.farClipPlane;
            gameCam.gameObject.SetActive(false);

            // Stand exactly where the player's camera was, so the shot is the real framing and the real
            // background: same skybox, same fog, same lit garden behind the reward.
            var camGo = new GameObject("__RevealPreviewCam");
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.fieldOfView = fov;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = far;
            camGo.transform.SetPositionAndRotation(camPos, camRot);
            camGo.tag = "MainCamera";

            // TreasurePieceReveal lifts the model riseHeight above the origin it is given, so put that
            // origin low and ahead, where an opened box would sit in front of the player.
            Vector3 fwd = camGo.transform.forward;
            Vector3 flat = new Vector3(fwd.x, 0f, fwd.z).normalized;
            Vector3 stage = camPos + flat * 5.5f + Vector3.up * -3.0f;

            var rt = new RenderTexture(1024, 1024, 24, RenderTextureFormat.ARGB32);
            var shot = new Texture2D(1024, 1024, TextureFormat.RGB24, false);

            for (int boxIndex = 0; boxIndex < 3; boxIndex++)
            {
                var go = Object.Instantiate(modelPrefab, stage, Quaternion.identity);
                var reveal = go.GetComponent<TreasurePieceReveal>();
                reveal.Play(stage, boxIndex);

                // Past the rise and the colour-in, so the shot shows the stage settled.
                yield return new WaitForSeconds(2.4f);

                cam.targetTexture = rt;
                cam.Render();
                cam.targetTexture = null;
                var prev = RenderTexture.active;
                RenderTexture.active = rt;
                shot.ReadPixels(new Rect(0, 0, 1024, 1024), 0, 0);
                shot.Apply(false);
                RenderTexture.active = prev;

                string path = Path.Combine(OutFolder, $"stage{boxIndex + 1}.png");
                File.WriteAllBytes(path, shot.EncodeToPNG());
                Debug.Log($"[RevealPreview] Wrote {path}");

                Object.Destroy(go);
                yield return null;
            }

            Object.Destroy(rt);
            Object.Destroy(shot);
            Object.Destroy(camGo);
            if (gameCam != null) gameCam.gameObject.SetActive(true);
            Debug.Log("[RevealPreview] Done.");
            Object.Destroy(gameObject);
        }
    }
}
