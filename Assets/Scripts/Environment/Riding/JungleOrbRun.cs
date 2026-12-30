using System.Collections.Generic;
using TMPro;
using UnityEngine;

/// <summary>
/// The Jungle Orb Run: a mini-game played on foot or on camelback in the jungle.
///
/// <para>It never starts on its own. Standing or riding in the jungle puts an Orb Run button in the
/// corner beside Pave Path (<see cref="OrbRunStartButton"/>); pressing it lays a field of
/// <see cref="orbCount"/> glowing orbs around the player and starts the <see cref="bronzeSeconds"/>-second
/// clock straight away. Walking or riding through an orb blasts it out in front of the player, where it
/// bursts.</para>
///
/// <para>The prize depends on how fast the whole field is cleared: every orb inside
/// <see cref="goldSeconds"/> seconds pays <see cref="goldCoins"/> Noor Coins, inside
/// <see cref="silverSeconds"/> pays <see cref="silverCoins"/>, and anything still inside
/// <see cref="bronzeSeconds"/> pays <see cref="bronzeCoins"/> — each with the offer to double it by
/// watching an ad. Letting the clock run out pays <see cref="consolationCoins"/> for whatever was
/// collected; leaving the jungle gives the run up and pays nothing.</para>
///
/// <para>While a run is on, the prize is on screen the whole time — the HUD carries the coins at stake
/// above the count and clock, stepping down as the clock passes each tier — and every orb collected flashes
/// <see cref="OrbRunEdgeGlow">a glow around the edge of the screen</see>, which turns to a red pulse
/// over the last ten seconds.</para>
///
/// <para>Orbs are placed among the trees (not only on the road) within <see cref="fieldRadius"/> of the
/// player, never inside a tree, rock or any other collider, off water and steep slopes, spread apart and
/// reachable from where the player stands.</para>
/// </summary>
public class JungleOrbRun : MonoBehaviour
{
    private static JungleOrbRun _instance;

    public static JungleOrbRun Instance
    {
        get
        {
            if (_instance == null) _instance = FindFirstObjectByType<JungleOrbRun>(FindObjectsInactive.Include);
            return _instance;
        }
    }

    [Header("Game")]
    [Tooltip("Orbs to collect in one run.")]
    [Range(3, 40)]
    public int orbCount = 20;

    [Header("Reward")]
    [Tooltip("Collect every orb inside this many seconds for the top prize.")]
    public float goldSeconds = 60f;

    [Tooltip("Noor Coins for finishing inside the gold time (doubled by watching an ad).")]
    public int goldCoins = 500;

    [Tooltip("Collect every orb inside this many seconds for the middle prize.")]
    public float silverSeconds = 90f;

    [Tooltip("Noor Coins for finishing inside the silver time.")]
    public int silverCoins = 100;

    [Tooltip("The whole run lasts this long (seconds). Collecting every orb before it ends is still a win.")]
    public float bronzeSeconds = 120f;

    [Tooltip("Noor Coins for finishing before the clock runs out.")]
    public int bronzeCoins = 50;

    [Tooltip("Noor Coins paid when the clock runs out, whatever was collected.")]
    public int consolationCoins = 10;

    [Tooltip("Seconds left when the clock and the screen edge turn urgent.")]
    public float urgentSeconds = 10f;

    [Tooltip("How close (metres, measured flat) the player, or their mount's back, must pass to collect an orb.")]
    public float collectRadius = 2.5f;

    [Tooltip("How far above or below the orb (metres) still counts, so it works on foot and on a camel.")]
    public float collectHeight = 3f;

    [Tooltip("Orb height above the ground (metres): reachable on foot and from a camel's back.")]
    public float orbHeight = 1.8f;

    [Tooltip("Orbs keep at least this far apart (metres).")]
    public float minSpacing = 8f;

    [Tooltip("Orbs are laid out within this distance of the player (metres). Keeps a full field " +
             "collectable inside the time limit.")]
    public float fieldRadius = 40f;

    [Tooltip("Free space needed around an orb (metres) — keeps orbs out of trees, rocks and props.")]
    public float clearance = 1.5f;

    [Tooltip("A run ends once the player has been out of the jungle this long (seconds).")]
    public float leaveJungleGrace = 3f;

    [Header("Art")]
    [Tooltip("What an orb looks like. Built from the question-mark orb's glow by the ride features builder.")]
    public GameObject orbPrefab;

    [Header("HUD")]
    public GameObject hud;
    public TMP_Text countText;
    public TMP_Text timerText;

    [Tooltip("The prize on offer, kept on screen for the whole run.")]
    public TMP_Text rewardText;

    [Tooltip("The 'double it with an ad' line under the prize. Localised here, not baked at build time.")]
    public TMP_Text rewardNote;

    /// <summary>True while the clock is running.</summary>
    public bool IsRunning { get; private set; }

    /// <summary>True while a field of orbs is out.</summary>
    public bool HasField => _orbs.Count > 0 || IsRunning;

    /// <summary>How long one run lasts: the slowest tier is also the clock.</summary>
    public float TimeLimit => bronzeSeconds;

    /// <summary>Seconds since the clock started, or 0 before it does.</summary>
    private float Elapsed => IsRunning ? Time.time - _startTime : 0f;

    /// <summary>
    /// The prize for finishing at <paramref name="elapsed"/> seconds: the fastest tier it still fits in.
    /// </summary>
    public int CoinsFor(float elapsed)
    {
        if (elapsed <= goldSeconds) return goldCoins;
        if (elapsed <= silverSeconds) return silverCoins;
        return bronzeCoins;
    }

    /// <summary>mm:ss, for the clock and the reward panel.</summary>
    private static string Clock(float seconds)
    {
        int whole = Mathf.Max(0, Mathf.CeilToInt(seconds));
        return (whole / 60) + ":" + (whole % 60).ToString("00");
    }

    private readonly List<GameObject> _orbs = new List<GameObject>();
    private AnimalRider _rider;
    private Transform _player;
    private float _endTime;
    private float _startTime;
    private int _collected;
    private int _total;
    private int _lastSecond = -1;
    private float _outOfJungleSince = -1f;
    private float _nextPlayerLookup;
    private bool _urgent;
    private int _shownReward = -1;

    private void Awake()
    {
        if (_instance != null && _instance != this)
        {
            Destroy(this);
            return;
        }
        _instance = this;
        if (hud != null) hud.SetActive(false);
    }

    /// <summary>
    /// Whether the Orb Run button belongs on screen: in the jungle, nothing already running, and not
    /// being steered by Auto Travel.
    /// </summary>
    public bool CanStart()
    {
        if (HasField) return false;
        if (!ResolveCollector(out Vector3 collector, out _, out bool autoDriven)) return false;
        if (autoDriven) return false;
        if (_rider != null && _rider.IsTransitioning) return false;
        return RideRoutes.InJungle(collector);
    }

    /// <summary>Shows the rules and a Start button.</summary>
    public void Offer()
    {
        if (!CanStart()) return;

        RidePromptPanel panel = RidePromptPanel.Instance;
        if (panel == null)
        {
            Begin();
            return;
        }

        RideFeatures features = RideFeatures.Instance;
        panel.Show(
            RideFeatures.Loc("orb_run.title"),
            RideFeatures.Loc("orb_run.body", orbCount,
                Mathf.RoundToInt(goldSeconds), goldCoins,
                Mathf.RoundToInt(silverSeconds), silverCoins,
                Mathf.RoundToInt(bronzeSeconds), bronzeCoins,
                consolationCoins),
            RideFeatures.Loc("orb_run.note"),
            features != null ? features.orbIcon : null,
            RideFeatures.Loc("orb_run.start"), false, () => Begin(),
            RideFeatures.Loc("orb_run.not_now"), null,
            null);
    }

    /// <summary>Lays a fresh field around the player and starts the clock straight away.</summary>
    public void Begin()
    {
        if (!CanStart()) return;
        if (!ResolveCollector(out Vector3 collector, out _, out _)) return;
        if (!LayField(collector)) return;
        StartClock();
        RideFeatures.Toast(RideFeatures.Loc("orb_run.go"), ToastTone.Info);
    }

    /// <summary>
    /// Places <see cref="orbCount"/> orbs around <paramref name="centre"/> and shows the HUD. False
    /// (with a toast) when there was no room.
    /// </summary>
    private bool LayField(Vector3 centre)
    {
        List<Vector3> spots = PickSpots(centre);
        if (spots.Count < 3)
        {
            RideFeatures.Toast(RideFeatures.Loc("orb_run.no_spots"), ToastTone.Warning);
            return false;
        }

        ClearOrbs();
        foreach (Vector3 spot in spots) _orbs.Add(SpawnOrb(spot + Vector3.up * orbHeight));

        _total = _orbs.Count;
        _collected = 0;
        _lastSecond = -1;
        IsRunning = false;
        _outOfJungleSince = -1f;

        if (hud != null) UIToggleMotion.SetActive(hud, true, 0f, new Vector2(0f, 40f));
        RefreshReward(true);
        RefreshHud(true);
        GameSfx.Play(SoundEffect.OrbAppear);
        return true;
    }

    private void StartClock()
    {
        _startTime = Time.time;
        _endTime = _startTime + TimeLimit;
        _lastSecond = -1;
        IsRunning = true;
        SetUrgent(false);
        RefreshHud(true);
    }

    private void Update()
    {
        if (!HasField) return;
        if (!ResolveCollector(out Vector3 collector, out Vector3 forward, out bool autoDriven)) return;

        if (IsRunning && Time.time >= _endTime)
        {
            // The clock beat them, so the run pays the minimum for whatever was collected. Collecting
            // nothing at all pays nothing: an idle run is not a way to earn coins.
            int collected = _collected;
            if (collected > 0)
            {
                End(RideFeatures.Loc("orb_run.time_up", consolationCoins, collected, _total));
                Grant(consolationCoins);
            }
            else
            {
                End(RideFeatures.Loc("orb_run.time_up_empty"));
            }
            return;
        }

        // Walking out of the jungle gives up the run, after a moment's grace for clipping an edge.
        if (RideRoutes.InJungle(collector)) _outOfJungleSince = -1f;
        else if (_outOfJungleSince < 0f) _outOfJungleSince = Time.time;
        else if (Time.time - _outOfJungleSince > leaveJungleGrace)
        {
            End(RideFeatures.Loc("orb_run.abandoned"));
            return;
        }

        // Auto Travel steers on its own: it doesn't get to pick orbs up for the player.
        if (!autoDriven)
        {
            for (int i = _orbs.Count - 1; i >= 0; i--)
            {
                GameObject orb = _orbs[i];
                if (orb == null) { _orbs.RemoveAt(i); continue; }

                Vector3 d = orb.transform.position - collector;
                float vertical = Mathf.Abs(d.y);
                d.y = 0f;
                if (d.magnitude > collectRadius || vertical > collectHeight) continue;

                Collect(orb, collector, forward);
                _orbs.RemoveAt(i);
            }
        }

        RefreshHud(false);

        if (_collected >= _total) Win();
    }

    /// <summary>
    /// Where pick-ups are measured from and which way the player is facing: the mount's back and heading
    /// while riding, otherwise the player's body. <paramref name="autoDriven"/> is true while Auto Travel
    /// is steering.
    /// </summary>
    private bool ResolveCollector(out Vector3 collector, out Vector3 forward, out bool autoDriven)
    {
        collector = default;
        forward = Vector3.forward;
        autoDriven = false;

        if ((_player == null || _rider == null) && Time.unscaledTime >= _nextPlayerLookup)
        {
            _nextPlayerLookup = Time.unscaledTime + 1f;
            if (_rider == null) _rider = FindFirstObjectByType<AnimalRider>();
            if (_player == null)
            {
                GameObject tagged = null;
                try { tagged = GameObject.FindGameObjectWithTag("Player"); }
                catch (UnityException) { }
                _player = tagged != null ? tagged.transform : _rider != null ? _rider.transform : null;
            }
        }

        if (_rider != null && _rider.IsRiding && _rider.Mount != null)
        {
            collector = _rider.Mount.SeatPosition;
            forward = _rider.Mount.transform.forward;
            autoDriven = _rider.Driver != null;
            return true;
        }

        if (_player == null) return false;
        collector = _player.position + Vector3.up * 1f;
        forward = _player.forward;
        return true;
    }

    private void Collect(GameObject orb, Vector3 collector, Vector3 forward)
    {
        _collected++;
        GameSfx.PlayAt(SoundEffect.OrbCollect, orb.transform.position);
        OrbRunEdgeGlow.Flash();
        if (orb.TryGetComponent(out JungleOrb jungleOrb)) jungleOrb.Collect(collector, forward);
        else Destroy(orb);
    }

    private void Win()
    {
        // Read the clock before the field is cleared: clearing it stops the clock.
        float elapsed = Elapsed;
        // Members get the doubled prize outright: there is no ad to earn it with.
        bool premium = PremiumMembership.IsPremium;
        int coins = CoinsFor(elapsed) * (premium ? 2 : 1);
        string took = Clock(elapsed);

        ClearField();
        GameSfx.Play(SoundEffect.TreasureBoxSetComplete);

        RidePromptPanel panel = RidePromptPanel.Instance;
        if (panel == null)
        {
            Grant(coins);
            return;
        }

        RideFeatures features = RideFeatures.Instance;

        if (premium)
        {
            panel.Show(
                RideFeatures.Loc("orb_run.complete_title"),
                RideFeatures.Loc("orb_run.complete_body", _total, took, coins),
                null,
                features != null ? features.coinIcon : null,
                RideFeatures.Loc("orb_run.collect", coins), false, () => Grant(coins),
                null, null,
                () => Grant(coins));
            return;
        }

        panel.Show(
            RideFeatures.Loc("orb_run.complete_title"),
            RideFeatures.Loc("orb_run.complete_body", _total, took, coins),
            RideFeatures.Loc("orb_run.double_note", coins * 2),
            features != null ? features.coinIcon : null,
            RideFeatures.Loc("orb_run.double", coins * 2), true,
            () => RideAdGate.ShowAd(earned =>
            {
                if (!earned) RideFeatures.Toast(RideFeatures.Loc("orb_run.double_failed"), ToastTone.Warning);
                Grant(earned ? coins * 2 : coins);
            }),
            RideFeatures.Loc("orb_run.collect", coins), () => Grant(coins),
            // Closing the reward still pays it: the orbs were collected.
            () => Grant(coins));
    }

    private static void Grant(int coins)
    {
        if (NoorCoinManager.Instance != null)
        {
            NoorCoinManager.Instance.Earn(coins, true, "OrbRun", "jungle_orb_run");
        }
    }

    private void End(string message)
    {
        ClearField();
        RideFeatures.Toast(message, ToastTone.Warning);
    }

    /// <summary>
    /// Clears the field without a message (Auto Travel starting, scene teardown, tests). The player can
    /// start a fresh run from the button whenever they like.
    /// </summary>
    public void Cancel()
    {
        if (!HasField) return;
        ClearField();
    }

    private void ClearField()
    {
        IsRunning = false;
        _collected = 0;
        _shownReward = -1;
        ClearOrbs();
        HideHud();
        SetUrgent(false);
        OrbRunEdgeGlow.Clear();
        _outOfJungleSince = -1f;
    }

    private void OnDisable() => Cancel();

    // ─── HUD ────────────────────────────────────────────────────────────────────

    private int _lastCollected = -1, _lastTotal = -1;

    /// <summary>
    /// The prize on the HUD is what the run would pay if it were finished right now, so it steps down
    /// from gold to silver to bronze as the clock passes each tier.
    /// </summary>
    private void RefreshReward(bool force)
    {
        int coins = CoinsFor(Elapsed);
        if (!force && coins == _shownReward) return;
        _shownReward = coins;

        if (rewardText != null)
            LocalizedRendering.SetPlainText(rewardText, RideFeatures.Loc("orb_run.reward", coins));
        if (rewardNote != null)
            LocalizedRendering.SetPlainText(rewardNote, RideFeatures.Loc("orb_run.reward_note", coins * 2));
    }

    private void RefreshHud(bool force)
    {
        // Only rebuild the count string when it changes: this runs every frame while an orb field exists.
        if (countText != null && (force || _collected != _lastCollected || _total != _lastTotal))
        {
            _lastCollected = _collected;
            _lastTotal = _total;
            LocalizedRendering.SetPlainText(countText, _collected + " / " + _total);
        }

        // The prize steps down as the clock passes each tier, so it is rewritten here too.
        RefreshReward(false);

        // Before the clock starts (the frame the field is laid) it shows the full time it will run for.
        float remaining = IsRunning ? _endTime - Time.time : TimeLimit;
        int left = Mathf.CeilToInt(Mathf.Max(0f, remaining));
        SetUrgent(IsRunning && remaining <= urgentSeconds);

        if (timerText != null && (force || left != _lastSecond))
        {
            _lastSecond = left;
            LocalizedRendering.SetPlainText(timerText, Clock(left));
            // The last stretch reads in warm red, matching the edge of the screen.
            timerText.color = _urgent ? new Color(0.96f, 0.55f, 0.45f) : new Color(0.98f, 0.96f, 0.93f);
        }
    }

    private void SetUrgent(bool urgent)
    {
        if (_urgent == urgent) return;
        _urgent = urgent;
        OrbRunEdgeGlow.SetUrgent(urgent);
    }

    private void HideHud()
    {
        if (hud != null) UIToggleMotion.SetActive(hud, false, 0f, new Vector2(0f, 40f));
    }

    // ─── Orbs ───────────────────────────────────────────────────────────────────

    /// <summary>
    /// Up to <see cref="orbCount"/> spots around <paramref name="centre"/>. Thick jungle can leave too
    /// little open ground at the full spacing, so each pass that falls short reaches a bit further out and
    /// packs the orbs a bit closer, until the full count fits.
    /// </summary>
    private List<Vector3> PickSpots(Vector3 centre)
    {
        // (radius, spacing, clearance) multipliers, loosest last.
        Vector3[] passes =
        {
            new Vector3(1f, 1f, 1f),
            new Vector3(1.3f, 0.85f, 0.85f),
            new Vector3(1.6f, 0.7f, 0.7f),
            new Vector3(2f, 0.55f, 0.6f),
        };

        List<Vector3> best = new List<Vector3>();
        foreach (Vector3 k in passes)
        {
            List<Vector3> spots = PickSpots(centre, fieldRadius * k.x, minSpacing * k.y, clearance * k.z);
            if (spots.Count > best.Count) best = spots;
            if (best.Count >= orbCount) break;
        }
        return best;
    }

    /// <summary>
    /// Jungle ground within <paramref name="radius"/> of <paramref name="centre"/>: off water and steep
    /// slopes, clear of every collider (trees, rocks, lanterns, props) by <paramref name="clear"/>,
    /// reachable from the centre, <paramref name="spacing"/> apart and not right where the player stands.
    /// </summary>
    private List<Vector3> PickSpots(Vector3 centre, float radius, float spacing, float clear)
    {
        var candidates = new List<Vector3>();
        GardenPathfinder pf = RideRoutes.Pathfinder;
        Terrain terrain = RideRoutes.Terrain;
        const float step = 2.5f;

        for (float x = -radius; x <= radius; x += step)
        {
            for (float z = -radius; z <= radius; z += step)
            {
                if (x * x + z * z > radius * radius) continue;
                // A little jitter so the field doesn't read as a grid.
                var p = new Vector3(centre.x + x + Random.Range(-1f, 1f), 0f, centre.z + z + Random.Range(-1f, 1f));
                if (!RideRoutes.InJungle(p) || !RideRoutes.InPlayArea(p, 6f)) continue;
                p.y = RideRoutes.GroundHeight(p);
                if (FlatDistance(p, centre) < 6f) continue;
                if (terrain != null && Steepness(terrain, p) > 30f) continue;
                if (!RideRoutes.IsClear(p, clear, orbHeight + 1f)) continue;
                candidates.Add(p);
            }
        }

        List<Vector3> spread = RideRoutes.Spread(candidates, orbCount * 3, centre);
        var picked = new List<Vector3>();
        foreach (Vector3 p in spread)
        {
            if (picked.Count >= orbCount) break;
            bool tooClose = false;
            foreach (Vector3 q in picked)
            {
                if (FlatDistance(p, q) < spacing) { tooClose = true; break; }
            }
            if (tooClose) continue;
            // Water, cliffs and the lake: skip anything the player can't actually get to.
            if (pf != null && pf.FindPath(centre, p) == null) continue;
            picked.Add(p);
        }
        return picked;
    }

    private static float Steepness(Terrain terrain, Vector3 world)
    {
        TerrainData data = terrain.terrainData;
        Vector3 local = world - terrain.transform.position;
        return data.GetSteepness(local.x / data.size.x, local.z / data.size.z);
    }

    private static float FlatDistance(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    private GameObject SpawnOrb(Vector3 at)
    {
        GameObject orb = orbPrefab != null
            ? Instantiate(orbPrefab, at, Quaternion.identity, transform)
            : GameObject.CreatePrimitive(PrimitiveType.Sphere);
        orb.name = "Jungle Orb";
        orb.transform.position = at;
        if (orbPrefab == null)
        {
            Destroy(orb.GetComponent<Collider>());
            orb.transform.localScale = Vector3.one * 0.8f;
        }
        if (!orb.TryGetComponent(out JungleOrb _)) orb.AddComponent<JungleOrb>();
        return orb;
    }

    private void ClearOrbs()
    {
        foreach (GameObject orb in _orbs)
        {
            if (orb != null) Destroy(orb);
        }
        _orbs.Clear();
    }
}
