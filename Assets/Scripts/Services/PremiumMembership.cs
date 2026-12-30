using System;
using UnityEngine;

/// <summary>
/// Whether the player is a premium member. The only place the game keeps that answer.
///
/// Flutter owns subscriptions, so it alone decides: <c>FlutterBridge</c> calls <see cref="Set"/> when
/// UPDATE_PREMIUM_STATUS arrives. Premium players never see an ad or an ad icon, and everything that
/// costs other players a rewarded ad is free. Items priced in Noor Coins still cost Noor Coins.
///
/// Starts false on every launch and is never saved, so a lapsed membership or a different account
/// cannot inherit an old answer.
/// </summary>
public static class PremiumMembership
{
    public static bool IsPremium { get; private set; }

    /// <summary>
    /// Fires when the status changes, so anything already on screen can redraw. Texts need nothing more
    /// than a re-read: <see cref="LocalizationManager"/> prefers a key's ".premium" version for members.
    /// </summary>
    public static event Action OnChanged;

    public static void Set(bool premium)
    {
        if (IsPremium == premium) return;

        IsPremium = premium;
        Debug.Log($"[PremiumMembership] Premium is now {(premium ? "ON — ads are off" : "OFF")}.");
        OnChanged?.Invoke();
    }

    // Statics survive play sessions when domain reload is disabled.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        IsPremium = false;
        OnChanged = null;
    }
}

/// <summary>
/// The ad service premium members get: never shows anything and always grants the reward.
/// Handed out by <see cref="AdServiceBootstrap.Service"/>.
/// </summary>
public class PremiumAdService : IAdService
{
    public bool IsAdReady => true;

    public void ShowRewardedAd(Action<bool> onComplete) => onComplete?.Invoke(true);
}
