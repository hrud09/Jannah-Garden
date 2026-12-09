using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Builds or refreshes <see cref="TreasureRevealSkin"/> in Resources from the Jannah UI kit, so the
/// runtime-built reveal panel draws with the same plates, ribbons and buttons as every authored panel.
/// Run it again after the kit is regenerated; it overwrites the fields and keeps the asset.
/// </summary>
public static class TreasureRevealSkinBuilder
{
    private const string KitFolder = "Assets/2D Assets/UI/Jannah UI Kit";
    private const string AssetPath = "Assets/Resources/TreasureRevealSkin.asset";

    [MenuItem("Jannah/Treasure Box/Build Reveal Skin")]
    public static void Build()
    {
        var skin = AssetDatabase.LoadAssetAtPath<TreasureRevealSkin>(AssetPath);
        bool creating = skin == null;
        if (creating) skin = ScriptableObject.CreateInstance<TreasureRevealSkin>();

        skin.scrim = Kit("jg_scrim");
        skin.panel = Kit("jg_panel");
        skin.inset = Kit("jg_inset");
        skin.frame = Kit("jg_frame_window");
        skin.ribbon = Kit("jg_ribbon_gold");
        skin.medallion = Kit("jg_deco_medallion");
        skin.divider = Kit("jg_deco_divider");
        skin.sliderTrack = Kit("jg_slider_track");
        skin.sliderFill = Kit("jg_slider_fill");
        skin.buttonPrimary = Kit("jg_btn_gold");
        skin.buttonSecondary = Kit("jg_btn_sage");

        if (creating)
        {
            Directory.CreateDirectory("Assets/Resources");
            AssetDatabase.CreateAsset(skin, AssetPath);
        }

        EditorUtility.SetDirty(skin);
        AssetDatabase.SaveAssets();
        Debug.Log("[TreasureRevealSkinBuilder] " + (creating ? "Created " : "Refreshed ") + AssetPath + ".");
    }

    private static Sprite Kit(string name)
    {
        var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(KitFolder + "/" + name + ".png");
        if (sprite == null)
            Debug.LogWarning("[TreasureRevealSkinBuilder] Missing kit sprite '" + name + "' in " + KitFolder + ".");
        return sprite;
    }
}
