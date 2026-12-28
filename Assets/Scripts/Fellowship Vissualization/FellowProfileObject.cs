using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

/// <summary>
/// View for a single fellow's floating profile card in the garden.
///
/// The whole card is one world-space Canvas under the "Fellow Profile" root, built from UI kit sprites:
/// a panel, a round avatar on its top edge, and a ribbon on its bottom edge saying how this fellow is
/// connected to the player - gold for people before the player in the chain, jade for people after.
///
/// The card is populated purely through <see cref="Bind"/>, so the data source can be swapped
/// (dummy JSON today, backend/Flutter later) without touching the prefab.
/// </summary>
public class FellowProfileObject : MonoBehaviour
{
    [Header("Profile References")]
    public TMP_Text nameText;
    public TMP_Text memberSinceText;
    public TMP_Text noorCoinCountText;

    [Tooltip("Displays the avatar. Cropped to fill its parent, which masks it to a circle.")]
    public Image profilePicture;

    [Tooltip("The fellow's initials, shown until an avatar is available.")]
    public TMP_Text initialsText;

    [Tooltip("Font for Latin text on the card. Other scripts use the font registry.")]
    public TMP_FontAsset latinFont;

    [Header("Relation Ribbon")]
    public Image ribbon;
    public Sprite uplineRibbon;
    public Sprite downlineRibbon;
    public Color uplineTextColor = new Color(0.23f, 0.15f, 0.05f);
    public Color downlineTextColor = new Color(0.98f, 0.965f, 0.933f);

    [Tooltip("The ribbon's label, e.g. \"Invited you\", \"You invited\", \"Invited by Fatima Zahra\".")]
    public TMP_Text relationText;

    [Header("Fallbacks")]
    [Tooltip("Shown when a fellow has neither an avatar nor a name to take initials from.")]
    public Sprite defaultProfilePicture;

    [Tooltip("Shown in place of the join date when a profile's memberSince is missing or malformed.")]
    public string unknownMemberSinceText = "Member since —";

    [Header("Billboard")]
    [Tooltip("Rotates the card to face the camera each frame. Leave on for world-space cards.")]
    public bool faceCamera = true;

    [Tooltip("What gets rotated to face the camera. Defaults to this transform.")]
    public Transform billboardRoot;

    /// <summary>The data currently displayed. Null until <see cref="Bind"/> is called.</summary>
    public FellowProfileData Data { get; private set; }

    /// <summary>Set by <see cref="FellowshipVisualizationManager"/> so the point can be freed on despawn.</summary>
    [HideInInspector] public Transform spawnPoint;

    private Camera cachedCamera;
    private string inviterName;
    private Coroutine avatarRoutine;
    private string downloadingUrl;

    /// <summary>
    /// Downloaded avatars, shared across every card. Two fellows with the same avatar URL — and the same
    /// fellow respawned onto a new point — reuse one texture instead of re-downloading.
    /// </summary>
    private static readonly Dictionary<string, Sprite> remoteAvatarCache = new Dictionary<string, Sprite>();

    /// <summary>
    /// URLs currently downloading. Several cards can bind the same avatar in the same frame (the roster
    /// is spawned in one loop), and without this each would start its own request for the same bytes.
    /// </summary>
    private static readonly HashSet<string> avatarDownloadsInFlight = new HashSet<string>();

    /// <summary>
    /// Ceiling on cached avatar textures. Each is an uncompressed RGBA32 texture the game never releases
    /// on its own, and the roster can be hundreds of fellows deep across repeated visits — on a 2 GB
    /// device that is a slow walk into the OOM killer. Well above <c>maxProfiles</c>, so a single garden
    /// visit never evicts an avatar it is still showing.
    /// </summary>
    private const int MaxCachedAvatars = 32;

    private const int MaxInviterNameLength = 22;

    private void Awake()
    {
        if (billboardRoot == null) billboardRoot = transform;
    }

    private void OnEnable() => LocalizationManager.OnLocaleChanged += Refresh;

    private void OnDisable()
    {
        LocalizationManager.OnLocaleChanged -= Refresh;
        StopAvatarDownload();
    }

    private void Refresh()
    {
        if (Data != null) Bind(Data, inviterName);
    }

    /// <summary>
    /// Populates the card from a profile. Safe to call repeatedly (e.g. on a pooled object).
    /// </summary>
    /// <param name="invitedByName">Name of the person who invited this fellow, when known.</param>
    public void Bind(FellowProfileData data, string invitedByName = null)
    {
        Data = data;
        inviterName = invitedByName;

        if (data == null)
        {
            Debug.LogWarning($"[FellowProfileObject] Bind called with null data on '{name}'.", this);
            return;
        }

        // Through WorldTextLocalizer, not LocalizedRendering: a fellow's name is user data, so its font
        // follows the name's own script, not the UI language.
        WorldTextLocalizer.SetText(nameText, data.DisplayName, latinFont);
        WorldTextLocalizer.SetText(memberSinceText, FormatMemberSince(data), latinFont);

        if (noorCoinCountText != null)
            noorCoinCountText.text = data.noorCoins.ToString("N0", CultureInfo.InvariantCulture);

        ApplyRelationLabel(data);

        ApplyProfilePicture(data.profileImagePath);
    }

    /// <summary>Colours the ribbon by direction and writes how this fellow is connected to the player.</summary>
    private void ApplyRelationLabel(FellowProfileData data)
    {
        string label = RelationLabel(data);
        bool show = !string.IsNullOrEmpty(label);

        if (ribbon != null)
        {
            ribbon.gameObject.SetActive(show);
            ribbon.sprite = data.IsUpline ? uplineRibbon : downlineRibbon;
        }

        if (relationText == null) return;

        relationText.gameObject.SetActive(show);
        if (!show) return;

        relationText.color = data.IsUpline ? uplineTextColor : downlineTextColor;
        WorldTextLocalizer.SetText(relationText, label, latinFont);
    }

    /// <summary>Empty when the app sent no level, because then the connection is not known.</summary>
    private string RelationLabel(FellowProfileData data)
    {
        if (data.IsDirectInviter) return Tr("fellowship.relation_inviter", "Invited you");
        if (!data.IsUpline && (data.isDirect || data.level == 1)) return Tr("fellowship.relation_invited", "You invited");
        if (data.level <= 0) return string.Empty;

        if (data.IsUpline)
            return string.Format(Tr("fellowship.relation_steps_before", "{0} steps before you"), data.level);

        if (!string.IsNullOrWhiteSpace(inviterName) && CanMixIntoLabel(inviterName))
            return string.Format(Tr("fellowship.relation_invited_by", "Invited by {0}"), inviterName);

        return string.Format(Tr("fellowship.relation_steps_after", "{0} steps after you"), data.level);
    }

    /// <summary>
    /// Whether a name can sit inside the ribbon's sentence. Not when it is too long to stay readable
    /// there, and not when it is Arabic script in a left-to-right sentence or Bengali in a right-to-left
    /// one: each label is laid out in a single direction, which scrambles those. The step count is shown
    /// instead.
    /// </summary>
    private static bool CanMixIntoLabel(string personName)
    {
        if (personName.Length > MaxInviterNameLength) return false;

        LocalizationManager loc = LocalizationManager.Instance;
        bool rightToLeft = loc != null && loc.IsRightToLeft;
        AppLocale unreadable = rightToLeft ? AppLocale.bn : AppLocale.ar;
        return WorldTextLocalizer.DetectScript(personName) != unreadable;
    }

    private static string Tr(string key, string english)
    {
        LocalizationManager loc = LocalizationManager.Instance;
        return loc != null ? loc.GetOrDefault(key, english) : english;
    }

    /// <summary>
    /// Avatars arrive one of two ways: a Resources path (dummy/local data) or an http(s) URL (real user
    /// avatars from Flutter). The initials show while one downloads, and stay if there is none.
    /// </summary>
    private void ApplyProfilePicture(string path)
    {
        StopAvatarDownload();
        ShowInitials();

        if (string.IsNullOrEmpty(path)) return;

        if (!IsRemote(path))
        {
            Sprite local = ResolveProfileSprite(path);
            if (local != null) ShowPicture(local);
            return;
        }

        if (remoteAvatarCache.TryGetValue(path, out Sprite cached) && cached != null)
        {
            ShowPicture(cached);
            return;
        }

        // StartCoroutine throws on an inactive object — a pooled card bound before it is re-enabled.
        if (isActiveAndEnabled) avatarRoutine = StartCoroutine(DownloadAvatar(path));
        else Debug.LogWarning($"[FellowProfileObject] '{name}' is inactive; skipping avatar download.", this);
    }

    private void ShowInitials()
    {
        string initials = InitialsOf(Data.userName);
        bool hasInitials = initials.Length > 0;

        if (initialsText != null)
        {
            initialsText.gameObject.SetActive(hasInitials);
            if (hasInitials) WorldTextLocalizer.SetText(initialsText, initials, latinFont);
        }

        if (profilePicture == null) return;
        PhotoFrame.SetActive(!hasInitials && defaultProfilePicture != null);
        if (!hasInitials && defaultProfilePicture != null) FillWith(defaultProfilePicture);
    }

    /// <summary>The picture's circular mask, switched off with it so cards showing initials do not pay for it.</summary>
    private GameObject PhotoFrame => profilePicture.transform.parent.gameObject;

    private void ShowPicture(Sprite sprite)
    {
        if (profilePicture == null) return;
        if (initialsText != null) initialsText.gameObject.SetActive(false);
        PhotoFrame.SetActive(true);
        FillWith(sprite);
    }

    /// <summary>Sizes the picture to cover its round frame, so a photo that is not square is cropped, not squashed.</summary>
    private void FillWith(Sprite sprite)
    {
        profilePicture.sprite = sprite;
        Vector2 frame = ((RectTransform)profilePicture.transform.parent).rect.size;
        Vector2 size = sprite.rect.size;
        profilePicture.rectTransform.sizeDelta = size * Mathf.Max(frame.x / size.x, frame.y / size.y);
    }

    /// <summary>
    /// First letters of the first and last name. Only the first letter for Bengali and Arabic, where
    /// separate letters side by side would join or read as a word.
    /// </summary>
    public static string InitialsOf(string personName)
    {
        if (string.IsNullOrWhiteSpace(personName)) return string.Empty;

        string first = null, last = null;
        foreach (string word in personName.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
        {
            int i = 0;
            while (i < word.Length && !char.IsLetter(word, i)) i++;
            if (i >= word.Length) continue;

            string letter = char.IsSurrogatePair(word, i) ? word.Substring(i, 2) : word.Substring(i, 1);
            if (first == null) first = letter;
            else last = letter;
        }

        if (first == null) return string.Empty;
        if (last == null || WorldTextLocalizer.DetectScript(personName) != AppLocale.en) return first.ToUpperInvariant();
        return (first + last).ToUpperInvariant();
    }

    private static bool IsRemote(string path) =>
        path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A card can be despawned or rebound mid-download. Its URL has to be released then, or every later
    /// card with that avatar would wait for a download that no longer exists.
    /// </summary>
    private void StopAvatarDownload()
    {
        if (avatarRoutine != null) StopCoroutine(avatarRoutine);
        avatarRoutine = null;

        if (downloadingUrl != null) avatarDownloadsInFlight.Remove(downloadingUrl);
        downloadingUrl = null;
    }

    private IEnumerator DownloadAvatar(string url)
    {
        // Another card may already be fetching the same bytes; use its result instead of asking twice.
        while (avatarDownloadsInFlight.Contains(url)) yield return null;

        if (remoteAvatarCache.TryGetValue(url, out Sprite ready) && ready != null)
        {
            ShowPicture(ready);
            yield break;
        }

        avatarDownloadsInFlight.Add(url);
        downloadingUrl = url;

        Texture2D texture;

        // Scoped so the request (and its download buffer) is disposed before the sprite is published —
        // the texture itself outlives it.
        using (UnityWebRequest request = UnityWebRequestTexture.GetTexture(url))
        {
            yield return request.SendWebRequest();

            avatarDownloadsInFlight.Remove(url);
            downloadingUrl = null;

            if (request.result != UnityWebRequest.Result.Success)
            {
                // Health: once per session (HealthReporter throttles), and never with the URL.
                FlutterIntegration.HealthReporter.Error(
                    UnityEngine.SceneManagement.SceneManager.GetActiveScene().name,
                    FlutterIntegration.HealthReporter.LoadError.Image,
                    "FellowProfileObject.DownloadAvatar");

                Debug.LogWarning(
                    $"[FellowProfileObject] Failed to download avatar '{url}': {request.error}. Keeping the default avatar.",
                    this);
                yield break;
            }

            texture = DownloadHandlerTexture.GetContent(request);
        }

        if (texture == null) yield break;

        TrimAvatarCache();

        Sprite sprite = Sprite.Create(
            texture,
            new Rect(0, 0, texture.width, texture.height),
            new Vector2(0.5f, 0.5f));

        remoteAvatarCache[url] = sprite;

        // The card may have been rebound to a different fellow (or pooled away) mid-download.
        if (profilePicture != null && Data != null && Data.profileImagePath == url)
        {
            ShowPicture(sprite);
        }
    }

    /// <summary>
    /// Drops cached avatars (and their textures) until the cache is back under
    /// <see cref="MaxCachedAvatars"/>. Anything a live card is still displaying is kept: destroying its
    /// texture would blank the card it is on.
    /// </summary>
    private static void TrimAvatarCache()
    {
        if (remoteAvatarCache.Count < MaxCachedAvatars) return;

        HashSet<string> inUse = new HashSet<string>();
        // Inactive cards are included: a pooled-away card still holds its Data, and it will show that
        // avatar again the moment it is respawned.
        FellowProfileObject[] cards =
            FindObjectsByType<FellowProfileObject>(FindObjectsInactive.Include, FindObjectsSortMode.None);

        foreach (FellowProfileObject card in cards)
        {
            if (card.Data != null && !string.IsNullOrEmpty(card.Data.profileImagePath))
                inUse.Add(card.Data.profileImagePath);
        }

        List<string> evictable = new List<string>();
        foreach (KeyValuePair<string, Sprite> entry in remoteAvatarCache)
        {
            if (!inUse.Contains(entry.Key)) evictable.Add(entry.Key);
        }

        foreach (string url in evictable)
        {
            if (remoteAvatarCache.Count < MaxCachedAvatars) break;

            if (remoteAvatarCache.TryGetValue(url, out Sprite sprite) && sprite != null)
            {
                // The texture is ours (created by the download handler) and nothing else references it.
                if (sprite.texture != null) Destroy(sprite.texture);
                Destroy(sprite);
            }

            remoteAvatarCache.Remove(url);
        }
    }

    /// <summary>
    /// Renders the join date as e.g. "Member since Mar 2024".
    /// </summary>
    private string FormatMemberSince(FellowProfileData data)
    {
        LocalizationManager loc = LocalizationManager.Instance;

        if (!data.TryGetMemberSince(out DateTime joined))
            return loc != null
                ? loc.GetOrDefault("fellowship.member_since_unknown", unknownMemberSinceText)
                : unknownMemberSinceText;

        string month = joined.ToString("MMM yyyy", CultureInfo.InvariantCulture);

        return loc != null ? loc.Get("fellowship.member_since_format", month) : $"Member since {month}";
    }

    /// <summary>Loads the avatar from Resources. Null when the path does not resolve.</summary>
    private Sprite ResolveProfileSprite(string path)
    {
        Sprite loaded = Resources.Load<Sprite>(path);
        if (loaded == null)
            Debug.LogWarning($"[FellowProfileObject] No sprite at Resources path '{path}' for '{Data?.userName}'.", this);

        return loaded;
    }

    private void LateUpdate()
    {
        if (!faceCamera || billboardRoot == null) return;

        if (cachedCamera == null)
        {
            cachedCamera = Camera.main;
            if (cachedCamera == null) return;
        }

        // Match the camera's rotation rather than LookAt-ing it: sprites and TMP text face +Z, so
        // pointing +Z back at the camera lands them 180° around Y (mirrored/back-facing).
        billboardRoot.rotation = cachedCamera.transform.rotation;
    }
}
