using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Runs the garden's look in the game: pearl-and-gold sky, warm light, soft haze, gentle glow, petals and birds.
///
/// The look itself is stored in the scene, so the editor shows it without pressing Play. Change it where you normally
/// would: Lighting window (sky, ambient, fog), the Directional Light, and the "Glow" volume. This component reads those
/// values on start and only decides how much of them to show:
///  - Dhikr zones have their own look, so it fades to the "Up high" values as the camera climbs.
///  - It follows the automatic graphics level (<see cref="AdaptivePerformanceController"/>): sky, light and haze are free
///    and always on, petals thin out, and the full-screen glow runs on High and Ultra only.
///
/// Ticking it off in Play mode compares the garden with how it looked before.
/// </summary>
[DefaultExecutionOrder(150)] // after DayNightCycle (sky, sun) and MobileEnvironmentOptimizer (fog)
[DisallowMultipleComponent]
public class JannahLook : MonoBehaviour
{
    public Light sun;
    public Volume glow;
    public Renderer petals;
    public Renderer birds;

    [Header("Up high, and in the Dhikr zones")]
    [ColorUsage(false)] public Color highSunColor = new Color(1f, 0.98f, 0.93f);
    [Min(0f)] public float highSunIntensity = 1.2f;
    [Range(0f, 1f)] public float highShadowStrength = 0.55f;

    [Header("Fade out on the way up (camera height, m)")]
    public float fadeFrom = 45f;
    public float fadeTo = 85f;

    [Header("Only for comparing: the garden's earlier sky")]
    public Material previousSky;

    // Indexed by GraphicsLevel.
    private static readonly float[] PetalAmount = { 1f, 0.8f, 0.55f, 0.3f, 0f };

    private static readonly int Amount = Shader.PropertyToID("_Amount");

    private bool applied, started;
    private float shown = -1f;
    private Camera cam;
    private UniversalAdditionalCameraData camData;
    private MaterialPropertyBlock block;

    // The garden's look, as stored in the scene.
    private Material sky;
    private Color sunColor, hazeColor;
    private float sunIntensity, shadowStrength, hazeStart, hazeEnd;
    private AmbientMode ambientMode;
    private bool haze;

    private void Awake()
    {
        // Before anything's Start: the optimizer pulls the fog in for the old, foggier garden.
        sky = RenderSettings.skybox;
        ambientMode = RenderSettings.ambientMode;
        haze = RenderSettings.fog;
        hazeColor = RenderSettings.fogColor;
        hazeStart = RenderSettings.fogStartDistance;
        hazeEnd = RenderSettings.fogEndDistance;
        if (sun == null) return;
        sunColor = sun.color;
        sunIntensity = sun.intensity;
        shadowStrength = sun.shadowStrength;
    }

    private void Start()
    {
        started = true;
        // The zones light themselves from the sky, so its light has to be worked out once in that mode.
        RenderSettings.ambientMode = AmbientMode.Skybox;
        DynamicGI.UpdateEnvironment();
        Apply();
    }

    private void OnEnable()
    {
        if (started) Apply();
    }

    private void OnDisable()
    {
        if (!applied) return;
        applied = false;
        AdaptivePerformanceController.LevelChanged -= OnLevelChanged;
        Show(0f);
        if (previousSky != null && RenderSettings.skybox == sky) RenderSettings.skybox = previousSky;
    }

    private void Apply()
    {
        if (applied) return;
        applied = true;
        if (previousSky != null && RenderSettings.skybox == previousSky) RenderSettings.skybox = sky;
        cam = Camera.main;
        camData = cam != null ? cam.GetComponent<UniversalAdditionalCameraData>() : null;
        AdaptivePerformanceController.LevelChanged += OnLevelChanged;
        shown = -1f;
        LateUpdate();
    }

    private void OnLevelChanged() => shown = -1f;

    private void LateUpdate()
    {
        if (!applied || cam == null) return;
        float amount = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(fadeFrom, fadeTo, cam.transform.position.y));
        if (Mathf.Approximately(amount, shown)) return; // on the ground this is all the component costs
        shown = amount;
        Show(amount);
    }

    private void Show(float amount)
    {
        int level = (int)AdaptivePerformanceController.CurrentLevel;
        bool here = amount > 0f;

        if (sun != null)
        {
            sun.color = Color.Lerp(highSunColor, sunColor, amount);
            sun.intensity = Mathf.Lerp(highSunIntensity, sunIntensity, amount);
            sun.shadowStrength = Mathf.Lerp(highShadowStrength, shadowStrength, amount);
        }

        // The garden uses three set colours, not the sky's own average: a blue sky turns marble and shade cold.
        RenderSettings.ambientMode = here ? ambientMode : AmbientMode.Skybox;

        RenderSettings.fog = here && haze;
        RenderSettings.fogColor = hazeColor;
        // Pushing the haze away clears it smoothly on the climb.
        float push = Mathf.Lerp(4000f, 0f, amount * amount);
        RenderSettings.fogStartDistance = hazeStart + push;
        RenderSettings.fogEndDistance = hazeEnd + push * 2f;

        bool post = here && glow != null && level <= (int)GraphicsLevel.High;
        if (glow != null) glow.weight = post ? amount : 0f;
        if (camData != null) camData.renderPostProcessing = post;

        if (petals != null)
        {
            petals.enabled = here && PetalAmount[level] > 0f;
            block ??= new MaterialPropertyBlock();
            block.SetFloat(Amount, PetalAmount[level] * amount);
            petals.SetPropertyBlock(block);
        }
        if (birds != null) birds.enabled = here && level < (int)GraphicsLevel.Lowest;
    }
}
