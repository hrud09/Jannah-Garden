using System;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;

namespace FlutterIntegration
{
    /// <summary>
    /// The always-on half of health reporting: frame-rate/lag sampling, OS low-memory warnings, and
    /// uncaught C# exceptions. Event-driven reports (asset loads, scene loads, rewards, cloud-save calls)
    /// are made by the code that does the work, straight through <see cref="HealthReporter"/>.
    ///
    /// <para>Bootstrapped before the first scene and kept across scene loads, like
    /// <see cref="FlutterBridge"/> and <see cref="MemoryPressureResponder"/>.</para>
    ///
    /// <para><b>perf</b>: one summary per 60 s of play in a scene, plus one when leaving the scene or the
    /// game (if it covers at least 10 s). Frames behind the loading screen and the first frame after a
    /// resume are not counted — those stalls are loads and OS suspends, not lag.</para>
    /// </summary>
    public class HealthMonitor : MonoBehaviour
    {
        private const string GameObjectName = "HealthMonitor";

        private const float SampleSeconds = 60f;
        private const float MinPartialSampleSeconds = 10f;
        private const float JankSeconds = 0.1f;
        private const float FreezeSeconds = 0.7f;

        /// <summary>Room for a full minute at 120 fps; frames beyond it still count, just not toward the 1% low.</summary>
        private const int FrameBufferSize = 7200;

        public static HealthMonitor Instance { get; private set; }

        // Current perf window.
        private string _scene;
        private float _windowSeconds;
        private int _windowFrames;
        private int _jank;
        private int _freeze;
        private readonly float[] _frameTimes = new float[FrameBufferSize];
        private int _frameTimeCount;
        private bool _skipNextFrame = true;

        private float _pausedAt = -1f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Bootstrap()
        {
            if (Instance != null) return;
            new GameObject(GameObjectName).AddComponent<HealthMonitor>();
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            if (transform.parent != null) transform.SetParent(null);
            DontDestroyOnLoad(gameObject);

            HealthReporter.BeginNewSession();

            Application.lowMemory += HandleLowMemory;
            Application.logMessageReceived += HandleLog;
            SceneManager.activeSceneChanged += HandleActiveSceneChanged;

            _scene = SceneManager.GetActiveScene().name;
        }

        private void OnDestroy()
        {
            if (Instance != this) return;

            Application.lowMemory -= HandleLowMemory;
            Application.logMessageReceived -= HandleLog;
            SceneManager.activeSceneChanged -= HandleActiveSceneChanged;
            Instance = null;
        }

        // ─── Frame sampling ───────────────────────────────────────────────────────

        private void Update()
        {
            try
            {
                if (_skipNextFrame)
                {
                    _skipNextFrame = false;
                    return;
                }

                LoadingScreenManager loading = LoadingScreenManager.Instance;
                if (loading != null && loading.IsLoading)
                {
                    // Discard whatever the outgoing scene was mid-way through; the load itself is
                    // reported as scene_load, and the next scene starts a fresh window.
                    return;
                }

                float dt = Time.unscaledDeltaTime;
                if (dt <= 0f) return;

                _windowSeconds += dt;
                _windowFrames++;
                if (dt > JankSeconds) _jank++;
                if (dt > FreezeSeconds) _freeze++;
                if (_frameTimeCount < FrameBufferSize) _frameTimes[_frameTimeCount++] = dt;

                if (_windowSeconds >= SampleSeconds) FlushPerf(0f);
            }
            catch (Exception)
            {
                ResetWindow();
            }
        }

        /// <summary>Sends the current window if it covers at least <paramref name="minSeconds"/>, then resets it.</summary>
        private void FlushPerf(float minSeconds)
        {
            try
            {
                if (_windowFrames > 0 && _windowSeconds >= Mathf.Max(1f, minSeconds))
                {
                    HealthReporter.PerfSample(new HealthReporter.Perf
                    {
                        scene = HealthReporter.SceneKey(_scene),
                        sec = Mathf.RoundToInt(_windowSeconds),
                        fps = Round1(_windowFrames / _windowSeconds),
                        low = Round1(OnePercentLowFps()),
                        jank = _jank,
                        freeze = _freeze,
                        memMB = CurrentMemoryMB()
                    });
                }
            }
            catch (Exception)
            {
            }

            ResetWindow();
        }

        private void ResetWindow()
        {
            _windowSeconds = 0f;
            _windowFrames = 0;
            _jank = 0;
            _freeze = 0;
            _frameTimeCount = 0;
        }

        /// <summary>The frame rate of the slowest 1% of frames (99th-percentile frame time).</summary>
        private float OnePercentLowFps()
        {
            if (_frameTimeCount < 100) return 0f; // too few frames for a meaningful 1%

            Array.Sort(_frameTimes, 0, _frameTimeCount);
            float p99 = _frameTimes[Mathf.Min(_frameTimeCount - 1, Mathf.FloorToInt(_frameTimeCount * 0.99f))];
            return p99 > 0f ? 1f / p99 : 0f;
        }

        private static float Round1(float v) => Mathf.Round(v * 10f) / 10f;

        public static int CurrentMemoryMB() => (int)(Profiler.GetTotalAllocatedMemoryLong() / 1048576L);

        // ─── Scene / lifecycle ────────────────────────────────────────────────────

        private void HandleActiveSceneChanged(Scene from, Scene to)
        {
            FlushPerf(MinPartialSampleSeconds);
            _scene = to.name;
            _skipNextFrame = true;
        }

        private void OnApplicationPause(bool paused)
        {
            if (paused)
            {
                // Leaving the game (back to the app, or the app to the background): close the window now,
                // because the next frame comes only after resume.
                FlushPerf(MinPartialSampleSeconds);
                _pausedAt = Time.realtimeSinceStartup;
                return;
            }

            _skipNextFrame = true; // the resume frame's delta spans the whole time away

            if (_pausedAt >= 0f && Time.realtimeSinceStartup - _pausedAt >= HealthReporter.NewSessionAfterPauseSeconds)
                HealthReporter.BeginNewSession();

            _pausedAt = -1f;
        }

        // ─── Memory ───────────────────────────────────────────────────────────────

        /// <summary>
        /// Runs before or after <see cref="MemoryPressureResponder"/> frees memory, depending on
        /// subscription order — both bootstrap before the first scene. The reading is taken first thing
        /// either way; the protocol only asks that it be sent before the game frees memory, and a trim
        /// that already ran shows up in the next perf sample's memMB instead.
        /// </summary>
        private void HandleLowMemory()
        {
            try
            {
                HealthReporter.LowMemoryWarning(_scene, CurrentMemoryMB());
            }
            catch (Exception)
            {
            }
        }

        // ─── Exceptions ───────────────────────────────────────────────────────────

        private void HandleLog(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Exception) return;

            try
            {
                HealthReporter.Error(_scene, ExceptionType(condition), TopFrame(stackTrace));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>"NullReferenceException: Object reference not set…" → "NullReferenceException".</summary>
        internal static string ExceptionType(string condition)
        {
            if (string.IsNullOrEmpty(condition)) return "Exception";

            int colon = condition.IndexOf(':');
            string head = (colon > 0 ? condition.Substring(0, colon) : condition).Trim();

            // Never send the message itself — it can hold user data. Keep only an identifier-like type name.
            int dot = head.LastIndexOf('.');
            if (dot >= 0) head = head.Substring(dot + 1);
            foreach (char c in head)
            {
                if (!char.IsLetterOrDigit(c) && c != '_') return "Exception";
            }

            return head.Length == 0 ? "Exception" : head;
        }

        /// <summary>
        /// First stack line "Namespace.TreeGrowth.Update () (at Assets/…:42)" → "TreeGrowth.Update".
        /// </summary>
        internal static string TopFrame(string stackTrace)
        {
            if (string.IsNullOrEmpty(stackTrace)) return "unknown";

            string line = stackTrace;
            int nl = line.IndexOf('\n');
            if (nl >= 0) line = line.Substring(0, nl);

            int paren = line.IndexOf(" (", StringComparison.Ordinal);
            if (paren < 0) paren = line.IndexOf('(');
            if (paren > 0) line = line.Substring(0, paren);
            line = line.Trim();

            // Coroutine / async state machines: "Class+<Method>d__12.MoveNext" → "Class.Method".
            System.Text.RegularExpressions.Match sm = System.Text.RegularExpressions.Regex.Match(
                line, @"^(.*?)\+<([^>]+)>d__\d+\.MoveNext$");
            if (sm.Success) line = sm.Groups[1].Value + "." + sm.Groups[2].Value;

            // Keep the last two dotted parts: Class.Method.
            int last = line.LastIndexOf('.');
            if (last > 0)
            {
                int prev = line.LastIndexOf('.', last - 1);
                if (prev >= 0) line = line.Substring(prev + 1);
            }

            return line.Length == 0 ? "unknown" : line;
        }
    }
}
