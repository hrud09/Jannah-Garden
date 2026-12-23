using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Static scenery baked into one data asset and drawn with GPU instancing (Graphics.RenderMeshInstanced).
///
/// Why: a hand-dressed environment such as the ToonScapes Spring Isles demo has tens of thousands of
/// small GameObjects (each with a LODGroup and 2-5 LOD renderers). On mobile, the CPU cost of culling and
/// LOD-selecting 60k renderers is far too high. Merging them into combined meshes instead would copy
/// every instance's vertices and cost hundreds of MB. Here meshes stay shared (memory = the unique source
/// meshes only), and instances are grouped into spatial cells:
///   * cells are frustum-culled per camera (two levels: 64 m sectors, then cells),
///   * each cell picks LOD0 / LOD1 / second-to-last LOD / last LOD (or is culled) from its distance, using the
///     switch distances baked from the source LODGroups (scaled by QualitySettings.lodBias) or size rules,
///     so small plants disappear early and cliffs stay visible far away,
///   * all visible instances of the same mesh + submesh + material go out in one instanced draw,
///   * only cells inside the shadow distance cast shadows.
///
/// Draws are issued from RenderPipelineManager.beginCameraRendering, so the Scene view and edit mode
/// show the scenery too. Colliders are not part of this: they live on collider-only GameObjects.
/// </summary>
[ExecuteAlways]
[DisallowMultipleComponent]
public class InstancedSceneryRenderer : MonoBehaviour
{
    public InstancedSceneryData data;

    /// <summary>
    /// Device-wide multiplier on every renderer's view distances. AdaptivePerformanceController sets it from
    /// its quality tier (the same viewDistanceScale it gives MobileEnvironmentOptimizer).
    /// </summary>
    public static float GlobalDistanceScale = 1f;

    [Header("LOD distances (multiples of an object's size, in metres)")]
    [Tooltip("Global distance multiplier. Lower = cheaper (things switch LOD and vanish sooner).")]
    [Range(0.25f, 3f)] public float distanceScale = 1f;
    public float lod0PerMetre = 1.2f;
    public float lod1PerMetre = 3.5f;
    public float cullPerMetre = 25f;
    public float minLod0Distance = 7f;
    public float minLod1Distance = 16f;
    public float minCullDistance = 26f;
    [Tooltip("LOD0 is never used beyond this, however big the object (cliffs are 20k+ triangles at LOD0).")]
    public float maxLod0Distance = 25f;
    [Tooltip("LOD1 is never used beyond this.")]
    public float maxLod1Distance = 80f;
    [Tooltip("Nothing is drawn beyond the end of linear fog (it would be pure fog colour).")]
    public bool cullBeyondFog = true;
    [Tooltip("Use the LOD switch distances baked from the source LODGroups (scaled by QualitySettings.lodBias, like GameObject LODs); the size rules above then only cap them.")]
    public bool useSourceLodDistances = true;

    [Header("Shadows")]
    [Tooltip("Cells closer than this cast shadows (if their objects do). Matches the URP shadow distance plus a margin.")]
    public float shadowCasterDistance = 32f;
    [Tooltip("Objects smaller than this never cast shadows.")]
    public float minShadowCasterSize = 2f;

    [Header("Rendering")]
    public int layer = 0;
    public bool drawInSceneView = true;

    [Header("Smooth LOD changes (main camera, Play mode)")]
    [Tooltip("When a cell changes LOD, appears or disappears, its old and new looks are dithered into each other over a short time instead of popping. " +
             "Needs a shader with the _LOD_DISSOLVE keyword (Jannah/Environment/Rainforest Mobile); other materials switch instantly as before.")]
    public bool crossFade = false;
    [Range(0.1f, 2f)] public float crossFadeSeconds = 0.65f;
    [Tooltip("A cell only changes LOD once it is this fraction past the switch distance, so it does not flicker back and forth on the line.")]
    [Range(0f, 0.25f)] public float lodHysteresis = 0.08f;

    // Stats of the last game-camera frame (read-only, for profiling overlays).
    [NonSerialized] public int statDraws, statInstances, statCells;
    [NonSerialized] public long statTriangles;
    [NonSerialized] public float statCpuMs;
    private readonly System.Diagnostics.Stopwatch timer = new System.Diagnostics.Stopwatch();

    private Matrix4x4[] matrices;
    private Batch[] batches;
    private readonly Plane[] planes = new Plane[6];
    private bool ready;

    private class Batch
    {
        public Mesh mesh;
        public int submesh;
        public Material material;
        public bool canCastShadows;
        public int triangles;
        public Matrix4x4[] lit = new Matrix4x4[64];
        public Matrix4x4[] shadowed = new Matrix4x4[64];
        public int litCount, shadowedCount;
        public Bounds litBounds, shadowedBounds;

        // Cross-fade: a copy of the material with _LOD_DISSOLVE on (null = the shader cannot dissolve), and one
        // instance list per (shadows, in/out, fade level) bucket, allocated on first use.
        public Material fadeMaterial;
        public Matrix4x4[][] fadeBuf;
        public int[] fadeCount;
        public Bounds[] fadeBounds;
        public bool fadeUsed;
    }

    private const int FadeLevels = 8;
    private const int FadeBuckets = 2 * 2 * FadeLevels; // [shadows][in/out][level]
    private MaterialPropertyBlock[] fadeProps;
    private readonly Dictionary<Material, Material> fadeMaterials = new Dictionary<Material, Material>();
    private readonly List<Batch> fadeTouched = new List<Batch>();
    // Per-cell state for the main camera: the LOD slot shown, the one fading out, when the fade began, last update frame.
    private sbyte[] cellSlot, cellPrevSlot;
    private float[] cellFadeStart;
    private int[] cellSeenFrame;
    private int stateFrame = -1;

    /// <summary>While true nothing is drawn; the decoded data stays loaded, so resuming costs nothing.</summary>
    public bool Suspended { get; set; }

    private void OnEnable()
    {
        Load();
        RenderPipelineManager.beginCameraRendering += OnBeginCamera;
    }

    private void OnDisable()
    {
        RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
        ready = false;
        foreach (var m in fadeMaterials.Values)
        {
            if (m == null) continue;
            if (Application.isPlaying) Destroy(m); else DestroyImmediate(m);
        }
        fadeMaterials.Clear();
    }

    private Material FadeMaterialFor(Material m)
    {
        if (m == null || m.shader == null) return null;
        if (fadeMaterials.TryGetValue(m, out var f)) return f;
        var kw = m.shader.keywordSpace.FindKeyword("_LOD_DISSOLVE"); // (the LocalKeyword constructor logs an error when it is missing)
        if (kw.isValid)
        {
            f = new Material(m) { name = m.name + " (LOD dissolve)", hideFlags = HideFlags.DontSave, enableInstancing = true };
            f.EnableKeyword(kw);
        }
        fadeMaterials[m] = f;
        return f;
    }

    private void OnValidate()
    {
        if (isActiveAndEnabled) Load();
    }

    public void Load()
    {
        ready = false;
        if (data == null || data.batches == null || data.cells == null) return;
        matrices = data.DecodeMatrices();
        batches = new Batch[data.batches.Length];
        for (int i = 0; i < batches.Length; i++)
        {
            var src = data.batches[i];
            var b = new Batch { mesh = src.mesh, submesh = src.submesh, material = src.material, canCastShadows = src.castShadows };
            if (b.mesh != null && b.submesh < b.mesh.subMeshCount) b.triangles = (int)(b.mesh.GetIndexCount(b.submesh) / 3);
            if (b.material != null && !b.material.enableInstancing) b.material.enableInstancing = true;
            if (crossFade) b.fadeMaterial = FadeMaterialFor(b.material);
            batches[i] = b;
        }
        int n = data.cells.Length;
        cellSlot = new sbyte[n]; cellPrevSlot = new sbyte[n]; cellFadeStart = new float[n]; cellSeenFrame = new int[n];
        for (int c = 0; c < n; c++) { cellSlot[c] = -1; cellPrevSlot[c] = -1; cellFadeStart[c] = -1000f; cellSeenFrame[c] = -10; }
        stateFrame = -1;
        if (fadeProps == null)
        {
            fadeProps = new MaterialPropertyBlock[2 * FadeLevels];
            int id = Shader.PropertyToID("_LodDissolve");
            for (int dir = 0; dir < 2; dir++)
            for (int l = 0; l < FadeLevels; l++)
            {
                float t = (l + 0.5f) / FadeLevels;
                var p = new MaterialPropertyBlock();
                p.SetFloat(id, dir == 0 ? t : -t); // 0 = fading in (shows where dither < t), 1 = fading out (the rest)
                fadeProps[dir * FadeLevels + l] = p;
            }
        }
        ready = matrices != null;
    }

    private void OnBeginCamera(ScriptableRenderContext context, Camera cam)
    {
        if (!ready || Suspended || cam == null) return;
        // Reflection cameras are kept so baked reflection probes capture the scenery.
        if (cam.cameraType == CameraType.Preview) return;
        if (cam.cameraType == CameraType.SceneView && !drawInSceneView) return;
        if ((cam.cullingMask & (1 << layer)) == 0) return;

        timer.Restart();
        GeometryUtility.CalculateFrustumPlanes(cam, planes);
        Vector3 eye = cam.transform.position;
        BeginFrame(cam.fieldOfView, cam.farClipPlane, QualitySettings.lodBias);
        float shadowDistSq = shadowCasterDistance * shadowCasterDistance;

        for (int i = 0; i < batches.Length; i++) { batches[i].litCount = 0; batches[i].shadowedCount = 0; }
        int cellsDrawn = 0;

        // Cross-fade only for the main game camera in Play mode; its per-cell state is updated once per frame.
        bool fade = crossFade && Application.isPlaying && cam.cameraType == CameraType.Game && cam == Camera.main && cellSlot != null;
        int frame = Time.frameCount;
        bool updateState = fade && stateFrame != frame;
        if (updateState) stateFrame = frame;
        float now = Time.unscaledTime;

        var sectors = data.sectors;
        var cells = data.cells;
        var ranges = data.ranges;
        for (int s = 0; s < sectors.Length; s++)
        {
            var sec = sectors[s];
            float sd = sec.bounds.SqrDistance(eye);
            float maxCull = CullDistance(sec.maxSize);
            if (sd > maxCull * maxCull) continue;
            // Sectors behind the camera still update their cells' state (cheap), so turning round shows no fades.
            bool secVisible = GeometryUtility.TestPlanesAABB(planes, sec.bounds);
            if (!secVisible && !updateState) continue;

            for (int c = sec.firstCell, cEnd = sec.firstCell + sec.cellCount; c < cEnd; c++)
            {
                var cell = cells[c];
                // Like Unity's LODGroups: distance to the object's (cell's) centre, not its nearest corner.
                float d2 = (cell.bounds.center - eye).sqrMagnitude;
                float dist = Mathf.Sqrt(d2);
                float size = cell.size;
                int slot = SelectSlot(cell, dist);
                int prev = -1;
                int level = -1;
                if (fade)
                {
                    if (updateState)
                    {
                        int shown = cellSlot[c];
                        int seen = cellSeenFrame[c];
                        if (seen != frame - 1 && seen != frame)
                        {
                            // Not tracked last frame (out of range, or just started): take the right look at once.
                            cellSlot[c] = (sbyte)slot; cellPrevSlot[c] = -1; cellFadeStart[c] = -1000f;
                        }
                        else if (slot != shown)
                        {
                            bool coarser = Rank(slot) > Rank(shown);
                            int confirm = SelectSlot(cell, dist * (coarser ? 1f - lodHysteresis : 1f + lodHysteresis));
                            if (coarser ? Rank(confirm) > Rank(shown) : Rank(confirm) < Rank(shown))
                            {
                                cellPrevSlot[c] = (sbyte)shown; cellSlot[c] = (sbyte)slot; cellFadeStart[c] = now;
                            }
                        }
                        cellSeenFrame[c] = frame;
                    }
                    slot = cellSlot[c];
                    float t = (now - cellFadeStart[c]) / crossFadeSeconds;
                    if (t < 1f)
                    {
                        level = Mathf.Clamp((int)(t * FadeLevels), 0, FadeLevels - 1);
                        prev = cellPrevSlot[c];
                    }
                }
                if (!secVisible) continue;
                if (slot < 0 && prev < 0) continue;
                if (!GeometryUtility.TestPlanesAABB(planes, cell.bounds)) continue;
                bool castHere = d2 < shadowDistSq && size >= minShadowCasterSize;
                cellsDrawn++;

                if (level < 0)
                {
                    if (slot >= 0) AppendSlot(cell, slot, castHere, -1, -1);
                }
                else
                {
                    if (slot >= 0) AppendSlot(cell, slot, castHere, 0, level);  // fading in
                    if (prev >= 0) AppendSlot(cell, prev, castHere, 1, level);  // fading out
                }
            }
        }

        int draws = 0, inst = 0; long tris = 0;
        foreach (var b in fadeTouched)
        {
            for (int k = 0; k < FadeBuckets; k++)
            {
                int n = b.fadeCount[k];
                if (n == 0) continue;
                bool shadowed = k >= 2 * FadeLevels;
                Submit(cam, b.fadeMaterial, b, b.fadeBuf[k], n, b.fadeBounds[k], shadowed ? ShadowCastingMode.On : ShadowCastingMode.Off, fadeProps[k % (2 * FadeLevels)]);
                draws++; inst += n; tris += (long)n * b.triangles;
                b.fadeCount[k] = 0;
            }
            b.fadeUsed = false;
        }
        fadeTouched.Clear();
        for (int i = 0; i < batches.Length; i++)
        {
            var b = batches[i];
            if (b.litCount > 0)
            {
                Submit(cam, b.material, b, b.lit, b.litCount, b.litBounds, ShadowCastingMode.Off, null);
                draws++; inst += b.litCount; tris += (long)b.litCount * b.triangles;
            }
            if (b.shadowedCount > 0)
            {
                Submit(cam, b.material, b, b.shadowed, b.shadowedCount, b.shadowedBounds, ShadowCastingMode.On, null);
                draws++; inst += b.shadowedCount; tris += (long)b.shadowedCount * b.triangles;
            }
        }

        if (cam.cameraType == CameraType.Game)
        {
            statDraws = draws; statInstances = inst; statTriangles = tris; statCells = cellsDrawn;
            statCpuMs = (float)timer.Elapsed.TotalMilliseconds;
        }
    }

    // Per-frame distance factors (set by BeginFrame).
    private float maxCullThisFrame = 1000f, frameScale = 1f, frameSourceScale = 1f, frameL0Max, frameL1Max;

    /// <summary>Prepares the per-camera distance factors used by <see cref="SelectSlot"/>.</summary>
    public void BeginFrame(float fieldOfView, float farClip, float lodBias)
    {
        float fovScale = Mathf.Max(0.2f, Mathf.Tan(fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Tan(30f * Mathf.Deg2Rad));
        float userScale = distanceScale * GlobalDistanceScale;
        frameScale = userScale / fovScale;
        frameSourceScale = lodBias * userScale / fovScale;
        frameL0Max = maxLod0Distance * userScale;
        frameL1Max = maxLod1Distance * userScale;
        maxCullThisFrame = farClip;
        if (cullBeyondFog && RenderSettings.fog && RenderSettings.fogMode == FogMode.Linear)
            maxCullThisFrame = Mathf.Min(maxCullThisFrame, RenderSettings.fogEndDistance);
    }

    private float CullDistance(float size) => Mathf.Min(maxCullThisFrame, Mathf.Max(minCullDistance, size * cullPerMetre) * frameScale);

    /// <summary>0 = LOD0, 1 = LOD1, 2 = second-to-last LOD, 3 = far (last / simplified), -1 = culled.</summary>
    public int SelectSlot(in InstancedSceneryData.Cell cell, float distance)
    {
        float size = cell.size;
        float cull = CullDistance(size);
        if (useSourceLodDistances && cell.cullDist > 0f) cull = Mathf.Min(cull, cell.cullDist * frameSourceScale);
        if (distance > cull) return -1;

        float l0 = useSourceLodDistances && cell.lod0Dist > 0f
            ? cell.lod0Dist * frameSourceScale
            : Mathf.Max(minLod0Distance, size * lod0PerMetre) * frameScale;
        float l1 = useSourceLodDistances && cell.lod1Dist > 0f
            ? cell.lod1Dist * frameSourceScale
            : Mathf.Max(minLod1Distance, size * lod1PerMetre) * frameScale;
        l0 = Mathf.Min(l0, frameL0Max);
        l1 = Mathf.Max(l0, Mathf.Min(l1, frameL1Max));
        // Slot 2 (e.g. a tree's lightest mesh LOD before its billboard) only exists when the source knew it.
        float l2 = useSourceLodDistances && cell.lod2Dist > 0f ? Mathf.Max(l1, cell.lod2Dist * frameSourceScale) : l1;
        return distance < l0 ? 0 : distance < l1 ? 1 : distance < l2 ? 2 : 3;
    }

    /// <summary>Culled (-1) counts as the coarsest look.</summary>
    private static int Rank(int slot) => slot < 0 ? 4 : slot;

    /// <summary>Queues one LOD slot of a cell. dir -1 = drawn normally, 0 = fading in, 1 = fading out (at fade level).</summary>
    private void AppendSlot(in InstancedSceneryData.Cell cell, int slot, bool castHere, int dir, int level)
    {
        var ranges = data.ranges;
        for (int r = cell.First(slot), rEnd = r + cell.Count(slot); r < rEnd; r++)
        {
            var rg = ranges[r];
            var b = batches[rg.batch];
            if (b.mesh == null || b.material == null) continue;
            bool cast = castHere && b.canCastShadows;
            if (dir >= 0 && b.fadeMaterial != null)
            {
                if (!b.fadeUsed)
                {
                    if (b.fadeBuf == null)
                    {
                        b.fadeBuf = new Matrix4x4[FadeBuckets][];
                        for (int k = 0; k < FadeBuckets; k++) b.fadeBuf[k] = new Matrix4x4[16];
                        b.fadeCount = new int[FadeBuckets];
                        b.fadeBounds = new Bounds[FadeBuckets];
                    }
                    b.fadeUsed = true;
                    fadeTouched.Add(b);
                }
                int k2 = (cast ? 2 * FadeLevels : 0) + dir * FadeLevels + level;
                Append(ref b.fadeBuf[k2], ref b.fadeCount[k2], ref b.fadeBounds[k2], rg, cell.bounds);
                continue;
            }
            if (dir == 1) continue; // can't dissolve: the old look just goes (as before)
            if (cast) Append(ref b.shadowed, ref b.shadowedCount, ref b.shadowedBounds, rg, cell.bounds);
            else Append(ref b.lit, ref b.litCount, ref b.litBounds, rg, cell.bounds);
        }
    }

    private void Append(ref Matrix4x4[] buf, ref int n, ref Bounds bounds, InstancedSceneryData.Range rg, Bounds cellBounds)
    {
        int need = n + rg.count;
        if (need > buf.Length)
        {
            int len = buf.Length;
            while (len < need) len *= 2;
            Array.Resize(ref buf, len);
        }
        Array.Copy(matrices, rg.start, buf, n, rg.count);
        if (n == 0) bounds = cellBounds; else bounds.Encapsulate(cellBounds);
        n = need;
    }

    private void Submit(Camera cam, Material material, Batch b, Matrix4x4[] buf, int count, Bounds bounds, ShadowCastingMode shadows, MaterialPropertyBlock props)
    {
        var rp = new RenderParams(material)
        {
            matProps = props,
            camera = cam,
            layer = layer,
            worldBounds = bounds,
            shadowCastingMode = shadows,
            receiveShadows = true,
            lightProbeUsage = LightProbeUsage.Off,
            reflectionProbeUsage = ReflectionProbeUsage.BlendProbes,
            motionVectorMode = MotionVectorGenerationMode.Camera,
        };
        Graphics.RenderMeshInstanced(rp, b.mesh, b.submesh, buf, count);
    }
}
