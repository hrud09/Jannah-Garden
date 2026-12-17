using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Keeps the Zikir zone (the <c>Cloud Islands</c> root in the scene) hidden while the player is in
/// Jannah Garden. It is shown only once the player chooses to fly there (<see cref="CloudIslandTravel.FlyToCloud"/>)
/// and hidden again when they are back in the garden.
///
/// The root is cached on scene load because <c>GameObject.Find</c> cannot see an inactive object.
/// </summary>
public static class ZikirZoneVisibility
{
    public const string RootName = "Cloud Islands";

    private static GameObject _root;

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
        if (_root != null) _root.SetActive(false);
    }

    /// <summary>Shows or hides the Zikir zone.</summary>
    public static void SetVisible(bool visible)
    {
        if (_root == null) _root = GameObject.Find(RootName);
        if (_root != null && _root.activeSelf != visible) _root.SetActive(visible);
    }
}
