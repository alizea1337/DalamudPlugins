# Notices

Provenance is MIT licensed. It includes work adapted from the projects below under their own
licenses.

## GatherBuddy Reborn

<https://github.com/FFXIV-CombatReborn/GatherBuddyReborn>, Apache License 2.0.

Adapted files:

- `src/Core/Data/GearStats.cs`: gear and materia stat sums with item-level caps, from
  `GatherBuddy/Crafting/GearsetStatsReader.cs` (Vulcan). Changed to cover gathering stats and to
  return plain arrays.
- `src/Core/Data/ExchangeIndex.cs`: the special-shop currency mapping and the inclusion shop
  page/subpage routes, from `GatherBuddy/Vulcan/Vendors/VendorShopResolver.cs` (which mirrors
  AllaganLib's). Reduced to master books and folklore tomes.
- `src/Core/Workers/BookBuyer.cs`: the exchange window callbacks (inclusion shop page, subpage and item;
  plain exchange rows; confirmation dialogs) and where the windows keep their item lists, from
  `GatherBuddy/Vulcan/Vendors/VendorInteractionHelper.cs` and `VendorPurchaseManager.cs`.
- `src/Core/Logic/Gathering/GatherSolver.cs`: the gathering rotation solver, from
  `GatherBuddy/AutoGather/Helpers/RotationSolver.cs`. Changed to be pure and to leave out the Diadem.
- `src/Core/Logic/Gathering/CollectableRotation.cs`: the collectable rotation, from
  `GatherBuddy/AutoGather/AutoGather.Collectables.cs`.
- `src/Core/Workers/Gathering/GatherActions.cs`, `GatheringWindows.cs`, `Upkeep.cs` and `Gatherer.cs`:
  gathering action ids and statuses, the gathering and collectable window layouts, materia
  extraction and aetherial reduction, and the approach of the auto-gather loop, from
  `GatherBuddy/AutoGather/`.
- `Resources/ilvconvert.csv`: base Gathering and Perception per gathering item level, from
  `GatherBuddy/CustomInfo/IlvConvertTable.csv`.
- `src/Core/Game/Travel.Indoors.cs`: pressing Dismount when hovering low over the landing point,
  after `GatherBuddy/AutoGather/AutoGather.Movement.cs` (`ForceLandAndDismount`).
- `src/Core/Workers/Appraiser.cs`: the collectable appraiser window callbacks (job tab, row, submit, the
  scrip-cap prompt) and reading its item list, from `GatherBuddy/AutoGather/Collectables/`.
- `tools/VendorTable`: corrected position of a collectable appraiser, from
  `GatherBuddy/Vulcan/Vendors/VendorNpcLocationCache.cs`.
- `src/Core/Workers/Fishing/Fisher.cs`, `Fisher.Choose.cs`, `Fisher.Rod.cs` and `Fisher.Spear.cs` (the fishing
  driver), with `src/Core/Logic/Fishing/SpotChoice.cs`, `SpotStands.cs` and `SpotNodes.cs`: choosing the
  fish and its spot, the Fisher gearset, bait in the bags, travel to a recorded place to stand,
  landing, facing the water and checking that a cast works, moving on when the fish turn wary or
  sense something amiss, and going from node to node when spearfishing, from
  `GatherBuddy/AutoGather/` (`AutoGather.cs`, `AutoGather.Movement.cs`, `AutoGather.Actions.cs`,
  `AutoGather.FishingBuffs.cs`, `AutoGather.FishingCollectable.cs`, `AutoGather.Spearfishing.cs`).
- `src/Core/Logic/Fishing/FishWindow.cs`: when a fish bites, from the time and weather rules in
  `GatherBuddy/Plugin/UptimeManager.cs`.
- `src/Core/Logic/Fishing/CatchPlan.cs` (`CatchWindow`): narrowing a fish's window to the times the fish of its
  mooch chain bite too, an idea from the mooch uptime intersection in
  `GatherBuddy/AutoGather/Lists/ActiveItemList.cs`. The code is new and searches the whole forecast.
- `src/Core/Game/Fishing/SpearGame.cs`: finding and recognising spearfishing nodes, from
  `GatherBuddy/AutoGather/AutoGather.Spearfishing.cs`; and `src/Core/Game/Fishing/RodMessages.cs`:
  matching the wary and amiss warnings, from `GatherBuddy/AutoGather/AutoGather.cs`.
- `src/Core/UI/FishTimerView.cs`, `FishTimerWindow.cs` and `src/Core/Game/Fishing/FishTimerWatch.cs` (the fish timer): the
  idea of the window (a row per fish at the spot with its bite window on a seconds scale, a line for the time since the
  cast that stops at the bite, dimmed rows for fish that can't bite) and of following the fishing handler's state, after
  the fish timer in GatherBuddy (<https://github.com/Ottermandias/GatherBuddy>, Apache License 2.0) and GatherBuddy
  Reborn. The code is new: it finds the fishing hole from the cast line's place id instead of matching its text.

Bundled data, built by `tools/GbrExport` from GatherBuddy Reborn's data (Apache License 2.0):

- `Resources/nodes.json`: exact world positions of gathering points (from `world_locations.json`)
  and stand spots for awkward nodes (from `node_offsets.json`).
- `Resources/fish.json`: the fish database (bait, mooch chains, predators and intuition, uptime
  windows, weather, hooksets and tugs, snagging, lures, spearfishing size and speed, fishing spots).
  Voyage points, time of day and Double Hook yields come from the fishing records in
  `GatherBuddy.GameData/Data/Fish` (patches 5.2, 5.4, 6.4 and 7.5, revision `24f24fd5`).
- `Resources/fishspots.json`: fishing spots with recorded places to stand (from `fish_records.json`).

A copy of the Apache License 2.0 is at <https://www.apache.org/licenses/LICENSE-2.0>.

## AutoHook

<https://github.com/PunishXIV/AutoHook>, BSD 3-Clause License, Copyright (c) 2024, Puni.sh.

Ported logic:

- `src/Core/Game/Fishing/Angler.cs`, `RodHooks.cs`, `RodGame.cs` and `RodMessages.cs` (the rod
  engine): the fishing state the game keeps, the hooks on casting, the bite and the catch, the
  one-action-per-tick executor and its delays, changing bait, hooking by tug and bite time with the
  right hookset and resting on the rest, mooching, the buffs (Patience, Chum, Surface Slap, Identical
  Cast, the lures and others), cordials between casts, the warnings when the fish turn wary or sense
  something amiss or the bait runs out, and the collectable prompt, from `AutoHook/Modules/Rod/`,
  `AutoHook/Modules/FishingSessionManager.cs`, `AutoHook/Modules/AutoCollectables.cs`,
  `AutoHook/World/UpdateModules/` (`HooksUpdateModule.cs`, `FishingUpdateModule.cs`) and
  `AutoHook/Actions/`.
- `src/Core/Logic/Fishing/FishingIds.cs`, `CatchPlan.cs`, `CatchPlanner.cs` and `CatchDecider.cs` (the catch
  planner and per-cast decisions): bait and mooch chains, the fish caught first for Fisher's
  Intuition, which tug and bite window to hook in each cast, and when the buffs pay off, from
  `AutoHook.FishSolver/`, `AutoHook/FishSolverIntegration/` and `AutoHook/Data/IDs.cs`.
- `src/Core/Game/Fishing/SpearGame.cs` with `src/Core/Logic/Fishing/SpearFish.cs`, `SpearAim.cs` and
  `SpearCatches.cs` (AutoGig): recognising spearfish by size and speed, timing the gig and counting
  the catches, from `AutoHook/Spearfishing/AutoGig.cs`, `AutoHook/Modules/Gig/` and
  `AutoHook/World/UpdateModules/SpearfishingUpdateModule.cs`.

Per-fish bite times in `Resources/fish.json` come from AutoHook's `fish_list.json`, which is built
from Teamcraft's fishing data (MIT).

```
BSD 3-Clause License

Copyright (c) 2024, Puni.sh

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

3. Neither the name of the copyright holder nor the names of its
   contributors may be used to endorse or promote products derived from
   this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## BossMod (allied society daily quests, movement input)

<https://github.com/awgil/ffxiv_bossmod>, BSD 3-Clause License, Copyright (c) 2022-2024, Andrew Gilewsky.

Ported logic:

- `src/Modules/Tribes/Logic/DailyPick.cs`: the generator and the pick of the daily quests a society's quest giver
  offers, from `BossMod/Debug/DebugQuests.cs`. Changed to work on plain data and to include the
  "exclusive" pool (`Quest.DailyQuestPool` 3), which BossMod's copy leaves out.
- `src/Core/Game/Nav/MoveHooks.cs`: the game functions that read movement input for walking and flying, the
  two "is input enabled" checks, their signatures and argument lists, and which heading the input is seen from
  ("Legacy" movement: the camera's), from `BossMod/Framework/MovementOverride.cs`. Written anew: hooks enabled
  only while a trip runs, the player's own input stopping the trip, any error switching the override off.

BSD 3-Clause License. Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the copyright notice, this list of conditions and the
disclaimer are retained (full text: <https://github.com/awgil/ffxiv_bossmod/blob/master/LICENSE>).
THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR
IMPLIED WARRANTIES ARE DISCLAIMED.

## Vulcan / Artisan (crafting)

The crafting step follows the approach of GatherBuddy Reborn's Vulcan, whose crafting core derives
from Artisan by Puni.sh: open the recipe, assign ingredients through the recipe log, start the
synthesis, and play a rotation action by action while reading the Synthesis window. The layout
facts used (recipe ingredient counts, Synthesis window values) and the per-job mapping of crafting
actions come from that work. Reacting to Good and Excellent steps reads the step's progress, quality,
durability and condition from the Synthesis window and the crafting buffs by their status ids as
Artisan does (`GameInterop/Crafting.cs`, `RawInformation/Character/Buffs.cs`), and the condition
model in `src/Core/Logic/Crafting/ConditionReaction.cs` (`CraftConditions`) follows Artisan's
`Simulator.GetNextCondition` and `NormalCraftConditionProbabilities`.

The expert condition estimates in `src/Core/Logic/Crafting/CraftForecastConditions.cs` adapt the
community measurements in Artisan's `Artisan/CraftingLogic/State.cs` (`ExpertConditionOdds`, revision
`516afcbaa5dd7434f029cf68791183c49da6e1aa`). The Material Miracle estimate uses the six equal chances in
`Artisan/CraftingLogic/Simulator.cs` (`GetTransitionByRoll`). Provenance samples these estimates independently.

The recipe log's equipment picker callbacks and the main bag candidate list were identified
from Artisan's `GameInterop/RecipeNoteIngredientSelector.cs` and `CraftingList/CraftingList.cs`
(revision `516afcbaa5dd7434f029cf68791183c49da6e1aa`). Provenance's `src/Core/Game/RecipeGear.cs`
uses the visible picker via ClientStructs, with independent checks for protected gear.

BSD 3-Clause License

Copyright (c) 2023, Puni.sh

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

3. Neither the name of the copyright holder nor the names of its
   contributors may be used to endorse or promote products derived from
   this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

## Raphael

`raphael-cli.exe` is built from raphael-rs by KonaeAkira (<https://github.com/KonaeAkira/raphael-rs>),
Apache License 2.0 (`Resources/LICENSE-raphael.txt` in release builds), at commit 9311b0d with
Provenance's patch `Raphael/raphael-rs-serve.patch` applied (the release workflow applies it before
building). Provenance runs it as a separate program to work out crafting rotations, and keeps one
running while it crafts to work out the rest of a rotation again on Good and Excellent steps.

The patch changes these raphael-rs files:

- `raphael-solver/src/macro_solver/solver.rs`: `MacroSolver::solve` is split into `prepare` (the
  bound solvers' precomputes, run once) and `PreparedMacroSolver::solve_from` /
  `solve_from_condition` (a search from any mid-craft state, the first step under a given
  condition, with Precise Touch, Tricks of the Trade and Intensive Synthesis on a Good or Excellent
  one). The finish check ignores a touch combo the finish solver doesn't store. `solve` itself works
  as before.
- `raphael-solver/src/macro_solver/search_queue.rs`, `raphael-solver/src/actions.rs`: the first
  step's condition is kept through the search (`use_action_combo_in`).
- `raphael-solver/src/lib.rs`, `raphael-solver/src/macro_solver/mod.rs`: `PreparedMacroSolver` and
  `BumpPool` exported.
- `raphael-cli/src/commands/serve.rs` (new), `raphael-cli/src/main.rs`,
  `raphael-cli/src/commands/mod.rs`: the `serve` command, a line protocol on stdin and stdout
  (`prepare` with `solve`'s options, `solve` from a state and condition, including Stellar Steady
  Hand's charges, its effect and Expedience, `cancel`, `quit`).
- `raphael-cli/src/commands/solve.rs`: working out the settings from the options is moved into
  `setup`, so `serve` shares it; `solve`'s output is unchanged.

Adapted files:

- `src/Core/Logic/Crafting/RaphaelSim.cs`: the crafting simulator (actions, their costs, effects and
  conditions, the quality and progress formulas, the HQ chance table), ported from raphael-rs at
  commit 9311b0d: `raphael-sim/src/state.rs`, `actions.rs`, `effects.rs`, `conditions.rs` and
  `settings.rs`, and `HQ_LOOKUP` in `raphael-data/src/lib.rs`. Changed to C#, and reduced to the
  non-adversarial simulator, without Trained Eye or backloaded progress; Rapid Synthesis, Hasty
  Touch and Daring Touch only under Stellar Steady Hand, as raphael-sim has them. Expert recipe
  conditions (Centered, Sturdy, Pliant, Malleable, Primed, Good Omen, Robust) were added. The values
  that depend on the crafter's level are kept.

Copyright KonaeAkira and the raphael-rs contributors. Licensed under the Apache License, Version 2.0
(<https://www.apache.org/licenses/LICENSE-2.0>); distributed on an "AS IS" basis, without warranties
or conditions of any kind. The files above were modified as described.

## FFXIV Teamcraft (vendor positions, monster drops, aetherial reduction)

`Resources/vendors.json` holds world positions of gil vendors, scrip exchanges and collectable
appraisers, converted by `tools/VendorTable` from Teamcraft's NPC data. `Resources/mobs.json` holds
which monsters drop which items and where they spawn, built by `tools/MobTable` from Teamcraft's
`drop-sources.json` and `monsters.json`. `Resources/reduction.json` holds which collectables reduce into
which items, Teamcraft's `libs/data/src/lib/json/reduction.json` as it is. All from
<https://github.com/ffxiv-teamcraft/ffxiv-teamcraft>, MIT License, Copyright (c) 2017 Flavien Normand.

For the Hunting Log, `tools/MobTable` converts non-FATE sightings from Teamcraft's
[`monsters.json`](https://github.com/ffxiv-teamcraft/ffxiv-teamcraft/blob/10df8f61cf94791a32526d6032e405284d68e8ae/libs/data/src/lib/json/monsters.json)
to world coordinates in `Resources/hunting.json`.

## Ocean Fishing Data (Tyo'to Tayuun)

`Resources/oceanfish.json` is data, not code: per Ocean Fishing fish, its bite window after the cast on each bait
(timed with the Cast macro over hundreds of bites), its Double and Triple Hook yields, tug, hookset, points and
spectral-current times, from Tyo'to Tayuun's "Ocean Fishing Data" sheet
(<https://docs.google.com/spreadsheets/d/1R0Nt8Ye7EAQtU8CXF1XRRj67iaFpUk1BXeDgt6abxsQ/>) as published by the Ocean
Fishing Tracker (<https://ffxiv.oceanfishing.boats>, `fishdata/indigo-EN.csv` and `fishdata/ruby-EN.csv`). `tools/OceanFishData`
joins the fish and bait names to the game's item ids and writes the table; it can be rebuilt from those two files.
The sheet publishes no licence. It is community-collected data (facts about the game), not code, and the Provenance
owner decided on 2026-12-20 to ship it with this credit.

The choice of spectral-current targets and the two scoring methods (Double Hook, Identical Cast, Prize Catch and
Triple Hook on the Indigo Route; Prize Catch, letting other bites go and Triple Hook on the Ruby Route) follow the
FFXIV Teamcraft guide "Ocean Fishing Scoring" (<https://guides.ffxivteamcraft.com/guide/ocean-fishing-points>). The
code is our own.

## Hunty (Hunting Log)

<https://github.com/Infiziert90/Hunty>, MIT License, Copyright (c) 2024 Infi.
`tools/MobTable` matches the dungeon markers and map flags from
[`Hunty/monsters.json`](https://github.com/Infiziert90/Hunty/blob/b3c9125ddc70056df72fda144ce5be2f9da82843/Hunty/monsters.json)
against the game's zones and areas. `Resources/hunting.json` includes the dungeon markers and
converts the flags to world coordinates where open-world sightings are missing.

The offline builder checks the territory, named area and monster against the client sheets.
For gaps in sightings it uses field levels checked against the
[Hunting Log lists](https://eorzea-weather.com/en/hunting-log) and individual location records for
[Treant Sapling](https://ffxiv.gamerescape.com/wiki/Treant_Sapling),
[Goblin Hunter](https://ffxiv.gamerescape.com/wiki/Goblin_Hunter),
[Amalj'aa Ranger](https://ffxiv.gamerescape.com/wiki/Amalj%27aa_Ranger) and
[Ixali Windtalon](https://ffxiv.gamerescape.com/wiki/Ixali_Windtalon).
The game can also spawn the latter three in FATEs. The hunter checks each live enemy separately.

Where several floors overlap, the builder uses heights measured on walkable ground in NavLab
and checked against the available sightings. NavLab also supplies nearby walking destinations
for Ziz Gorlin and 3rd Cohort Secutor in the East Shroud. For Baritine Croc the builder uses
a second open-world sighting from the same Teamcraft data.

The MIT terms for these data sets follow.

```
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## ECommons

<https://github.com/NightmareXIV/ECommons>, MIT License, Copyright (c) 2023 NightmareXIV. Used for
clicking game windows (recipe log, repair, confirmations, a quest's hand-over and reward), and for typing an
allied society quest's /say phrase or emote into the chat box (`Chat`).

## DotRecast (ground map)

<https://github.com/ikpil/DotRecast>, the NuGet packages `DotRecast.Recast` and `DotRecast.Detour` 2026.3.1,
zlib License. Copyright (c) 2009-2010 Mikko Mononen (Recast and Detour), (c) 2015-2019 Piotr Piastucki
(recast4j), (c) 2023-2024 Choi Ikpil (DotRecast). Used to build the walkable polygons of the ground map and to
search them (`src/Core/Logic/Nav/Ground`).

Adapted files, from the DotRecast repository at commit 6fce4ac (altered from the original, as the zlib License
asks to mark):

- `src/Core/Logic/Nav/Ground/SpanGrid.cs`: cutting triangles into the solid columns of a tile, from
  `DotRecast.Recast/RcRasterizations.cs` (`RasterizeTri`, `DividePoly`, `AddSpan`); the three span filters, from
  `RcFilters.cs` (`FilterLowHangingWalkableObstacles`, `FilterLedgeSpans`, `FilterWalkableLowHeightSpans`); and the
  compact height field, from `RcCompacts.cs` (`BuildCompactHeightfield`). Changed to cut on one grid for the whole
  world in double precision (so that neighbouring tiles agree about every cell they share), to cut a triangle off
  at the grid's first row and column, to keep the spans in one pooled array instead of an object each, and to fill
  Recast's compact height field without an object per span.
- `src/Core/Logic/Nav/Ground/GroundSearchTree.cs`: the bounds per polygon of a tile's search tree, from Detour's
  `createBVTree` (`DetourNavMeshBuilder.cpp`; DotRecast's port `DtNavMeshBuilder.CreateBVTree` is private), worked
  out from a finished tile's polygons and detail mesh instead of from the build's own arrays, so that a saved tile can
  leave the tree out and build it again when it is read; the tree itself is DotRecast's `DtNavMeshBuilder.Subdivide`.

The watershed blur in `src/Core/Logic/Nav/Ground/WatershedDistances.cs` is adapted from
`RcRegions.BoxBlur` in DotRecast 2026.3.1 (16976369). It reuses worker-owned distance arrays across tiles.

## polyanya

<https://github.com/vleue/polyanya> (version 0.18.0), MIT or Apache License 2.0 (used under MIT).

Adapted files:

- `src/Core/Logic/Nav/Ground/Search/AnyAngleSearch.cs`: the any-angle path search on convex polygons (stretches of edges as nodes, the
  ways on through a polygon, turning at corners, the estimate of the rest of the way, following a single way on without the queue), from
  `src/instance.rs`, `src/helpers.rs` and `src/lib.rs`. Rewritten in C# in double precision, over Detour's polygons with partly shared
  tile borders, with links, several goals, corners named by tile and number, and a limit.

The algorithm is from Michael Cui, Daniel D. Harabor and Alban Grastien, "Compromise-free Pathfinding on a Navigation Mesh", IJCAI 2017.

> MIT License
>
> Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the
> "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish,
> distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to
> the following conditions:
>
> The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
> MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY
> CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE
> SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## Nunito

<https://github.com/googlefonts/nunito>, SIL Open Font License 1.1 (`Resources/Fonts/LICENSE-Nunito.txt`).
