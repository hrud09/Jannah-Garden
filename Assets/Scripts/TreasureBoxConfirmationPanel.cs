using System.Collections.Generic;
using DG.Tweening;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using FlutterIntegration;

public class TreasureBoxConfirmationPanel : MonoBehaviour
{
    private static TreasureBoxConfirmationPanel _instance;
    public static TreasureBoxConfirmationPanel Instance
    {
        get
        {
            if (_instance == null)
            {
                _instance = FindObjectOfType<TreasureBoxConfirmationPanel>(true);
            }
            return _instance;
        }
    }

    [Header("UI Fields")]
    public TMP_Text nameText;
    public TMP_Text descriptionText;
    public Image rewardIcon;
    public Image rarityBgImage;
    public TMP_Text rarityText;

    [Header("Buttons")]
    public Button watchAdButton;
    public Button subscribeButton;
    public Button closeButton;

    [Header("Visual Roots")]
    [Tooltip("The fullscreen dim behind the panel. Toggled instead of this GameObject so the " +
             "panel root stays active and Instance stays resolvable.")]
    public GameObject darkBgImage;

    [Tooltip("The panel body (window + content). Toggled instead of this GameObject.")]
    public GameObject bgImage;

    private TreasureBoxTier _tier;
    private int _slotIndex;

    // ------------------------------------------------------------------ choreography
    // Every element animates on its own: the dim fades, the window rises and settles, then the
    // close button, title, reward icon, rarity badge, description and buttons arrive one after
    // another. Closing plays the cascade in reverse before the window drops away. Rest poses are
    // captured once in Awake (before anything animates) and every run starts by restoring them, so
    // an interrupted animation can never leave an element stuck oversized, offset or transparent.

    private sealed class Element
    {
        public RectTransform rect;
        public CanvasGroup group;
        public Vector3 restScale;
        public Vector2 restPos;
        public bool canMove;   // false when a layout group owns the position
        public bool canScale;  // false for juiced buttons, which own their scale
    }

    private Element _window, _dim, _title, _icon, _badge, _desc, _watch, _subscribe, _close;
    private Vector3 _windowRestLocal;
    private bool _captured;
    private bool _visible;
    private Sequence _seq;

    private void Awake()
    {
        if (_instance != null && _instance != this)
        {
            Destroy(gameObject);
            return;
        }
        _instance = this;

        ResolveVisualRoots();

        // Setup button listeners
        if (watchAdButton != null)
        {
            watchAdButton.onClick.AddListener(OnWatchAdClicked);
        }
        if (subscribeButton != null)
        {
            subscribeButton.onClick.AddListener(OnSubscribeClicked);
        }
        if (closeButton != null)
        {
            closeButton.onClick.AddListener(OnCloseClicked);
        }

        // An older UIPanelMotion on the window would fight this choreography for its scale.
        if (bgImage != null && bgImage.TryGetComponent(out UIPanelMotion legacy)) legacy.enabled = false;

        CaptureRest();
        PremiumMembership.OnChanged += RefreshSubscribeButton;

        // Initially hide the panel visuals — the root itself stays active.
        SetVisualsActive(false);
    }

    /// <summary>
    /// Falls back to looking the visual roots up by name so an un-wired prefab
    /// instance still hides correctly.
    /// </summary>
    private void ResolveVisualRoots()
    {
        if (darkBgImage == null)
        {
            Transform t = transform.Find("Dark BG Image");
            if (t != null) darkBgImage = t.gameObject;
        }
        if (bgImage == null)
        {
            Transform t = transform.Find("BG Image");
            if (t != null) bgImage = t.gameObject;
        }
    }

    private void CaptureRest()
    {
        if (_captured) return;
        _captured = true;
        _window = Make(bgImage, move: false);
        _dim = Make(darkBgImage, move: false);
        if (_window != null) _windowRestLocal = _window.rect.localPosition;
        _title = Make(nameText != null ? nameText.gameObject : null);
        _icon = Make(rewardIcon != null ? rewardIcon.gameObject : null);
        _badge = Make(rarityBgImage != null ? rarityBgImage.gameObject
                    : rarityText != null ? rarityText.gameObject : null);
        _desc = Make(descriptionText != null ? descriptionText.gameObject : null);
        _watch = Make(watchAdButton != null ? watchAdButton.gameObject : null);
        _subscribe = Make(subscribeButton != null ? subscribeButton.gameObject : null);
        _close = Make(closeButton != null ? closeButton.gameObject : null);

        // The way to open the box catches the light now and then.
        if (watchAdButton != null && Application.isPlaying)
        {
            if (!watchAdButton.TryGetComponent(out UIIdle idle)) idle = watchAdButton.gameObject.AddComponent<UIIdle>();
            idle.shimmerGraphic = watchAdButton.image;
            idle.SetEffects(UIIdle.Effect.Shimmer);
        }
    }

    private static Element Make(GameObject go, bool move = true)
    {
        if (go == null || !(go.transform is RectTransform rt)) return null;
        if (!go.TryGetComponent(out CanvasGroup cg)) cg = go.AddComponent<CanvasGroup>();
        LayoutGroup parentLayout = rt.parent != null ? rt.parent.GetComponent<LayoutGroup>() : null;
        bool ignores = go.TryGetComponent(out LayoutElement le) && le.ignoreLayout;
        bool layoutOwned = parentLayout != null && parentLayout.enabled && !ignores;
        return new Element
        {
            rect = rt,
            group = cg,
            restScale = rt.localScale,
            restPos = rt.anchoredPosition,
            canMove = move && !layoutOwned,
            canScale = !go.TryGetComponent(out UIButtonJuice _),
        };
    }

    private void Restore(Element e)
    {
        if (e == null || e.rect == null) return;
        e.rect.localScale = e.restScale;
        e.rect.localRotation = Quaternion.identity;
        if (e.canMove) e.rect.anchoredPosition = e.restPos;
        if (e == _window) e.rect.localPosition = _windowRestLocal;
        e.group.alpha = 1f;
    }

    private IEnumerable<Element> All()
    {
        yield return _dim; yield return _window; yield return _close; yield return _title; yield return _icon;
        yield return _badge; yield return _desc; yield return _watch; yield return _subscribe;
    }

    private void KillSequence()
    {
        if (_seq != null && _seq.IsActive()) _seq.Kill();
        _seq = null;
    }

    /// <summary>
    /// Shows/hides only the panel's visual children. The panel GameObject itself is
    /// never deactivated, so <see cref="Instance"/> and any coroutines on it survive.
    /// </summary>
    private void SetVisualsActive(bool active, bool animate = false)
    {
        CaptureRest();
        KillSequence();
        foreach (Element e in All()) Restore(e);

        bool reduced = UIMotion.ReduceMotion;
        if (active)
        {
            _visible = true;
            if (darkBgImage != null) darkBgImage.SetActive(true);
            if (bgImage != null) bgImage.SetActive(true);
            if (!animate || !Application.isPlaying) { SetInteractable(true); return; }
            if (reduced) FadeOnly(true); else PlayIntro();
        }
        else
        {
            bool wasVisible = _visible;
            _visible = false;
            if (!animate || !Application.isPlaying || !wasVisible) { FinishHide(); return; }
            SetInteractable(false);
            if (reduced) FadeOnly(false); else PlayOutro();
        }
    }

    private void SetInteractable(bool on)
    {
        if (_window == null) return;
        _window.group.interactable = on;
        _window.group.blocksRaycasts = on;
    }

    private void FinishHide()
    {
        foreach (Element e in All()) Restore(e);
        if (bgImage != null) bgImage.SetActive(false);
        if (darkBgImage != null) darkBgImage.SetActive(false);
        SetInteractable(true);
    }

    private Sequence NewSequence() => DOTween.Sequence().SetUpdate(true).SetLink(gameObject);

    /// <summary>Reduce Motion: a plain crossfade, no scale or travel.</summary>
    private void FadeOnly(bool show)
    {
        _seq = NewSequence();
        foreach (Element e in new[] { _dim, _window })
        {
            if (e == null) continue;
            e.group.alpha = show ? 0f : 1f;
            _seq.Join(e.group.DOFade(show ? 1f : 0f, 0.2f));
        }
        if (show) _seq.OnComplete(() => SetInteractable(true));
        else _seq.OnComplete(FinishHide);
    }

    // ------------------------------------------------------------------ intro

    private void PlayIntro()
    {
        SetInteractable(false);
        _seq = NewSequence();

        // 1. Dim fades up.
        if (_dim != null)
        {
            _dim.group.alpha = 0f;
            _seq.Insert(0f, _dim.group.DOFade(1f, 0.28f).SetEase(Ease.OutQuad));
        }

        // 2. Window rises from slightly small and below, settling with a soft overshoot.
        if (_window != null)
        {
            _window.group.alpha = 0f;
            _window.rect.localScale = _window.restScale * 0.82f;
            _window.rect.localPosition = _windowRestLocal + new Vector3(0f, -60f, 0f);
            _seq.Insert(0.05f, _window.group.DOFade(1f, 0.22f).SetEase(Ease.OutQuad));
            _seq.Insert(0.05f, _window.rect.DOScale(_window.restScale, 0.45f).SetEase(Ease.OutBack, 1.15f));
            _seq.Insert(0.05f, _window.rect.DOLocalMove(_windowRestLocal, 0.42f).SetEase(Ease.OutCubic));
        }

        // 3. Content cascade — every element is hidden from frame one and waits for its beat.
        float t = 0.3f;
        const float step = 0.08f;

        if (Active(_close)) RiseIn(_close, t, 0f, popScale: true);
        if (Active(_title)) { RiseIn(_title, t, 28f); t += step; }

        if (Active(_icon))
        {
            // The reward is the hero: it grows from nothing with a small twist and lands with a bounce.
            Element e = _icon;
            e.group.alpha = 0f;
            e.rect.localScale = Vector3.zero;
            e.rect.localRotation = Quaternion.Euler(0f, 0f, -14f);
            _seq.Insert(t, e.group.DOFade(1f, 0.18f));
            _seq.Insert(t, e.rect.DOScale(e.restScale, 0.55f).SetEase(Ease.OutBack, 1.8f));
            _seq.Insert(t, e.rect.DOLocalRotate(Vector3.zero, 0.6f).SetEase(Ease.OutBack, 2.2f));
            t += step + 0.12f;
        }

        if (Active(_badge))
        {
            // The rarity badge grows in from its own centre — it starts small, never oversized.
            Element e = _badge;
            e.group.alpha = 0f;
            e.rect.localScale = e.restScale * 0.4f;
            _seq.Insert(t, e.group.DOFade(1f, 0.16f));
            _seq.Insert(t, e.rect.DOScale(e.restScale, 0.36f).SetEase(Ease.OutBack, 1.6f));
            t += step;
        }

        if (Active(_desc)) { RiseIn(_desc, t, 22f); t += step; }
        if (Active(_watch)) { RiseIn(_watch, t, 36f); t += step; }
        if (Active(_subscribe)) { RiseIn(_subscribe, t, 36f); }

        _seq.OnComplete(() =>
        {
            foreach (Element e in All()) Restore(e);
            SetInteractable(true);
        });
    }

    private static bool Active(Element e) => e != null && e.rect != null && e.rect.gameObject.activeSelf;

    private void RiseIn(Element e, float at, float distance, bool popScale = false)
    {
        e.group.alpha = 0f;
        _seq.Insert(at, e.group.DOFade(1f, 0.26f).SetEase(Ease.OutQuad));
        if (e.canMove && distance > 0f)
        {
            e.rect.anchoredPosition = e.restPos + new Vector2(0f, -distance);
            _seq.Insert(at, e.rect.DOAnchorPos(e.restPos, 0.42f).SetEase(Ease.OutCubic));
        }
        if (e.canScale)
        {
            e.rect.localScale = e.restScale * (popScale ? 0.3f : 0.92f);
            _seq.Insert(at, e.rect.DOScale(e.restScale, popScale ? 0.4f : 0.38f)
                .SetEase(Ease.OutBack, popScale ? 2f : 1.3f));
        }
    }

    // ------------------------------------------------------------------ outro

    private void PlayOutro()
    {
        _seq = NewSequence();

        // Content leaves in reverse order, quickly, sinking slightly as it fades.
        float t = 0f;
        const float step = 0.04f;
        foreach (Element e in new[] { _subscribe, _watch, _desc, _badge, _icon, _title, _close })
        {
            if (!Active(e)) continue;
            _seq.Insert(t, e.group.DOFade(0f, 0.16f).SetEase(Ease.InQuad));
            if (e.canScale) _seq.Insert(t, e.rect.DOScale(e.restScale * 0.85f, 0.18f).SetEase(Ease.InBack, 1.5f));
            if (e.canMove) _seq.Insert(t, e.rect.DOAnchorPos(e.restPos + new Vector2(0f, -14f), 0.18f).SetEase(Ease.InQuad));
            t += step;
        }

        // Then the window drops away and the dim lifts.
        float w = t + 0.04f;
        if (_window != null)
        {
            _seq.Insert(w, _window.rect.DOScale(_window.restScale * 0.85f, 0.24f).SetEase(Ease.InBack, 1.4f));
            _seq.Insert(w, _window.rect.DOLocalMove(_windowRestLocal + new Vector3(0f, -50f, 0f), 0.24f).SetEase(Ease.InQuad));
            _seq.Insert(w + 0.06f, _window.group.DOFade(0f, 0.18f).SetEase(Ease.InQuad));
        }
        if (_dim != null) _seq.Insert(w, _dim.group.DOFade(0f, 0.3f).SetEase(Ease.InQuad));

        _seq.OnComplete(FinishHide);
    }

    public void Show(TreasureBoxTier tier, int slotIndex)
    {
        // The player has reached a box they can act on: the panel opening is the "ready" moment.
        GameSfx.Play(SoundEffect.TreasureBoxTap);

        _tier = tier;
        _slotIndex = slotIndex;

        if (TreasureBoxManager.Instance != null)
        {
            TreasureBoxRewardItemData reward = TreasureBoxManager.Instance.GetCurrentCycleReward(tier);
            if (reward != null)
            {
                if (nameText != null) LocalizedRendering.SetText(nameText, reward.LocalizedName);
                if (descriptionText != null) LocalizedRendering.SetText(descriptionText, reward.LocalizedDescription);
                if (rewardIcon != null)
                {
                    // Shown as the same silhouette the reveal fills in, uncovered as far as this tier
                    // is already open - the panel should not hand over in full colour what the player
                    // still has boxes left to earn.
                    TreasureBoxTierState tierState = TreasureBoxManager.Instance.GetTierState(tier);
                    int opened = tierState != null ? tierState.openedCount : 0;
                    bool hasArt = TreasureRewardSilhouette.Apply(rewardIcon, reward, opened,
                                                                TreasureBoxManager.SLOTS_PER_TIER);
                    rewardIcon.gameObject.SetActive(hasArt);
                }
                if (rarityBgImage != null)
                {
                    rarityBgImage.color = reward.GetRarityColor();
                    rarityBgImage.gameObject.SetActive(true);
                }
                if (rarityText != null)
                {
                    LocalizedRendering.SetText(rarityText, ItemRarityTaxonomy.GetName(reward.GetRarity()));
                    rarityText.gameObject.SetActive(true);
                }
            }
            else
            {
                if (nameText != null) LocalizedRendering.SetText(nameText, TreasureBoxData.GetLocalizedTierBoxFallback(tier));
                if (descriptionText != null) LocalizedRendering.SetText(descriptionText, LocalizationManager.Instance.Get("treasurebox.open_prompt"));
                if (rewardIcon != null) rewardIcon.gameObject.SetActive(false);
                if (rarityBgImage != null) rarityBgImage.gameObject.SetActive(false);
                if (rarityText != null) rarityText.gameObject.SetActive(false);
            }
        }

        RefreshSubscribeButton();
        ResolveVisualRoots();
        SetVisualsActive(true, animate: true);
    }

    private void OnDestroy() => PremiumMembership.OnChanged -= RefreshSubscribeButton;

    /// <summary>A member has nothing to subscribe to; the other button already reads "Open" for them.</summary>
    private void RefreshSubscribeButton()
    {
        if (subscribeButton != null) subscribeButton.gameObject.SetActive(!PremiumMembership.IsPremium);
    }

    private void OnWatchAdClicked()
    {
        SetVisualsActive(false, animate: true);

        // Do not show an ad here. TryOpenBox runs the rewarded-ad gate itself, through whichever
        // IAdService AdServiceBootstrap registered, and only opens the box if the player earns the
        // reward. This used to play its own ad first and then call TryOpenBox, which worked only because
        // the registered service was the no-op one — with a real network behind it that is two ads for
        // one box.
        if (TreasureBoxManager.Instance != null)
        {
            // Report failures. Without a callback the panel just closed and nothing happened, which made
            // an ad that never loaded indistinguishable from an ad the player skipped.
            TreasureBoxManager.Instance.TryOpenBox(_tier, _slotIndex, (success, reason) =>
            {
                if (success || string.IsNullOrEmpty(reason)) return;

                if (ToastMessageManager.Instance != null)
                {
                    ToastMessageManager.Instance.ShowToast(reason, ToastTone.Error);
                }
            });
        }
    }

    private void OnSubscribeClicked()
    {
        SetVisualsActive(false, animate: true);

        // Subscriptions are owned by the Flutter app, not the game. Ask Flutter to leave Unity and open
        // its subscribe page — Flutter pops the Unity widget and handles navigation on its side.
        if (FlutterBridge.Instance != null)
        {
            FlutterBridge.Instance.SendMessageToFlutterApp(
                FlutterCommands.RequestSubscribe,
                new SubscribeRequestPayload { source = "treasure_box" });
        }
        else
        {
            Debug.LogWarning("[TreasureBoxConfirmationPanel] No FlutterBridge — cannot open subscribe page.");
            if (ToastMessageManager.Instance != null)
            {
                ToastMessageManager.Instance.ShowToast(
                    LocalizationManager.Instance.Get("treasurebox.need_subscribe"), ToastTone.Warning);
            }
        }
    }

    private void OnCloseClicked()
    {
        OnCloseClickedInternal();
    }

    private void OnCloseClickedInternal()
    {
        SetVisualsActive(false, animate: true);
    }
}
