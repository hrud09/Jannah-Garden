using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

/// <summary>
/// Editor helpers shared by the scenery builders (SpringIslesMobileBuilder, JannahGardenSpringBuilder):
///  * <see cref="Collector"/> turns GameObjects with LODGroups into an <see cref="InstancedSceneryData"/> asset
///    for <see cref="InstancedSceneryRenderer"/> (GPU instancing, cell culling, LOD0 / LOD1 / last LOD).
///  * <see cref="CopyColliders"/> keeps physics as collider-only GameObjects.
///  * <see cref="SimplifiedMeshes"/> makes lighter "far" meshes with Unity's Mesh LOD generator.
/// </summary>
public static class InstancedSceneryBaker
{
    private const float SectorSize = 64f;

    // ==========================================================================================
    // Collector
    // ==========================================================================================

    private class Entry
    {
        public Matrix4x4 matrix;
        public int batch;
        public int slotMask; // bit k = slot k (0 near, 1, 2 middle, 3 far)
        public float size;
        public Vector3 anchor;
        public Bounds bounds;
        public int owner; // LODGroup (or lone renderer) the entry belongs to
        public float d0, d1, d2, dc; // source LOD switch distances (bias 1, 60 deg FOV); 0 = unknown
    }

    public class Collector
    {
        private readonly List<InstancedSceneryData.BatchInfo> batches = new List<InstancedSceneryData.BatchInfo>();
        private readonly Dictionary<(int, int, int, bool), int> batchIndex = new Dictionary<(int, int, int, bool), int>();
        private readonly List<Entry> entries = new List<Entry>();
        private readonly HashSet<int> owners = new HashSet<int>();
        public int SourceRenderers;
        public int SourceObjects => owners.Count;

        /// <summary>Objects at least this size class (4 = 4 m and up) get a cell of their own.</summary>
        public int OwnCellClass = 4;

        /// <summary>Grid cell size (m) for objects that share cells. Bigger = fewer cells (e.g. a far wall of tree cards).</summary>
        public float CellSize = 8f;

        /// <summary>
        /// For LODGroups with 4+ levels (e.g. trees with an appended billboard impostor) the middle slot uses the
        /// second-to-last level instead of LOD1, so: LOD0 near, the lightest mesh LOD mid-range, impostor far.
        /// </summary>
        public bool MiddleSlotSecondToLast; // (kept for compatibility: four slots now cover this)

        /// <summary>
        /// The middle slot uses the LAST mesh LOD (skipping LOD1), and the far slot its simplified version.
        /// For scenery only ever seen from a distance (behind the boundary walls).
        /// </summary>
        public bool MiddleSlotLastLod;

        /// <summary>
        /// Adds every active MeshRenderer under <paramref name="root"/>.
        /// <paramref name="farMesh"/> (optional) swaps the mesh used in the last-LOD slot for a lighter one.
        /// <paramref name="castShadows"/> (optional) overrides shadow casting per renderer.
        /// </summary>
        public void AddHierarchy(Transform root, Func<Mesh, Mesh> farMesh = null, Func<Renderer, bool> castShadows = null)
        {
            foreach (var mr in root.GetComponentsInChildren<MeshRenderer>(false))
            {
                if (!mr.enabled) continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (!mf || !mf.sharedMesh) continue;
                var mesh = mf.sharedMesh;

                int mask = 15;
                float size;
                Vector3 anchor;
                int ownerId;
                float d0 = 0f, d1 = 0f, d2 = 0f, dc = 0f;
                LODGroup owner = OwnerLodGroup(mr, out int[] lodIndices);
                if (owner != null)
                {
                    var lods = owner.GetLODs();
                    int n = lods.Length;
                    // Four slots: LOD0, LOD1, the second-to-last LOD (trees with an impostor), the last LOD.
                    int s0 = 0, s1 = Mathf.Min(1, n - 1), s2 = Mathf.Max(s1, n - 2), s3 = n - 1;
                    if (MiddleSlotLastLod) { s1 = n - 1; s2 = n - 1; }
                    mask = (lodIndices.Contains(s0) ? 1 : 0) | (lodIndices.Contains(s1) ? 2 : 0) | (lodIndices.Contains(s2) ? 4 : 0) | (lodIndices.Contains(s3) ? 8 : 0);
                    if (mask == 0) continue; // only in an intermediate LOD we skip (LOD2 of a 5-level plant etc.)
                    var ls = owner.transform.lossyScale;
                    size = owner.size * Mathf.Max(Mathf.Abs(ls.x), Mathf.Abs(ls.y), Mathf.Abs(ls.z));
                    anchor = owner.transform.TransformPoint(owner.localReferencePoint);
                    ownerId = owner.GetInstanceID();
                    // Where Unity would switch: relative height h = size / (2 d tan(fov/2)) * bias  ->  d = size / (2 tan30 h) at bias 1.
                    float D(float h) => h > 0.0001f ? size / (2f * Mathf.Tan(30f * Mathf.Deg2Rad) * h) : 0f;
                    if (n > 1) d0 = D(lods[s0].screenRelativeTransitionHeight);
                    if (s1 != s0 && s1 != s3) d1 = D(lods[s1].screenRelativeTransitionHeight);
                    if (s2 != s1 && s2 != s3) d2 = D(lods[s2].screenRelativeTransitionHeight);
                    dc = D(lods[n - 1].screenRelativeTransitionHeight);
                }
                else
                {
                    var b = mr.bounds;
                    size = Mathf.Max(b.size.x, b.size.y, b.size.z);
                    anchor = b.center;
                    ownerId = mr.GetInstanceID();
                }
                owners.Add(ownerId);
                SourceRenderers++;

                bool cast = castShadows != null ? castShadows(mr) : mr.shadowCastingMode != ShadowCastingMode.Off;
                Mesh far = (mask & 8) != 0 && farMesh != null ? farMesh(mesh) : null;
                if (far == mesh) far = null;

                var mats = mr.sharedMaterials;
                for (int sub = 0; sub < mesh.subMeshCount && sub < mats.Length; sub++)
                {
                    var mat = mats[sub];
                    if (!mat) continue;
                    int m = far != null ? mask & 7 : mask;
                    if (m != 0) Add(mr, mesh, sub, mat, cast, m, size, anchor, ownerId, d0, d1, d2, dc);
                    if (far != null && sub < far.subMeshCount) Add(mr, far, sub, mat, cast, 8, size, anchor, ownerId, d0, d1, d2, dc);
                }
            }
        }

        private void Add(Renderer mr, Mesh mesh, int sub, Material mat, bool cast, int mask, float size, Vector3 anchor, int ownerId, float d0, float d1, float d2, float dc)
        {
            entries.Add(new Entry
            {
                matrix = mr.localToWorldMatrix,
                batch = Batch(mesh, sub, mat, cast),
                slotMask = mask,
                size = Mathf.Max(0.05f, size),
                anchor = anchor,
                bounds = mr.bounds,
                owner = ownerId,
                d0 = d0, d1 = d1, d2 = d2, dc = dc,
            });
        }

        private static LODGroup OwnerLodGroup(Renderer r, out int[] indices)
        {
            indices = null;
            var t = r.transform;
            while (t != null)
            {
                var lg = t.GetComponent<LODGroup>();
                if (lg)
                {
                    var lods = lg.GetLODs();
                    var found = new List<int>();
                    for (int i = 0; i < lods.Length; i++)
                        if (lods[i].renderers != null && lods[i].renderers.Contains(r)) found.Add(i);
                    if (found.Count > 0) { indices = found.ToArray(); return lg; }
                }
                t = t.parent;
            }
            return null;
        }

        private int Batch(Mesh mesh, int sub, Material mat, bool cast)
        {
            var key = (mesh.GetInstanceID(), sub, mat.GetInstanceID(), cast);
            if (batchIndex.TryGetValue(key, out int i)) return i;
            if (!mat.enableInstancing) { mat.enableInstancing = true; EditorUtility.SetDirty(mat); }
            batches.Add(new InstancedSceneryData.BatchInfo { mesh = mesh, submesh = sub, material = mat, castShadows = cast });
            batchIndex[key] = batches.Count - 1;
            return batches.Count - 1;
        }

        private static int SizeClass(float size) => Mathf.Clamp(Mathf.FloorToInt(Mathf.Log(size, 2f)) + 2, 0, 7);

        public InstancedSceneryData BuildData(string path)
        {
            // Group entries into CellSize (8 m) cells keyed by (size class, grid x, grid z), or (class, owner) for big objects.
            float cs = CellSize;
            var cellMap = new Dictionary<(int, int, int), List<Entry>>();
            foreach (var e in entries)
            {
                int cls = SizeClass(e.size);
                var key = cls >= OwnCellClass
                    ? (cls, e.owner, int.MinValue)
                    : (cls, Mathf.FloorToInt(e.anchor.x / cs), Mathf.FloorToInt(e.anchor.z / cs));
                if (!cellMap.TryGetValue(key, out var list)) cellMap[key] = list = new List<Entry>();
                list.Add(e);
            }

            // Order cells by sector so each sector owns a contiguous run.
            var cellList = cellMap.Values.Select(list =>
            {
                var b = list[0].bounds;
                foreach (var e in list) b.Encapsulate(e.bounds);
                return new { list, bounds = b, size = list.Max(e => e.size) };
            }).ToList();
            (int, int) SectorKey(Bounds b) => (Mathf.FloorToInt(b.center.x / SectorSize), Mathf.FloorToInt(b.center.z / SectorSize));
            cellList = cellList.OrderBy(c => SectorKey(c.bounds).Item1).ThenBy(c => SectorKey(c.bounds).Item2).ToList();

            var matrices = new List<Matrix4x4>(entries.Count * 2);
            var ranges = new List<InstancedSceneryData.Range>();
            var cells = new List<InstancedSceneryData.Cell>();
            var sectors = new List<InstancedSceneryData.Sector>();

            (int, int)? currentSector = null;
            foreach (var c in cellList)
            {
                var sk = SectorKey(c.bounds);
                if (currentSector == null || currentSector.Value != sk)
                {
                    sectors.Add(new InstancedSceneryData.Sector { bounds = c.bounds, maxSize = 0, firstCell = cells.Count, cellCount = 0 });
                    currentSector = sk;
                }

                var cell = new InstancedSceneryData.Cell
                {
                    bounds = c.bounds, size = c.size,
                    // a shared cell switches when its most detailed member would (largest distance); 0 if any member is unknown
                    lod0Dist = c.list.Any(e => e.d0 <= 0f) ? 0f : c.list.Max(e => e.d0),
                    lod1Dist = c.list.Any(e => e.d1 <= 0f) ? 0f : c.list.Max(e => e.d1),
                    lod2Dist = c.list.Any(e => e.d2 <= 0f) ? 0f : c.list.Max(e => e.d2),
                    cullDist = c.list.Any(e => e.dc <= 0f) ? 0f : c.list.Max(e => e.dc),
                };
                for (int slot = 0; slot < 4; slot++)
                {
                    int first = ranges.Count;
                    foreach (var g in c.list.Where(e => (e.slotMask & (1 << slot)) != 0).GroupBy(e => e.batch).OrderBy(g => g.Key))
                    {
                        int start = matrices.Count;
                        foreach (var e in g) matrices.Add(e.matrix);
                        ranges.Add(new InstancedSceneryData.Range { batch = g.Key, start = start, count = matrices.Count - start });
                    }
                    int count = ranges.Count - first;
                    if (slot == 0) { cell.lod0First = first; cell.lod0Count = count; }
                    else if (slot == 1) { cell.lod1First = first; cell.lod1Count = count; }
                    else if (slot == 2) { cell.lod2First = first; cell.lod2Count = count; }
                    else { cell.lod3First = first; cell.lod3Count = count; }
                }
                cells.Add(cell);

                var sec = sectors[sectors.Count - 1];
                sec.bounds.Encapsulate(c.bounds);
                sec.maxSize = Mathf.Max(sec.maxSize, c.size);
                sec.cellCount++;
                sectors[sectors.Count - 1] = sec;
            }

            var data = AssetDatabase.LoadAssetAtPath<InstancedSceneryData>(path);
            bool create = data == null;
            if (create) data = ScriptableObject.CreateInstance<InstancedSceneryData>();
            data.batches = batches.ToArray();
            data.ranges = ranges.ToArray();
            data.cells = cells.ToArray();
            data.sectors = sectors.ToArray();
            data.EncodeMatrices(matrices);
            data.sourceRenderers = SourceRenderers;
            data.sourceObjects = SourceObjects;
            if (create) AssetDatabase.CreateAsset(data, path);
            EditorUtility.SetDirty(data);
            AssetDatabase.SaveAssets();
            return data;
        }
    }

    // ==========================================================================================
    // Colliders
    // ==========================================================================================

    /// <summary>Copies every enabled collider under <paramref name="root"/> onto collider-only GameObjects.</summary>
    public static int CopyColliders(Transform root, Transform parent)
    {
        int count = 0;
        var byTransform = root.GetComponentsInChildren<Collider>(false)
            .Where(c => c.enabled && !(c is TerrainCollider))
            .GroupBy(c => c.transform);
        foreach (var g in byTransform)
        {
            var src = g.Key;
            var go = new GameObject(src.name);
            go.layer = src.gameObject.layer;
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(src.position, src.rotation);
            go.transform.localScale = src.lossyScale; // parents are unscaled groups
            foreach (var col in g)
            {
                ComponentUtility.CopyComponent(col);
                ComponentUtility.PasteComponentAsNew(go);
            }
            count++;
        }
        return count;
    }

    // ==========================================================================================
    // Simplified meshes (Unity Mesh LOD generator)
    // ==========================================================================================

    /// <summary>
    /// Makes a lighter copy of each mesh with about <paramref name="targetRatio"/> of its triangles (never fewer
    /// than <paramref name="minTriangles"/>), using Unity's Mesh LOD generator on the source model. Results are
    /// saved as mesh assets in <paramref name="dir"/> and reused on later calls. The source model's import
    /// settings are restored afterwards.
    /// </summary>
    public static Dictionary<Mesh, Mesh> SimplifiedMeshes(IEnumerable<Mesh> meshes, float targetRatio, int minTriangles, string dir, bool force = false, bool keepReadable = false)
    {
        EnsureFolder(dir);
        var result = new Dictionary<Mesh, Mesh>();
        var todo = new Dictionary<string, List<string>>(); // model path -> mesh names

        foreach (var m in meshes.Where(m => m).Distinct())
        {
            string outPath = $"{dir}/{m.name}_far.asset";
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(outPath);
            if (existing && !force) { result[m] = existing; continue; }
            string src = AssetDatabase.GetAssetPath(m);
            if (!(AssetImporter.GetAtPath(src) is ModelImporter)) { result[m] = m; continue; }
            if (!todo.TryGetValue(src, out var names)) todo[src] = names = new List<string>();
            names.Add(m.name);
        }
        if (todo.Count == 0) return result;

        var saved = new Dictionary<string, (bool readable, bool lods, int maxLod)>();
        try
        {
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var path in todo.Keys)
                {
                    var mi = (ModelImporter)AssetImporter.GetAtPath(path);
                    saved[path] = (mi.isReadable, mi.generateMeshLods, mi.maximumMeshLod);
                    mi.isReadable = true;
                    mi.generateMeshLods = true;
                    mi.maximumMeshLod = -1;
                    mi.SaveAndReimport();
                }
            }
            finally { AssetDatabase.StopAssetEditing(); }

            foreach (var kv in todo)
            {
                var all = AssetDatabase.LoadAllAssetsAtPath(kv.Key).OfType<Mesh>().ToList();
                foreach (var name in kv.Value)
                {
                    var src = all.FirstOrDefault(x => x.name == name);
                    if (!src) continue;
                    var far = ExtractLod(src, targetRatio, minTriangles);
                    string outPath = $"{dir}/{name}_far.asset";
                    AssetDatabase.DeleteAsset(outPath);
                    AssetDatabase.CreateAsset(far, outPath);
                    // GPU-only at runtime: no CPU copy of the vertices.
                    var so = new SerializedObject(far);
                    so.FindProperty("m_IsReadable").boolValue = keepReadable;
                    so.ApplyModifiedPropertiesWithoutUndo();
                }
            }
        }
        finally
        {
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var kv in saved)
                {
                    var mi = (ModelImporter)AssetImporter.GetAtPath(kv.Key);
                    mi.isReadable = kv.Value.readable;
                    mi.generateMeshLods = kv.Value.lods;
                    mi.maximumMeshLod = kv.Value.maxLod;
                    mi.SaveAndReimport();
                }
            }
            finally { AssetDatabase.StopAssetEditing(); }
            AssetDatabase.SaveAssets();
        }

        // Reload: the source meshes were re-imported, so look them up again by model path + name.
        foreach (var kv in todo)
        {
            var all = AssetDatabase.LoadAllAssetsAtPath(kv.Key).OfType<Mesh>().ToList();
            foreach (var name in kv.Value)
            {
                var src = all.FirstOrDefault(x => x.name == name);
                var far = AssetDatabase.LoadAssetAtPath<Mesh>($"{dir}/{name}_far.asset");
                if (src && far) result[src] = far;
            }
        }
        return result;
    }

    /// <summary>Builds a standalone mesh from one Mesh LOD level of a readable mesh with generated LODs.</summary>
    private static Mesh ExtractLod(Mesh src, float targetRatio, int minTriangles)
    {
        int subs = src.subMeshCount;
        int[] full;
        using (var arr = Mesh.AcquireReadOnlyMeshData(src))
        {
            var md = arr[0];
            if (md.indexFormat == IndexFormat.UInt16)
            {
                var ix = md.GetIndexData<ushort>();
                full = new int[ix.Length];
                for (int i = 0; i < ix.Length; i++) full[i] = ix[i];
            }
            else
            {
                var ix = md.GetIndexData<int>();
                full = ix.ToArray();
            }
        }

        // Pick one level for the whole mesh from submesh 0's ladder.
        int lodCount = Mathf.Max(1, src.lodCount);
        var ladder0 = src.GetLods(0);
        int baseTris = ladder0.Length > 0 ? (int)ladder0[0].indexCount / 3 : (int)src.GetIndexCount(0) / 3;
        int level = 0;
        for (int l = 1; l < lodCount && l < ladder0.Length; l++)
        {
            int tris = (int)ladder0[l].indexCount / 3;
            if (tris < minTriangles || tris < baseTris * targetRatio) break;
            level = l;
        }

        var verts = src.vertices;
        var normals = src.normals;
        var tangents = src.tangents;
        var colors = src.colors32;
        var uv0 = new List<Vector4>();
        src.GetUVs(0, uv0);

        var remap = new int[verts.Length];
        for (int i = 0; i < remap.Length; i++) remap[i] = -1;
        var nv = new List<Vector3>(); var nn = new List<Vector3>(); var nt = new List<Vector4>(); var nc = new List<Color32>(); var nu = new List<Vector4>();
        var subIdx = new List<int>[subs];
        for (int s = 0; s < subs; s++)
        {
            var desc = src.GetSubMesh(s);
            var ladder = src.GetLods(s);
            int start, count;
            if (ladder.Length > 0) { var r = ladder[Mathf.Min(level, ladder.Length - 1)]; start = desc.indexStart + (int)r.indexStart; count = (int)r.indexCount; }
            else { start = desc.indexStart; count = desc.indexCount; }
            var list = new List<int>(count);
            for (int i = start; i < start + count; i++)
            {
                int v = full[i] + desc.baseVertex;
                if (remap[v] < 0)
                {
                    remap[v] = nv.Count;
                    nv.Add(verts[v]);
                    if (normals.Length > 0) nn.Add(normals[v]);
                    if (tangents.Length > 0) nt.Add(tangents[v]);
                    if (colors.Length > 0) nc.Add(colors[v]);
                    if (uv0.Count > 0) nu.Add(uv0[v]);
                }
                list.Add(remap[v]);
            }
            subIdx[s] = list;
        }

        var m = new Mesh { name = src.name + "_far" };
        m.indexFormat = nv.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        m.SetVertices(nv);
        if (nn.Count == nv.Count) m.SetNormals(nn);
        if (nt.Count == nv.Count) m.SetTangents(nt);
        if (nc.Count == nv.Count) m.SetColors(nc);
        if (nu.Count == nv.Count)
        {
            if (src.GetVertexAttributeDimension(VertexAttribute.TexCoord0) <= 2) m.SetUVs(0, nu.Select(u => new Vector2(u.x, u.y)).ToList());
            else m.SetUVs(0, nu);
        }
        m.subMeshCount = subs;
        for (int s = 0; s < subs; s++) m.SetTriangles(subIdx[s], s, false);
        m.bounds = src.bounds; // keep the original bounds so culling/LOD sizes match
        return m;
    }

    public static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        var parent = Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }
}
