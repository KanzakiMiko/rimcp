# RimMCP Fork Requirements & Feature Tracker

> Tracked from live RimWorld 1.7 + 294-mod (Medieval Overhaul /全 DLC) gameplay sessions.
> Repo: `https://github.com/KanzakiMiko/rimcp` (forked from `rakanssh/rimcp` v1.2.0)

## P0 — High Impact / Core Gameplay Gaps

### 1. [DONE v1.3.0] Trade Window Support (`Dialog_Trade`)
- **Implemented**: `get_trade`, `open_trade` (ordered or instant), `trade_items` (stage/preview/execute), `close_trade`, unblocked `FloatMenuOptionProvider_Trade` in `GameActions.cs`, and added active `trade` summary to `get_events`.
- **Pain point**: `choose_pawn_action` currently refuses trading with `"Trading opens the trade window when the pawn reaches the trader; agents cannot trade yet."`, and `get_events` does not expose an already-open `Dialog_Trade`.
- **Goal**:
  - Allow initiating trade via `choose_pawn_action` (or dedicated `start_trade(pawnId, traderId)`).
  - Expose open trade state: `get_trade_session` (trader silver, colony silver, buyable/sellable items with actual negotiated prices for that pawn's Social skill).
  - Support `set_trade_counts` / `execute_trade` / `cancel_trade` (closing `Dialog_Trade` cleanly).

### 2. [DONE v1.3.0] Natural Map Features & Ore Veins Visibility
- **Implemented**: `list_map_features` (steam geysers, flood-filled connected ore veins incl. modded ores, special landmarks, neutral ruin clusters with exact `occupies`), plus `'G'` (steam geyser) and `'O'` (ore vein) in both `get_map_view` and `export_map_overview`.
- **Pain point**: `find_things` only returns haulable items and `list_buildings` only returns faction/player buildings. Both returned `0` for `SteamGeyser`, `DankPyon_MineableIron`, `DankPyon_MineableCoal`, and `MineableSteel`, causing a workshop wall blueprint to land directly on `SteamGeyser32441` at `(135, 120)`.
- **Goal**:
  - Add `list_map_features` (or `includeNatural: true` option on `list_buildings`) returning geysers (`SteamGeyser`), minable ore veins (`Mineable*` / modded ores), special landmarks (`VoidMonolith`, `AnimaTree`, ancient shrines), and neutral ruins with exact `position` and `size`/`occupies`.
  - Distinguish key features in `get_map_view` with dedicated characters (e.g. `G` for `SteamGeyser`, `O` for ore vein) instead of collapsing everything into generic `'b'`.

### 3. [DONE v1.3.0] Token-Efficient Full-Map Export & Visual Screenshot
- **Implemented**: `export_map_overview` (full-map `.txt` + pure-C# color-coded `.png` minimap with geysers/ores/rich soil/colony bounds) and `capture_screenshot` (optional camera jump + zoom + `ScreenCapture.CaptureScreenshot` PNG).
- **Pain point**: `get_map_view` caps at `40x40` (requiring 49 calls to map a `250x250` world) and lacks visual rendering, so multi-tile visual overhangs (e.g. `SteleLarge`, `ModernTent`) and aesthetics cannot be seen without manual user screenshots.
- **Goal**:
  - Add `export_map_image` (renders a compact color-coded full-map PNG to disk with terrain, fertility, water, geysers, ores, ruins, buildings, blueprints, zones, and optional grid coordinates).
  - Add `capture_screenshot` (saves current viewport or centered-on-`(x,z)` camera PNG to disk and returns the path).

## P1 — Planning & UI Ergonomics

### 4. [DONE v1.3.0] Text-Input Dialogs (`answer_dialog` extension)
- **Implemented**: `get_events.textDialogs` detection + `answer_text_dialog` supporting `Dialog_GiveName` (`Dialog_NamePlayerFactionAndSettlement`, etc.) and `Dialog_Rename<T>` (submit text, secondText, randomize, or cancel).
- **Pain point**: `get_events` / `answer_dialog` only handles option/count dialogs; text-input modals like `Dialog_NamePlayerFactionAndSettlement` are invisible and cannot be submitted or dismissed.
- **Goal**:
  - Detect active text-input windows in `get_events` (returning prompt labels, current default text, and button options).
  - Allow `answer_dialog` to fill text fields (`fields: [...]` / `text`) and click Confirm / Randomize / Cancel.

### 5. [DONE v1.3.0] Native RimWorld 1.6/1.7 Planning Designations
- **Implemented**: `list_plans` and `set_plan` using RimWorld's native `Verse.PlanManager` / `Verse.Plan` with plan colors, add/remove rects, rename, hide/show, and delete.
- **Pain point**: `designate` does not support native planning markers (`Designator_Plan`), forcing workarounds via Allowed Areas (`set_area`) or premature real wall blueprints that distract builders.
- **Goal**:
  - Add `plan` / `unplan` (supporting RimWorld 1.6/1.7 plan colors) to `designate` or a dedicated `set_plan` tool.

### 6. [DONE v1.3.0] Mod-Aware Blocker & Rejection Diagnostics
- **Implemented**: Enhanced `ZoneCommandService.CropRefusal` to detect matching unopened `*_SeedBundle` items on the map (with ThingID + coordinates) and list currently unlocked sowable crops for the zone.
- **Pain point**: `set_growing_zone` returned a generic `"X cannot be sown in a growing zone."` without explaining why — we had to inspect `Progression: Agriculture`'s C# source to discover crops are locked until their `SeedBundle` is unpacked.
- **Goal**:
  - When a command or gizmo is rejected by a Harmony patch or mod hook, surface the disabled-reason string / tooltip text if present, plus available valid alternatives (e.g. currently unlocked sowable plants).

## P2 — Nice-to-Have & Optional Power Tools

### 7. [DONE v1.3.0] Optional Opt-In Pawn / Colony Editor Tools (Disabled by Default)
- **Implemented**: `edit_pawn` gated behind a dedicated `Editor / Dev tools (live pawn editing)` toggle in `Mod Settings -> RimMCP -> Safety` (`allowEditorTools`, off by default).
- **Pain point**: `set_starting_pawns` only works during new-game setup; mid-save renaming, traits, skills, relations, or pet species tweaks required editing `.rws` XML and calling `load_game`.
- **Goal**:
  - Add an opt-in `Editor / Dev` permission toggle (off by default in Mod Settings) exposing safe live pawn editing: rename, age, traits, skills, relations (`Lover`, `Bond`, etc.), and need/health helpers.

### 8. [DONE v1.3.0] Explicit `occupies` / `size` Rects in `list_buildings` Summary
- **Implemented**: `BuildingReadService.SerializeBuilding` now always includes `occupies: { x, z, width, height }` from `building.OccupiedRect()`.
- **Pain point**: Placing walls beside multi-tile buildings (`SteleLarge`, `ModernTent`) is error-prone without knowing exact occupied rectangles up front.
- **Goal**:
  - Always include compact `occupies: {x, z, width, height}` in `list_buildings` entries.

---

## Next Wave — Live-Play Gaps Discovered During Colony Run (Post-v1.3.0)

### 9. [DONE v1.3.1] Ideology Role Assignment & Ritual Window Support (`Dialog_BeginRitual`)
- **Implemented**: Added `roles` (with `active`, `vacant`, `holders`) to `list_ideoligions` / `get_ideoligion`, unblocked `FloatMenuOptionProvider_StartRitual`, exposed `get_events.ritual`, and added `list_rituals` + `start_ritual` (open, set `roleToChangeToId`, assign `roleAssignments`/`spectatorIds`, execute, or cancel `Dialog_BeginRitual`).
- **Pain point**: Alerts like `开放神父职位未被分配` (vacant Ideology Moral Guide / Leader roles) and Royalty `BestowingCeremony` require opening `Dialog_BeginRitual` (role change ceremony / bestowing ritual), which agents cannot start or configure yet (`get_ideoligion` is read-only and rituals are refused).
- **Goal**:
  - Expose Ideology roles & current holder/vacancy status in `get_ideoligion` / `list_ideoligions`.
  - Add `list_rituals` / `start_ritual` (wrapping `Dialog_BeginRitual`) so agents can select target spot/pawn (`RitualSpot`, altar, bestower), assign role slots & spectators, and start or cancel the ritual cleanly.

### 10. [DONE v1.3.1] Blueprint Material-Blocker Summary & Batch Material Swap (`list_blueprints`)
- **Implemented**: Added `list_blueprints` (grouped by def + stuff, aggregate material deficits vs available unforbidden stock, construction skill blockers) and `replace_blueprint_stuff` (batch swap preserving position/rotation/style).
- **Pain point**: In heavy overhaul packs like Medieval Overhaul (`WoodLog` = Planks vs `DankPyon_RawWood` = Logs, `DankPyon_IronIngot` vs `Steel`, `Chunk*` vs `Blocks*`), there is no single tool to inspect all active blueprints, see aggregate missing materials vs colony stock, or check pending workshop blueprints (e.g. `Blueprint_DoubleBed` / `Blueprint_DankPyon_StonecuttingSpot`). Swapping a stuck wood blueprint to steel required manual `designate(cancel)` + `place_blueprint`.
- **Goal**:
  - Add `list_blueprints` returning active blueprints/frames grouped by def + stuff, total remaining material deficits vs available stock, and missing skill/research blockers.
  - Optional `replace_blueprint_stuff` (or batch swap) to cleanly switch material on pending blueprints without losing position/rotation.

### 11. [DONE v1.3.1] Direct Bed Settings Tool (`set_bed_settings`)
- **Implemented**: Added `set_bed_settings(buildingId, forOwnerType, medical)` for 1-call locale-independent prisoner/medical/slave bed configuration.
- **Pain point**: Turning an emergency `SleepingSpot` or `Bed` into a Prisoner / Medical / Slave bed currently takes 3 chained calls (`list_gizmos` → `use_gizmo("殖民者专用")` → `answer_dialog("囚犯专用")`) and depends on localized Chinese/English button text.
- **Goal**:
  - Add `set_bed_settings(buildingId, forOwnerType: "colonists"|"prisoners"|"slaves", medical?: bool)` for deterministic 1-call prison cell and hospital setup.

### 12. [DONE v1.3.1] Mod-Aware Weapon Ammo & Recipe-Product Reverse Lookup
- **Implemented**: Added `inspect` + reflective `modAmmoHints` on `get_pawn(include=["gear"])` equipment and `get_def(kind="thing")`; added `productDefName` reverse-lookup on `search_defs` returning recipe `products`, `recipeUsers` (benches), and `researchPrerequisites`.
- **Pain point**: When `[LTS]Ammunition` raised `没有弹药！` (`AlertAmmo`) on `SK_Gun_Jezzail_Zahir`, neither `get_pawn(include=["gear"])` nor `get_def` exposed which ammo `ThingDef` the gun requires or which workbench/research crafts it. Similarly, discovering which recipes produce `DankPyon_IronIngot` or `AmmoMedieval` required scanning recipe names heuristically.
- **Goal**:
  - Include mod-provided weapon inspect / ammo requirement hints in `get_pawn(include=["gear"])` and `get_def`.
  - Support `productDefName` filtering on `search_defs(kind="recipe")` (returning crafting benches and required research projects).

### 13. [DONE v1.3.1] Stable Internal Metadata on `list_gizmos` & `list_pawn_actions`
- **Implemented**: Added `commandType`, `actionType`, `abilityDefName`, `tutorTag`, `iconName` to `list_gizmos`, and `providerType`, `actionType`, `targetDefName` to `list_pawn_actions`.
- **Pain point**: Both tools only return localized strings (`"殖民者专用"`, `"打开 卷心菜 种子袋"`, `"俘虏小圈子"`), forcing fragile substring matching across Simplified Chinese, Traditional Chinese, and English clients.
- **Goal**:
  - Expose stable non-localized metadata alongside localized labels (e.g. `jobDefName` / `commandType` / `defName` where determinable) so automation stays locale-independent.

---

## Wave 3 — v1.4.0 Backlog (Flooring, Rooms, Prisoners, Policies & Logistics)

### 14. [DONE v1.4.0] Flooring, Bridges & Surface Smoothing (`place_floor`, `remove_floor`, `smooth_surface`)
- **Implemented**: Added `FloorCommandService.cs` with `place_floor` (`TerrainDef` validation, research & stuff checks, per-cell `GenConstruct.CanPlaceBlueprintAt` + `PlaceBlueprintForBuild`, and aggregate material deficit summary), `remove_floor` (`Designator_RemoveFloor`), and `smooth_surface` (`Designator_SmoothSurface`).
- **Pain point**: `place_blueprint` only accepts `ThingDef` (buildings) and rejects `TerrainDef` (`StrawMatting`, `WoodPlankFloor`, `TileMarble`, `SterileTile`, bridges, paved roads). Because of this, agents could not lay `StrawMatting` (`草垫`) on bare kitchen dirt (`-1.0` cleanliness) to stop food poisoning (`烹饪环境脏乱`).
- **Goal**:
  - Add `place_floor(terrainDefName, rects, stuff?)` wrapping RimWorld's floor blueprint placement (`GenConstruct.PlaceBlueprintForBuild` for `TerrainDef` / `Designator_Build`) with per-cell validation and material-deficit reporting.
  - Add `remove_floor(rects)` (`Designator_RemoveFloor`) and `smooth_surface(rects)` (`Designator_SmoothSurface` for natural rock floors & walls).

### 15. [DONE v1.4.0] Roof Area Management (`set_roof_area`)
- **Implemented**: Added `set_roof_area(kind: "buildRoof"|"noRoof", add?, remove?)` in `ZoneCommandService.cs` with RimWorld's mutual-exclusion rules, overhead-mountain thick-roof protection, and live `buildRoofCells`/`noRoofCells` counts.
- **Pain point**: `set_area` only edits `home` and custom `Area_Allowed`, not `Area_BuildRoof` or `Area_NoRoof`. Agents cannot unroof a `SteamGeyser` / mortar pit / courtyard or manually roof outdoor workyards and stockpiles.
- **Goal**:
  - Add `set_roof_area(kind: "buildRoof" | "noRoof", add?: rects, remove?: rects)` (or extend `set_area` to accept `"buildRoof"` / `"noRoof"` area IDs) and expose roof-zone counts cleanly.

### 16. [DONE v1.4.0] Prisoner & Slave Interaction Settings (`set_prisoner_mode`)
- **Implemented**: Exposed `guest` diagnostics in `get_pawn` / `list_pawns` (`guestStatus`, `exclusiveInteractionMode`, `nonExclusiveInteractions`, `slaveInteractionMode`, `getsFood`, `resistance`, `will`, `ideoCertainty`, `ideoForConversion`) and added `PrisonerCommandService.cs` (`set_prisoner_mode` supporting Core, Ideology `Convert`, Biotech `HemogenFarm`/`Bloodfeed`, slave modes, food policy toggle, and release).
- **Pain point**: After capturing a raider (`小圈子`), agents had no tool to set the Prisoner tab's interaction mode (`Recruit`, `Convert`, `ReduceResistance`, `Release`, `Execute`, `Enslave`, `HemogenFarm`) or food/medicine toggles, requiring manual UI clicks.
- **Goal**:
  - Expose current prisoner/slave guest settings (`interactionMode`, `exclusiveInteractionMode`, `getsFood`, `resistance`, `will`, `ideoCertainty`) in `get_pawn`.
  - Add `set_prisoner_mode(pawnId, interactionMode?, exclusiveInteractionMode?, getsFood?, release?)` supporting Core, Ideology, and Biotech (`HemogenFarm`).

### 17. [DONE v1.4.0] Uninstall & Reinstall Minified Buildings (`uninstall_building`, `install_building`)
- **Implemented**: Added `UninstallCommandService.cs` with `uninstall_building` (`Designator_Uninstall`) and `install_building` (`GenConstruct.PlaceBlueprintForInstall` for `MinifiedThing` and `PlaceBlueprintForReinstall` for spawned minifiable buildings).
- **Pain point**: Relocating existing beds, tables, stoves, sculptures, or workbenches currently forces `designate(deconstruct)` (wasting materials and losing Legendary/Masterwork quality), instead of minifying and reinstalling them.
- **Goal**:
  - Add `uninstall_building(buildingIds)` (`Designator_Uninstall`) and `install_building(minifiedThingId, x, z, rotation?)` (`GenConstruct.PlaceBlueprintForInstall`) so agents can renovate rooms and arrange sculptures/furniture cleanly.

### 18. [DONE v1.4.0] Bill Ingredient, Quality & HitPoint Filter Editing (`set_bill_filter`)
- **Implemented**: Exposed `ingredientFilter` summary (`summary`, `allowedDefCount`, `hpRange`, `qualityRange`, `specialFiltersOff`) in `ProductionReadService.SerializeBill`, and added `set_bill_filter` in `ProductionCommandService.cs` reusing `PolicyCommandService.ApplyThingFilterEdits`.
- **Pain point**: `add_bill_to_workshop` and `set_bill` cannot edit a bill's `ingredientFilter` (e.g., restricting a Stonecutting bill to Marble vs Slate only, allowing/disallowing human corpses at a Butcher Table, restricting `TableSculpting` to Bones, or setting quality/HP thresholds for smelting/burning tainted gear).
- **Goal**:
  - Expose bill ingredient filter summary in `get_bill`.
  - Add `set_bill_filter(billId, allow?, disallow?, allowAll?, disallowAll?, qualityRange?, hpRange?)` mirroring `set_storage` semantics.

### 19. [DONE v1.4.0] Medical Bills, Surgeries & Self-Tend (`list_medical_bills`, `add_medical_bill`, `cancel_medical_bill`, `set_medical_settings`)
- **Implemented**: Added `MedicalCommandService.cs` with `list_medical_bills` (active `Bill_Medical`s + available surgical/medical recipes & valid body parts), `add_medical_bill`, `cancel_medical_bill`, and 1-call `set_medical_settings` (`medicalCare` + `selfTend`).
- **Pain point**: `add_bill_to_workshop` only targets workbenches; agents cannot queue pawn medical operations (install prosthetics/bionics/medieval iron arm, extract hemogen, administer drugs, anesthetize, euthanize) or toggle `selfTend`.
- **Goal**:
  - Add `list_medical_bills(pawnId)` (active surgery bills + available medical recipes) and `add_medical_bill(pawnId, recipeDefName, bodyPart?)` / `cancel_medical_bill`.
  - Allow toggling `selfTend` and checking/updating `medicalCare` cleanly via `set_medical_settings` (or `set_pawn_assignment`).

### 20. [DONE v1.4.0] Apparel, Food & Drug Policy Editor (`list_policies`, `edit_policy`)
- **Implemented**: Added `PolicyCommandService.cs` with `list_policies` and `edit_policy` supporting create/rename/delete/setDefault, ThingFilter allow/disallow/HP/quality editing (Apparel, Food, Reading), and per-drug schedule editing (Drug).
- **Pain point**: `set_pawn_assignment` can only assign existing policies, not create or edit them (e.g., auto-dropping tattered `<51%` or tainted apparel, banning raw/insect/rotten food, or scheduling mood/combat drugs).
- **Goal**:
  - Add `list_policies(kind: "apparel" | "food" | "drug" | "reading")` and `edit_policy` (create, rename, allow/disallow defs/categories, set HP/quality ranges or drug schedule frequencies).

### 21. [DONE v1.4.0] Livestock Pen Markers & Auto-Slaughter (`set_pen_marker`, `get_auto_slaughter`, `set_auto_slaughter`)
- **Implemented**: Added `RanchCommandService.cs` with `set_pen_marker` (`CompAnimalPenMarker.AnimalFilter`), `get_auto_slaughter` (configs + live herd counts by species/sex/age), and `set_auto_slaughter`.
- **Pain point**: Ranching animals safely without TPS lag or starvation requires configuring pen marker animal filters and colony auto-slaughter caps, which currently have no MCP tools.
- **Goal**:
  - Add `set_pen_marker(buildingId, allow?, disallow?, allowAll?, disallowAll?)` and `get_auto_slaughter` / `set_auto_slaughter(animalDefName, maxTotal?, maxMales?, maxFemales?, maxMalesYoung?, maxFemalesYoung?)`.

### 22. [DONE v1.4.0] World Map Caravans & Odyssey Gravship Controls (`list_world_settlements`, `form_caravan`, `order_caravan`)
- **Implemented**: Added `CaravanCommandService.cs` with `list_world_settlements` (tradeable settlements with tile distances, active caravans, Odyssey `Building_GravEngine` status), `form_caravan` (`CaravanFormingUtility.StartFormingCaravan`), and `order_caravan` (`move`, `trade`, `visit`, `enter`, `stop`, `inspectGravship`).
- **Pain point**: `list_world` is currently read-only; agents cannot form trade/quest caravans, route them to settlements, or operate transport pods / Odyssey Gravships.
- **Goal**:
  - Add `list_world_settlements` / `form_caravan` / `order_caravan` (move, trade, enter map, reform) and basic Odyssey Gravship launch/landing inspection & commands.

---

## Wave 3.5 — Live v1.3.1 Bugfixes & Cat-Rescue / Room / Ability Additions

### 23. [DONE v1.4.0] Fix Two v1.3.1 Runtime Serialization / Save-Reload Bugs
- **Implemented**:
  - **Bug A**: Hardened `RiMCP/Source/Util/Json.cs` globally to serialize `Verse.TaggedString` as JSON strings, and converted `r.Label`, `roleChange.Label`, and `ritual.Label` explicitly via `.ToString()` in `RitualCommandService.cs`.
  - **Bug B**: Removed duplicate `pm.RegisterPlan(plan)` in `PlanCommandService.cs` (since `new Plan(color, pm)` already allocates a unique `Plan_N` via `UniqueIDsManager.GetNextPlanID()` and registers itself in `PlanManager`), guarded by `if (!pm.AllPlans.Contains(plan))`.
- **Bug A (`RitualCommandService.cs:253`)**: In `ActiveSummary()`, `Dto.Field("label", r.Label)` (and any `TaggedString` properties like `roleChange.Label` / `ritual.Label`) passes `Verse.TaggedString` directly into the JSON serializer, throwing `JsonSerializationException: Unsupported JSON value type: Verse.TaggedString` whenever `Dialog_BeginRitual` stays open.
  - **Fix**: Explicitly convert `TaggedString` values to `string` (`.ToString()` / `.RawText`) before passing to `Dto.Field`, and also harden `Dto.Field` / JSON serializer to handle `Verse.TaggedString` globally.
- **Bug B (`set_plan` duplicate unique load ID on save/load)**: Reloading a save containing plans created by `set_plan` logs `Exception registering Verse.Plan ... in loaded object directory with unique load ID Plan_N: An item with the same key has already been added.`
  - **Fix**: Ensure newly created `Verse.Plan` instances allocate unique IDs through `Find.UniqueIDsManager.GetNextPlanID()` (and check whether `PlanManager.AddPlan` already handles registration so IDs never collide on reload).

### 24. [DONE v1.4.0] Pawn Resurrection, Instant Heal & Pet/Pawn Spawn in Opt-In Editor Tools
- **Implemented**: Added `resurrect_pawn` (searches map corpses and `Find.WorldPawns.AllPawnsDead`, resets `Discarded` state on eaten/destroyed corpses via `ForceSetStateToUnspawned`, resurrects with `ResurrectionUtility.TryResurrect`, heals injuries, spawns at target cell, clears colonist death memories), `healAll` & `clearMentalState` on `edit_pawn`, and `spawn_pawn` (with optional faction, name, gender, age, and `Bond` + master assignment) — all gated behind `Editor / Dev tools`.
- **Pain point**: When our bonded cat `M` (`Cat5535`) was killed and eaten by an enraged Owlbear, `edit_pawn` could not locate dead pawns in `Find.WorldPawns.AllPawnsDead`, resurrect them, heal wounds, or spawn/swap pet species — forcing a manual cross-save XML transplant from `Autosave-8.rws` + `load_game`.
- **Goal** (all gated behind `allowEditorTools`, off by default):
  - Add `resurrect_pawn(pawnId, x?, z?, healAll?: true, clearDeathMemories?: true)` that searches both map corpses and `Find.WorldPawns.AllPawnsDead`, calls `ResurrectionUtility.TryResurrect` (or cleanly restores & spawns at `(x, z)` even when the corpse was destroyed/eaten), heals lethal injuries, and optionally removes `BondedAnimalDied` / `ColonistDied` memories from colonists.
  - Add `healAll?: true` and `clearMentalState?: true` options to `edit_pawn`.
  - Add `spawn_pawn(pawnKindDefName, x, z, faction?, name?, gender?, ageYears?, bondToPawnId?)` to spawn colony pets or custom pawns cleanly in-game without XML editing.

### 25. [DONE v1.4.0] Room Diagnostics & Stockpile Capacity / Unroofed Counters (`get_room`)
- **Implemented**: Added `RoomReadService.cs` (`get_room` by `(x,z)` or `roomId` with role, all `RoomStatDef` values, beds/tents, and temperature-control buildings) and enhanced `ZoneReadService.SerializeZone` for stockpiles with `occupiedCells`, `freeCells`, `unroofedCells`, and `roomTemperatureC`.
- **Pain point**: Diagnosing why our master bedroom was `可怕的多人宿舍 (-7)` (two leftover `ModernTent`s) or why herbs deteriorated in stockpiles (`zone:0:6` unroofed, warehouse at `31.4°C`) required manually cross-checking `get_environment`, `list_buildings`, `get_map_view(layers=["roof"])`, and `capture_screenshot`.
- **Goal**:
  - Add `get_room(roomId | x, z)` returning room stats (role, impressiveness, beauty, cleanliness, space, temperature, list of beds/tents making it a Barracks, and cooling/heating buildings).
  - Include `occupiedCells`, `freeCells`, `unroofedCells`, and `roomTemperatureC` directly in `list_zones` / `get_zone` for stockpiles so agents catch full, unroofed, or overheating storage instantly.

### 26. [DONE v1.4.0] Structured Ability / Psycast / Ideology Role Power Casting (`cast_ability`)
- **Implemented**: Added `include: ["abilities"]` + `psychicEntropy` summary to `PawnReadService` and `AbilityCommandService.cs` (`cast_ability` supporting self, thing/pawn `targetId`, `(x,z)`, and two-step destination cells).
- **Pain point**: Now that pawns hold Royalty Psylinks (`Yeoman` / Level 1+) and Ideology roles (`Leader` `WorkDrive`/`CombatCommand`, `Moralist` `Counsel` to erase bad mood memories!), inspecting cooldowns/psyfocus/neural heat and casting abilities on target pawns currently requires sifting through raw `list_gizmos`.
- **Goal**:
  - Add `include: ["abilities"]` to `get_pawn` returning structured ability entries (`defName`, `label`, `source` = Royalty/Ideology/Mod, `cooldownTicksRemaining`, `canCast`, `disabledReason`, `psyfocusCost`, `targetMode`).
  - Add `cast_ability(pawnId, abilityDefName, targetId?, x?, z?)` for clean 1-call psycasting, `WorkDrive`, `CombatCommand`, and `Counsel`!



