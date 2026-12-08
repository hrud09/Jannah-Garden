using TMPro;
using UnityEngine;
using System.Collections;
using DG.Tweening;

public class TreasureBox : MonoBehaviour
{

    public TreasureBoxData boxData;
    [Header("Meshes to Outline")]
    public Renderer[] meshes;

    private Material[] instancedMaterials;
    private bool isOutlineEnabled = false;


    [Header("UI References")]
    public TMP_Text nameText;
    [HideInInspector] public TreasureBoxTier tier;
    [HideInInspector] public int slotIndex;
    public Transform treasureBoxCanvas;

    [Header("Box Open Settings")]
    public GameObject boxLid;
    public float boxRiseHeight;
    public GameObject openingVFXPrefab;
    public GameObject vfxObject;

    private Quaternion _initialLidRot;
    private Vector3 _initialScale;
    private Camera _cachedCamera;

    private void Awake()
    {
        if (boxLid != null)
        {
            _initialLidRot = boxLid.transform.localRotation;
        }
        _initialScale = transform.localScale;
    }

    private void Start()
    {
        // Cache instanced materials to avoid cloning materials repeatedly at runtime.
        // Reading renderer.material in Unity automatically clones the material to prevent
        // changes from affecting other objects using the same shared material.
        if (meshes != null)
        {
            instancedMaterials = new Material[meshes.Length];
            for (int i = 0; i < meshes.Length; i++)
            {
                if (meshes[i] != null)
                {
                    instancedMaterials[i] = meshes[i].material;
                }
            }
        }
    }

    private void LateUpdate()
    {
        // Make the canvas face the camera
        if (treasureBoxCanvas != null)
        {
            if (_cachedCamera == null) _cachedCamera = Camera.main;
            if (_cachedCamera != null)
            {
                treasureBoxCanvas.LookAt(_cachedCamera.transform);
            }
        }
    }

    /// <summary>
    /// Configures the outline pass and shader keywords on cached materials.
    /// Compatible with OmniShade URP shader properties.
    /// </summary>
    public void SetOutline(bool enable)
    {
        if (isOutlineEnabled == enable) return;
        isOutlineEnabled = enable;

        if (instancedMaterials == null) return;

        foreach (Material mat in instancedMaterials)
        {
            if (mat == null) continue;

            // Set URP outline toggle float property
            mat.SetFloat("_Outline", enable ? 1f : 0f);

            // Enable or disable the shader pass ("SRPDefaultUnlit" for URP, "Always" for Built-in)
            string outlinePassName = mat.shader.name.Contains("URP") ? "SRPDefaultUnlit" : "Always";
            mat.SetShaderPassEnabled(outlinePassName, enable);

            // Set OmniShade keywords corresponding to outline status
            if (enable)
            {
                mat.EnableKeyword("OUTLINE");
                mat.DisableKeyword("OUTLINE_PASS_DISABLED");
            }
            else
            {
                mat.DisableKeyword("OUTLINE");
                mat.EnableKeyword("OUTLINE_PASS_DISABLED");
            }

            // Adjust stencils if Interior Outlines is set to Hide (value 6)
            if (mat.HasProperty("_OutlineComp") && mat.GetInt("_OutlineComp") == 6)
            {
                if (mat.HasProperty("_OutlineGroup") && mat.GetInt("_OutlineGroup") == 0)
                {
                    mat.SetInt("_OutlineGroup", 1);
                }
                mat.SetInt("_OutlinePass", enable ? 2 : 0);
            }
            else
            {
                mat.SetInt("_OutlinePass", 0);
            }
        }
    }

    private void OnDestroy()
    {
        // Destroy instanced materials to prevent memory leaks when the object is destroyed
        if (instancedMaterials != null)
        {
            foreach (Material mat in instancedMaterials)
            {
                if (mat != null)
                {
                    Destroy(mat);
                }
            }
        }
    }

    private void OnDisable()
    {
        // Reset state when returned to the object pool
        transform.DOKill();
        transform.localScale = _initialScale;
        
        if (boxLid != null)
        {
            boxLid.transform.localRotation = _initialLidRot;
        }
        
        if (vfxObject != null)
        {
            vfxObject.SetActive(true);
        }
    }

    /// <summary>Seconds the box rattles before it bursts open (callers delay despawn and coins by it).</summary>
    public const float RattleDuration = 0.35f;

    /// <summary>
    /// Opens the box and shows the reward. <paramref name="rewardStage"/> is this box's 0-based slot in
    /// its tier: the reveal draws the whole reward model and colours in that many of its parts, so the
    /// player sees the finished thing from box 1 and watches it fill in.
    /// </summary>
    public IEnumerator PlayOpenAnimation(GameObject puzzlePiecePrefab = null, int rewardStage = 0)
    {
        if (vfxObject != null)
        {
            vfxObject.SetActive(false);
        }

        // Anticipation: the box rattles harder and harder for a moment before it bursts open.
        Quaternion rattleRest = transform.rotation;
        float rattle = 0f;
        while (rattle < RattleDuration)
        {
            rattle += Time.deltaTime;
            float k = Mathf.Clamp01(rattle / RattleDuration);
            float amplitude = Mathf.Lerp(3f, 12f, k * k);
            transform.rotation = rattleRest * Quaternion.Euler(
                Mathf.Sin(rattle * 70f) * amplitude * 0.4f, 0f, Mathf.Sin(rattle * 55f) * amplitude);
            yield return null;
        }
        transform.rotation = rattleRest;

        if (openingVFXPrefab != null)
        {
            Objectpool.Instance.Spawn(openingVFXPrefab, transform.position, Quaternion.identity);
        }

        float duration = 1.5f;
        float elapsed = 0f;

        Vector3 startPos = transform.position;
        Vector3 endPos = startPos + Vector3.up * (boxRiseHeight > 0 ? boxRiseHeight : 2f);
        Vector3 startScale = transform.localScale;

        Quaternion startRot = transform.rotation;
        
        Quaternion lidStartRot = boxLid != null ? boxLid.transform.localRotation : Quaternion.identity;
        // Assume lid opens by rotating -110 on X local axis for an exaggerated open
        Quaternion lidEndRot = boxLid != null ? lidStartRot * Quaternion.Euler(-110f, 0, 0) : Quaternion.identity;

        GameObject spawnedPiece = null;

        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            float t = elapsed / duration;

            // 1. Position: Anticipation (dip down) then elastic overshoot upwards
            float posT = 0f;
            if (t < 0.2f)
            {
                // Anticipation dip
                posT = Mathf.Lerp(0, -0.1f, Mathf.Sin(t / 0.2f * Mathf.PI));
            }
            else
            {
                // Elastic overshoot rise
                float rt = (t - 0.2f) / 0.8f; 
                posT = 1f - Mathf.Exp(-5f * rt) * Mathf.Cos(12f * rt);
            }
            transform.position = Vector3.LerpUnclamped(startPos, endPos, posT);

            // 2. Rotation: Smooth start, fast middle, smooth end (EaseInOut)
            float rotT = t < 0.5f ? 4f * t * t * t : 1f - Mathf.Pow(-2f * t + 2f, 3f) / 2f;
            transform.rotation = startRot * Quaternion.Euler(0, 1080f * rotT, 0);

            // 3. Scale: Squash and stretch
            float scaleY = 1f;
            float scaleXZ = 1f;
            if (t < 0.2f)
            {
                // Squash down before jumping
                scaleY = Mathf.Lerp(1f, 0.7f, Mathf.Sin(t / 0.2f * Mathf.PI));
                scaleXZ = Mathf.Lerp(1f, 1.2f, Mathf.Sin(t / 0.2f * Mathf.PI));
            }
            else if (t < 0.6f)
            {
                // Stretch up while rising fast
                float stretchT = (t - 0.2f) / 0.4f;
                scaleY = Mathf.Lerp(1f, 1.3f, Mathf.Sin(stretchT * Mathf.PI));
                scaleXZ = Mathf.Lerp(1f, 0.8f, Mathf.Sin(stretchT * Mathf.PI));
            }
            transform.localScale = new Vector3(startScale.x * scaleXZ, startScale.y * scaleY, startScale.z * scaleXZ);

            // 4. Lid: Open with an elastic bounce
            if (boxLid != null && t > 0.3f)
            {
                float lidT = (t - 0.3f) / 0.7f;
                float elasticT = 1f - Mathf.Exp(-8f * lidT) * Mathf.Cos(15f * lidT);
                boxLid.transform.localRotation = Quaternion.LerpUnclamped(lidStartRot, lidEndRot, elasticT);
            }

            // 5. Reveal the reward piece; it runs its own showcase so it outlives the box.
            if (puzzlePiecePrefab != null && t > 0.4f && spawnedPiece == null)
            {
                spawnedPiece = Objectpool.Instance.Spawn(puzzlePiecePrefab, startPos, Quaternion.identity);
                var reveal = spawnedPiece.GetComponent<TreasurePieceReveal>();
                if (reveal == null) reveal = spawnedPiece.AddComponent<TreasurePieceReveal>();
                reveal.Play(startPos, rewardStage);
                Objectpool.Instance.Despawn(spawnedPiece, reveal.TotalDuration + 0.1f);
            }

            yield return null;
        }

        // Final snap to ensure precision at the end of the animation
        transform.position = endPos;
        transform.rotation = startRot * Quaternion.Euler(0, 1080f, 0);
        transform.localScale = startScale;
        if (boxLid != null)
        {
            boxLid.transform.localRotation = lidEndRot;
        }
    }

    public IEnumerator PlayShowAnimation()
    {
        float totalDuration = 5f;
        float elapsed = 0f;
        Vector3 startPos = transform.position;
        Quaternion startRot = transform.rotation;
        float riseHeight = boxRiseHeight > 0 ? boxRiseHeight : 2f;

        while (elapsed < totalDuration)
        {
            elapsed += Time.deltaTime;
            
            // 1 bounce per second
            float t = elapsed % 1f;
            float height = Mathf.Sin(t * Mathf.PI) * riseHeight;
            
            transform.position = startPos + Vector3.up * height;
            transform.Rotate(Vector3.up, 720f * Time.deltaTime, Space.World);

            yield return null;
        }

        transform.position = startPos;
        transform.rotation = startRot;
    }
}
