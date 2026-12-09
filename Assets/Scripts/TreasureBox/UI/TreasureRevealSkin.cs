using UnityEngine;

/// <summary>
/// The Jannah UI kit sprites the treasure reward reveal draws itself from.
///
/// <para>The reveal panel builds its own hierarchy at runtime, so it cannot pick sprites out of
/// "Assets/2D Assets/UI/Jannah UI Kit" the way the editor restyle tools do - nothing outside
/// Resources is addressable from a running build. This asset is the bridge: one ScriptableObject in
/// Resources holding references to the same kit sprites every other panel in the game uses, so the
/// reveal is ornate jade and gold like the rest of the UI rather than flat rectangles.</para>
///
/// <para>Create or refresh it from <c>Jannah/Treasure Box/Build Reveal Skin</c>, which fills every
/// field from the kit folder by name. Each field is optional: a missing sprite falls back to a plain
/// tinted rect, so the panel still works in a project where the kit has moved.</para>
/// </summary>
public class TreasureRevealSkin : ScriptableObject
{
    public const string ResourcePath = "TreasureRevealSkin";

    [Header("Surfaces")]
    [Tooltip("Full-screen dimmer behind the panel (jg_scrim).")]
    public Sprite scrim;
    [Tooltip("The panel plate itself (jg_panel).")]
    public Sprite panel;
    [Tooltip("Recessed plate the reward is shown on (jg_inset).")]
    public Sprite inset;
    [Tooltip("Ornate window frame drawn around the reward (jg_frame_window).")]
    public Sprite frame;

    [Header("Decor")]
    [Tooltip("Gold ribbon behind the tier name (jg_ribbon_gold).")]
    public Sprite ribbon;
    [Tooltip("Rosette straddling the panel's top edge (jg_deco_medallion).")]
    public Sprite medallion;
    [Tooltip("Gold vine flourish under the reward (jg_deco_divider).")]
    public Sprite divider;

    [Header("Progress")]
    public Sprite sliderTrack;
    public Sprite sliderFill;

    [Header("Buttons")]
    [Tooltip("Claim, at the end of a finished set (jg_btn_gold).")]
    public Sprite buttonPrimary;
    [Tooltip("Continue, while the set is still unfinished (jg_btn_sage).")]
    public Sprite buttonSecondary;

    private static TreasureRevealSkin _cached;
    private static bool _looked;

    /// <summary>The skin asset, or null when it has not been built yet.</summary>
    public static TreasureRevealSkin Load()
    {
        if (_looked && _cached != null) return _cached;
        _looked = true;
        _cached = Resources.Load<TreasureRevealSkin>(ResourcePath);
        if (_cached == null)
            Debug.LogWarning("[TreasureRevealSkin] No Resources/" + ResourcePath +
                             ".asset - the reveal panel will draw with plain plates. " +
                             "Build it from Jannah/Treasure Box/Build Reveal Skin.");
        return _cached;
    }
}
