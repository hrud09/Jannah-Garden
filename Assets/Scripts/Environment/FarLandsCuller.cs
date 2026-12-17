using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// View culling for the Far Lands (the hills, mountains and tree sprites around the map).
///
/// The Far Lands lie far beyond the mobile camera's far plane (170 m) and are drawn there by their shaders,
/// so Unity's own culling cannot judge them: their renderers carry bounds that always pass it. This
/// component does the culling instead. The ring is split into angular sectors (built by
/// JannahGardenFarLands), and before each camera renders, a sector is enabled only if its real bounds touch
/// that camera's view frustum stretched out to <see cref="cullDistance"/>. Typically 3-4 of the 8 sectors
/// are drawn. Orthographic cameras (the minimap) never draw the Far Lands.
///
/// Play mode / player only; cost: a few dozen plane tests per camera per frame, no allocations.
/// </summary>
[DisallowMultipleComponent]
public class FarLandsCuller : MonoBehaviour
{
    [Tooltip("Sector renderers (ground and forest), filled by the Far Lands builder.")]
    public Renderer[] renderers = new Renderer[0];

    [Tooltip("Real world-space bounds of each renderer (its mesh bounds are enlarged so Unity never culls it).")]
    public Bounds[] worldBounds = new Bounds[0];

    [Tooltip("How far the view frustum reaches for this test (beyond the most distant Far Lands vertex).")]
    public float cullDistance = 6000f;

    [Tooltip("Extra vertical field of view (degrees) for the test, so sectors never pop at the screen edges.")]
    public float fovMargin = 6f;

    private readonly Plane[] planes = new Plane[6];

    private void OnEnable()
    {
        RenderPipelineManager.beginCameraRendering += OnBeginCamera;
    }

    private void OnDisable()
    {
        RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
        SetAll(true);
    }

    private void OnBeginCamera(ScriptableRenderContext context, Camera cam)
    {
        if (cam.orthographic) { SetAll(false); return; }

        // The camera's view with the far plane pushed out, a little wider than the screen (covers an
        // aspect that is out of step with the render target for a frame, e.g. on a resize).
        float n = cam.nearClipPlane, f = Mathf.Max(cullDistance, cam.farClipPlane);
        float aspect = Mathf.Max(cam.aspect, (float)cam.pixelWidth / Mathf.Max(1, cam.pixelHeight));
        var proj = Matrix4x4.Perspective(Mathf.Min(cam.fieldOfView + fovMargin, 170f), aspect * 1.1f, n, f);
        GeometryUtility.CalculateFrustumPlanes(proj * cam.worldToCameraMatrix, planes);

        int count = Mathf.Min(renderers.Length, worldBounds.Length);
        for (int i = 0; i < count; i++)
        {
            var r = renderers[i];
            if (r == null) continue;
            bool visible = GeometryUtility.TestPlanesAABB(planes, worldBounds[i]);
            if (r.enabled != visible) r.enabled = visible;
        }
    }

    private void SetAll(bool on)
    {
        foreach (var r in renderers)
            if (r != null && r.enabled != on) r.enabled = on;
    }
}
