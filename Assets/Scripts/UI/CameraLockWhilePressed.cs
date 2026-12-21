using IdyllicFantasyNature;
using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// Holds <see cref="CameraMovement.LockInput"/> for as long as this UI control is pressed, so dragging
/// it (the placement rotation slider) can never turn the camera (QA v1.12.8 #9).
/// </summary>
[DisallowMultipleComponent]
public class CameraLockWhilePressed : MonoBehaviour, IPointerDownHandler, IPointerUpHandler
{
    private bool _held;

    public void OnPointerDown(PointerEventData eventData) => Hold(true);
    public void OnPointerUp(PointerEventData eventData) => Hold(false);

    // Hidden mid-drag (placement confirmed or cancelled): pointer-up may never arrive.
    private void OnDisable() => Hold(false);

    private void Hold(bool on)
    {
        if (on == _held) return;
        _held = on;
        if (on) CameraMovement.LockInput();
        else CameraMovement.UnlockInput();
    }
}
