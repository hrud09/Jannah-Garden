# Jannah Garden: terrain and road redesign plan

Written 2026-12-27 from a read-only survey of the open scene. Nothing in the scene has been changed.
Proposed layout: `Terrain_Redesign_Concept.png` (hand-placed sketch over the real map; faded lines are today's roads).

## What the survey found

| Finding | Effect |
|---|---|
| Terrain height range is set to 600 m, but the land uses only 19.8 m. | Heights can only move in steps of about 1.8 cm. This probably adds to the rough, jagged ground. |
| Outer roads run to x 15, x 180 and z 186. The invisible walls are at x 22.9 to 178 and z 20.9 to 175.4. | Players see roads they can't reach. |
| 16% of road surface is steeper than 15 degrees, 5% steeper than 25. | Roads tilt and climb over bumps instead of cutting through them. |
| The south lakeshore reaches 72 degrees. | Black, stretched cliffs, right in the view from the docks. |
| The lake path stops in the grass near the east dock. | No walk around the lake, the garden's best feature. |
| The Public Space has four staircases. The east one has no road, and the north-east road meets a corner. | The main landmark feels dropped in, not planned. |
| None of the three majlis tents has its own path. | They feel scattered. |
| About 9% of open ground is too steep to build on (over 30 degrees). | Wasted garden space. |
| The western rim drops to zero height in places. | Holes and dark edges at the border. |

## Three things that must not break

1. **Areas come from road paint.** The 11 unlockable areas are whatever the dirt roads enclose. Moving a road
   moves an area border. So the same roads join the same junctions, and every area keeps its id. The bake
   recognises an area only if its centre moves less than 12 m; the target here is under 8 m.
2. **Saved items store their height.** If the ground changes, players' houses and hand-laid paving would
   float or sink. A one-time height correction is needed on load.
3. **Item limits come from area size.** Areas that shrink would allow fewer items. Today's limits get
   written in as fixed numbers first.

## The design

The lake is the heart, the Public Space is the crown, the jungle is the mystery, and the rim hides the edge.

- **Land:** one broad, calm bowl facing the lake. Gentle terraces for building, low hills between areas so
  each one is revealed as you walk, and a continuous rim outside the walls.
- **Roads by importance:** a 5 m stone promenade from the Public Space to the lake, a 4 m ring around the
  lake, 3 m garden roads, 2 m majlis paths.
- **Curves with a reason:** each bend aims at a landmark: dome, waterfall, a tent or a giant tree.
- **Road shape:** level from side to side, soft shoulders, 12 degrees at most along the walk.

| Place | Treatment |
|---|---|
| Lake | Gentle beaches on the north and west, low rocky bank on the south instead of black cliffs, sand over the whole visible bed. Water level stays at 3.94. |
| Lake stairs | Ground meets the top step, with a short stone landing joined to the ring. |
| Waterfall | A shaped stream bed into the lake, with a stone crossing where the ring passes. |
| Public Space | Soft terrace around the base, a level landing at all four stairs, a road to each. The building does not move. |
| Majlis tents | Level pad about 8 m wide, lake view kept open, own path. Tents do not move. |
| Jungle | Rolling floor and mossy earth near the trees. Roads stay within about 2 m of today's gaps, so no trees need to go. |

The lake's south crossing is painted as stone, not dirt, so it does not split Area 4 in two.

## How it will be built

A new editor tool, `Jannah/Environment/Rebuild Garden Terrain`, builds the ground from a settings asset
holding road curves, level pads and hill shapes. No hand painting: to move a road, move its points and run it
again. It always starts from the same source, so results don't pile up.

It writes a **new terrain file** and leaves today's untouched. That gives instant rollback, and Zaman's scene,
which shares today's file, does not change.

## Steps

**1. Safety.** Commit the current uncommitted garden-look work. Save the old heights, item limits and
reference pictures. *Done when the old garden can be restored in one step.*

**2. Land shape.** Build the tool and shape the land in plain grey: bowl, terraces, rim, lake banks, pads.
Set the height range to 40 m, which makes height steps about 15 times finer. *You approve the shape here,
before any paint.*

**3. Roads.** Cut the roads into the land and paint them. Teach the auto-walk that stone counts as road.
*Done when every road is inside the walls, under 12 degrees, and auto-walk reaches all areas and tents.*

**4. Ground paint and plants.** Slope and distance rules for grass, earth, sand and stone; still four
textures, so still one drawing pass. Regrow grass and flowers: denser along roads, clear on roads and pads.

**5. Re-seat everything.** Trees, rocks, lanterns, animals, fish limits, stair ramps, orb and treasure points.
Then rebuild the instanced foliage, tree impostors, area map, shop road tiles and minimap, and re-run
"Turn Dead Trees Green", which the foliage rebuild undoes.

**6. Protect saved gardens.** On load, move each item and paving stone by the difference between old and new
ground. Only items still sitting at the old height are moved, so it is safe to run twice or across devices.
*Tested on a full garden saved before the change.*

**7. Speed and final check.** Compare before and after on the same views, then on a phone.

## Targets

| | Today | Target |
|---|---|---|
| Road steeper than 15 degrees | 16% | 0% |
| Open ground too steep to build on | 8.8% | under 3% |
| Roads outside the walls | north, west, east | none, except the north stair landing in its notch |
| Terrain textures | 4 | 4 |
| Terrain triangles and draw calls, same views | measured in step 1 | equal or lower |
| Areas with their id kept | 11 | 11 |

## Known side effects

- Paving stones that players laid by hand stay where they are, so some will sit beside the new road.
- Shop road sections stay owned, but their tiles follow the new roads.
- A few saved items may end up on a new road. They stay, and players can move them.
- Areas 2, 8 and 10 look smaller on the map, mostly from ground behind the walls that nobody could reach.
