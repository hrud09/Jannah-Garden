using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Lightweight 2D icon rendered exclusively by the Minimap camera on the 'Minimap' layer.
/// Attach to the Player, Treasure Boxes, Landmarks/Shops/Portals, or Placed Items/Trees.
/// </summary>
public class MinimapIcon : MonoBehaviour
{
    private const string MinimapLayerName = "Minimap";
    private static readonly Quaternion FlatUpRotation = Quaternion.Euler(90f, 0f, 0f);

    [Header("Icon Visuals")]
    [SerializeField] private Sprite iconSprite;
    [SerializeField] private Color iconColor = Color.white;
    [SerializeField, Min(0.05f)] private float iconScale = 2f;
    [Tooltip("Height above this object's pivot (or world Y if useFixedWorldY is enabled).")]
    [SerializeField] private float heightOffset = 5f;
    [Tooltip("Keep all icons at a consistent world Y height above the baked map sprite.")]
    [SerializeField] private bool useFixedWorldY = true;
    [SerializeField] private float fixedWorldY = 5f;
    [Tooltip("Higher values draw on top of lower values. Baked map uses -100; Player should be highest (e.g. 50).")]
    [SerializeField] private int sortingOrder = 10;

    [Header("Orientation")]
    [Tooltip("Enable for the Player arrow so it turns with the player. Disable for static icons (chests, landmarks, trees).")]
    [SerializeField] private bool rotateWithTarget = false;

    [Header("Treasure Box Auto-Tint")]
    [Tooltip("If attached to a TreasureBox, automatically tint the icon based on its TreasureBoxTier.")]
    [SerializeField] private bool autoTintFromTreasureBox = true;

    private GameObject iconObject;
    private SpriteRenderer spriteRenderer;

    private void Awake()
    {
        CreateOrUpdateIcon();
    }

    private void Start()
    {
        if (autoTintFromTreasureBox)
        {
            ApplyTreasureBoxTierTint();
        }
    }

    private void OnEnable()
    {
        if (iconObject != null) iconObject.SetActive(true);
    }

    private void OnDisable()
    {
        if (iconObject != null) iconObject.SetActive(false);
    }

    private void LateUpdate()
    {
        if (iconObject == null) return;

        Transform t = iconObject.transform;
        if (useFixedWorldY)
        {
            Vector3 pos = transform.position;
            t.position = new Vector3(pos.x, fixedWorldY, pos.z);
        }

        if (rotateWithTarget)
        {
            float yaw = transform.eulerAngles.y;
            t.rotation = Quaternion.Euler(90f, yaw, 0f);
        }
        else
        {
            t.rotation = FlatUpRotation;
        }
    }

    /// <summary>
    /// Updates the sprite and color at runtime.
    /// </summary>
    public void SetIcon(Sprite sprite, Color color)
    {
        iconSprite = sprite;
        iconColor = color;
        if (spriteRenderer != null)
        {
            spriteRenderer.sprite = iconSprite;
            spriteRenderer.color = iconColor;
        }
    }

    private void CreateOrUpdateIcon()
    {
        if (iconObject == null)
        {
            iconObject = new GameObject("__MinimapIcon");
            iconObject.transform.SetParent(transform, false);
        }

        int minimapLayer = LayerMask.NameToLayer(MinimapLayerName);
        if (minimapLayer >= 0)
        {
            iconObject.layer = minimapLayer;
        }

        Transform t = iconObject.transform;
        t.localPosition = new Vector3(0f, heightOffset, 0f);
        t.rotation = FlatUpRotation;
        t.localScale = Vector3.one * iconScale;

        spriteRenderer = iconObject.GetComponent<SpriteRenderer>();
        if (spriteRenderer == null)
        {
            spriteRenderer = iconObject.AddComponent<SpriteRenderer>();
        }

        spriteRenderer.sprite = iconSprite;
        spriteRenderer.color = iconColor;
        spriteRenderer.sortingOrder = sortingOrder;
        spriteRenderer.shadowCastingMode = ShadowCastingMode.Off;
        spriteRenderer.receiveShadows = false;
    }

    private void ApplyTreasureBoxTierTint()
    {
        TreasureBox box = GetComponent<TreasureBox>();
        if (box == null || spriteRenderer == null) return;

        switch (box.tier)
        {
            case TreasureBoxTier.Silver:
                spriteRenderer.color = new Color(0.82f, 0.86f, 0.92f, 1f);
                break;
            case TreasureBoxTier.Gold:
                spriteRenderer.color = new Color(1f, 0.84f, 0.22f, 1f);
                break;
            case TreasureBoxTier.Platinum:
                spriteRenderer.color = new Color(0.70f, 0.95f, 1f, 1f);
                break;
            case TreasureBoxTier.Diamond:
                spriteRenderer.color = new Color(0.45f, 0.78f, 1f, 1f);
                break;
        }
    }
}
