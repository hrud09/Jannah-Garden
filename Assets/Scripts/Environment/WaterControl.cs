using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

/// <summary>
/// One place in the Hierarchy to colour a garden's water: the river and pools (Jannah/Environment/Rainforest Water)
/// and the waterfalls (ToonScapes/URP/Waterfall). Changes show at once in the Scene and Game views.
///
/// The values live here, in the scene, and are written to the water materials. Edit this object, not the materials:
/// they are overwritten whenever the scene loads. Nothing runs per frame.
/// </summary>
[ExecuteAlways]
[DisallowMultipleComponent]
public class WaterControl : MonoBehaviour
{
    [Header("River and pools: colour")]
    [Tooltip("Water colour near the banks and over shallow ground.")]
    [ColorUsage(false)] public Color shallowColor = new Color(0.36f, 0.5f, 0.46f);
    [Tooltip("Water colour in the middle of the river and pools.")]
    [ColorUsage(false)] public Color deepColor = new Color(0.08f, 0.21f, 0.21f);
    [Tooltip("Colour of the sky on the water. Seen most when you look across the water, not down into it.")]
    [ColorUsage(false)] public Color reflectionColor = new Color(0.72f, 0.78f, 0.78f);
    [Tooltip("How much the reflection covers the water colour. Lower = a stronger, purer water colour.")]
    [Range(0f, 1f)] public float reflectionStrength = 0.6f;

    [Header("River and pools: look")]
    [Tooltip("0 = clear (you see the river bed), 1 = solid colour.")]
    [Range(0f, 1f)] public float shallowOpacity = 0.6f;
    [Tooltip("0 = clear (you see the river bed), 1 = solid colour.")]
    [Range(0f, 1f)] public float deepOpacity = 0.9f;
    [Range(0f, 1f)] public float rippleStrength = 0.45f;
    [Tooltip("1 = normal speed, 0 = still water.")]
    [Range(0f, 4f)] public float flowSpeed = 1f;
    [Tooltip("Sparkle of the sun on the water.")]
    [Range(0f, 4f)] public float sunGlint = 0.12f;

    [Header("Waterfalls")]
    [Tooltip("Colour of the garden's waterfalls.")]
    [ColorUsage(false)] public Color waterfallColor = new Color(0.6f, 0.78f, 0.76f);
    [Tooltip("Colour of the tall waterfall on the far mountain (brighter, to show through the mist).")]
    [ColorUsage(false, true)] public Color mountainWaterfallColor = new Color(1.15f, 1.35f, 1.35f);
    [Tooltip("Colour of the foam streaks on every waterfall.")]
    [ColorUsage(false)] public Color foamColor = Color.white;

    [Header("Materials (already set up)")]
    public Material riverMaterial;
    public Material waterfallMaterial;
    public Material mountainWaterfallMaterial;

    // The river's two ripple layers at normal speed.
    private static readonly Vector4 BaseFlow = new Vector4(0.02f, -0.06f, -0.015f, -0.05f);

    private void OnEnable() => Apply();
    private void OnValidate() => Apply();

    /// <summary>Writes the values to the materials. Call it after changing them from a script.</summary>
    public void Apply()
    {
        if (riverMaterial != null)
        {
            Set(riverMaterial, "_ShallowColor", WithAlpha(shallowColor, shallowOpacity));
            Set(riverMaterial, "_DeepColor", WithAlpha(deepColor, deepOpacity));
            Set(riverMaterial, "_SkyColor", WithAlpha(reflectionColor, 1f));
            Set(riverMaterial, "_ReflectionStrength", reflectionStrength);
            Set(riverMaterial, "_NormalStrength", rippleStrength);
            Set(riverMaterial, "_Glint", sunGlint);
            Vector4 flow = BaseFlow * flowSpeed;
            if (riverMaterial.GetVector("_FlowSpeed") != flow)
            {
                riverMaterial.SetVector("_FlowSpeed", flow);
                MarkDirty(riverMaterial);
            }
        }

        ApplyFall(waterfallMaterial, waterfallColor);
        ApplyFall(mountainWaterfallMaterial, mountainWaterfallColor);
    }

    private void ApplyFall(Material m, Color color)
    {
        if (m == null) return;
        Set(m, "_WaterColor", WithAlpha(color, 1f));
        Set(m, "_SurfaceFoamColor", WithAlpha(foamColor, 1f));
        Set(m, "_EdgeFoamColor1", WithAlpha(foamColor, 1f));
    }

    private static Color WithAlpha(Color c, float a) => new Color(c.r, c.g, c.b, a);

    // Only real changes are written, so opening the scene doesn't mark the materials as modified.
    private static void Set(Material m, string property, Color value)
    {
        if (m.GetColor(property) == value) return;
        m.SetColor(property, value);
        MarkDirty(m);
    }

    private static void Set(Material m, string property, float value)
    {
        if (Mathf.Approximately(m.GetFloat(property), value)) return;
        m.SetFloat(property, value);
        MarkDirty(m);
    }

    private static void MarkDirty(Material m)
    {
#if UNITY_EDITOR
        if (!Application.isPlaying) EditorUtility.SetDirty(m);
#endif
    }
}
