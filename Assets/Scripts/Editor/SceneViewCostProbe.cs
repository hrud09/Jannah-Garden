using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Estimates what the open scene draws per view on a phone, without a device: 36 player-height views
/// (3x3 positions in the playable area, 4 directions) with the mobile settings applied analytically:
/// camera far plane (MobileEnvironmentOptimizer.cameraFarClip), LOD bias 0.6, the optimizer's per-size cull
/// bands for renderers under its cullRoots, and InstancedSceneryRenderer's own cells/LODs.
/// Terrain and terrain grass are not counted (they're the same before and after a dressing change).
/// Tools > Environment > Measure Mobile View Cost.
/// </summary>
public static class SceneViewCostProbe
{
    public static string LastReport = "";

    [MenuItem("Tools/Environment/Measure Mobile View Cost")]
    public static void Measure()
    {
        var opt = Object.FindFirstObjectByType<MobileEnvironmentOptimizer>();
        float far = opt ? opt.cameraFarClip : 170f;
        float smallR = opt ? opt.smallObjectRadius : 1.2f, smallD = opt ? opt.smallObjectDistance : 28f;
        float medR = opt ? opt.mediumObjectRadius : 4f, medD = opt ? opt.mediumObjectDistance : 50f;
        float largeD = opt ? opt.largeObjectDistance : 125f;
        var cullRoots = opt && opt.cullRoots != null ? opt.cullRoots.Where(r => r).ToArray() : new Transform[0];
        const float bias = 0.6f;

        var terrain = Object.FindFirstObjectByType<Terrain>();
        var lgs = Object.FindObjectsByType<LODGroup>(FindObjectsSortMode.None).Where(l => l.enabled && l.gameObject.activeInHierarchy).ToList();
        var inLod = new HashSet<Renderer>(lgs.SelectMany(l => l.GetLODs().SelectMany(x => x.renderers)).Where(r => r));
        var loose = Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None)
            .Where(r => r.enabled && (r is MeshRenderer || r is SkinnedMeshRenderer) && !inLod.Contains(r)).ToList();
        var instanced = Object.FindObjectsByType<InstancedSceneryRenderer>(FindObjectsSortMode.None).Where(r => r.isActiveAndEnabled && r.data).ToList();

        var camGo = new GameObject("__probe") { hideFlags = HideFlags.HideAndDontSave };
        var cam = camGo.AddComponent<Camera>();
        cam.enabled = false; cam.fieldOfView = 60f; cam.farClipPlane = far; cam.aspect = 16f / 9f;
        float tanHalf = Mathf.Tan(30f * Mathf.Deg2Rad);

        bool Culled(Renderer r, float d)
        {
            if (d > far) return true;
            if (!cullRoots.Any(root => r.transform.IsChildOf(root))) return false;
            float rad = r.bounds.extents.magnitude;
            return rad < smallR ? d > smallD : rad < medR ? d > medD : d > largeD;
        }

        var tris = new List<long>(); var draws = new List<int>(); var inst = new List<long>();
        for (int gx = 0; gx < 3; gx++)
            for (int gz = 0; gz < 3; gz++)
            {
                var p = new Vector3(45 + gx * 55, 0, 45 + gz * 55);
                p.y = terrain.SampleHeight(p) + terrain.transform.position.y + 1.7f;
                foreach (float yaw in new[] { 0f, 90f, 180f, 270f })
                {
                    camGo.transform.SetPositionAndRotation(p, Quaternion.Euler(5, yaw, 0));
                    var planes = GeometryUtility.CalculateFrustumPlanes(cam);
                    long t = 0, ti = 0; int dc = 0;
                    foreach (var lg in lgs)
                    {
                        var ls = lg.transform.lossyScale;
                        float size = lg.size * Mathf.Max(Mathf.Abs(ls.x), Mathf.Abs(ls.y), Mathf.Abs(ls.z));
                        float dist = Vector3.Distance(lg.transform.TransformPoint(lg.localReferencePoint), p);
                        float h = size / (2f * Mathf.Max(0.01f, dist) * tanHalf) * bias;
                        var lods = lg.GetLODs(); int sel = -1;
                        for (int i = 0; i < lods.Length; i++) if (h >= lods[i].screenRelativeTransitionHeight) { sel = i; break; }
                        if (sel < 0) continue;
                        foreach (var r in lods[sel].renderers)
                        {
                            if (!r || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                            float d = Mathf.Sqrt(r.bounds.SqrDistance(p));
                            if (Culled(r, d) || !GeometryUtility.TestPlanesAABB(planes, r.bounds)) continue;
                            t += Tris(r); dc += Mathf.Max(1, r.sharedMaterials.Length);
                        }
                    }
                    foreach (var r in loose)
                    {
                        bool skyline = r.sharedMaterial && r.sharedMaterial.shader.name == "Jannah/Environment/Skyline Mountains";
                        float d = Mathf.Sqrt(r.bounds.SqrDistance(p));
                        if (!skyline && Culled(r, d)) continue;
                        if (!GeometryUtility.TestPlanesAABB(planes, r.bounds)) continue;
                        t += Tris(r); dc += Mathf.Max(1, r.sharedMaterials.Length);
                    }
                    foreach (var ir in instanced)
                    {
                        var (it, idc) = InstancedCost(ir, cam, planes, p, far);
                        ti += it; t += it; dc += idc;
                    }
                    tris.Add(t); draws.Add(dc); inst.Add(ti);
                }
            }
        Object.DestroyImmediate(camGo);

        LastReport = $"36 views, far {far} m: triangles avg {(long)tris.Average():N0} / max {tris.Max():N0}; " +
                     $"draw calls avg {(int)draws.Average()} / max {draws.Max()}; of which instanced triangles avg {(long)inst.Average():N0}. " +
                     $"Scene: {loose.Count + inLod.Count} renderers, {lgs.Count} LODGroups, {instanced.Count} instanced renderers, terrain layers {terrain.terrainData.terrainLayers.Length}.";
        Debug.Log("[View cost] " + LastReport);
    }

    private static long Tris(Renderer r)
    {
        Mesh m = null;
        var mf = r.GetComponent<MeshFilter>(); if (mf) m = mf.sharedMesh;
        if (r is SkinnedMeshRenderer sk) m = sk.sharedMesh;
        if (!m) return 0;
        long t = 0; for (int i = 0; i < m.subMeshCount; i++) t += m.GetIndexCount(i) / 3;
        return t;
    }

    private static (long tris, int draws) InstancedCost(InstancedSceneryRenderer r, Camera cam, Plane[] planes, Vector3 eye, float far)
    {
        var d = r.data;
        r.BeginFrame(cam.fieldOfView, far, 0.6f); // the Mobile quality LOD bias
        var used = new HashSet<int>(); long tris = 0;
        foreach (var c in d.cells)
        {
            if (!GeometryUtility.TestPlanesAABB(planes, c.bounds)) continue;
            float dist = Vector3.Distance(c.bounds.center, eye);
            int slot = r.SelectSlot(c, dist);
            if (slot < 0) continue;
            int first = c.First(slot);
            int count = c.Count(slot);
            bool sh = dist < r.shadowCasterDistance && c.size >= r.minShadowCasterSize;
            for (int i = first; i < first + count; i++)
            {
                var rg = d.ranges[i]; var b = d.batches[rg.batch];
                if (!b.mesh) continue;
                tris += (long)rg.count * (b.mesh.GetIndexCount(b.submesh) / 3);
                used.Add(rg.batch * 2 + (sh && b.castShadows ? 1 : 0));
            }
        }
        return (tris, used.Count);
    }
}