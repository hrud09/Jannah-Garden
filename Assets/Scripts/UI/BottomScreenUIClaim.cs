using UnityEngine;

/// <summary>
/// Drop this on the root of any panel that sits along the bottom edge of the screen and it will hold
/// a <see cref="BottomScreenUI"/> claim for exactly as long as that root is active — no code on the
/// panel itself needed. Toasts shown meanwhile arrive from the top instead.
/// </summary>
[DisallowMultipleComponent]
public class BottomScreenUIClaim : MonoBehaviour
{
    private void OnEnable() => BottomScreenUI.Claim(this);
    private void OnDisable() => BottomScreenUI.Release(this);
    private void OnDestroy() => BottomScreenUI.Release(this);
}
