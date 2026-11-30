using System.Collections.Generic;
using UnityEngine;

/// <summary>Small ambient rabbit that stays near its scene-authored home in the jungle.</summary>
[DisallowMultipleComponent]
public sealed class JungleRabbit : MonoBehaviour
{
    [Header("Roaming")]
    [Min(1f)] public float roamRadius = 7f;
    [Min(0.1f)] public float hopSpeed = 0.9f;
    [Min(0.1f)] public float runSpeed = 2.2f;
    [Range(0f, 1f)] public float moveChance = 0.55f;
    [Range(0f, 45f)] public float maxSlope = 25f;
    public Vector2 idleSeconds = new Vector2(3f, 8f);
    [Min(0f)] public float separation = 2f;
    [Min(1f)] public float simulationDistance = 55f;

    private static readonly List<JungleRabbit> Active = new List<JungleRabbit>();
    private Animator animator;
    private Terrain terrain;
    private AnimalRider lakeOracle;
    private Vector3 home;
    private Vector3 target;
    private float timer;
    private float speed;
    private bool moving;
    private Transform viewer;

    private void Awake()
    {
        animator = GetComponentInChildren<Animator>(true);
        terrain = RideRoutes.Terrain;
        lakeOracle = FindFirstObjectByType<AnimalRider>();
        home = transform.position;
        home.y = RideRoutes.GroundHeight(home);
        transform.position = home;
        target = home;
        if (animator != null)
        {
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
        }
    }

    private void OnEnable()
    {
        Active.Add(this);
        StartIdle(true);
    }

    private void OnDisable() => Active.Remove(this);

    private void Update()
    {
        if (viewer == null && Camera.main != null) viewer = Camera.main.transform;
        if (viewer != null && (viewer.position - transform.position).sqrMagnitude > simulationDistance * simulationDistance)
            return;

        if (moving)
        {
            Vector3 flat = target - transform.position;
            flat.y = 0f;
            if (flat.sqrMagnitude < 0.1f || timer <= 0f)
            {
                StartIdle(false);
                return;
            }

            Quaternion facing = Quaternion.LookRotation(flat.normalized, Vector3.up);
            transform.rotation = Quaternion.RotateTowards(transform.rotation, facing, 240f * Time.deltaTime);
            Vector3 step = Vector3.MoveTowards(transform.position, target, speed * Time.deltaTime);
            step.y = RideRoutes.GroundHeight(step);
            transform.position = step;
        }

        timer -= Time.deltaTime;
        if (timer > 0f) return;

        if (Random.value < moveChance && TryChooseTarget(out target))
        {
            moving = true;
            bool fast = Random.value < 0.2f;
            speed = fast ? runSpeed : hopSpeed;
            timer = Vector3.Distance(transform.position, target) / speed * 2f + 1f;
            Play(fast ? "Run" : "Walk", false);
        }
        else StartIdle(false);
    }

    private void StartIdle(bool immediately)
    {
        moving = false;
        timer = Random.Range(idleSeconds.x, Mathf.Max(idleSeconds.x, idleSeconds.y));
        float choice = Random.value;
        string state = choice < 0.2f ? "Graze" : choice < 0.26f ? "Jump" : "Idle";
        if (state == "Jump") timer = 1.7f;
        Play(state, immediately);
    }

    private void Play(string state, bool immediately)
    {
        if (animator == null || animator.runtimeAnimatorController == null) return;
        if (immediately) animator.Play(state, 0, state == "Jump" ? 0f : Random.value);
        else animator.CrossFadeInFixedTime(state, 0.16f);
    }

    private bool TryChooseTarget(out Vector3 chosen)
    {
        for (int attempt = 0; attempt < 12; attempt++)
        {
            Vector2 offset = Random.insideUnitCircle * roamRadius;
            Vector3 candidate = home + new Vector3(offset.x, 0f, offset.y);
            if ((candidate - transform.position).sqrMagnitude < 1.5f * 1.5f) continue;
            if (!ClearShortRoute(candidate)) continue;

            bool crowded = false;
            foreach (JungleRabbit other in Active)
            {
                if (other == this) continue;
                Vector3 delta = other.transform.position - candidate;
                delta.y = 0f;
                if (delta.sqrMagnitude < separation * separation) { crowded = true; break; }
            }
            if (crowded) continue;

            candidate.y = RideRoutes.GroundHeight(candidate);
            chosen = candidate;
            return true;
        }

        chosen = transform.position;
        return false;
    }

    private bool ClearShortRoute(Vector3 candidate)
    {
        Vector3 from = transform.position;
        float length = Vector2.Distance(new Vector2(from.x, from.z), new Vector2(candidate.x, candidate.z));
        int samples = Mathf.Max(2, Mathf.CeilToInt(length / 0.6f));
        for (int i = 1; i <= samples; i++)
        {
            Vector3 point = Vector3.Lerp(from, candidate, i / (float)samples);
            if (!IsDryClearJungleGround(point)) return false;
        }
        return true;
    }

    private bool IsDryClearJungleGround(Vector3 point)
    {
        if (!RideRoutes.InJungle(point) || !RideRoutes.InPlayArea(point, 2f)) return false;
        if (terrain == null) return false;

        TerrainData data = terrain.terrainData;
        Vector3 local = point - terrain.transform.position;
        float x = local.x / data.size.x, z = local.z / data.size.z;
        if (x < 0f || x > 1f || z < 0f || z > 1f || data.GetSteepness(x, z) > maxSlope) return false;

        point.y = RideRoutes.GroundHeight(point);
        if (lakeOracle != null && lakeOracle.FootHeight(point) > point.y + 0.15f) return false;
        return RideRoutes.IsClear(point, 0.24f, 0.65f);
    }
}
