using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Keeps the Dhikr zone (the <c>Cloud Islands</c> root in the scene) hidden while the player is in
/// Jannah Garden. It is shown only once the player chooses to fly there (<see cref="CloudIslandTravel.FlyToCloud"/>)
/// and hidden again when they are back in the garden.
///
/// The root is cached on scene load because <c>GameObject.Find</c> cannot see an inactive object.
/// </summary>
public static class DhikrZoneVisibility
{
    /// <summary>Root of Dhikr Zone 1 (the floating Cloud Islands).</summary>
    public const string RootName = "Cloud Islands";

    /// <summary>Root of Dhikr Zone 2 (the Blossom Orchard valley, built by BlossomOrchardBuilder).</summary>
    public const string Zone2RootName = "Blossom Orchard";

    private static GameObject _root;
    private static GameObject _root2;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Init()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
        Capture();
    }

    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => Capture();

    private static void Capture()
    {
        if (_root == null) _root = GameObject.Find(RootName);
        if (_root2 == null) _root2 = GameObject.Find(Zone2RootName);
        if (_root != null) _root.SetActive(false);
        if (_root2 != null) _root2.SetActive(false);
    }

    /// <summary>The root of the given zone, found even while it is hidden.</summary>
    public static GameObject RootOf(CloudIslandTravel.Zone zone)
    {
        if (zone == CloudIslandTravel.Zone.Zone2)
        {
            if (_root2 == null) _root2 = GameObject.Find(Zone2RootName);
            return _root2;
        }
        if (_root == null) _root = GameObject.Find(RootName);
        return _root;
    }

    /// <summary>
    /// Shows the zone being travelled to (<see cref="CloudIslandTravel.ActiveZone"/>) and keeps the other hidden,
    /// or hides every Dhikr zone.
    /// </summary>
    public static void SetVisible(bool visible)
    {
        GameObject one = RootOf(CloudIslandTravel.Zone.Zone1);
        GameObject two = RootOf(CloudIslandTravel.Zone.Zone2);
        bool showTwo = visible && CloudIslandTravel.ActiveZone == CloudIslandTravel.Zone.Zone2;
        bool showOne = visible && !showTwo;
        if (one != null && one.activeSelf != showOne) one.SetActive(showOne);
        if (two != null && two.activeSelf != showTwo) two.SetActive(showTwo);
    }
}
