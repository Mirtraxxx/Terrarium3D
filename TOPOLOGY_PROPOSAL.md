# Terrarium3D — Cohesive 3D World Topology Proposal

> **Scope & Status:** Based on full inspection of all 7 user-provided screenshots and a complete codebase audit ([World3D.cs](file:///D:/Documentos/My%20Games/Terraria/tModLoader/ModSources/Terrarium3D/World3D.cs), [Renderer3D.cs](file:///D:/Documentos/My%20Games/Terraria/tModLoader/ModSources/Terrarium3D/Renderer3D.cs), [Liquid3D.cs](file:///D:/Documentos/My%20Games/Terraria/tModLoader/ModSources/Terrarium3D/Liquid3D.cs), [TerrariumSystem.cs](file:///D:/Documentos/My%20Games/Terraria/tModLoader/ModSources/Terrarium3D/TerrariumSystem.cs), [Enemy3D.cs](file:///D:/Documentos/My%20Games/Terraria/tModLoader/ModSources/Terrarium3D/Enemy3D.cs)).
> **Live Session Note:** tModLoader is currently running (`Defecation_of_Hope`), and `Terrarium3D_shots/` is empty, so no automated `DebugCapture` tour pass was run. Once you exit tModLoader, we can run a quick automated tour capture for Underground Cabins, Water Pools, Natural Caves, Dungeon, and Biome Edges.

---

## 1. Visual & Codebase Diagnosis (Why Structures Feel Disconnected)

| Phenomenon Observed | Screenshot Evidence | Root Cause in Code |
|---|---|---|
| **Walk around Living Trees & walk straight into sealed chest rooms** | [Side-entry chest room](file:///C:/Users/Mirtrax/.t3/userdata/attachments/066385c7-1b4c-4c5e-8806-15fff04d1585-fdf68fd4-438e-4eb2-8faa-ce45f28c5fc6.png), [2D sealed](file:///C:/Users/Mirtrax/.t3/userdata/attachments/066385c7-1b4c-4c5e-8806-15fff04d1585-cc0208f1-d76f-4e66-8f3b-e5970635fd4b.png), [3D bypass](file:///C:/Users/Mirtrax/.t3/userdata/attachments/066385c7-1b4c-4c5e-8806-15fff04d1585-cbd36f1a-f672-4550-b15c-33c65dc7655f.png), [2D trapped](file:///C:/Users/Mirtrax/.t3/userdata/attachments/066385c7-1b4c-4c5e-8806-15fff04d1585-18d69f7c-af81-41ff-8734-49842bf99efc.png) | [World3D.cs:116-121](file:///D:/Documentos/My%20Games/Terraria/tModLoader/ModSources/Terrarium3D/World3D.cs#L116-L121) discards all `LivingWood`, `LeafBlock`, `LivingMahogany`, and `LivingMahoganyLeaves` beyond `\|z - HomeZ\| > 2` (a 5-block center slab inside an 18-block corridor). |
| **Underground Living Tree halls feel like 5-block floating catwalks** | [2D tunnel](file:///C:/Users/Mirtrax/.t3/userdata/attachments/066385c7-1b4c-4c5e-8806-15fff04d1585-11a7e56d-8a95-493a-8d31-2640f106f6c9.png), [3D catwalk](file:///C:/Users/Mirtrax/.t3/userdata/attachments/066385c7-1b4c-4c5e-8806-15fff04d1585-b92ef1a9-5da5-41b5-a79c-1ee2a085fa28.png) | The `LivingWood` floor/ceiling stops at `z = 7..11`, exposing natural stone cavern walls/floors at `z = 0..6` and `z = 12..17`, while `LivingWoodWall` sits out at the glass boundaries. |
| **Paper-thin dark wall strips floating in midair** | [Living Tree exterior](file:///C:/Users/Mirtrax/.t3/userdata/attachments/066385c7-1b4c-4c5e-8806-15fff04d1585-2ac4c1aa-f478-4ee3-9402-75bf27c2d95b.png), [3D bypass](file:///C:/Users/Mirtrax/.t3/userdata/attachments/066385c7-1b4c-4c5e-8806-15fff04d1585-cbd36f1a-f672-4550-b15c-33c65dc7655f.png) | [Renderer3D.cs:657-685](file:///D:/Documentos/My%20Games/Terraria/tModLoader/ModSources/Terrarium3D/Renderer3D.cs#L657-L685) unconditionally draws every `t.WallType != WallID.None` at `z = 0.04` and `z = Depth - 0.04` (`17.96`), even when the structure doesn't reach the glass or sits in open sky. |
| **Swiss-cheese holes & dirt lumps on Cabins / Dungeon / Bricks** | Code audit | [World3D.cs:134-141](file:///D:/Documentos/My%20Games/Terraria/tModLoader/ModSources/Terrarium3D/World3D.cs#L134-L141) applies `OrganicDepth` carving and `TryOrganicFill` to *every* solid non-LivingTree tile with a 2D air neighbor—including Wood, Bricks, Dungeon, Temple, Cloud, and Ores. |
| **Invisible solid collisions on Closed Doors at `z != HomeZ`** | Code audit | [World3D.cs:128](file:///D:/Documentos/My%20Games/Terraria/tModLoader/ModSources/Terrarium3D/World3D.cs#L128) treats `TileID.ClosedDoor` (`tileSolid == true`) as solid across all `z = 0..17`, while [Renderer3D.cs:694,787](file:///D:/Documentos/My%20Games/Terraria/tModLoader/ModSources/Terrarium3D/Renderer3D.cs#L694) skips rendering it outside `HomeZ`! |
| **Surface looks like a flat highway with 1 line of trees** | [Living Tree exterior](file:///C:/Users/Mirtrax/.t3/userdata/attachments/066385c7-1b4c-4c5e-8806-15fff04d1585-2ac4c1aa-f478-4ee3-9402-75bf27c2d95b.png) | `TileID.Trees`, grass, and flowers only render at `HomeZ`, and `TryOrganicFill` only spawns `Dirt`/`Stone`/`Grass` regardless of biome (Snow, Desert, Corruption, Jungle). |
| **Carved water pool rims create floating vertical water faces** | Code audit | [Liquid3D.cs:189](file:///D:/Documentos/My%20Games/Terraria/tModLoader/ModSources/Terrarium3D/Liquid3D.cs#L189) fills all non-solid `z` where 2D has liquid; `OrganicDepth` can carve away adjacent solid basin walls on outer `z` layers, exposing sheer midair water edges. |

---

## 2. Proposed Cohesive 3D Topology Architecture

Instead of one uniform extrusion/noise rule, classify every `(tx, ty)` column deterministically from `Main.tile[tx, ty]` and its immediate neighbors into **4 Structural Archetypes** + **Water/Wall Rules**. Everything stays stateless and seed-deterministic inside `World3D` + `Renderer3D` (no world-gen rewrites or extra save data).

```mermaid
flowchart LR
    T["2D Tile (tx, ty)"] --> L["Living Tree / Mahogany"]
    T --> S["Structural / Wall-Enclosed Room"]
    T --> W["Liquid Basin Rim"]
    T --> N["Natural Terrain / Cave / Surface"]

    L --> L1["Trunk & Roots: Full Z span + bark buttress curve"]
    L --> L2["Underground Shaft/Room: Cozy 9-block interior + sealed flanks"]
    L --> L3["Canopy: Tapered 3D bough cluster around HomeZ"]

    S --> S1["Zero OrganicDepth holes on bricks/wood/ores"]
    S --> S2["Cozy 9-11 block interior + wall panels flush on side walls"]
    S --> S3["Centered 3-block 3D doorway + solid jambs"]

    W --> W1["Never carve solid rim touching LiquidAmount > 0"]

    N --> N1["Vaulted cave ceilings & terraced floors"]
    N --> N2["Biome-matched fill & ambient Z-layer surface trees"]
```

### 2.1 Living Trees (Trunks, Roots, Canopies, Shafts & Treasure Rooms)
1. **Above-ground trunks & roots (`LivingWood` / `LivingMahogany`):**
   - **Full-span barrier (`z = 0..Depth-1`):** Trunks and roots span edge-to-edge across the corridor so neither players nor enemies can walk around them or bypass 2D valley walls.
   - **Organic bark & buttress sculpting (not a flat slab):** On exposed vertical trunk sides, modulate the outer layers (`|z - HomeZ| >= 4`) by `±1` tile horizontally using smooth vertical bark noise, and flare root bases outward by `1–2` tiles in X near ground level (`ty` within 4 tiles of dirt/grass).
2. **Underground Living Tree shafts & rooms (near/below surface or enclosed by `LivingWoodWall`):**
   - **No more floating catwalks or open-sided chest rooms:** Any `LivingWood` floor/ceiling/wall bounding a shaft or room spans **full depth** (`z = 0..Depth-1`), sealing the room on both sides.
   - **Cozy 9-block-deep interior (`|z - HomeZ| <= 4`, `z = 5..13`):** The room/shaft remains open for movement, chests, platforms, and torches inside `z = 5..13`, while `z = 0..4` and `z = 14..17` are filled solidly with `LivingWood` / surrounding earth and `WallID.LivingWood` renders flush on the interior side faces (`z = 5.04` and `z = 13.96`) instead of floating at the glass.
   - **Vaulted wooden ceiling corners:** At `|z - HomeZ| == 4`, drop ceiling corners by 1 block when room height `>= 5` to give shafts and treasure rooms an arched timber silhouette.
3. **Leaf Canopies (`LeafBlock` / `LivingMahoganyLeaves`):**
   - Keep canopies elevated and centered around `HomeZ` as a **rounded 3D bough ellipsoid** (`|z - HomeZ| <= 5` at the thick center, tapering to `<= 2` at outer leaf tips) so you can still walk underneath and see sky around the crown.
   - **Suppress floating `WallID.LivingLeaf` & exterior `WallID.LivingWood` quads** whenever a tile sits in open sky outside an enclosed room.

### 2.2 Enclosed Structures & Placed Walls (Cabins, Dungeon, Temple, Pyramids, Ruined/Player Houses)
1. **Structural Material Immunity:**
   - Exempt all crafted/structural tiles (`Wood`, `GrayBrick`, `RedBrick`, `Blue/Green/PinkBrick`, `LihzahrdBrick`, `SandstoneBrick`, `ObsidianBrick`, `HellstoneBrick`, `SunplateBlock`, `MarbleBlock`, `GraniteBlock`, `Glass`, etc.) and all ores (`TileID.Sets.Ore`) from `OrganicDepth` carving and `TryOrganicFill`.
2. **Cozy Room Envelope (`WallType != WallID.None`):**
   - For underground cabins, dungeon halls, pyramid chambers, obsidian towers, and enclosed houses, define a **Cozy Interior Envelope** of `RoomHalfDepth = 4` (9 blocks deep, `z = 5..13`; or `5` / 11 blocks deep for wide Dungeon/Temple chambers).
   - **Outside `|z - HomeZ| > RoomHalfDepth`:** Fill air tiles that carry a room wall with a 1-block structural wall shell (`z = HomeZ ± (RoomHalfDepth + 1)`) backed by matching stone/earth/brick out to the glass (`z = 0` / `z = 17`), **preserving 100% 2D barrier containment** so you cannot flank into locked cabins, Dungeon, or Temple rooms.
   - **Flush Interior Wall Paneling:** Render `t.WallType` on the inner face of the room's flanking walls (`z = HomeZ - RoomHalfDepth + 0.04` and `z = HomeZ + RoomHalfDepth + 1 - 0.04`)—eliminating 18-block-wide warehouse rooms and putting wood/brick paneling right next to the cabin's furniture!
3. **Fix Doors (`ClosedDoor` / `OpenDoor`):**
   - Replace the invisible-collision `ClosedDoor` bug with a **3-block-wide centered 3D doorway** (`z = HomeZ - 1 .. HomeZ + 1`).
   - Flanking voxels in that doorway column (`|z - HomeZ| > 1`) become solid door-jamb blocks matching the surrounding wall/frame material, while the centered 3-block doorway renders as a full 3D door panel when closed and opens cleanly across `HomeZ ± 1` when opened.

### 2.3 Natural Caves, Tunnels, Chasms & Floating Islands
1. **Vaulted Ceilings & Terraced Floors (Multi-Tile Depth Curve):**
   - Replace single-voxel high-frequency edge nibbling (`ReliefNoise` at `0.43`/`0.55` on 1-tile neighbors) with smooth, low-frequency geological shaping (`freq ~ 0.09–0.15`):
     - **Arched ceilings:** Outer layers (`|z - HomeZ| >= 4`) curve downward by `1–2` tiles when overhead solid rock is within 2 tiles, forming vaulted cavern roofs instead of flat rectangular trenches.
     - **Terraced floors & narrowing shafts:** Outer Z layers step gently by `±1` tile and narrow vertical shafts/chasms organically while keeping `HomeZ ± 1` untouched.
     - **Connectedness guard:** Only fill an air voxel if it touches a guaranteed solid anchor closer to `HomeZ` or above/below, eliminating floating 1×1 noise specks.
2. **Biome-Matched Organic Fill:**
   - Replace hardcoded `Dirt`/`Stone`/`Grass` in `TryOrganicFill` with the **adjacent terrain's material** (`SnowBlock`/`IceBlock`, `Sand`/`HardenedSand`/`Sandstone`, `Mud`, `Ebonstone`, `Crimstone`, `Pearlstone`, `Granite`, `Marble`, `Ash`, `Cloud`), using grass/moss only on top-exposed surfaces.
3. **Floating Islands:**
   - Protect `SunplateBlock` from carving; sculpt `Cloud` / `RainCloud` undersides into smooth rounded billows rather than porous Swiss cheese.

### 2.4 Surface Terrain, Hills & Ambient 3D Forest Depth
1. **Rolling 3D Hillside Contours:**
   - Gently undulate outer surface layers (`|z - HomeZ| >= 2`) by `±1..2` tiles with broad noise (`freq ~ 0.08`) using the native biome's grass/soil/sand/snow so hills slope organically across the corridor.
2. **Ambient 3D Trees, Bushes & Foliage on Outer Z Layers:**
   - Keep real choppable `TileID.Trees` on `HomeZ` so axe chopping works identically.
   - Scatter deterministic, non-solid **ambient 3D trees & shrubs** across `z = 1..6` and `z = 12..16` on open surface grass/snow/jungle/sand tiles near forested areas (spaced cleanly so sightlines stay readable), turning the surface from a single center row of trees into a true 3D forest.
   - Make `EmitTreeCanopy` and `GetCrown` biome-aware per chunk/tile rather than using only the player's current biome or hardcoded green blocks.

### 2.5 Water Basins, Natural Background Walls & Biome Transitions
1. **Watertight Liquid Basins:**
   - Never carve any solid tile in `OrganicDepth` if an adjacent 2D tile `(tx±1, ty)` or `(tx, ty±1)` has `LiquidAmount > 0`. Pools, lakes, oceans, lava lakes, honey hives, and shimmer pools stay 100% sealed inside solid 3D basins.
   - Allow gentle inward shoreline terracing (`|z - HomeZ| >= 4`) only on submerged edge tiles to round rectangular pool bottoms without breaking containment.
2. **Clean Background Wall Culling:**
   - Never emit `WallType` quads at `z = 0.04` or `z = 17.96` where that edge voxel is already solid (`IsSolid(tx, ty, 0)` / `IsSolid(tx, ty, Depth-1)`).
   - Suppress dangling natural dirt/stone walls above surface terrain (`ty < Main.worldSurface` without an enclosing cave roof) so surface cave entrances and chasms never leave floating wall rectangles in the sky.
   - Smoothly fade the underground biome backdrop (`BiomeWallBackVerts`/`FrontVerts`) over the top 6 tiles below `Main.worldSurface` to eliminate hard horizontal seams inside deep surface shafts.

---

## 3. Two Product Choices for User Input

1. **Surface Player Houses (`ty < Main.worldSurface`):**
   - **Option A (Full Containment, Recommended):** Player-built surface houses also flank out to `z = 0..17` (with a cozy 9-block-deep interior), so zombies/Blood Moon mobs cannot flank around the front/back of your base in 3D.
   - **Option B (Walk-Around Exterior):** Surface houses keep `z = 0..3` and `z = 15..17` open sky so you can walk outside around the front/back walls of your cabin (accepting that enemies can also walk around your house unless you wall to the glass).
2. **Standard Interior Room Depth (in an 18-block corridor):**
   - **9 blocks (`z = 5..13`, `HomeZ ± 4`, Recommended):** Cozy cabin/shaft feel with generous room to move and place 3D furniture around `HomeZ`.
   - **11 blocks (`z = 4..14`, `HomeZ ± 5`):** Slightly wider combat/arena feel (can also be applied selectively to Dungeon/Temple/Boss rooms while keeping Cabins & Living Wood rooms at 9 blocks).

---

## 4. Prioritized Implementation Plan

1. **Step 1 — Wall Placement, Door Fix & Material Immunity (Highest visual ROI, lowest risk):**
   - Protect structural blocks & ores from `OrganicDepth` / `TryOrganicFill`, fix `ClosedDoor` invisible collisions with centered 3-block doorways + jambs, cull occluded/sky-dangling `WallType` quads, and add watertight liquid basin guards.
2. **Step 2 — Living Trees & Cozy Enclosed Room Envelope:**
   - Remove the `|z - HomeZ| <= 2` Living Wood cutoff; implement full-span sculpted trunks/roots, rounded 3D canopies, and the Cozy Room Z-Envelope (`z = 5..13` interior + flush interior `WallType` paneling + sealed outer flanks) for Living Wood rooms, Underground Cabins, Dungeon, Temple, Pyramids, and Hell Towers.
3. **Step 3 — Geological Cave Vaulting & Biome-Matched Relief:**
   - Upgrade `OrganicDepth` / `TryOrganicFill` to smooth low-frequency arched ceilings, terraced floors, connectedness checks, and neighbor-matched biome materials.
4. **Step 4 — Surface 3D Forest Depth & Biome-Aware Canopies/Transitions:**
   - Scatter non-solid ambient 3D trees/foliage across outer Z layers, make tree crowns/canopies per-tile biome-aware, and soften the `worldSurface` biome backdrop seam.
5. **Step 5 — Automated Structure Tour Verification:**
   - Once tModLoader is closed, run a `DebugCapture` tour across Living Trees, Underground Cabins, Caves, Water Pools, and Biome Edges to visually verify every rule before finalizing.
