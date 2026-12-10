using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Shows and hides the button that starts an Orb Run, the one sitting in the corner beside Pave Path.
///
/// <para>The run no longer starts by itself: the jungle stays empty until the player asks for it here.
/// The button fades in when they are standing (or riding) in the jungle with no run in progress, and
/// fades out the moment either stops being true, so it never offers something it cannot do.</para>
///
/// <para>This watcher lives on the Ride Features hub rather than on the button, because the button
/// spends most of the game switched off and a switched-off object runs no code — a watcher riding on it
/// could hide the button but never bring it back. The hub is always on, so the button can be woken from
/// here.</para>
///
/// <para>It asks <see cref="JungleOrbRun"/> whether the button belongs on screen a few times a second
/// rather than every frame: the answer involves a terrain lookup, and nothing it watches changes faster
/// than the player can walk.</para>
/// </summary>
public class OrbRunStartButton : MonoBehaviour
{
    [Tooltip("The button itself. Its own object is what gets shown and hidden.")]
    public Button button;

    [Tooltip("Seconds between checks of whether the button belongs on screen.")]
    public float checkInterval = 0.3f;

    [Tooltip("Offset the button slides in from and out towards (canvas units).")]
    public Vector2 slideFrom = new Vector2(0f, -40f);

    private float _nextCheck;
    private bool _shown;
    private bool _wired;

    private void OnEnable()
    {
        if (button == null || _wired) return;
        button.onClick.AddListener(OnClick);
        _wired = true;

        // Whatever the scene was saved with, the button starts off: a run has to be asked for.
        _shown = false;
        button.gameObject.SetActive(false);
    }

    private void OnDisable()
    {
        if (button == null || !_wired) return;
        button.onClick.RemoveListener(OnClick);
        _wired = false;
    }

    private void Update()
    {
        if (button == null || Time.unscaledTime < _nextCheck) return;
        _nextCheck = Time.unscaledTime + Mathf.Max(0.05f, checkInterval);

        JungleOrbRun run = JungleOrbRun.Instance;
        bool belongs = run != null && run.CanStart();
        if (belongs == _shown) return;

        _shown = belongs;
        UIToggleMotion.SetActive(button.gameObject, belongs, 0f, slideFrom);
    }

    private void OnClick()
    {
        JungleOrbRun run = JungleOrbRun.Instance;
        if (run != null) run.Offer();
    }
}
