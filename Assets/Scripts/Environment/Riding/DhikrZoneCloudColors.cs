using UnityEngine;

/// <summary>
/// All the cloud colours of one Dhikr zone, set here on the zone's root: its cloud objects, its cloud floor, and
/// the clouds painted on the skybox while the player is flying to the zone or on it.
///
/// Cloud objects: the colours are written to the zone's own materials in the editor, so they cost nothing at
/// runtime. Change them here, not on the materials. Zones must not share these materials.
///
/// Skybox: the colours fade in with the camera's height as it climbs from the garden to the zone's cloud layer
/// (<see cref="OverheadZoneClouds"/>) and fade out on the way home. Between two zones they change at the bottom of
/// that layer, where the haze hides the sky.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(OverheadZoneClouds))]
public class DhikrZoneCloudColors : MonoBehaviour
{
    [Header("Surrounding clouds (cloud sea, horizon, towers)")]
    [ColorUsage(false)] public Color cloudsLit = Color.white;
    [ColorUsage(false)] public Color cloudsShadow = new Color(0.72f, 0.77f, 0.86f);

    [Header("Clouds close to the islands")]
    [ColorUsage(false)] public Color nearLit = Color.white;
    [ColorUsage(false)] public Color nearShadow = new Color(0.72f, 0.77f, 0.86f);

    [Header("Cloud floor")]
    [ColorUsage(false)] public Color floorColor = new Color(0.86f, 0.9f, 0.97f);

    [Header("Skybox clouds")]
    [Tooltip("Colour of the thick, bright parts of the skybox's clouds.")]
    [ColorUsage(false)] public Color skyLit = Color.white;

    [Tooltip("Colour of the thin, dim parts of the skybox's clouds.")]
    [ColorUsage(false)] public Color skyShadow = new Color(0.7f, 0.75f, 0.9f);

    [Tooltip("0 keeps the garden's own sky clouds, 1 uses the colours above fully.")]
    [Range(0f, 1f)] public float skyStrength = 1f;

    [Tooltip("The colours fade in over this climb, ending where the cloud layer's haze begins (metres).")]
    [Min(1f)] public float skyFadeHeight = 60f;

    [Header("This zone's own materials")]
    public Material cloudsMaterial;
    public Material nearMaterial;
    public Material floorMaterial;

    [Tooltip("Baked cloud sea: takes the surrounding clouds' colours, and the cloud floor's in its creases.")]
    public Material seaMaterial;
    [Tooltip("Baked clouds on the horizon: take the surrounding clouds' colours.")]
    public Material farCardsMaterial;
    [Tooltip("Baked clouds round the islands: take the close clouds' colours.")]
    public Material nearCardsMaterial;

    [Tooltip("Material using Jannah/Environment/Skybox Cloud Tint. Its colours are replaced by the ones above.")]
    public Material skyMaterial;

    private static readonly int LightTint = Shader.PropertyToID("_LightTint");
    private static readonly int ShadowTint = Shader.PropertyToID("_ShadowTint");
    private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
    private static readonly int LitColor = Shader.PropertyToID("_LitColor");
    private static readonly int ShadeColor = Shader.PropertyToID("_ShadeColor");
    private static readonly int DeepColor = Shader.PropertyToID("_DeepColor");
    private static readonly int HorizonColor = Shader.PropertyToID("_HorizonColor");
    private static readonly int CloudLit = Shader.PropertyToID("_CloudLit");
    private static readonly int CloudShadow = Shader.PropertyToID("_CloudShadow");
    private static readonly int Blend = Shader.PropertyToID("_Blend");

    private static readonly string[] GardenLook =
    {
        "_Look", "_LookGlowStrength", "_LookZenith", "_LookSky", "_LookHorizon", "_LookCloudLit",
        "_LookCloudShadow", "_LookGlow", "_LookGlowDir",
    };

    // The zone whose sky is showing, and the garden's sky to put back after it.
    private static DhikrZoneCloudColors _owner;
    private static Material _gardenSky;

    private OverheadZoneClouds _clouds;
    private Material _sky;

#if UNITY_EDITOR
    private void OnValidate() => ApplyToMaterials();
#endif

    /// <summary>Writes the cloud object colours to this zone's materials.</summary>
    public void ApplyToMaterials()
    {
        Set(cloudsMaterial, LightTint, cloudsLit);
        Set(cloudsMaterial, ShadowTint, cloudsShadow);
        Set(nearMaterial, LightTint, nearLit);
        Set(nearMaterial, ShadowTint, nearShadow);
        Set(floorMaterial, BaseColor, floorColor);
        SetBaked(seaMaterial, cloudsLit, cloudsShadow);
        Set(seaMaterial, DeepColor, floorColor);
        SetBaked(farCardsMaterial, cloudsLit, cloudsShadow);
        SetBaked(nearCardsMaterial, nearLit, nearShadow);
    }

    private static void SetBaked(Material material, Color lit, Color shadow)
    {
        Set(material, LitColor, lit);
        Set(material, ShadeColor, shadow);
        Set(material, HorizonColor, Color.Lerp(shadow, lit, 0.7f)); // far off, light and shade melt together
    }

    private static void Set(Material material, int property, Color color)
    {
        if (material == null || material.GetColor(property) == color) return;
        material.SetColor(property, color);
#if UNITY_EDITOR
        UnityEditor.EditorUtility.SetDirty(material);
#endif
    }

    private void Awake() => _clouds = GetComponent<OverheadZoneClouds>();

    private void OnDisable() => Release();

    private void OnDestroy()
    {
        if (_sky != null) Destroy(_sky);
    }

    private void LateUpdate()
    {
        Camera cam = Camera.main;
        if (cam == null || skyMaterial == null) return;

        float top = _clouds.ClearBelow;
        float blend = skyStrength * Mathf.SmoothStep(0f, 1f,
            Mathf.InverseLerp(top - skyFadeHeight, top, cam.transform.position.y));
        if (blend <= 0f)
        {
            Release();
            return;
        }

        if (_owner != this)
        {
            if (_owner != null) _owner.Release();
            if (_sky == null) _sky = new Material(skyMaterial) { name = name + " Sky" };
            _gardenSky = RenderSettings.skybox;
            // The garden's own look has to be the starting point of the fade, or the sky jumps at the swap.
            if (_gardenSky != null && _gardenSky.shader == _sky.shader)
                foreach (string p in GardenLook)
                    if (p == "_Look" || p == "_LookGlowStrength") _sky.SetFloat(p, _gardenSky.GetFloat(p));
                    else _sky.SetVector(p, _gardenSky.GetVector(p));
            RenderSettings.skybox = _sky;
            _owner = this;
        }
        _sky.SetColor(CloudLit, skyLit);
        _sky.SetColor(CloudShadow, skyShadow);
        _sky.SetFloat(Blend, blend);
    }

    private void Release()
    {
        if (_owner != this) return;
        RenderSettings.skybox = _gardenSky;
        _gardenSky = null;
        _owner = null;
    }
}
