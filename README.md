# UAVNeo-Simulator

_The MIT Beaver Works UAV simulation environment, based on the [RACECAR Neo Simulator](https://github.com/MITRacecarNeo/RacecarNeo-Simulator)._

UAVSim is a Unity-based simulator for an educational quadrotor drone. It pairs with the [`uav-neo-library`](https://github.com/MITUavNeo/uav-neo-library) Python control library, which students import to control the simulated (or physical) drone via UDP.

> **Research fork**: this version adds custom STL drone import and PX4-style flight physics. See [Research Additions](#research-additions-custom-frames-and-real-flight-physics).

> **Note**: As of v0.0.3, UAVSim is built using Unity `6000.4.5f1` (Unity 6). Older or newer versions of Unity are not supported. Migration to a newer version of Unity or opening the project in an older version may be risky and cause unexpected results.

## Table of Contents
- [Changelog](#changelog)
- [Getting Started](#getting-started)
    - [Manual Flight Controls](#manual-flight-controls)
    - [Flight Tuning Sliders](#flight-tuning-sliders)
    - [Launch Options](#launch-options)
    - [Visual Check: Drone and Propellers](#visual-check-drone-and-propellers)
- [Research Additions: Custom Frames and Real Flight Physics](#research-additions-custom-frames-and-real-flight-physics)
- [Repository Contents](#repository-contents)
    - [Drone Modules](#drone-modules)
- [Python Interface](#python-interface)
    - [Synchronous Communication Protocol](#synchronous-communication-protocol-used-for-python-scripts)
    - [Asynchronous Communication Protocol](#asynchronous-communication-protocol-used-for-jupyter-notebook)
    - [Send Fragmented](#send-fragmented)
- [Modeling Error](#modeling-error)
- [Heritage](#heritage)

## Changelog

See [CHANGELOG.md](./CHANGELOG.md) for a full version history. Highlights:

Changes made by this research project, newest first.

- **v1.1.0** (2026-12-21) - Python programs can read the drone's true position (`physics_get_position`), which flight recording and the go-to-position labs need. The version on the main menu now comes from the project settings, so it always matches the build.

- **2026-12-14** - The Settings pane has three flight-tuning sliders for keyboard and controller flight: max tilt, acceleration and rotational inertia. Students can adjust how the drone turns and stops until it feels like their real drone. Python programs, labs and the autograder always fly the default PX4 values.

- **2026-11-09** - A Windows build of this version is published on the `windows` branch. It includes its own Python for custom frames, so there is nothing to install, and it is what the student installer downloads. Mac and Linux builds are not made.

- **2026-11-09** - The mass service now rejects a material density of 0 or less with an error. Before, it used 1250 kg/m^3 without telling the user. Added the "Research Additions" section to this README.

- **2026-10-20** - Flight now behaves like the real UAV Neo drone. The sim uses the real drone's PX4 flight-controller settings.
  - Motors take time to speed up and slow down. Air drag grows with speed and frame size.
  - Takeoff and landing follow real physics. The drone holds its position when you release the sticks.
  - Light frames that used to climb away now hover.
  - The sim warns you if a custom frame would be hard to control.
  - Takeoff, landing, drag and the warning were approved on 2026-12-25. The labs were re-run on 2026-12-18 and 2026-12-25; see [Labs and Open Items](#labs-and-open-items).

- **2026-10-13** - You can import your own `.stl` drone frame and fly it. Enter the material density and the mass and position of each motor, battery and electronics part on one import panel (4 to 12 rows). The sim finds the centre of mass and inertia, swaps in your mesh and moves the propellers to your motor positions. If the import fails, the default drone loads.
  - Save an import as a preset and pick it from a dropdown later.
  - The sim starts its own Python mass service from a bundled copy, so you install nothing. This works in the Editor and in a Windows build.
  - A zoom bar fits the camera to the size of the frame.

- **v1.0.0** - Redesign efforts to labs, autograder, UI, and curriculum. Arena prefab added
  to reinforce theming, as well as standardizing lighting to prevent unwanted scene bakes.
  Scenes are now procedurally generated on start, including the ones within the autograder.
  Cleaned up remaining racecar prefabs and assets that are no longer used.
  
- **v0.0.3** — Module 6, autograder integration, and a major refactor that finishes
  the migration from RACECAR Neo (class renames, folder reorg, LIDAR/Drive/IMU
  bandaid removal, Hud refactor, Unity 6 API cleanup, ~1700-file racecar asset purge).
  
- **v0.0.2** — AirSim Labs integration: Modules 1–5 scenes (HelloDrone, DroneControl,
  ObjectDetection, ArUcoMaze, SearchAndRescue, MazeNavigation) and updated drone
  flight behavior. Merged via [PR #1](https://github.com/MITUavNeo/UAVNeo-Simulator/pull/1).
  
- **v0.0.1** — Initial beta release; Unity project import forked from RACECAR Neo
  Simulator with AR markers, tape patterns, and base drone player prefab.

## Getting Started

UAVSim is built with Unity and C#. Before you begin, you will need to download Unity [here](https://unity3d.com/get-unity/download). Select the option that says "Download Unity Hub".

Open Unity Hub and install Unity `6000.4.5f1` from the "Installs" page. In the "Projects" page, click the "Add" button and select the `UAVSim` folder of this repository. This will import the UAVSim project into Unity.

If you installed [Microsoft Visual Studio](https://visualstudio.microsoft.com/) with Unity, you can open the generated solution file to edit the C# scripts directly.

Inside the Unity Editor, you can build UAVSim from `File -> Build Settings`.

To control the simulated drone, get [`uav-neo-library`](https://github.com/MITUavNeo/uav-neo-library) on the Python side and put its `library/` folder on the Python path. A minimal student program looks like:

```python
import drone_core

drone = drone_core.create_drone()

def start():
    drone.flight.takeoff()

def update():
    # ... read sensors, command the drone
    pass

drone.set_start_update(start, update)
drone.go()
```

Run it with the `-s` flag, which selects the simulator instead of the real drone: `python my_program.py -s`. With the student installer, `drone sim my_program.py` does the same. Once the sim shows the connection, press `Enter` in the sim to start the program.

### Manual Flight Controls

In default flight mode you can fly the drone from the keyboard or a controller:

| Action | Keyboard | Controller |
|---|---|---|
| Launch / land | `L` | — |
| Forward / back / strafe | `W` `A` `S` `D` | Left joystick |
| Ascend / descend | `Right Shift` / `Left Shift` | Right / left trigger |
| Yaw | `←` / `→` | Right joystick X |
| Max speed down / up | `Z` / `/` | LB / RB |
| Cycle camera (chase, top-down, front) | `Space` | — |
| Zoom camera in / out | Mouse wheel, or `=` / `-` (keypad `+` / `-`) | — |

#### Zoom bar

A **zoom bar** (slider) appears on screen in the flight scene. Drag it to zoom in or out: moving it up (right) zooms in, down (left) zooms out. When a custom STL frame is loaded, the bar starts at a zoom fitted to the frame's size, so large or small imported drones start fully in view.

The bar is shown while the drone is on the ground and hides once the drone launches, so it can't capture the arrow keys used for yaw. The mouse wheel and `=` / `-` keys keep zooming in flight. Zoom only moves the follow cameras, so the drone's flight and propeller animation are unchanged.

### Flight Tuning Sliders

**Settings** on the main menu has three sliders under **Flight tuning**. They change how the drone flies with the keyboard or a controller, so you can tune the sim by eye until it feels like your real drone. Press **Save Settings**; the values apply from the next **Begin**. **Restore Defaults** sets 15° / 3.0 m/s² / 1.00×, and **Cancel** discards your changes.

| Slider | Range | Default | What it changes |
|---|---|---|---|
| Max tilt | 10–45° | 15° (`MPC_MAN_TILT_MAX`) | How far the drone may lean. More lean = sharper turns and quicker stops. Real PX4 position mode allows up to 45°. |
| Acceleration | 1–8 m/s² | 3.0 (`MPC_ACC_HOR`) | How hard the sticks speed up and brake the drone. |
| Inertia | 0.5–2× | 1.00× | How quickly the drone rotates (tilts and yaws). The effect on how far it carries is small. |

- **Tilt above about 31° also needs more acceleration.** The position mode asks for at most 2 × acceleration (6 m/s² at the default 3), which is about 31° of lean. At the default acceleration, 35° and 45° fly the same.
- At inertia 0.5× the drone can overshoot the tilt limit (up to about 24° measured with a 15° limit), because PX4's stock rate gains are tuned for the real inertia. At 2× it can overshoot by about 2°.
- **Python programs (`send_pcmd`), labs, the autograder and races always fly the defaults**, whatever you saved. In Exploration mode, switching between keyboard and Python (START / BACK) switches between your sliders and the defaults.
- There is no drag slider. Drag stays at its physical value: in position mode PX4 compensates drag, so a drag slider did not change how far the drone coasts.

### Launch Options

`UAVSim.exe` accepts these command-line options, for automated runs. Without them it opens at the main menu as usual.

| Option | Effect |
|---|---|
| `-uavsim-level <slug>` | Goes straight to a level, once. Leaving the level returns to the main menu. |
| `-uavsim-mode <mode>` | Mode for that level: `exploration` (default), `autograder` or `race`. |
| `-uavsim-autostart` | Starts the Python program as soon as one connects, without pressing START (Enter). It works for any level, including one chosen in the menu. |
| `-uavsim-timescale <n>` | Time scale, 1 by default. The physics step grows with it, so values above 1 fly less accurately. |
| `-uavsim-data-dir <folder>` | Keeps `GameData.dat` (best times) in this folder. Settings and drone presets stay in their usual place. |
| `-uavsim-diagnostics <file.csv>` | Writes the drone's position, yaw, key point, armed state and mode every frame. An existing file is added to. |
| `-uavsim-screenshot-interval <s>` | With `-uavsim-diagnostics`, saves a screenshot next to the CSV every `s` seconds. |

The slug is the level's menu name in lower case, with every run of spaces and punctuation as one dash:

`drone-world`, `flight-demo`, `color-camera-sandbox`, `depth-camera-sandbox`, `ar-marker-sandbox`, `long-hallway-sandbox`, `optical-flow-sandbox`, `lab-a-drone-control`, `lab-b-vent-challenge`, `lab-c-line-follower`, `lab-d-gate-navigation`, `lab-e-gates-and-lines`

```
UAVSim.exe -uavsim-level lab-c-line-follower -uavsim-autostart
```

An unknown level, or a mode the level doesn't have, logs an error and stays on the main menu.

### Visual Check: Drone and Propellers

Run this check after changing the drone prefab, the flight code, or the custom-frame import, and whenever you import a new model. It confirms that the drone looks right and its propellers spin properly.

**1. Default drone**

1. Open `Main.unity`, press Play, and press **Begin** without importing a frame.
2. Use the zoom bar to zoom in. You should see the stock drone body with **four propellers, one at each corner**.
3. Before launch, the propellers are **still**. This is expected because the motors are off.
4. Press `L` to launch. All four propellers should **start spinning right away and keep spinning** for the whole flight, including while hovering, turning, and landing.
5. Spin directions should alternate diagonally: **front-left and back-right clockwise, front-right and back-left counter-clockwise** (seen from above).
6. Fly around (`W` `A` `S` `D`, `Shift`, arrow keys). No propeller should freeze, drift away from its arm, or flicker.

**2. Imported model**

1. Open the import panel and wait for **Mass service: ready** under the status text. The panel starts the bundled service itself (when running from the Editor, build the bundle once first; see [Custom Drone Frame Import](#custom-drone-frame-import)). If it shows **Mass service: failed**, the reason is shown there and in the Console, and the service log is `mass-service.log` in `Application.persistentDataPath`.
2. On the same panel, load an `.stl`, enter the density, and fill the node rows in the scrolling table below them. Or pick a saved setup from **Preset Drone config** at the top, which fills all three; to save the current setup, type a name next to it and press **Save Preset**. Press **Build Drone**, then **Back**, then **Begin** on the main menu.
3. Check that **your frame is shown and the stock body is hidden**. If you see both overlapping, or only the stock drone, check the Console (see below).
4. Use the zoom bar to fit the whole frame on screen. Nothing should be clipped or too small to inspect.
5. Check that **each propeller sits on a motor position** of your frame, not where the stock drone's propellers were.
6. Repeat steps 3–6 from the default-drone check. Propellers should be still before launch, spin as soon as you press `L`, and keep the same diagonal directions.

**3. Console messages**

With the Console open during Play:

- **Expected:** `[PropellerSpin] Found 4 propellers` and one `[PropellerSpin] Propeller_N ...` line per propeller showing its corner (Front Left, Front Right, Back Left, Back Right) and spin direction. With an imported model, `[CustomFrameLoader] Mass properties: ...` and `[CustomFrameLoader] Motor positions ...` should also appear.
- **Problem:** any `[CustomFrameLoader] ... Using the default drone.` error means the import failed and the stock drone was used. The message gives the reason (for example, a missing file, an invalid motor layout, or the service not responding).
- **Problem:** `... is inside default body root ...` means a propeller is under an object that is hidden for custom frames, so that propeller will disappear with an imported model.
- **Problem:** `defaultBodyObjects is empty` means the stock body will draw on top of your frame.

> **Tip**: Fast-spinning propellers can look slow, stopped, or even backwards on screen because of the frame rate (the "wagon-wheel" effect). If a propeller looks wrong, check its direction in the `[PropellerSpin]` Console line before treating it as a bug.

## Research Additions: Custom Frames and Real Flight Physics

This research project added two things on top of the original UAVSim: importing a custom drone frame from a CAD file, and a flight model closer to a real PX4 quadcopter. The work is in `main`. Project notes are in `CLAUDE.md`, `.claude/rules/`, `DEVLOG.md`, `.plans/real-flight-physics-spec.md` and `docs/flight-audit-2026-10-13.md`.

### Custom Drone Frame Import

A student can import their own `.stl` frame and fly it. The goal is a CAD file in and a physically plausible quadcopter out.

On the main menu, open the custom drone panel. Then:

1. Browse to an `.stl` file and enter a material density in kg/m³.
2. Fill the node table: type, position and mass for each node. Types are motor, battery, flight controller and companion computer. The table starts with 6 rows and can hold 4 to 12. Positions are in the CAD file's Z-up frame, in metres.
3. Press **Build Drone**. It checks the STL, the density and the rows together.
4. Optionally save the setup as a preset. The **Preset Drone config** dropdown at the top lists saved presets and fills in the path, density and rows. Presets are stored in `drone_presets.json` in `Application.persistentDataPath`. Each preset keeps its own copy of the `.stl` in `drone_preset_stls` beside it, so you can move or delete the original.
5. Press **Back**, then **Begin** on the main menu.

The mass numbers come from a small Python service:

- Unity sends the STL path, density and nodes to `127.0.0.1:5070` over UDP.
- The service uses the [`masscompose`](https://pypi.org/project/masscompose/) package. Its two scripts, `udp_listener.py` and `mass_composer.py`, are in `UAVSim/Assets/MassService~/mass-properties/`.
- Unity starts the service itself when the import panel opens. It uses a bundled Python 3.13 (the pinned packages are in `tools/mass-service-requirements.txt`). Unity stops the service when it quits.
- A Windows build already contains the bundle. To run from the Editor, build it once. Pass `-BuildPython` with any `python.exe` that has pip, because the script's default path is specific to one machine. Add `-Clean` to rebuild an existing bundle.

  ```
  powershell -ExecutionPolicy Bypass -File tools\build-mass-service.ps1 -BuildPython <path to python.exe>
  ```

- The service returns the centre of mass, the principal moments of inertia, an inertia rotation and an arm length.

Unity then swaps the default drone body for the STL mesh. It sets the `Rigidbody` centre of mass, inertia tensor and inertia rotation from the reply. It moves the propellers to the motor positions. `CustomFrameLoader.cs` does this work.

If anything fails, Unity logs a clear reason and flies the default drone. Failures include the service being down, a bad STL and an invalid motor layout. The wire protocol is fixed; see `.claude/rules/custom-frame-import.md` for its exact layout. For the step-by-step check, see [Visual Check: Drone and Propellers](#visual-check-drone-and-propellers).

A cube of known size and density was checked against hand arithmetic for mass, centre of mass and inertia. They matched.

### Real Flight Physics

The original flight model reacted almost instantly. The new model follows PX4 v1.17.0 and applies to every drone, including the default one. It was built in phases 0 to 6. The plan is in `.plans/real-flight-physics-spec.md`; phase 6 has its own plan, named below.

- **Config:** PX4 parameters from the real drone are in `UAVSim/Assets/StreamingAssets/Flight/uav-neo.params`. `tools/extract-px4-params.py` makes the file from QGroundControl `.tlog` files. Sim-only values are in `flight-sim.json`. `FlightConfig.cs` reads both. Only the real drone's behaviour limits are used, not its hardware.
- **Attitude and rate control:** PX4's attitude and rate loops and control allocation, run at 250 Hz inside `Flight.cs`. Gains are PX4 stock values, except the roll and pitch attitude gains, which are the real drone's 6.5.
- **Motors:** each motor is sized so the drone hovers at `MPC_THR_HOVER`. Each has a first-order lag and pushes at its own position, so the centre of mass and motor layout matter.
- **Position control:** PX4 velocity, position and vertical loops. Released sticks brake by tilting, then hold position. The keyboard and controller fly PX4 POSCTL. `send_pcmd` keeps its existing tilt meaning.
- **Takeoff and landing:** a physics takeoff to 3 m from the keyboard or controller and 1 m from Python, and a landing at 0.6 m/s with a land detector. Motors spin down on disarm. Custom frames get a convex `MeshCollider` for ground contact.
- **Keyboard flight (phase 6, 2026-11-22):** the keyboard and controller fly PX4's acceleration-based position mode (`MPC_POS_MODE` 4), as the real drone does. Top speed is 10 m/s × MaxSpeed: 5 m/s at the default 0.5, 10 m/s at full. The drone leans at most 15° on every path (the real drone's `MPC_MAN_TILT_MAX`), including `send_pcmd`. A 180° turn at 5 m/s reverses the drone's direction in about 4 s. Rotor drag (PX4 Gazebo x500 coefficient) slows the drone at speed. The plan is in `.plans/posctl-yaw-reversal-spec.md`.
- **Flight tuning sliders (2026-12-14):** max tilt, acceleration (`MPC_ACC_HOR`) and inertia × in the Settings pane, for keyboard/controller flight only (see [Flight Tuning Sliders](#flight-tuning-sliders)). `Drone/FlightTuning.cs` is the one place `Flight` reads them. Each slider only scales a real PX4 or physical value. The plan is in `.plans/flight-tuning-settings-spec.md`.
- **Drag and stability:** quadratic drag per body axis, sized from the frame's bounds. A warning appears if the frame's control authority is outside the tested band or the rate error oscillates. `FrameStabilityEstimate.cs` gives an estimate at Build Drone.

Status: phases 0 to 3 are done. Phases 4 and 5 were approved on 2026-12-25.

Tests are PlayMode tests in `UAVSim/Assets/Tests/PlayMode/`. Close the Unity Editor and run them with the Unity CLI:

```
"C:\Program Files\Unity\Hub\Editor\6000.4.5f1\Editor\Unity.exe" -batchmode -projectPath UAVSim -runTests -testPlatform PlayMode -testFilter <regex> -testResults <xml> -logFile <log>
```

Use `-testCategory "!Sweep"` to skip the slow stability sweep.

### Known Limits

- Windows only. The bundled Python is the Windows embeddable package.
- Quadcopters in an X layout only: exactly four motors, one per corner. Plus layouts, hex and octo frames are not supported.
- Presets saved before STL copies were added still point to the original `.stl`. If that file moves, the panel says so. Save the preset again while the file is in place to store a copy.
- A preset keeps the `.stl` as it was when saved. After changing the file, browse to it again and save the preset again.
- In a Windows build, the owner confirmed that the import panel starts the service and the import works (2026-12-15), and that the no-Python test passes (2026-12-17). Both checks were on builds before v1.1.0; the import panel has not been tested in the v1.1.0 build.

### Labs and Open Items

The flight labs were re-run against the new physics on 2026-12-18, with the default drone. No lab that passed before fails outright now, and takeoff is more reliable. The week 4 trajectory lab (w4m3) had a larger orbit error, which was fixed on the lab side by raising its tilt limit. The week 3 altitude-hold lab (w3m2) fails the same way before and after the new physics. The full report is in `docs/lab-regression-2026-12-18.md`.

The gate labs (w2m4, w2m5 and w3m3) and all flight labs on two custom frames were run on 2026-12-25 with the v1.1.0 build. The gate labs pass with the default drone, once it is flown to a gate and the lab is started with `NEO_NO_LAUNCH=1`. Both custom frames flew every lab without a crash in flight control. Most labs pass on them; w2m3 and w2m6 give worse results than on the default drone. The full report is in `docs/lab-regression-custom-frames-2026-12-25.md`. Still open:

- Step 3 of w3m3 never locked onto the gate on the asymmetric frame, in 4 runs. The cause is not known.
- Reading the gates' tags from the camera image is unreliable.

`send_pcmd` keeps its existing tilt meaning. It was deliberately not changed to the real drone's velocity-setpoint meaning.

Other open items:

- Check how Windows Firewall and SmartScreen treat the bundled `python.exe` in a built player.
- The PyPI `masscompose` package asks for Python 3.13 or later. The bundled Python 3.13 covers the sim, but the student's own Python 3.9 environment cannot install it.

## Repository Contents

You will find the following directories inside of `UAVSim/Assets/`:

- **2D**: Images, including AR-tag patterns, tape patterns, HUD content, and UI textures.
- **Fonts**: Non-standard fonts used in the HUD and menus.
- **MassService~**: The Python mass service for custom frames. The `~` keeps Unity from importing it.
- **Materials**: Render and physics materials.
- **Models**: 3D models, including the drone body, gates, and lab props.
- **Plugins**: Third-party code (`SimpleFileBrowser`, the file picker).
- **Prefabs**: Pre-made GameObjects organized into:
  - `DronePlayer.prefab` — the drone, at the top level.
  - `Shared/` — `Arena`, `LevelManager`, `LevelManagerAutograder`, `ResetBox`, `Sun`, `Terrain`.
  - `Legacy/` — staging folder for legacy racecar prefabs (held back pending deletion).
  - `KeyPoints/`, `Obstacles/`, `TrackPieces/`, `UI/` — supporting prefabs.
- **Resources**: Runtime-loadable assets.
- **Scenes**: The "levels" of the simulation. `Main.unity` provides the main menu;
  `Demo.unity` and the scenes in `Sandbox_Worlds/` (including `DroneWorld.unity`)
  are sandbox-style scenes; `UAVNeo_Labs/` contains the labs and their autograder
  variants; `Final_Challenge/` contains the Grand Prix; `_Templates/` holds the
  arena template.
- **Scripts**: The C# scripts that control the simulator.
- **StreamingAssets**: Files read at runtime: the PX4 parameters and sim-only flight values in `Flight/`.
- **Terrain**: Terrain assets.
- **Tests**: PlayMode tests.
- **TextMesh Pro**: Unity's text package assets.
- **Textures**: Render textures (`ColorImage`, `DepthImage`) and the optical-flow floor image.

Inside of the `UAVSim/Assets/Scripts` directory, you will find the following organization:

- **(root level)**: Cross-cutting scripts (`CenterOfMass`, `PerformanceOptimizer`, `ReloadBuffer`).
- **Debug**: The on-screen FPS readout and a drone debug logger.
- **Editor**: Editor-only build step that copies the mass service into a Windows build.
- **LevelManagement**: Scripts that control objects in a level (finish lines, key points, autograder triggers).
- **Drone**: Modules that control the drone and all of its hardware.
- **NonMonoBehavior**: Plain C# helpers including `PythonInterface`, the UDP bridge to Python.
- **Static**: Static classes for settings, saved data, constants and utilities.
- **UI**: Scripts controlling the 2D user interface, including the HUD and menus.

### Drone Modules

The [`Drone`](./UAVSim/Assets/Scripts/Drone/Drone.cs) class controls the drone and roughly mirrors the structure of the [`uav-neo-library`](https://github.com/MITUavNeo/uav-neo-library) library used by the real drone. The following sub-modules each handle a particular aspect of the drone's hardware:

- **`CameraModule`**: Models the color and depth imaging capabilities of the drone's forward-facing camera, plus the downward-facing nadir camera used for line-following and AR-tag tasks. The `DronePlayer` prefab includes a color camera that renders to a dedicated render texture; `CameraModule` pulls this texture from the GPU when requested. The depth image is created by performing a ray cast at "each pixel", at a lower resolution to preserve performance. Both operations are expensive, so color and depth images are cached per frame.
- **`Controller`**: Handles input from the keyboard and Xbox controller. Xbox controllers are mapped differently per operating system, so this module includes a compilation constant which must be set based on the operating system. Launching and landing by hand is on the `L` key, which `Drone` reads directly.
- **`Flight`**: Handles the drone's motion model — thrust, attitude, and translational/yaw rate commands. Replaces the racecar's `Drive` module.
- **`PhysicsModule`**: Models the drone's IMU. Angular velocity is taken directly from the rigidbody. Linear acceleration is calculated as change in linear velocity, taken from the rigidbody.
- **`CrashSystem`**: Detects collisions and arms/disarms the drone in response, with optional reset behavior tied to `LevelManager`.
- **`PropellerSpin`**: Visual-only propeller animation tied to throttle state.

_The `CameraModule` and `PhysicsModule` are named as such to avoid conflicting with the `Camera` and `Physics` classes provided by Unity._

> **Note**: The 2D LIDAR module from RACECAR Neo has been removed. Its opcodes
> (`lidar_get_num_samples`, `lidar_get_samples`) are reserved on the wire so
> existing protocol versions remain byte-compatible, but they fall through to
> the default "not supported" branch. Drone-side perception uses the forward
> color/depth cameras and the downward nadir camera instead.

## Python Interface

UAVSim communicates with a user's Python program using a custom protocol sent over a UDP connection. This is all handled in the [`PythonInterface`](./UAVSim/Assets/Scripts/NonMonoBehavior/PythonInterface.cs) class. On the Python end, this communication is handled by `drone_core_sim.py` in the `uav-neo-library` library.

`PythonInterface` has two `UdpClient`s operating on fixed ports:

- **Sync port**: `5065`
- **Async port**: `5064`
- **Protocol version**: `1`

The async client operates on a separate thread and handles asynchronous data requests from Jupyter and connection requests from user programs. Once a connection has been established, UAVSim communicates with the user's program through the synchronous client, which operates on the main thread.

In `PythonInterface`, the `Header` enum declares the reserved messages used in the communication protocol. Both Unity and Python declare `Header` and `Error` enums in matching positional order, so byte values align across both sides regardless of the C#/Python identifier names.

### Synchronous Communication Protocol (used for Python scripts)

1. The Python program periodically sends `connect` messages to the UAVSim async client.
2. The async client receives a `connect` message, records the port of the Python program, and responds with a `connect` message. From now on, communication will occur through the synchronous client.
3. When the user enters "User Program" mode in UAVSim, the sync client sends a `unity_start` message to Python and blocks to await a response from Python.
4. Python runs the user's `start` function. If the `start` function calls any of the `drone_core` APIs, these API calls are passed back to the sync client with the corresponding header. For example, if the user calls `drone.camera.get_color_image()`, Python will send the `camera_get_color_image` message to the sync client. UAVSim then responds with the requested data.
5. Once the Python program finishes executing the user's `start` function, it sends back a `python_finished` message. UAVSim stops blocking.
6. Once per frame, the sync client sends a `unity_update` message to Python and blocks to await a response from Python.
7. Python runs the user's `update` function. Once again, it passes API calls back to the sync client.
8. When Python finishes executing the user's `update` function, it sends back a `python_finished` message. UAVSim stops blocking.
9. This process repeats until the user exits or restarts the level in UAVSim. In either of these cases, the sync client sends a `unity_exit` message to Python.
10. Upon receiving the `unity_exit` message, the Python program closes.

Note that after a connection is established, this protocol is **completely synchronous**: both systems are synchronized to the Unity update clock. UAVSim will always block the main thread until receiving a message from Python (or until a timeout occurs — 5 seconds by default).

### Asynchronous Communication Protocol (used for Jupyter Notebook)

1. Jupyter Notebook sends the async client a request for data from a particular sensor (such as a `camera_get_color_image` or `camera_get_depth_image` message).
2. The async client receives the request and tells the corresponding sensor on the main thread that data has been requested.
3. In the subsequent Update frame, the main thread updates the data from that sensor.
4. After a short waiting period, the async client reads the updated data and returns it to Jupyter Notebook.

### Send Fragmented

Color images are too large to send in a single UDP packet, so they are split across several UDP packets (max packet size: 65507 bytes). After each packet, UAVSim blocks until Python responds with the `python_send_next` message, which indicates that it is ready to receive the next fragment.

If the Python program closes or stops answering partway through, UAVSim waits up to 5 seconds, logs an error and stops sending. A connected script is disconnected, and another one can then connect. While the async client waits, it also delays new connections.

A script that is killed before START is pressed keeps its drone until another script tries to connect. UAVSim then frees the drone if the old script ran on the same computer (`127.0.0.1`). It cannot check a script in WSL's NAT network mode: press START once to free that drone, then connect again.

## Modeling Error

When the "Realism" option is enabled via the settings, a realistic amount of random gaussian error is added to the following sensors:

- depth camera
- IMU

The error rate is based on the data sheets for these sensors.

## Heritage

UAVSim is forked from the [RACECAR Neo Simulator](https://github.com/MITRacecarNeo/RacecarNeo-Simulator), which itself descends from the original [MIT-LL RACECAR](https://github.com/MITLLRacecar) Simulation. The wire protocol is byte-compatible with RACECAR Neo's by design — opcode positions are preserved across the rename so messages send and parse identically on either side. Internal naming, scene content, and prefabs have all been migrated to drone-first conventions; see [CHANGELOG.md](./CHANGELOG.md) for the full migration history.
