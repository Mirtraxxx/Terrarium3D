# Headless tests

Compiles the mod's sources into a console program against the installed tModLoader
(read only) and runs them on a synthetic world. No game, window or GraphicsDevice.

From the mod folder (Git Bash; in PowerShell use `& "$env:USERPROFILE\.dotnet\dotnet"`):

    "$USERPROFILE/.dotnet/dotnet" run -c Release --project tests -p:BuildMod=false
    "$USERPROFILE/.dotnet/dotnet" run -c Release --project tests -p:BuildMod=false -- match edit-log

Arguments are check names (`bench` runs all benchmarks). Exit code: 0 pass,
1 failure, 2 unknown name. `TEST_TRACE=1` prints stack traces. Another tModLoader
install: `-p:tML=<folder>\`.

| check | proves |
| --- | --- |
| avatar-facing | Chase and diorama directions, yaw wraparound and facing hysteresis |
| avatar-walk | Equal X, Z and diagonal cadence, standing, apex, landing and riding |
| avatar-wings | Simulated wing frames, fuel preservation and continuously animated wings |
| avatar-items | Swing phases, torch hold, ranged aim, hidden items, drill and swaps |
| avatar-restore | Player fields, menu and mount shader restored after a forced draw failure |
| avatar-anchor | Foot placement, pixel scale, single mount seat offset and sloped cart |
| match, match-config | `FillVoxels`, `TryGetTileType`, `TryGetPlatformType`, `IsSolid`, `GetPropZ` equal `RefWorld3D.cs` |
| match-edits | the same after mining, placing, props, craters, external edits, save/load |
| edit-log | craters and single edits are one `TryGetEditsSince` region; every changed voxel is within it plus the `Influence` constants; `Reset` returns false |
| packaging | `build.txt` keeps `tests/` out of the mod |
| bench-fill, bench-crater | ms, reference and current |
| mesh-faces | every open block face near the crimson chasm is meshed exactly once at every depth (no holes in cave walls) |
| mesh-bomb | a crater shows in the same frame, rebuilds only chunks around it, and ends equal to a fresh build |
| mesh-stations | a crafting station off HomeZ is drawn over its whole footprint with the frames vanilla gives it; one without a record stays 1x1 |
| dungeon-entrance | Depth-adaptive mirrored keeps (60?120), natural edge margins, six pillar rows, unsafe-wall pillar strips, unobstructed sky, stairs, shaft, center slices, bulk queries and persisted edits in all three brick colors |
| old-man | all 40 Old Man identities stand on clear ground in both the original and colonnade fixtures, is back there when the player returns, and leaves after the curse |
| king-slime | King Slime over terraced ground: never inside terrain, vanilla's leaps, sizes, slimes, teleport and despawn; the Eye still attacks and leaves at day |
| skeletron | vanilla's 2D Skeletron fight against the 3D one with the player off HomeZ: summon from the Old Man, hover, spin, both hands' slams and swipes, Expert skulls, contact only at the right depth, the three 3D weapons, hands dying, death with `downedBoss3`, dawn, player death, Dungeon Guardian |
| open-door | opening a door clears only the doorway; the walls beside it in depth stay, whichever way it swings |
| mod-windows | an open, sliding-in or expanded-hotbar Cheat Sheet window counts as UI, so the mouse is released; a closed, closing, collapsed or deselected one does not, and standard 2D mode leaves every interface layer active with no `Terrarium3D: Scene` |
| mesh-palms | palms are drawn with vanilla's frames, lean and crown, scattered over the depth, and an axe fells them where they are drawn |
| tree-depth | every tile of a tree, palm, cactus, bamboo, cattail or vine shares one z across the sky row, chunk borders and slopes, and mining its footing redraws all of it |
| grass-tops | the top of every vanilla grass type, plain and painted, is drawn close to the blade colour of that type's own sheet (read from the installed game), whatever zone the player is in |
| daylight-props | far from the 2D viewport, plants, trunks, furniture, sprites and walls in open air get the ground's daylight and Blood Moon tint; indoors and sealed caves stay dim |
| daylight-water | daylight dims and turns blue with water depth, on the bed, coral and sprites |
| mesh-trees | no tree type gets untextured geometry near it: crowns and branches come from vanilla's own sheets |
| horizon-bounds | Clipped page vertices and indices at both world ends for depths 18, 60, 96 and 120, underground scheduling, and daylight in the chunk meshes: open ground, under a sky island, cliff faces and a few blocks deep, none indoors or in caves below the surface, refreshed by edits across a chunk border |
| horizon-seam | Committed and retained chunks, missing and replacing jobs, all 16 chunk offsets and eight liquid offsets, shared 4/8 grid edge |
| horizon-ocean | Fractional lake and ocean levels, exposed water runs and dry sandbars |
| horizon-island, horizon-dungeon | Cloud underside, air gap, house, lake, vertical coverage and dungeon parapet height and color |
| horizon-overlap | Coarse and detailed geometry never share a 16x32 chunk cell and no cell is left with neither: dungeon with a deep shaft from four viewpoints, sky islands from four heights, a house and a deep pit seen from beside it and from high above, settled and while chunks stream in |
| horizon-lake | every water surface has exactly one owner, coarse strip or liquid window, wherever the window's top and bottom edges fall across a sky lake and the ocean |
| horizon-grass | the distant horizon's colour matches the near grass top of every vanilla grass type, plain and painted (step of at most 4 RGB units) |
| horizon-cache | Warm allocations, edit locality, stale job rejection after teleport, depth change and disposal |
| bench-horizon | Main-thread scheduler slices for cold fill, entry, teleport and edits. Reports median, p95, p99, worst, cached vertices and triangles. Excludes background time, sleep and GPU work. |
| bench-walk | Paired 280-frame wide-world walk with the horizon disabled and enabled, followed by surface and cave walks and bombs |
| hell | Hell is a vast volcanic cavern open at HomeZ ± 40 and sealed at the z edges, ruined towers stand alone (interior ± 10, shell ± 11), lava spans the depth, and HomeZ matches vanilla |
| sky-islands | round sky islands: watertight bowl water, HomeZ fidelity, house pavilion (DiscWall ± 6 and door jambs ± 2..6 all Sunplate, zero Stone), dig/save-load stability, z-aware swimming |
| ocean | Ocean seabed varies in 3D relief at shoreline and deep floor, deep water stays open across the depth, HomeZ +/- 1 matches vanilla, no underwater air pockets, liquid cached == full, inland pools untouched |
| prop-spread | every passive decoration type, and trees, scatter across [12..83] at Depth 96, attached and clear of rock; interactive tiles stay on HomeZ; Ref == World; cattails, lily pads, bamboo, seaweed, underwater plants, sea oats and oasis plants do too, in their water or on their sand |
| prop-multi | neighbouring plants, piles, pebbles, sunflowers and vines get their own z while the tiles of one object (by its frames) share it |
| stalagmite | standing stalagmites scatter on the floor and hanging stalactites from the ceiling, by their frame |
| jungle-water | no generated voxel hangs over water, inland pools are closed at z = 0 and Depth-1 and open between, Ref == World; rim hills step down to water and cave mouths, with no bare mud where none stands |
| living-buried | underground LivingWood and buried roots and root rooms leave no voids around them |
| living-cost | `FillVoxels` under a wide crown costs about the same as under a narrow one |
| living-edits | an edit changes living voxels only within the `Influence` constants |
| living-tree | LivingWood/LivingMahogany trunk and LeafBlock/LivingMahoganyLeaves canopy are rounded (thin edges, thick centre), the hollow is not a full-depth slab, HomeZ±4 shaft preserved; nothing sprouts off a crown and the entrance platform ends at the trunk |
| grapple | every vanilla hook item against the game's own 2D code (range, speeds, pull, hooks attached), then in 3D: aiming off HomeZ, pull without entering blocks, jump release, mined anchor, platforms and rails, mount and cart, death / teleport / 2D switch, key clash |
| liquid-flow | gravity liquid flow off HomeZ: bottom and side breaks, platforms, sky-lake drain, settled = 0 work, save/load |
| liquid-range | water at dx 120 / dy 80, 8-tile walk cached == full, pools 128 apart do not alias, cache tables are powers of two with headroom |
| ranged-mobs | real `NPC.UpdateNPC`: a Skeleton Archer, Necromancer, Hornet and Spiked Slime off HomeZ fire vanilla's projectile and hurt the player at vanilla damage (the archer at vanilla arrow speed, standing still), none hurts through a wall across the depth, a Goblin Sorcerer casts and teleports, a Zombie keeps 3D steering and 2D is vanilla |
| shot-homing | at a player 20 layers deeper, the shots of a Nebula Soldier, Brain and Beast, a Stardust Jellyfish and a Ragged Caster home or launch into depth and hurt |
| shot-following | a Desert Djinn's curse and a dandelion seed drift after a player 6 layers deeper as they do after one 6 tiles to the side |
| depth-rules | against today's rules on three rocks: HomeZ ±1 identical, ore never above today and under 16x the 2D tiles, nothing opened next to liquid or through the glass, no more floating blocks, grass on every open jungle mud face, single queries equal to filled regions |
| depth-edits | dig from the middle into a deep cave, build a room off the middle with torch and chest, edit and flood the middle beside it, save and reload: only the edited voxels differ, and no load order changes that |
| depth-chests | the world's cave chests sit 6+ layers off the middle in a niche, can be walked to and right-clicked open on any of their tiles with their items; chests put down by someone stay on the middle, also after a reload |
| walker-doors | a zombie opens a closed door during a blood moon and only knocks otherwise, and opens a tall gate the same way; a Guide opens it at night and shuts it behind them |
| ranged-doors | a Nailhead on vanilla's AI opens a door and a tall gate ahead of it; one 10 layers away, held at the same X, leaves it shut |
| anchored-attacks | a Clinger and a Giant Fungi Bulb on their anchor and both expert wall spiders attack and hurt a player 6 layers away without leaving their form, none through a wall across the depth (the plants’ player beyond their leash, since vanilla’s plants pass through tiles) |
| breath-3d | breath/wet follow 3D position: HomeZ water does not drain breath at HomeZ + 20, off-HomeZ bowl water does |
| first-person | danger arrows point the right way (also for a shot moving only in depth, and the hit from it), stay off the HUD and the control hints and obey their switch; field-of-view and jolt limits, aim kept; the liquid at the 3D eye without surface flicker; rain blocked by a roof; event light, a readable daytime storm and eclipse sky; storm cost and allocations |
| projectile-depth | real `Projectile.Update`: an NPC's aimed shot reaches a player 20 layers from HomeZ at vanilla speed, a shot on another layer does no damage, a wall that exists only off HomeZ blocks in Z and in X, a reused slot inherits nothing, no per-tick allocation in open air, sprite angle from front and back, 2D mode unchanged |

`RefWorld3D.cs` is frozen. Replace it only when the voxel rules are meant to change.

## Adding a check

Write a method in `Checks.cs` that throws on failure and list it in `Checks.All`.

## Reusing the world

`SyntheticWorld.Build()` initialises Terraria and recreates `Main.tile` (call it
again to undo edits; then `World3D.Reset()`). `SyntheticWorld.Areas` names the
regions; `Set`, `Clear`, `Wall`, `Fill`, `Room`, `Pool` change the world.

## Not covered

- Anything drawing or reading a GraphicsDevice: mesh upload, textures, shaders, VFX, HUD.
- `WorldGen.KillTile` / `PlaceTile` are stubs (`Headless.cs`): no neighbour
  collapse, multi-tile removal, framing on placement, item drops or dust.
- Lighting (`AddLight` / `GetColor` throw and are swallowed), sound, liquid flow.
- Real world generation, multiplayer, in-game frame time.
