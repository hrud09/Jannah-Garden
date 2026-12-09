using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Draws a treasure-box reward the way the reveal does it: a dark silhouette of the finished item with
/// the real artwork filled in from the bottom, as far as the tier is unlocked.
///
/// <para>The reveal panel is not the only place the reward is shown - the confirmation panel names it
/// before the box is even opened. Showing it there in full colour gives the whole thing away and makes
/// the reveal's fill look like a step backwards, so both go through this: one sprite, one fraction,
/// one reading of "this much of it is yours".</para>
///
/// <para><see cref="Apply"/> works on any existing <see cref="Image"/> in an authored prefab. It
/// repurposes that image as the silhouette and keeps one child image over it for the revealed part, so
/// no layout, anchoring or sibling order in the prefab has to change.</para>
/// </summary>
public static class TreasureRewardSilhouette
{
    private const string RevealedChildName = "Revealed Fill";

    /// <summary>The locked reading: the item's shape, dark enough to withhold its colours.</summary>
    public static readonly Color LockedColor = new Color(0.06f, 0.08f, 0.09f, 0.92f);

    /// <summary>The artwork to show for a reward, preferring the baked reveal render over the shop icon.</summary>
    public static Sprite ArtFor(TreasureBoxRewardItemData reward)
    {
        if (reward == null) return null;
        return reward.revealSprite != null ? reward.revealSprite : reward.itemIcon;
    }

    /// <summary>
    /// Points <paramref name="icon"/> at <paramref name="reward"/>'s artwork and uncovers
    /// <paramref name="fraction"/> (0-1) of it from the bottom. Returns false when the reward has no
    /// artwork at all, so the caller can hide the image as it did before.
    /// </summary>
    public static bool Apply(Image icon, TreasureBoxRewardItemData reward, float fraction)
    {
        if (icon == null) return false;

        Sprite art = ArtFor(reward);
        if (art == null)
        {
            Image stale = FindRevealed(icon);
            if (stale != null) stale.gameObject.SetActive(false);
            return false;
        }

        icon.sprite = art;
        icon.color = LockedColor;
        icon.preserveAspect = true;

        Image revealed = FindRevealed(icon) ?? CreateRevealed(icon);
        revealed.gameObject.SetActive(true);
        revealed.sprite = art;
        revealed.preserveAspect = icon.preserveAspect;
        revealed.fillAmount = Mathf.Clamp01(fraction);
        return true;
    }

    /// <summary>Convenience for callers that know the counts rather than the fraction.</summary>
    public static bool Apply(Image icon, TreasureBoxRewardItemData reward, int openedCount, int total)
    {
        return Apply(icon, reward, total > 0 ? (float)openedCount / total : 0f);
    }

    private static Image FindRevealed(Image icon)
    {
        Transform t = icon.transform.Find(RevealedChildName);
        return t != null ? t.GetComponent<Image>() : null;
    }

    private static Image CreateRevealed(Image icon)
    {
        var go = new GameObject(RevealedChildName, typeof(RectTransform));
        go.layer = icon.gameObject.layer;
        go.transform.SetParent(icon.transform, false);

        var rect = go.GetComponent<RectTransform>();
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;

        var image = go.AddComponent<Image>();
        image.color = Color.white;
        image.raycastTarget = false;
        image.type = Image.Type.Filled;
        image.fillMethod = Image.FillMethod.Vertical;
        image.fillOrigin = (int)Image.OriginVertical.Bottom;
        return image;
    }
}
