using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Keeps an interaction button's label at the one text size all of those buttons share
/// (<see cref="PlayersInteractionManager.interactLabelSize"/>). The label never shrinks to fit: a label too
/// long for the button makes the button wider instead, on one line, at the same height.
/// </summary>
public class InteractButtonLabel : MonoBehaviour
{
    // Clear space beside the label (canvas units). The ad icon sits inside the left one.
    private const float Padding = 34f, AdIconLeft = 79f, AdIconRight = 24f;

    private RectTransform _rect;
    private RectTransform _labelRect;
    private TMP_Text _label;
    private GameObject _adIcon;
    private float _designWidth;
    private float _size;

    private string _fittedText;
    private bool _fittedShaped, _fittedIcon;
    private float _fittedShapedWidth, _fittedSize;

    /// <summary>Puts <paramref name="button"/>'s label on the shared <paramref name="size"/> and fits the button to it.</summary>
    public static void Fit(Button button, float size)
    {
        if (button == null) return;
        InteractButtonLabel fitter = button.GetComponent<InteractButtonLabel>();
        if (fitter == null)
        {
            fitter = button.gameObject.AddComponent<InteractButtonLabel>();
            fitter.Setup();
        }
        fitter._size = size;
        fitter.Refresh();
    }

    private void Setup()
    {
        _rect = (RectTransform)transform;
        _label = GetComponentInChildren<TMP_Text>(true);
        _designWidth = _rect.rect.width > 1f ? _rect.rect.width : _rect.sizeDelta.x;
        if (_label == null) return;

        _label.enableAutoSizing = false;
        _label.textWrappingMode = TextWrappingModes.NoWrap;
        _label.overflowMode = TextOverflowModes.Overflow;

        // The label spans the button between the paddings, at the height it was designed at.
        _labelRect = _label.rectTransform;
        float height = _labelRect.rect.height;
        float y = _rect.InverseTransformPoint(_labelRect.TransformPoint(_labelRect.rect.center)).y - _rect.rect.center.y;
        _labelRect.anchorMin = new Vector2(0f, 0.5f);
        _labelRect.anchorMax = new Vector2(1f, 0.5f);
        _labelRect.pivot = new Vector2(0.5f, 0.5f);
        _labelRect.sizeDelta = new Vector2(_labelRect.sizeDelta.x, height);
        _labelRect.anchoredPosition = new Vector2(0f, y);

        // The icon is stretched with the button in the scene; pin it to the left edge at its own size.
        if (transform.Find("Ad Icon") is RectTransform icon)
        {
            _adIcon = icon.gameObject;
            Vector2 size = icon.rect.size;
            Vector2 centre = (Vector2)_rect.InverseTransformPoint(icon.TransformPoint(icon.rect.center));
            icon.anchorMin = icon.anchorMax = new Vector2(0f, 0.5f);
            icon.pivot = new Vector2(0.5f, 0.5f);
            icon.sizeDelta = size;
            icon.anchoredPosition = new Vector2(centre.x - _rect.rect.xMin, centre.y - _rect.rect.center.y);
        }
    }

    // After the frame's label changes (land/dismount, language, place/move), before it is drawn.
    private void LateUpdate() => Refresh();

    private void Refresh()
    {
        if (_label == null || _size <= 0f) return;

        // Bengali is drawn by a child of the label, which is switched off meanwhile.
        ShapedTextGraphic shaped = _label.enabled ? null : _label.GetComponentInChildren<ShapedTextGraphic>();
        bool icon = _adIcon != null && _adIcon.activeSelf;
        if (_fittedSize == _size && _fittedIcon == icon && _fittedShaped == (shaped != null) &&
            _fittedText == _label.text && (shaped == null || _fittedShapedWidth == shaped.PreferredWidth)) return;

        _label.fontSize = _size;
        if (shaped != null)
        {
            shaped.SetAutoSize(false, _size);
            shaped.FontSize = _size;
        }

        float left = icon ? AdIconLeft : Padding, right = icon ? AdIconRight : Padding;
        float textWidth = Mathf.Ceil(LocalizedRendering.GetPreferredValues(_label).x) + 2f;
        _rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, Mathf.Max(_designWidth, textWidth + left + right));
        _labelRect.offsetMin = new Vector2(left, _labelRect.offsetMin.y);
        _labelRect.offsetMax = new Vector2(-right, _labelRect.offsetMax.y);

        _fittedSize = _size;
        _fittedIcon = icon;
        _fittedShaped = shaped != null;
        _fittedText = _label.text;
        _fittedShapedWidth = shaped != null ? shaped.PreferredWidth : 0f;
    }
}
