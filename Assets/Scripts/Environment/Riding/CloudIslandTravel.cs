using UnityEngine;

/// <summary>
/// Flies a mounted Pegasus between the Jannah Garden and the floating Cloud Blossom Island
/// (<c>Cloud Islands/Blossom Isle</c>).
///
/// While flying to, exploring, or returning from the Cloud Islands, dismounting is locked so the
/// player stays mounted on the Pegasus, and normal garden flight bounds are lifted so the Pegasus
/// can reach and explore the floating islands freely.
/// </summary>
[DisallowMultipleComponent]
public class CloudIslandTravel : MonoBehaviour, IRideDriver
{
    public enum TravelState
    {
        InGarden,
        FlyingToCloud,
        OnCloud,
        FlyingToGarden
    }

    [Tooltip("Optional explicit arrival point on Blossom Isle. Auto-resolved from 'Cloud Islands/Blossom Isle' if empty.")]
    public Transform cloudTargetOverride;

    /// <summary>Child of a zone's root that marks where the Pegasus lands.</summary>
    public const string ArrivalPointName = "Arrival Point";

    [Tooltip("Optional editable flight path in the scene. Auto-resolved if left empty.")]
    public CloudFlightPath customFlightPath;

    [Tooltip("Height above Blossom Isle's surface to glide over before descending to land (metres).")]
    public float cloudArrivalHeight = 5f;

    [Tooltip("Extra height above Blossom Isle's surface for the side-climb waypoint so the Pegasus clears the cloud completely.")]
    public float sideApproachHeight = 14f;

    [Tooltip("Horizontal clearance outside the cloud's outer edge for the side-climb waypoint (metres).")]
    public float sideApproachClearance = 18f;

    [Tooltip("Height above the Jannah Garden return spot to arrive at (metres).")]
    public float gardenArrivalHeight = 3f;

    [Tooltip("Forward stick input while flying between the garden and the cloud island.")]
    [Range(0.3f, 1f)]
    public float flightPace = 0.85f;

    [Tooltip("Use flight boost while covering long distances between the garden and cloud island.")]
    public bool boostOnLongFlight = true;

    [Tooltip("How many times faster the Pegasus flies when leaving a Dhikr zone: all the way home to the garden, " +
             "or down out of the clouds on the way to another zone. The wing beats keep their normal pace.")]
    [Range(1f, 4f)]
    public float exitSpeedScale = 2f;

    /// <summary>Faster on the way out of a zone, normal otherwise.</summary>
    public float SpeedScale =>
        State == TravelState.FlyingToGarden || (State == TravelState.FlyingToCloud && _pathIndex < _exitEndIndex)
            ? exitSpeedScale : 1f;

    private int _exitEndIndex; // zone to zone: the path point where leaving the old zone ends

    [Tooltip("Horizontal distance (metres) within which the Pegasus is considered to have arrived.")]
    public float arrivalRadius = 5f;

    [Tooltip("Vertical tolerance (metres) for arrival.")]
    public float arrivalHeightTolerance = 3.5f;

    [Tooltip("How far ahead along the curved flight path the Pegasus aims while cruising (metres).")]
    public float cruiseLookAhead = 15f;

    [Tooltip("Subtle organic lateral/vertical sway amplitude while cruising (metres). 0 disables sway.")]
    public float organicSwayAmount = 1.4f;

    public TravelState State { get; private set; } = TravelState.InGarden;

    /// <summary>True while in transit to or from the Cloud Islands.</summary>
    public bool IsInTransit => State == TravelState.FlyingToCloud || State == TravelState.FlyingToGarden;

    /// <summary>True while on the Cloud Islands (free to explore on Pegasus).</summary>
    public bool IsOnCloud => State == TravelState.OnCloud;

    /// <summary>True whenever dismounting should be disabled (only while in transit; on the cloud the player may walk).</summary>
    public bool IsDismountLocked => IsInTransit;

    /// <summary>The Dhikr zones the Pegasus can fly to.</summary>
    public enum Zone
    {
        Zone1, // Cloud Islands
        Zone2  // Dhikr Area 2 (floating islands)
    }

    /// <summary>The zone the player is flying to, on, or last visited.</summary>
    public static Zone ActiveZone { get; private set; } = Zone.Zone1;

    /// <summary>Player-facing name of the active zone, in the current language.</summary>
    public static string ZoneName => NameOf(ActiveZone);

    /// <summary>Player-facing name of a zone, in the current language.</summary>
    public static string NameOf(Zone zone) => zone == Zone.Zone2
        ? LocalizationManager.Tr("dhikr_zone2.banner", "Dhikr Zone 2")
        : LocalizationManager.Tr("dhikr_zone.banner", "Dhikr Zone 1");

    /// <summary>Trips longer than this (metres, flat) skip the gap mid-flight instead of flying all of it.</summary>
    public float warpDistance = 600f;

    // A long trip flies a short climb-out leg, then jumps to a staging point near the destination and flies
    // the approach leg from there.
    private bool _warpPending;
    private Vector3 _warpTo;
    private Vector3 _warpFacing;
    private Vector3[] _warpPath;

    [Tooltip("Flying from zone to zone, how far below the clear edge of the clouds the Pegasus dips (metres).")]
    public float underCloudDepth = 20f;

    [Tooltip("Height of the invisible walls around the cloud's edge that keep a walking player from falling (metres).")]
    public float edgeWallHeight = 4f;

    [Tooltip("How far below the cloud surface a walking player may drop before being put back beside the Pegasus (metres).")]
    public float fallRecoverDepth = 12f;

    private const int PathSampleCount = 48;

    private AnimalRider _rider;
    private Vector3 _returnPosition;
    private Vector3 _targetPosition;
    private Vector3[] _pathPoints;
    private int _pathIndex;
    private float _flightTime;
    private bool _hasLiftedOff;
    private bool _spiral; // on the long climb to, or descent from, a zone above the garden
    private OverheadZoneClouds _leaving; // zone to zone: the old zone's clouds, until the camera is in them

    // Smoothed control outputs so turns, climbs, and speed changes feel organic instead of robotic.
    private float _smoothTurn;
    private float _smoothForward;
    private float _smoothVertical;

    // The Pegasus left standing on the cloud while the player walks around; the only way back down.
    private GrazingAnimal _cloudMount;
    private float _cloudSurfaceY;
    private GameObject _edgeWalls;
    private bool _edgeWallsBaked;

    public static CloudIslandTravel GetOrCreate(AnimalRider rider)
    {
        if (rider == null) return null;
        var travel = rider.GetComponent<CloudIslandTravel>();
        return travel != null ? travel : rider.gameObject.AddComponent<CloudIslandTravel>();
    }

    private void OnDisable()
    {
        ResetState();
    }

    /// <summary>
    /// Takes control of the mounted Pegasus and flies it to Cloud Blossom Island.
    /// Returns false if the player is not riding a flying mount or Blossom Isle cannot be found.
    /// </summary>
    public bool FlyToCloud(AnimalRider rider) => FlyToCloud(rider, Zone.Zone1);

    /// <summary>Takes control of the mounted Pegasus and flies it to the given Dhikr zone.</summary>
    public bool FlyToCloud(AnimalRider rider, Zone zone)
    {
        if (rider == null || !rider.IsRiding || rider.IsTransitioning) return false;
        if (rider.Mount == null || !rider.Mount.canFly) return false;
        if (State != TravelState.InGarden) return false;

        // The zone stays hidden in the garden; it appears only once the player chooses to fly there.
        ActiveZone = zone;
        DhikrZoneVisibility.SetVisible(true);
        if (!TryResolveCloudTarget(out Vector3 cloudPos, out float cloudRadius))
        {
            DhikrZoneVisibility.SetVisible(false);
            return false;
        }

        // Stop any active Auto Travel tour first.
        RideAutoTravel autoTravel = rider.GetComponent<RideAutoTravel>();
        if (autoTravel != null && autoTravel.IsTravelling) autoTravel.Stop();

        AttachRider(rider);
        Vector3 startPos = rider.Mount.transform.position;
        _returnPosition = startPos;
        _returnPosition.y = Mathf.Max(_returnPosition.y, RideRoutes.GroundHeight(_returnPosition) + gardenArrivalHeight);

        _warpPending = false;
        OverheadZoneClouds clouds = CloudsOf(zone);
        CloudFlightPath flightPath = clouds == null && zone == Zone.Zone1 ? ResolveFlightPath() : null; // the scene's path is Zone 1's
        if (flightPath != null && flightPath.HasValidPath)
        {
            _targetPosition = flightPath.GetWorldWaypoint(flightPath.waypoints.Count - 1);
            _pathPoints = flightPath.BuildToCloudSamples(startPos);
        }
        else if (clouds != null)
        {
            // The zone floats above the garden: spiral up round it, through the clouds.
            _targetPosition = cloudPos;
            _pathPoints = CloudSpiralPath.Up(startPos, rider.Mount.transform.forward, clouds.Centre, cloudPos);
        }
        else
        {
            _targetPosition = cloudPos;
            _pathPoints = BuildCloudApproachPath(startPos, rider.Mount.transform.forward, cloudPos, cloudRadius);
        }
        BeginFlightState(rider.IsFlying);
        _spiral = clouds != null;
        State = TravelState.FlyingToCloud;

        rider.IgnoreFlightBounds = true;
        rider.DismountLocked = true;
        rider.Driver = this;
        return true;
    }

    /// <summary>
    /// From one Dhikr zone to another: down through the current zone's clouds, along below them over the garden,
    /// then up through the clouds to the new zone. The zones are swapped inside the clouds on the way down, where
    /// the haze hides it. The garden take-off spot is kept, so Return to Garden still lands where the player
    /// first left. (Without a cloud layer on both zones it jumps to a staging point beside the new one instead.)
    /// </summary>
    public bool FlyToOtherZone(AnimalRider rider, Zone zone)
    {
        if (rider == null || !rider.IsRiding || rider.IsTransitioning) return false;
        if (rider.Mount == null || !rider.Mount.canFly) return false;
        if (State != TravelState.OnCloud || zone == ActiveZone) return false;

        // Show the new zone alongside the old one so its landing spot can be found (Zone 1's lookup only
        // sees active objects); the old one stays up until the jump so the Pegasus doesn't lose its ground.
        GameObject newRoot = DhikrZoneVisibility.RootOf(zone);
        if (newRoot == null) return false;
        Zone previous = ActiveZone;
        bool wasActive = newRoot.activeSelf;
        newRoot.SetActive(true);
        ActiveZone = zone;
        if (!TryResolveCloudTarget(out Vector3 cloudPos, out float cloudRadius))
        {
            ActiveZone = previous;
            if (!wasActive) newRoot.SetActive(false);
            return false;
        }
        // Both zones hang over the garden, so the new one stays hidden until the swap.
        newRoot.SetActive(false);

        AttachRider(rider);
        DestroyEdgeWalls();
        rider.ManualFlightArea = null;
        rider.ManualFlightHeights = null;

        Vector3 startPos = rider.Mount.transform.position;
        Vector3 dirIn = FlatDir(startPos, cloudPos);
        _targetPosition = cloudPos;
        OverheadZoneClouds cloudsOut = CloudsOf(previous), cloudsIn = CloudsOf(zone);
        bool underClouds = cloudsOut != null && cloudsIn != null;
        _warpPending = !underClouds;
        _warpFacing = dirIn;
        if (underClouds)
        {
            Terrain terrain = Terrain.activeTerrain;
            Vector3 garden = terrain != null
                ? terrain.transform.position + terrain.terrainData.size * 0.5f
                : _returnPosition;
            float lowY = Mathf.Min(cloudsOut.ClearBelow, cloudsIn.ClearBelow) - underCloudDepth;
            _pathPoints = CloudSpiralPath.Between(startPos, rider.Mount.transform.forward, cloudsOut.Centre,
                                                  cloudsIn.Centre, cloudPos, garden, lowY);
        }
        else if (zone == Zone.Zone2)
        {
            _warpTo = cloudPos - dirIn * (cloudRadius + 60f) + Vector3.up * 45f;
            _warpPath = BuildIslandsApproachPath(_warpTo, cloudPos, cloudRadius);
        }
        else
        {
            _warpTo = cloudPos - dirIn * (cloudRadius + 60f) + Vector3.up * 25f;
            _warpPath = BuildCloudApproachPath(_warpTo, dirIn, cloudPos, cloudRadius);
        }
        if (!underClouds) _pathPoints = BuildClimbOutPath(startPos, dirIn, 35f);

        if (_cloudMount != null) _cloudMount.HeldInPlace = false;
        BeginFlightState(rider.IsFlying);
        _spiral = underClouds;
        _exitEndIndex = underClouds ? LowestPoint(_pathPoints) : _pathPoints.Length;
        _leaving = underClouds ? cloudsOut : null;
        State = TravelState.FlyingToCloud;

        rider.IgnoreFlightBounds = true;
        rider.DismountLocked = true;
        rider.Driver = this;
        return true;
    }

    /// <summary>
    /// Takes control of the mounted Pegasus and flies it back to where it took off from in Jannah Garden.
    /// </summary>
    public bool FlyToGarden(AnimalRider rider)
    {
        if (rider == null || !rider.IsRiding || rider.IsTransitioning) return false;
        if (rider.Mount == null || !rider.Mount.canFly) return false;
        if (State != TravelState.OnCloud) return false;

        AttachRider(rider);
        Vector3 startPos = rider.Mount.transform.position;
        _targetPosition = _returnPosition;
        _warpPending = false;
        OverheadZoneClouds clouds = CloudsOf(ActiveZone);
        CloudFlightPath flightPath = clouds == null && ActiveZone == Zone.Zone1 ? ResolveFlightPath() : null;
        if (flightPath != null && flightPath.HasValidPath && flightPath.useForReturnTrip)
        {
            _pathPoints = flightPath.BuildToGardenSamples(startPos, _returnPosition);
        }
        else if (clouds != null)
        {
            _pathPoints = CloudSpiralPath.Down(startPos, rider.Mount.transform.forward, clouds.Centre, _returnPosition);
        }
        else if (FlatDistance(startPos, _returnPosition) > warpDistance)
        {
            // Climb up over the rim, jump the gap, then glide down to where the Pegasus took off.
            Vector3 dirHome = FlatDir(startPos, _returnPosition);
            _pathPoints = BuildClimbOutPath(startPos, dirHome, 45f);
            _warpTo = _returnPosition - dirHome * 90f + Vector3.up * 40f;
            _warpFacing = dirHome;
            _warpPath = BuildGardenReturnPath(_warpTo, dirHome, _returnPosition);
            _warpPending = true;
        }
        else
        {
            _pathPoints = BuildGardenReturnPath(startPos, rider.Mount.transform.forward, _returnPosition);
        }
        BeginFlightState(rider.IsFlying);
        _spiral = clouds != null;
        State = TravelState.FlyingToGarden;
        SetDhikrAudio(false);

        rider.IgnoreFlightBounds = true;
        rider.DismountLocked = true;
        rider.Driver = this;
        return true;
    }

    /// <summary>The cloud layer below a zone, or null if it has none.</summary>
    private static OverheadZoneClouds CloudsOf(Zone zone)
    {
        GameObject root = DhikrZoneVisibility.RootOf(zone);
        return root != null ? root.GetComponent<OverheadZoneClouds>() : null;
    }

    private CloudFlightPath ResolveFlightPath()
    {
        if (customFlightPath != null) return customFlightPath;
        customFlightPath = FindFirstObjectByType<CloudFlightPath>();
        return customFlightPath;
    }

    private static int LowestPoint(Vector3[] points)
    {
        int lowest = 0;
        for (int i = 1; i < points.Length; i++)
            if (points[i].y < points[lowest].y) lowest = i;
        return lowest;
    }

    private void BeginFlightState(bool alreadyFlying)
    {
        _exitEndIndex = 0;
        _spiral = false;
        _leaving = null;
        _pathIndex = 0;
        _flightTime = 0f;
        _hasLiftedOff = alreadyFlying;
        _glideStarted = false;
        _smoothTurn = 0f;
        _smoothForward = 0f;
        _smoothVertical = 0f;
    }

    /// <summary>Distance (metres) from the arrival point at which the flight hands over to the final glide.</summary>
    private const float FinalGlideDistance = 16f;
    private bool _glideStarted;

    public bool Drive(AnimalRider rider, out Vector2 move, out bool run, out float vertical)
    {
        move = Vector2.zero;
        run = false;
        vertical = 0f;

        if (rider != _rider || rider.Mount == null || !IsInTransit || _pathPoints == null || _pathPoints.Length == 0)
            return false;

        float dt = Mathf.Max(rider.StepDeltaTime, 0.0001f);
        _flightTime += dt;

        Transform t = rider.Mount.transform;
        Vector3 pos = t.position;

        // Zone to zone: the camera has sunk into the middle of the clouds, so nothing but haze is on screen.
        if (_leaving != null && !_leaving.IsAbove)
        {
            _leaving = null;
            DhikrZoneVisibility.SetVisible(true); // only the new zone
            OverheadZoneClouds arriving = CloudsOf(ActiveZone);
            if (arriving != null) arriving.Refresh(); // its haze takes over within this frame
        }

        // Track progress along the smooth spline.
        AdvancePathIndex(pos);
        float progress = _pathPoints.Length > 1 ? (float)_pathIndex / (_pathPoints.Length - 1) : 1f;

        // End of a long trip's climb-out leg: jump to the staging point and fly the approach leg.
        if (_warpPending && rider.IsFlying &&
            (progress >= 0.9f || Vector3.Distance(pos, _pathPoints[_pathPoints.Length - 1]) < 8f))
        {
            Warp(rider);
            move = new Vector2(0f, _smoothForward);
            vertical = 0f;
            return true;
        }

        // Handle ground takeoff and touchdown cleanly.
        if (!rider.IsFlying)
        {
            // If we already lifted off and are near the end of the path, we have touched down!
            if (_hasLiftedOff && progress > 0.7f && !_warpPending)
            {
                CompleteLeg();
                return false;
            }

            // Natural forward-sweeping takeoff along the initial path direction.
            Vector3 takeoffAim = SampleLookAhead(pos, 10f);
            Vector3 flatTakeoff = new Vector3(takeoffAim.x - pos.x, 0f, takeoffAim.z - pos.z);
            float rawTurn = 0f;
            if (flatTakeoff.sqrMagnitude > 0.25f)
            {
                float yawDelta = Mathf.DeltaAngle(t.eulerAngles.y, Quaternion.LookRotation(flatTakeoff).eulerAngles.y);
                rawTurn = Mathf.Clamp(yawDelta / 45f, -0.7f, 0.7f);
            }

            float blend = 1f - Mathf.Exp(-4f * dt);
            _smoothTurn = Mathf.Lerp(_smoothTurn, rawTurn, blend);
            _smoothForward = Mathf.Lerp(_smoothForward, 0.55f, blend);
            _smoothVertical = Mathf.Lerp(_smoothVertical, 1f, blend);

            move = new Vector2(_smoothTurn, _smoothForward);
            vertical = _smoothVertical;
            return true;
        }

        _hasLiftedOff = true;

        // Check arrival at the destination.
        Vector3 toFinal = _targetPosition - pos;
        Vector3 flatToFinal = new Vector3(toFinal.x, 0f, toFinal.z);
        float flatDistToFinal = flatToFinal.magnitude;
        float heightDiffToFinal = _targetPosition.y - pos.y;

        if (State == TravelState.FlyingToCloud)
        {
            // The last stretch: glide to clear ground at the arrival point. Following the path all the way
            // touched down wherever it first met the island, which on Zone 1 is the end of a rope bridge.
            // The leg completes at the touchdown, above.
            if (!_glideStarted && progress > 0.7f && flatDistToFinal <= FinalGlideDistance && pos.y > _targetPosition.y + 0.5f)
            {
                _glideStarted = true;
                rider.GlideDownTo(_targetPosition);
            }
            if (rider.IsTransitioning) return true;

            // On the cloud, complete once we're over the landing spot and settled close to its surface.
            if (progress > 0.85f && flatDistToFinal <= arrivalRadius * 1.15f && Mathf.Abs(heightDiffToFinal) <= 0.75f)
            {
                CompleteLeg();
                return false;
            }
        }
        else if (State == TravelState.FlyingToGarden)
        {
            if (progress > 0.85f && flatDistToFinal <= arrivalRadius && Mathf.Abs(heightDiffToFinal) <= arrivalHeightTolerance)
            {
                CompleteLeg();
                return false;
            }
        }

        // Pure-pursuit look-ahead along the smooth 3D curve, tightening near the landing spot.
        float approachFactor = Mathf.InverseLerp(0.75f, 1f, progress);
        float lookAhead = Mathf.Lerp(cruiseLookAhead, 4.5f, approachFactor);
        Vector3 aimPoint = SampleLookAhead(pos, lookAhead);

        // Add subtle organic wingbeat/thermal sway in the middle of the flight, fading out at takeoff & landing.
        if (organicSwayAmount > 0.01f)
        {
            float swayEnvelope = Mathf.Sin(Mathf.Clamp01(progress) * Mathf.PI);
            swayEnvelope *= swayEnvelope; // Smoothly 0 at ends, gentle peak in mid-flight.
            Vector3 right = Vector3.Cross(Vector3.up, (aimPoint - pos).normalized);
            if (right.sqrMagnitude > 0.001f)
            {
                right.Normalize();
                aimPoint += right * (Mathf.Sin(_flightTime * 0.75f) * organicSwayAmount * swayEnvelope);
            }
            aimPoint.y += Mathf.Sin(_flightTime * 1.1f) * (organicSwayAmount * 0.45f) * swayEnvelope;
        }

        // For garden return, keep a safe height above the terrain along the way.
        if (State == TravelState.FlyingToGarden)
        {
            float groundHere = RideRoutes.GroundHeight(pos);
            float safeMinY = groundHere + Mathf.Lerp(10f, gardenArrivalHeight, approachFactor);
            aimPoint.y = Mathf.Max(aimPoint.y, safeMinY);
        }

        // Compute desired steering toward the smooth look-ahead point.
        Vector3 toAim = aimPoint - pos;
        Vector3 flatToAim = new Vector3(toAim.x, 0f, toAim.z);
        float flatDistToAim = flatToAim.magnitude;

        float desiredTurn = 0f;
        float desiredForward = 0f;
        float absYaw = 0f;

        if (flatDistToAim > 0.6f)
        {
            float targetYaw = Quaternion.LookRotation(flatToAim).eulerAngles.y;
            float yawDelta = Mathf.DeltaAngle(t.eulerAngles.y, targetYaw);
            absYaw = Mathf.Abs(yawDelta);

            // Wider denominator (48 deg) gives gentle, natural banked arcs instead of snappy turns.
            desiredTurn = Mathf.Clamp(yawDelta / 48f, -1f, 1f);

            // Smoothly ease speed on tight turns and during the final landing flare.
            float turnEase = Mathf.Lerp(1f, 0.35f, Mathf.InverseLerp(30f, 95f, absYaw));
            // (A spiral can pass right under its landing spot long before it lands.)
            float landingEase = _spiral && progress < 0.75f ? 1f : Mathf.Lerp(1f, 0.25f, Mathf.InverseLerp(arrivalRadius * 4.5f, arrivalRadius * 0.6f, flatDistToFinal));
            desiredForward = flightPace * turnEase * landingEase;
        }
        else if (State == TravelState.FlyingToCloud && progress > 0.85f)
        {
            // Gently flare into the touchdown.
            desiredForward = 0.12f;
        }

        // Smooth vertical glide toward the aim point's altitude.
        float desiredVertical = Mathf.Clamp((aimPoint.y - pos.y) / 6.5f, _spiral ? -1.3f : -0.75f, _spiral ? 1.7f : 1f);
        if (State == TravelState.FlyingToCloud && progress > 0.9f && flatDistToFinal <= arrivalRadius * 1.25f)
        {
            // Gentle touchdown flare onto the cloud surface.
            desiredVertical = Mathf.Clamp((_targetPosition.y - pos.y) / 4.5f, -0.65f, 0.2f);
        }

        // Exponential damping on all three axes so attitude (pitch/bank/yaw) flows fluidly.
        float turnSmooth = 1f - Mathf.Exp(-3.5f * dt);
        float speedSmooth = 1f - Mathf.Exp(-2.8f * dt);
        float vertSmooth = 1f - Mathf.Exp(-3.2f * dt);

        _smoothTurn = Mathf.Lerp(_smoothTurn, desiredTurn, turnSmooth);
        _smoothForward = Mathf.Lerp(_smoothForward, desiredForward, speedSmooth);
        _smoothVertical = Mathf.Lerp(_smoothVertical, desiredVertical, vertSmooth);

        move = new Vector2(_smoothTurn, _smoothForward);
        vertical = _smoothVertical;

        // Boost smoothly during the middle cruise leg when aligned with the curve.
        run = boostOnLongFlight && progress > 0.12f && progress < 0.72f && flatDistToFinal > 28f && absYaw < 28f;
        return true;
    }

    /// <summary>
    /// Builds a single continuous cubic Bezier arc from the garden takeoff point, sweeping gracefully
    /// around and above the cloud island's side, then gliding smoothly down onto the cloud surface.
    /// </summary>
    private Vector3[] BuildCloudApproachPath(Vector3 startPos, Vector3 startForward, Vector3 cloudPos, float cloudRadius)
    {
        Vector3 fromCloud = new Vector3(startPos.x - cloudPos.x, 0f, startPos.z - cloudPos.z);
        Vector3 dirFromCloud = fromCloud.sqrMagnitude > 0.01f ? fromCloud.normalized : Vector3.back;

        // Pick whichever side (left or right) aligns more naturally with how the Pegasus is already facing.
        Vector3 flatFwd = new Vector3(startForward.x, 0f, startForward.z);
        float sideSign = 1f;
        if (flatFwd.sqrMagnitude > 0.01f)
        {
            Vector3 toCloud = -dirFromCloud;
            float crossY = Vector3.Cross(toCloud, flatFwd.normalized).y;
            sideSign = crossY >= 0f ? 1f : -1f;
        }

        Vector3 sideDir = Quaternion.Euler(0f, 38f * sideSign, 0f) * dirFromCloud;
        float clearance = cloudRadius + sideApproachClearance;

        Vector3 p0 = startPos + Vector3.up * 2.5f;
        Vector3 p3 = cloudPos;

        // Control point 1: climbs out smoothly from the garden, curving toward the chosen side.
        Vector3 sidePoint = new Vector3(
            cloudPos.x + sideDir.x * clearance,
            cloudPos.y + sideApproachHeight,
            cloudPos.z + sideDir.z * clearance);

        Vector3 p1 = Vector3.Lerp(p0, sidePoint, 0.48f);
        p1.y = Mathf.Max(p1.y, Mathf.Lerp(p0.y, cloudPos.y, 0.45f) + 6f);

        // Control point 2: crests above and outside the cloud rim so the final glide arcs smoothly
        // over the edge and down onto the cloud without ever approaching from underneath.
        Vector3 p2 = new Vector3(
            cloudPos.x + sideDir.x * (cloudRadius + sideApproachClearance * 0.55f),
            cloudPos.y + Mathf.Max(sideApproachHeight, cloudArrivalHeight + 7f),
            cloudPos.z + sideDir.z * (cloudRadius + sideApproachClearance * 0.55f));

        return SampleCubicBezier(p0, p1, p2, p3, PathSampleCount);
    }

    /// <summary>
    /// Builds a smooth, sweeping descending arc from the cloud island back to Jannah Garden.
    /// </summary>
    private Vector3[] BuildGardenReturnPath(Vector3 startPos, Vector3 startForward, Vector3 gardenPos)
    {
        Vector3 flatToGarden = new Vector3(gardenPos.x - startPos.x, 0f, gardenPos.z - startPos.z);
        float flatDist = flatToGarden.magnitude;
        Vector3 dir = flatDist > 0.01f ? flatToGarden / flatDist : Vector3.forward;
        Vector3 perp = new Vector3(-dir.z, 0f, dir.x);

        Vector3 p0 = startPos + Vector3.up * 2.5f;
        Vector3 p3 = gardenPos;

        float arcOffset = Mathf.Clamp(flatDist * 0.18f, 8f, 22f);
        Vector3 p1 = startPos + dir * (flatDist * 0.3f) + perp * arcOffset + Vector3.up * 5f;
        Vector3 p2 = startPos + dir * (flatDist * 0.72f) + perp * (arcOffset * 0.4f);
        p2.y = Mathf.Max(Mathf.Lerp(startPos.y, gardenPos.y, 0.65f), RideRoutes.GroundHeight(p2) + 12f);

        return SampleCubicBezier(p0, p1, p2, p3, PathSampleCount);
    }

    private static float FlatDistance(Vector3 a, Vector3 b) => new Vector2(b.x - a.x, b.z - a.z).magnitude;

    private static Vector3 FlatDir(Vector3 from, Vector3 to)
    {
        Vector3 d = new Vector3(to.x - from.x, 0f, to.z - from.z);
        return d.sqrMagnitude > 0.01f ? d.normalized : Vector3.forward;
    }

    /// <summary>A rising arc away from the start, heading <paramref name="dir"/>: the first leg of a long trip.</summary>
    private Vector3[] BuildClimbOutPath(Vector3 startPos, Vector3 dir, float climb)
    {
        Vector3 p0 = startPos + Vector3.up * 2.5f;
        Vector3 p3 = startPos + dir * 80f + Vector3.up * climb;
        Vector3 p1 = startPos + dir * 15f + Vector3.up * (climb * 0.45f);
        Vector3 p2 = startPos + dir * 50f + Vector3.up * climb;
        return SampleCubicBezier(p0, p1, p2, p3, PathSampleCount);
    }

    /// <summary>
    /// Sweeps in from outside Zone 2 and glides down onto its centre island, staying above the outer islands'
    /// trees until well inside them.
    /// </summary>
    private Vector3[] BuildIslandsApproachPath(Vector3 startPos, Vector3 target, float zoneRadius)
    {
        Vector3 dirIn = FlatDir(startPos, target);
        const float treeClearance = 32f; // the tallest trees and the mountain are ~18 m above the landing spot
        Vector3 p0 = startPos + Vector3.up * 2.5f;
        Vector3 p1 = target - dirIn * (zoneRadius * 0.95f);
        p1.y = Mathf.Max(target.y + treeClearance, startPos.y);
        Vector3 p2 = target - dirIn * (zoneRadius * 0.35f) + Vector3.up * 12f;
        return SampleCubicBezier(p0, p1, p2, target, PathSampleCount);
    }

    /// <summary>Moves the Pegasus to the staging point and switches to the approach leg.</summary>
    private void Warp(AnimalRider rider)
    {
        _warpPending = false;
        Transform mt = rider.Mount.transform;
        var cc = mt.GetComponent<CharacterController>();
        if (cc != null) cc.enabled = false;
        mt.position = _warpTo;
        if (_warpFacing.sqrMagnitude > 0.01f) mt.rotation = Quaternion.LookRotation(_warpFacing);
        var rb = mt.GetComponent<Rigidbody>();
        if (rb != null) { rb.position = _warpTo; rb.linearVelocity = Vector3.zero; }
        if (cc != null) cc.enabled = true;

        _pathPoints = _warpPath;
        _warpPath = null;
        _pathIndex = 0;
        _exitEndIndex = 0;
        _smoothTurn = 0f;
        _smoothVertical = 0f;

        // The zone is left behind on the way home: hide it as soon as we are over the garden again.
        if (State == TravelState.FlyingToGarden) DhikrZoneVisibility.SetVisible(false);
        // Zone to zone: the old zone is left behind here; only the one being flown to stays.
        else DhikrZoneVisibility.SetVisible(true);
    }

    private static Vector3[] SampleCubicBezier(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, int count)
    {
        var pts = new Vector3[count];
        for (int i = 0; i < count; i++)
        {
            float t = count > 1 ? (float)i / (count - 1) : 1f;
            float u = 1f - t;
            pts[i] = (u * u * u) * p0
                   + (3f * u * u * t) * p1
                   + (3f * u * t * t) * p2
                   + (t * t * t) * p3;
        }
        return pts;
    }

    private void AdvancePathIndex(Vector3 pos)
    {
        if (_pathPoints == null || _pathPoints.Length == 0) return;

        // Advance while the next point is closer than the current one, or within reach.
        int maxLook = Mathf.Min(_pathIndex + 6, _pathPoints.Length - 1);
        float bestDistSqr = (pos - _pathPoints[_pathIndex]).sqrMagnitude;
        int bestIdx = _pathIndex;

        for (int i = _pathIndex + 1; i <= maxLook; i++)
        {
            float dSqr = (pos - _pathPoints[i]).sqrMagnitude;
            if (dSqr < bestDistSqr)
            {
                bestDistSqr = dSqr;
                bestIdx = i;
            }
        }

        _pathIndex = bestIdx;
        while (_pathIndex < _pathPoints.Length - 1 &&
               Vector3.Distance(pos, _pathPoints[_pathIndex]) < 6f)
        {
            _pathIndex++;
        }
    }

    private Vector3 SampleLookAhead(Vector3 pos, float distance)
    {
        if (_pathPoints == null || _pathPoints.Length == 0) return _targetPosition;

        float accumulated = 0f;
        Vector3 prev = _pathPoints[_pathIndex];
        for (int i = _pathIndex + 1; i < _pathPoints.Length; i++)
        {
            Vector3 curr = _pathPoints[i];
            float seg = Vector3.Distance(prev, curr);
            if (accumulated + seg >= distance && seg > 0.001f)
            {
                float frac = (distance - accumulated) / seg;
                return Vector3.Lerp(prev, curr, frac);
            }
            accumulated += seg;
            prev = curr;
        }
        return _pathPoints[_pathPoints.Length - 1];
    }

    private void CompleteLeg()
    {
        if (_rider != null && _rider.Driver == (IRideDriver)this)
        {
            _rider.Driver = null;
        }

        if (State == TravelState.FlyingToCloud)
        {
            State = TravelState.OnCloud;
            // Stay in cloud-zone mode (cloud ground checks) but let the player get off and walk around.
            if (_rider != null)
            {
                _rider.IgnoreFlightBounds = true;
                _rider.DismountLocked = false;
            }
            DhikrZoneVisibility.SetVisible(true); // only the zone landed on
            if (TryResolveCloudTarget(out Vector3 surface, out _)) _cloudSurfaceY = surface.y;
            EnsureEdgeWalls();
            if (_rider != null)
            {
                _rider.ManualFlightArea = ComputeCloudFlightArea();
                _rider.ManualFlightHeights = CloudFlightHeights();
            }
            SetDhikrAudio(true);
            ShowArrivalInfo();
        }
        else if (State == TravelState.FlyingToGarden)
        {
            State = TravelState.InGarden;
            if (_rider != null)
            {
                _rider.IgnoreFlightBounds = false;
                _rider.ManualFlightHeights = null;
                _rider.DismountLocked = false;
            }
            DestroyEdgeWalls();
            DhikrZoneVisibility.SetVisible(false);
            RideFeatures.Toast(LocalizationManager.Tr("dhikr_zone.returned_toast", "Returned to Jannah Garden!"), ToastTone.Success);
        }
    }

    private static string LocOr(string key, string fallback)
    {
        string text = RideFeatures.Loc(key);
        return string.IsNullOrEmpty(text) || text == key ? fallback : text;
    }

    /// <summary>
    /// Shown every time the Pegasus lands on the zone: the player may get off and walk, can come back to the
    /// Pegasus from anywhere with the Jannah Garden button, and only the Pegasus flies home.
    /// </summary>
    private void ShowArrivalInfo()
    {
        RidePromptPanel panel = RidePromptPanel.Instance;
        if (panel == null)
        {
            RideFeatures.Toast(LocalizationManager.Tr("dhikr_zone.arrived_toast", "Arrived at {0}!", ZoneName), ToastTone.Success);
            return;
        }

        GrazingAnimal mount = _rider != null ? _rider.Mount : _cloudMount;
        bool zone2 = ActiveZone == Zone.Zone2;
        string body = zone2
            ? LocalizationManager.Tr("dhikr_zone.zone2_arrival_body",
                "Floating islands of glowing trees, joined by rope bridges around a waterfall and a clear lake. You can get off your Pegasus and walk across the islands freely. Tap Dhikr Zones at any time to fly to Dhikr Zone 1 or return to Jannah Garden.")
            : LocalizationManager.Tr("dhikr_zone.zone1_arrival_body",
                "Floating cloud islands joined by rope bridges, with blossom trees and waterfalls. You can get off your Pegasus and walk across the islands freely. Tap Dhikr Zones at any time to fly to Dhikr Zone 2 or return to Jannah Garden.");

        // The audio reminder rides in the note line; muted players also get a one-tap way to turn sound on.
        string note = LocalizationManager.Tr("dhikr_zone.audio_reminder", "Please turn on your audio for the full experience.");
        AudioManager audio = AudioManager.Instance;
        bool muted = audio != null && (audio.IsMusicMuted || audio.IsSfxMuted);

        panel.Show(
            LocalizationManager.Tr("dhikr_zone.welcome_title", "Welcome to {0}", ZoneName),
            body,
            note,
            RideFeatures.Instance != null ? RideFeatures.Instance.IconFor(mount) : null,
            LocOr("onboarding.got_it_button", "Got it!"), false,
            null,
            muted ? LocalizationManager.Tr("dhikr_zone.turn_on_sound", "Turn on sound") : null,
            muted ? (System.Action)TurnSoundOn : null,
            null);
    }

    private static void TurnSoundOn()
    {
        GameSettingsManager settings = FindFirstObjectByType<GameSettingsManager>();
        if (settings != null)
        {
            // Through Settings so its toggles stay in step.
            settings.SetMusic(true);
            settings.SetSFX(true);
        }
        else if (AudioManager.Instance != null)
        {
            AudioManager.Instance.IsMusicMuted = false;
            AudioManager.Instance.IsSfxMuted = false;
        }
    }

    /// <summary>
    /// The Jannah Garden button while on the zone. Riding: flies home. On foot: walks the player back to the
    /// parked Pegasus, climbs on, and flies home once seated. Moving the stick on the way calls it off.
    /// </summary>
    public bool ReturnToGardenFromAnywhere(AnimalRider rider)
    {
        if (rider == null || State != TravelState.OnCloud || rider.IsTransitioning) return false;
        if (rider.IsRiding) return FlyToGarden(rider);
        if (_cloudMount == null || !_cloudMount.CanBeRidden || _returnRoutine != null) return false;

        AttachRider(rider);
        _returnRoutine = StartCoroutine(WalkToPegasusThenFly(rider));
        return true;
    }

    [Tooltip("On foot on a zone: how close (metres, flat) to the parked Pegasus's seat the Ride button appears. " +
             "Getting off sets the player down about 5 m away, clear of its wings.")]
    public float parkedRideRange = 7f;

    /// <summary>The Pegasus waiting on the zone, when the player is on foot and close enough to climb on; else null.</summary>
    public GrazingAnimal ParkedPegasusInReach(AnimalRider rider)
    {
        if (State != TravelState.OnCloud || rider.IsRiding || _cloudMount == null || !_cloudMount.CanBeRidden) return null;
        Vector3 pos = rider.transform.position, seat = _cloudMount.SeatPosition;
        return FlatDistance(pos, seat) <= parkedRideRange && Mathf.Abs(pos.y - seat.y) < 4f ? _cloudMount : null;
    }

    /// <summary>True while the player is being walked back to the Pegasus.</summary>
    public bool IsWalkingToPegasus { get; private set; }

    [Tooltip("Walking back to the Pegasus: how close (metres, flat) counts as beside it.")]
    public float boardDistance = 2.2f;

    [Tooltip("Walking back to the Pegasus: seconds without getting closer before the player is put beside it instead.")]
    public float walkStuckTime = 3f;

    // Where the player has walked since getting off, i.e. the way back.
    private DhikrZoneTrail _trail;

    private System.Collections.IEnumerator WalkToPegasusThenFly(AnimalRider rider)
    {
        var movement = rider.GetComponent<IdyllicFantasyNature.PlayerMovement>();
        var look = rider.GetComponentInChildren<IdyllicFantasyNature.CameraMovement>();
        PlayerAutoWalker walker = rider.GetComponent<PlayerAutoWalker>();
        if (walker != null) walker.Cancel();

        var route = _trail != null ? _trail.RouteBack(rider.transform.position) : null;
        bool arrived = false;
        if (movement != null)
        {
            IsWalkingToPegasus = true;
            int index = 0;
            float best = float.MaxValue, stuck = 0f;
            while (State == TravelState.OnCloud && _cloudMount != null && !rider.IsRiding)
            {
                if (movement.HasManualMoveInput || movement.IsInspectorMode)
                {
                    StopWalkToPegasus();
                    _returnRoutine = null;
                    yield break;
                }

                Vector3 pos = rider.transform.position;
                Vector3 mountPos = _cloudMount.transform.position;
                if (FlatDistance(pos, mountPos) <= boardDistance && Mathf.Abs(pos.y - mountPos.y) < 3f) { arrived = true; break; }
                if (route == null) break;

                bool last = index >= route.Count - 1;
                float distance = FlatDistance(pos, route[index]);
                if (distance <= 0.5f)
                {
                    if (last) { arrived = true; break; }
                    index++;
                    best = float.MaxValue;
                    stuck = 0f;
                    continue;
                }

                if (distance < best - 0.2f) { best = distance; stuck = 0f; }
                else if ((stuck += Time.deltaTime) > walkStuckTime) break;

                Vector3 dir = FlatDir(pos, route[index]);
                movement.SetAutoMove(dir * (last ? Mathf.Clamp(distance / 1.5f, 0.35f, 1f) : 1f), !last || distance > 3f);
                if (look != null && !look.HasLookInput)
                {
                    float turn = 180f * Time.deltaTime;
                    look.SetLookAngles(Mathf.MoveTowardsAngle(look.Yaw, Quaternion.LookRotation(dir).eulerAngles.y, turn),
                                       Mathf.MoveTowards(look.Pitch, 8f, turn * 0.5f));
                }
                yield return null;
            }
            StopWalkToPegasus();
        }

        _returnRoutine = null;
        if (rider == null || State != TravelState.OnCloud) yield break;

        if (rider.IsRiding || (arrived && rider.TryMount(_cloudMount)))
            _returnRoutine = StartCoroutine(FlyOnceSeated(rider, null));
        else if (!TravelFromZone(rider, null)) // No way back on foot: put the player beside the Pegasus.
            RideFeatures.Toast(LocalizationManager.Tr("dhikr_zone.reach_pegasus_failed", "Could not reach your Pegasus. Try again."), ToastTone.Warning);
    }

    private void StopWalkToPegasus()
    {
        if (!IsWalkingToPegasus) return;
        IsWalkingToPegasus = false;
        var movement = _rider != null ? _rider.GetComponent<IdyllicFantasyNature.PlayerMovement>() : null;
        if (movement != null) movement.ClearAutoMove();
    }

    /// <summary>
    /// From the zone, riding or walking: to another zone, or home to Jannah Garden when <paramref name="zone"/>
    /// is null. Walking, the player is put beside the parked Pegasus and climbs on first.
    /// </summary>
    public bool TravelFromZone(AnimalRider rider, Zone? zone)
    {
        if (rider == null || State != TravelState.OnCloud || rider.IsTransitioning) return false;
        if (zone.HasValue && (zone.Value == ActiveZone || DhikrZoneVisibility.RootOf(zone.Value) == null)) return false;
        if (rider.IsRiding) return zone.HasValue ? FlyToOtherZone(rider, zone.Value) : FlyToGarden(rider);

        GrazingAnimal mount = _cloudMount;
        if (mount == null || !mount.CanBeRidden) return false;
        if (_returnRoutine != null) return false;

        AttachRider(rider);

        // Stand the player right beside the Pegasus, facing it, so the climb on is a short one.
        Transform mt = mount.transform;
        Vector3 beside = mt.position - mt.right * 1.6f;
        beside.y = Mathf.Max(beside.y, mt.position.y) + 0.2f;
        var cc = rider.GetComponent<CharacterController>();
        if (cc != null) cc.enabled = false;
        rider.transform.position = beside;
        Vector3 face = mt.position - beside;
        face.y = 0f;
        if (face.sqrMagnitude > 0.01f) rider.transform.rotation = Quaternion.LookRotation(face);
        if (cc != null) cc.enabled = true;

        if (!rider.TryMount(mount)) return false;
        _returnRoutine = StartCoroutine(FlyOnceSeated(rider, zone));
        return true;
    }

    private Coroutine _returnRoutine;

    private System.Collections.IEnumerator FlyOnceSeated(AnimalRider rider, Zone? zone)
    {
        float timeout = 5f;
        while (rider != null && rider.IsRiding && rider.IsTransitioning && timeout > 0f)
        {
            timeout -= Time.deltaTime;
            yield return null;
        }
        _returnRoutine = null;
        if (rider != null && rider.IsRiding && !rider.IsTransitioning && State == TravelState.OnCloud)
        {
            if (zone.HasValue) FlyToOtherZone(rider, zone.Value);
            else FlyToGarden(rider);
        }
    }

    private bool TryResolveCloudTarget(out Vector3 position, out float cloudRadius)
    {
        cloudRadius = 22f;

        if (ActiveZone == Zone.Zone2)
        {
            cloudRadius = 60f; // reaches out to the side islands
            GameObject zoneRoot = DhikrZoneVisibility.RootOf(Zone.Zone2);
            if (zoneRoot == null) { position = Vector3.zero; return false; }
            Transform arrival = zoneRoot.transform.Find(ArrivalPointName);
            Collider ground = ResolveCloudGroundCollider();
            Vector3 spot = arrival != null ? arrival.position : zoneRoot.transform.position;
            if (ground != null &&
                ground.Raycast(new Ray(spot + Vector3.up * 60f, Vector3.down), out RaycastHit h, 120f))
                spot = h.point;
            position = spot;
            return true;
        }

        if (cloudTargetOverride != null)
        {
            position = cloudTargetOverride.position;
            return true;
        }

        GameObject zone1Root = DhikrZoneVisibility.RootOf(Zone.Zone1);
        Transform zone1Arrival = zone1Root != null ? zone1Root.transform.Find(ArrivalPointName) : null;
        if (zone1Arrival != null)
        {
            position = zone1Arrival.position;
            return true;
        }

        GameObject blossomIsle = GameObject.Find("Cloud Islands/Blossom Isle");
        if (blossomIsle == null) blossomIsle = GameObject.Find("Blossom Isle");

        if (blossomIsle == null)
        {
            position = Vector3.zero;
            return false;
        }

        // Target the actual cloudy ground mesh (e.g. Cloud_Blossom Isle) rather than the parent pivot,
        // which can be offset beside the cloud.
        Transform cloudTransform = blossomIsle.transform.Find("Cloud_Blossom Isle");
        Collider cloudCollider = cloudTransform != null
            ? cloudTransform.GetComponent<Collider>()
            : blossomIsle.GetComponentInChildren<Collider>();

        if (cloudCollider != null)
        {
            Bounds b = cloudCollider.bounds;
            cloudRadius = Mathf.Max(b.extents.x, b.extents.z);
            Vector3 rayOrigin = new Vector3(b.center.x, b.max.y + 5f, b.center.z);
            if (cloudCollider.Raycast(new Ray(rayOrigin, Vector3.down), out RaycastHit hit, b.size.y + 10f))
            {
                position = hit.point;
                return true;
            }

            position = new Vector3(b.center.x, b.max.y, b.center.z);
            return true;
        }

        Renderer cloudRenderer = cloudTransform != null
            ? cloudTransform.GetComponent<Renderer>()
            : blossomIsle.GetComponentInChildren<Renderer>();

        if (cloudRenderer != null)
        {
            Bounds b = cloudRenderer.bounds;
            cloudRadius = Mathf.Max(b.extents.x, b.extents.z);
            position = new Vector3(b.center.x, b.max.y, b.center.z);
            return true;
        }

        position = blossomIsle.transform.position;
        return true;
    }

    private void AttachRider(AnimalRider rider)
    {
        if (_rider == rider) return;
        if (_rider != null) _rider.RideStateChanged -= HandleRideStateChanged;
        _rider = rider;
        if (_rider != null) _rider.RideStateChanged += HandleRideStateChanged;
    }

    private void HandleRideStateChanged(bool riding)
    {
        if (State != TravelState.OnCloud)
        {
            if (!riding) ResetState();
            return;
        }

        if (!riding)
        {
            // Got off on the cloud: keep the zone state and park the Pegasus so the player can walk
            // around and climb back on to fly home. The rider stays in cloud mode so ground checks
            // (dismount/remount spots) keep seeing the cloud surface.
            if (_cloudMount != null) _cloudMount.HeldInPlace = true;
            if (_trail != null) _trail.Clear(); // The way back starts from here.
            if (_rider != null)
            {
                _rider.IgnoreFlightBounds = true;
                _rider.DismountLocked = false;
                _rider.ManualFlightArea = ComputeCloudFlightArea();
            }
        }
        else
        {
            if (_cloudMount != null) _cloudMount.HeldInPlace = false;
            if (_rider != null && _rider.Mount != null) _cloudMount = _rider.Mount;
            if (_rider != null)
            {
                _rider.IgnoreFlightBounds = true;
                _rider.DismountLocked = false;
                _rider.ManualFlightArea = ComputeCloudFlightArea();
            }
        }
    }

    private void Update()
    {
        if (_rider == null || State == TravelState.InGarden) return;
        if (_rider.IsRiding && _rider.Mount != null) _cloudMount = _rider.Mount;

        if (State == TravelState.OnCloud && !_rider.IsRiding)
        {
            if (_trail == null) _trail = new DhikrZoneTrail(_rider.GetComponent<CharacterController>());
            _trail.Record(_rider.transform.position);
        }

        // Safety net: a walking player who somehow slips off the cloud is put back beside the Pegasus.
        if (State == TravelState.OnCloud && !_rider.IsRiding &&
            _rider.transform.position.y < _cloudSurfaceY - fallRecoverDepth)
        {
            Vector3 back = _cloudMount != null
                ? _cloudMount.transform.position - _cloudMount.transform.right * 2f + Vector3.up * 1.5f
                : (TryResolveCloudTarget(out Vector3 p, out _) ? p + Vector3.up * 1.5f : _rider.transform.position);
            var cc = _rider.GetComponent<CharacterController>();
            if (cc != null) cc.enabled = false;
            _rider.transform.position = back;
            if (cc != null) cc.enabled = true;
        }
    }

    /// <summary>
    /// Rings the cloud's walkable surface with invisible walls. Edge points are found by marching out from
    /// the centre along rays until the cloud ground runs out, so the ring follows the cloud's real shape.
    /// The walls are ignored by a ridden Pegasus (see AnimalRider.IsBoundaryCollider), so flying is unaffected.
    /// </summary>
    private void EnsureEdgeWalls()
    {
        if (_edgeWalls != null)
        {
            if (!_edgeWalls.activeSelf) _edgeWalls.SetActive(true);
            return;
        }

        // Prefer the walls baked into the scene (Jannah/Dhikr Zone/Bake Cloud Edge Walls): they ring every
        // island and bridge of the zone. They are saved inactive, so look them up through the transform.
        GameObject zoneRoot = DhikrZoneVisibility.RootOf(ActiveZone);
        Transform baked = zoneRoot != null ? zoneRoot.transform.Find(EdgeWallsName) : null;
        if (baked != null)
        {
            _edgeWalls = baked.gameObject;
            _edgeWallsBaked = true;
            _edgeWalls.SetActive(true);
            return;
        }

        Collider ground = ResolveCloudGroundCollider();
        if (ground == null) return;

        Bounds b = ground.bounds;
        Vector3 centre = new Vector3(b.center.x, b.max.y + 5f, b.center.z);
        float maxR = Mathf.Max(b.extents.x, b.extents.z) + 2f;
        const int segments = 48;
        var edge = new Vector3[segments];
        for (int i = 0; i < segments; i++)
        {
            float a = i * Mathf.PI * 2f / segments;
            Vector3 dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
            Vector3 last = new Vector3(b.center.x, b.max.y, b.center.z);
            for (float r = 0.5f; r <= maxR; r += 0.5f)
            {
                Vector3 o = centre + dir * r;
                if (!ground.Raycast(new Ray(o, Vector3.down), out RaycastHit hit, b.size.y + 10f)) break;
                last = hit.point;
            }
            // Pull slightly inward so the wall stands on the cloud rather than past its rim.
            Vector3 flat = new Vector3(last.x - b.center.x, 0f, last.z - b.center.z);
            edge[i] = last - flat.normalized * Mathf.Min(0.6f, flat.magnitude * 0.1f);
        }

        _edgeWalls = new GameObject(EdgeWallsName);
        for (int i = 0; i < segments; i++)
        {
            Vector3 a = edge[i], c = edge[(i + 1) % segments];
            Vector3 span = new Vector3(c.x - a.x, 0f, c.z - a.z);
            if (span.sqrMagnitude < 0.01f) continue;
            float baseY = Mathf.Min(a.y, c.y) - 1f;
            var wall = new GameObject("Edge Wall " + i);
            wall.transform.SetParent(_edgeWalls.transform, false);
            wall.transform.position = new Vector3((a.x + c.x) * 0.5f, baseY + (edgeWallHeight + 1f) * 0.5f, (a.z + c.z) * 0.5f);
            wall.transform.rotation = Quaternion.LookRotation(span.normalized, Vector3.up);
            var box = wall.AddComponent<BoxCollider>();
            box.size = new Vector3(0.5f, edgeWallHeight + Mathf.Abs(a.y - c.y) + 1f, span.magnitude + 0.6f);
        }
    }

    private static void SetDhikrAudio(bool on)
    {
        if (AudioManager.Instance != null) AudioManager.Instance.SetInDhikrZone(on);
    }

    public const string EdgeWallsName = "Cloud Edge Walls";

    /// <summary>Extra room around the islands' edge walls that manual flight may use.</summary>
    private const float CloudFlightPadding = 25f;

    /// <summary>
    /// The XZ area hand-flown flight stays in while in the Cloud Islands zone: every edge wall (baked or
    /// generated) plus padding, else the cloud ground's bounds. Null if neither can be found.
    /// </summary>
    private Bounds? ComputeCloudFlightArea()
    {
        bool any = false;
        Bounds area = default;
        if (_edgeWalls != null)
        {
            foreach (Collider c in _edgeWalls.GetComponentsInChildren<Collider>(true))
            {
                if (!any) { area = c.bounds; any = true; }
                else area.Encapsulate(c.bounds);
            }
        }
        if (!any)
        {
            Collider ground = ResolveCloudGroundCollider();
            if (ground == null)
            {
                Debug.LogWarning("[CloudIslandTravel] No cloud edge walls or ground — Cloud Island flight is unbounded.");
                return null;
            }
            area = ground.bounds;
        }
        area.Expand(new Vector3(CloudFlightPadding * 2f, 0f, CloudFlightPadding * 2f));
        return area;
    }

    /// <summary>The zones are above the garden: hand-flown flight stays between the zone's cloud layer and a little over its trees.</summary>
    private static Vector2? CloudFlightHeights()
    {
        OverheadZoneClouds clouds = CloudsOf(ActiveZone);
        if (clouds == null) return null;
        return new Vector2(clouds.LowestFlight, clouds.transform.position.y + 78f);
    }

    private void DestroyEdgeWalls()
    {
        if (_edgeWalls == null) return;
        if (_edgeWallsBaked)
        {
            // Baked walls belong to the scene: just switch them off. Forget them, since the next landing
            // may be on the other zone.
            _edgeWalls.SetActive(false);
            _edgeWalls = null;
            _edgeWallsBaked = false;
            return;
        }
        Destroy(_edgeWalls);
        _edgeWalls = null;
    }

    private Collider ResolveCloudGroundCollider()
    {
        if (ActiveZone == Zone.Zone2)
        {
            GameObject zoneRoot = DhikrZoneVisibility.RootOf(Zone.Zone2);
            Transform g = zoneRoot != null ? zoneRoot.transform.Find("Floating Islands/Centre Island/Grass Top") : null;
            return g != null ? g.GetComponent<Collider>() : null;
        }
        if (cloudTargetOverride != null)
        {
            Collider c = cloudTargetOverride.GetComponentInParent<Collider>();
            if (c != null) return c;
        }
        GameObject isle = GameObject.Find("Cloud Islands/Blossom Isle");
        if (isle == null) isle = GameObject.Find("Blossom Isle");
        if (isle == null) return null;
        Transform t = isle.transform.Find("Cloud_Blossom Isle");
        return t != null ? t.GetComponent<Collider>() : isle.GetComponentInChildren<Collider>();
    }

    private void ResetState()
    {
        StopWalkToPegasus();
        _trail = null;
        if (_rider != null)
        {
            _rider.RideStateChanged -= HandleRideStateChanged;
            if (_rider.Driver == (IRideDriver)this) _rider.Driver = null;
            _rider.IgnoreFlightBounds = false;
            _rider.ManualFlightArea = null;
            _rider.ManualFlightHeights = null;
            _rider.DismountLocked = false;
        }
        if (_returnRoutine != null) { StopCoroutine(_returnRoutine); _returnRoutine = null; }
        _warpPending = false;
        _warpPath = null;
        _leaving = null;
        if (_cloudMount != null) _cloudMount.HeldInPlace = false;
        _cloudMount = null;
        DestroyEdgeWalls();
        SetDhikrAudio(false);
        DhikrZoneVisibility.SetVisible(false);
        _rider = null;
        State = TravelState.InGarden;
    }
}
