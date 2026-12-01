using UnityEngine;
using UnityEngine.UI;
using TMPro;

public class InventoryItemUI : MonoBehaviour
{
    [Header("UI Component References")]
    public Image itemIcon;
    public TMP_Text itemNameText;
    public TMP_Text itemDescriptionText;
    public TMP_Text itemQuantityText;
    public Image itemBackgroundImg;
    public Image itemIconBackgroundImg;

    [Header("State Visual References")]
    [Tooltip("Icon drawn inside the locked overlay, so a locked card still shows what it is. " +
             "Sits above the opaque locked background, which would otherwise hide itemIcon.")]
    public Image lockedIcon;
    [Tooltip("Tint applied to lockedIcon - dimmed and semi-transparent so it reads as unavailable.")]
    public Color lockedIconTint = new Color(0.5f, 0.5f, 0.5f, 0.55f);
    public GameObject[] lockedVisuals;
    public GameObject[] unlockedVisuals;

    public TreasureBoxRewardItemData RewardItemData { get; private set; }
    public int QuantityOwned { get; private set; }

    /// <summary>
    /// Initializes the UI components with the values from a TreasureBoxRewardItemData asset,
    /// the quantity owned, and optional background overrides.
    /// </summary>
    public void Initialize(TreasureBoxRewardItemData data, int quantityOwned, Sprite customBackground = null, Sprite customIconBackground = null)
    {
        if (data == null) return;
        RewardItemData = data;
        QuantityOwned = quantityOwned;

        if (itemIcon != null && data.itemIcon != null)
        {
            itemIcon.sprite = data.itemIcon;
        }

        if (lockedIcon != null && data.itemIcon != null)
        {
            lockedIcon.sprite = data.itemIcon;
            lockedIcon.color = lockedIconTint;
        }

        ApplyNameAndDescription(data.LocalizedName, data.LocalizedDescription);

        if (itemQuantityText != null)
        {
            // Null-guarded like every other LocalizationManager read on this path: cards can be built
            // before the manager's BeforeSceneLoad bootstrap has run, and an NRE here would abort
            // InGameShopManager's whole inventory-spawn loop (see EnsureItemsSpawned) rather than just
            // this one label.
            LocalizationManager loc = LocalizationManager.Instance;
            itemQuantityText.text = loc != null ? loc.Get("common.quantity_format", quantityOwned) : $"x{quantityOwned}";
        }

        if (itemBackgroundImg != null && customBackground != null)
        {
            itemBackgroundImg.sprite = customBackground;
        }

        if (itemIconBackgroundImg != null && customIconBackground != null)
        {
            itemIconBackgroundImg.sprite = customIconBackground;
        }

        RefreshVisualState();
    }

    private void OnEnable()
    {
        if (PlayerXPManager.Instance != null)
        {
            PlayerXPManager.Instance.OnXPChanged += HandleXPChanged;
        }
        LocalizationManager.OnLocaleChanged += RefreshLocalizedLabels;
        RefreshLocalizedLabels();
    }

    private void OnDisable()
    {
        if (PlayerXPManager.Instance != null)
        {
            PlayerXPManager.Instance.OnXPChanged -= HandleXPChanged;
        }
        LocalizationManager.OnLocaleChanged -= RefreshLocalizedLabels;
    }

    private void HandleXPChanged(int newLevel, float currentXP, float xpToNextLevel)
    {
        RefreshVisualState();
    }

    /// <summary>Re-applies the bound reward's localized name/description — see ShopItemUI's identical
    /// pattern for why this needs to run on enable and on every locale change, not just Initialize().</summary>
    private void RefreshLocalizedLabels()
    {
        if (RewardItemData != null) ApplyNameAndDescription(RewardItemData.LocalizedName, RewardItemData.LocalizedDescription);
    }

    /// <summary>Shapes and assigns the name/description labels for the active locale (RTL mirroring,
    /// Arabic/Urdu joining, Bengali HarfBuzz rendering) instead of a raw <c>.text =</c> assignment.</summary>
    private void ApplyNameAndDescription(string name, string description)
    {
        if (itemNameText != null && !string.IsNullOrEmpty(name)) LocalizedRendering.SetText(itemNameText, name);
        if (itemDescriptionText != null && !string.IsNullOrEmpty(description)) LocalizedRendering.SetText(itemDescriptionText, description);
    }

    public void RefreshVisualState()
    {
        if (RewardItemData == null) return;

        bool isLevelLocked = QuantityOwned <= 0 && PlayerXPManager.Instance != null
            && PlayerXPManager.Instance.xpLevel < RewardItemData.unlockXPLevel;

        if (lockedIcon != null)
        {
            // The locked overlay hides itemIcon entirely, so mirror the sprite here and only show it
            // while locked - otherwise the faded copy would double up on the unlocked icon.
            lockedIcon.enabled = isLevelLocked && lockedIcon.sprite != null;
        }

        if (lockedVisuals != null)
        {
            foreach (var go in lockedVisuals)
            {
                if (go != null) go.SetActive(isLevelLocked);
            }
        }
        
        if (unlockedVisuals != null)
        {
            foreach (var go in unlockedVisuals)
            {
                if (go != null) go.SetActive(!isLevelLocked);
            }
        }
    }
}
