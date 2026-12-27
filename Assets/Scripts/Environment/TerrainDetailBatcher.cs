using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Draws a terrain's grass and flowers with one instanced draw per plant type.
///
/// Unity draws every 6 m patch of every plant type on its own, which came to about 300 of the garden's 470 draw calls
/// for only a few thousand plants. This asks the terrain for the very same plants (position, size, turn), merges the
/// patches in view and draws them together. Distance and density still come from the terrain, so the automatic graphics
/// levels work as before. The plants cast no shadows: at their size that was cost without a visible gain.
///
/// While enabled it switches the terrain's own drawing off. Play mode only, so painting in the editor is unaffected.
/// </summary>
[RequireComponent(typeof(Terrain))]
[DisallowMultipleComponent]
public class TerrainDetailBatcher : MonoBehaviour
{
    private const int MaxPerDraw = 1023;
    private const float DensityStep = 0.001f;

    private class Kind
    {
        public Mesh mesh;
        public Material material;
        public Matrix4x4[][] patches;
        public Matrix4x4[] buffer = new Matrix4x4[64];
        public int count;
        public Bounds bounds;
    }

    private struct Patch
    {
        public Bounds bounds;
        public bool any, dirty;
    }

    private static readonly List<TerrainDetailBatcher> Active = new List<TerrainDetailBatcher>();

    private readonly Plane[] planes = new Plane[6];
    private Terrain terrain;
    private TerrainData data;
    private Kind[] kinds;
    private Patch[] patches;
    private int across;
    private float density;
    private bool anyDirty, ownDrawing;

    /// <summary>Draw calls and plants submitted for the last main-camera frame.</summary>
    public int LastDraws { get; private set; }
    public int LastPlants { get; private set; }

    /// <summary>Call after changing a terrain's detail layers (rectangle in detail cells).</summary>
    public static void DetailsChanged(Terrain changed, RectInt cells)
    {
        foreach (TerrainDetailBatcher b in Active)
        {
            if (b.terrain != changed || b.patches == null || b.data != changed.terrainData) continue;
            int per = b.data.detailResolutionPerPatch;
            for (int y = Mathf.Max(0, cells.yMin / per); y <= Mathf.Min(b.across - 1, (cells.yMax - 1) / per); y++)
                for (int x = Mathf.Max(0, cells.xMin / per); x <= Mathf.Min(b.across - 1, (cells.xMax - 1) / per); x++)
                    b.patches[y * b.across + x].dirty = true;
            b.anyDirty = true;
        }
    }

    private void OnEnable()
    {
        terrain = GetComponent<Terrain>();
        if (terrain.terrainData == null || terrain.terrainData.treeInstanceCount > 0 || !SystemInfo.supportsInstancing)
        {
            // Trees share the terrain's drawing switch, so they have to stay with the terrain.
            enabled = false;
            return;
        }
        ownDrawing = terrain.drawTreesAndFoliage;
        terrain.drawTreesAndFoliage = false;
        Active.Add(this);
        RenderPipelineManager.beginCameraRendering += OnBeginCamera;
    }

    private void OnDisable()
    {
        RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
        if (!Active.Remove(this)) return;
        if (terrain != null) terrain.drawTreesAndFoliage = ownDrawing;
        kinds = null;
        patches = null;
        data = null;
    }

    private void Rebuild()
    {
        data = terrain.terrainData;
        density = terrain.detailObjectDensity;
        across = data.detailPatchCount;
        DetailPrototype[] prototypes = data.detailPrototypes;
        kinds = new Kind[prototypes.Length];
        for (int k = 0; k < kinds.Length; k++)
        {
            GameObject prefab = prototypes[k].prototype;
            MeshFilter filter = prefab != null ? prefab.GetComponentInChildren<MeshFilter>() : null;
            MeshRenderer renderer = filter != null ? filter.GetComponent<MeshRenderer>() : null;
            kinds[k] = new Kind
            {
                mesh = filter != null ? filter.sharedMesh : null,
                material = renderer != null ? renderer.sharedMaterial : null,
                patches = new Matrix4x4[across * across][],
            };
        }
        patches = new Patch[across * across];
        for (int i = 0; i < patches.Length; i++) ReadPatch(i);
        anyDirty = false;
    }

    private void ReadPatch(int index)
    {
        Vector3 origin = terrain.transform.position;
        var patch = new Patch();
        for (int k = 0; k < kinds.Length; k++)
        {
            Kind kind = kinds[k];
            kind.patches[index] = null;
            if (kind.mesh == null || kind.material == null) continue;
            DetailInstanceTransform[] plants = data.ComputeDetailInstanceTransforms(index % across, index / across, k, density, out Bounds _);
            if (plants.Length == 0) continue;

            Bounds shape = kind.mesh.bounds;
            float reach = shape.extents.magnitude + shape.center.magnitude;
            var list = new Matrix4x4[plants.Length];
            for (int i = 0; i < plants.Length; i++)
            {
                DetailInstanceTransform p = plants[i];
                var at = new Vector3(p.posX, p.posY, p.posZ) + origin;
                list[i] = Matrix4x4.TRS(at, Quaternion.AngleAxis(p.rotationY * Mathf.Rad2Deg, Vector3.up), new Vector3(p.scaleXZ, p.scaleY, p.scaleXZ));
                var around = new Bounds(at, Vector3.one * (2f * reach * Mathf.Max(p.scaleXZ, p.scaleY)));
                if (patch.any) patch.bounds.Encapsulate(around);
                else patch.bounds = around;
                patch.any = true;
            }
            kind.patches[index] = list;
        }
        patches[index] = patch;
    }

    private void OnBeginCamera(ScriptableRenderContext context, Camera cam)
    {
        // The ground is hidden during a Dhikr zone visit: the grass goes with it. The minimap never needs it.
        if (terrain == null || !terrain.drawHeightmap || cam.orthographic) return;
        if (cam.cameraType != CameraType.Game && cam.cameraType != CameraType.SceneView) return;
        if ((cam.cullingMask & (1 << gameObject.layer)) == 0) return;

        if (kinds == null || data != terrain.terrainData || Mathf.Abs(density - terrain.detailObjectDensity) > DensityStep) Rebuild();
        if (anyDirty)
        {
            for (int i = 0; i < patches.Length; i++) if (patches[i].dirty) ReadPatch(i);
            anyDirty = false;
        }

        float reach = terrain.detailObjectDistance, reachSq = reach * reach;
        Vector3 eye = cam.transform.position;
        GeometryUtility.CalculateFrustumPlanes(cam, planes);
        foreach (Kind kind in kinds) kind.count = 0;

        for (int i = 0; i < patches.Length; i++)
        {
            if (!patches[i].any || patches[i].bounds.SqrDistance(eye) > reachSq) continue;
            Bounds b = patches[i].bounds;
            if (!GeometryUtility.TestPlanesAABB(planes, b)) continue;
            foreach (Kind kind in kinds)
            {
                Matrix4x4[] from = kind.patches[i];
                if (from == null) continue;
                int need = kind.count + from.Length;
                if (need > kind.buffer.Length) System.Array.Resize(ref kind.buffer, Mathf.NextPowerOfTwo(need));
                System.Array.Copy(from, 0, kind.buffer, kind.count, from.Length);
                if (kind.count == 0) kind.bounds = b;
                else kind.bounds.Encapsulate(b);
                kind.count = need;
            }
        }

        int draws = 0, plantsDrawn = 0;
        foreach (Kind kind in kinds)
        {
            if (kind.count == 0) continue;
            var rp = new RenderParams(kind.material)
            {
                camera = cam,
                layer = gameObject.layer,
                worldBounds = kind.bounds,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = true,
                lightProbeUsage = LightProbeUsage.Off,
            };
            for (int start = 0; start < kind.count; start += MaxPerDraw)
            {
                Graphics.RenderMeshInstanced(rp, kind.mesh, 0, kind.buffer, Mathf.Min(MaxPerDraw, kind.count - start), start);
                draws++;
            }
            plantsDrawn += kind.count;
        }
        if (cam.cameraType == CameraType.Game) { LastDraws = draws; LastPlants = plantsDrawn; }
    }
}
