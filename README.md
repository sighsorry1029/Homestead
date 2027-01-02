# Homestead

Save a building with your hammer, rebuild it with friends and trade copies in the Blueprint Store.

![A timber hall rises from its blueprint as the player supplies materials in stages](https://raw.githubusercontent.com/sighsorry1029/Homestead/main/docs/media/build.gif)

*Add materials and close the chest to build supported pieces from the ground up.*

![Dragging a saved hall into the first blueprint slot on the Homestead hammer tab](https://raw.githubusercontent.com/sighsorry1029/Homestead/main/docs/media/hammer.gif)

*Drag to reorder your blueprints. The folder button opens your blueprint files.*

| Area Save | Area Dismantle |
| --- | --- |
| ![Selecting a hall, moving its preview aside and saving all 236 pieces as Meadow Hall](https://raw.githubusercontent.com/sighsorry1029/Homestead/main/docs/media/select.gif) | ![Dismantling the deck and then the hall behind it, one section at a time](https://raw.githubusercontent.com/sighsorry1029/Homestead/main/docs/media/dismantle.gif) |
| Check the preview, name your plan and click **Save**. | Dismantle your own pieces one section at a time. |

| Blueprint Snappoint | Blueprint Chest |
| --- | --- |
| ![Marking six joints on a deck and snapping the saved section onto an existing beam](https://raw.githubusercontent.com/sighsorry1029/Homestead/main/docs/media/snap.gif) | ![The drawing board slides up to open the chest](https://raw.githubusercontent.com/sighsorry1029/Homestead/main/docs/media/chest.gif) |
| Mark joints before saving. Aim at a beam to snap the next section into place. | Press `E` to add or take back materials. |

![A chest holding 96 of 436 wood, 3 of 5 stone and 1 of 4 deer hides](https://raw.githubusercontent.com/sighsorry1029/Homestead/main/docs/media/materials.png)

*Each slot shows stored / needed. **Place stacks** adds only what's missing.*

![Blueprint Store listings with item prices, sellers and buttons to buy or make an offer](https://raw.githubusercontent.com/sighsorry1029/Homestead/main/docs/media/store.png)

*Preview a design, buy a copy or offer other items. You supply the building materials.*

| Build Camera | Dvergr Circlet |
| --- | --- |
| ![Orbiting a fixed point on the hall, then placing and removing a banner from the build camera](https://raw.githubusercontent.com/sighsorry1029/Homestead/main/docs/media/build-camera.gif) | ![The build camera lights the doorway and roof of a timber hall at night](https://raw.githubusercontent.com/sighsorry1029/Homestead/main/docs/media/camera.gif) |
| Press `B` to build from the air. Press `N` to keep a point in view as you fly around it. | Equip a Dvergr circlet and press `L` to light your work as the camera moves. |

![The hammer HUD shows offsets, a 22.5 degree rotation step, a 0.1 m grid and camera ranges at comfort 3](https://raw.githubusercontent.com/sighsorry1029/Homestead/main/docs/media/hud.png)

*Turn off **HUD Controls Help** to hide shortcuts and keep the numeric readout.*

## Build your first blueprint

Install BepInExPack and Homestead. Use the same Homestead version on all clients and the host or dedicated server.

1. **Pick a plan.** Open **Homestead** in the hammer menu. Try a sample or copy a building with **Area Save**. For Area Save, click once to inspect the selection and again to name it. Press `Enter` to save.
2. **Place the chest.** Select the blueprint, position the preview and click. Keep the chest within range of the required crafting stations.
3. **Build in stages.** Deposit materials and close the chest. If work stalls, check supplies, station range and structural support.

The chest prompt tells you what `Alt + E` will do.

- **Collect materials and build** takes missing items from your inventory and checks support.
- **Finish remaining pieces** skips the support check if the chest is already fully stocked. Unsupported pieces can collapse.

## Hammer controls

| Action | Default controls |
| --- | --- |
| Move | Arrow keys and `PgUp` / `PgDn` move 0.5 m. Hold `Alt` for 5 m. |
| Grid snap | `F3` toggles the grid. Spacing starts at 0.1 m for hammers and 1 m for cultivators. |
| Rotate | Scroll to turn. Hold `Alt` and scroll to change the rotation step. |
| Tilt a piece | Scroll with `Mouse4` for X or `Mouse5` for Z. Press `[` to copy rotation or `]` to reset. |
| Resize an area | Scroll with `Alt` for both dimensions, `Mouse4` for depth or `Mouse5` for width. |
| Build camera | `B` toggles the camera. `N` locks the view. Start near a crafting station with at least 1 comfort. |
| Area repair | Use **Repair** while cozy to fix nearby pieces. |

## Blueprint Store

Open **Homestead → Blueprint Store**. Choose **Buy → Preview** to inspect a design before paying.

To sell, choose **Sell** and pick a blueprint in the hammer grid. Set a price in items and select **List for sale**. Use **Withdraw** to collect earnings.

## Settings

Edit `BepInEx/config/sighsorry.Homestead.cfg`.

- **Preview Ghost Alpha** defaults to `0.4` for pieces still missing materials in placed blueprints.
- **Terrain Support** is off by default. Enabling it can overwrite terrain edits around foundations.

## Compatibility

- **SeneaL UI** — Its build menu automatically shows your tools and blueprints under **Categories → Homestead**.
- **InventorySlots** — Its container preview replaces the material icons while visible.
- **CraftFrom** or **AzuCraftyBoxes** — `Alt + E` can also collect from nearby containers you can access.

[Player guide](https://github.com/sighsorry1029/Homestead/blob/main/docs/guide.md) · [Server settings](https://github.com/sighsorry1029/Homestead/blob/main/docs/guide.md#server-settings) · [More compatibility notes](https://github.com/sighsorry1029/Homestead/blob/main/docs/guide.md#compatibility)
