# Jannah Garden: beauty and performance plan

Written 2026-12-27 from a read-only audit of the main garden scene, the mobile render settings and
player-height captures. Nothing in the project has been changed yet. No phone was connected, so
there are no device FPS numbers yet: step 1 gets them.

## The idea

Compute the beauty ahead of time, and let each phone draw only what it can afford. The sun never
moves in this game, so most light, shade and glow can be baked into textures. That can look better
than today and cost less.

"1,000 times" can't be measured, so the plan is held to these targets instead:

| Phone class | Target |
|---|---|
| Low (2-3 GB RAM) | Locked 30 FPS, no drops below 27 |
| Medium (4 GB) | Steady 45-60 FPS |
| High and Ultra | Steady 60 FPS, clearly better looking than today |
| All | No out-of-memory crash, no slowdown after 15 minutes of play |

Beauty is judged on the same 8 camera spots, before and after, approved by you.

## What the audit found

| Finding | Why it matters |
|---|---|
| The top quality tier equals the current mobile settings (75% resolution, low LOD). Tiers only go down. | Flagship phones never look better than mid-range ones. |
| The start tier uses only RAM and core count. | A phone with plenty of RAM and a weak GPU starts too high and stutters. |
| Stepping up needs GPU timing, and Android ships on OpenGL ES only, where some phones may not report it. | Those phones could stay stuck at low quality. To be checked on a device. |
| Post-processing is off on the main camera. | The colour grading set up in the scene is never seen. |
| Fog is off, and the optimizer adjusts fog only if it is on. | No depth or haze, and nothing hides objects popping out at a distance. |
| No baked lighting; 494 objects may cast real-time shadows; the Lowest tier has no shadows at all. | Costly on good phones, flat on weak ones. |
| *Corrected 2026-12-27:* the grey, blocky sky and dark shards appear only in the editor outside Play Mode. In the game the sky was a clean but cold blue. | Cold sky, blue-grey marble, dark blotchy ground and no landmark made it feel ordinary, not heavenly. |
| Ground is dark, flat green; plaza colours are fully saturated beside grey stone. | Nothing guides the eye and nothing feels precious. |
| 113 textures on scene objects, about 696 MB as loaded in the editor (phone builds compress them). The staircase alone uses several 2048 maps. | Likely easy memory savings on 2-3 GB phones. |
| 75 particle systems, 169 animators, 23 point lights, many see-through cloud layers. | Overlapping transparency is usually the main GPU cost on phones. |

I also tested a warm colour grade on a temporary camera. It softened the sky but made the garden
look washed out. So grading is a finishing touch: the real gain has to come from the sky, light,
ground and materials.

Already good, and kept: instanced scenery, tree impostors, distance culling, the lake shader, fish,
butterflies, and the frame-rate controller that this plan extends.

## Art direction: what makes it feel like Jannah

"Inspired by" the descriptions in the Quran, never claiming to show the real Jannah. Someone with
Islamic knowledge should review the list before it is built.

| Description | In the garden |
|---|---|
| No scorching sun or bitter cold (76:13) | Soft golden-pearl light from the whole sky, no harsh glare |
| Gardens beneath which rivers flow; gushing springs (55:66) | Streams linking the lake, stairs and plaza; small springs |
| Extended shade (56:30) | One giant glowing tree as the landmark seen from everywhere |
| Fruit hanging low (76:14) | Fruit trees with reachable, gently swaying fruit |
| Rivers of water, milk and honey (47:15) | Pearl-white and amber streams in special areas |
| Pavilions, green cushions, fine carpets (55:72-76) | Pearl pavilions, and seating in existing majlis style |
| Gold, silver, pearl and musk (hadith) | Gold inlay, pearl domes, warm pale paths |

No angels, no people of Jannah, no faces.

Palette: pearl, soft gold, emerald and turquoise, with blossom pink as the accent. Strong colours
stay for flowers and rewards.

## Automatic graphics levels

Players can't change this. Settings shows one read-only line, such as "Graphics: High (automatic)".

| | Lowest | Low | Medium | High | Ultra (new) |
|---|---|---|---|---|---|
| Resolution | 55% | 65% | 75% | 85% | 100% |
| FPS target | 30 | 30 | 60 | 60 | 60 |
| Shadows | baked only | baked only | baked + near player | baked + 25 m | baked + 40 m, soft |
| Grass and flowers | near, sparse | near | medium | dense | densest |
| Water | flat colour + sparkle | ripples | + shoreline foam | + see-through bed | + reflections |
| Glow | painted halos | painted halos | painted halos | bloom | bloom + HDR |
| Wildlife | few | some | more | full | full |

These are starting values, to be tuned on phones. How a level is chosen:

1. First launch: GPU model, RAM and screen resolution give a starting level.
2. During play: measured frame rate moves it down quickly and up slowly.
3. Heat: a phone that slows down as it warms steps down before it stutters.
4. The result is remembered. Changes happen during loading or a fade where possible.

## The steps

**1. Measure.** Development build, one fixed 3-minute walking route, FPS, memory and heat recorded.
Needs the Pixel 6 plus one real 2-3 GB phone. Done when we have a baseline and know whether
each phone is limited by GPU, CPU or memory.

**2. Automatic graphics levels.** Extend `AdaptivePerformanceController` to the five levels above,
with GPU detection, a real Ultra level and the read-only line. Done when each phone picks a sensible
level by itself and flagships look sharper.

   *Status 2026-12-27: built and tested in the editor, not yet on a phone. Low keeps a 12 m real-time
   shadow until step 4 bakes sun shade. Water, glow, wildlife and soft shadows join the levels in
   steps 3-8. Exact values are in `AdaptivePerformanceController.LevelSettings`.*

**3. One perfect view.** Rebuild only the plaza view as the quality sample: sky, light, ground, one
stream, the giant tree. You approve before it spreads. Done when you like it and it is no slower
than today on the same phone.

**4. Free up performance.** Worst cost first, as step 1 ranks them. Expected:
- Bake sun shade and ambient shadow for ground and fixed scenery; cut real-time shadow casters.
- Shrink and combine oversized textures; drop maps nobody can see.
- Cut overlapping clouds, particles and leaf cards; merge distant clouds into the sky image.
- Pause animators, particles and lights that are off screen or in other zones.
- Compare Vulkan with OpenGL ES, and switch only if it wins without new crashes.

*Status 2026-12-27 (steps 1, 3 and 4), editor only, nothing run on a phone yet:*

- *Step 1: waiting for phones. The tool is ready: build `Tools > Build > Android APK (benchmark, development)`, start the
  app with the extra `jannah_benchmark`, open the garden. It measures every level and writes `garden_benchmark.csv`.*
- *Step 3: plaza view built (`Jannah/Look/Build Garden Look`, component `JannahLook`). See `Plaza_Before_After.png`.*
- *Step 4: grass and flowers were 65% of all draw calls. `TerrainDetailBatcher` draws the same plants merged:
  480 to 124 draw calls at the plaza on High. Next in line: the plaza model (37,600 triangles, no simpler far version).*

*Status 2026-12-27, look spread to the whole garden (editor only):*

- *The look is stored in the scene, so the editor shows it without Play. Tune it in the Lighting window, on the
  Directional Light (and Max Intensity on the Day Night Manager) and on the Glow volume.*
- *Overhead Dhikr zones are hidden in the editor while viewing from below (`Jannah/Look/Hide Overhead Zones From Below`).*
- *Paths, sand and stone repaired and warmed; 20 dead trees made leafy; rose, pearl and gold giant trees on the other sides.*
- *Draw calls on High: the view across the garden from beside the jungle went from 532 to 323. The old butterflies (13 cm,
  up to 20 m overhead, about 165 draw calls) became one flock of 128 low over the flowers (1 draw call), and fish more than
  30 m away are no longer drawn. Heaviest view found now: inside the jungle, 462, about 230 of it the trees and plants.*

**5. Sky and light everywhere.** New painted sky with calm layered clouds and a golden horizon;
matching haze; pearl and gold underside for floating islands. Re-bake tree impostors afterwards,
because the old light is baked into them.

**6. Ground, plants and buildings.** Brighter layered grass, flower drifts along paths, softer
leaf shading with light glowing through, gold and pearl trim on plaza and stairs.

**7. Water.** Streams, springs and a waterfall into the lake, reusing the existing water shaders.

**8. Life.** Wind moving across all plants together, bird flocks, more butterflies, drifting petals,
flowers that open and glow as the player passes, soft light after dhikr. Movement runs on the GPU,
so it costs little.

**9. Sound.** Water, birds and leaves that change by place and sit quietly under dhikr and recitation.

**10. Final check.** Repeat step 1 on every phone, plus iPhone, the Outer Garden, both Dhikr zones
and a garden full of placed items. Release to a small share of players first.

## Rules for every step

- Measure before and after on the same phone. If a step breaks a target, it is fixed or cut.
- No effect may need the depth texture; the mobile renderer has it off on purpose.
- Each step is its own commit, so it can be undone alone.
- Saved gardens, placed items, minimap, shop icons and photo mode keep working.
- App size may grow by at most 30 MB in total.

## Needed from you

- A real low-end Android phone (2-3 GB RAM) for steps 1, 4 and 10.
- Approval of the sample view in step 3.
- Someone to review the art direction list for Islamic accuracy.
