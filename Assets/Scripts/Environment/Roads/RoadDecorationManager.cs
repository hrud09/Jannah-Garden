using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Draws the paved road sections the player has bought from the shop's Roads tab.
///
/// <para>Every section is hidden until bought: the tiles exist only as transforms in
/// <see cref="RoadTileLayout"/>, and nothing is drawn for a section that is not in the unlocked set.
/// Buying one (<see cref="InGameShopManager"/> → <see cref="Unlock"/>) adds it, saves the set through
/// <see cref="CloudSave"/> and builds it like a construction site: the camera turns the player to face
/// the road, then the tiles drop in one after another, spreading out from where the player stands, each
/// landing with a bounce, a puff of dust and a thud.</para>
///
/// <para>Draws with <see cref="Graphics.RenderMeshInstanced"/> to the main camera only — the minimap's
/// ortho camera reads the painted road from the terrain already. No colliders: the tiles sit a couple
/// of centimetres proud of the terrain the player actually walks on.</para>
/// </summary>
[DefaultExecutionOrder(-50)]
public class RoadDecorationManager : MonoBehaviour
{
    public static RoadDecorationManager Instance { get; private set; }

    private const string SaveKey = "road_sections";

    [SerializeField] private RoadTileLayout layout;

    [Header("Construction")]
    [Tooltip("Seconds between the purchase and the first tile landing (the shop closes, the player turns).")]
    [SerializeField] private float buildDelay = 0.9f;
    [Tooltip("How fast the paving spreads out from the player along the road, metres per second.")]
    [SerializeField] private float buildSpeed = 7f;
    [Tooltip("Seconds each tile takes to drop into place.")]
    [SerializeField] private float dropSeconds = 0.45f;
    [Tooltip("Height the tiles drop from, metres.")]
    [SerializeField] private float dropHeight = 3.2f;
    [Tooltip("Soft particle material for the dust puff a tile kicks up as it lands. Optional.")]
    [SerializeField] private Material dustMaterial;
    [Tooltip("Minimum seconds between landing thuds.")]
    [SerializeField] private float thudInterval = 0.12f;
    [Tooltip("Seconds the camera takes to turn the player toward a newly bought road.")]
    [SerializeField] private float faceSeconds = 0.8f;

    /// <summary>Raised after a section is paved (bought or restored from the cloud).</summary>
    public event Action<string> SectionUnlocked;

    private readonly HashSet<string> _unlocked = new HashSet<string>();
    private readonly List<RoadTileSection> _visible = new List<RoadTileSection>();
    private struct Build { public Vector3 origin; public float start; }
    private readonly Dictionary<string, Build> _building = new Dictionary<string, Build>();
    private ParticleSystem _dust;
    private float _lastThud = -1f;
    private Coroutine _faceRoutine;
    private readonly Plane[] _planes = new Plane[6];
    private Matrix4x4[] _scratch = new Matrix4x4[0];
    private Camera _cam;

    [Tooltip("How close (metres) the player must be to a road's tiles before that road's shop item can be bought.")]
    [SerializeField] private float nearRoadMetres = 6f;

    /// <summary>Raised when the road section the player is standing on/near changes (id, or null for none).</summary>
    public event Action<string> NearbySectionChanged;

    private string _nearbySection;
    private float _nextNearbyCheck;

    public RoadTileLayout Layout => layout;

    /// <summary>The road section the player is on or near right now, or null.</summary>
    public string NearbySectionId
    {
        get
        {
            if (Time.unscaledTime >= _nextNearbyCheck) UpdateNearby();
            return _nearbySection;
        }
    }

    /// <summary>Why a road section can or cannot be bought right now.</summary>
    public enum PurchaseState { Available, AlreadyPaved, NotNearby }

    public PurchaseState GetPurchaseState(string sectionId)
    {
        if (IsUnlocked(sectionId)) return PurchaseState.AlreadyPaved;
        return NearbySectionId == sectionId ? PurchaseState.Available : PurchaseState.NotNearby;
    }

    private void Update()
    {
        if (Time.unscaledTime >= _nextNearbyCheck) UpdateNearby();
    }

    /// <summary>Nearest tile of any section within reach of the player — checked four times a second.</summary>
    private void UpdateNearby()
    {
        _nextNearbyCheck = Time.unscaledTime + 0.25f;
        string found = null;
        Transform player = TargetDirectionController.Instance != null ? TargetDirectionController.Instance.transform : null;
        if (player != null && layout != null)
        {
            Vector3 p = player.position;
            float best = nearRoadMetres * nearRoadMetres;
            foreach (RoadTileSection s in layout.sections)
            {
                foreach (RoadTileChunk c in s.chunks)
                {
                    if (c.matrices == null || c.bounds.SqrDistance(p) > best) continue;
                    foreach (Matrix4x4 m in c.matrices)
                    {
                        float dx = m.m03 - p.x, dz = m.m23 - p.z;
                        float d = dx * dx + dz * dz;
                        if (d < best) { best = d; found = s.id; }
                    }
                }
            }
        }
        if (found == _nearbySection) return;
        _nearbySection = found;
        NearbySectionChanged?.Invoke(found);
    }

    public bool IsUnlocked(string sectionId) => !string.IsNullOrEmpty(sectionId) && _unlocked.Contains(sectionId);

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(this);
            return;
        }
        Instance = this;

        CloudSave.Register(SaveKey, HandleCloudData);
        Apply(SaveSystem.Load<List<string>>(SaveKey), reveal: false);
    }

    private void OnDestroy()
    {
        if (Instance != this) return;
        Instance = null;
        CloudSave.Unregister(SaveKey, HandleCloudData);
    }

    /// <summary>Paves a section. Returns false if it does not exist or is already paved.</summary>
    public bool Unlock(string sectionId)
    {
        if (layout == null || layout.Find(sectionId) == null)
        {
            Debug.LogError($"[Roads] No road section '{sectionId}' in the layout.");
            return false;
        }
        if (!_unlocked.Add(sectionId)) return false;

        BeginConstruction(sectionId);
        RebuildVisible();
        CloudSave.Save(SaveKey, new List<string>(_unlocked));
        SectionUnlocked?.Invoke(sectionId);
        return true;
    }

    private void HandleCloudData(string json)
    {
        List<string> saved = json != null ? SaveSystem.FromJson<List<string>>(json, SaveKey) : null;
        // Purchases only ever add, so a union never takes away a section bought on this device.
        // Restored from another device: just there, no construction show.
        if (saved != null) Apply(saved, reveal: false);
    }

    private void Apply(List<string> ids, bool reveal)
    {
        if (ids == null) return;
        bool changed = false;
        foreach (string id in ids)
        {
            if (string.IsNullOrEmpty(id) || !_unlocked.Add(id)) continue;
            changed = true;
            if (reveal) BeginConstruction(id);
            SectionUnlocked?.Invoke(id);
        }
        if (changed) RebuildVisible();
    }

    private void RebuildVisible()
    {
        _visible.Clear();
        if (layout == null) return;
        foreach (RoadTileSection s in layout.sections)
        {
            if (s != null && _unlocked.Contains(s.id)) _visible.Add(s);
        }
    }

    private void LateUpdate()
    {
        if (_visible.Count == 0 || layout == null || layout.material == null) return;
        if (_cam == null || !_cam.isActiveAndEnabled) _cam = Camera.main;
        if (_cam == null) return;

        GeometryUtility.CalculateFrustumPlanes(_cam, _planes);
        Vector3 eye = _cam.transform.position;
        float lodSqr = layout.lodDistance * layout.lodDistance;
        float cullSqr = layout.cullDistance * layout.cullDistance;

        var rp = new RenderParams(layout.material)
        {
            camera = _cam,
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = true,
            layer = gameObject.layer,
        };

        foreach (RoadTileSection section in _visible)
        {
            bool building = _building.TryGetValue(section.id, out Build build);
            float since = building ? Time.time - build.start : 0f;
            float sincePrev = since - Time.deltaTime;
            if (building && since > MaxDelay(section, build.origin) + dropSeconds + 0.5f)
            {
                _building.Remove(section.id);
                building = false;
            }
            foreach (RoadTileChunk chunk in section.chunks)
            {
                if (chunk.matrices == null || chunk.matrices.Length == 0) continue;
                float d = chunk.bounds.SqrDistance(eye);
                if (d > cullSqr) continue;
                Bounds cb = chunk.bounds;
                if (building) cb.Expand(new Vector3(0f, dropHeight * 2f, 0f));
                if (!GeometryUtility.TestPlanesAABB(_planes, cb)) continue;

                Mesh[] set = d < lodSqr ? layout.nearMeshes : layout.farMeshes;
                if (set == null || chunk.tileType >= set.Length || set[chunk.tileType] == null) set = layout.nearMeshes;
                Mesh mesh = set[chunk.tileType];
                if (mesh == null) continue;

                if (!building)
                {
                    Graphics.RenderMeshInstanced(rp, mesh, 0, chunk.matrices);
                }
                else
                {
                    int n = Constructing(chunk.matrices, build.origin, since, sincePrev);
                    if (n > 0) Graphics.RenderMeshInstanced(rp, mesh, 0, _scratch, n);
                }
            }
        }
    }

    // ─── Construction ──────────────────────────────────────────────────────────

    private void BeginConstruction(string sectionId)
    {
        RoadTileSection section = layout != null ? layout.Find(sectionId) : null;
        if (section == null) return;
        Transform player = TargetDirectionController.Instance != null ? TargetDirectionController.Instance.transform : null;
        Vector3 origin = player != null ? player.position : section.center;
        _building[sectionId] = new Build { origin = origin, start = Time.time + buildDelay };
        EnsureDust();
        if (player != null) FacePlayerToward(section, origin);
    }

    private float TileDelay(Matrix4x4 m, Vector3 origin)
    {
        float dx = m.m03 - origin.x, dz = m.m23 - origin.z;
        return Mathf.Sqrt(dx * dx + dz * dz) / Mathf.Max(0.1f, buildSpeed);
    }

    private float MaxDelay(RoadTileSection section, Vector3 origin)
    {
        float max = 0f;
        foreach (RoadTileChunk c in section.chunks)
        {
            Vector3 mid = c.bounds.center;
            float r = c.bounds.extents.magnitude;
            float dx = mid.x - origin.x, dz = mid.z - origin.z;
            max = Mathf.Max(max, (Mathf.Sqrt(dx * dx + dz * dz) + r) / Mathf.Max(0.1f, buildSpeed));
        }
        return max + 0.2f;
    }

    /// <summary>
    /// Writes the tiles that have started falling into <see cref="_scratch"/> (dropping, spinning in,
    /// squashing on landing) and returns how many. Tiles still waiting their turn are left out entirely.
    /// </summary>
    private int Constructing(Matrix4x4[] source, Vector3 origin, float since, float sincePrev)
    {
        if (_scratch.Length < source.Length) _scratch = new Matrix4x4[source.Length];
        int n = 0;
        for (int i = 0; i < source.Length; i++)
        {
            Matrix4x4 m = source[i];
            float delay = TileDelay(m, origin) + (i % 7) * 0.025f; // a little ragged, like hands at work
            float local = (since - delay) / dropSeconds;
            if (local <= 0f) continue;

            float prev = (sincePrev - delay) / dropSeconds;
            if (prev < 1f && local >= 1f) Landed(new Vector3(m.m03, m.m13, m.m23));

            if (local < 1f)
            {
                // Falling: accelerate down, finish a quarter turn of spin, grow from 70% size.
                float e = local * local;
                float spin = (1f - local) * (i % 2 == 0 ? 90f : -90f);
                float grow = Mathf.Lerp(0.7f, 1f, local);
                m = m * Matrix4x4.TRS(Vector3.zero, Quaternion.Euler(0f, spin, 0f), new Vector3(grow, grow, grow));
                m.m13 += (1f - e) * dropHeight;
            }
            else if (local < 1.6f)
            {
                // Landed: a quick squash-and-settle.
                float k = (local - 1f) / 0.6f;
                float wobble = Mathf.Sin(k * Mathf.PI * 2f) * (1f - k) * 0.18f;
                m = m * Matrix4x4.Scale(new Vector3(1f + wobble, 1f - wobble * 1.5f, 1f + wobble));
            }
            _scratch[n++] = m;
        }
        return n;
    }

    private void Landed(Vector3 at)
    {
        if (_dust != null)
        {
            var ep = new ParticleSystem.EmitParams { position = at + Vector3.up * 0.05f, applyShapeToPosition = true };
            _dust.Emit(ep, 3);
        }
        if (Time.time - _lastThud >= thudInterval)
        {
            _lastThud = Time.time;
            GameSfx.Play(SoundEffect.ItemPlace);
        }
    }

    private void EnsureDust()
    {
        if (_dust != null || dustMaterial == null) return;
        var go = new GameObject("Road Dust");
        go.transform.SetParent(transform, false);
        _dust = go.AddComponent<ParticleSystem>();
        _dust.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = _dust.main;
        main.playOnAwake = false;
        main.loop = false;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.6f, 1.1f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.4f, 1.3f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.5f, 1.0f);
        main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.startColor = new Color(0.86f, 0.74f, 0.56f, 0.55f);
        main.gravityModifier = -0.05f;
        main.maxParticles = 600;

        var emission = _dust.emission;
        emission.enabled = false;

        var shape = _dust.shape;
        shape.shapeType = ParticleSystemShapeType.Hemisphere;
        shape.radius = 0.4f;

        var col = _dust.colorOverLifetime;
        col.enabled = true;
        var grad = new Gradient();
        grad.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                     new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
        col.color = grad;

        var size = _dust.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, 0.6f, 1f, 1.4f));

        var sheet = _dust.textureSheetAnimation;
        sheet.enabled = true;
        sheet.numTilesX = 2;
        sheet.numTilesY = 2;
        sheet.startFrame = new ParticleSystem.MinMaxCurve(0f, 3.99f);
        sheet.frameOverTime = new ParticleSystem.MinMaxCurve(0f);

        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = dustMaterial;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        _dust.Play();
    }

    // ─── Turning the player toward the work ──────────────────────────────────

    private void FacePlayerToward(RoadTileSection section, Vector3 origin)
    {
        // Aim at the middle of the road ahead: the tiles between 4 and 25 m away.
        Vector3 sum = Vector3.zero;
        int count = 0;
        Vector3 nearest = section.center;
        float nearestD = float.MaxValue;
        foreach (RoadTileChunk c in section.chunks)
        {
            if (c.bounds.SqrDistance(origin) > 25f * 25f) continue;
            foreach (Matrix4x4 m in c.matrices)
            {
                var p = new Vector3(m.m03, m.m13, m.m23);
                float d = (p - origin).sqrMagnitude;
                if (d < nearestD) { nearestD = d; nearest = p; }
                if (d < 16f || d > 625f) continue;
                sum += p;
                count++;
            }
        }
        Vector3 target = count > 0 ? sum / count : (nearestD > 1f ? nearest : section.center);
        Vector3 flat = target - origin;
        flat.y = 0f;
        if (flat.sqrMagnitude < 0.01f) return;

        if (_faceRoutine != null) StopCoroutine(_faceRoutine);
        _faceRoutine = StartCoroutine(FaceRoutine(Quaternion.LookRotation(flat).eulerAngles.y, 22f));
    }

    private IEnumerator FaceRoutine(float yaw, float pitch)
    {
        var cam = FindObjectOfType<IdyllicFantasyNature.CameraMovement>();
        Transform player = TargetDirectionController.Instance != null ? TargetDirectionController.Instance.transform : null;
        float fromYaw = cam != null ? cam.Yaw : (player != null ? player.eulerAngles.y : yaw);
        float fromPitch = cam != null ? cam.Pitch : pitch;
        float t = 0f;
        while (t < 1f)
        {
            // Let the player take the camera back the moment they touch it.
            if (cam != null && cam.HasLookInput) break;
            t += Time.unscaledDeltaTime / Mathf.Max(0.05f, faceSeconds);
            float k = Mathf.SmoothStep(0f, 1f, t);
            float y = Mathf.LerpAngle(fromYaw, yaw, k);
            if (cam != null) cam.SetLookAngles(y, Mathf.Lerp(fromPitch, pitch, k));
            else if (player != null) player.rotation = Quaternion.Euler(0f, y, 0f);
            yield return null;
        }
        _faceRoutine = null;
    }
}
