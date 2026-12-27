#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Profiling;

/// <summary>
/// Measures the garden on a phone: the camera follows the same short route at every graphics level, and FPS, slow
/// frames, memory and heat go into a CSV file and the log (search for "[Bench]").
///
/// Development builds only. Start the app with the extra "jannah_benchmark" and open the garden:
///   adb shell am start -n [package]/[activity] --es jannah_benchmark 1
/// In the editor: GardenBenchmark.Run(seconds).
/// </summary>
[DefaultExecutionOrder(10000)] // after the player's camera
public class GardenBenchmark : MonoBehaviour
{
    // Camera position (y = metres above the ground, or world height when above 9) and heading. All around the plaza.
    private static readonly (Vector3 at, float yaw)[] Route =
    {
        (new Vector3(119.8f, 10.6f, 159.3f), 335f), (new Vector3(119.8f, 10.6f, 159.3f), 155f),
        (new Vector3(96f, 2f, 140f), 20f), (new Vector3(75f, 2f, 150f), 80f), (new Vector3(105f, 2f, 168f), 350f),
    };

    private float secondsPerLevel = 25f;
    private float along = -1f;
    private Transform view;

    public static string LastFile { get; private set; }
    public static bool Running { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        try
        {
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var intent = activity.Call<AndroidJavaObject>("getIntent");
            if (string.IsNullOrEmpty(intent.Call<string>("getStringExtra", "jannah_benchmark"))) return;
            Run(25f);
        }
        catch (System.Exception e) { Debug.LogWarning("[Bench] Not started: " + e.Message); }
#endif
    }

    public static void Run(float secondsPerLevel)
    {
        if (Running) return;
        Running = true;
        var go = new GameObject("Garden Benchmark");
        DontDestroyOnLoad(go);
        go.AddComponent<GardenBenchmark>().secondsPerLevel = secondsPerLevel;
    }

    private void OnDestroy() => Running = false;

    private IEnumerator Start()
    {
        while (AdaptivePerformanceController.Instance == null || Camera.main == null || FindFirstObjectByType<JannahLook>() == null)
            yield return new WaitForSecondsRealtime(1f);
        yield return new WaitForSecondsRealtime(5f); // loading spikes

        view = Camera.main.transform;
        GraphicsLevel before = AdaptivePerformanceController.CurrentLevel;
        var csv = new StringBuilder("level,avg_fps,ms_p50,ms_p95,ms_p99,frames,app_mb,gfx_mb,battery_c,resolution\n");
        Debug.Log($"[Bench] {SystemInfo.deviceModel}, {SystemInfo.graphicsDeviceName}, {SystemInfo.systemMemorySize} MB, automatic level {before}");

        var ms = new List<float>(8192);
        for (int level = 0; level <= (int)GraphicsLevel.Lowest; level++)
        {
            AdaptivePerformanceController.Instance.ForceLevel((GraphicsLevel)level);
            along = 0f;
            yield return new WaitForSecondsRealtime(2f);
            ms.Clear();
            float start = Time.realtimeSinceStartup, elapsed;
            while ((elapsed = Time.realtimeSinceStartup - start) < secondsPerLevel)
            {
                along = elapsed / secondsPerLevel;
                yield return null;
                ms.Add(Time.unscaledDeltaTime * 1000f);
            }
            float total = 0f;
            foreach (float m in ms) total += m;
            int frames = ms.Count;
            ms.Sort();
            float At(float p) => ms[Mathf.Min(frames - 1, (int)(frames * p))];
            string row = string.Format(CultureInfo.InvariantCulture, "{0},{1:F1},{2:F1},{3:F1},{4:F1},{5},{6},{7},{8:F1},{9}x{10}",
                (GraphicsLevel)level, frames * 1000f / total, At(0.5f), At(0.95f), At(0.99f), frames,
                Profiler.GetTotalReservedMemoryLong() >> 20, Profiler.GetAllocatedMemoryForGraphicsDriver() >> 20,
                BatteryCelsius(), Screen.width, Screen.height);
            csv.AppendLine(row);
            Debug.Log("[Bench] " + row);
        }

        LastFile = Path.Combine(Application.persistentDataPath, "garden_benchmark.csv");
        File.WriteAllText(LastFile, csv.ToString());
        Debug.Log("[Bench] Done: " + LastFile);
        along = -1f;
        AdaptivePerformanceController.Instance.ForceLevel(before);
        Destroy(gameObject);
    }

    private void LateUpdate()
    {
        if (along < 0f || view == null) return;
        float f = Mathf.Clamp01(along) * Route.Length;
        int i = Mathf.Min((int)f, Route.Length - 1);
        Vector3 p = Route[i].at;
        Terrain t = Terrain.activeTerrain;
        if (p.y < 9f && t != null) p.y += t.SampleHeight(p) + t.transform.position.y;
        view.SetPositionAndRotation(p, Quaternion.Euler(0f, Route[i].yaw + (f - i - 0.5f) * 50f, 0f)); // slow pan
    }

    private static float BatteryCelsius()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        try
        {
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var filter = new AndroidJavaObject("android.content.IntentFilter", "android.intent.action.BATTERY_CHANGED");
            using var status = activity.Call<AndroidJavaObject>("registerReceiver", null, filter);
            return status.Call<int>("getIntExtra", "temperature", 0) / 10f;
        }
        catch { return 0f; }
#else
        return 0f;
#endif
    }
}
#endif
