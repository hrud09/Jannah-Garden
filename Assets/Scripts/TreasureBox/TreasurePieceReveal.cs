using System.Collections;
using UnityEngine;

/// <summary>
/// The showcase for a treasure-box reward piece (trunk / branches / leaves) as it bursts out of an
/// opened box: it rises, pops in with an overshoot, hovers and spins slowly in front of a gold glow
/// and light rays that always face the camera, then shrinks away. It runs on the piece itself, so it
/// keeps playing after the box despawns. Pieces are pooled, so <see cref="Play"/> resets everything.
/// Built onto each piece prefab by Editor/TreasureBoxPuzzlePieceBuilder.
/// </summary>
public class TreasurePieceReveal : MonoBehaviour
{
    [SerializeField] private float riseHeight = 2.6f;
    [SerializeField] private float riseDuration = 1.2f;
    [SerializeField] private float holdDuration = 4.4f;
    [SerializeField] private float outroDuration = 0.7f;
    [SerializeField] private Color glowColor = new Color(1f, 0.82f, 0.35f, 0.85f);
    [SerializeField] private Color rayColor = new Color(1f, 0.93f, 0.6f, 0.45f);

    /// <summary>Total on-screen time, so callers can despawn the piece after it.</summary>
    public float TotalDuration => riseDuration + holdDuration + outroDuration;

    private static Sprite s_glowSprite, s_raySprite;

    private Transform _glow, _rays, _model;
    private SpriteRenderer _glowRenderer, _rayRenderer;
    private Coroutine _running;
    private Renderer _outline;
    private MaterialPropertyBlock _outlineBlock;
    private static readonly int FadeId = Shader.PropertyToID("_Fade");

    public void Play(Vector3 origin)
    {
        EnsureVisuals();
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

        // Showcase: gentle bob and slow spin so every side of the part is seen.
        t = 0f;
        while (t < holdDuration)
        {
            t += Time.deltaTime;
            transform.position = top + Vector3.up * (Mathf.Sin(t * 2.4f) * 0.12f);
            SetScale(1f + Mathf.Sin(t * 4f) * 0.03f);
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

    private void LateUpdate()
    {
        // Glow and rays are billboards behind the piece from the camera's point of view.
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
        // Outline width is in screen space, so shrink it with the piece or it lingers as a dot.
        if (_outline != null)
        {
            _outlineBlock ??= new MaterialPropertyBlock();
            _outline.GetPropertyBlock(_outlineBlock);
            _outlineBlock.SetFloat(FadeId, Mathf.Clamp01(s));
            _outline.SetPropertyBlock(_outlineBlock);
        }
        float g = Mathf.Max(0f, s) * 2.6f;
        _glow.localScale = Vector3.one * g;
        _rays.localScale = Vector3.one * g * 1.35f;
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

        // Everything authored under the root (the mesh) spins/scales together under one pivot.
        _model = new GameObject("Model").transform;
        _model.SetParent(transform, false);
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            var child = transform.GetChild(i);
            if (child != _model) child.SetParent(_model, false);
        }

        var outlineTf = FindDeep(_model, "Outline");
        if (outlineTf != null) _outline = outlineTf.GetComponent<Renderer>();

        if (s_glowSprite == null) s_glowSprite = MakeSprite(128, GlowAlpha);
        if (s_raySprite == null) s_raySprite = MakeSprite(256, RayAlpha);

        _glow = MakeBillboard("Glow", s_glowSprite, 0, out _glowRenderer);
        _rays = MakeBillboard("Rays", s_raySprite, -1, out _rayRenderer);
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
