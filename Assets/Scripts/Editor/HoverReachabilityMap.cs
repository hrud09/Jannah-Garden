using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// Shows where the floating player (HoverLocomotion) can and cannot go in the open scene. From the player's start it
/// tries every 3 m step with a real CharacterController and the same height logic as the game, and writes a top-down
/// picture (north up): green = can go there and come back, yellow = can go there but not back, red = cannot get there.
/// Edit mode only; the scene is not changed.
/// </summary>
public static class HoverReachabilityMap
{
    private const float Cell = 3f, Half = 111f;
    public static string OutputPath => Path.Combine(Path.GetDirectoryName(Application.dataPath), "Temp", "HoverReachability.png");

    private static CharacterController cc;
    private static Terrain terrain;
    private static float feetOffset, hover, waterLevel;
    private static LayerMask mask;
    private static readonly RaycastHit[] hits = new RaycastHit[16];

    private static float TerrainAt(float x, float z) => terrain.SampleHeight(new Vector3(x, 0f, z)) + terrain.transform.position.y;

    /// <summary>Same as HoverLocomotion.SampleGround.</summary>
    private static float Ground(Vector3 p)
    {
        float g = Mathf.Max(waterLevel, TerrainAt(p.x, p.z));
        var origin = new Vector3(p.x, p.y - feetOffset + 1.2f, p.z);
        int n = Physics.RaycastNonAlloc(origin, Vector3.down, hits, 1.2f + hover + 6f, mask, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++) if (hits[i].collider != cc) g = Mathf.Max(g, hits[i].point.y);
        return g;
    }

    /// <summary>Glides the probe from its position towards (x, z). True when it gets within tolerance.</summary>
    private static bool Glide(Vector3 target, float speed, float tolerance)
    {
        const float dt = 1f / 30f;
        float vy = 0f;
        var t = cc.transform;
        float dist = Vector2.Distance(new Vector2(t.position.x, t.position.z), new Vector2(target.x, target.z));
        int steps = Mathf.CeilToInt(dist / (speed * dt) * 2.5f) + 25;
        for (int i = 0; i < steps; i++)
        {
            var p = t.position;
            var d = target - p; d.y = 0f;
            if (d.magnitude < tolerance) return true;
            var v = d.normalized * speed;
            float g = Mathf.Max(Ground(p), Ground(p + v * 0.25f));
            var move = v * dt;
            move.y = Mathf.SmoothDamp(p.y, g + hover + feetOffset, ref vy, 0.35f, Mathf.Infinity, dt) - p.y;
            cc.Move(move);
        }
        return false;
    }

    private static void WithProbe(Action action)
    {
        var player = Object.FindFirstObjectByType<HoverLocomotion>();
        var src = player.GetComponent<CharacterController>();
        terrain = Terrain.activeTerrain;
        hover = player.hoverHeight; waterLevel = player.waterLevel; mask = player.groundMask;
        bool was = src.enabled;
        src.enabled = false;
        var go = new GameObject("__HoverProbe") { hideFlags = HideFlags.HideAndDontSave, layer = src.gameObject.layer };
        try
        {
            cc = go.AddComponent<CharacterController>();
            cc.height = src.height; cc.radius = src.radius; cc.center = src.center;
            cc.slopeLimit = src.slopeLimit; cc.stepOffset = Mathf.Min(src.stepOffset, src.height); cc.skinWidth = src.skinWidth;
            feetOffset = cc.height * 0.5f - cc.center.y;
            Physics.SyncTransforms();
            action();
        }
        finally { Object.DestroyImmediate(go); src.enabled = was; }
    }

    private static void Place(Vector3 p) { cc.enabled = false; cc.transform.position = p; cc.enabled = true; }

    /// <summary>Follows a path of points and reports whether the player gets to its end (and where it stuck if not).</summary>
    public static bool FollowPath(IList<Vector3> path, float speed, out Vector3 stuckAt)
    {
        bool ok = true; var at = Vector3.zero;
        WithProbe(() =>
        {
            Place(path[0] + Vector3.up * (hover + feetOffset));
            for (int i = 1; i < path.Count && ok; i++)
            {
                ok = Glide(path[i], speed, 0.4f);
                at = cc.transform.position;
            }
            // Ending at the right place but on the wrong level does not count.
            if (ok && Mathf.Abs(at.y - feetOffset - hover - path[path.Count - 1].y) > 2f) ok = false;
        });
        stuckAt = at;
        return ok;
    }

    [MenuItem("Tools/Environment/Outer Garden V2/Measure Where The Player Can Go")]
    public static string Measure()
    {
        string report = "";
        WithProbe(() =>
        {
            int n = Mathf.RoundToInt(Half * 2f / Cell) + 1;
            float W(int i) => -Half + i * Cell;
            var y = new float[n * n]; var seen = new bool[n * n];
            var back = new List<int>[n * n];
            var player = Object.FindFirstObjectByType<HoverLocomotion>().transform.position;
            int start = Mathf.RoundToInt((player.x + Half) / Cell) * n + Mathf.RoundToInt((player.z + Half) / Cell);
            y[start] = TerrainAt(W(start / n), W(start % n)) + hover + feetOffset;
            seen[start] = true;
            var q = new Queue<int>(); q.Enqueue(start);
            double t0 = EditorApplication.timeSinceStartup;
            while (q.Count > 0)
            {
                int c = q.Dequeue(); int cx = c / n, cz = c % n;
                for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    int nx = cx + dx, nz = cz + dz;
                    if ((dx == 0 && dz == 0) || nx < 0 || nz < 0 || nx >= n || nz >= n) continue;
                    Place(new Vector3(W(cx), y[c], W(cz)));
                    if (!Glide(new Vector3(W(nx), 0f, W(nz)), 4.5f, 0.35f)) continue;
                    int k = nx * n + nz;
                    (back[k] ??= new List<int>()).Add(c);
                    if (seen[k]) continue;
                    seen[k] = true; y[k] = cc.transform.position.y; q.Enqueue(k);
                }
            }
            // Who can get back to the start: walk the found steps in reverse.
            var home = new bool[n * n]; home[start] = true; q.Enqueue(start);
            while (q.Count > 0) { int c = q.Dequeue(); if (back[c] != null) foreach (int k in back[c]) if (!home[k]) { home[k] = true; q.Enqueue(k); } }

            int reach = 0, oneWay = 0;
            for (int i = 0; i < seen.Length; i++) if (seen[i]) { reach++; if (!home[i]) oneWay++; }

            const int P = 12;
            var tex = new Texture2D(n * P, n * P, TextureFormat.RGB24, false);
            for (int i = 0; i < n * P; i++)
            for (int k = 0; k < n * P; k++)
            {
                float x = -Half - Cell * 0.5f + i * Cell / P, z = -Half - Cell * 0.5f + k * Cell / P;
                float g = TerrainAt(x, z), l = Mathf.Clamp01((g + 3f) / 36f);
                float slope = Mathf.Abs(TerrainAt(x + 0.4f, z) - TerrainAt(x - 0.4f, z)) + Mathf.Abs(TerrainAt(x, z + 0.4f) - TerrainAt(x, z - 0.4f));
                if (slope > 1.1f) l *= 0.3f;
                int c = (i / P) * n + k / P;
                var tint = !seen[c] ? Color.red : home[c] ? Color.green : Color.yellow;
                var col = g < -0.2f ? new Color(0.1f, 0.2f, 0.6f) : new Color(l, l, l);
                col = Color.Lerp(col, tint, 0.3f);
                // Grid lines every 20 m from the origin.
                if (Mathf.Abs(Mathf.Repeat(x + 0.12f, 20f)) < 0.25f || Mathf.Abs(Mathf.Repeat(z + 0.12f, 20f)) < 0.25f) col = Color.Lerp(col, Color.white, Mathf.Abs(x) < 0.3f || Mathf.Abs(z) < 0.3f ? 0.8f : 0.3f);
                tex.SetPixel(i, k, col);
            }
            tex.Apply();
            File.WriteAllBytes(OutputPath, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            report = $"{reach}/{seen.Length} cells reachable ({100f * reach / seen.Length:0}%), {oneWay} of them one-way (no way back). {EditorApplication.timeSinceStartup - t0:0.0}s. Picture: {OutputPath}";
        });
        Debug.Log("[HoverReach] " + report);
        return report;
    }
}
