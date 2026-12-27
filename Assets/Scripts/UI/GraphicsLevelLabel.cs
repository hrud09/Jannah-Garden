using UnityEngine;

/// <summary>
/// Read-only settings line: "Graphics: High (automatic)". It follows AdaptivePerformanceController;
/// there is deliberately nothing here to press.
/// </summary>
[RequireComponent(typeof(LocalizedText))]
public class GraphicsLevelLabel : MonoBehaviour
{
    private static readonly string[] Keys =
    {
        "settings.graphics_ultra", "settings.graphics_high", "settings.graphics_medium",
        "settings.graphics_low", "settings.graphics_lowest",
    };

    private LocalizedText label;

    private void Awake() => label = GetComponent<LocalizedText>();

    private void OnEnable()
    {
        AdaptivePerformanceController.LevelChanged += Refresh;
        Refresh();
    }

    private void OnDisable() => AdaptivePerformanceController.LevelChanged -= Refresh;

    private void Refresh() => label.SetKey(Keys[(int)AdaptivePerformanceController.CurrentLevel]);
}
