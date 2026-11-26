# Homestead

Save a Valheim build as a blueprint, rebuild it with friends, or sell a copy for materials. Equip your hammer and open the **Homestead** tab to get started.

![A Viking beside a timber house in the Meadows](https://i.ibb.co/S4V2z9pS/Screenshot-2026-05-31-160539.png)

*Try a sample blueprint from the hammer tab, or save a house of your own.*

## Save and rebuild

![The Homestead tab in the hammer’s build menu](https://i.ibb.co/FL5GVNbn/01-hammertab.png)

*Your area tools, the Blueprint Store, and your saved blueprints share one hammer tab.*

![Selecting buildings with the Area Save rectangle](https://i.ibb.co/qM3Bkd39/areasave.gif)

*Choose **Area Save**, fit the rectangle around the build, and click. Give the blueprint a name and save it.*

![A blueprint preview and its construction chest](https://i.ibb.co/Wpnhwd60/blueprintbuild.gif)

*Place a saved blueprint and deposit the listed materials in its chest. Anyone who meets the recipe and station requirements can aim at the chest and press `Alt + E` to finish the build.*

![Marking snap points on a building before saving it](https://i.ibb.co/JwDN0kMx/snappoints.gif)

*For a section you want to join to another build, mark its connection points with **Blueprint Snappoint** before using Area Save.*

**World Hammer mode** skips recipe and station checks. The chest still shows the materials and nearby station previews. Only deposit materials for pieces that still cost resources under your world settings, then press `Alt + E`. Finishing a plan consumes any deposits. Dismantling an unfinished plan returns them. Ward access, DLC requirements, and building limits still apply.

## Trade blueprints

![Setting up a blueprint listing at a price barrel](https://i.ibb.co/Pv4LZnKm/blueprintstore.gif)

*To sell, hold `Alt` and left-click a saved blueprint in the hammer menu. Place the price barrel, set your price in items, and confirm with `Alt + E`.*

![Blueprint Store listings and offers](https://i.ibb.co/Y7QdKQ7P/store.png)

*Preview a build or make an offer in the **Blueprint Store**. Sellers can accept or decline, and buyers get a notification.*

![Paying at a purchase chest and collecting a seller payout](https://i.ibb.co/qYddZS39/buyandwithdraw.gif)

*To buy, place the purchase chest, deposit the agreed price, and press `Alt + E`. Sellers withdraw their earnings through payout chests. Store prices also apply in Hammer mode.*

If a purchase fails to save locally, Homestead retries without charging again, even after you rejoin the same world with the same character and account. This applies to new purchases when both client and server support recovery.

## Work on a build

![Area Dismantle highlighting pieces in a rectangular selection](https://i.ibb.co/Qjz7SDZg/dismantle.gif)

*Use **Area Dismantle** to remove pieces you built. Homestead skips its own chests, containers with items, and occupied stands. Pieces that are free under the current world settings return no materials.*

![Moving the detached build camera with the Dvergr circlet light](https://i.ibb.co/ymQJrHRd/buildcamera.gif)

*With your hammer equipped, press `B` to move the build camera and `N` to lock its view on a point. By default, entering camera mode requires a nearby crafting station and at least 1 comfort.*

| While using | Default controls |
| --- | --- |
| Area Save or Area Dismantle | Scroll to rotate. Hold `Alt` while scrolling to resize, `Mouse4` for depth, or `Mouse5` for width. |
| Placement preview | Arrow keys nudge horizontally. `PgUp` / `PgDn` adjust height. `F3` toggles grid snap for pieces and blueprints. |
| Ordinary hammer piece | Hold `Mouse4` or `Mouse5` and scroll to tilt on X or Z. `[` copies the aimed-at piece’s rotation and `]` resets it. |
| Equipped Dvergr circlet | `L` toggles the light. Hold `Shift` and press ↑ / ↓ for brightness or ← / → for range. |

Select the hammer’s **Repair** tool to see your area repair radius in the HUD. At the default settings, cozy comfort lets you repair several nearby pieces at once.

## Setup and compatibility

Install Homestead and its BepInEx dependency on each player’s client and on the multiplayer host or dedicated server. Use the same Homestead build on both ends.

Choose **Open Homestead Folder** in the hammer tab to find your local `Blueprints` folder. Settings are in `BepInEx/config/sighsorry.Homestead.cfg`. By default, everyone can use the tab, and **Area Save** can include pieces from any creator. Server owners can change **Homestead Tab Access** and **Area Save Creator Mode**.

- **CraftFrom / AzuCraftyBoxes** can pull missing construction materials from nearby containers. **AzuCraftyBoxes Pull Mode** defaults to pulling on confirmation. Homestead uses CraftFrom first when installed.
- **Clan** lets the restricted Area Save modes include builds by members of your primary clan. Dismantling still follows individual ownership.
- **Infinity Hammer / ComfyGizmo** can handle placement controls. Choose who moves ordinary pieces with **Position Control Priority**. With ComfyGizmo installed, use its rotation controls.
- **Path of Valheiman** unlocks the build camera through **Hugin’s Flight** and area repair through its repair-radius passive. Dismantling respects the original piece’s saved building discount.
- **Circlet Extended** handles the circlet when installed.

[Changelog](https://github.com/sighsorry1029/Homestead/blob/main/Thunderstore/CHANGELOG.md) · [Compatibility notes (Korean)](https://github.com/sighsorry1029/Homestead/blob/main/COMPATIBILITY.md)

Build camera adapted from [Azumatt’s BuildCameraCustomHammersEdition](https://github.com/AzumattDev/BuildCameraCustomHammersEdition).
