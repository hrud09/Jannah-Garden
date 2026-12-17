using System;
using System.Collections.Generic;
using UnityEngine;

namespace FlutterIntegration
{
    /// <summary>
    /// Sends health events (load times, lag, memory, errors, rewards, cloud-save calls) to the Amal app
    /// over the Flutter bridge, as <see cref="FlutterCommands.HealthEvent"/>. The app forwards them to the
    /// admin dashboard's App Health → Game tab. Protocol: UNITY_HEALTH_EVENTS.md from the app team — the
    /// field names below are matched exactly by their server, so do not rename them.
    ///
    /// <para>Rules this class enforces so callers don't have to:</para>
    /// <list type="bullet">
    /// <item>Never throws. A failed send is dropped.</item>
    /// <item>Nothing leaves the Unity Editor (see <see cref="EchoInEditor"/> for checking payloads).</item>
    /// <item>Events wait in a 50-deep queue until the bridge is live: UNITY_READY has been sent
    /// <i>and</i> Flutter has said something back. The handshake re-announces UNITY_READY several times
    /// because Flutter's listener may not be attached yet, so "sent once" does not mean "heard".</item>
    /// <item>Per-session throttles: each error type+location once, 20 errors, 15 successful save writes,
    /// 100 events in total. A session restarts when the player comes back after
    /// <see cref="NewSessionAfterPauseSeconds"/> away (flutter_embed_unity pauses Unity rather than
    /// tearing it down, so resume is the only "game opened again" signal).</item>
    /// </list>
    /// Strings are clipped to the protocol's limits and URLs are refused, so a caller cannot leak a
    /// tokenised download link by accident.
    /// </summary>
    public static class HealthReporter
    {
        // ─── Event payloads (field names are the wire format) ─────────────────────
        // JsonUtility writes every field, including unset optional ones ("err":"", "bytes":0). The app
        // treats "" and 0 as "not given", per the protocol doc.

        [Serializable] public class AssetLoad { public string t = "asset_load"; public string kind; public string key; public bool ok; public int ms; public bool cache; public long bytes; public string err; }
        [Serializable] public class SceneLoad { public string t = "scene_load"; public string scene; public int ms; }
        [Serializable] public class Perf      { public string t = "perf"; public string scene; public int sec; public float fps; public float low; public int jank; public int freeze; public int memMB; }
        [Serializable] public class LowMemory { public string t = "low_memory"; public string scene; public int memMB; }
        [Serializable] public class ErrorEvt  { public string t = "error"; public string scene; public string type; public string where; }
        [Serializable] public class Reward    { public string t = "reward"; public string src; public int amount; public bool ok; public string err; }
        [Serializable] public class Backend   { public string t = "backend"; public string op; public bool ok; public int ms; public int http; }

        /// <summary>Values for <see cref="AssetLoad.kind"/>.</summary>
        public static class Kind
        {
            public const string Addressable = "addressable";
            public const string Bundle = "bundle";
            public const string Image = "image";
            public const string Audio = "audio";
            public const string Animation = "animation";
            public const string Other = "other";
        }

        /// <summary>Values for <see cref="ErrorEvt.type"/> when it is a load failure rather than an exception.</summary>
        public static class LoadError
        {
            public const string Image = "load_image";
            public const string Audio = "load_audio";
            public const string Animation = "load_anim";
        }

        // ─── Limits ───────────────────────────────────────────────────────────────

        private const int MaxQueued = 50;
        private const int MaxEventsPerSession = 100;
        private const int MaxErrorsPerSession = 20;
        private const int MaxSaveWriteSuccessesPerSession = 15;
        private const float LowMemoryMinIntervalSeconds = 30f;

        /// <summary>Time away after which coming back counts as a new play session.</summary>
        public const float NewSessionAfterPauseSeconds = 60f;

        /// <summary>
        /// Editor only: log each event that would have been sent, prefixed "[HealthReporter] (editor)".
        /// Nothing is ever sent from the Editor whatever this says.
        /// </summary>
        public static bool EchoInEditor = false;

        // ─── State ────────────────────────────────────────────────────────────────

        private static readonly Queue<string> Pending = new Queue<string>();
        private static readonly HashSet<string> ErrorsSeen = new HashSet<string>();

        private static bool _unityReadySent;
        private static bool _flutterHeard;
        private static int _sessionEvents;
        private static int _sessionErrors;
        private static int _sessionSaveWriteSuccesses;
        private static float _lastLowMemoryAt = float.NegativeInfinity;
        private static bool _sending; // re-entrancy guard: a send that logs must not report itself

        /// <summary>True once events go straight to Flutter instead of the queue.</summary>
        public static bool BridgeLive => _unityReadySent && _flutterHeard;

        // ─── Bridge lifecycle (called by FlutterBridge) ───────────────────────────

        /// <summary>FlutterBridge has announced UNITY_READY.</summary>
        public static void NotifyUnityReadySent()
        {
            _unityReadySent = true;
            FlushIfLive();
        }

        /// <summary>A message arrived from Flutter, so its listener is attached.</summary>
        public static void NotifyFlutterHeard()
        {
            _flutterHeard = true;
            FlushIfLive();
        }

        /// <summary>Starts a new play session: throttles and counters reset.</summary>
        public static void BeginNewSession()
        {
            ErrorsSeen.Clear();
            _sessionEvents = 0;
            _sessionErrors = 0;
            _sessionSaveWriteSuccesses = 0;
        }

        // ─── Typed helpers ────────────────────────────────────────────────────────

        /// <summary>
        /// Reports an asset or bundle load. Follows the protocol's anti-flood rule: every failure, and
        /// only those successes that were downloads (not cache hits) or took over a second.
        /// </summary>
        /// <param name="key">A short asset name — never a URL.</param>
        /// <param name="fromCache">Null when unknown; then only the 1 s rule decides for successes.</param>
        public static void AssetLoaded(string kind, string key, bool ok, int ms, bool? fromCache = null, long bytes = 0, string err = null)
        {
            if (ok && ms <= 1000 && fromCache != false) return;

            Send(new AssetLoad
            {
                kind = kind,
                key = Clip(key, 40),
                ok = ok,
                ms = Mathf.Max(0, ms),
                cache = fromCache == true,
                bytes = Math.Max(0, bytes),
                err = ok ? null : Clip(err ?? "failed", 60)
            });
        }

        public static void SceneLoaded(string sceneName, int ms) =>
            Send(new SceneLoad { scene = SceneKey(sceneName), ms = Mathf.Max(0, ms) });

        public static void PerfSample(Perf sample) => Send(sample);

        /// <summary>Reports an OS low-memory warning, at most once per 30 s.</summary>
        public static void LowMemoryWarning(string sceneName, int memMB)
        {
            float now = Time.realtimeSinceStartup;
            if (now - _lastLowMemoryAt < LowMemoryMinIntervalSeconds) return;
            _lastLowMemoryAt = now;

            Send(new LowMemory { scene = SceneKey(sceneName), memMB = memMB });
        }

        /// <summary>
        /// Reports a non-fatal error. Each <paramref name="type"/>+<paramref name="where"/> is sent once per
        /// session, and no more than 20 errors per session.
        /// </summary>
        /// <param name="type">Exception type name, or one of <see cref="LoadError"/>.</param>
        /// <param name="where">Top stack frame as Class.Method.</param>
        public static void Error(string sceneName, string type, string where)
        {
            type = Clip(string.IsNullOrEmpty(type) ? "Exception" : type, 60);
            where = Clip(string.IsNullOrEmpty(where) ? "unknown" : where, 60);

            if (_sessionErrors >= MaxErrorsPerSession) return;
            if (!ErrorsSeen.Add(type + "|" + where)) return;
            _sessionErrors++;

            Send(new ErrorEvt { scene = SceneKey(sceneName), type = type, where = where });
        }

        /// <summary>Reports a coin/point grant and whether it was handed off successfully.</summary>
        /// <param name="source">What gave it; converted to snake_case (e.g. TreasureBox → treasure_box).</param>
        public static void RewardGranted(string source, int amount, bool ok, string err = null) =>
            Send(new Reward { src = Clip(SnakeCase(source), 30), amount = amount, ok = ok, err = ok ? null : Clip(err, 60) });

        public static class Op
        {
            public const string SaveRead = "save_read";
            public const string SaveWrite = "save_write";
        }

        /// <summary>
        /// Reports one cloud-save HTTP call. Successful writes are capped at 15 per session (a busy garden
        /// session saves often); failures and reads are always sent.
        /// </summary>
        /// <param name="http">HTTP status, or 0 when there was no response (offline, timeout).</param>
        public static void BackendCall(string op, bool ok, int ms, long http)
        {
            if (ok && op == Op.SaveWrite)
            {
                if (_sessionSaveWriteSuccesses >= MaxSaveWriteSuccessesPerSession) return;
                _sessionSaveWriteSuccesses++;
            }

            Send(new Backend { op = Clip(op, 30), ok = ok, ms = Mathf.Max(0, ms), http = (int)http });
        }

        // ─── Transport ────────────────────────────────────────────────────────────

        /// <summary>Queues or sends any of the event payloads above. Never throws.</summary>
        public static void Send(object evt)
        {
            if (evt == null || _sending) return;

            try
            {
                _sending = true;

                if (_sessionEvents >= MaxEventsPerSession) return;
                _sessionEvents++;

                string data = JsonUtility.ToJson(evt);

#if UNITY_EDITOR
                if (EchoInEditor) Debug.Log("[HealthReporter] (editor, not sent) " + data);
#else
                if (!BridgeLive)
                {
                    if (Pending.Count >= MaxQueued) Pending.Dequeue();
                    Pending.Enqueue(data);
                    return;
                }

                Raw(data);
#endif
            }
            catch (Exception)
            {
                // Never break the game over telemetry.
            }
            finally
            {
                _sending = false;
            }
        }

        private static void FlushIfLive()
        {
            if (!BridgeLive || Pending.Count == 0) return;

            try
            {
                _sending = true;
                while (Pending.Count > 0) Raw(Pending.Dequeue());
            }
            catch (Exception)
            {
            }
            finally
            {
                _sending = false;
            }
        }

        private static void Raw(string data)
        {
            try
            {
                // Same envelope as every other Unity → Flutter command: `data` is the event as a string.
                string envelope = JsonUtility.ToJson(new FlutterMessage { command = FlutterCommands.HealthEvent, data = data });
                SendToFlutter.Send(envelope);
            }
            catch (Exception)
            {
            }
        }

        // ─── String hygiene ───────────────────────────────────────────────────────

        /// <summary>
        /// Maps a Unity scene name to the protocol's scene key: inner_garden, outer_garden, or the scene
        /// name in snake_case (max 30 chars).
        /// </summary>
        public static string SceneKey(string sceneName)
        {
            if (string.IsNullOrEmpty(sceneName)) return "unknown";
            if (sceneName == "Jannah Garden") return "inner_garden";
            if (sceneName == "Outer Garden") return "outer_garden";
            return Clip(SnakeCase(sceneName), 30);
        }

        /// <summary>Truncates, and refuses anything that looks like a URL (they carry access tokens).</summary>
        public static string Clip(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return s;
            if (s.IndexOf("://", StringComparison.Ordinal) >= 0 || s.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
                return "redacted_url";
            s = s.Replace('\n', ' ').Replace('\r', ' ').Trim();
            return s.Length <= max ? s : s.Substring(0, max);
        }

        /// <summary>"TreasureBox" → "treasure_box", "Outer Garden" → "outer_garden".</summary>
        public static string SnakeCase(string s)
        {
            if (string.IsNullOrEmpty(s)) return "other";

            var sb = new System.Text.StringBuilder(s.Length + 8);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsUpper(c))
                {
                    if (i > 0 && sb.Length > 0 && sb[sb.Length - 1] != '_' && !char.IsUpper(s[i - 1])) sb.Append('_');
                    sb.Append(char.ToLowerInvariant(c));
                }
                else if (char.IsLetterOrDigit(c))
                {
                    sb.Append(c);
                }
                else if (sb.Length > 0 && sb[sb.Length - 1] != '_')
                {
                    sb.Append('_');
                }
            }

            return sb.ToString().Trim('_');
        }
    }
}
