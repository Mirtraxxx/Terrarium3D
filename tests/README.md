# Headless tests

Compiles the mod's sources into a console program against the installed tModLoader
(read only) and runs them on a synthetic world. No game, window or GraphicsDevice.

From the mod folder (Git Bash; in PowerShell use `& "$env:USERPROFILE\.dotnet\dotnet"`):

    "$USERPROFILE/.dotnet/dotnet" run -c Release --project tests -p:BuildMod=false
    "$USERPROFILE/.dotnet/dotnet" run -c Release --project tests -p:BuildMod=false -- match edit-log

The whole suite: `bash tests/suite.sh`, each check in its own process, about five minutes.

Arguments are check names (`bench` runs all benchmarks). Exit code: 0 pass,
1 failure, 2 unknown name. `TEST_TRACE=1` prints stack traces. Another tModLoader
install: `-p:tML=<folder>\`.

| check | proves |
| --- | --- |
| avatar-facing | Chase directions, yaw wraparound and facing hysteresis |
| avatar-plane | Third-person sprite plane at 45, 60, 80 degrees and the set limit: shown width, no snap, no flip-flop round an orbit |
| avatar-walk | Equal X, Z and diagonal cadence, standing, apex, landing and riding |
| avatar-wings | Simulated wing frames, fuel preservation and continuously animated wings |
| avatar-items | Swing phases, torch hold, ranged aim, hidden items, drill and swaps |
| avatar-restore | Player fields, menu and mount shader restored after a forced draw failure |
| avatar-anchor | Foot placement, pixel scale, single mount seat offset and sloped cart |
| mount-by-track | the mount key with a minecart track nearby, with and without a mount equipped: far off in depth the player is never pulled to the cart, next to the track the cart is boarded |
| minecart-vanilla | Wooden, Standard, Digging Molecart and SuperCart match vanilla speed, acceleration, defense and special effects (Hellcart lava immunity, Fish Cart water speed); Space jumps staying in the cart and R leaves; booster, bumper, bouncy bumper, pressure-plate and junction tracks work |
| match, match-config | `FillVoxels`, `TryGetTileType`, `TryGetPlatformType`, `IsSolid`, `GetPropZ` equal `RefWorld3D.cs` |
| match-edits | the same after mining, placing, props, craters, external edits, save/load |
| edit-log | craters and single edits are one `TryGetEditsSince` region; every changed voxel is within it plus the `Influence` constants; `Reset` returns false |
| packaging | `build.txt` keeps `tests/` out of the mod |
| bench-fill, bench-crater | ms, reference and current |
| mining-swell | a block hit by a pickaxe swells to 1.2 and back in 10 ticks, from a fifth broken on and only with the game's setting on; six closed faces with the pictures its chunk draws |
| mesh-torches | a torch off the middle layer lights the blocks around it whether the mesh was built with the player beside it or far away |
| mesh-backdrop | the cave background picture is only ever on the glass, never inside a cave |
| biome-bg | new defaults (TerracedBiomeRidges + ReliefRock), spatial biome blending, CaveLight3D fog tint-only (preserving old Today black fog), ReliefRock staying dark in unlit caves, responding to ambient & 3D torch light, and sculpting strictly outside [0, Depth] |
| biome-bg-ocean | ocean background stays Ocean past world-edge filler tiles, anchors flat at sea level instead of sloping seabed, keeps the horizon low instead of tall blue mountains, extends a flat sea sheet to the horizon, and fades smoothly into neighbouring Forest layers without a hard vertical edge |
| mesh-faces | every open block face near the crimson chasm is meshed exactly once at every depth (no holes in cave walls) |
| mesh-bomb | a crater shows in the same frame, rebuilds only chunks around it, and ends equal to a fresh build |
| mesh-stations | a crafting station off HomeZ is drawn over its whole footprint with the frames vanilla gives it; one without a record stays 1x1 |
| dungeon-entrance | Depth-adaptive mirrored keeps (60?120), natural edge margins, six pillar rows, unsafe-wall pillar strips, unobstructed sky, stairs, shaft, center slices, bulk queries and persisted edits in all three brick colors |
| old-man | all 40 Old Man identities stand on clear ground in both the original and colonnade fixtures, is back there when the player returns, and leaves after the curse |
| town-defense | Town NPCs shoot, throw, melee, heal (Nurse) and cast Dryad's Blessing at enemies and allies near them in depth, with vanilla's damage and cooldowns, while staying calm when spoken to |
| king-slime | King Slime over terraced ground: never inside terrain, vanilla's leaps, sizes, slimes, teleport and despawn; the Eye still attacks and leaves at day |
| skeletron | vanilla's 2D Skeletron fight against the 3D one with the player off HomeZ: summon from the Old Man, hover, spin, both hands' slams and swipes, Expert skulls, contact only at the right depth, the three 3D weapons, hands dying, death with `downedBoss3`, dawn, player death, Dungeon Guardian |
| eater-of-worlds | vanilla's 2D Eater of Worlds against the 3D one: the same path to 0.1 px when both share a layer; off HomeZ the head hunts through depth, segments keep vanilla's spacing, cuts make the same worms, only the last segment gives `downedBoss2` and loot; turning back past the first and last layer, digging on its own layers, contact depth, Expert spit, leaving, 2D/3D mid-fight; its joints overlap and its back does not flip as it turns |
| queen-bee | each of Queen Bee's states started alike in vanilla 2D and in 3D (Normal, Expert by life, enraged): charges per round, speeds, braking, bees, stingers, damage, along X, depth and slants; a dodged charge stays straight and ends, also with the player at either end of the depth; bees and stingers cross layers but not walls, a hive bee without her chases and hurts; contact by depth, arrival, 2D/3D switch in a charge, leaving, kill and loot, and a sprite whole and facing right from every camera |
| brain-of-cthulhu | vanilla's 2D Brain of Cthulhu fight against the 3D one with the player off HomeZ: Creepers around him in depth and charging from every side, invulnerable drift, teleports all around in X and Z, fades, the open phase, Expert, contact only at the right depth, the three 3D weapons, vanilla's knockback, loot and `downedBoss2`, a 2D/3D switch mid-fight, player death and leaving the Crimson; the sprites' vertices from any side and Expert's three false copies |
| deerclops | vanilla's 2D Deerclops against the 3D one, Normal and Expert, met along X, depth and slants: the same states on the same ticks, distance, height, spikes, rubble, shadow hands and damage; its distance rules in 3D, attacks that keep their line when sidestepped, spikes, rubble, body and claws hurting only at their depth, hands from every side, ground off the 2D map's layer, walking and teleporting home, vanishing, a 2D/3D switch, the three 3D weapons, loot and `downedDeerclops`, and its sprites' vertices from any camera |
| mech-bosses | vanilla's 2D Twins and Skeletron Prime against the 3D ones, met from the front, the side and behind: the same phases, timing, shots and damage; charges keep the line they started on when sidestepped, the arms swing round the head and strike at the player's depth, leaving by day, turning at the first and last layer, a 2D/3D switch |
| destroyer | vanilla's 2D Destroyer against the 3D one: the same path when both share a layer, off HomeZ the head hunts through depth, every segment's lasers aimed in 3D, probes let go at their segment's depth, leaving, all of it dying at once, a 2D/3D switch |
| wall-of-flesh | vanilla's 2D Wall of Flesh against the 3D one: the same speed, eyes, lasers and Hungry in X/Y, while it reaches the player at any depth; contact, the tongue, leeches, leaving, death, a 2D/3D switch, the blocks of its flesh, and the bodies of its mouth and eyes |
| duke-fishron | vanilla's 2D Duke Fishron against the 3D one: the same phases, dashes, bubbles, sharks, tornadoes and damage from any side; charges and the bubble loop keep the plane they were aimed in |
| queen-slime | vanilla's 2D Queen Slime against the 3D one: the same leaps, slams, gel, slimes, flight and damage from any side |
| lunatic-cultist | vanilla's 2D Cultist against the 3D one: the same spells on the same ticks, his likenesses, the ritual, the dragon and what he conjures aimed in depth |
| plantera | vanilla's 2D Plantera against the 3D one: the same phases, speed, seeds and damage; hooks holding on around her in 3D, vines and spores |
| golem | vanilla's 2D Golem against the 3D one, in its temple and out of it, with and without its head: the same leaps, shots and damage; the head and fists stay on the body whichever way it faces, fists reach the player and return, the free head's two beams leave two eyes |
| empress | vanilla's 2D Empress of Light against the 3D one, both phases, Normal and Expert: the same attacks, counts and damage; lances from all around aimed at where the player will be, walls of them along the player's run, the sun dance following the player's plane |
| moon-lord | vanilla's 2D Moon Lord against the 3D one: every part changes attack on the same ticks and shoots as much for as much; it stands off from the player at any depth, whole and inside the world, and follows; bolts, spheres, eyes, tongue and rays aimed in depth, the leeches heal it, loose eyes hunt, the core opens and dies |
| boss-bodies | the shapes that make blocks of a boss sprite (`Enemy3D.Sculptures.cs`): every one closed and colored from its own frame, a mouth hollow with jaws all around, larger blocks for the largest; placing, mirroring and turning them all the way round, and fading what is close to the camera |
| boss-blocks | the bosses with parts that move (Skeletron): every part closed, eye sockets in front only, the jaw opens, the fingers close, a sprite of another size keeps the old body, a part pointed any way is neither bent nor mirrored |
| boss-switch | King Slime, the Eye, Skeletron and Queen Bee going to 2D keep their distance from the player instead of landing on them, never into a wall, and come back to 3D where 2D left them |
| open-door | opening a door clears only the doorway; the walls beside it in depth stay, whichever way it swings |
| mod-windows | an open, sliding-in or expanded-hotbar Cheat Sheet window counts as UI, so the mouse is released; a closed, closing, collapsed or deselected one does not, and standard 2D mode leaves every interface layer active with no `Terrarium3D: Scene` |
| mesh-palms | palms are drawn with vanilla's frames, lean and crown, scattered over the depth, and an axe fells them where they are drawn |
| tree-depth | every tile of a tree, palm, cactus, bamboo, cattail or vine shares one z across the sky row, chunk borders and slopes, and mining its footing redraws all of it |
| grass-tops | the top of every vanilla grass type, plain and painted, is drawn close to the blade colour of that type's own sheet (read from the installed game), whatever zone the player is in |
| grass-joins | faces of grass blocks that share an edge match along it, on walls, stairs and overhangs, in both joined styles, with one renderer switched between all three styles as the setting does |
| daylight-props | far from the 2D viewport, plants, trunks, furniture, sprites and walls in open air get the ground's daylight and Blood Moon tint; indoors and sealed caves stay dim |
| daylight-water | daylight dims and turns blue with water depth, on the bed, coral and sprites |
| cave-lighting | torch strength and cave brightness presets (old, default, strongest) stretch vanilla, natural, held and 3D torch light smoothly across all three axes, tint and push cave fog, apply live without reloading, keep blocks/walls/props/enemies/items/water/hands in agreement, and leave surface daylight untouched |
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
| bench-torch | Walking and flying through caves carrying a torch, bare and with 30 placed torches around, reporting frame times and relight settle time |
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
| living-pass | a player gets past a Living Tree without mining and reaches its room's chest; HomeZ is the original map and the room is closed in depth |
| living-tree | trunk and canopy are finite and round (a mother tree's crown as deep as it is wide), the hollow is not a full-depth slab, HomeZ±4 shaft preserved; nothing but the mother tree sprouts off a crown and the entrance platform ends at the trunk |
| grapple | every vanilla hook item against the game's own 2D code (range, speeds, pull, hooks attached), then in 3D: aiming off HomeZ, pull without entering blocks, jump release, mined anchor, platforms and rails, mount and cart, death / teleport / 2D switch, key clash |
| rod-teleport | Rod of Discord and Rod of Harmony teleport to the 3D crosshair in depth, block solid/cramped spaces and pre-Plantera Lihzahrd Temple, and apply vanilla Chaos State and damage on Rod of Discord only |
| water-walking | off the middle layer, Water Walking Boots stand and walk on water and honey, not lava; Lava Waders on lava too; down drops through, and without boots the player sinks |
| liquid-flow | gravity liquid flow off HomeZ: bottom and side breaks, platforms, sky-lake drain, settled = 0 work, save/load |
| liquid-range | water at dx 120 / dy 80, 8-tile walk cached == full, pools 128 apart do not alias, cache tables are powers of two with headroom |
| waterfall | the middle layer's falls against vanilla's `WaterfallManager`, draw for draw, on a ledge and 60 random layouts; in depth a narrow body three layers deep with sides, landing on the floor or the pool's surface; no tile or liquid changes; follows placed, mined and drained blocks; a settled frame rebuilds and allocates nothing |
| rain-curtain | rain under rain clouds and snow under snow clouds on every layer they occupy, vanilla's length and fade, stopping at blocks and water and following both as they change; no tile changes |
| bench-waterfall | frame cost with nothing to draw and with two clouds and four waterfalls: first build, settled frames, an edit, allocations |
| ranged-mobs | real `NPC.UpdateNPC`: a Skeleton Archer, Necromancer, Hornet and Spiked Slime off HomeZ fire vanilla's projectile and hurt the player at vanilla damage (the archer at vanilla arrow speed, standing still), none hurts through a wall across the depth, a Goblin Sorcerer casts and teleports, a Zombie keeps 3D steering and 2D is vanilla |
| special-npcs | Martian Probe scans, flees and triggers Martian Madness (not from 30 layers away), plus Bound NPC rescue, Lost Girl, Truffle Worm, Medusa petrification, Lunar/Mothron transforms and Martian Officer's Force Bubble |
| worms-3d | Wyvern, Giant Worm, Digger, Bone Serpent and Crawltipede hunt the player in depth with segments following in 3D, vanilla spacing and depth-gated contact damage |
| fish-3d | Piranha, Shark, Goldfish and Blue Jellyfish fall and flop in dry air (including off HomeZ over a HomeZ-only pool) and swim only inside water on their own depth layer |
| shot-homing | at a player 20 layers deeper, the shots of a Nebula Soldier, Brain and Beast, a Stardust Jellyfish and a Ragged Caster home or launch into depth and hurt |
| shot-following | a Desert Djinn's curse and a dandelion seed drift after a player 6 layers deeper as they do after one 6 tiles to the side |
| depth-rules | against today's rules on three rocks: HomeZ ±1 identical, ore never above today and under 16x the 2D tiles, nothing opened next to liquid or through the glass, no more floating blocks, grass on every open jungle mud face, single queries equal to filled regions |
| depth-edits | dig from the middle into a deep cave, build a room off the middle with torch and chest, edit and flood the middle beside it, save and reload: only the edited voxels differ, and no load order changes that |
| surface-ore | a tile of ore in the lawn is a small vein in depth with grass beside it, not a line from glass to glass |
| cabin-walls | a buried cabin is closed in depth by its own wood everywhere: behind platforms, furniture and the holes vanilla leaves in its wall; a cave platform ends where its cave does |
| high-hill | a jungle hill as high as the sky islands is solid ground from glass to glass |
| cloud-walls | the walls inside a sky island's cloud are not drawn on the glass; one put up by hand is |
| depth-chests | the world's cave chests sit 6+ layers off the middle in a niche, can be walked to and right-clicked open on any of their tiles with their items; chests put down by someone stay on the middle, also after a reload |
| chest-3d | chests placed off HomeZ hold items, open on right-click, stay separate at the same (x, y) across layers, close when walking away in X/Y/Z, survive save/load without leaking into vanilla's save, and refuse mining while filled |
| interact-3d | Piggy Bank, Safe, Defender's Forge, Void Vault, and all right-click buff stations (Crystal Ball, Ammo Box, Bewitching Table, Sharpening Station, War Table, Slice of Cake) work on right-click at HomeZ and off HomeZ, stay open in range, close on walking away in Z, survive reload, and mine cleanly |
| npc-interact-3d | right-clicking Skeleton Merchant, all seven bound human NPCs, and the locked Elder Slime chest in 3D talks to or rescues them with vanilla rules (including Golden Key from inventory or Void Bag) while rejecting hostile NPCs |
| right-click-3d | 3D right-click routes through vanilla TileInteractionsUse and Return Portals: locked dungeon/shadow/biome chests need and use keys, dressers work on and off Home (storage and clothes), Lihzahrd Temple Door needs Temple Key, beds/signs/levers/switches/Lihzahrd Altar/Eternia Stand/clocks/modded TileLoader.RightClick work, plain blocks pass through to placement, and Return Portals carry Player3D back across depth |
| round-land | the user's hill with a cave, narrow holes, lake and house as round land: hills slope down in front and behind, holes and the lake end before the glass, the middle layers and the house do not change when switching; a chasm keeps its ebonstone to its own rim, a hill with a tunnel under it stays, and drawn land equals walked land; spread out, hills and holes lie from glass to glass with the 2D map on the layer that winds through them, where it is mined, built on and drawn; a Living Tree made by vanilla stands off the middle, closes the way from glass to glass but for one gate, and keeps its hollow; a shelf over a gap with pools on it is a round hill with a cave under it, and no water hangs in the air |
| depth-wide | against the single old width, on a big cavern with a pool, cabin and ore and on a low tunnel: caverns open to 54..70 (Larga) and 72..90 (Gigante) of 96 layers with pillars, rubble and uneven width, tunnels do not widen; HomeZ ±1, ore, glass and everything beside rooms or liquid identical, no more floating blocks; runs depth-rules, -edits and -chests on the other widths |
| depth-spread | vanilla's GERunner, random and grass spread and Convert: stripes go through every layer, later spread works outwards from the middle with a ragged front, purification cleans the depth, mined shafts leave no clean strip, placed evil blocks and mining stay on the middle, shape unchanged, save/load, old Hardmode saves catch up |
| walker-doors | a zombie opens a closed door during a blood moon and only knocks otherwise, and opens a tall gate the same way; a Guide opens it at night and shuts it behind them |
| ranged-doors | a Nailhead on vanilla's AI opens a door and a tall gate ahead of it; one 10 layers away, held at the same X, leaves it shut |
| door-3d | a door placed off HomeZ spans 3 tiles, blocks the player when closed, opens and closes on right-click (refusing to shut on the player), lets through and blocks door-opening enemies (Blood Moon zombie, Guide, Nailhead) on that layer, survives reload, and drops once when mined |
| anchored-attacks | a Clinger and a Giant Fungi Bulb on their anchor and both expert wall spiders attack and hurt a player 6 layers away without leaving their form, none through a wall across the depth (the plants’ player beyond their leash, since vanilla’s plants pass through tiles) |
| breath-3d | breath/wet follow 3D position: HomeZ water does not drain breath at HomeZ + 20, off-HomeZ bowl water does |
| first-person | danger arrows point the right way (also for a shot moving only in depth, and the hit from it), stay off the HUD and the control hints and obey their switch; field-of-view and jolt limits, aim kept; the liquid at the 3D eye without surface flicker; rain blocked by a roof; event light, a readable daytime storm and eclipse sky; storm cost and allocations |
| projectile-depth | real `Projectile.Update`: an NPC's aimed shot reaches a player 20 layers from HomeZ at vanilla speed, a shot on another layer does no damage, a wall that exists only off HomeZ blocks in Z and in X, a reused slot inherits nothing, no per-tick allocation in open air, sprite angle from front and back, 2D mode unchanged |
| rocket-launcher | Rocket Launcher with Rockets I–IV fired along -Z, diagonal and +X: real vanilla rocket moves along the 3D aim, explodes on a 3D wall, hurts an enemy at that depth and not one 12 layers deeper, uses one rocket, breaks 3D blocks only with block-breaking types and spares protected dungeon brick |
| weapon-no-waste | sweeps all vanilla weapons for ammo or mana used without firing, 2D-cursor aim, or errors, and checks that homing friendly shots (Chlorophyte Bullet, Snowman Cannon) home in depth |
| weapon-classes | verifies real 3D hits along -Z depth (and missing off-depth targets) for spears, boomerangs (with return), yoyos, flails, whips, channelled beams, guided magic, sentries, minions, projectile swords, bouncing spells and kept 3D specials |
| shot-ai-strike | a shot whose AI strikes mid-flight (Rainbow Crystal burst) hits at its real depth, with the enemy at its real place |
| audit-group2 | proves Group 2 fixes: Melee3D flasks/Magma Stone/Frost Armor/Beetle Might/attack speed/debuff gates, Spectre Hood/Mask and Nebula boosters in 3D (vanilla magic + Last Prism), Daedalus Stormbow archery/Endless Quiver/frostburn, explosive self-damage (Bomb/Dynamite + vanilla rockets, depth-gated), and right-click alt-fire in 3D |
| audit-group9 | proves Group 9 fixes: all 7 previously-stuck minions, 3 light pets and Chlorophyte Leaf Crystal follow the player in Z depth and aim child shots in depth; whips, sentry shots, Bug Net, Inferno Potion and GrabItems item pickups require 3D depth overlap and never hit/catch/grab 20 layers away |
| audit-group8 | proves Group 8 aimed-item fixes: Paintbrush, Red Wrench, Water Bucket, Staff of Regrowth, Clentaminator, Fishing Rod, Portal Gun, Ice Rod, and Rope Coil aim at the 3D crosshair target (including -X left and -Z depth) instead of the hidden 2D cursor |
| tool-pickaxe | pickaxe power gates (Lihzahrd, Dungeon Brick above and below ground, Hellstone, Hardmode ores, modded MinPick/MineResist) on HomeZ and off HomeZ, too-weak swings leave zero progress, pickSpeed/useTime/drill pace, tileBoost reach, swell progress and InstantMine |
| tool-axe-hammer | axe power and useTime on trees and cactus, hammer power on Shadow Orbs and walls (with CanPlayerSmashWall), Demon Altar Hardmode + >=80% hammer rule and half-HP backlash, and vanilla block sloping on the vanilla 2D layer rendered as half-blocks and wedges in 3D |
| tool-actuated | actuated blocks and platforms are non-solid in 3D for Player3D, Enemy3D and projectiles (vanilla 2D layer and off-layer), remain visible/targetable, and are drawn dimmed (~40% brightness) in chunk meshes |
| tool-falling-blocks | sand, silt, slush, ebonsand, crimsand, pearlsand and shell pile fall when support is mined or blown up off the vanilla 2D layer, land, stack, hurt players and mobs at matching depth, and settle with zero idle work or allocations |
| tool-seeds-extractinator | grass seeds and Staff/Axe of Regrowth convert only matching unactuated target blocks (never open air or wrong base) on Home and off-Home layers; Extractinator accepts silt, slush and desert fossil and drops vanilla loot |
| cave-height | new-world cave height pass: 2x and 3x raise ceilings in order, floors stay walkable, surface hills, ocean floor, underworld, dungeon brick, falling sand and tiny pockets stay untouched, Normal changes nothing, `WorldGen.genRand` is never touched, same seed repeats identically, and missing pass names never crash |
| two-worlds | two worlds created in a row without entering the first: the second keeps its own shape off the middle layer |
| hazards-3d | spikes, thorns, hot blocks, pressure plates, lava, honey, shimmer and drowning act strictly from the 3D cells the player body touches on every layer with vanilla damage, immunities and i-frames |
| area-buffs-3d | campfire, heart lantern, star in a bottle, sunflower, bast statue, banners and water candle count near the player in 3D depth on any layer without leaking 40 layers away, while biome detection stays intact |
| falls-3d | water, honey, Frog Leg / Amphibian Boots (`extraFall`), Featherfall, Djinn's Curse, Umbrella (with and without boots) and fall-negating blocks stop or slow falls as in vanilla |
| water-swim-3d | without Flippers or similar the player sinks instead of swimming up freely in deep water, with Flippers/Flipper Potion/Neptune's Shell/Inner Tube swimming/floating works, and jumping out at a pool edge stays possible |
| knockback-debuffs-3d | enemy hits push the player in X and Z with vanilla knockback (cancelled by Cobalt Shield), and Frozen, Webbed, Stoned, Confused, Slow, Cursed and Silenced restrict movement and attacks as in vanilla |
| velocity-sync-3d | real 3D speed synced to vanilla so Shroomite stealth, Shiny Stone, life regen and mana regen distinguish sprinting (X or Z) from standing still, without double movement, wrong leg animation, bogus fall damage or 2D run dust |
| dash-3d | Shield of Cthulhu bash and Solar Flare dash follow vanilla melee damage scaling, crits, 4-tick collision i-frames, Solar shield consumption, 3D explosion AoE without depth leaks, and Solar plough-through |
| wallclimb-gravity-3d | Climbing Claws slow-slide and fall reset on X walls, Tiger/Master Ninja Gear full cling and wall-jump on Z walls off HomeZ, and Gravitation Potion / Gravity Globe guarded against gravDir=-1 desync |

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

## Photo tour

`bash tests/tour/tour.sh out [place ...]` photographs every kind of place in a generated world, 2D beside 3D, into
`tests/shots/out`. Its light is an estimate with a floor, so judge shapes there, not darkness.
