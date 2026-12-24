using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The ride speed toggle: sits right under the Settings button while the player is steering a mount, and
/// steps its speed through 1x, 2x and 4x (<see cref="AnimalRider.CycleRideSpeed"/>).
///
/// <para>It follows Settings rather than having a place of its own, because <see cref="TravelHudMode"/> moves
/// that column, and it shows and hides by fading so that it keeps following while hidden.</para>
///
/// <para>Outside the travel screen there is not quite room for a fourth button above the shop, so the
/// column is drawn up a little for as long as the player rides.</para>
/// </summary>
public class RideSpeedButton : MonoBehaviour
{
    // Button size and spacing, as fractions of the Settings button's height. The art has a clear margin of
    // about 4% on each side, so the visible gap is larger than the step alone suggests.
    private const float RidingStep = 0.935f, TravelStep = 1.2f;

    // How far (canvas units) the column moves up while riding.
    private const float RidingLift = 17f;

    private AnimalRider _rider;
    private RectTransform _settings;
    private RectTransform _rect;
    private CanvasGroup _group;
    private Image _image;
    private Sprite[] _sprites; // indexed by speed
    private int _shownSpeed;

    private bool _columnRaised;
    private readonly List<(RectTransform rect, Vector2 position)> _homes = new List<(RectTransform, Vector2)>();

    /// <summary>Adds the button for <paramref name="rider"/> to the HUD, if this scene has a Settings button to sit under.</summary>
    public static void Create(AnimalRider rider)
    {
        GameSettingsManager settings = FindFirstObjectByType<GameSettingsManager>();
        if (settings == null || settings.settingsButton == null) return;

        var anchor = (RectTransform)settings.settingsButton.transform;
        var go = new GameObject("Ride Speed Button", typeof(RectTransform), typeof(LayoutElement),
                                typeof(CanvasGroup), typeof(Image), typeof(Button));
        go.layer = anchor.gameObject.layer;
        go.GetComponent<LayoutElement>().ignoreLayout = true;
        go.transform.SetParent(anchor.parent, false);
        go.AddComponent<UIButtonJuice>();
        go.AddComponent<RideSpeedButton>().Setup(rider, anchor);
    }

    private void Setup(AnimalRider rider, RectTransform settings)
    {
        _rider = rider;
        _settings = settings;
        _rect = (RectTransform)transform;
        _rect.anchorMin = settings.anchorMin;
        _rect.anchorMax = settings.anchorMax;
        _rect.pivot = settings.pivot;

        _sprites = new Sprite[5];
        foreach (int speed in new[] { 1, 2, 4 }) _sprites[speed] = Resources.Load<Sprite>("TravelHud/jg_ride_speed_" + speed);

        _image = GetComponent<Image>();
        _image.preserveAspect = true;
        _group = GetComponent<CanvasGroup>();
        SetShown(false);

        Button button = GetComponent<Button>();
        button.targetGraphic = _image;
        button.onClick.AddListener(() => { if (_rider != null) _rider.CycleRideSpeed(); });
    }

    private void LateUpdate()
    {
        if (_rider == null || _settings == null) { Destroy(gameObject); return; }

        bool travelScreen = TravelHudMode.Instance != null && TravelHudMode.Instance.IsActive;
        // The travel screen has placed the column itself; leave it be until that ends.
        if (!travelScreen) RaiseColumn(_rider.IsRiding);

        SetShown(_rider.CanChangeRideSpeed && _settings.gameObject.activeInHierarchy);

        Vector2 size = _settings.rect.size;
        _rect.sizeDelta = size;
        _rect.anchoredPosition = _settings.anchoredPosition - new Vector2(0f, size.y * (travelScreen ? TravelStep : RidingStep));

        if (_rider.RideSpeed != _shownSpeed)
        {
            _shownSpeed = _rider.RideSpeed;
            _image.sprite = _sprites[_shownSpeed];
        }
    }

    private void SetShown(bool shown)
    {
        _group.alpha = shown ? 1f : 0f;
        _group.interactable = shown;
        _group.blocksRaycasts = shown;
    }

    private void OnDestroy() => RaiseColumn(false);

    /// <summary>Packs the column's buttons closer together and higher, or puts them back exactly where they were.</summary>
    private void RaiseColumn(bool raise)
    {
        if (raise == _columnRaised) return;
        _columnRaised = raise;

        if (!raise)
        {
            foreach ((RectTransform rect, Vector2 position) in _homes)
                if (rect != null) rect.anchoredPosition = position;
            _homes.Clear();
            return;
        }

        // Only the buttons in line with Settings: the drawer and its handle share the parent but sit elsewhere.
        float x = _settings.localPosition.x;
        foreach (RectTransform child in _settings.parent)
        {
            if (child == _rect || !child.gameObject.activeSelf || child.GetComponent<Button>() == null) continue;
            if (Mathf.Abs(child.localPosition.x - x) < 5f) _homes.Add((child, child.anchoredPosition));
        }
        _homes.Sort((a, b) => b.position.y.CompareTo(a.position.y));

        for (int i = 0; i < _homes.Count; i++)
        {
            float y = _homes[0].position.y + RidingLift - i * _settings.rect.height * RidingStep;
            _homes[i].rect.anchoredPosition = new Vector2(_homes[i].position.x, y);
        }
    }
}
