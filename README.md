# Homestead

Save a build as a blueprint and rebuild it with friends using a shared material chest. Trade copies for items in the Blueprint Store.

![A timber house with a thatched roof in the Meadows](https://i.ibb.co/S4V2z9pS/Screenshot-2026-05-31-160539.png)

*Try a sample house or save your own design.*

![The Homestead hammer tab with area tools and blueprint thumbnails](https://i.ibb.co/FL5GVNbn/01-hammertab.png)

*Your tools and blueprints share one hammer tab.*

| Save a build | Rebuild it |
| --- | --- |
| ![Area Save rectangle around a building](https://i.ibb.co/qM3Bkd39/areasave.gif) | ![Blueprint preview and its construction chest](https://i.ibb.co/Wpnhwd60/blueprintbuild.gif) |
| Yellow pieces are saved. Red pieces are skipped. | The chest lists the materials you still need. |

| Join sections | Clear an area |
| --- | --- |
| ![Marking snap points on a building](https://i.ibb.co/JwDN0kMx/snappoints.gif) | ![Area Dismantle highlighting a group of pieces](https://i.ibb.co/Qjz7SDZg/dismantle.gif) |
| Mark joints with **Blueprint Snappoint** before saving. | **Area Dismantle** removes eligible pieces you built. |

![Blueprint Store showing listings, item prices and offers](https://i.ibb.co/Y7QdKQ7P/store.png)

*Preview a build, buy a copy or make an offer.*

| List a blueprint | Collect a purchase or payout |
| --- | --- |
| ![Setting an item price at the blueprint price barrel](https://i.ibb.co/Pv4LZnKm/blueprintstore.gif) | ![Paying at the purchase chest and withdrawing earnings](https://i.ibb.co/qYddZS39/buyandwithdraw.gif) |
| `Alt` + left-click a blueprint, place its price barrel and set a price. Confirm with `Alt + E`. | Pay at the purchase chest with `Alt + E`. Sellers collect the items from a payout chest. |

![Detached build camera lighting a work area with a Dvergr circlet](https://i.ibb.co/ymQJrHRd/buildcamera.gif)

*Light your work area with an equipped Dvergr circlet.*

## Build your first blueprint

Install Homestead and BepInExPack with your mod manager. In multiplayer, every player and the host or dedicated server need the same Homestead version.

1. **Save.** Open **Homestead → Area Save** in the hammer menu. Scroll to rotate. Hold `Alt` while scrolling to resize, `Mouse4` for depth or `Mouse5` for width. Click and name your blueprint.
2. **Place.** Select your blueprint. Nudge it with the arrow keys, adjust height with `PgUp` / `PgDn`, or toggle grid snap with `F3`. Click to place the construction chest.
3. **Build.** Fill the chest with the listed materials. Anyone who meets the recipe and station requirements can aim at it and press `Alt + E`. Dismantling an unfinished plan returns its deposits.

**World Hammer mode** skips recipe and station checks. Only pieces that still cost resources need materials. Finishing consumes any deposits. Store prices still apply.

## Hammer controls

| Action | Default controls |
| --- | --- |
| Move a preview | Use the arrow keys or `PgUp` / `PgDn`. Hold `Alt` to move 5 m per press. |
| Toggle grid snap | Press `F3`. Set hammer and cultivator spacing separately under **04 - Placement Controls**. |
| Change rotation step | Hold `Alt` and scroll while placing a piece or blueprint. The HUD shows the angle and, while held, the number of divisions per turn. |
| Tilt an ordinary piece | Scroll with `Mouse4` for X or `Mouse5` for Z. |
| Copy rotation | Aim at a piece and press `[`. Press `]` to reset. |
| Build camera | `B` toggles the camera. `N` locks the view on a point. Entry requires a nearby crafting station and 1 comfort by default. |
| Dvergr circlet | `L` toggles the light. Hold `Shift` and press ↑ / ↓ for brightness or ← / → for range. |
| Area repair | Use **Repair** while cozy. The HUD shows the repair radius. |

## Files and server settings

**Open Homestead Folder** leads to your local `Blueprints` folder. Edit settings in `BepInEx/config/sighsorry.Homestead.cfg`.

- **Access.** Everyone can use the tab and save pieces from any creator by default. Admins can restrict **Homestead Tab Access** and **Area Save Creator Mode**.
- **Empty chests.** They expire after 30 minutes of inactivity by default. Set **Blueprint Chest Timeout Minutes** to `0` to keep them.
- **Terrain Support.** Enable this to restore saved ground heights when a build is confirmed. It can overwrite terrain edits around the foundations.

## Compatibility

- **SeneaL UI** users can choose **02 - Interface → Hammer Menu Placement → Category Filter** in Config Manager. Open **Categories → Homestead** in the build menu. The dedicated tab remains the default.
- **Groundwork** takes priority while its planting grid is active. Homestead resumes snapping when you leave that mode if grid snap is on.
- **CraftFrom / AzuCraftyBoxes** can pull missing materials from accessible nearby containers on confirmation. CraftFrom takes priority.
- **Clan** allows restricted Area Save modes to include full members of your primary clan. Guests are excluded.
- **Infinity Hammer** users choose which mod moves ordinary pieces with **Position Control Priority**.
- **ComfyGizmo** controls rotation for ordinary pieces. Homestead still controls blueprint and area tool rotation.
- **Path of Valheiman** requires Hugin's Flight for the build camera and a repair-radius passive for area repair by default. Servers can waive either requirement under **99 - Mod Compatibility** with **Require PoV Camera Node** or **Require PoV Area Repair Node**. Homestead controls both ranges. If your server previously turned off the camera node requirement under Build Camera, set it to **Off** in the new section.
- **AreaRepair** or **AzuAreaRepair** takes over area repair. **Circlet Extended** takes over the circlet light.

Homestead's build camera is adapted from [Azumatt's BuildCameraCustomHammersEdition](https://github.com/AzumattDev/BuildCameraCustomHammersEdition). Turn off Homestead's build camera if you use the standalone version.

[GitHub repository](https://github.com/sighsorry1029/Homestead)
