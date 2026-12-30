# Flutter Guide: Premium Membership (ad-free game)

Premium members must see **no ads and no ad icons** in Jannah Garden, and everything that normally costs a
rewarded ad is free for them. The Unity side is finished. The game only needs the Flutter app to tell it
**whether the player is premium**.

Until you add this, nothing breaks: the game treats everyone as a free user and shows ads as it does today.

Companion to [`flutter_bridge_guide.md`](flutter_bridge_guide.md). It uses the same bridge and envelope.

---

## 1. What to build

| Direction | Command | Payload (`data`, stringified JSON) |
|---|---|---|
| Unity → Flutter | `REQUEST_PREMIUM_STATUS` | `{}` |
| Flutter → Unity | `UPDATE_PREMIUM_STATUS` | `{ "isPremium": true }` or `{ "isPremium": false }` |

1. **Answer** every `REQUEST_PREMIUM_STATUS` with `UPDATE_PREMIUM_STATUS`.
2. **Push** `UPDATE_PREMIUM_STATUS` yourself whenever the status changes while the app is running.

The full message your app sends:

```json
{
  "command": "UPDATE_PREMIUM_STATUS",
  "data": "{\"isPremium\":true}"
}
```

`data` is a JSON **string**, like every other command, so it is encoded twice.

### Rules

- `isPremium` must be a real boolean: `true`, not `"true"` or `1`.
- Spell the field exactly `isPremium`. If it is missing, the game ignores the message and logs an error.
- **Send `false` too.** The game asks again every 1.5 seconds, up to 8 times, until it gets an answer.
- The game does not save the status. It starts as "not premium" each time the game process starts.

---

## 2. Code

Names such as `subscriptionService` are placeholders. Use whatever your app already uses to decide whether
a user is subscribed.

### 2.1 Send the status (`unity_bridge.dart`)

```dart
static void sendPremiumStatus(bool isPremium) {
  sendToUnity(
    'Flutter Bridge',
    'ReceiveMessageFromFlutter',
    jsonEncode({
      'command': 'UPDATE_PREMIUM_STATUS',
      'data': jsonEncode({'isPremium': isPremium}),
    }),
  );
}
```

If you already have the `_send(command, payload)` helper from the bridge guide, this is one line:

```dart
static void sendPremiumStatus(bool isPremium) =>
    _send('UPDATE_PREMIUM_STATUS', {'isPremium': isPremium});
```

### 2.2 Answer the game (`unity_game_screen.dart`)

Add one case to the `switch (command)` in `_onMessageFromUnity`:

```dart
case 'REQUEST_PREMIUM_STATUS':
  // Answer from the cached value first, so a member never sees an ad icon while the network is slow.
  UnityBridge.sendPremiumStatus(subscriptionService.cachedIsPremium);
  try {
    UnityBridge.sendPremiumStatus(await subscriptionService.fetchIsPremium());
  } catch (e) {
    // Keep the cached answer. Do not send false because of a network error.
    debugPrint('[Unity] premium check failed: $e');
  }
  break;
```

Sending the same value twice is harmless.

### 2.3 Push changes

While the Unity screen is alive, listen to your subscription status and forward it:

```dart
late final StreamSubscription<bool> _premiumSub;

@override
void initState() {
  super.initState();
  _premiumSub = subscriptionService.isPremiumStream.listen(UnityBridge.sendPremiumStatus);
}

@override
void dispose() {
  _premiumSub.cancel();
  super.dispose();
}
```

Send an update when the user:

- subscribes or restores a purchase → `true`
- has a subscription that expires, is refunded or is revoked → `false`
- signs out → `false`
- switches account → the new account's status

A user who cancels but still has paid time left is still premium: send `true` until that time ends.

---

## 3. Two things to check in your app

- **Your own ads.** The game stops its own ads for members. If the Flutter app shows ads on top of or around
  the game (banner, interstitial, app open), hide those for members yourself.
- **After subscribing from the game.** The Subscribe button on the treasure box panel sends
  `REQUEST_SUBSCRIBE` (see [`flutter_subscribe_guide.md`](flutter_subscribe_guide.md)). When the player goes
  back into the game, it resumes and asks for the status again, so make sure your cached value is already
  updated by then.

Keep LevelPlay's initialisation and `UPDATE_AD_SDK_STATE` as they are. Free users still need them.

---

## 4. What the game does for members

| Where | Free user | Premium member |
|---|---|---|
| Treasure box | "Watch Ad" or "Subscribe" | "Open"; no Subscribe button |
| Shop animals (Camel, Horse, Pegasus) | "Watch Ad" | "Free" |
| Noor Coin offers | Watch an ad to claim | Claim directly; same waiting time between claims |
| Moving a placed item | "Watch ad to move" | "Move" |
| Auto Travel | Watch an ad to start | Starts at once |
| Flying to a Dhikr zone | Watch an ad to fly | Flies at once |
| Jungle Orb Run prize | Watch an ad to double | Always doubled |

Items priced in Noor Coins still cost Noor Coins.

---

## 5. Test checklist

Test on a real device with the merged app.

- [ ] Premium account: open the game. The log shows `Received Raw Message` with `UPDATE_PREMIUM_STATUS`, then
      `[PremiumMembership] Premium is now ON — ads are off.`
- [ ] Premium account: open a treasure box, move an item and start Auto Travel. No ad plays and no TV icon shows.
- [ ] Free account: ads and TV icons work as before.
- [ ] Subscribe from the treasure box panel, then go back into the game. Ads are gone without restarting the app.
- [ ] Sign out, or switch to a free account. Ads are back.
- [ ] Premium account in airplane mode: still ad-free (cached value).

If it does not work:

| Log | Cause |
|---|---|
| `Flutter never answered REQUEST_PREMIUM_STATUS` | The case in 2.2 is missing or never sends |
| `UPDATE_PREMIUM_STATUS had no 'isPremium' field` | Field misspelt or missing |
| `Unhandled command: UPDATE_PREMIUM_STATUS` | The app contains an older Unity export; ask for a new one |
| `Error parsing Flutter message` | `data` was sent as an object instead of a string |
