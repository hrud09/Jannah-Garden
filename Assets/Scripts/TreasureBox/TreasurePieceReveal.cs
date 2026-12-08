using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The showcase for a treasure-box reward as it bursts out of an opened box. The WHOLE reward model is
/// shown every time - it rises, pops in with an overshoot, hovers and spins slowly in front of a gold
/// glow and light rays that always face the camera, then shrinks away. What changes box to box is the
/// material: the parts the player has already earned are drawn in their real materials, the rest as
/// ghosts, and the part this box just earned washes from ghost into colour behind a glowing outline.
/// So box 1 reads as 1/3 of the reward, box 2 as 2/3 and box 3 as the finished thing, instead of three
/// disconnected fragments floating in mid-air.
///
/// It runs on the model itself, so it keeps playing after the box despawns. Models are pooled, so
/// <see cref="Play"/> resets everything. Built onto each reveal prefab by
/// Editor/TreasureBoxPuzzlePieceBuilder, whose parts are named "Part_1_*" / "Part_2_*" / "Part_3_*",
/// each holding a "Real" renderer (with an "Outline" child) and a "Ghost" renderer.
/// </summary>
public class TreasurePieceReveal : MonoBehaviour
{
    [SerializeField] private float riseHeight = 2.6f;
    [SerializeField] private float riseDuration = 1.2f;
    [SerializeField] private float holdDuration = 4.4f;
    [SerializeField] private float outroDuration = 0.7f;
    [SerializeField] private Color glowColor = new Color(1f, 0.82f, 0.35f, 0.85f);
    [SerializeField] private Color rayColor = new Color(1f, 0.93f, 0.6f, 0.45f);

    [Tooltip("How long the part this box just earned takes to wash from ghost into its real materials, " +
             "once the model has finished rising.")]
    [SerializeField] private float colourInDuration = 0.65f;

    /// <summary>Total on-screen time, so callers can despawn the model after it.</summary>
    public float TotalDuration => riseDuration + holdDuration + outroDuration;

    private static Sprite s_glowSprite, s_raySprite;

    private Transform _glow, _rays, _model;
    private SpriteRenderer _glowRenderer, _rayRenderer;
    private Coroutine _running;
    private MaterialPropertyBlock _block;
    private static readonly int FadeId = Shader.PropertyToID("_Fade");

    /// <summary>One stage of the reward: the real mesh, its outline glow, and the ghost stand-in.</summary>
    private struct Part
    {
        public Transform root;
        public GameObject real;
        public Renderer outline;
        public GameObject ghost;
        public Renderer ghostRenderer;
    }

    private readonly List<Part> _parts = new List<Part>();

    /// <summary>Which stage this play is showing, 0-based; everything up to and including it is coloured.</summary>
    private int _stage;

    /// <summary>Legacy entry point: show the whole model already finished.</summary>
    public void Play(Vector3 origin) => Play(origin, int.MaxValue);

    /// <summary>
    /// Show the reward with <paramref name="stage"/> (0-based box index within the tier) just earned:
    /// parts before it are already in colour, it washes in, and the parts after it stay ghosted.
    /// </summary>
    public void Play(Vector3 origin, int stage)
    {
        EnsureVisuals();
        _stage = _parts.Count > 0 ? Mathf.Clamp(stage, 0, _parts.Count - 1) : 0;
        ApplyStage(colourIn: 0f);
        if (_running != null) StopCoroutine(_running);
        _running = StartCoroutine(Run(origin));
    }

    private IEnumerator Run(Vector3 origin)
    {
        Vector3 top = origin + Vector3.up * riseHeight;
        float spin = 0f, t = 0f;

        // Rise and pop: scale 0 -> 1.25 -> 1 while easing up out of the box.
        while (t < riseDuration)
        {
            t += Time.deltaTime;
            float k = Mathf.Clamp01(t / riseDuration);
            transform.position = Vector3.Lerp(origin, top, 1f - Mathf.Pow(1f - k, 3f));
            SetScale(BackOut(k));
            SetGlow(k);
            spin = Spin(spin, 540f);
            yield return null;
        }

        // The stage just earned washes from ghost into its real materials, so the player sees exactly
        // which third of the reward this box bought them.
        t = 0f;
        while (t < colourInDuration)
        {
            t += Time.deltaTime;
            ApplyStage(Mathf.Clamp01(t / colourInDuration));
            transform.position = top + Vector3.up * (Mathf.Sin(t * 2.4f) * 0.12f);
            SetScale(1f + Mathf.Sin(t * 4f) * 0.03f);
            SetGlow(1f);
            spin = Spin(spin, 150f);
            yield return null;
        }
        ApplyStage(1f);

        // Showcase: gentle bob and slow spin so every side of the reward is seen.
        t = 0f;
        float hold = Mathf.Max(0f, holdDuration - colourInDuration);
        while (t < hold)
        {
            t += Time.deltaTime;
            transform.position = top + Vector3.up * (Mathf.Sin((t + colourInDuration) * 2.4f) * 0.12f);
            SetScale(1f + Mathf.Sin((t + colourInDuration) * 4f) * 0.03f);
            SetGlow(1f);
            spin = Spin(spin, 90f);
            yield return null;
        }

        // Outro: shrink and fade back down into the reward.
        t = 0f;
        while (t < outroDuration)
        {
            t += Time.deltaTime;
            float k = 1f - Mathf.Clamp01(t / outroDuration);
            SetScale(k * k);
            SetGlow(k);
            spin = Spin(spin, 360f);
            yield return null;
        }
        SetScale(0f);
        _running = null;
    }

    /// <summary>
    /// Put every part into its state for <see cref="_stage"/>. <paramref name="colourIn"/> runs 0 -> 1
    /// across the newly-earned part's hand-over: its ghost fades out as its real mesh takes over, and
    /// its outline glow rides the same curve.
    /// </summary>
    private void ApplyStage(float colourIn)
    {
        for (int i = 0; i < _parts.Count; i++)
        {
            var p = _parts[i];
            bool earned = i < _stage;
            bool current = i == _stage;

            // The real mesh is swapped in at the halfway point of the wash, under cover of the glow.
            bool realOn = earned || (current && colourIn > 0.5f);
            if (p.real != null && p.real.activeSelf != realOn) p.real.SetActive(realOn);

            bool ghostOn = (!earned && !current) || (current && colourIn <= 0.5f);
            if (p.ghost != null && p.ghost.activeSelf != ghostOn) p.ghost.SetActive(ghostOn);

            // Only the stage this box earned is outlined; the ones already won sit quietly in colour.
            if (p.outline != null && p.outline.gameObject.activeSelf != current)
                p.outline.gameObject.SetActive(current);
        }
    }

    private void LateUpdate()
    {
        // Glow and rays are billboards behind the model from the camera's point of view.
        var cam = Camera.main;
        if (cam == null || _glow == null) return;
        Quaternion face = Quaternion.LookRotation(transform.position - cam.transform.position, Vector3.up);
        Vector3 back = (transform.position - cam.transform.position).normalized * 0.6f;
        _glow.SetPositionAndRotation(transform.position + back, face);
        _rays.SetPositionAndRotation(transform.position + back * 1.05f, face * Quaternion.Euler(0f, 0f, Time.time * 25f));
    }

    private float Spin(float angle, float degPerSec)
    {
        angle += degPerSec * Time.deltaTime;
        _model.localRotation = Quaternion.Euler(0f, angle, 0f);
        return angle;
    }

    private void SetScale(float s)
    {
        _model.localScale = Vector3.one * s;

        // Outline width and ghost alpha are screen-space / unlit, so neither shrinks with the model on
        // its own: drive both from _Fade or they linger as a dot and a haze after the model is gone.
        float fade = Mathf.Clamp01(s);
        _block ??= new MaterialPropertyBlock();
        for (int i = 0; i < _parts.Count; i++)
        {
            SetFade(_parts[i].outline, fade);
            SetFade(_parts[i].ghostRenderer, fade);
        }

        float g = Mathf.Max(0f, s) * 2.6f;
        _glow.localScale = Vector3.one * g;
        _rays.localScale = Vector3.one * g * 1.35f;
    }

    private void SetFade(Renderer r, float fade)
    {
        if (r == null) return;
        _block ??= new MaterialPropertyBlock();
        r.GetPropertyBlock(_block);
        _block.SetFloat(FadeId, fade);
        r.SetPropertyBlock(_block);
    }

    private void SetGlow(float a)
    {
        var c = glowColor; c.a *= a; _glowRenderer.color = c;
        var r = rayColor; r.a *= a; _rayRenderer.color = r;
    }

    private static float BackOut(float x)
    {
        const float c1 = 2.2f, c3 = c1 + 1f;
        return 1f + c3 * Mathf.Pow(x - 1f, 3f) + c1 * Mathf.Pow(x - 1f, 2f);
    }

    private void EnsureVisuals()
    {
        if (_model != null) return;

        // Everything authored under the root (the model) spins/scales together under one pivot.
        _model = new GameObject("Model").transform;
        _model.SetParent(transform, false);
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            var child = transform.GetChild(i);
            if (child != _model) child.SetParent(_model, false);
        }

        CollectParts();

        if (s_glowSprite == null) s_glowSprite = MakeSprite(128, GlowAlpha);
        if (s_raySprite == null) s_raySprite = MakeSprite(256, RayAlpha);

        _glow = MakeBillboard("Glow", s_glowSprite, 0, out _glowRenderer);
        _rays = MakeBillboard("Rays", s_raySprite, -1, out _rayRenderer);
    }

    /// <summary>
    /// Read the stages off the prefab, in "Part_1_" / "Part_2_" / "Part_3_" order. A prefab with no such
    /// children is a legacy single-piece reveal: it becomes one always-coloured part, so it still plays.
    /// </summary>
    private void CollectParts()
    {
        _parts.Clear();
        var found = new List<Transform>();
        for (int i = 0; i < _model.childCount; i++)
        {
            var c = _model.GetChild(i);
            if (c.name.StartsWith("Part_")) found.Add(c);
        }
        found.Sort((a, b) => string.CompareOrdinal(a.name, b.name));

        if (found.Count == 0)
        {
            var legacyOutline = FindDeep(_model, "Outline");
            _parts.Add(new Part
            {
                root = _model,
                // No real/ghost pair to swap: a legacy piece is always drawn in its own materials.
                real = null,
                outline = legacyOutline != null ? legacyOutline.GetComponent<Renderer>() : null,
                ghost = null,
            });
            return;
        }

        foreach (var t in found)
        {
            var real = t.Find("Real");
            var ghost = t.Find("Ghost");
            var outline = real != null ? real.Find("Outline") : null;
            _parts.Add(new Part
            {
                root = t,
                real = real != null ? real.gameObject : null,
                outline = outline != null ? outline.GetComponent<Renderer>() : null,
                ghost = ghost != null ? ghost.gameObject : null,
                ghostRenderer = ghost != null ? ghost.GetComponent<Renderer>() : null,
            });
        }
    }

    private static Transform FindDeep(Transform t, string name)
    {
        foreach (var c in t.GetComponentsInChildren<Transform>(true))
            if (c.name == name) return c;
        return null;
    }

    private Transform MakeBillboard(string name, Sprite sprite, int order, out SpriteRenderer sr)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sprite;
        sr.sortingOrder = order;
        sr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        sr.receiveShadows = false;
        return go.transform;
    }

    private static float GlowAlpha(float x, float y)
    {
        float d = Mathf.Sqrt(x * x + y * y);
        float a = Mathf.Clamp01(1f - d);
        return a * a * (3f - 2f * a);
    }

    private static float RayAlpha(float x, float y)
    {
        float d = Mathf.Sqrt(x * x + y * y);
        float ang = Mathf.Atan2(y, x);
        float rays = Mathf.Pow(Mathf.Abs(Mathf.Cos(ang * 6f)), 12f);
        return rays * Mathf.Clamp01(1f - d) * Mathf.Clamp01(d * 4f);
    }

    private static Sprite MakeSprite(int size, System.Func<float, float, float> alpha)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        var px = new Color32[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float u = (x + 0.5f) / size * 2f - 1f, v = (y + 0.5f) / size * 2f - 1f;
            px[y * size + x] = new Color(1f, 1f, 1f, alpha(u, v));
        }
        tex.SetPixels32(px);
        tex.Apply(false, true);
        return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size);
    }
}
