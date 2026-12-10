using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Who is currently holding the bottom strip of the screen.
///
/// <para>Panels that live along the bottom edge — the paving tray and its laying bar, the tutorial's
/// instruction panel, the placed-item actions — claim this while they are on screen. The toast
/// reads it to decide which edge to arrive from, so a message never lands behind or on top of a
/// panel the player is in the middle of using.</para>
///
/// <para>Claims are counted, not boolean: two panels may overlap, and the strip is only free again
/// once the last one has let go. A claim is keyed by its owner, so claiming twice is harmless and a
/// panel that is destroyed without releasing cannot wedge the count (see <see cref="Prune"/>).</para>
/// </summary>
public static class BottomScreenUI
{
    private static readonly List<Object> Owners = new List<Object>();

    /// <summary>True while any panel is holding the bottom of the screen.</summary>
    public static bool IsOccupied
    {
        get
        {
            Prune();
            return Owners.Count > 0;
        }
    }

    /// <summary>Takes the bottom strip for <paramref name="owner"/>. Safe to call repeatedly.</summary>
    public static void Claim(Object owner)
    {
        if (owner == null) return;
        Prune();
        if (!Owners.Contains(owner)) Owners.Add(owner);
    }

    /// <summary>Gives the bottom strip back. Safe to call when nothing was claimed.</summary>
    public static void Release(Object owner)
    {
        if (owner == null) return;
        Owners.Remove(owner);
        Prune();
    }

    /// <summary>Claims or releases in one call, for panels that toggle a root on and off.</summary>
    public static void Set(Object owner, bool occupied)
    {
        if (occupied) Claim(owner);
        else Release(owner);
    }

    /// <summary>Drops owners that have been destroyed, so a leaked claim cannot outlive its panel.</summary>
    private static void Prune()
    {
        for (int i = Owners.Count - 1; i >= 0; i--)
            if (Owners[i] == null) Owners.RemoveAt(i);
    }
}
