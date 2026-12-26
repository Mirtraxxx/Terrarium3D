# Bosses: the 2D game vs ours

What each boss does differently in 3D, worst first. Vanilla 1.4.4.9 behaviour was read from
its decompiled code. The two rows marked **checked** were confirmed a second time in our code;
confirm the others before changing anything.

## Gameplay

| Boss | 2D game | Ours | Where |
| :--- | :--- | :--- | :--- |
| Wall of Flesh (**checked**) | Torn-off Hungry (116) chase endlessly at up to 6 px/tick | Not in `RangedTypes` or `IsWallPart`, so the slow generic flyer moves them: about 3.5x slower, and they lose you past 28 tiles | `Enemy3D.WallOfFlesh.cs`, `Enemy3D.Ranged.cs` |
| Queen Slime (**checked**) | Heavenly Slime (660) flies at up to 6 px/tick | Not in `RangedTypes`: same slow flyer | `Enemy3D.Ranged.cs` |
| Eye of Cthulhu | Expert chain rushes at 20 px/tick (26 on the last) | `EyeRush` = 0.65 of that. Deliberate | `Enemy3D.Swung.cs` |
| King Slime | Touch damage over his full scaled width | Depth reach stops at 4.35 tiles, so a huge one can be stood inside at the edge | `Enemy3D.cs` (`CanHitPlayer`) |
| King Slime | Teleport avoids lava on the tile, looks down 150 tiles | Checks the 2D slice only, no 150 limit | `Enemy3D.cs` |
| Golem | Body box is 140x140 px | Clamped to 3.6 half-width and 6.5 height: clips into walls and ceilings when leaping | `Enemy3D.cs` (`Update`) |
| Duke Fishron | Phase 3 spin (`ai[0] == 13`) keeps one plane | 13 is missing from `Coasts`, so the spin keeps turning toward you | `Enemy3D.Swung.cs` |
| Moon Lord | Deathray stays in the screen plane | The ray slowly turns after you (about 27 degrees per second) | `Enemy3D.MoonLord.cs` |
| Moon Lord | Fought in the same plane as his body | Stands about 20 tiles away in depth | `Enemy3D.MoonLord.cs` |
| Wall of Flesh | Mouth and eyes always line up with you | They slide in depth at 5.4 tiles/s, so fast sideways movement stays ahead | `Enemy3D.WallOfFlesh.cs` |
| Twins, Destroyer, Prime | Mechdusa fights as one | Falls back to the 2D AI | `IsMechQueenUp` checks |
| Skeletron | For the Worthy casters appear on the floor | They appear right under the skull | `Enemy3D.Skeletron.cs` |
| Skeletron Prime | Laser spread on 2 axes, up to 2 px/tick | Slightly tighter spread | `Enemy3D.Swung.cs` |
| Eater of Worlds | Flees in a pure Crimson biome | Stays | `Enemy3D.EaterOfWorlds.cs` |
| Brain of Cthulhu | Illusions mirror left/right and up/down | They circle you at the Brain's own height | `Enemy3D.Brain.cs` |
| Deerclops | Shadow hands come from both sides | Near the front or back edge of the world they flatten toward left/right | `Enemy3D.Deerclops.cs` |

## Looks

| Boss | Missing or different |
| :--- | :--- |
| Duke Fishron | No afterimages on dashes; no pulsing copies on roars, phase changes and teleports |
| Eye of Cthulhu | Phase 2 rushes show an orange ring instead of 9 afterimages |
| Twins, Skeletron Prime, Probes | No afterimages; Probes also lack their glow layer |
| Wall of Flesh | Mouth never fully closes |
| Queen Slime | No fallback texture: if her painted skin fails, the jelly is invisible |
| King Slime | Teleport has no blue dust or gore, and plays two sounds vanilla does not |
| Skeletron, Eater of Worlds, Destroyer | Missing blood, burrowing and spawn dust |
| Moon Lord | Spawn and death use radial rays (vanilla's flash was not checked) |

## Verdict

Faithful: Eater of Worlds, Brain of Cthulhu, Queen Bee, Skeletron, Plantera, Empress of Light,
Lunatic Cultist.

Partly: King Slime, Eye of Cthulhu, Deerclops, Wall of Flesh, Queen Slime, The Twins,
The Destroyer, Skeletron Prime, Golem, Duke Fishron, Moon Lord.
