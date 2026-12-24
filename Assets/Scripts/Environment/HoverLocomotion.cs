using IdyllicFantasyNature;
using UnityEngine;

/// <summary>
/// Floating movement for the Outer Garden: the player glides a little above the ground instead of
/// walking on it. Put it on the player next to <see cref="PlayerMovement"/>; it switches PlayerMovement's
/// own movement off (its input reading, speed setting and the rest of its API stay usable by other
/// scripts) and moves the CharacterController itself:
///  * horizontal input is read through <see cref="PlayerMovement.ReadMoveInput"/> (joystick, keyboard,
///    gamepad), relative to the player's facing like walking, with the same push-to-the-rim run blend;
///  * height follows whatever is below (terrain, logs, rocks, or the water surface) plus
///    <see cref="hoverHeight"/>, smoothed so bumps become a soft glide, with a gentle bob;
///  * the CharacterController still collides, so trees and rocks block the player as before.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(CharacterController))]
public class HoverLocomotion : MonoBehaviour
{
    [Header("Hover")]
    [Tooltip("Gap between the player's feet and the ground, in metres.")]
    [Range(0.1f, 3f)] public float hoverHeight = 0.8f;
    [Tooltip("How quickly the hover height follows the ground (seconds). Higher = floatier.")]
    [Range(0.05f, 1.5f)] public float heightSmoothTime = 0.35f;
    [Tooltip("Up/down bob while hovering, in metres.")]
    [Range(0f, 0.3f)] public float bobAmount = 0.06f;
    [Range(0.1f, 3f)] public float bobSpeed = 0.9f;
    [Tooltip("Water surface height (world Y). The player hovers over water instead of sinking to the river bed. " +
             "Set to a very low value if the scene has no water.")]
    public float waterLevel = -1000f;
    [Tooltip("Surfaces the hover follows. Leave as Everything unless some colliders should be ignored.")]
    public LayerMask groundMask = ~0;

    [Header("Movement")]
    [Tooltip("Glide speed. 0 = use PlayerMovement's walking speed.")]
    public float speed = 0f;
    [Tooltip("Extra speed with Shift or with the joystick pushed to its rim. 0 = use PlayerMovement's run multiplier.")]
    public float runBoost = 0f;
    [Tooltip("Seconds to reach full speed and to come to rest. Gives the glide its weight.")]
    [Range(0.01f, 1f)] public float acceleration = 0.25f;
    [Range(0.5f, 1f)] public float joystickRunStart = 0.75f;

    [Header("Soft Boundary")]
    [Tooltip("Half size (m) of the square the player roams, around Boundary Centre. 0 = no soft boundary. " +
             "Past it the glide slows and the player is eased back: no wall to bump into.")]
    public float boundaryHalfSize = 0f;
    public Vector2 boundaryCentre = Vector2.zero;
    [Tooltip("Width (m) of the zone past the boundary over which the push-back grows to full strength.")]
    [Range(2f, 40f)] public float boundarySoftZone = 14f;

    private CharacterController controller;
    private PlayerMovement movement;
    private Terrain terrain;
    private Vector3 velocity, velocityRef;
    private float heightVelocity;
    private float bobPhase;
    private readonly RaycastHit[] hits = new RaycastHit[8];

    /// <summary>Ground (or water) height under the player's last position.</summary>
    public float GroundHeight { get; private set; }

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        movement = GetComponent<PlayerMovement>();
        // PlayerMovement would otherwise apply gravity or force Inspector Mode flight on top of this.
        if (movement != null) movement.enabled = false;
        bobPhase = Random.value * 10f;
    }

    private void Start()
    {
        terrain = Terrain.activeTerrain;
        controller.enabled = true;
        // Start at hover height so the first frames don't fall or pop.
        Vector3 p = transform.position;
        GroundHeight = SampleGround(p);
        p.y = GroundHeight + hoverHeight + FeetOffset();
        controller.enabled = false;
        transform.position = p;
        controller.enabled = true;
    }

    private float FeetOffset() => controller.height * 0.5f - controller.center.y;

    /// <summary>Highest of terrain, water and any collider straight below the player.</summary>
    public float SampleGround(Vector3 position)
    {
        float ground = waterLevel;
        if (terrain != null)
            ground = Mathf.Max(ground, terrain.SampleHeight(position) + terrain.transform.position.y);

        // Short ray from just above the feet: catches logs, roots and rocks under the player, but not
        // branches overhead.
        float feet = position.y - FeetOffset();
        Vector3 origin = new Vector3(position.x, feet + 1.2f, position.z);
        int n = Physics.RaycastNonAlloc(origin, Vector3.down, hits, 1.2f + hoverHeight + 6f, groundMask, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            if (hits[i].collider == controller) continue;
            ground = Mathf.Max(ground, hits[i].point.y);
        }
        return ground;
    }

    private void Update()
    {
        if (movement != null && movement.enabled) movement.enabled = false;
        if (!controller.enabled) return; // something else (a ride, a cutscene) owns the player

        // ── Horizontal glide ──────────────────────────────────────────────
        Vector2 input = movement != null ? movement.ReadMoveInput(out _) : Vector2.zero;
        float baseSpeed = speed > 0f ? speed : (movement != null ? movement.MovementSpeed : 4f);
        float boost = runBoost > 0f ? runBoost : 2f;
        float runBlend = movement != null && movement.IsRunPressed() ? 1f : 0f;
        if (runBlend == 0f && input.sqrMagnitude > 0f)
            runBlend = Mathf.InverseLerp(joystickRunStart, 1f, input.magnitude);

        Vector3 wish = (transform.right * input.x + transform.forward * input.y);
        wish.y = 0f;
        wish = Vector3.ClampMagnitude(wish, 1f) * (baseSpeed + boost * runBlend);
        if (boundaryHalfSize > 0f) wish = ApplySoftBoundary(wish, baseSpeed);
        velocity = Vector3.SmoothDamp(velocity, wish, ref velocityRef, acceleration);

        // ── Height ───────────────────────────────────────────────────────
        Vector3 pos = transform.position;
        Vector3 ahead = pos + velocity * 0.25f; // look a little ahead so slopes are met early
        GroundHeight = Mathf.Max(SampleGround(pos), SampleGround(ahead));
        bobPhase += Time.deltaTime * bobSpeed * Mathf.PI * 2f;
        float targetY = GroundHeight + hoverHeight + FeetOffset() + Mathf.Sin(bobPhase) * bobAmount;
        float newY = Mathf.SmoothDamp(pos.y, targetY, ref heightVelocity, heightSmoothTime);

        Vector3 delta = velocity * Time.deltaTime;
        delta.y = newY - pos.y;
        controller.Move(delta);
    }

    /// <summary>
    /// Past the roaming square, movement further out fades away and a gentle drift carries the player back in,
    /// growing across <see cref="boundarySoftZone"/>.
    /// </summary>
    private Vector3 ApplySoftBoundary(Vector3 wish, float baseSpeed)
    {
        Vector3 p = transform.position;
        float rx = p.x - boundaryCentre.x, rz = p.z - boundaryCentre.y;
        float ox = Mathf.Abs(rx) - boundaryHalfSize, oz = Mathf.Abs(rz) - boundaryHalfSize;
        if (ox > 0f)
        {
            float t = Mathf.Clamp01(ox / boundarySoftZone), s = Mathf.Sign(rx);
            if (wish.x * s > 0f) wish.x *= 1f - t;
            wish.x -= s * t * baseSpeed * 0.7f;
        }
        if (oz > 0f)
        {
            float t = Mathf.Clamp01(oz / boundarySoftZone), s = Mathf.Sign(rz);
            if (wish.z * s > 0f) wish.z *= 1f - t;
            wish.z -= s * t * baseSpeed * 0.7f;
        }
        return wish;
    }

    private void OnDisable()
    {
        velocity = velocityRef = Vector3.zero;
        heightVelocity = 0f;
    }
}
