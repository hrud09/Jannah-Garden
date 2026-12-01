# Shop panel UI/UX redesign plan

## Decision

Keep the existing **Shop** HUD button as the single entry point. It opens one outer Shop panel with two top-level views: **Shop** and **Treasure Inventory**. The views occupy the same content area and are never shown side by side. Switching views does not close the outer panel or return the player to the garden.

The first open starts in Shop. Closing and reopening also starts in Shop, so the HUD button always behaves as labeled. While the panel stays open, switching back to a view restores that view's selected category and scroll position.

## Why this change

The current `In-Game Shop.prefab` has sibling `Shop Item Inventory` and `Treasure Inventory` objects under the same panel. `InGameShopManager` activates both item areas and both category rows when opening. Its one `categoryTabs` list spans shop collections and treasure rarity categories, so category selection also changes the highlighted Shop/Inventory header. This makes two distinct tasks compete for the same screen and navigation state.

The redesign gives purchasing and viewing earned treasure their own space while preserving access through the Shop button, the existing item databases, and the current shop open/close animation.

## Information architecture

```text
Shop HUD button
└── Shop panel (shared frame and Close button)
    ├── View switch: Shop | Treasure Inventory
    ├── Shop view
    │   ├── Collection tabs: Plants & Gardens, Water of Garden,
    │   │   Architecture, Decor & Sacred, Celestial & Light,
    │   │   Animals, Noor Coins
    │   └── Shop card grid
    └── Treasure Inventory view
        ├── Rarity tabs: Silver, Gold, Platinum, Diamond
        └── Owned treasure card grid or empty state
```

The top-level view switch is visually and functionally distinct from the category tabs. The active view uses a filled/high-contrast segment and the inactive view remains a clear button. A fixed close control stays in the same place in both views. `Treasure Inventory` is the player-facing label; use the existing `shop.tab_inventory_label` and `shop.tab_treasure_label` localization keys if the final layout needs a two-line label.

## Screen layout

These are layout relationships, not fixed pixel coordinates. Keep the existing garden-themed frame, card art, category accents, and Noor Coin treatment. Give each view the whole available body width. Respect the device safe area and let long translated labels wrap or size within their button.

```text
┌──────────────────────────────────────────────────────────────────────┐
│ [Shop] [Treasure Inventory]                                  [Close] │
│ Find something for your garden                                      │
│ [Plants & Gardens] [Water] [Architecture] [Decor] [Light] …          │
│ ┌──────────────────────────────────────────────────────────────────┐ │
│ │ Shop cards: icon, name, tier/level state, price or offer action │ │
│ │ Scroll within this area only                                    │ │
│ └──────────────────────────────────────────────────────────────────┘ │
└──────────────────────────────────────────────────────────────────────┘

┌──────────────────────────────────────────────────────────────────────┐
│ [Shop] [Treasure Inventory]                                  [Close] │
│ Your treasure                                      3 items owned     │
│ [Silver] [Gold] [Platinum] [Diamond]                              │
│ ┌──────────────────────────────────────────────────────────────────┐ │
│ │ Owned reward cards: icon, name, quantity, rarity                │ │
│ │ Or: “No treasure in this tier yet” and a brief guidance line  │ │
│ └──────────────────────────────────────────────────────────────────┘ │
└──────────────────────────────────────────────────────────────────────┘
```

Use one header row and one content viewport per view. Do not leave the other view's invisible buttons or scroll rect able to receive input. The top-level view control must stay visible while either view scrolls. If the available width is narrow, allow the Shop collection tabs to scroll horizontally; keep the four rarity tabs easy to reach without shrinking labels below readable size.

## Interaction rules

| Action | Result |
|---|---|
| Tap the Shop HUD button | Open the shared panel in Shop. The existing shop-open event fires once. |
| Tap Treasure Inventory | Replace the Shop content with Treasure Inventory inside the open panel; retain Shop category and scroll position. |
| Tap Shop | Restore the Shop content and its prior category/scroll position. |
| Tap a category or rarity tab | Change only the active view's content. The other view keeps its own selection. |
| Tap Close or the Shop HUD button while open | Close the shared panel from either view. Reopening starts in Shop. |
| Start a purchase or reward download | Preserve the current pending, failure, and handoff-to-placement behavior. Switching views during a pending operation must not cancel it or leave its status hidden without a way back. |

The Shop view defaults to `PlantsAndGardens`; Treasure Inventory defaults to `Silver` the first time it is entered. The existing shop category order and the Silver/Gold/Platinum/Diamond order stay intact. A view switch should be a short cross-fade/slide in the existing motion style, use unscaled time, mirror horizontal movement for RTL, and become an immediate state change under Reduce Motion. Repeated quick taps must settle on one active view with no overlapping card panels.

## Treasure Inventory content states

- **Owned item:** show its icon, localized name, rarity, and current quantity. Inventory means items currently held, so the default grid contains quantities greater than zero. This screen is a browse surface in the first implementation, matching the current `InventoryItemUI` behavior; a future Place action needs its own interaction design and wiring.
- **Empty tier:** keep the rarity tab visible and show an illustration or icon plus “No treasure in this tier yet” and “Earn rewards from treasure boxes.” Do not fill an empty inventory with zero-quantity cards.
- **No treasure at all:** show the same guidance in the full content area and a clear total of zero. The separate Treasure Box HUD flow remains the place to open boxes.
- **Locked reward:** do not present an unowned, level-locked reward as something the player possesses. If collection discovery is later added, place it in a clearly labeled collection view rather than the owned inventory grid.
- **New reward or quantity change:** update the relevant card/count when a box reward is granted, an item is placed or returned, or cloud inventory is reloaded. Refresh again when entering Treasure Inventory so an already-spawned panel cannot show stale counts.
- **Data unavailable:** show a quiet empty/error message in the content area rather than a blank panel. Keep Shop and Close usable.

Keep inventory counts authoritative from `InventoryManager.GetItemQuantity(itemID)` when available. Treat `TreasureBoxRewardItemData.quantity` only as the current fallback used by existing code. Do not change reward IDs or save data as part of this UI migration.

## Unity implementation map

1. **Prefab hierarchy:** keep the existing `In-Game Shop` canvas, `shopPanel`, shared background, and HUD open/close button. Turn `Shop Item Inventory` and `Treasure Inventory` into sibling full-area view roots beneath the shared frame. Move the persistent view switch and Close control outside those roots. Reuse the existing shop and inventory category tabs, card holders, and item prefabs.
2. **View state:** add an explicit `ShopView`/`TreasureInventoryView` state to `InGameShopManager`. `SetShopOpen` controls the outer panel; a separate view-selection method controls which view root, category row, and card holder are active. Only one view root should receive raycasts at a time.
3. **Category state:** keep the serialized `ShopItemCategory` values and current `categoryTabs` bindings, but maintain one selected category per view. Route category taps by `ShopTaxonomy.IsShopCategory` / the four inventory categories. Never make a rarity tab activate a shop collection or vice versa. Keep `NoorCoins` in Shop.
4. **Card population:** continue to spawn shop cards from `ShopItemsData` and reward cards from `TreasureBoxRewardItemsData`, into their existing per-category content parents. On the inventory side, display/filter by quantity and provide the empty states above. Keep the existing first-open lazy spawn so scene startup does not instantiate the whole catalogue.
5. **Refresh:** wire inventory refresh to reward grants, placement consumption/returns, `InventoryManager.OnInventoryReloaded`, and entering Treasure Inventory. The current `TreasureBoxManager.GrantSetCompletionReward` adds to inventory but does not call `InGameShopManager.UpdateInventoryUI`, so this path needs special attention.
6. **Motion and localization:** reuse `UIMotion` and the current tab/card cascade where appropriate. Add localized strings for the new header and empty states across supported locales. Verify long Bengali, Arabic, and Urdu labels and RTL focus/order.
7. **Analytics and tutorial:** keep `OnShopOpened`/`OnShopClosed` tied to the outer panel, so opening Treasure Inventory does not fire a second open event. Keep `OnShopItemUsed` tied to item acquisition. Add a separate view-change event only if product analytics needs it. Check onboarding references to the Shop button after changing the header.

## Acceptance checks

- One tap on the existing Shop HUD button opens the Shop view; Treasure Inventory is reachable with one more tap inside it.
- Shop and Treasure Inventory never appear or intercept touches together. Both fit phone safe areas in landscape and maintain a stable Close control.
- Shop collections, Noor Coin offers, shop purchase/download flow, and item placement handoff still work.
- Silver, Gold, Platinum, and Diamond show the correct owned items and quantities. Zero-owned tiers show a useful empty state.
- A newly earned, consumed, returned, or cloud-reloaded treasure item shows the correct count without restarting the scene.
- Returning from Treasure Inventory restores the prior Shop category and scroll position; closing and reopening starts in Shop.
- Rapid view/category switching, time scale zero, Reduce Motion, and RTL layouts end in a single correct active state.

## Concept art

The images below explore the screen hierarchy and visual mood. Their item art, names, and prices are illustrative; implementation should use the game's real item data and UI sprites.

- [Teal Shop view](Shop_Concepts/shop-view-teal.png): Shop selected, with the Plants & Gardens collection and purchase cards.
- [Teal Treasure Inventory view](Shop_Concepts/treasure-inventory-teal.png): matching panel with a Silver owned-item grid.
- [Sage empty inventory view](Shop_Concepts/treasure-empty-sage.png): a lighter alternative for the no-items state.

## Delivery sequence

1. Build and review a static prefab layout for both views, including empty and populated inventory states.
2. Implement outer-panel and view state, then separate category/scroll state and owned-item refresh.
3. Connect localization, motion, analytics/tutorial checks, and verify the acceptance flows in Unity Play mode and on a phone-sized build.

This document is the design plan. No prefab, scene, or gameplay behavior is changed by it.
