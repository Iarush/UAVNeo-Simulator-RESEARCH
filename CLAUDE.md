# UAVNeo Simulator: custom drone frames and real flight physics

Unity (6000.4.5f1) drone simulator used by students, in `UAVSim/`. This fork adds two things to the original UAVSim:

- **Custom frame import.** A student imports their own `.stl` frame and flies it: CAD file in, physically plausible custom quadcopter out. It should fly the way that physical frame would, given its geometry, material, and where the motors, battery and electronics sit.
- **PX4-style flight** for every drone, including the default one and all labs.

How an import works: the menu's import panel sends the STL path, a density and the mass nodes over UDP to a local Python service. The service returns centre of mass, principal moments, inertia rotation and arm length. `CustomFrameLoader` applies them to the `Rigidbody`, swaps in the mesh and moves the propellers.

What the student should get:

1. On the import panel they browse to an `.stl` and enter a density, or pick a saved preset, then fill in type, position and mass for each node (4 motors plus any battery, flight controller and companion computer).
2. **Build Drone** validates everything and computes the mass properties. **Back**, then **Begin**, flies the frame. Begin is the only route to flight.
3. The drone hovers stably at sensible throttle and responds to roll, pitch and yaw as its mass distribution predicts.
4. Any failure (service down, bad STL, invalid layout) logs a clear reason and flies the default drone. It never crashes or flies a broken model.

## Constraints

- **The mass-service wire protocol is locked on both sides.** `CustomFrameLoader.NodeType` is part of it: reordering or inserting a value silently changes the bytes sent.
- **Get the owner's approval before editing `CustomFrameLoader.cs` or changing flight behaviour in `Flight.cs`.** The first is the whole import pipeline and the only protocol implementation; the second flies every drone in every lab.
- **`send_pcmd` keeps its meaning.** Labs, the autograder and races depend on it, and it always flies the PX4 defaults, whatever the tuning sliders say.
- **UI GameObjects are hand-built in the Unity Editor.** Scripts only read, write or `SetActive` existing objects, and never `Instantiate` or `Destroy` a UI object. Expose `public` fields for Inspector assignment and wire buttons through `On Click ()`. A UI built at runtime (`CustomDroneBuilderUI.cs`) failed with `MissingReferenceException`s, duplicate objects and empty panels; that script is orphaned, so don't revive it.
- **Quadcopters only**, in an X layout: exactly 4 motors, one per quadrant. Plus, hex and octo layouts are out of scope.
- **Also out of scope, so don't add or suggest:** a mesh preview (preview camera, `RenderTexture`, picking collider), click-to-place or raycasting, marker objects, and renaming, deleting, exporting, importing or sharing presets.
- **Don't edit or commit in the separate MassCompose repo.** Its service scripts have an in-repo copy, which is the one Unity runs; make Python changes there.

## Coordinates

Node positions and the STL are in the CAD frame: Z-up, right-handed, +X right, +Y forward. Nodes are in **metres**; STL files are in millimetres. Unity is Y-up, left-handed, +Z forward. The conversion is the axis swap `(x, y, z) → (x, z, y)`, and it always goes through `StlMeshLoader`.

## Where things are

Detailed notes in `.claude/rules/` load when you open a matching file. Read the one you need directly if you are planning before opening code.

| Area | Main files (under `UAVSim/Assets/`) | Notes |
|---|---|---|
| Import pipeline, protocol, coordinates | `Scripts/Drone/CustomFrameLoader.cs`, `StlMeshLoader.cs`, `MotorQuadrants.cs`, `PropellerSpin.cs` | `.claude/rules/custom-frame-import.md` |
| Flight model and tuning sliders | `Scripts/Drone/Flight.cs`, `FlightConfig.cs`, `FlightTuning.cs`, `StickAccelerationXY.cs`, `StreamingAssets/Flight/` | `.claude/rules/flight-model.md` |
| Import panel, node table, presets | `Scripts/UI/ImportPageUI.cs`, `NodePlacementUI.cs`, `MainMenu.cs`, `Scripts/Drone/DronePresetStore.cs` | `.claude/rules/import-panel.md` |
| Python service, bundle, auto-launch | `MassService~/mass-properties/`, `Scripts/Drone/MassServiceLauncher.cs`, `Scripts/Editor/MassServiceBuildStep.cs` | `.claude/rules/mass-service.md` |
| PlayMode tests | `Tests/PlayMode/` | `.claude/rules/playmode-tests.md` |
| Python lab interface | `Scripts/NonMonoBehavior/PythonInterface.cs` | `README.md`, "Python Interface" |

History, measurements and the reasons for past decisions are in `DEVLOG.md`. Specs are in `.plans/`; audits and the lab regression report are in `docs/`. Those files describe the project as it was on their date, so check the code before relying on them.

## Running tests

Use the Unity CLI with the Editor closed, not Unity MCP (owner decision):

```
"C:\Program Files\Unity\Hub\Editor\6000.4.5f1\Editor\Unity.exe" -batchmode -projectPath UAVSim -runTests -testPlatform PlayMode -testFilter <regex> -testResults <xml> -logFile <log>
```

- Run about 5 tests per batch and one Unity at a time: a run grows to 4–6 GB of memory over repeated scene loads.
- `-testCategory "!Sweep"` skips the slow stability sweep.
- Unity runs can re-save `Textures/ColorImage.renderTexture` and `ProjectSettings/EditorBuildSettings.asset` with only line-ending changes. Keep those out of commits.

After changing the drone prefab, flight code or the import, the drone also needs the hand check in `README.md`, "Visual Check: Drone and Propellers". If you can't do it, say that it is still to be done.

## Documentation

- Add a `DEVLOG.md` entry (newest first) for each change: what changed, why, and what was and wasn't tested.
- Keep this file and `.claude/rules/` to current facts and rules. When behaviour changes, edit the line that describes it; history goes in `DEVLOG.md`.
- Player-facing controls and behaviour are documented in `README.md`.

## Open items

- **Labs:** the regression run is in `docs/lab-regression-2026-12-18.md`. Gate labs and custom frames have not been run.
- **Upstream v1.0.1 launch options** (`LaunchOptions.cs`) are missing from this fork.
- **`PythonInterface.SendFragmented`** throws a `NullReferenceException` when the Python client disappears mid-send.
- **Windows Firewall and SmartScreen** behaviour with the bundled `python.exe` is not verified.
- **Preset STL paths are absolute**, so moving the `.stl` breaks the preset. Storing a copy beside the preset file is undecided.
- **Optional:** a "custom drone armed" indicator with a Clear button on the main menu.
