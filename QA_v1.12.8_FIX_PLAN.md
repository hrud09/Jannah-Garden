# Jannah Garden — QA v1.12.8 Fix Plan

Source: `Amal App - v1.12.8 - Jannah Garden .csv` (12 issues). Code references were found by a quick survey; each fix starts with a repro to confirm the cause.

## Order of work

| Phase | Issues | Why first |
|---|---|---|
| 1. Gameplay blockers | #3 Ad-move cancel, #6 Aerial bounds, #8 Reinstall load | Users lose actions, progress or the map |
| 2. Interaction | #5 House overlap, #9 Rotation→camera, #12 Stand on horse | Breaks placement and immersion |
| 3. Performance | #2 FPS 30 lock, #4 LOD distance | Felt by every user |
| 4. Visual polish | #1 99 Names texture, #10 Transparency, #11 Boards/names, #13 Foliage overlap | Cosmetic |

---

## Phase 1 — Gameplay blockers

### #3 Asset movement cancelled after ad
- **Code:** `Scripts/PlacedItemActionsUI.cs:229` → `ads.ShowRewardedAd(earned => …)`; `Services/LevelPlayAdService.cs:398-420` (`OnAdRewarded`, `OnAdClosed` → `DeferredSettleIfUnrewarded`).
- **Suspects:**
  1. Reward arrives *after* close plus one frame on some networks. The single-frame defer then settles `earned=false`, which shows the "move_ad_not_finished" toast.
  2. `earned=true`, but the guard `item.uniqueId != uniqueId` fails because the garden rebuilt from the cloud on app resume (pooled objects re-id'd).
  3. `BeginRelocate` runs while `Time.timeScale==0` or the UI is still hidden behind the ad, so the move starts and immediately cancels.
- **Steps:** add logs at reward, close, settle and the guard; repro on device with a real ad (close via X after the reward is granted).
- **Fix:** (1) widen the defer from one frame to a short realtime grace period (about 0.5–1 s) before settling unrewarded. (2) Resolve the item by `uniqueId` from `ItemPlacementManager` after the ad rather than holding the object reference, and skip the cloud rebuild while an ad is pending. (3) Defer `BeginRelocate` until the app regains focus.
- **Verify:** move works after closing the ad with X, back button or app switch; skipping early still refuses the move.

### #6 Aerial mode flies outside map bounds
- **Code:** the Pegasus flight is in the riding scripts (`Environment/AnimalRider.cs`, `Riding/*`), and the altitude stick is in `PlayersInteractionManager.cs:868`.
- **Fix:** define one `GardenBounds` (Box/Bounds asset, or reuse the terrain/FenceBarrier extents). In the rider's flight update, clamp the XZ position, and clamp height to `[ground+min, maxAltitude]`. Use a soft push-back near the edge so flight doesn't stop dead. Exempt `CloudIslandTravel` and auto-travel paths.
- **Verify:** fly in every direction and at max altitude; Cloud Island travel still works.

### #8 Placed assets load late after reinstall/sign-in
- **Code:** `ItemPlacementManager.LoadPlacedItems()` (`:1965`) only reads the **local** save. After a reinstall there is no local save, so the garden is empty until the cloud state arrives, and then `RebuildGardenAsync` downloads every Addressable.
- **Fix:**
  1. On first launch with no local save and a signed-in user, keep the loading screen (`LoadingScreenManager`) up until the cloud state has arrived and `RebuildGardenAsync` has finished, with a timeout fallback.
  2. Kick off the Addressables downloads for the saved items' keys during loading (the cache prewarm already exists near `:1831-1888`).
  3. Write the local save immediately after the first cloud restore.
- **Verify:** uninstall → install → sign in; the garden appears complete when the loading screen ends.

## Phase 2 — Interaction

### #5 Assets overlap the house
- **Code:** `ItemPlacementManager` validity flags (`PlacementValidity.Occupied`, etc., `:1203-1214`).
- **Fix:** add a `PlacementBlocker` component (trigger collider plus padding) on the house prefab. During validation, `Physics.OverlapBox` the ghost bounds against a `PlacementBlocker` layer and set `Occupied` (or a new `TooCloseToStructure` flag with its own toast key). Also mark the house footprint cells as blocked on the grid.
- **Verify:** the ghost turns red near every wall; items already saved inside the zone still load (don't delete them).

### #9 Rotating an asset moves the camera
- **Code:** `rotationSlider` in `ItemPlacementManager.cs:89/692/1095`; camera input lives in the camera controller and `PlayersInteractionManager` (`IsPointerOverGameObject`).
- **Cause:** the slider drag isn't consumed, so the camera orbit reads the same touch (likely a multi-touch or `fingerId` check missing on mobile).
- **Fix:** add a static `CameraInputLock` (ref-counted). Acquire it on slider `OnPointerDown` and release it on `OnPointerUp`, and also while in placement mode. The camera controller skips orbit/pan while it is locked. Use `EventSystem.IsPointerOverGameObject(touch.fingerId)` for touches.
- **Verify:** drag the slider on device; the camera stays still.

### #12 Player can stand on the horse
- **Fix:** put a `NoStand` tag/layer on mount colliders. Make the player CharacterController ignore step-up on it: lower `stepOffset`, or push the player off the top when grounded on that layer. Alternatively, swap the horse's capsule for a taller capsule with a rounded top.
- **Verify:** jump or walk onto every rideable and grazing animal (`GrazingAnimal`, `AnimalRider`).

## Phase 3 — Performance

### #2 FPS intermittently locked at 30
- **Code:** this is **by design** in `Environment/AdaptivePerformanceController.cs:229-236`. At the lowest tier with three very slow windows it sets `CappedTo30 = true` and **persists it to PlayerPrefs** (`PrefCap30`). It only un-caps after five "fast" windows, which a 30 cap rarely proves.
- **Fix:**
  - Don't persist the 30 cap across sessions, or expire it after N minutes.
  - Ignore slow windows caused by spikes (loading, ad return, rebuilding the garden): pause evaluation during `_isRebuildingGarden`, loading screens and ad display.
  - Re-evaluate on app resume and after a thermal state change.
  - Add a debug HUD line showing tier and cap reason so QA can report it.
- **Verify:** play through ads and loading on a mid-range device; the cap should only engage under sustained load.

### #4 Low LOD / render distance
- **Code:** `MobileEnvironmentOptimizer`, `FarLandsCuller`, `TreeImpostorMarker`, the per-tier settings in `AdaptivePerformanceController.ApplyTier`, and LODGroups on placeable prefabs.
- **Fix:** audit the LODGroup screen-height transitions on placeables (LOD0 → about 0.25–0.3 instead of a high value). Raise `QualitySettings.lodBias` on the top tiers (1.5–2) and keep it lower only on the low tier. Check the culling distances in `FarLandsCuller`.
- **Verify:** compare FPS before and after on the low-end test device; placed items stay sharp at normal camera distance.

## Phase 4 — Visual polish

### #1 '99 Names of Allah' texture unreadable
- **Fix:** in the texture importer, set Max Size to 2048 (or 4096), compression to ASTC 4x4 or 6x6 (not 8x8+), and enable mipmaps with trilinear filtering and aniso 4–8. Make sure no Addressables or `MemoryPressureResponder` downscale is applied to it. If it's still blurry, render the names as a separate atlas or TextMeshPro on the board.
- **Verify:** names are readable at a normal viewing distance on device.

### #10 Asset transparency glitches
- **Needs from QA:** which asset.
- **Fix:** switch the material to Alpha Clip (cutout) where possible. For true transparency, set the correct render queue and sorting priority, keep ZWrite off, and make the mesh single-sided.

### #11 Unwanted boards/names on assets
- **Needs from QA:** which assets.
- **Fix:** find the label/board child objects (`FellowProfileObject` or the name-label prefab) and add a `showLabel` flag in `ShopItemData`. Default it to off for decorative assets, and disable the children on spawn.

### #13 Grass and bushes overlap placed assets
- **Fix:** on place, clear the terrain detail layers under the asset footprint with `TerrainData.SetDetailLayer`, plus GPU-instanced foliage in `InstancedSceneryRenderer` (skip instances inside the item's bounds). Restore them when the item is moved or removed. Also run this during `RebuildGardenAsync`.
- **Verify:** place, move and remove an item; grass clears and comes back.

---

## Shared tasks
- A test build with a debug overlay (FPS tier/cap, ad events) for QA.
- Re-test all 12 issues in one pass, and ask QA to name the assets for #10 and #11.
- One commit per issue for easy review and revert.
