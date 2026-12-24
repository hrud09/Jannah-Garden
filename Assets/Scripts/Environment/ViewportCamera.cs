#if UNITY_EDITOR
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Look around in Play mode with the Scene view controls. Editor only: never in a build, and nothing is saved in a scene.
/// Starts by itself in scenes without a player; F8 turns it on or off anywhere.
/// Right mouse: look, with WASD to move, Q/E down/up, Shift faster, wheel to change speed.
/// Wheel: zoom. Middle mouse: pan. Alt + left mouse: orbit.
/// </summary>
public class ViewportCamera : MonoBehaviour
{
    private const float LookSpeed = 0.12f, OrbitDistance = 15f;

    private Camera view, replaced;
    private float speed = 10f, yaw, pitch;
    private Vector3 velocity, pivot;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        var go = new GameObject("Viewport Camera (F8)");
        DontDestroyOnLoad(go);
        go.AddComponent<ViewportCamera>();
    }

    private void Start()
    {
        if (Camera.main != null && !FindObjectsByType<CharacterController>(FindObjectsSortMode.None).Any()
            && !FindObjectsByType<PlayerInput>(FindObjectsSortMode.None).Any()) TurnOn();
    }

    private void TurnOn()
    {
        replaced = Camera.main;
        if (replaced == null) return;
        view = new GameObject("View") { tag = "MainCamera" }.AddComponent<Camera>();
        view.transform.SetParent(transform);
        view.CopyFrom(replaced);
        var from = replaced.GetUniversalAdditionalCameraData();
        var to = view.GetUniversalAdditionalCameraData();
        to.renderPostProcessing = from.renderPostProcessing;
        to.antialiasing = from.antialiasing;
        to.requiresDepthOption = from.requiresDepthOption;
        to.requiresColorOption = from.requiresColorOption;
        to.volumeLayerMask = from.volumeLayerMask;
        replaced.enabled = false;

        // Start where the Scene view is looking from.
        SceneView scene = SceneView.lastActiveSceneView;
        Transform start = scene != null && !scene.orthographic ? scene.camera.transform : replaced.transform;
        view.transform.position = start.position;
        yaw = start.eulerAngles.y;
        pitch = Mathf.DeltaAngle(0f, start.eulerAngles.x);
        velocity = Vector3.zero;

        // The game hides the Cloud Garden islands until the player flies there.
        DhikrZoneVisibility.SetVisible(true);
    }

    private void TurnOff()
    {
        Destroy(view.gameObject);
        view = null;
        if (replaced != null) replaced.enabled = true;
        Cursor.lockState = CursorLockMode.None;
    }

    private void Update()
    {
        Keyboard keys = Keyboard.current;
        Mouse mouse = Mouse.current;
        if (keys == null || mouse == null) return;
        if (keys.f8Key.wasPressedThisFrame)
        {
            if (view == null) TurnOn();
            else TurnOff();
        }

        if (view == null) return;
        Transform t = view.transform;
        Vector2 drag = mouse.delta.ReadValue();
        float wheel = Mathf.Clamp(mouse.scroll.ReadValue().y, -1f, 1f);
        bool look = mouse.rightButton.isPressed;
        bool orbit = !look && keys.altKey.isPressed && mouse.leftButton.isPressed;
        if (mouse.rightButton.wasPressedThisFrame) Cursor.lockState = CursorLockMode.Locked;
        if (mouse.rightButton.wasReleasedThisFrame) Cursor.lockState = CursorLockMode.None;
        if (orbit && mouse.leftButton.wasPressedThisFrame) pivot = t.position + t.forward * OrbitDistance;

        if (look || orbit)
        {
            yaw += drag.x * LookSpeed;
            pitch = Mathf.Clamp(pitch - drag.y * LookSpeed, -89f, 89f);
        }

        t.rotation = Quaternion.Euler(pitch, yaw, 0f);
        if (orbit) t.position = pivot - t.forward * OrbitDistance;

        Vector3 move = Vector3.zero;
        if (look)
        {
            speed = Mathf.Clamp(speed * Mathf.Pow(1.2f, wheel), 0.5f, 200f);
            move.x = (keys.dKey.isPressed ? 1f : 0f) - (keys.aKey.isPressed ? 1f : 0f);
            move.y = (keys.eKey.isPressed ? 1f : 0f) - (keys.qKey.isPressed ? 1f : 0f);
            move.z = (keys.wKey.isPressed ? 1f : 0f) - (keys.sKey.isPressed ? 1f : 0f);
            move = t.rotation * move.normalized * (speed * (keys.shiftKey.isPressed ? 3f : 1f));
        }
        else
        {
            t.position += t.forward * (wheel * speed * 0.2f);
            if (mouse.middleButton.isPressed) t.position -= (t.right * drag.x + t.up * drag.y) * (speed * 0.003f);
        }

        // Ease in and out a little, so the view glides instead of jerking.
        velocity = Vector3.Lerp(velocity, move, 1f - Mathf.Exp(-12f * Time.unscaledDeltaTime));
        t.position += velocity * Time.unscaledDeltaTime;
    }
}
#endif
