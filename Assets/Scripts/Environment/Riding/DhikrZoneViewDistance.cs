using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Lets the main camera see further while this object is active. The garden's far plane is kept short for
/// phones (MobileEnvironmentOptimizer), but Dhikr Zone 2 is an open sky: its islands span ~180 m and its cloud
/// horizon stands ~1 km away.
///
/// It also hides the garden's Skyline Mountains there: that ring is ~12 km wide, so it would poke out above the
/// zone's clouds.
///
/// Sits on the zone's root, which is active while the player is flying to it or on it. The first leg of that
/// flight is still in the garden, so nothing changes until the camera is above the zone's cloud layer
/// (<see cref="OverheadZoneClouds"/>). Everything is swapped
/// per camera render and put back afterwards, so the optimizer's own far plane is never disturbed.
/// </summary>
[DisallowMultipleComponent]
public class DhikrZoneViewDistance : MonoBehaviour
{
    [Tooltip("The main camera's far plane while this zone is showing (metres). Never shortens the camera's own.")]
    public float farClip = 2000f;

    [Tooltip("Only cameras closer than this to the zone's centre are affected (metres).")]
    public float range = 1500f;

    private const string SkylineName = "Skyline Mountains";

    private Camera _camera;
    private OverheadZoneClouds _clouds;
    private float _savedFar;
    private Renderer[] _skyline;

    private void OnEnable()
    {
        _clouds = GetComponent<OverheadZoneClouds>();
        GameObject skyline = GameObject.Find(SkylineName);
        _skyline = skyline != null ? skyline.GetComponentsInChildren<Renderer>(true) : new Renderer[0];
        RenderPipelineManager.beginCameraRendering += OnBeginCamera;
        RenderPipelineManager.endCameraRendering += OnEndCamera;
    }

    private void OnDisable()
    {
        RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
        RenderPipelineManager.endCameraRendering -= OnEndCamera;
        Restore();
    }

    private void OnBeginCamera(ScriptableRenderContext context, Camera cam)
    {
        if (_camera != null || cam.cameraType != CameraType.Game || !cam.CompareTag("MainCamera")) return;
        if (_clouds != null && !_clouds.IsAbove) return; // still down in the garden, under the zone's clouds
        if ((cam.transform.position - transform.position).sqrMagnitude > range * range) return;
        _camera = cam;
        _savedFar = cam.farClipPlane;
        cam.farClipPlane = Mathf.Max(_savedFar, farClip);
        ShowSkyline(false);
    }

    private void OnEndCamera(ScriptableRenderContext context, Camera cam)
    {
        if (cam == _camera) Restore();
    }

    private void Restore()
    {
        if (_camera == null) return;
        _camera.farClipPlane = _savedFar;
        _camera = null;
        ShowSkyline(true);
    }

    private void ShowSkyline(bool show)
    {
        foreach (Renderer r in _skyline)
            if (r != null) r.forceRenderingOff = !show;
    }
}
