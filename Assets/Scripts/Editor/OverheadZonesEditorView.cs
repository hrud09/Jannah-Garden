using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Makes the editor show the garden the way players see it: the Dhikr zones floating overhead are only drawn while the
/// camera is up at their height. In the game they are switched off until a flight; in the editor they stay on so they
/// can be worked on, and from the ground their clouds covered the whole sky.
///
/// Uses renderer flags that are never saved, so it can't change the scene. Turn it off with
/// Jannah/Look/Hide Overhead Zones From Below.
/// </summary>
[InitializeOnLoad]
public static class OverheadZonesEditorView
{
    private const string Menu = "Jannah/Look/Hide Overhead Zones From Below";
    private const string Pref = "Jannah.HideOverheadZones";

    private static readonly List<Renderer> Hidden = new List<Renderer>();
    private static readonly List<InstancedSceneryRenderer> Suspended = new List<InstancedSceneryRenderer>();
    private static bool hiding;

    static OverheadZonesEditorView()
    {
        RenderPipelineManager.beginCameraRendering += (_, cam) => OnCamera(cam);
        EditorApplication.playModeStateChanged += _ => Show();
        UnityEditor.SceneManagement.EditorSceneManager.sceneOpened += (_, _) => Show();
        AssemblyReloadEvents.beforeAssemblyReload += Show;
    }

    [MenuItem(Menu)]
    private static void Toggle()
    {
        EditorPrefs.SetBool(Pref, !EditorPrefs.GetBool(Pref, true));
        Show();
        SceneView.RepaintAll();
    }

    [MenuItem(Menu, true)]
    private static bool ToggleCheck()
    {
        UnityEditor.Menu.SetChecked(Menu, EditorPrefs.GetBool(Pref, true));
        return !Application.isPlaying;
    }

    private static void OnCamera(Camera cam)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;
        if (cam.cameraType != CameraType.SceneView && (cam.cameraType != CameraType.Game || cam.orthographic)) return;
        bool want = EditorPrefs.GetBool(Pref, true) && IsBelow(cam.transform.position.y);
        if (want == hiding) return;
        if (want) Hide();
        else Show();
    }

    private static OverheadZoneClouds[] zones;

    private static bool IsBelow(float height)
    {
        if (zones == null || zones.Length == 0 || zones[0] == null)
            zones = Object.FindObjectsByType<OverheadZoneClouds>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        if (zones.Length == 0) return false;
        foreach (OverheadZoneClouds z in zones) if (z != null && height > z.ClearBelow) return false;
        return true;
    }

    private static void Hide()
    {
        hiding = true;
        foreach (OverheadZoneClouds zone in zones)
        {
            if (zone == null) continue;
            foreach (Renderer r in zone.GetComponentsInChildren<Renderer>())
            {
                if (r.forceRenderingOff) continue;
                r.forceRenderingOff = true;
                Hidden.Add(r);
            }
            foreach (InstancedSceneryRenderer s in zone.GetComponentsInChildren<InstancedSceneryRenderer>())
            {
                if (s.Suspended) continue;
                s.Suspended = true;
                Suspended.Add(s);
            }
        }
    }

    private static void Show()
    {
        hiding = false;
        zones = null;
        foreach (Renderer r in Hidden) if (r != null) r.forceRenderingOff = false;
        foreach (InstancedSceneryRenderer s in Suspended) if (s != null) s.Suspended = false;
        Hidden.Clear();
        Suspended.Clear();
    }
}
