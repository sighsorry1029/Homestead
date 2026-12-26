# Blueprint chest

The network name remains `piece_chest_wood_blueprint`. The registered object comes from this bundle. It has no runtime dependency on the wood chest or a vanilla effect prefab. It is placed through the blueprint tool and is deliberately absent from the normal Hammer piece list.

## Rebuild

From the repository root, run `./assets/BlueprintChest/Build.ps1` in PowerShell with Unity 6000.0.61f1 and its Windows, Linux and macOS build modules. The script accepts `-Unity`, `-Template`, `-GameManaged` and `-Targets Win64,Linux64,OSXUniversal`. It creates a reusable editor project under `artifacts/DraftingChest/Unity61`. The ValheimTemplate assembly references and the original game DLL must match Valheim 1.0.32 b27032906. They are editor inputs only.

The Unity build writes three LZ4 bundles under `Bundles`. A normal Homestead build embeds the prebuilt files as `Homestead.BlueprintChest.<platform>.bundle` and needs no Unity editor. Do not install the bundles separately. Rebuild all targets after editing the model, game component layout, shaders or audio.

## Art and behaviour

- The reference for scale, damage and interaction was `Valheim-1.0.32-b27032906/Assets/GameObject/piece_chest_wood.prefab`, including `New/woodchest`, the open and closed top and the snow cover. The new model follows the approved sloped drafting chest concept. Its front faces local −Z and its origin is on the floor.
- `ChestMesh`, `ChestPaint` and `ChestIcon` generate the meshes, a point-filtered 512² atlas and a 128² sprite at authoring time. The body, drawing board and stays share one material. The atlas alpha channel marks the ink lit by the remaining material balance.
- The Container toggles two fixed rail stops, `Bench/Closed` and `Bench/Opened`. The closed stop owns the original lid collider and snow. On clients the front pin of `Bench/Board` travels along the rails in 0.46 seconds. Its underside socket and the two fixed-length iron stays determine the tilt. The animation reverses from its current position and stops updating at rest. The hammer preview only copies the body and closed board.
- `BuildChest` serializes the persistent ZNetView, Piece, Container, WearNTear, colliders and five event effects on `assets/chest/piece_chest_wood_blueprint.prefab`. Runtime registration supplies the configured row count, localized labels and plan anchor. The anchor keeps using the existing blueprint ZDO fields.
- The wood and ink particles use `Flecks.shader`. Each effect owns its positional audio and lasts through its longest clip at minimum pitch. Deposit and Finish can outlive the chest. Dedicated servers keep the networked piece and colliders without spawning the effects.
- On final completion, `Finish.prefab` plays a single impact at the saved chest position. `Completion.shader` draws a short white-blue flash and a horizontal expanding wave. Radial streaks and drifting ink flecks fade within a second. The effect owns no network object, camera shake or real-time light.

## Sound sources

`Build.ps1` copies 20 OGG files from the read-only Valheim 1.0.32 b27032906 reference and the selected `Audio/FinishAir.wav` mix into the Unity project. Use `-AudioSource` to specify another location for the reference project's `Assets/AudioClip` directory. Unity imports the files into the same bundle as the chest. The game needs neither the reference directory nor the original effect prefabs.

| Action | Reference prefab | Clips and playback |
| --- | --- | --- |
| SetDown | `sfx_build_hammer_wood` | `UI_Build_Wood_01…05` |
| Deposit | `sfx_build_hammer_wood` | Shares SetDown clips and volume (0.9) at higher pitch |
| Unlatch / Close | `sfx_chest_open` / `sfx_chest_close` | `Obliterator_Hatch_Open_01…03` / `Obliterator_Hatch_Close_01…03` |
| Knock | `sfx_wood_hit` | `Crash_WoodBeam5_1` at the upper end of the original volume range (0.4) |
| Collapse | `sfx_wood_destroyed` | `UI_Build_Wood_Break_M_01…04`, ZSFX volume range 1–1.2 |
| Finish | Air burst (candidate 02) | `FinishAir.wav` at volume 1 and pitch 1, without delay |
| Trade | `sfx_gui_sell` | `Pickup_Coins01…04`, pitch 0.9–1, volume 0.5 |

Each world sound uses the game's ZSFX component and the SFX mixer. The store uses a single 2D GUI source and picks one coin clip for each newly saved purchase or settled nonempty withdrawal.

The 0.89-second completion mix uses three clips from the same reference. All layers start together. The mix uses 50 ms RMS for relative levels, with fades and peak limiting before export. The builder imports the finished 44.1 kHz mono WAV as PCM.

| Source | Trim from start | Speed | Relative level | Passband | Duration |
| --- | --- | --- | --- | --- | --- |
| `Magic_Poof3` | 43 ms | 1.14× | 0 dB | 54–9000 Hz | 890 ms |
| `Magic_AiryHit1` | 40 ms | 0.93× | −2.4 dB | 85–12200 Hz | 820 ms |
| `Whoosh_TossObject1` | 42 ms | 1.21× | −4 dB | 80–2600 Hz | 310 ms |
