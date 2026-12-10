using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The glow around the edge of the screen during an Orb Run.
///
/// <para>A single full-screen image of a soft edge gradient, drawn over the HUD and never hit-tested.
/// Two things drive it: every orb collected flashes it warm gold, and the last stretch of the clock
/// pulses it red. Neither one blocks the other — the brighter of the two wins each frame — so a pick-up
/// in the final seconds still reads as a pick-up.</para>
///
/// <para>The image is switched off entirely whenever it would be invisible, so outside a run it costs
/// nothing: no full-screen transparent quad in the canvas batch.</para>
/// </summary>
public class OrbRunEdgeGlow : MonoBehaviour
{
    private static OrbRunEdgeGlow _instance;

    public static OrbRunEdgeGlow Instance
    {
        get
        {
            if (_instance == null) _instance = FindFirstObjectByType<OrbRunEdgeGlow>(FindObjectsInactive.Include);
            return _instance;
        }
    }

    [Tooltip("The full-screen edge-gradient image this drives.")]
    public Image image;

    [Header("Pick-up flash")]
    public Color pickupColor = new Color(0.98f, 0.82f, 0.38f);
    [Tooltip("How bright one orb flashes the edge (0-1).")]
    [Range(0f, 1f)]
    public float flashAlpha = 0.35f;
    [Tooltip("Seconds the flash takes to fade away.")]
    public float flashSeconds = 0.32f;

    [Header("Running out of time")]
    public Color urgentColor = new Color(0.94f, 0.38f, 0.30f);
    [Tooltip("How bright the red pulse gets at its peak (0-1).")]
    [Range(0f, 1f)]
    public float urgentAlpha = 0.2f;
    [Tooltip("Pulses per second while time is running out.")]
    public float urgentPulseSpeed = 2f;

    private float _flash;
    private bool _urgent;
    private bool _lastVisible;

    private void Awake()
    {
        if (_instance != null && _instance != this)
        {
            Destroy(this);
            return;
        }
        _instance = this;
        if (image != null) image.raycastTarget = false;
        SetVisible(false);
    }

    /// <summary>Flashes the edge for one orb collected.</summary>
    public static void Flash()
    {
        OrbRunEdgeGlow glow = Instance;
        if (glow != null) glow._flash = 1f;
    }

    /// <summary>Turns the red "running out of time" pulse on or off.</summary>
    public static void SetUrgent(bool urgent)
    {
        OrbRunEdgeGlow glow = Instance;
        if (glow != null) glow._urgent = urgent;
    }

    /// <summary>Clears both states — the run ended or was abandoned.</summary>
    public static void Clear()
    {
        OrbRunEdgeGlow glow = Instance;
        if (glow == null) return;
        glow._flash = 0f;
        glow._urgent = false;
        glow.SetVisible(false);
    }

    private void Update()
    {
        if (image == null) return;

        if (_flash > 0f) _flash = Mathf.Max(0f, _flash - Time.deltaTime / Mathf.Max(0.02f, flashSeconds));

        float flashA = _flash * flashAlpha;
        // A half-sine so the pulse swells and eases rather than blinking on and off.
        float urgentA = _urgent
            ? urgentAlpha * (0.45f + 0.55f * Mathf.Abs(Mathf.Sin(Time.time * Mathf.PI * urgentPulseSpeed)))
            : 0f;

        // The brighter of the two wins, and carries its own colour with it.
        bool gold = flashA >= urgentA;
        float alpha = Mathf.Max(flashA, urgentA);

        if (alpha <= 0.002f)
        {
            SetVisible(false);
            return;
        }

        SetVisible(true);
        Color c = gold ? pickupColor : urgentColor;
        c.a = alpha;
        image.color = c;
    }

    private void SetVisible(bool visible)
    {
        if (image == null || _lastVisible == visible) return;
        _lastVisible = visible;
        image.enabled = visible;
    }
}
