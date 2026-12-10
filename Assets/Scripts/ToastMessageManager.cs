using TMPro;
using UnityEngine;
using DG.Tweening;

/// <summary>
/// The one toast line in the game, and the two places it can live.
///
/// <para>By default it rises from the bottom edge. When a panel is already holding the bottom of the
/// screen — the paving tray, the tutorial's instruction panel, anything that took a
/// <see cref="BottomScreenUI"/> claim — the same toast instead drops in from the top and parks under
/// the timer, so it is never hidden behind, or stacked on top of, something the player is using.
/// The side is chosen per message, at the moment it is shown.</para>
/// </summary>
public class ToastMessageManager : MonoBehaviour
{
    public RectTransform messageHolder;
    public TMP_Text messageText;

    [Tooltip("The Y position when the toast is visible on screen (bottom placement).")]
    public float messageHolderRisingY = -425f;

    [Tooltip("The Y position when the toast is hidden off screen. Set to a very low negative number to come from the bottom.")]
    public float messageHolderOffscreenY = -760f;

    [Header("Top placement")]
    [Tooltip("The widget the toast must stay clear of when it comes from the top — the timer. " +
             "Optional: with nothing assigned the toast parks topMargin below the top edge.")]
    public RectTransform topClearance;

    [Tooltip("Gap in canvas units between the top edge (or the bottom of topClearance) and the toast.")]
    public float topMargin = 32f;

    private Vector2 _defaultPos;
    private Vector2 _defaultAnchorMin;
    private Vector2 _defaultAnchorMax;
    private Vector2 _defaultPivot;

    /// <summary>Which edge the toast currently on screen came from, so a follow-up message can tell
    /// whether it only has to nudge or has to change sides.</summary>
    private bool _showingFromTop;

    public static ToastMessageManager Instance { get; private set; }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
        
        if (messageHolder != null)
        {
            _defaultPos = messageHolder.anchoredPosition;
            _defaultAnchorMin = messageHolder.anchorMin;
            _defaultAnchorMax = messageHolder.anchorMax;
            _defaultPivot = messageHolder.pivot;
            messageHolder.gameObject.SetActive(false);
        }
    }

    public bool IsShowing => messageHolder != null && messageHolder.gameObject.activeSelf;

    public void ShowToast(string message)
    {
        ShowToast(message, Color.white, ToastTone.Info);
    }

    public void ShowToast(string message, Color textColor)
    {
        ShowToast(message, textColor, ToneFor(textColor));
    }

    /// <summary>Shows a toast with an explicitly chosen chime, for callers that know the severity.</summary>
    public void ShowToast(string message, ToastTone tone)
    {
        ShowToast(message, ColorFor(tone), tone);
    }

    public void ShowToast(string message, Color textColor, ToastTone tone)
    {
        GameSfx.PlayToast(tone);

        if (messageText != null)
        {
            messageText.color = textColor;
            LocalizedRendering.SetText(messageText, message);
        }
        
        if (messageHolder != null)
        {
            UIMotionTokens tokens = UIMotion.Tokens;
            CanvasGroup group = Group;
            bool alreadyUp = messageHolder.gameObject.activeSelf && !_hiding;

            // The bottom strip is read fresh for every message: a toast fired while the paving tray
            // is open comes down from the top, the next one after it closes rises from below again.
            bool fromTop = BottomScreenUI.IsOccupied;
            bool sameSide = alreadyUp && fromTop == _showingFromTop;

            _hiding = false;
            messageHolder.gameObject.SetActive(true);
            messageHolder.DOKill();
            DOTween.Kill(group);
            group.alpha = 1f;

            ApplySide(fromTop);
            float shownY = ShownY(fromTop);
            float hiddenY = HiddenY(fromTop);

            if (sameSide)
            {
                // A new message while one is showing on the same edge: it lands where it is with a
                // nudge instead of leaving and arriving again, so a burst of toasts doesn't bounce.
                messageHolder.anchoredPosition = new Vector2(_defaultPos.x, shownY);
                messageHolder.localScale = Vector3.one;
                UIMotion.Punch(messageHolder, 0.6f);
            }
            else if (UIMotion.ReduceMotion)
            {
                messageHolder.anchoredPosition = new Vector2(_defaultPos.x, shownY);
                group.alpha = 0f;
                group.DOFade(1f, tokens.reducedFade.duration).SetUpdate(true).SetLink(messageHolder.gameObject);
            }
            else
            {
                // Travels in from whichever edge it belongs to on the shared entrance token: a calm
                // OutBack settle (the old elastic bounce was too playful for the garden's mood).
                messageHolder.anchoredPosition = new Vector2(_defaultPos.x, hiddenY);
                group.alpha = 0f;
                messageHolder.DOAnchorPosY(shownY, tokens.appear.duration * 1.4f)
                    .Apply(tokens.appear, messageHolder.gameObject);
                group.DOFade(1f, tokens.appearSoft.duration).SetUpdate(true).SetLink(messageHolder.gameObject);
            }
        }

        // Unscaled, so a toast shown while the game is paused still goes away on time.
        _hideTimer?.Kill();
        _hideTimer = DOVirtual.DelayedCall(3f, HideToast, true).SetLink(gameObject);
    }

    private Tween _hideTimer;
    private bool _hiding;

    /// <summary>
    /// Puts the holder on the chosen edge. Bottom placement is whatever the scene authored; top
    /// placement re-anchors to the top edge so the drop-in reads the same on every aspect ratio.
    /// </summary>
    private void ApplySide(bool fromTop)
    {
        _showingFromTop = fromTop;
        if (fromTop)
        {
            messageHolder.anchorMin = new Vector2(_defaultAnchorMin.x, 1f);
            messageHolder.anchorMax = new Vector2(_defaultAnchorMax.x, 1f);
            messageHolder.pivot = new Vector2(_defaultPivot.x, 1f);
        }
        else
        {
            messageHolder.anchorMin = _defaultAnchorMin;
            messageHolder.anchorMax = _defaultAnchorMax;
            messageHolder.pivot = _defaultPivot;
        }
    }

    /// <summary>Resting Y for the given edge, in the holder's own anchored space.</summary>
    private float ShownY(bool fromTop)
    {
        if (!fromTop) return messageHolderRisingY;
        return -TopInset();
    }

    /// <summary>Off-screen Y for the given edge.</summary>
    private float HiddenY(bool fromTop)
    {
        if (!fromTop) return messageHolderOffscreenY;
        return messageHolder.rect.height + 40f;
    }

    /// <summary>
    /// How far below the top edge the toast rests: clear of the timer when one is assigned and on
    /// screen, otherwise a plain margin. Measured live, so a timer that shows and hides still works.
    /// </summary>
    private float TopInset()
    {
        RectTransform parent = messageHolder.parent as RectTransform;
        if (topClearance == null || parent == null || !topClearance.gameObject.activeInHierarchy)
            return topMargin;

        Vector3[] corners = new Vector3[4];
        topClearance.GetWorldCorners(corners);
        // corners[0] is the bottom-left: its Y is the lowest point of the timer.
        float bottomInParent = parent.InverseTransformPoint(corners[0]).y;
        return Mathf.Max(topMargin, parent.rect.yMax - bottomInParent + topMargin);
    }

    private CanvasGroup Group
    {
        get
        {
            CanvasGroup g = messageHolder.GetComponent<CanvasGroup>();
            if (g == null) g = messageHolder.gameObject.AddComponent<CanvasGroup>();
            return g;
        }
    }

    /// <summary>
    /// Infers severity from the text colour used by the legacy two-argument overload, so the ~56
    /// existing call sites get a fitting chime without each one being rewritten. Hue is the signal:
    /// reds read as failure, ambers as caution, greens as success, everything else as neutral.
    /// </summary>
    private static ToastTone ToneFor(Color c)
    {
        float h, s, v;
        Color.RGBToHSV(c, out h, out s, out v);

        // Washed-out or near-white text carries no severity of its own.
        if (s < 0.25f) return ToastTone.Info;

        float degrees = h * 360f;
        if (degrees < 20f || degrees >= 330f) return ToastTone.Error;
        if (degrees < 70f) return ToastTone.Warning;
        if (degrees < 170f) return ToastTone.Success;
        return ToastTone.Info;
    }

    /// <summary>Default text colour for a tone, for callers that pass a tone and no colour.</summary>
    private static Color ColorFor(ToastTone tone)
    {
        switch (tone)
        {
            case ToastTone.Success: return new Color(0.68f, 1f, 0.72f);
            case ToastTone.Warning: return new Color(1f, 0.84f, 0.45f);
            case ToastTone.Error:   return new Color(1f, 0.55f, 0.52f);
            case ToastTone.Silent:  return Color.white;
            default:                return Color.white;
        }
    }

    private void HideToast()
    {
        if (messageHolder != null && messageHolder.gameObject.activeSelf)
        {
            UIMotionTokens tokens = UIMotion.Tokens;
            CanvasGroup group = Group;
            _hiding = true;
            messageHolder.DOKill();
            DOTween.Kill(group);
            float d = UIMotion.ReduceMotion ? tokens.reducedFade.duration : tokens.disappear.duration * 1.5f;
            // Leaves the way it came in, fading as it goes, then switches off.
            if (!UIMotion.ReduceMotion)
                messageHolder.DOAnchorPosY(HiddenY(_showingFromTop), d).Apply(tokens.disappear, messageHolder.gameObject);
            group.DOFade(0f, d).SetEase(Ease.InQuad).SetUpdate(true).SetLink(messageHolder.gameObject)
                .OnComplete(() =>
                {
                    _hiding = false;
                    messageHolder.gameObject.SetActive(false);
                    group.alpha = 1f;
                });
        }
    }
}
