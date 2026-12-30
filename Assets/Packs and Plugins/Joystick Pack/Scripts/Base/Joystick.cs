#if UNITY_IOS && !UNITY_EDITOR && ENABLE_INPUT_SYSTEM
#define IOS_JOYSTICK_TOUCH
#endif
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif
#if IOS_JOYSTICK_TOUCH
using UnityEngine.InputSystem.UI;
#endif

public class Joystick : MonoBehaviour, IPointerDownHandler, IDragHandler, IPointerUpHandler
{
    public float Horizontal { get { return (snapX) ? SnapFloat(input.x, AxisOptions.Horizontal) : input.x; } }
    public float Vertical { get { return (snapY) ? SnapFloat(input.y, AxisOptions.Vertical) : input.y; } }
    public Vector2 Direction { get { return new Vector2(Horizontal, Vertical); } }

    public float HandleRange
    {
        get { return handleRange; }
        set { handleRange = Mathf.Abs(value); }
    }

    public float DeadZone
    {
        get { return deadZone; }
        set { deadZone = Mathf.Abs(value); }
    }

    public AxisOptions AxisOptions { get { return AxisOptions; } set { axisOptions = value; } }
    public bool SnapX { get { return snapX; } set { snapX = value; } }
    public bool SnapY { get { return snapY; } set { snapY = value; } }
    public RectTransform Background { get { return background; } }
    public RectTransform Handle { get { return handle; } }
    public bool KeepBackgroundVisible { get; set; } = false;

    [SerializeField] private float handleRange = 1;
    [SerializeField] private float deadZone = 0;
    [SerializeField] private AxisOptions axisOptions = AxisOptions.Both;
    [SerializeField] private bool snapX = false;
    [SerializeField] private bool snapY = false;

    [SerializeField] protected RectTransform background = null;
    [SerializeField] private RectTransform handle = null;
    private RectTransform baseRect = null;

    private Canvas canvas;
    private Camera cam;

    private Vector2 input = Vector2.zero;
    private Vector2 initialBackgroundPosition;
    private bool wasBackgroundActiveBeforeKeyboard = true;
    private bool isKeyboardActive = false;
    private bool isDragging = false;

#if IOS_JOYSTICK_TOUCH
    private int iosPointerId;
    private int iosTouchId;
#endif

    protected virtual void Start()
    {
        HandleRange = handleRange;
        DeadZone = deadZone;
        baseRect = GetComponent<RectTransform>();
        canvas = GetComponentInParent<Canvas>();
        if (canvas == null)
            Debug.LogError("The Joystick is not placed inside a canvas");

        Vector2 center = new Vector2(0.5f, 0.5f);
        background.pivot = center;
        handle.anchorMin = center;
        handle.anchorMax = center;
        handle.pivot = center;
        handle.anchoredPosition = Vector2.zero;
        initialBackgroundPosition = background.anchoredPosition;
    }

    public virtual void OnPointerDown(PointerEventData eventData)
    {
#if IOS_JOYSTICK_TOUCH
        // The newest finger always takes the stick. iOS can lose a finger's release while the Input System
        // still reports it as down, and refusing new fingers would then leave the player walking for good.
        if (IsOtherFingerHolding(eventData))
            Debug.Log($"[Joystick] New finger took the stick from touch {iosTouchId}, which never reported a release.");
        iosPointerId = eventData.pointerId;
        iosTouchId = (eventData as ExtendedPointerEventData)?.touchId ?? 0;
#endif
        isDragging = true;
        OnDrag(eventData);
    }

    public void OnDrag(PointerEventData eventData)
    {
#if IOS_JOYSTICK_TOUCH
        if (!isDragging || IsOtherFingerHolding(eventData))
            return;
#endif
        cam = null;
        if (canvas.renderMode == RenderMode.ScreenSpaceCamera)
            cam = canvas.worldCamera;

        Vector2 position = RectTransformUtility.WorldToScreenPoint(cam, background.position);
        Vector2 radius = background.sizeDelta / 2;
        input = (eventData.position - position) / (radius * canvas.scaleFactor);
        FormatInput();
        HandleInput(input.magnitude, input.normalized, radius, cam);
        handle.anchoredPosition = input * radius * handleRange;
    }

    protected virtual void HandleInput(float magnitude, Vector2 normalised, Vector2 radius, Camera cam)
    {
        if (magnitude > deadZone)
        {
            if (magnitude > 1)
                input = normalised;
        }
        else
            input = Vector2.zero;
    }

    private void FormatInput()
    {
        if (axisOptions == AxisOptions.Horizontal)
            input = new Vector2(input.x, 0f);
        else if (axisOptions == AxisOptions.Vertical)
            input = new Vector2(0f, input.y);
    }

    private float SnapFloat(float value, AxisOptions snapAxis)
    {
        if (value == 0)
            return value;

        if (axisOptions == AxisOptions.Both)
        {
            float angle = Vector2.Angle(input, Vector2.up);
            if (snapAxis == AxisOptions.Horizontal)
            {
                if (angle < 22.5f || angle > 157.5f)
                    return 0;
                else
                    return (value > 0) ? 1 : -1;
            }
            else if (snapAxis == AxisOptions.Vertical)
            {
                if (angle > 67.5f && angle < 112.5f)
                    return 0;
                else
                    return (value > 0) ? 1 : -1;
            }
            return value;
        }
        else
        {
            if (value > 0)
                return 1;
            if (value < 0)
                return -1;
        }
        return 0;
    }

    public virtual void OnPointerUp(PointerEventData eventData)
    {
#if IOS_JOYSTICK_TOUCH
        if (IsOtherFingerHolding(eventData))
            return;
#endif
        isDragging = false;
        input = Vector2.zero;
        handle.anchoredPosition = Vector2.zero;
    }

    /// <summary>
    /// True when this event belongs to a different finger from the one holding the joystick. On iOS
    /// only the holding finger may move or release the stick (a new press takes it over); elsewhere this is always false.
    /// </summary>
    protected bool IsOtherFingerHolding(PointerEventData eventData)
    {
#if IOS_JOYSTICK_TOUCH
        return isDragging && eventData.pointerId != iosPointerId;
#else
        return false;
#endif
    }

#if IOS_JOYSTICK_TOUCH
    // iOS can drop a touch without the UI ever sending OnPointerUp, for example when a system gesture
    // takes over or the app is interrupted. Without this the player would keep walking on their own.
    private void ReleaseIfHoldingFingerIsGone()
    {
        if (!isDragging || iosTouchId == 0 || Touchscreen.current == null)
            return;

        foreach (var touch in Touchscreen.current.touches)
        {
            if (touch.isInProgress && touch.touchId.ReadValue() == iosTouchId)
                return;
        }

        ForceRelease();
    }

    private void ForceRelease()
    {
        if (!isDragging)
            return;

        isDragging = false;
        OnPointerUp(null);
    }

    private void OnApplicationPause(bool paused)
    {
        if (paused)
            ForceRelease();
    }

    private void OnApplicationFocus(bool focused)
    {
        if (!focused)
            ForceRelease();
    }

    // Only stops the movement. The release itself waits for Update, since the background can't be
    // toggled while this hierarchy is being deactivated.
    private void OnDisable()
    {
        input = Vector2.zero;
        if (handle != null)
            handle.anchoredPosition = Vector2.zero;
    }
#endif

    protected virtual void Update()
    {
#if IOS_JOYSTICK_TOUCH
        ReleaseIfHoldingFingerIsGone();
#endif
        if (!isDragging)
        {
#if ENABLE_INPUT_SYSTEM
            float keyboardX = 0f;
            float keyboardY = 0f;
            if (Keyboard.current != null)
            {
                if (Keyboard.current.aKey.isPressed || Keyboard.current.leftArrowKey.isPressed) keyboardX = -1f;
                else if (Keyboard.current.dKey.isPressed || Keyboard.current.rightArrowKey.isPressed) keyboardX = 1f;

                if (Keyboard.current.sKey.isPressed || Keyboard.current.downArrowKey.isPressed) keyboardY = -1f;
                else if (Keyboard.current.wKey.isPressed || Keyboard.current.upArrowKey.isPressed) keyboardY = 1f;
            }
            if (Gamepad.current != null && keyboardX == 0f && keyboardY == 0f)
            {
                Vector2 stick = Gamepad.current.leftStick.ReadValue();
                keyboardX = stick.x;
                keyboardY = stick.y;
            }
#else
            float keyboardX = Input.GetAxis("Horizontal");
            float keyboardY = Input.GetAxis("Vertical");
#endif
            Vector2 keyboardInput = new Vector2(keyboardX, keyboardY);
            
            if (keyboardInput.magnitude > 1f)
            {
                keyboardInput.Normalize();
            }
            else if (keyboardInput.magnitude < 0.01f)
            {
                keyboardInput = Vector2.zero;
            }

            input = keyboardInput;

            if (keyboardInput != Vector2.zero)
            {
                if (!isKeyboardActive)
                {
                    isKeyboardActive = true;
                    wasBackgroundActiveBeforeKeyboard = background.gameObject.activeSelf;
                    if (!wasBackgroundActiveBeforeKeyboard)
                    {
                        background.gameObject.SetActive(true);
                        background.anchoredPosition = initialBackgroundPosition;
                    }
                }
            }
            else
            {
                if (isKeyboardActive)
                {
                    isKeyboardActive = false;
                    if (!wasBackgroundActiveBeforeKeyboard && !KeepBackgroundVisible)
                    {
                        background.gameObject.SetActive(false);
                    }
                }
            }

            if (background != null && handle != null)
            {
                Vector2 radius = background.sizeDelta / 2;
                handle.anchoredPosition = input * radius * handleRange;
            }
        }
    }

    protected Vector2 ScreenPointToAnchoredPosition(Vector2 screenPosition)
    {
        Vector2 localPoint = Vector2.zero;
        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(baseRect, screenPosition, cam, out localPoint))
        {
            Vector2 pivotOffset = baseRect.pivot * baseRect.sizeDelta;
            return localPoint - (background.anchorMax * baseRect.sizeDelta) + pivotOffset;
        }
        return Vector2.zero;
    }
}

public enum AxisOptions { Both, Horizontal, Vertical }