# Changelog

## 2.0.2

- SeneaL UI's build menu now shows Homestead tools and blueprints under **Categories → Homestead** automatically. Turning off that menu restores your saved **Hammer Menu Placement**.
- Fixed a brief flash of Homestead material icons before the InventorySlots container preview appeared.
- Removed **Blueprint Chest Timeout Minutes**. Empty Blueprint Chests no longer expire and still count toward your active chest limit. Dismantle unused chests to free up slots.
- The Blueprint Store now cleans up unreferenced draft files after 30 minutes, even if the old chest timeout was set to zero.

## 2.0.1

- Updated the package icon.
- Updated YamlDotNet to 18.1.2.

## 2.0.0

**Before updating from 1.x**, finish pending purchases and recover items from Price Barrels, Purchase Chests and Payout Chests. Dismantle Purchase Chests to reclaim deposits. These three store containers no longer load in 2.0. Back up your world and Homestead data, then update the server and all clients together. Keep the backup for downgrades, since 1.4.1 cannot read the new store transaction format.

### Build in stages

- Add materials and close the Blueprint Chest to build supported pieces from the ground up in 2 m bands. Missing supplies or crafting stations no longer block unrelated pieces. Station range is measured at the chest. Placing a missing station nearby can restart construction.
- Press `Alt + E` to collect missing materials and build with support checks. CraftFrom or AzuCraftyBoxes can supply nearby items. Opening the chest no longer pulls items, and the AzuCraftyBoxes Pull Mode setting has been removed.
- Press `Alt + E` when the chest already holds all remaining materials to finish without a support check. Required stations still apply. Unsupported pieces can collapse. Replace broken pieces by hand.
- The new chest has a sliding lid and its own sounds and effects. Add, split or take back unused materials in normal stacks. Counts show deposited and required amounts, with the largest shortages first. The order stays fixed while the chest is open.
- Hover to see missing materials in five columns. Adjust the rows and icon size in the client settings. InventorySlots takes over while its container preview is visible.

### Trade and organize blueprints

- Choose **Sell** in the Blueprint Store, pick a plan from the hammer grid and set its price. This replaces `Alt`-click listing and removes the Blueprint Store List Modifier Key setting.
- Preview and buy plans or withdraw earnings directly in the store. Payments come from your inventory. Reconnect to the same world with the same character to resume an interrupted transfer.
- Area Save lets you move and inspect a selection before naming it. Click again to open the save panel. Press `Esc` to return to the preview without losing the draft name.
- Drag thumbnails to reorder plans. The folder button opens the Blueprints folder directly. Edit `BlueprintOrder.json` to change the order or delete it to restore filename order without restarting.
- Previews skip duplicate detail levels and can merge more stone meshes. The hammer preview reuses chest position calculations. New configs use `0.4` for Preview Ghost Alpha. Existing values are preserved.

## 1.4.1

- Hold `Alt` and scroll up or down to cycle through larger or smaller rotation steps while placing a piece or blueprint. The list wraps both ways. Changing the step keeps the preview in place and preserves its rotation.
- The HUD shows the step in degrees. Hold `Alt` to see the division count. Area Save and Area Dismantle keep their resize controls.
- **Upgrading** — `Rotation Divisions` replaces `Rotation Step` under **04 - Placement Controls**. Old values do not carry over. To keep a fixed 5° step, enter `72` divisions per turn. Rebind `Alt` with `Rotation Step Modifier`.

## 1.4.0

- Set grid spacing separately for building and planting. New configs use 0.1 m for the hammer and blueprints, and 1 m for the cultivator. Your existing `Grid Size` setting still controls the hammer. The HUD and key hints show the spacing for the equipped tool.
- Cultivator previews follow the ground at the snapped position. Homestead checks planting conditions and reach there, and pauses its own snap while Groundwork controls the planting grid.
- Hold `Alt` with the arrow keys or `PgUp` / `PgDn` to move 5 m per press. Change the distance and modifier under **04 - Placement Controls**. The HUD highlights the distance while you hold the key.
- Config Manager now shows English and Korean section names, settings, descriptions and choices in the same order. Find HUD settings under **02 - Interface**, camera light offsets under **05 - Build Camera** and area repair under **06 - Area Tools**. Existing `.cfg` sections and keys stay in place.
- Translation packs can override individual entries. Personal translations in `BepInEx/config/Homestead.<language>.yml` take priority. Missing translations fall back to English.
- Updated the bundled ServerSync for Valheim 1.0.32. Remote clients now need a live server connection and synced admin status to use an admin-only Homestead tab.

## 1.3.13

- Updated Path of Valheiman support to use the player's active skill stats. Servers can now waive the build camera and area repair unlocks independently under `99 - Mod Compatibility`. Both requirements default to On. Homestead still sets both ranges.
- **Upgrading** — If you turned off `Require PoV Camera Node` under `05 - Build Camera`, turn it off again in the new section.
- Homestead now checks for the blueprint folder once per second while watching it. File changes still trigger notifications as they happen.

## 1.3.12

- Fixed the Dvergr circlet staying lit at zero durability when its light settings had never been changed. The light now goes out while the circlet is still equipped. Repairing it restores the light if its switch is on.

## 1.3.11

- Added the client-only `Hammer Menu Placement` setting. The dedicated Homestead tab is the default. With SeneaL UI, choose `CategoryFilter` to find all five tools and your saved blueprints under **Categories → Homestead**, including when DataForge manages the hammer layout.

## 1.3.10

- Fixed a repeated Blueprint Store error when joining a server before the client receives world data. Pending purchases keep their chest lock while waiting and resume with the original request when the same world is ready.

## 1.3.9

- Extended `Plan Preview Mesh Merge` to the blueprint held in the hammer before placing a construction chest. Eligible pieces share meshes and keep their original materials. Moving or rotating the preview reuses the merged meshes.
- Added the server-synced `Require PoV Camera Node` option under Build Camera. It defaults to On. Servers using Path of Valheiman can turn it off to allow the camera without Hugin's Flight. Homestead's tool, workbench and range settings still apply, and Area Repair keeps its own unlock requirement.
- Fixed false access errors in Rider when it loads game references using .NET Framework MSBuild.
- Updated the package description and README with preview mesh merging, hammer controls and optional mod integrations.

## 1.3.8

- Added client-only `Plan Preview Mesh Merge`, enabled by default, to combine eligible construction and Blueprint Store preview meshes in spatial groups. Material deposits update the affected groups without recreating the entire preview; disabling the setting restores individual rendering.
- Replaced `Preview Ghost Color` with `Preview Ghost Alpha`, defaulting to 0.8. Eligible unfinished construction pieces use depth-writing dithered transparency when mesh merging is enabled, while funded pieces retain their original materials. Store and crafting-station previews use full opacity.
- Added shader bundles for Windows, Linux and macOS, with a transparent-material fallback when the dither shader is unavailable.
- Added the configured look-at lock shortcut to the active Build Camera HUD and changed the default Grid Snap shortcut to F3. Existing saved Grid Snap bindings remain unchanged.
- Excluded Homestead tools, blueprint pieces and chests from the InventorySlots Codex when its exclusion API is available.
- Added optional CraftFrom material collection with priority over AzuCraftyBoxes, retaining per-source withdrawal, rollback and blueprint-container protection.
- Added recovery for paid Blueprint Store purchases that could not be saved locally, including reconnecting to the same world, without charging again. Hardened restoration of purchase records when ZDO data changes during rollback.
- Restored the original player eye origin when a patched Build Camera action throws, and consolidated blueprint decoding, chest activity tracking and circlet input updates while preserving their existing policies.

## 1.3.7

- Changed blueprint confirmation in vanilla Hammer mode / No Build Cost to skip recipe discovery and crafting station requirements with `Alt + E`. Station previews around the blueprint chest remain visible; DLC requirements, ward access, building limits and Blueprint Store prices are preserved.
- Restored the original material list, progress and piece preview behavior in free-build modes. Manual deposits and configured automatic material collection remain available, while confirmation can finish without the materials covered by each piece's vanilla free-cost setting.
- Simplified successful construction to consume deposited materials even in Hammer mode. Destroying an unfinished plan still returns its deposits, and interrupted or rejected confirmation keeps the plan and its deposits available.
- Extended isolated client/server checks for undiscovered recipes, missing workbenches, station visuals, empty and partially funded plans, ordinary-world requirements, store payments and Area Dismantle refunds.

## 1.3.6

- Added automatic vanilla Hammer mode / No Build Cost support for blueprints, including the separate No Craft Cost setting for applicable pieces. Recipe discovery, crafting station requirements, ward access, building limits and Blueprint Store prices are preserved.
- Updated material requirements and previews to follow world cost settings. Free construction no longer collects unnecessary materials from player inventories or nearby containers.
- Preserved previously deposited materials when construction becomes free. Unused deposits are returned on completion, with persistent retry records, duplicate-return protection and protection against further deposits or destruction while a return is pending.
- Updated Area Dismantle to follow vanilla's current world cost settings, suppressing material returns while the corresponding free-cost setting is enabled. Saved Path of Valheiman payment history still applies when refunds are enabled.
- Cancel and roll back confirmation if world cost settings change during construction. Added English/Korean status messages and original-game isolated client/server regression coverage for costs, access checks, deposits, refunds and store payments.

## 1.3.5

- Added optional Path of Valheiman compatibility: Hugin's Flight unlocks Homestead's Build Camera, and an effective repair-radius passive unlocks Homestead's Area Repair. Homestead controls the hotkeys, ranges, conditions, and repair costs; additional PoV repair-radius bonuses do not stack.
- Suppressed PoV's duplicate camera and mass-repair execution while compatibility is active, including when the Homestead feature is disabled. Basic single-piece repair remains available. Refunding the unlocking passives locks the features again and exits an active camera while preserving PoV's ordinary building-range bonuses.
- Fixed Area Dismantle refunds for PoV-discounted and free buildings by reading the original piece's saved payment, including unloaded pieces and worlds where PoV has since been removed.
- Excluded Homestead construction, price, purchase, and payout chests from PoV's nearby crafting materials. Blueprint confirmation retains its existing full-cost transaction without applying normal-build discounts or experience hooks.
- Added English/Korean unlock guidance and isolated client/dedicated-server regression checks against the supplied PoV 5.0.4 DLL. Integration checks API contracts rather than requiring an exact PoV version; full-mod multiplayer validation remains separate.

## 1.3.4

- Fixed Area Dismantle treating empty containers saved by Valheim 1.0.20 as containing items. Empty inventory payloads in formats 109 and 110 are now recognized.
- Kept protection for containers with contents, attached items, malformed data, or unsupported save versions, without changing dismantle permissions.
- Extended the isolated dedicated-server runtime checks to cover the new save format and unloaded container data.

## 1.3.3

- Added optional Clan 1.1.4 / API 6 support to Area Save when installed on both client and server, without adding creator modes. `OwnedOnly` and `OwnedAndCreatorless` now include current primary-clan Leader/Officer/Member creators, including offline players; Guest links do not authorize saving. The default remains `AllCreators`.
- Recheck creator access when saving a selected area and use the final allowed pieces for snap-point capture/consumption. Clan lookup failures preserve the existing own/creatorless policy. Area Dismantle and stored piece creators are unchanged.
- Skip build key-hint text updates while hints are hidden, retaining hint initialization and mouse-wheel icons.
- Consolidated status HUD expiration, inactive circlet cleanup, and price-draft chest restoration checks without changing display timing, cleanup order, or loaded/unloaded chest matching rules.

## 1.3.2

- Fixed ZenRedecorate Ctrl-click movement failing when started from repair mode and leaving the player stuck in its moving/encumbered state. Homestead now checks the source prefab before the movement preview exists; ZenRedecorate's normal carrying penalty and movement restrictions remain unchanged.

## 1.3.1

- Added optional Infinity Hammer position compatibility and the client-only `Position Control Priority` setting, shown first in Placement Controls and defaulting to `Homestead`. Select `InfinityHammer` to delegate ordinary hammer positioning; changes apply during play and existing saved settings are preserved.
- Prevented overlapping movement, offsets, and position-freeze commands between Homestead and Infinity Hammer. Homestead blueprints, area tools, and Store previews retain their own positioning; ordinary rotation and ComfyGizmo compatibility remain unchanged.
- Paused Homestead Grid Snap while Infinity Hammer owns positioning and has an offset or frozen position. HUD and key hints explain the pause and active position controls; snapping resumes when those offsets are cleared or priority returns to Homestead.
- Removed the numeric `X Axis Rotation` and `Z Axis Rotation` settings while retaining side-button rotation, copy, and reset controls. Grouped the remaining settings by grid, position, and rotation beneath Position Control Priority.
- Added the server-synced `Build Camera Tool Blacklist`, defaulting to `Hoe, Cultivator`. Blocked tools cannot enter Build Camera; switching to one exits the camera, restores placement distance, and hides camera guidance without disabling Grid Snap. Other mod-added building tools remain allowed unless listed by prefab name.
- Highlighted Grid Snap on/off and paused status in yellow in the status HUD.

## 1.3.0

- Restored Homestead Grid Snap and its guidance for cultivators, including setups without PlantEasily, while keeping ordinary hammer rotation and position offsets out of planting controls. Snapped placement still checks protected and no-build areas.
- Fixed PlantEasily placement-ghost exceptions during tool changes with an optional compatibility guard, without changing its planting grid or resource accounting.
- Added configurable local X/Z rotation with the two mouse side buttons plus the wheel (shown as Mouse4/Mouse5), `[` to copy an aimed-at piece's complete rotation without changing the selected piece, and `]` to reset all rotation axes. Bindings can be disabled with `None`; ordinary-piece rotation continues to defer to ComfyGizmo when installed.
- Combined area size, placement values and controls, Grid Snap, Build Camera conditions and ranges, area repair radius, and temporary circlet feedback in the upper-left status HUD. Removed the separate Build Camera hint above piece descriptions and kept repair piece descriptions vanilla.
- Replaced the client-only `Build Camera Tooltip` setting with `HUD Controls Help`, enabled by default. It controls HUD shortcut guidance independently of game key hints while retaining numeric status and repair information when disabled. The old setting is no longer read or migrated.
- Unified HUD shortcut labels as `key: action` with orange keys and native mouse-wheel icons. Set new-config HUD offsets to X=30 and Y=150, retaining the existing font size and saved position settings.
- Added the server-synced `Require Crafting Station` setting for entering Build Camera, enabled by default. Disabling it preserves comfort restrictions and ordinary building requirements. Corrected Korean workbench guidance to `작업대 필요`.
- Changed the Area Save Creator Mode default to `AllCreators`. Existing config values and server settings are preserved; Area Dismantle ownership restrictions are unchanged.

## 1.2.19

- Fixed unexpected cultivator rotation changes when resizing PlantEasily's planting grid with LB + D-pad or Right Ctrl + arrow keys, and after planting.
- Limited ordinary placement rotation, position offsets, X/Z tilt, grid snapping, and their key hints to hammer build tables so they no longer interfere with cultivators and other non-hammer tools. Blueprint, area-tool, and Build Camera controls remain unchanged.
- Restored the previous rotation step when leaving hammer placement and during session cleanup, without overwriting a later change made by another rotation mod.

## 1.2.18

- Added a one-line Build Camera hint above the build piece panel, showing the configured shortcut and current station, comfort, or active-state guidance even when key hints are disabled.
- Added the client-only `Build Camera Tooltip` setting, enabled by default and changeable during play. The hint follows the build panel and UI scale, supports English and Korean, and hides with the HUD or blocking menus.
- Positioned the camera hint above Groundwork's terrain-height guidance when both are visible, and shared condition refreshes with existing key hints to avoid duplicate station and comfort lookups.
- Updated the package dependency to BepInExPack Valheim 5.4.2351.

## 1.2.17

- Updated Homestead for Valheim 1.0.14, including the current controller-stick input signatures, and fixed returned blueprint materials being lost when Valheim rejects a stack merge after its inventory capacity check.
- Added the server-synced `Homestead Tab Access` setting. Servers can keep the tab available to everyone or show and activate Homestead hammer tools only for ServerSync administrators; existing network chests remain usable.
- Allowed any player to confirm a blueprint construction chest while preserving the original builder on completed pieces. Confirmations now obtain a renewable server reservation so concurrent attempts cannot build the same plan twice; the confirming player still supplies the existing requirements and optional material pull.

## 1.2.16

- Fixed newly saved blueprint snapshots becoming fully transparent after the Jotunn removal by restoring the shader-compatible narrow-perspective capture used by the former renderer while retaining the existing framing and transparent background.
- Detects and regenerates existing fully transparent blueprint snapshots when they are next loaded, preserves valid or custom icons, and prevents invalid snapshots from being attached to new Blueprint Store listings.

## 1.2.15

- Fixed dedicated-server interaction with blueprint plan and store chests when their network owner is the server, including InventorySlots setups with multi-user chest access disabled. Activity updates now use an authenticated, distance-checked RPC without transferring ZDO ownership.
- Restored Blueprint Store panels closer to their former Jotunn-backed presentation with an independent canvas, native Valheim fonts, sprites, materials, borders, scaling, and draggable panel behavior.
- Prevented mouse-wheel input over Blueprint Store panels from changing the player's camera zoom.
- Made normal blueprint placement and Alt-click store-listing placement mutually exclusive, and prevented Hammer-menu clicks from placing the previously active blueprint or listing chest.
- Removed the inherited workbench requirement when manually dismantling Homestead blueprint plan, price, purchase, and payout chests, matching their workbench-free placement behavior.

## 1.2.14

- Fixed blueprint plan chest placement from remote clients on dedicated servers by authenticating the creator through the requesting peer's current character ZDO instead of Valheim 1.0.7's unpopulated peer player-ID field. Host placement and the existing server-authoritative requester, distance, ownership, and platform-identity checks remain intact.

## 1.2.13

- Kept Homestead's five workflow tools and saved blueprints exclusively in the Homestead hammer tab instead of also showing them under Categories, Materials, Recent, or Favorites. The native repair action remains available in the Homestead tab.

## 1.2.12

- Added compatibility with Valheim 1.0.7, including its updated build menu, piece tables, inventory storage, terrain, equipment visuals, creator platform identities, and Harmony method signatures.
- Removed the Jotunn dependency. Homestead now owns its focused prefab registration, hammer tab, localization, UI controls, and blueprint icon rendering while retaining existing configuration, save formats, prefab names, and RPC contracts.
- Updated the bundled ServerSync implementation for Valheim 1.0.7 while preserving configuration identifiers, version checks, permissions, and connection message ordering.
- Protected unloaded containers and item/armor stands from Area Dismantle under the new storage format; unknown or malformed stored contents are conservatively skipped to prevent item loss.
- Kept the native repair action in the Homestead build tab, hid that tab for non-hammer tools, and retained Valheim's native mouse-wheel sprite in area-tool descriptions.

## 1.2.11

- Improved Area Save and Area Dismantle descriptions with Valheim's mouse-wheel icon, balanced icon spacing, and yellow/red selection guidance. Descriptions now use the empty material and crafting-station space while retaining the existing font settings, and restore the normal layout for other pieces.
- Removed the redundant Area Save/Dismantle key hint; configured controls remain unchanged.
- Reduced repeated blueprint bounds scans, status HUD string rebuilding, Dvergr circlet state parsing, and blueprint chest escrow parsing.
- Simplified Store preview state and material ownership to avoid redundant updates and overlapping material cleanup.
- Prevented long blueprint names from truncating listing IDs' random suffixes, and made new draft writes reject existing files instead of overwriting another listing's blueprint.
- Added an optional notification bridge for other mods, with bounded source payloads, main-thread checks, and world-session notification cleanup.
- Added regression checks for listing IDs, blueprint round trips, failed-write preservation, embedded resources, and circlet input guard ordering.

## 1.2.10

- Deferred Dvergr circlet input checks until an active, living local player has a valid circlet. Dedicated servers and inactive circlet updates no longer query gameplay UI, while cleanup and light synchronization remain unchanged.

## 1.2.9

- Replaced the assembly-qualified dynamic ImageConversion type lookup with a static Unity module reference while retaining reflection for image method compatibility.

## 1.2.8

- Removed the explicit Infinity Hammer Remove Anything patch ordering from Blueprint Snap Point dismantling.

## 1.2.7

- Changed Blueprint Snap Point authoring to follow Valheim's bound place and dismantle actions, removed redundant key text, and doubled marker visibility without changing its raycast behavior.
- Prevented Infinity Hammer's Remove Anything compatibility patch from dismantling the underlying piece before Homestead removes a targeted blueprint snap-point marker.

## 1.2.6

- Added an Open Homestead Folder action beside Blueprint Store in the Homestead hammer tab, opening the current client's resolved local data directory with mouse and gamepad support while preventing passive menu refreshes from launching it.

## 1.2.5

- Added a Blueprint Snap Point hammer tool, saved native snap points, vanilla source-snap cycling, and Grid Snap support during blueprint placement.
- Simplified Blueprint Store identity to PlayerId for ownership, offers, balances, notifications, and hidden listings while keeping listing limits grouped by normalized platform account; removed Identity Mode, Anonymous Notifications, and legacy identity fields.
- Moved persistent Homestead data to Valheim's save-data `Homestead/Blueprints`, `Homestead/PlanGhosts`, and `Homestead/Store` folders and removed the `ServerBlueprints` layer. Existing `BepInEx/config/Homestead` data is not migrated or read automatically.
- Embedded four default blueprint samples in the DLL; non-dedicated clients install them only when their `Blueprints` folder does not yet exist, and the loose packaged sample files were removed.
- Made the Homestead status HUD follow vanilla Ctrl+F3 visibility, changed the default Build Camera look-at-lock key to `N`, and removed the redundant blueprint placement key hint.

## 1.2.4

- Changed `Terrain Support = On` so future blueprint confirmations can restore saved support heights over existing terrain height edits within the blueprint support/feather footprint while preserving edits outside that footprint and existing terrain paint.
- Changed the default `Blueprint Terrain Support Feather Width` from 6m to 4m.

## 1.2.3

- Fixed Blueprint Store purchase, price, payout, and blueprint plan chests cloning an unrelated mod's identically named child object by creating them only from the canonical chest prefabs registered in the current `ZNetScene`.
- Added Build Camera compatibility with FirstPersonMode and Immersive First Person, suspending their camera overrides only while Build Camera is active and preserving the user's first-person state afterward.

## 1.2.2

- Hardened Blueprint Store purchase, price, payout, and blueprint plan chest placement by repairing missing current-scene prefab registrations, validating the spawned network view and ZDO, and rolling back invalid spawns instead of reporting false success.
- Fixed `hs_clearchests dry` and cleanup requests from dedicated-server administrators being rejected by an unreliable client-side admin check; the server remains authoritative for command permission.

## 1.2.1

- Reduced AzuCraftyBoxes compatibility overhead by resolving the installed plugin once, removing repeated assembly searches when absent, and avoiding a helper-array allocation in protected-container checks.
- Prevented blueprint directory watcher failures from repeatedly rescanning every blueprint; recovery now performs one full rescan after a successful reconnect, while idle watcher updates no longer allocate change lists or enter a lock.
- Limited blueprint chest map discovery to once per world and incrementally tracked newly created chests and owner changes for later map refreshes.

## 1.2.0

- Added snap-aware X/Z placement rotation that preserves native piece snapping, while deferring ordinary-piece rotation step, random rotation correction, and X/Z rotation to ComfyGizmo when it is loaded.
- Moved the Area Save/Dismantle uniform-scale modifier into Area Tools; placement nudging now uses arrows and PgUp/PgDn directly, and Position Adjust is client-only.
- Simplified Area Save/Dismantle piece descriptions and aligned displayed mouse button numbers with Valheim's one-based labels.
- Improved key hints with the active Grid Size, clearer Build Camera comfort requirements, and one-based Blueprint Store back-button labels.
- Prevented Blueprint Store preview placement input while menus or text fields are active.

## 1.1.10

- Made blueprint plan confirmation safer by validating transform and placement bounds, rolling back newly created pieces and Homestead terrain changes when possible, and reporting incomplete rollback instead of silently leaving partial work.
- Hardened Blueprint Store purchases by targeting the exact nearby purchase chest, rejecting changed prices, refunding deposits from dismantled unconfirmed purchase chests, and retrying completed blueprint saves during the current world session.
- Strengthened validated atomic blueprint and Store catalog writes, immediate persistence for important listing and offer changes, and recovery handling for failed purchase and withdrawal transactions.
- Prevented stale Store list, offer, preview, and plan-preview responses from replacing newer state; added request timeouts, bounded preview caches, and full-rescan recovery after blueprint directory watcher failures.
- Simplified duplicated Store, area-tool, blueprint-save, and Build Camera session state to reduce stale state and maintenance risk.

## 1.1.9

- Fixed Build Camera piece placement and dismantling actions emitting player-centered gameplay noise that could alert nearby AI, remove Resting, and immediately exit Build Camera.

## 1.1.8

- Added InventorySlots container-preview compatibility for Homestead blueprint and plan chests, showing their virtual missing-material requirements instead of misleading chest contents.
- Prevented InventorySlots from previewing Blueprint Store price-setting chests.

## 1.1.7

- Hardened Blueprint Store catalog persistence with validated writes, automatic backup recovery, and protection against corrupt or incompatible catalog versions.
- Expired and delisted listings now clean up related offers and unreferenced blueprint files after the catalog is safely saved.
- Fixed Store panels, locked previews, chest registries, build camera state, and blueprint caches carrying stale state across world changes.
- Added bounds for Store request and cache data, corrected timestamp ordering across time zones, prevented stale list/icon responses, and protected material totals from integer overflow.
- Simplified duplicated blueprint, terrain, input, Store, and session-lifecycle code to reduce maintenance risk.

## 1.1.6

- Added compatibility with My Little UI so Homestead blueprint store and plan chest hover hints keep their custom actions after container hover UI mods rewrite chest hover text.

## 1.1.5

- Fixed area repair tooltip text leaking onto veiled build pieces or empty build-menu slots when compatibility mods update the build HUD.

## 1.1.4

- Dvergr circlets now repair after other worn equipment instead of taking repair priority while equipped.
- Dvergr circlets are only considered repairable at 95% durability or lower, preventing tiny light-drain ticks from keeping the repair button focused on the circlet.

## 1.1.3

- Added area repair with base radius and comfort-scaled radius options.

## 1.1.2

- `Preview Ghost Color` now defaults to `#FFFFFF40` (RGBA 1, 1, 1, 0.25).
- Blueprint Store offer dialogs now prefill the seller's listed price.
- Build camera HUD distances now show one decimal place when needed.
- Large blueprint icons now keep extra front-visible layers so dense builds look less hollow.
- Homestead hammer tab now sorts saved blueprints by filename.
- Now the mod includes 3 blueprint samples.

## 1.1.1
- Blueprint, plan, station, and store preview ghosts now preserve source piece textures while applying the configured preview color.
- `Preview Ghost Color` now defaults to `#FFFFFFFF`, and store preview ghosts use the same preview color option as other blueprint ghosts.
- Added a safe text-input visibility fallback so Homestead no longer logs repeated errors when another mod patches `TextInput.IsVisible` before its UI is ready.

## 1.1.0

- Blueprint placement, preview, icon rendering, and store validation now ignore missing prefab entries and recipe-only prefabs without WearNTear, treating only Homestead-loadable WearNTear pieces as buildable entries.
- Lowered the default Preview Ghost Color alpha to 0.05 for subtler unfinished blueprint previews.

## 1.0.10

- Switched Homestead blueprints to the native `.blueprint` format with PlanBuild/Infinity Hammer-compatible metadata and simplified local blueprint handling. (No legacy support for hsbp.yml format. Regenerate your config and catalog.yml)
- Simplified Blueprint Store, build camera, area tool, Dvergr circlet, preview, and remote visual config options.
- Added comfort-scaled build camera distance, placement distance, and resource pickup range HUD support.
- Improved Blueprint Store upload/listing/purchase flows, icon limits, cleanup behavior, and RPC response handling.
- Refactored blueprint save/menu, hammer table, material escrow, price input, and store UI internals for lower duplication and easier maintenance.

## 1.0.9

- Improved Blueprint Store save safety, chest cleanup, RPC handling, and purchase completion VFX behavior.

## 1.0.8

- Added compat for VeildRecipes so that blueprint icon is not veiled.
- Minor config cleanup.

## 1.0.7

- Added compat to InventorySlots mod.
- Reduced minimum dgree of rotation to 0.5 from 1.
- Fixed initial rotation offset.

## 1.0.6

- Readme Fix.

## 1.0.5

- Removed ZoneSavior part.
- Added exclamation mark for the withdrawls.
- Added depth/width control with area save/dismantle.

## 1.0.4

- Changed default rotation step to 22.5%.
- Fixed blueprint store flickering for some clients.
- HUD now shows piece rotation too.

## 1.0.3

- Various optimizations and fix for dedi.
- Added localization file.

## 1.0.2

- Fixed VFX not showing up on dedi.

## 1.0.1

- Improved dedicated server compatibility for blueprint store, purchase, payout, and blueprint plan chest placement, including safer chest metadata setup and client-side placement VFX playback.
- Fixed blueprint store chest lookup edge cases, including purchase offer matching and registry fallback behavior, to avoid incorrect matches and large synchronous ZDO scans.
- Added PlayerId/SteamId-aware store identity handling for ownership, hidden listings, and debug diagnostics.
- Reduced server hitch risk in blueprint/store RPC paths by tightening payload handling, cooldowns, queue limits, and removing expensive fallback scans.
- Improved Homestead build-tool UX with throttled hammer/menu refreshes, better key hints, and reduced forced HUD rebuilds.
- Strengthened auto archive and zone bundle restore behavior, including safer eligibility diagnostics, creator handling, and terrain restore planning.

## 1.0.0

- Initial Release.
