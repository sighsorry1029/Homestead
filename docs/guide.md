# Homestead player guide

[Back to Homestead](../README.md)

## Saving and organizing plans

Equip a hammer and choose **Homestead → Area Save**. Scroll to rotate the selection. Hold `Alt` while scrolling to resize it, `Mouse4` to adjust depth or `Mouse5` to adjust width.

At the boundary, yellow marks pieces that will be saved and red marks pieces that will be skipped. Click once to inspect the selection. Move it away from the original with the arrow keys and `PgUp` / `PgDn`.

Click again to enter a name. Click **Save** or press `Enter`. Press `Esc` to return to the preview with your draft name. **Reset** clears the selection.

For modular builds, use **Blueprint Snappoint** to mark joints before saving. Only marks on selected pieces are saved. Equip the saved blueprint and aim at a snap point on an existing piece. The nearest marked joint lines up with it automatically.

Drag a plan to either edge of another thumbnail to change its position. Select **Open Blueprints Folder** to manage the files. Edit `BlueprintOrder.json` to change the order or delete it to sort by filename. The menu picks up changes without a restart.

## Working with a chest

Drag or `Ctrl`-click a stack to move it in either direction. Use `Shift`-click to split a stack. **Take all** returns unused materials in normal stacks. Anything that doesn't fit stays in the chest.

The chest shows the largest shortages first. The order stays fixed while you have it open. Hover over the closed chest to see what you still need.

### When building stops

- **Materials.** Opening a chest never collects supplies. Add materials and close it, or press `Alt + E` to collect missing items. If that fills the chest, this first press still checks support.
- **Crafting stations.** The chest must be inside each required station's range. Placing a missing station can restart work on a closed chest within 10 m of you. Your client must have network ownership of the chest for this automatic retry.
- **Support.** Homestead works upward in 2 m bands. Pieces can rest on terrain, existing structures or pieces built in the same step. Add supports if needed. Once all remaining materials and stations are available, `Alt + E` can finish the build without checking support. Unsupported pieces can collapse.

Each piece is built once. Replace broken pieces by hand. Dismantling the chest returns only unused materials.

Terrain restoration and free building require manual confirmation. In world Hammer mode, recipe and station checks are skipped. Supply materials for anything that still costs resources. Finishing consumes deposits. Store prices still apply.

## Trading blueprints

- **Sell** opens the hammer grid. Pick a design, set the price in items and choose **List for sale**. Press `Esc` in the grid to cancel.
- **Buy** shows your inventory and the asking price. **Preview** lets you inspect the build for free. Press `Esc` to return. **Confirm purchase** pays from your inventory and saves a copy. Equipped, upgraded and customized items are excluded.
- **Withdraw** lets you collect one item type or all proceeds. Anything that doesn't fit stays in your balance.

If a transfer is interrupted, reconnect to the same world with the same character to resume it.

## Camera and placement

- Press `B` with a hammer equipped. By default you need a nearby crafting station and at least 1 comfort. `N` locks the view on a point. Hoes and cultivators are excluded by default.
- Equip a Dvergr circlet. Press `L` to toggle its light. Hold `Shift` and use ↑ / ↓ for brightness or ← / → for range. A brighter or longer beam drains durability faster.
- Set **Grid Size** and **Cultivator Grid Size** separately under **04 - Placement Controls**. **Rotation Divisions** sets the steps per full turn. For example, 16 gives 22.5° and 8 gives 45°. Hold `Alt` and scroll to cycle through them.
- **HUD Controls Help** hides or shows the shortcut lines independently of Valheim's key hints. The numeric readout stays visible.

## Preview settings

In **07 - Blueprint**, **Preview Ghost Alpha** controls the opacity of pieces that still need materials in placed plans. It starts at `0.4`. Existing settings keep their saved value. **Plan Preview Mesh Merge** combines compatible meshes in hammer, chest and store previews.

**Blueprint Material Icon Rows** shows up to five missing materials per row. Set it to `0` to hide the icons. **Blueprint Material Icon Scale** changes their size.

## Server settings

Use the same Homestead version on every client and the host or dedicated server. Edit `BepInEx/config/sighsorry.Homestead.cfg`.

- **Homestead Tab Access** controls who sees the hammer tools. Existing chests remain usable.
- **Area Save Creator Mode** allows all creators by default. Restrict it to your own pieces or include pieces without a creator. This setting leaves Area Dismantle permissions unchanged.
- **Max Active Blueprint Chests Per SteamID** defaults to 5. Empty chests stay in the world and count toward the limit until you finish the build or dismantle the chest.
- **Terrain Support** is off by default. Restoring saved ground heights can overwrite terrain edits near the foundation. Back up your world before enabling it.

## Compatibility

- **SeneaL UI** — Open **Categories → Homestead** in its build menu. When you turn off the SeneaL build menu, your saved **Hammer Menu Placement** takes effect again.
- **InventorySlots** — Its container preview takes priority while visible. Otherwise Homestead displays missing materials.
- **CraftFrom / AzuCraftyBoxes** — `Alt + E` can collect missing materials from accessible nearby containers. CraftFrom takes priority when both are installed.
- **Clan** — With Clan on both client and server, restricted Area Save modes include current leaders, officers and members of your primary clan, even when the creator is offline. Guests are excluded.
- **Groundwork** — Its planting grid takes priority while active. Homestead resumes snapping afterward if enabled.
- **Infinity Hammer** — Use **Position Control Priority** to choose which mod moves ordinary pieces. Homestead keeps control of its area tools and blueprints.
- **ComfyGizmo** — Gizmo handles rotation for ordinary pieces. Homestead still rotates blueprints and area tools.
- **Path of Valheiman** — By default, unlock Hugin's Flight for the build camera and a repair-radius passive for area repair. Homestead sets the ranges. Servers can waive either requirement in **99 - Mod Compatibility** with **Require PoV Camera Node** or **Require PoV Area Repair Node**. If you disabled the camera requirement under Build Camera, set it to **Off** in the new section.
- **AreaRepair** or **AzuAreaRepair** takes over area repair. **Circlet Extended** takes over the circlet light.

Homestead's build camera is adapted from [Azumatt's BuildCameraCustomHammersEdition](https://github.com/AzumattDev/BuildCameraCustomHammersEdition). Turn off Homestead's build camera if you use the standalone version.
