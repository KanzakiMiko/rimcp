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

