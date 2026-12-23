using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The cloud layer between Jannah Garden and a zone floating right above it. Sits on the zone's root, which is
/// active only while the player is flying to it, on it, or flying home.
///
/// Below the layer the garden shows as usual, with the islands overhead. Above it the garden is not drawn (it
/// would cost a phone a second environment) and the zone's own cloud floor closes the view below. The two are
/// swapped at the middle of the layer, behind a few metres of white haze, so it reads as flying through a cloud.
/// </summary>
[DisallowMultipleComponent]
public class OverheadZoneClouds : MonoBehaviour
{
    [Tooltip("Height of the middle of the cloud layer, relative to this zone's root (metres).")]
    public float layerHeight = -57f;

    [Tooltip("The haze starts this far above and below the middle of the layer (metres).")]
    public float hazeDepth = 13f;

    [Tooltip("Fully white within this distance of the middle, which hides the swap (metres).")]
    public float solidDepth = 3f;

    [Tooltip("Middle of the zone's islands, relative to this root (metres). Flights spiral round it.")]
    public Vector3 centreOffset;

    /// <summary>Middle of the zone's islands, in world space.</summary>
    public Vector3 Centre => transform.position + centreOffset;

    /// <summary>Height at which the haze below the layer has fully cleared.</summary>
    public float ClearBelow => LayerY - hazeDepth;

    public Color hazeColor = new Color(0.95f, 0.97f, 1f, 1f);

    [Tooltip("The zone's opaque floor of cloud. Shown only from above the layer.")]
    public Renderer cloudFloor;

    /// <summary>Lowest height hand-flown flight may reach while visiting: just above the haze.</summary>
    public float LowestFlight => LayerY + hazeDepth;

    /// <summary>True once the main camera is above the layer.</summary>
    public bool IsAbove { get; private set; }

    private float LayerY => transform.position.y + layerHeight;

    private readonly List<Renderer> _hidden = new List<Renderer>();
    private readonly List<(Terrain terrain, bool height, bool trees)> _terrains = new List<(Terrain, bool, bool)>();
    private readonly List<InstancedSceneryRenderer> _scenery = new List<InstancedSceneryRenderer>();
    private Canvas _hazeCanvas;
    private Image _haze;

    private void OnEnable()
    {
        // The garden is only hidden from Refresh on, so a zone switched on and straight off again (to look up its
        // landing spot) never touches what the zone being left has hidden.
        IsAbove = false;
        Apply();
    }

    private void OnDisable()
    {
        IsAbove = false;
        ShowGarden();
        if (_hazeCanvas != null) _hazeCanvas.enabled = false;
    }

    private void LateUpdate() => Refresh();

    /// <summary>Matches the haze, floor and garden to where the camera is now.</summary>
    public void Refresh()
    {
        Camera cam = Camera.main;
        if (cam == null) return;
        float offset = cam.transform.position.y - LayerY;
        if (offset > 0f != IsAbove)
        {
            IsAbove = offset > 0f;
            Apply();
        }
        SetHaze(1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(solidDepth, hazeDepth, Mathf.Abs(offset))));
    }

    private void Apply()
    {
        if (cloudFloor != null) cloudFloor.enabled = IsAbove;
        if (IsAbove) HideGarden();
        else ShowGarden();
    }

    private void HideGarden()
    {
        ShowGarden();
        GameObject garden = GameObject.Find("Environment");
        if (garden == null) return;
        foreach (Renderer r in garden.GetComponentsInChildren<Renderer>(true))
        {
            // The ridden animal comes along; anything already hidden stays someone else's business.
            if (r.forceRenderingOff || r.GetComponentInParent<GrazingAnimal>(true) is { canFly: true }) continue;
            r.forceRenderingOff = true;
            _hidden.Add(r);
        }
        foreach (Terrain t in garden.GetComponentsInChildren<Terrain>(true))
        {
            _terrains.Add((t, t.drawHeightmap, t.drawTreesAndFoliage));
            t.drawHeightmap = false;
            t.drawTreesAndFoliage = false;
        }
        foreach (InstancedSceneryRenderer s in garden.GetComponentsInChildren<InstancedSceneryRenderer>(true))
        {
            s.Suspended = true;
            _scenery.Add(s);
        }
    }

    private void ShowGarden()
    {
        foreach (Renderer r in _hidden) if (r != null) r.forceRenderingOff = false;
        foreach (var (terrain, height, trees) in _terrains)
        {
            if (terrain == null) continue;
            terrain.drawHeightmap = height;
            terrain.drawTreesAndFoliage = trees;
        }
        foreach (InstancedSceneryRenderer s in _scenery) if (s != null) s.Suspended = false;
        _hidden.Clear();
        _terrains.Clear();
        _scenery.Clear();
    }

    private void SetHaze(float alpha)
    {
        if (alpha <= 0.001f)
        {
            if (_hazeCanvas != null) _hazeCanvas.enabled = false;
            return;
        }
        if (_hazeCanvas == null)
        {
            var go = new GameObject("Cloud Haze", typeof(Canvas));
            go.transform.SetParent(transform, false);
            _hazeCanvas = go.GetComponent<Canvas>();
            _hazeCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _hazeCanvas.sortingOrder = -100; // under the HUD
            var image = new GameObject("Haze", typeof(Image));
            image.transform.SetParent(go.transform, false);
            _haze = image.GetComponent<Image>();
            _haze.raycastTarget = false;
            _haze.rectTransform.anchorMin = Vector2.zero;
            _haze.rectTransform.anchorMax = Vector2.one;
            _haze.rectTransform.offsetMin = _haze.rectTransform.offsetMax = Vector2.zero;
        }
        _hazeCanvas.enabled = true;
        Color c = hazeColor;
        c.a = alpha;
        _haze.color = c;
    }
}
