using UnityEngine;

/// <summary>
/// One Orb Run orb: bobs and turns gently so it reads as something to collect, and on collection is
/// blasted out in front of the player before bursting into light.
///
/// <para>Collecting does not shrink the orb into the player. It fires forward along an arc to a point a
/// few metres ahead of them — growing, spinning up and trailing light — and at the top of that arc it
/// detonates through <see cref="OrbCollectBurst"/>. The orb reads as a firework the player set off
/// rather than as an item that quietly vanished.</para>
/// </summary>
public class JungleOrb : MonoBehaviour
{
    [Header("Idle")]
    public float bobHeight = 0.25f;
    public float bobSpeed = 1.6f;
    public float spinSpeed = 40f;

    [Header("Blast")]
    [Tooltip("Seconds the orb takes to fly from its spot to the burst point.")]
    public float launchSeconds = 0.34f;

    [Tooltip("How far in front of the player (metres) the orb bursts.")]
    public float launchDistance = 3.5f;

    [Tooltip("How high above the player's collection point (metres) the orb bursts.")]
    public float launchHeight = 1.6f;

    [Tooltip("How much the arc bows upward on the way out (metres).")]
    public float launchArc = 1.8f;

    [Tooltip("How much larger the orb grows on the way out.")]
    public float launchGrowth = 1.6f;

    [Tooltip("Degrees per second the orb spins while flying out.")]
    public float launchSpin = 720f;

    private Vector3 _base;
    private float _phase;
    private Vector3 _scale;

    private bool _launching;
    private float _launchT;
    private Vector3 _from, _control, _to;
    private Vector3 _burstForward;

    private void Start()
    {
        _base = transform.position;
        _phase = Random.value * Mathf.PI * 2f;
        _scale = transform.localScale;
    }

    /// <summary>
    /// Blasts the orb out to a point <see cref="launchDistance"/> ahead of <paramref name="collector"/>
    /// along <paramref name="forward"/>, then bursts it. Calling it twice does nothing the second time.
    /// </summary>
    public void Collect(Vector3 collector, Vector3 forward)
    {
        if (_launching) return;

        forward.y = 0f;
        forward = forward.sqrMagnitude > 0.0001f ? forward.normalized : Vector3.forward;

        _launching = true;
        _launchT = 0f;
        _from = transform.position;
        _to = collector + forward * launchDistance + Vector3.up * launchHeight;
        // Bows the path upward so the orb lifts clear of the player rather than skimming past them.
        _control = (_from + _to) * 0.5f + Vector3.up * launchArc;
        _burstForward = forward;

        if (TryGetComponent(out TrailRenderer trail)) trail.emitting = true;
    }

    /// <summary>Blasts the orb out with no collector to aim from (tests, teardown): straight up.</summary>
    public void Collect() => Collect(transform.position, Vector3.forward);

    private void Update()
    {
        if (_launching)
        {
            _launchT += Time.deltaTime / Mathf.Max(0.05f, launchSeconds);
            float t = Mathf.Clamp01(_launchT);
            // Eased so it leaves fast and settles into the burst rather than arriving at full speed.
            float e = 1f - (1f - t) * (1f - t);

            float inv = 1f - e;
            transform.position = inv * inv * _from + 2f * inv * e * _control + e * e * _to;
            transform.localScale = _scale * (1f + (launchGrowth - 1f) * e);
            transform.Rotate(0f, launchSpin * Time.deltaTime, 0f, Space.World);

            if (t >= 1f)
            {
                OrbCollectBurst.Play(transform.position, _burstForward);
                Destroy(gameObject);
            }
            return;
        }

        transform.position = _base + Vector3.up * (Mathf.Sin(Time.time * bobSpeed + _phase) * bobHeight);
        transform.Rotate(0f, spinSpeed * Time.deltaTime, 0f, Space.World);
    }
}
