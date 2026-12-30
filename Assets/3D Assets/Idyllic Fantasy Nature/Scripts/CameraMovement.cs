#if UNITY_IOS && !UNITY_EDITOR && ENABLE_INPUT_SYSTEM
#define IOS_TOUCH_LOOK
#endif
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace IdyllicFantasyNature
{
    // Look runs before PlayerMovement so walking uses this frame's yaw, not last frame's (one frame of steering lag).
    [DefaultExecutionOrder(-10)]
    public class CameraMovement : MonoBehaviour
    {
        [Range(1f, 10f)]
        [Tooltip("speed of the camera movement (Mouse)")]
        [SerializeField] private float _mouseSensity = 1f;

        [Range(0.01f, 5f)]
        [Tooltip("sensitivity of the mobile touch drag rotation")]
        [SerializeField] private float _touchDragSensitivity = 0.1f;

        [Range(0.5f, 100f)]
        [Tooltip("multiplier for touch drag and mouse sensitivity")]
        [SerializeField] private float _sensitivityMultiplier = 1f;

        public float SensitivityMultiplier => _sensitivityMultiplier;

        public void SetSensitivityMultiplier(float multiplier)
        {
            _sensitivityMultiplier = Mathf.Clamp(multiplier, 0.5f, 100f);
        }

        // mouse/touch rotation
        private float _xRotation;
        private float _yRotation;

        [Tooltip("the parent of this object")]
        [SerializeField] private Transform _controller;

        /// <summary>
        /// When true, allows the camera to look nearly straight up/down.
        /// Set by InspectorModeUI when entering/exiting Inspector Mode.
        /// </summary>
        [HideInInspector]
        public bool unlockFullPitch = false;

        /// <summary>
        /// True on any frame the player actually turned the view (drag delta, not just a tap). The
        /// autopilot watches this to hand control back when the player starts looking around.
        /// </summary>
        public bool HasLookInput { get; private set; }

        /// <summary>Current yaw of the controller, in degrees.</summary>
        public float Yaw => _yRotation;

        /// <summary>Current camera pitch, in degrees (-90..90, negative looks up).</summary>
        public float Pitch => _xRotation;

        /// <summary>
        /// Sets the view angles directly. Used by the autopilot to steer, since this component writes
        /// the controller's rotation every frame and would otherwise undo any rotation set elsewhere.
        /// </summary>
        public void SetLookAngles(float yaw, float pitch)
        {
            _yRotation = yaw;
            _xRotation = Mathf.Clamp(pitch > 180f ? pitch - 360f : pitch, -90f, 90f);
        }

        /// <summary>
        /// Ref-counted lock: while above zero the camera ignores look input. Taken by the placement
        /// rotation slider so dragging it can't turn the view (QA v1.12.8 #9).
        /// </summary>
        public static int InputLocks { get; private set; }
        public static void LockInput() => InputLocks++;
        public static void UnlockInput() { if (InputLocks > 0) InputLocks--; }

        // Fingers that went down on UI or in the joystick zone. They stay ignored until lifted, even
        // after sliding off the control (a drag off the thin rotation slider used to turn the camera).
        private readonly HashSet<int> _uiTouches = new HashSet<int>();

        private bool _isDraggingRotation = false;
        private int _activeTouchId = -1;
        private Vector2 _lastTouchPosition;

        private RectTransform _joystickRect;
        private Canvas _joystickCanvas;

#if IOS_TOUCH_LOOK
        private readonly IOSTouchLookTracker _iosLook = new IOSTouchLookTracker();
        private readonly List<RaycastResult> _iosUiHits = new List<RaycastResult>();
        private Func<Vector2, bool> _iosIsBlocked;
#endif

        // Start is called before the first frame update
        private void Start()
        {
            // Unlocks cursor and makes it visible so player can interact with the joystick UI
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;

            // Auto-detect controller parent if not set
            if (_controller == null && transform.parent != null)
            {
                _controller = transform.parent;
            }

            // Initialize rotation values from current transform state to prevent snapping
            if (_controller != null)
            {
                _yRotation = _controller.eulerAngles.y;
                _xRotation = transform.localEulerAngles.x;
            }
            else
            {
                Vector3 currentEuler = transform.eulerAngles;
                _yRotation = currentEuler.y;
                _xRotation = currentEuler.x;
            }

            if (_xRotation > 180f)
            {
                _xRotation -= 360f;
            }

            // Load look around speed sensitivity multiplier (defaults to the inspector-configured value if not saved yet)
            if (PlayerPrefs.HasKey("LookAroundSpeed"))
            {
                _sensitivityMultiplier = Mathf.Clamp(PlayerPrefs.GetFloat("LookAroundSpeed"), 0.5f, 100f);
            }
        }

        // Update is called once per frame
        void Update()
        {
            float rotateX = 0f;
            float rotateY = 0f;

#if ENABLE_INPUT_SYSTEM
#if IOS_TOUCH_LOOK
            UpdateIOSTouchLook(ref rotateX, ref rotateY);
#else
            if (Touchscreen.current != null)
            {
                // Touch Input (Mobile with New Input System)
                bool foundActiveTouch = false;

                foreach (var touch in Touchscreen.current.touches)
                {
                    var phase = touch.phase.ReadValue();
                    if (phase == UnityEngine.InputSystem.TouchPhase.None)
                        continue;

                    int fingerId = touch.touchId.ReadValue();
                    Vector2 touchPos = touch.position.ReadValue();
                    Vector2 deltaPos = touch.delta.ReadValue();
                    bool isPressed = touch.press.isPressed || touch.isInProgress;

                    if (phase == UnityEngine.InputSystem.TouchPhase.Ended || phase == UnityEngine.InputSystem.TouchPhase.Canceled || !isPressed)
                        _uiTouches.Remove(fingerId);
                    else if (phase == UnityEngine.InputSystem.TouchPhase.Began && fingerId != _activeTouchId
                             && IsTouchOverBlockingUI(fingerId, touchPos))
                        _uiTouches.Add(fingerId);

                    // If no touch is actively driving camera rotation, check if this touch can claim it
                    if (_activeTouchId == -1)
                    {
                        if (isPressed && (phase == UnityEngine.InputSystem.TouchPhase.Began || phase == UnityEngine.InputSystem.TouchPhase.Moved)
                            && !_uiTouches.Contains(fingerId))
                        {
                            if (!IsTouchOverBlockingUI(fingerId, touch.startPosition.ReadValue()) && !IsTouchOverBlockingUI(fingerId, touchPos))
                            {
                                _activeTouchId = fingerId;
                                _isDraggingRotation = true;
                                _lastTouchPosition = touchPos;
                                foundActiveTouch = true;

                                if (deltaPos.sqrMagnitude > 0.0001f)
                                {
                                    rotateX += deltaPos.x * _touchDragSensitivity;
                                    rotateY += deltaPos.y * _touchDragSensitivity;
                                }
                            }
                        }
                    }
                    else if (fingerId == _activeTouchId)
                    {
                        foundActiveTouch = true;

                        if (phase == UnityEngine.InputSystem.TouchPhase.Ended || phase == UnityEngine.InputSystem.TouchPhase.Canceled || !isPressed)
                        {
                            _activeTouchId = -1;
                            _isDraggingRotation = false;
                        }
                        else
                        {
                            // Calculate rotation delta (prefer direct delta, fallback to position difference)
                            Vector2 effectiveDelta = deltaPos;
                            if (effectiveDelta.sqrMagnitude < 0.0001f && _lastTouchPosition != Vector2.zero)
                            {
                                effectiveDelta = touchPos - _lastTouchPosition;
                            }

                            rotateX += effectiveDelta.x * _touchDragSensitivity;
                            rotateY += effectiveDelta.y * _touchDragSensitivity;
                            _lastTouchPosition = touchPos;
                        }
                    }
                }

                // Safety: if the active touch vanished without sending Ended phase
                if (_activeTouchId != -1 && !foundActiveTouch)
                {
                    _activeTouchId = -1;
                    _isDraggingRotation = false;
                }
            }
#endif
            
            // Mouse Input (PC / Editor / WebGL)
            if (Mouse.current != null)
            {
                if (Mouse.current.leftButton.wasPressedThisFrame)
                {
                    if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject())
                    {
                        _isDraggingRotation = false;
                    }
                    else
                    {
                        _isDraggingRotation = true;
                    }
                }

                if (_isDraggingRotation && Mouse.current.leftButton.isPressed)
                {
                    Vector2 delta = Mouse.current.delta.ReadValue();
                    rotateX += delta.x * _mouseSensity * 0.1f;
                    rotateY += delta.y * _mouseSensity * 0.1f;
                }

                if (Mouse.current.leftButton.wasReleasedThisFrame)
                {
                    _isDraggingRotation = false;
                }
            }
#else
            if (Input.touchSupported && Input.touchCount > 0)
            {
                // Touch Input (Mobile with Legacy Input)
                bool foundActiveTouch = false;

                for (int i = 0; i < Input.touchCount; i++)
                {
                    Touch touch = Input.GetTouch(i);
                    int fingerId = touch.fingerId;

                    if (touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled)
                        _uiTouches.Remove(fingerId);
                    else if (touch.phase == TouchPhase.Began && fingerId != _activeTouchId
                             && IsTouchOverBlockingUI(fingerId, touch.position))
                        _uiTouches.Add(fingerId);

                    if (_activeTouchId == -1)
                    {
                        if ((touch.phase == TouchPhase.Began || touch.phase == TouchPhase.Moved) && !_uiTouches.Contains(fingerId))
                        {
                            if (!IsTouchOverBlockingUI(fingerId, touch.position))
                            {
                                _activeTouchId = fingerId;
                                _isDraggingRotation = true;
                                _lastTouchPosition = touch.position;
                                foundActiveTouch = true;

                                if (touch.phase == TouchPhase.Moved)
                                {
                                    rotateX += touch.deltaPosition.x * _touchDragSensitivity;
                                    rotateY += touch.deltaPosition.y * _touchDragSensitivity;
                                }
                            }
                        }
                    }
                    else if (fingerId == _activeTouchId)
                    {
                        foundActiveTouch = true;

                        if (touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled)
                        {
                            _activeTouchId = -1;
                            _isDraggingRotation = false;
                        }
                        else if (touch.phase == TouchPhase.Moved)
                        {
                            rotateX += touch.deltaPosition.x * _touchDragSensitivity;
                            rotateY += touch.deltaPosition.y * _touchDragSensitivity;
                            _lastTouchPosition = touch.position;
                        }
                    }
                }

                if (_activeTouchId != -1 && !foundActiveTouch)
                {
                    _activeTouchId = -1;
                    _isDraggingRotation = false;
                }
            }
            else
            {
                // Mouse Input (PC / Editor / WebGL)
                if (Input.GetMouseButtonDown(0))
                {
                    if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject())
                    {
                        _isDraggingRotation = false;
                    }
                    else
                    {
                        _isDraggingRotation = true;
                    }
                }

                if (_isDraggingRotation && Input.GetMouseButton(0))
                {
                    rotateX += Input.GetAxis("Mouse X") * _mouseSensity * 5f;
                    rotateY += Input.GetAxis("Mouse Y") * _mouseSensity * 5f;
                }

                if (Input.GetMouseButtonUp(0))
                {
                    _isDraggingRotation = false;
                }
            }
#endif

            if (InputLocks > 0)
            {
                // Drop the drag outright so releasing the lock mid-gesture doesn't jump the view.
                rotateX = rotateY = 0f;
                _activeTouchId = -1;
                _isDraggingRotation = false;
            }

            HasLookInput = rotateX != 0f || rotateY != 0f;

            // Apply sensitivity multiplier
            rotateX *= _sensitivityMultiplier;
            rotateY *= _sensitivityMultiplier;

            // Apply accumulated rotation
            _yRotation += rotateX;
            _xRotation -= rotateY;

            // Limits camera pitch angle (wider range in Inspector Mode for bird's-eye view)
            float minPitch = unlockFullPitch ? -89f : -90f;
            float maxPitch = unlockFullPitch ? 89f : 90f;
            _xRotation = Mathf.Clamp(_xRotation, minPitch, maxPitch);

            // Separate Pitch and Yaw cleanly across hierarchy:
            // 1. Controller parent rotates horizontally (Yaw) on the Y-axis
            // 2. Camera child rotates vertically (Pitch) on local X-axis
            if (_controller != null)
            {
                _controller.rotation = Quaternion.Euler(0f, _yRotation, 0f);
                transform.localRotation = Quaternion.Euler(_xRotation, 0f, 0f);
            }
            else
            {
                transform.rotation = Quaternion.Euler(_xRotation, _yRotation, 0f);
            }
        }

#if IOS_TOUCH_LOOK
        private void UpdateIOSTouchLook(ref float rotateX, ref float rotateY)
        {
            Touchscreen touchscreen = Touchscreen.current;
            if (touchscreen == null)
                return;

            if (_iosIsBlocked == null)
                _iosIsBlocked = IsIOSTouchStartBlocked;

            foreach (var touch in touchscreen.touches)
            {
                if (touch.isInProgress)
                {
                    _iosLook.Report(touch.touchId.ReadValue(), touch.startPosition.ReadValue(),
                        touch.position.ReadValue(), _iosIsBlocked);
                }
            }

            Vector2 delta = _iosLook.EndFrame();
            rotateX += delta.x * _touchDragSensitivity;
            rotateY += delta.y * _touchDragSensitivity;
        }

        /// <summary>
        /// Raycasts the UI directly instead of calling EventSystem.IsPointerOverGameObject(touchId). That
        /// call only knows about touches the UI module has already processed, and its lookup also
        /// compares the id against device ids, so a new touch can be matched to the finger already
        /// holding the joystick and be wrongly reported as over UI.
        /// </summary>
        private bool IsIOSTouchStartBlocked(Vector2 screenPosition)
        {
            if (IsInJoystickZone(screenPosition))
                return true;

            EventSystem eventSystem = EventSystem.current;
            if (eventSystem == null)
                return false;

            _iosUiHits.Clear();
            eventSystem.RaycastAll(new PointerEventData(eventSystem) { position = screenPosition }, _iosUiHits);
            return _iosUiHits.Count > 0;
        }

        private void OnDisable() => _iosLook.Reset();

        private void OnApplicationPause(bool paused)
        {
            if (paused)
                _iosLook.Reset();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused)
                _iosLook.Reset();
        }
#endif

        /// <summary>
        /// True inside the area where the movement joystick takes touches. Measured from the joystick itself,
        /// so no strip of screen is left that neither walks nor looks.
        /// </summary>
        private bool IsInJoystickZone(Vector2 screenPosition)
        {
            if (_joystickRect == null)
            {
                Joystick joystick = FindFirstObjectByType<Joystick>();
                if (joystick == null)
                    return screenPosition.x < Screen.width * 0.35f;

                _joystickRect = joystick.GetComponent<RectTransform>();
                _joystickCanvas = joystick.GetComponentInParent<Canvas>();
            }

            Canvas root = _joystickCanvas != null ? _joystickCanvas.rootCanvas : null;
            Camera uiCamera = root != null && root.renderMode != RenderMode.ScreenSpaceOverlay ? root.worldCamera : null;
            return RectTransformUtility.RectangleContainsScreenPoint(_joystickRect, screenPosition, uiCamera);
        }

        /// <summary>
        /// Checks if a touch position/ID is over blocking UI (buttons, panels) or in the movement joystick area.
        /// </summary>
        private bool IsTouchOverBlockingUI(int fingerId, Vector2 screenPosition)
        {
            if (IsInJoystickZone(screenPosition))
            {
                return true;
            }

            // Check if touch is over any UI elements (buttons, menus, popups)
            if (EventSystem.current != null)
            {
                if (EventSystem.current.IsPointerOverGameObject(fingerId))
                {
                    return true;
                }
            }

            return false;
        }
    }
}

