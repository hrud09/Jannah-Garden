using System;
using UnityEngine;

/// <summary>
/// Helper for rewarded ads used by riding features (such as Auto Travel, Cloud Island Travel, and Jungle Orb Run).
/// Mounting an animal itself is always free and never prompts for an ad.
/// </summary>
public static class RideAdGate
{
    /// <summary>
    /// Mounts <paramref name="animal"/> directly without any ad prompt.
    /// </summary>
    public static void Request(GrazingAnimal animal, Func<bool> mount)
    {
        if (animal == null || mount == null) return;
        mount();
    }

    /// <summary>
    /// Plays a rewarded ad through the game's ad service (LevelPlay on device, the fake ad panel in the
    /// Editor). <paramref name="done"/> hears whether it was watched through.
    /// </summary>
    public static void ShowAd(Action<bool> done)
    {
        IAdService ads = AdServiceBootstrap.Service;
        if (ads == null)
        {
            done?.Invoke(true);
            return;
        }
        ads.ShowRewardedAd(earned => done?.Invoke(earned));
    }
}
