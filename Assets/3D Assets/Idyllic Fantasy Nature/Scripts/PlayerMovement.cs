using UnityEngine;
using System;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace IdyllicFantasyNature
{
    public class PlayerMovement : MonoBehaviour
    {
        [SerializeField] private Joystick _joystick;
        [Range(1f, 20f)]
        [SerializeField] private float _movementSpeed;
        [Tooltip("run multiplier of the movement speed")]
        [Range(1f, 20f)]
        [SerializeField] private float _runMultiplier;
        [SerializeField] private float _jumpHeight = 1.5f;
        [SerializeField] private float _gravity = -9.81f;

        // ─── Auto Climb Settings ─────────────────────────────────────
        [Header("Auto Climb")]
        [Tooltip("Automatically pull the player onto low ledges they walk into. Turn this off to leave " +
                 "them with nothing but the CharacterController's own step offset.")]
        public bool autoClimbEnabled = true;

        [Tooltip("Ledges shorter than this are already handled by the CharacterController's step offset, " +
                 "so the climb ignores them and the player just walks up.")]
        [Range(0.05f, 1f)]
        public float minClimbHeight = 0.3f;

        [Tooltip("The tallest ledge the player can pull themselves onto. Anything higher stays a wall.")]
        [Range(0.3f, 3f)]
        public float maxClimbHeight = 1.5f;

        [Tooltip("How far past the player's body to look for a ledge to climb.")]
        [Range(0.05f, 1.5f)]
        public float climbCheckDistance = 0.35f;

        [Tooltip("How long a climb takes from start to finish. Short values feel snappy, long ones cinematic.")]
        [Range(0.1f, 1.5f)]
        public float climbDuration = 0.4f;

        [Tooltip("Surfaces the climb is allowed to see. Leave as Everything unless the garden has " +
                 "collider-only helpers the player should walk through.")]
        public LayerMask climbLayerMask = ~0;

        [Tooltip("Vertical progress over the climb (0→1). Front-loaded so the player rises first, " +
                 "then settles forward onto the ledge.")]
        public AnimationCurve climbRiseCurve = new AnimationCurve(
            new Keyframe(0f, 0f, 0f, 2.4f),
            new Keyframe(0.55f, 1f, 0f, 0f),
            new Keyframe(1f, 1f, 0f, 0f)
        );

        [Tooltip("Forward progress over the climb (0→1). Back-loaded so the player clears the edge " +
                 "before moving over it.")]
        public AnimationCurve climbForwardCurve = new AnimationCurve(
            new Keyframe(0f, 0f, 0f, 0f),
            new Keyframe(0.4f, 0.15f, 0.7f, 0.7f),
            new Keyframe(1f, 1f, 1.2f, 0f)
        );

        // ─── Stuck Detection / Auto-Unstick ─────────────────────────
        [Header("Stuck / Auto-Unstick")]
        [Tooltip("Minimum joystick/input magnitude before the player counts as 'trying to move'.")]
        [Range(0f, 1f)]
        public float stuckInputThreshold = 0.5f;

        [Tooltip("If the player moves less than this many meters (horizontally) while trying to move, they're considered stuck.")]
        public float stuckDisplacementThreshold = 1f;

        [Tooltip("How long the player must be stuck before an auto-jump frees them.")]
        public float stuckDuration = 3f;

        [Tooltip("Upward velocity applied to free a stuck player.")]
        public float unstickJumpForce = 6f;

        private float _stuckTimer;
        private Vector3 _stuckOriginPosition;
        private bool _isTrackingStuck;

        [Header("Audio Settings")]
        [SerializeField] private float _walkStepInterval = 0.5f;
        [Range(0f, 1f)]
        [SerializeField] private float _footstepVolume = 0.8f;
        [Range(0f, 1f)]
        [SerializeField] private float _breathingVolume = 0.4f;

        // ─── Inspector Mode Settings ─────────────────────────────────
        [Header("Inspector Mode")]
        [Tooltip("Target Y elevation above the starting ground level when Inspector Mode is active.")]
        public float inspectorModeHeight = 25f;

        [Tooltip("Movement speed while in Inspector Mode.")]
        [Range(5f, 50f)]
        public float inspectorModeSpeed = 15f;

        [Tooltip("Vertical (up/down) movement speed in Inspector Mode. On mobile, use the UI buttons.")]
        [Range(2f, 30f)]
        public float inspectorModeVerticalSpeed = 8f;

        [Tooltip("Smoothing time for Inspector Mode movement. Lower = snappier, higher = more cinematic.")]
        [Range(0.02f, 0.5f)]
        public float inspectorModeSmoothTime = 0.15f;
        private Vector3 _inspectorFlyVelocity, _inspectorFlyAccel;

        // The old position-SmoothDamp only delivered ~10% (60 fps) to ~20% (30 fps) of inspectorModeSpeed, and the
        // speed slider / serialized values were tuned against that. 0.2 keeps the speed phones actually had.
        private const float InspectorFlightSpeedScale = 0.2f;

        [Tooltip("How far the on-screen joystick must be pushed (0-1) before walking starts blending into running. " +
                 "At the rim the player moves at full run speed.")]
        [Range(0.5f, 1f)] public float joystickRunStart = 0.75f;

        [Tooltip("How fast the player rises/descends when entering/exiting Inspector Mode.")]
        [Range(1f, 10f)]
        public float inspectorModeTransitionSpeed = 3f;

        [Tooltip("Speed boost multiplier when holding shift in Inspector Mode.")]
        [Range(1f, 5f)]
        public float inspectorModeBoostMultiplier = 2.5f;

        [Tooltip("Scenes where the player is always in Inspector Mode: they fly the whole time and " +
                 "there is no walking at all. Matched against the active scene's name.")]
        public string[] inspectorModeOnlyScenes = { "Outer Garden" };

        // ─── Inspector Mode Runtime State ────────────────────────────
        private bool _isInspectorMode = false;
        private bool _isTransitioning = false;
        private Vector3 _inspectorSmoothVelocity;
        private Vector3 _savedGroundPosition;
        private float _targetInspectorY;
        private float _inspectorVerticalInput = 0f; // Set by UI buttons on mobile

        /// <summary>Whether Inspector Mode is currently active.</summary>
        public bool IsInspectorMode => _isInspectorMode;

        /// <summary>
        /// True in the scenes listed in <see cref="inspectorModeOnlyScenes"/>: Inspector Mode is entered
        /// on load and can never be left, so the player only ever flies there.
        /// </summary>
        public bool IsInspectorModeLocked { get; private set; }

        /// <summary>Fired when Inspector Mode is toggled. True = entering, False = exiting.</summary>
        public event Action<bool> OnInspectorModeChanged;

        // ─── Auto Climb Runtime State ────────────────────────────────
        private bool _isClimbing;
        private float _climbTimer;
        private Vector3 _climbStartPosition;
        private Vector3 _climbEndPosition;

        /// <summary>Whether the player is currently being carried over a ledge.</summary>
        public bool IsClimbing => _isClimbing;

        /// <summary>Fired when a climb starts (true) and when it finishes (false).</summary>
        public event Action<bool> OnClimbStateChanged;

        // ─── Autopilot (driven by PlayerAutoWalker) ──────────────────
        private Vector3 _autoMoveDirection;
        private bool _autoMoveRun;

        /// <summary>
        /// True on any frame the player is pushing the joystick, keyboard or gamepad. The autopilot
        /// watches this to hand control straight back the moment the player asks for it.
        /// </summary>
        public bool HasManualMoveInput { get; private set; }

        /// <summary>True while an autopilot direction is being fed in.</summary>
        public bool IsAutoMoving => _autoMoveDirection != Vector3.zero;

        // ─── Camera Reference (for Inspector Mode flight direction) ──
        private Camera _mainCamera;

        // ─── Normal Mode State ───────────────────────────────────────
        private CharacterController characterController;
        private Vector3 _controllerVelocity;
        private AudioSource _footstepSource;
        private AudioSource _breathingSource;
        private float _footstepTimer;


        private void Awake()
        {
            Application.targetFrameRate = 60; // Cap frame rate to 60 FPS for consistent movement and audio timing
        }

        // Start is called before the first frame update
        void Start()
        {
            characterController = GetComponent<CharacterController>();
            _mainCamera = Camera.main;

            if (_joystick == null)
            {
                _joystick = FindObjectOfType<Joystick>();
            }

            // Initialize Audio Sources
            _footstepSource = gameObject.AddComponent<AudioSource>();
            _footstepSource.playOnAwake = false;
            _footstepSource.spatialBlend = 0f; // 2D player audio

            _breathingSource = gameObject.AddComponent<AudioSource>();
            _breathingSource.playOnAwake = false;
            _breathingSource.loop = true;
            _breathingSource.spatialBlend = 0f; // 2D player audio

            IsInspectorModeLocked = IsInspectorModeOnlyScene();
            if (IsInspectorModeLocked)
            {
                EnterInspectorMode();
            }
        }

        /// <summary>True when the active scene is one of <see cref="inspectorModeOnlyScenes"/>.</summary>
        private bool IsInspectorModeOnlyScene()
        {
            if (inspectorModeOnlyScenes == null || inspectorModeOnlyScenes.Length == 0) return false;

            string sceneName = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            foreach (string name in inspectorModeOnlyScenes)
            {
                if (!string.IsNullOrEmpty(name) &&
                    string.Equals(name, sceneName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        // Update is called once per frame
        void Update()
        {
            // Riding: the AnimalRider carries the player and reads the controls through ReadMoveInput.
            if (_isMounted)
            {
                HasManualMoveInput = ReadMoveInput(out _) != Vector2.zero;
                return;
            }

            if (_isInspectorMode || _isTransitioning)
            {
                UpdateInspectorMode();
            }
            else
            {
                UpdateNormalMode();
            }
        }

        // ═════════════════════════════════════════════════════════════
        //  NORMAL MODE (original movement logic)
        // ═════════════════════════════════════════════════════════════

        private void UpdateNormalMode()
        {
            // A climb owns the transform until it finishes — gravity and input would fight it.
            if (_isClimbing)
            {
                UpdateClimb();
                return;
            }

            // Keeps the controller firmly grounded on terrain slopes and prevents air-state flickering
            if (characterController.isGrounded && _controllerVelocity.y < 0)
            {
                _controllerVelocity.y = -2f;
            }

            if (characterController.isGrounded && IsJumpPressed())
            {
                _controllerVelocity.y = Mathf.Sqrt(_jumpHeight * -2f * _gravity);
            }

            // get the movement input (joystick with keyboard fallback)
            Vector2 moveInput = ReadMoveInput(out bool fromJoystick);
            float moveX = moveInput.x;
            float moveZ = moveInput.y;

            HasManualMoveInput = moveX != 0f || moveZ != 0f;

            // moves the controller in the desired direction on the x- and z-axis
            Vector3 movement = transform.right * moveX + transform.forward * moveZ;

            // Autopilot only steers while the player's hands are off the controls. The walker cancels
            // itself off HasManualMoveInput, but this keeps the frame the player grabs the stick theirs.
            bool autoMoving = !HasManualMoveInput && _autoMoveDirection != Vector3.zero;
            if (autoMoving)
            {
                movement = _autoMoveDirection;
            }

            // Walking into a low ledge lifts the player over it instead of stopping them dead.
            if (TryStartClimb(movement))
            {
                return;
            }

            // the controller is able to run
            bool runPressed = IsRunPressed();

            // Touch players have no run key: pushing the stick out towards its rim blends walk into run,
            // so speed stays continuous with how far the thumb travels instead of capping at walking pace.
            float runBlend = runPressed ? 1f : 0f;
            if (!runPressed && fromJoystick && !autoMoving)
            {
                runBlend = Mathf.InverseLerp(joystickRunStart, 1f, moveInput.magnitude);
                runPressed = runBlend >= 0.5f;
            }

            if (autoMoving) { runPressed = _autoMoveRun; runBlend = runPressed ? 1f : 0f; }

            float currentSpeed = _movementSpeed + _runMultiplier * runBlend;
            Vector3 totalVelocity = movement * currentSpeed;

            if (_noStandPush.sqrMagnitude > 0.0001f)
            {
                totalVelocity += _noStandPush;
                _noStandPush = Vector3.MoveTowards(_noStandPush, Vector3.zero, NoStandPushSpeed * 4f * Time.deltaTime);
            }

            // gravity affects the controller on the y-axis
            _controllerVelocity.y += _gravity * Time.deltaTime;
            totalVelocity.y = _controllerVelocity.y;

            // Single move call per frame for optimal physics collision and terrain sliding
            characterController.Move(totalVelocity * Time.deltaTime);

            // If the player is pushing the joystick but the terrain/geometry won't let them through,
            // give them a small hop to break free instead of leaving them stuck in place.
            float inputMagnitude = autoMoving ? movement.magnitude : new Vector2(moveX, moveZ).magnitude;
            HandleStuckDetection(inputMagnitude);

            // Handle player audio state
            bool isMoving = HasManualMoveInput || autoMoving;
            bool isRunning = runPressed && isMoving;
            HandleMovementAudio(isMoving, isRunning);
        }

        /// <summary>
        /// Tracks whether the player is actively trying to move (joystick/input above
        /// <see cref="stuckInputThreshold"/>) but has covered less than <see cref="stuckDisplacementThreshold"/>
        /// for <see cref="stuckDuration"/> seconds. When that happens, they're freed with a small upward hop
        /// so gravity and the next frame's input can carry them clear of whatever is blocking them.
        /// </summary>
        private void HandleStuckDetection(float inputMagnitude)
        {
            if (!characterController.isGrounded || inputMagnitude < stuckInputThreshold)
            {
                _isTrackingStuck = false;
                _stuckTimer = 0f;
                return;
            }

            if (!_isTrackingStuck)
            {
                _isTrackingStuck = true;
                _stuckTimer = 0f;
                _stuckOriginPosition = transform.position;
                return;
            }

            _stuckTimer += Time.deltaTime;

            Vector3 delta = transform.position - _stuckOriginPosition;
            delta.y = 0f;

            if (delta.magnitude >= stuckDisplacementThreshold)
            {
                // Making real progress — restart the window from here.
                _stuckTimer = 0f;
                _stuckOriginPosition = transform.position;
                return;
            }

            if (_stuckTimer >= stuckDuration)
            {
                FreeFromStuck();
            }
        }

        /// <summary>Gives the player an upward hop to break free of whatever is blocking their movement.</summary>
        private void FreeFromStuck()
        {
            _controllerVelocity.y = unstickJumpForce;
            _isTrackingStuck = false;
            _stuckTimer = 0f;
        }

        // ═════════════════════════════════════════════════════════════
        //  INSPECTOR MODE (free-roam flight, no collision)
        // ═════════════════════════════════════════════════════════════

        private void UpdateInspectorMode()
        {
            // Ensure camera reference
            if (_mainCamera == null)
            {
                _mainCamera = Camera.main;
                if (_mainCamera == null) return;
            }

            // ── Handle height transition (Jumping up) ────────────────
            if (_isTransitioning)
            {
                Vector3 pos = transform.position;
                
                // Use SmoothDamp for a "jump-like" feel (fast start, decelerates at peak)
                float smoothTime = 1f / Mathf.Max(0.1f, inspectorModeTransitionSpeed);
                pos.y = Mathf.SmoothDamp(pos.y, _targetInspectorY, ref _inspectorSmoothVelocity.y, smoothTime);
                transform.position = pos;

                // Stop transition when close to target height
                if (Mathf.Abs(pos.y - _targetInspectorY) < 0.1f)
                {
                    pos.y = _targetInspectorY;
                    transform.position = pos;
                    _isTransitioning = false;
                }

                // Don't allow movement input during the initial jump up
                return;
            }

            // If not in inspector mode and not transitioning, bail (shouldn't happen)
            if (!_isInspectorMode) return;

            // ── Read movement input ──────────────────────────────────
            Vector2 moveInput = ReadMoveInput(out _);
            float moveX = moveInput.x;
            float moveZ = moveInput.y;

            HasManualMoveInput = moveX != 0f || moveZ != 0f;

            // ── Read vertical input (keyboard: Space=up, Ctrl=down) ──
            float verticalInput = _inspectorVerticalInput; // From UI buttons (mobile)
#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null)
            {
                if (Keyboard.current.spaceKey.isPressed) verticalInput = 1f;
                else if (Keyboard.current.leftCtrlKey.isPressed) verticalInput = -1f;
            }
#else
            if (Input.GetKey(KeyCode.Space)) verticalInput = 1f;
            else if (Input.GetKey(KeyCode.LeftControl)) verticalInput = -1f;
#endif

            // ── Speed boost (Shift) ──────────────────────────────────
            float speedMul = 1f;
#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null && Keyboard.current.leftShiftKey.isPressed)
            {
                speedMul = inspectorModeBoostMultiplier;
            }
#else
            if (Input.GetKey(KeyCode.LeftShift)) speedMul = inspectorModeBoostMultiplier;
#endif

            // ── Calculate desired movement in camera space ────────────
            // Use camera's forward/right projected onto the horizontal plane for XZ movement,
            // and world up for vertical movement
            Transform camTransform = _mainCamera.transform;
            Vector3 camForward = camTransform.forward;
            Vector3 camRight = camTransform.right;

            // For horizontal movement, project camera vectors onto XZ plane
            Vector3 flatForward = new Vector3(camForward.x, 0f, camForward.z).normalized;
            Vector3 flatRight = new Vector3(camRight.x, 0f, camRight.z).normalized;

            // Allow looking direction to also influence vertical movement when looking up/down
            float lookVerticalInfluence = camForward.y;

            Vector3 desiredMove = (flatRight * moveX + flatForward * moveZ);
            // Add vertical component from look direction when moving forward/backward
            desiredMove.y += lookVerticalInfluence * moveZ * 0.5f;
            // Add explicit vertical input
            desiredMove.y += verticalInput;

            desiredMove *= inspectorModeSpeed * InspectorFlightSpeedScale * speedMul;

            // ── Apply smooth damping ─────────────────────────────────
            // Smooth the velocity, not the position: damping towards a target one frame ahead made the
            // flight speed a fraction of inspectorModeSpeed and frame-rate dependent (faster at low FPS).
            _inspectorFlyVelocity = Vector3.SmoothDamp(
                _inspectorFlyVelocity,
                desiredMove,
                ref _inspectorFlyAccel,
                inspectorModeSmoothTime
            );
            transform.position += _inspectorFlyVelocity * Time.deltaTime;
        }

        // ═════════════════════════════════════════════════════════════
        //  AUTO CLIMB
        //
        //  There is no jump button: walking into anything low enough to
        //  step onto carries the player over it. Detection is a two-part
        //  probe — find the face blocking us, then find the top of it —
        //  so gentle slopes (which the controller already walks up) never
        //  trigger a climb.
        // ═════════════════════════════════════════════════════════════

        /// <summary>
        /// Looks for a climbable ledge in <paramref name="movement"/>'s direction and begins the climb if
        /// one is there. Returns true when a climb started, in which case the caller must not move the
        /// controller this frame.
        /// </summary>
        private bool TryStartClimb(Vector3 movement)
        {
            if (!autoClimbEnabled || _isClimbing) return false;
            if (characterController == null || !characterController.enabled) return false;

            // Only climb from the ground, and only when actually walking into something.
            if (!characterController.isGrounded) return false;

            Vector3 direction = new Vector3(movement.x, 0f, movement.z);
            if (direction.sqrMagnitude < 0.0001f) return false;
            direction.Normalize();

            float radius = characterController.radius;
            float height = characterController.height;
            Vector3 center = transform.position + characterController.center;
            float feetY = center.y - height * 0.5f;

            // ── 1. Is something solid right in front of the player's shins? ──
            Vector3 shinProbe = new Vector3(center.x, feetY + minClimbHeight * 0.5f, center.z);
            if (!Physics.Raycast(shinProbe, direction, out RaycastHit faceHit,
                                 radius + climbCheckDistance, climbLayerMask, QueryTriggerInteraction.Ignore))
            {
                return false;
            }

            // A walkable slope is not a ledge — the controller handles those on its own, and climbing
            // them would turn every hillside into a series of hops.
            if (Vector3.Angle(faceHit.normal, Vector3.up) < characterController.slopeLimit) return false;

            // ── 2. Where is the top of it? Drop a ray from above, just past the face. ──
            Vector3 justPastFace = faceHit.point + direction * 0.05f;
            Vector3 topProbe = new Vector3(justPastFace.x, feetY + maxClimbHeight + 0.05f, justPastFace.z);
            if (!Physics.Raycast(topProbe, Vector3.down, out RaycastHit topHit,
                                 maxClimbHeight + 0.05f, climbLayerMask, QueryTriggerInteraction.Ignore))
            {
                return false; // Taller than maxClimbHeight, or no top at all — it stays a wall.
            }

            // The player has to be able to stand on what they land on.
            if (Vector3.Angle(topHit.normal, Vector3.up) > characterController.slopeLimit) return false;

            // Animals are never ledges: climbing used to put the player on a horse's back (QA v1.12.8 #12).
            if (IsNoStandSurface(faceHit.collider) || IsNoStandSurface(topHit.collider)) return false;

            float rise = topHit.point.y - feetY;
            if (rise < minClimbHeight || rise > maxClimbHeight) return false;

            // ── 3. Is there room up there for the player's whole body? ──
            Vector3 landingFeet = new Vector3(
                faceHit.point.x + direction.x * (radius + characterController.skinWidth),
                topHit.point.y + characterController.skinWidth,
                faceHit.point.z + direction.z * (radius + characterController.skinWidth));

            float capsuleHalf = Mathf.Max(0f, height * 0.5f - radius);
            Vector3 landingCenter = landingFeet + Vector3.up * (height * 0.5f);
            if (Physics.CheckCapsule(landingCenter - Vector3.up * capsuleHalf,
                                     landingCenter + Vector3.up * capsuleHalf,
                                     radius * 0.95f, climbLayerMask, QueryTriggerInteraction.Ignore))
            {
                return false; // Low ceiling, another object on the ledge — nowhere to land.
            }

            BeginClimb(landingCenter - characterController.center);
            return true;
        }

        /// <summary>Starts carrying the player to <paramref name="destination"/> (a transform position).</summary>
        private void BeginClimb(Vector3 destination)
        {
            _isClimbing = true;
            _climbTimer = 0f;
            _climbStartPosition = transform.position;
            _climbEndPosition = destination;
            _controllerVelocity = Vector3.zero;

            // The controller would resolve the ledge as a collision and cancel the motion, so the climb
            // drives the transform directly and hands control back when it lands.
            characterController.enabled = false;

            PlayClimbSound();
            OnClimbStateChanged?.Invoke(true);
        }

        /// <summary>Advances the current climb, re-enabling normal movement once it lands.</summary>
        private void UpdateClimb()
        {
            _climbTimer += Time.deltaTime;
            float t = climbDuration <= 0f ? 1f : Mathf.Clamp01(_climbTimer / climbDuration);

            // Rise and forward travel are curved separately: up first, then over. Moving on both axes at
            // once would drag the player through the corner of the ledge.
            float rise = climbRiseCurve != null ? climbRiseCurve.Evaluate(t) : t;
            float forward = climbForwardCurve != null ? climbForwardCurve.Evaluate(t) : t;

            Vector3 position;
            position.x = Mathf.LerpUnclamped(_climbStartPosition.x, _climbEndPosition.x, forward);
            position.z = Mathf.LerpUnclamped(_climbStartPosition.z, _climbEndPosition.z, forward);
            position.y = Mathf.LerpUnclamped(_climbStartPosition.y, _climbEndPosition.y, rise);
            transform.position = position;

            if (t >= 1f)
            {
                EndClimb();
            }
        }

        /// <summary>Settles the player on the ledge and gives the CharacterController back control.</summary>
        private void EndClimb()
        {
            transform.position = _climbEndPosition;
            _isClimbing = false;
            _climbTimer = 0f;
            _controllerVelocity = Vector3.zero;

            // Inspector Mode may have been entered mid-climb; it owns the controller's enabled state.
            if (!_isInspectorMode && !_isTransitioning && characterController != null)
            {
                characterController.enabled = true;
            }

            OnClimbStateChanged?.Invoke(false);
        }

        /// <summary>
        /// Plays a single footstep as the player pushes off. There is no dedicated climb clip, and a
        /// step reads as effort well enough without shipping a new asset.
        /// </summary>
        private void PlayClimbSound()
        {
            if (_footstepSource == null || AudioManager.Instance == null) return;

            AudioClip clip = AudioManager.Instance.NextClip(SoundEffect.Walk);
            if (clip == null) return;

            _footstepSource.mute = AudioManager.Instance.IsSfxMuted;
            _footstepSource.pitch = UnityEngine.Random.Range(0.75f, 0.85f); // Lower than a walking step.
            _footstepSource.PlayOneShot(clip, _footstepVolume);
            _footstepTimer = 0f;
        }

        // ═════════════════════════════════════════════════════════════
        //  INSPECTOR MODE PUBLIC API
        // ═════════════════════════════════════════════════════════════

        /// <summary>
        /// Toggles Inspector Mode on or off.
        /// </summary>
        public void ToggleInspectorMode()
        {
            if (!enabled) return; // HoverLocomotion owns the movement: there is no flight to toggle.
            if (_isTransitioning) return; // Don't toggle during transition
            if (IsInspectorModeLocked) return; // This scene is flight-only — there is nothing to toggle.

            if (_isInspectorMode)
            {
                ExitInspectorMode();
            }
            else
            {
                EnterInspectorMode();
            }
        }

        /// <summary>
        /// Enters Inspector Mode: disables collision, elevates player, enables free-flight.
        /// </summary>
        public void EnterInspectorMode()
        {
            if (_isInspectorMode || _isTransitioning || _isMounted) return;

            // A climb in flight would keep driving the transform from Update; drop it where it is.
            if (_isClimbing)
            {
                _isClimbing = false;
                _climbTimer = 0f;
                OnClimbStateChanged?.Invoke(false);
            }

            _isInspectorMode = true;
            _isTransitioning = true;
            _inspectorSmoothVelocity = Vector3.zero;
            _inspectorFlyVelocity = _inspectorFlyAccel = Vector3.zero;

            // Save current ground position to return to later
            _savedGroundPosition = transform.position;
            _targetInspectorY = transform.position.y + inspectorModeHeight;

            // Disable CharacterController for collision-free movement
            characterController.enabled = false;

            // Stop all movement audio
            StopAllMovementAudio();

            // Notify listeners
            OnInspectorModeChanged?.Invoke(true);

            Debug.Log($"[PlayerMovement] Inspector Mode ENABLED — rising to Y={_targetInspectorY:F1}");
        }

        /// <summary>
        /// Exits Inspector Mode: immediately re-enables collision to allow realistic falling via gravity.
        /// </summary>
        public void ExitInspectorMode()
        {
            if (!_isInspectorMode) return;
            if (IsInspectorModeLocked) return; // Flight-only scene: walking is never available here.

            _isInspectorMode = false;
            
            // No downward transition — we just let gravity pull them down realistically!
            _isTransitioning = false;
            _inspectorSmoothVelocity = Vector3.zero;
            _inspectorFlyVelocity = _inspectorFlyAccel = Vector3.zero;

            // Re-enable CharacterController immediately so gravity in UpdateNormalMode takes over
            characterController.enabled = true;
            _controllerVelocity = Vector3.zero; // Start falling from 0 velocity

            // Stop all movement audio
            StopAllMovementAudio();

            // Notify listeners
            OnInspectorModeChanged?.Invoke(false);

            Debug.Log("[PlayerMovement] Inspector Mode DISABLED — falling to ground via physics.");
        }

        /// <summary>
        /// Sets vertical input for Inspector Mode from UI buttons (mobile).
        /// Pass 1 for up, -1 for down, 0 for neutral.
        /// </summary>
        public void SetInspectorVerticalInput(float value)
        {
            _inspectorVerticalInput = Mathf.Clamp(value, -1f, 1f);
        }

        // ═════════════════════════════════════════════════════════════
        //  AUTOPILOT API (used by PlayerAutoWalker)
        // ═════════════════════════════════════════════════════════════

        /// <summary>
        /// Walks the player in world-space <paramref name="worldDirection"/> (XZ, magnitude 0..1) until
        /// changed or cleared. Normal Mode only — gravity, auto-climb, unstick and footsteps all apply
        /// exactly as they do for the joystick. Manual input always overrides it for that frame.
        /// </summary>
        public void SetAutoMove(Vector3 worldDirection, bool run)
        {
            worldDirection.y = 0f;
            _autoMoveDirection = Vector3.ClampMagnitude(worldDirection, 1f);
            _autoMoveRun = run;
        }

        /// <summary>Stops any autopilot movement.</summary>
        public void ClearAutoMove()
        {
            _autoMoveDirection = Vector3.zero;
            _autoMoveRun = false;
        }

        // ═════════════════════════════════════════════════════════════
        //  INPUT + RIDING API (used by AnimalRider)
        // ═════════════════════════════════════════════════════════════

        private bool _isMounted;

        /// <summary>True while the player is sitting on an animal; walking is suspended.</summary>
        public bool IsMounted => _isMounted;

        /// <summary>
        /// The movement input this frame: joystick first, then keyboard (WASD / arrows), then gamepad.
        /// x is strafe/turn, y is forward/back, each -1..1. <paramref name="fromJoystick"/> says whether
        /// the on-screen joystick supplied it, since only that one has a meaningful "how far" pushed.
        /// </summary>
        public Vector2 ReadMoveInput(out bool fromJoystick)
        {
            fromJoystick = false;

            if (_joystick != null && _joystick.Direction != Vector2.zero)
            {
                fromJoystick = true;
                return new Vector2(_joystick.Horizontal, _joystick.Vertical);
            }

            float moveX = 0f;
            float moveZ = 0f;
#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null)
            {
                if (Keyboard.current.aKey.isPressed || Keyboard.current.leftArrowKey.isPressed) moveX = -1f;
                else if (Keyboard.current.dKey.isPressed || Keyboard.current.rightArrowKey.isPressed) moveX = 1f;

                if (Keyboard.current.sKey.isPressed || Keyboard.current.downArrowKey.isPressed) moveZ = -1f;
                else if (Keyboard.current.wKey.isPressed || Keyboard.current.upArrowKey.isPressed) moveZ = 1f;
            }
            if (Gamepad.current != null && moveX == 0f && moveZ == 0f)
            {
                Vector2 stick = Gamepad.current.leftStick.ReadValue();
                moveX = stick.x;
                moveZ = stick.y;
            }
#else
            moveX = Input.GetAxis("Horizontal");
            moveZ = Input.GetAxis("Vertical");
#endif
            return new Vector2(moveX, moveZ);
        }

        /// <summary>
        /// Up/down input this frame, -1..1: Space / left Ctrl on the keyboard, else the on-screen up and
        /// down buttons (see <see cref="SetInspectorVerticalInput"/>). Used for flying mounts.
        /// </summary>
        public float ReadVerticalInput()
        {
#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null)
            {
                if (Keyboard.current.spaceKey.isPressed) return 1f;
                if (Keyboard.current.leftCtrlKey.isPressed) return -1f;
            }
            if (Gamepad.current != null)
            {
                if (Gamepad.current.buttonSouth.isPressed) return 1f;
                if (Gamepad.current.buttonEast.isPressed) return -1f;
            }
#else
            if (Input.GetKey(KeyCode.Space)) return 1f;
            if (Input.GetKey(KeyCode.LeftControl)) return -1f;
#endif
            return _inspectorVerticalInput;
        }

        /// <summary>Whether the jump key was pressed this frame (Space).</summary>
        private bool IsJumpPressed()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.Space);
#endif
        }

        /// <summary>Whether the run key is held (left or right shift).</summary>
        public bool IsRunPressed()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && (Keyboard.current.leftShiftKey.isPressed || Keyboard.current.rightShiftKey.isPressed);
#else
            return Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
#endif
        }

        /// <summary>
        /// Puts the player on (true) or off (false) a mount. While mounted the CharacterController is off,
        /// so the rider can move the transform freely, and walking, climbing and footsteps all stop.
        /// Getting off hands the controller back unless Inspector Mode has since taken it.
        /// </summary>
        public void SetMounted(bool mounted)
        {
            if (_isMounted == mounted) return;
            _isMounted = mounted;

            _controllerVelocity = Vector3.zero;
            _isTrackingStuck = false;
            _stuckTimer = 0f;

            if (mounted)
            {
                if (_isClimbing)
                {
                    _isClimbing = false;
                    _climbTimer = 0f;
                    OnClimbStateChanged?.Invoke(false);
                }

                ClearAutoMove();
                StopAllMovementAudio();
                if (characterController != null) characterController.enabled = false;
            }
            else if (!_isInspectorMode && !_isTransitioning && characterController != null)
            {
                characterController.enabled = true;
            }
        }

        // ═════════════════════════════════════════════════════════════
        //  MOVEMENT SPEED SETTINGS API (Normal + Inspector Mode)
        // ═════════════════════════════════════════════════════════════

        /// <summary>Current Normal Mode movement speed.</summary>
        public float MovementSpeed => _movementSpeed;

        /// <summary>Sets Normal Mode movement speed (clamped to the same range as the inspector slider, 1-20).</summary>
        public void SetMovementSpeed(float value)
        {
            _movementSpeed = Mathf.Clamp(value, 1f, 20f);
        }

        /// <summary>Sets Inspector Mode movement speed (clamped to the same range as the inspector slider, 5-50).</summary>
        public void SetInspectorModeSpeed(float value)
        {
            inspectorModeSpeed = Mathf.Clamp(value, 5f, 50f);
        }

        private void StopAllMovementAudio()
        {
            if (_footstepSource != null && _footstepSource.isPlaying)
            {
                _footstepSource.Stop();
            }
            if (_breathingSource != null && _breathingSource.isPlaying)
            {
                _breathingSource.Stop();
            }
        }

        private AudioClip _cachedBreathingClip;
        private bool _breathingLookedUp;

        private void HandleMovementAudio(bool isMoving, bool isRunning)
        {
            if (AudioManager.Instance == null) return;

            AudioClip breathingClip = null;

            if (AudioManager.Instance.sounds != null)
            {
                if (!_breathingLookedUp)
                {
                    var breathingSound = System.Array.Find(AudioManager.Instance.sounds, s => s.effect == SoundEffect.Breathing);
                    _cachedBreathingClip = breathingSound != null ? breathingSound.clip : null;
                    _breathingLookedUp = true;
                }
                breathingClip = _cachedBreathingClip;
            }

            if (isMoving)
            {
                // Stop breathing
                if (_breathingSource != null && _breathingSource.isPlaying)
                {
                    _breathingSource.Stop();
                }

                // Handle footsteps timer
                _footstepTimer += Time.deltaTime;
                float interval = isRunning ? (_walkStepInterval / 2f) : _walkStepInterval;
                if (_footstepTimer >= interval)
                {
                    _footstepTimer = 0f;

                    // Asked for one step at a time rather than read off the Sound directly, so the
                    // library's alternates actually rotate. Reading `.clip` played the same single
                    // recording on every step, which is what turned walking into a mechanical tick.
                    AudioClip clipToPlay = AudioManager.Instance.NextClip(isRunning ? SoundEffect.Run : SoundEffect.Walk);
                    if (clipToPlay == null) clipToPlay = AudioManager.Instance.NextClip(SoundEffect.Walk);

                    if (clipToPlay != null && _footstepSource != null)
                    {
                        _footstepSource.mute = AudioManager.Instance.IsSfxMuted;
                        _footstepSource.pitch = UnityEngine.Random.Range(0.9f, 1.1f); // slight pitch variation
                        _footstepSource.PlayOneShot(clipToPlay, _footstepVolume);
                    }
                }
            }
            else
            {
                // Idle - stop footsteps, play breathing
                _footstepTimer = _walkStepInterval; // Reset so next step triggers immediately when walking starts

                if (breathingClip != null && _breathingSource != null)
                {
                    if (!_breathingSource.isPlaying)
                    {
                        _breathingSource.clip = breathingClip;
                        _breathingSource.volume = _breathingVolume;
                        _breathingSource.Play();
                    }
                }
                else if (_breathingSource != null && _breathingSource.isPlaying)
                {
                    _breathingSource.Stop();
                }
            }
        }

        private float _lastBoundaryToastTime = -10f;

        private void ShowBoundaryToast()
        {
            if (Time.time - _lastBoundaryToastTime > 3f)
            {
                _lastBoundaryToastTime = Time.time;
                if (ToastMessageManager.Instance != null)
                {
                    ToastMessageManager.Instance.ShowToast("Unlocked area ends here. Progress to higher level to unlock new areas.", Color.white);
                }
            }
        }

        /// <summary>Horizontal push-off applied while the player stands on an animal; decays each frame.</summary>
        private Vector3 _noStandPush;

        private const float NoStandPushSpeed = 3.5f;

        private static readonly System.Collections.Generic.Dictionary<int, bool> NoStandCache =
            new System.Collections.Generic.Dictionary<int, bool>();

        /// <summary>
        /// True for colliders the player must not stand on: any animal (wandering, placed or ridden).
        /// Cached per collider since OnControllerColliderHit fires every frame while touching.
        /// </summary>
        private static bool IsNoStandSurface(Collider c)
        {
            if (c == null) return false;
            int id = c.GetInstanceID();
            if (NoStandCache.TryGetValue(id, out bool v)) return v;
            v = c.GetComponentInParent<GrazingAnimal>() != null || c.GetComponentInParent<PlacedAnimal>() != null;
            if (NoStandCache.Count > 4096) NoStandCache.Clear();
            NoStandCache[id] = v;
            return v;
        }

        private void OnControllerColliderHit(ControllerColliderHit hit)
        {
            // Landed on top of an animal (e.g. jumped onto a horse): slide the player off its back.
            if (hit.normal.y > 0.5f && IsNoStandSurface(hit.collider))
            {
                Vector3 away = transform.position - hit.collider.bounds.center;
                away.y = 0f;
                if (away.sqrMagnitude < 0.0001f) away = -transform.forward;
                _noStandPush = away.normalized * NoStandPushSpeed;
            }

            // No boundary checks in Inspector Mode
            if (_isInspectorMode) return;

            if (hit.gameObject.CompareTag("Boundary"))
            {
                ShowBoundaryToast();
            }
        }

        private void OnTriggerEnter(Collider other)
        {
            if (_isInspectorMode) return;

            if (other.CompareTag("Boundary"))
            {
                ShowBoundaryToast();
            }
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (_isInspectorMode) return;

            if (collision.gameObject.CompareTag("Boundary"))
            {
                ShowBoundaryToast();
            }
        }
    }
}
