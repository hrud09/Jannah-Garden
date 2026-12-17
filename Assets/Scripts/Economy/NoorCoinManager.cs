using UnityEngine;
using System;
using FlutterIntegration;

/// <summary>
/// Singleton manager for the Noor Coin economy.
/// Holds the player's current balance, persists it via SaveSystem,
/// and fires events whenever the balance changes.
/// </summary>
public class NoorCoinManager : MonoBehaviour
{
    // ─── Singleton ────────────────────────────────────────────────────────────

    public static NoorCoinManager Instance { get; private set; }

    // ─── Events ───────────────────────────────────────────────────────────────

    /// <summary>Fired whenever the balance changes. Passes the new balance.</summary>
    public static event Action<int> OnBalanceChanged;

    // ─── Inspector Fields ─────────────────────────────────────────────────────

    [Header("Starting Balance")]
    [Tooltip("Noor Coins the player starts with on a fresh save.")]
    [SerializeField] private int startingBalance = 500;

    [Header("Debug Settings")]
    [SerializeField] private bool isDebug = false;
    [SerializeField] private int debugNoorCoinsAmount = 500;

    // ─── Private State ────────────────────────────────────────────────────────

    private const string SAVE_KEY = "NoorCoinBalance";
    private int _balance;

    // ─── Properties ───────────────────────────────────────────────────────────

    /// <summary>The player's current Noor Coin balance (read-only externally).</summary>
    public int Balance => _balance;

    /// <summary>
    /// True once <see cref="_balance"/> holds an authoritative value — either pushed by Flutter/Firebase
    /// or, in the editor, from debug settings. False means the balance is just its uninitialized 0, so UI
    /// should show a loading state rather than that number. See <see cref="NoorCoinDisplay"/>.
    /// </summary>
    public static bool IsBalanceSynced { get; private set; }

    // ─── Unity Lifecycle ──────────────────────────────────────────────────────

    private void Awake()
    {
        // Enforce singleton pattern
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        DontDestroyOnLoad(gameObject);
        IsBalanceSynced = false;

        // We no longer load balance here because Jannah Garden is embedded in Flutter,
        // and Noor coins are assigned directly from the Flutter app or via debug settings in NoorCoinManager.
        // LoadBalance();

        // If Flutter already pushed a balance before this manager existed (its message can arrive during
        // an earlier loading scene, when FlutterBridge has no manager to hand it to), FlutterBridge cached
        // it. Adopt that cached value now so the balance — and any UI bound to OnBalanceChanged — is
        // correct from the first frame this manager runs, instead of showing the default 0.
        if (FlutterBridge.LatestCoinBalance.HasValue)
        {
            SetInitialCoinsFromFlutter(FlutterBridge.LatestCoinBalance.Value.ToString());
        }
    }

#if UNITY_EDITOR
    /// <summary>
    /// Balance handed to the player when running inside the Unity Editor. Play mode has no Flutter host
    /// to push a real balance, so without this every editor session starts broke and nothing in the shop
    /// can be exercised. Compiled out of Android/iOS players — those always take their balance from Flutter.
    /// </summary>
    private const int EDITOR_DEFAULT_BALANCE = 1_000_000;
#endif

    private void Start()
    {
        if (JannahGardenManager.IsDebugMode)
        {
            ApplyDebugBalance();
            return;
        }

        if (isDebug)
        {
            SetInitialCoinsFromFlutter(debugNoorCoinsAmount.ToString());
            return;
        }

#if UNITY_EDITOR
        // Editor-only: start rich so the shop and placement flows are testable without the Flutter host.
        SetInitialCoinsFromFlutter(EDITOR_DEFAULT_BALANCE.ToString());
        return;
#else
        // Nothing cached means Flutter has not answered the bridge's handshake yet, or this manager came
        // up in a scene loaded long after the handshake gave up. Either way, ask again rather than run the
        // whole session on a 0 balance. Same pattern as FellowshipVisualizationManager.
        if (!FlutterBridge.LatestCoinBalance.HasValue && FlutterBridge.Instance != null)
        {
            Debug.Log("[NoorCoinManager] No balance from Flutter yet — requesting it.");
            FlutterBridge.Instance.RequestCoinBalance();
        }
#endif
    }

    private void OnApplicationQuit() => SaveBalance();
    private void OnApplicationPause(bool paused) { if (paused) SaveBalance(); }

    private void OnDestroy()
    {
        // Leave no dangling singleton behind, so a manager loading later can take over cleanly.
        if (Instance == this) Instance = null;
    }

    // ─── Public API ───────────────────────────────────────────────────────────

    /// <summary>
    /// Attempts to spend <paramref name="amount"/> Noor Coins.
    /// Returns <c>true</c> and deducts the cost if the player can afford it;
    /// returns <c>false</c> and leaves the balance unchanged if they cannot.
    /// </summary>
    /// <param name="sink">What the coins were spent on, for analytics — see <see cref="GameEvents.CoinSink"/>.</param>
    /// <param name="itemId">The specific thing bought, for analytics.</param>
    public bool TrySpend(int amount, string sink = GameEvents.CoinSink.Other, string itemId = null)
    {
        if (amount < 0)
        {
            Debug.LogWarning($"[NoorCoinManager] TrySpend called with negative amount ({amount}). Ignored.");
            return false;
        }

        if (_balance < amount)
        {
            Debug.Log($"[NoorCoinManager] Not enough Noor Coins. Need {amount}, have {_balance}.");
            GameSfx.Play(SoundEffect.CoinInsufficient);
            return false;
        }

        SetBalance(_balance - amount);
        GameEvents.CoinsSpent(amount, sink, itemId);

        // Silent toast: the coin cue below already says what happened, and SpendColor's coral would
        // otherwise be read as a failure by the colour-to-tone inference.
        GameSfx.Play(SoundEffect.CoinSpend);
        if (ToastMessageManager.Instance != null)
        {
            ToastMessageManager.Instance.ShowToast(
                LocalizationManager.Instance.Get("economy.coins_spent", amount), SpendColor, ToastTone.Silent);
        }
        Debug.Log($"[NoorCoinManager] Spent {amount} Noor Coins. New balance: {_balance}");
        
        // --- FLUTTER COMMUNICATION ---
        // Notify Flutter so it can deduct from Firebase
        SendCoinUpdateToFlutter(-amount, out _);

        return true;
    }

    /// <summary>Soft coral used wherever coins leave the wallet — matches the shop's unaffordable price tint.</summary>
    public static readonly Color SpendColor = new Color(0.96f, 0.62f, 0.60f, 1f);

    /// <summary>Soft mint used wherever coins arrive — matches the shop's affordable price tint.</summary>
    public static readonly Color EarnColor = new Color(0.62f, 0.91f, 0.60f, 1f);

    /// <summary>Adds <paramref name="amount"/> Noor Coins to the player's balance.</summary>
    /// <param name="source">Where the coins came from, for analytics — see <see cref="GameEvents.CoinSource"/>.</param>
    /// <param name="itemId">The specific quiz, item or box behind the grant, for analytics.</param>
    public void Earn(int amount, bool showToast = true, string source = GameEvents.CoinSource.Other, string itemId = null)
    {
        if (amount < 0)
        {
            Debug.LogWarning($"[NoorCoinManager] Earn called with negative amount ({amount}). Ignored.");
            return;
        }

        SetBalance(_balance + amount);
        GameEvents.CoinsEarned(amount, source, itemId);

        GameSfx.Play(SoundEffect.CoinGain);
        if (showToast && ToastMessageManager.Instance != null)
        {
            ToastMessageManager.Instance.ShowToast(
                LocalizationManager.Instance.Get("economy.coins_earned", amount), EarnColor, ToastTone.Silent);
        }
        Debug.Log($"[NoorCoinManager] Earned {amount} Noor Coins. New balance: {_balance}");
        
        // --- FLUTTER COMMUNICATION ---
        // Notify Flutter so it can add to Firebase. Flutter does not acknowledge this message, so the
        // health event's `ok` means "handed to Flutter", not "saved in Firebase".
        bool handedOff = SendCoinUpdateToFlutter(amount, out string sendError);
        HealthReporter.RewardGranted(source, amount, handedOff, sendError);
    }

    /// <summary>
    /// Returns <c>true</c> if the player has enough coins to afford <paramref name="cost"/>.
    /// </summary>
    public bool CanAfford(int cost) => _balance >= cost;

    /// <summary>
    /// Resets the balance to the configured starting value and saves.
    /// Useful for debug / testing purposes.
    /// </summary>
    public void ResetToStartingBalance()
    {
        SetBalance(startingBalance);
        SaveBalance();
        Debug.Log($"[NoorCoinManager] Balance reset to starting value: {startingBalance}");
    }

    // ─── Flutter Communication API ────────────────────────────────────────────

    /// <summary>
    /// Flutter will call this method directly when the embedded Unity view opens,
    /// passing the user's Firebase Noor Coin balance as a string.
    /// </summary>
    public void SetInitialCoinsFromFlutter(string coinCountString)
    {
        // Debug mode pins the balance; a real Flutter/Firebase balance arriving later would overwrite it.
        if (JannahGardenManager.IsDebugMode)
        {
            Debug.Log($"[NoorCoinManager] Debug mode on — ignoring Flutter balance '{coinCountString}'.");
            return;
        }

        ApplyInitialBalance(coinCountString);
    }

    /// <summary>
    /// Sets the balance to <see cref="JannahGardenManager.DebugNoorCoinsAmount"/> (1,000,000).
    /// Called when <see cref="JannahGardenManager.IsDebugMode"/> is on.
    /// </summary>
    public void ApplyDebugBalance()
    {
        ApplyInitialBalance(JannahGardenManager.DebugNoorCoinsAmount.ToString());
        Debug.Log($"[NoorCoinManager] Debug mode — balance set to {JannahGardenManager.DebugNoorCoinsAmount:N0}.");
    }

    private void ApplyInitialBalance(string coinCountString)
    {
        if (int.TryParse(coinCountString, out int coinCount))
        {
            // Set balance directly without triggering Earn/Spend notifications
            _balance = Mathf.Max(0, coinCount);
            IsBalanceSynced = true;
            OnBalanceChanged?.Invoke(_balance);
            SaveBalance(); // Optionally keep saving locally as a fallback

            Debug.Log($"[NoorCoinManager] Initial balance set from Flutter/Firebase: {_balance}");
        }
        else
        {
            Debug.LogError($"[NoorCoinManager] Failed to parse coin count from Flutter: {coinCountString}");
        }
    }

    /// <summary>
    /// Sends a message back to Flutter indicating a change in the coin balance.
    /// amountChange is positive for earning, negative for spending.
    /// </summary>
    /// <returns>True if the message was handed to the Flutter plugin without an exception.</returns>
    private bool SendCoinUpdateToFlutter(int amountChange, out string error)
    {
        string message = $"CoinUpdate:{amountChange}";

        try
        {
            // flutter_embed_unity
            SendToFlutter.Send(message);
        }
        catch (Exception e)
        {
            // The local balance has already changed; a native bridge failure must not also abort the
            // caller (and with it the toast/SFX/analytics that follow).
            error = "send_" + e.GetType().Name;
            Debug.LogError($"[NoorCoinManager] Could not send {message} to Flutter: {e.Message}");
            return false;
        }

        error = null;
        Debug.Log($"[NoorCoinManager] Sent to Flutter: {message}");
        return true;
    }

    // ─── Internal Helpers ─────────────────────────────────────────────────────

    private void SetBalance(int newBalance)
    {
        _balance = Mathf.Max(0, newBalance); // Never go negative
        OnBalanceChanged?.Invoke(_balance);
        SaveBalance();
    }

    private void SaveBalance()
    {
        SaveSystem.Save(SAVE_KEY, _balance);
    }

    private void LoadBalance()
    {
        if (SaveSystem.Exists(SAVE_KEY))
        {
            _balance = SaveSystem.Load<int>(SAVE_KEY);
            Debug.Log($"[NoorCoinManager] Loaded balance: {_balance} Noor Coins.");
        }
        else
        {
            _balance = startingBalance;
            Debug.Log($"[NoorCoinManager] No save found. Starting with {startingBalance} Noor Coins.");
        }

        // Notify listeners of initial balance (useful for UI that initialises later)
        OnBalanceChanged?.Invoke(_balance);
    }
}
