using UnityEngine;

/// <summary>
/// The firework an orb bursts into when it reaches the end of its blast.
///
/// <para>One of these lives on the Ride Features hub, built by <c>Jannah &gt; Animals &gt; Build Ride
/// Features</c>. It holds two world-space particle systems that never play on their own: a shower of
/// glowing motes and a single soft ring. Bursting moves the systems to the burst point and emits from
/// them, so a whole run of bursts costs no instantiation and no garbage — the particles already emitted
/// stay where they were made.</para>
///
/// <para>Everything here is unlit and additive with soft particles off, so it costs the same on the
/// phone render path the garden runs (no depth texture, 0.8 render scale) as it does in the editor.</para>
/// </summary>
public class OrbCollectBurst : MonoBehaviour
{
    private static OrbCollectBurst _instance;

    public static OrbCollectBurst Instance
    {
        get
        {
            if (_instance == null) _instance = FindFirstObjectByType<OrbCollectBurst>(FindObjectsInactive.Include);
            return _instance;
        }
    }

    [Tooltip("The shower of glowing motes.")]
    public ParticleSystem motes;

    [Tooltip("The single soft ring that expands out of the burst point.")]
    public ParticleSystem ring;

    [Tooltip("Motes emitted per burst.")]
    [Range(4, 120)]
    public int moteCount = 40;

    [Tooltip("Extra light flashed at the burst point. Left empty, no light is flashed.")]
    public Light flash;

    [Tooltip("Peak intensity of the flash, and how long it takes to fade (seconds).")]
    public float flashIntensity = 6f;
    public float flashSeconds = 0.25f;

    private float _flashLeft;

    private void Awake()
    {
        if (_instance != null && _instance != this)
        {
            Destroy(this);
            return;
        }
        _instance = this;
        if (flash != null) flash.enabled = false;
    }

    /// <summary>Bursts at <paramref name="at"/>, throwing the motes along <paramref name="forward"/>.</summary>
    public static void Play(Vector3 at, Vector3 forward)
    {
        OrbCollectBurst burst = Instance;
        if (burst != null) burst.Burst(at, forward);
    }

    private void Burst(Vector3 at, Vector3 forward)
    {
        if (motes != null)
        {
            motes.transform.position = at;
            motes.transform.rotation = forward.sqrMagnitude > 0.0001f
                ? Quaternion.LookRotation(forward, Vector3.up)
                : Quaternion.identity;
            motes.Emit(moteCount);
        }

        if (ring != null)
        {
            ring.transform.position = at;
            ring.Emit(1);
        }

        if (flash != null)
        {
            flash.transform.position = at;
            flash.enabled = true;
            flash.intensity = flashIntensity;
            _flashLeft = flashSeconds;
        }
    }

    private void Update()
    {
        if (_flashLeft <= 0f || flash == null) return;

        _flashLeft -= Time.deltaTime;
        if (_flashLeft <= 0f)
        {
            flash.enabled = false;
            return;
        }
        flash.intensity = flashIntensity * (_flashLeft / Mathf.Max(0.01f, flashSeconds));
    }
}
