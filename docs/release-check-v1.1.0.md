# Release check: Windows player v1.1.0

Date: 2026-12-25. The built app was driven with real mouse and keyboard input from a script, and judged from screenshots, `Player.log` and `mass-service.log`. No code was changed.

## Result

| # | Check | Result | Reason |
|---|---|---|---|
| 1 | Import panel, custom frame flight, failure cases | **PASS** | Two frames flew with the right mass values. A bad STL and an invalid layout were refused with a reason, and the default drone flew. Two cosmetic bugs (4 and 5). |
| 2 | Keyboard takeoff, hold, land | **PASS** | Held at 2.95 m above the ground, then landed and disarmed, with three different drones. |
| 3.1 | Visual check, default drone | **PASS**, spin direction from the log only | Four propellers, still before launch, turning in every sampled frame. |
| 3.2 | Visual check, imported model | **PASS**, spin direction from the log only | The frame is upright and nose-forward, the stock body is hidden, and the propellers are on the motor mounts. |
| 3.3 | Visual check, log messages | **PASS** | All expected lines are present and none of the "Problem" lines. |
| 4a | Races | **NOT JUDGED** | v1.1.0 has no race to start. No level offers Race mode. |
| 4b | Autograder | **FAIL** | It loads, runs, scores and ends properly, but `takeoff()` in `start()` does nothing from trial 2 on (bug 1). |
| 5a | Lab from Windows Python, 127.0.0.1 | **PASS** | Week 3 module 4 completed. |
| 5b | Lab from the WSL student venv | **PASS** | Week 4 module 1 completed in a fresh level. An earlier attempt failed because of bug 2, not WSL. |
| 6 | Firewall and SmartScreen, inspection only | **NOT JUDGED** for a new user | State recorded below. This machine already has allow rules, so the first-run prompts could not be seen. |

## What was tested

- **Player:** `UAVSim_build_e0eb96d/UAVSim_Windows_v1.1.0`. It matches `origin/windows` `ee4e1f4` (2,493 files by git hash and one Git LFS file by SHA-256). The 2,494 files in the published `UAVSim-Windows-v1.1.0.zip` are identical to it. The only extra local files are 16 nested numpy licence copies and a Burst debug file.
- **Not the release:** the folder `UAVSim_Windows_v1.1.0` next to it is an earlier build from 2026-12-21. `Assembly-CSharp.dll`, `boot.config`, `globalgamemanagers`, `resources.assets` and `sharedassets4.assets.resS` differ, and it lacks the `start()` takeoff fix. Both builds carry version 1.1.0, so the version does not tell them apart. It was left as it is.
- **Machine:** Windows 11 Home build 26300, Intel Arc 140V, 1280 × 720 window. The saved keyboard tuning sliders were in use (tilt 16°, acceleration 4.2 m/s², inertia × 1.05).
- **Input:** background input does not reach the Unity window, so foreground input was used, with the user's approval.

## 1. Import panel

- **Service:** the panel showed "Mass service: ready" (407 ms after launch, by the log). The service ran from the player's own `StreamingAssets/MassService`.
- **Cube, typed by hand:** `cube100.stl` at 1000 kg/m³, four 0.05 kg motors at (±0.15, ±0.15, 0) and a 0.5 kg battery at the origin. The log gives 1.70000 kg, centre of mass 0, moments 0.006167 / 0.006167 / 0.010667 and arm length 0.2121, which match hand arithmetic. Build Drone, Back and Begin worked, and it flew.
- **Asymmetric frame, from a saved preset:** 7 nodes, 0.615 kg, centre of mass 27 mm up and 10 mm forward. It took off, turned, stopped and landed.
- **Invalid layout:** with two motors in one corner the panel said "Two in front-right motors, none in front-left." and Build Drone did nothing.
- **Bad STL** (a text file named `.stl`): "Build failed: ... contains no triangles (empty or not a valid STL). Try exporting it again as binary STL ...". Begin then flew the default drone. No crash.
- **On exit** the app stopped the service it had started.

Not tested: saving a preset, a missing STL, a large STL, Begin while a build is still computing.

## 2. Keyboard takeoff

| Drone | Log |
|---|---|
| Cube (twice) | `Launch complete - entering altitude hold at 2.95 m above ground`, then `Landed and disarmed` |
| Default | the same |
| Asymmetric frame | the same |

The on-screen altitude (3.2 m for the cube) is measured from the world origin, not from the pad.

## 3. Visual check

**How flicker was judged.** Frames were captured during turning flight in the top-down view: 20–24 frames at about 8 per second for each of two turns, per drone. In every frame each propeller in view was on its arm, and the blade angles changed between frames. In the cube's first captures the crop cut off part of the front propellers. A faster capture of the default drone took 40 frames in 1.5 s (about 26 per second, with the sim drawing about 30) while it flew forward and yawed: all four propellers were present and attached in every frame. A flicker lasting one drawn frame could still have been missed, most of all on the imported models, which were only sampled at about 8 per second.

**Spin direction** cannot be seen at 60 fps: at hover the blades turn about 296° per frame. The log gives front-left and back-right CW, front-right and back-left CCW, for all three drones.

**Zoom and climb.** Dragging the zoom bar right zoomed in and left zoomed out, and the bar was hidden in flight. This was done with the default drone only: the bar was not dragged with an imported frame. Right Shift climbed and Left Shift descended. That flight was ended with Escape during its landing, at 3.7 m.

**Log.** `Found 4 propellers`, the four corner lines, `Mass properties` and `Motor positions` were present. There was no "Using the default drone", "inside default body root" or "defaultBodyObjects is empty" line. The only error in the import session was the deliberate bad STL.

## 4. Races and the autograder

**Races.** The Mode list offers only Exploration and Autograder on Lab A, and only Exploration on Drone World. In `LevelCollection.cs` no level sets `IsRaceable = true`, and the Grand Prix level is commented out ("Hidden for the v1.0.0 release"). The README's keyboard section still mentions races.

**Autograder, Lab A.** Levels loaded, START began trial 1, later trials started by themselves, and Escape left the autograder.

| Script | Result |
|---|---|
| Take off, then fly forward | All 4 trials ran to the 30 s limit. The summary showed 0.00/20.00. Trial 1 scored 0 correctly: the gate is at 20 m and the drone flew under it. In trials 2–4 the drone never left the ground (bug 1). |
| Take off, climb to 20 m with throttle, then fly forward | Passed the first gate of trial 2 and was given 1.00/5.00. Stopped with Escape in trial 3. |

Labs B to E were not run in the autograder.

## 5. Python labs

Both labs were unmodified `main_solution.py` files, run in Drone World from scratch copies of the installed student tree. The student tree's 175 files had the same checksums afterwards.

| Lab | Python | Result | 2026-12-18 run |
|---|---|---|---|
| Week 3 module 4, heading hold | Windows 3.9.25, 127.0.0.1 | Heading 34.1°, then held 90° (88.5°). Module complete. | 33.7–34.5° |
| Week 4 module 1, waypoint | WSL Ubuntu-22.04 `drone-venv`, no `DRONE_SIM_IP` | Position (1.85, 1.87) m, arrived at (2.11, 4.19) m. Module complete. | (1.84–1.88, 1.84–1.89), (2.10–2.11, 4.18–4.19) |

The WSL route depends on the `WSL2 UAVNeo Simulator` firewall rule that was added to this machine on 2026-12-21.

## 6. Firewall and SmartScreen

Nothing was changed, and no prompt was clicked.

| Item | State |
|---|---|
| `UAVSim.exe` signature | Not signed |
| Bundled `python.exe` signature | Valid, Python Software Foundation |
| Mark-of-the-Web | None on either file in this copy |
| `UAVSim.exe` addresses | `0.0.0.0:5064` and `0.0.0.0:5065` UDP, once a level is loaded |
| Bundled Python address | `127.0.0.1:5070` UDP only |
| `UAVSim.exe` rules | Inbound Allow, TCP and UDP, Private and Public, already present for this path |
| Bundled `python.exe` rules | None |
| WSL rule | Inbound Allow, UDP 5064–5065, on `vEthernet (WSL (Hyper-V firewall))` |
| Smart App Control | On (`VerifiedAndReputablePolicyState` 1). No block event in 14 days names the player or its service. |

The firewall rules were the same before and after the runs. The sim listens on every network interface, so with the Public rule other machines on the network can reach its ports.

**Still needs a clean machine:** the zip downloaded with a browser and extracted with Explorer, so that the files carry the Mark-of-the-Web. Then check:
- the SmartScreen prompt for the unsigned `UAVSim.exe`, and whether Smart App Control blocks it outright;
- the firewall prompt when the first level loads, and what happens if it is cancelled;
- whether the bundled Python causes a prompt (none is expected for a loopback address).

## Bugs

Not fixed. The causes come from reading the code and the log order; no fix was tried.

### 1. Autograder: `takeoff()` in `start()` is cancelled from trial 2 on

1. Choose UAV Neo Labs, Lab A, Autograder, and press Begin.
2. Connect a script that calls `drone.flight.takeoff()` in `start()`, and press START.
3. Trial 1 takes off. In trials 2, 3 and 4 the motors run but the drone stays on the pad.

It happened in every later trial that was seen. The log shows `Armed! Launching to altitude 1.56m`, then the drone's own set-up lines, then `Launch complete - entering altitude hold at 0.00 m above ground`.

**Cause:** on later trials `LevelManager.Start` runs the script's `start()` before `Flight.Start` has run. `Flight.Start` then sets `TargetAltitude` to the ground height (`Flight.cs:664`), so the takeoff counts as finished. A second `takeoff()` does nothing, because the drone is already armed. **Workaround:** climb with throttle, which worked in trial 2.

Whether v1.0.0 has the same bug was not tested.

### 2. A killed Python program blocks the next ones

1. Connect a script in Exploration mode, then kill its process instead of using Ctrl+C.
2. Start another script. It is refused: "every drone already has a connected Python script".
3. Press START once. The sim reports the lost connection and frees the drone.
4. Start another script and press START. It fails too, with `SocketException ... forcibly closed`.

Seen in 2 of 2 tries. In the second, the script from step 4 hung, and the one after it crashed with `struct.error` on a reply of the wrong length. **Likely cause:** `PythonInterface.HandleError` sends an error packet to the dead program, and the resulting connection reset is read when the next program starts. `SafeRecieve` treats that as fatal; the async socket already ignores it. **Workaround:** press Escape and load the level again.

### 3. A Windows script started before a level is loaded crashes

Run a script from Windows Python while the sim is on the main menu. It stops with `ConnectionResetError: [WinError 10054]` instead of waiting. This is in the Python library (`drone_core_sim.py:241`), not the sim. Seen once.

### 4. A long build error covers the table header

Build with a bad STL whose path is long. The error wraps over several lines, so "Mass service: ready" is drawn over the "Component" heading.

### 5. "enter a positive density" stays after a density is typed

Load an STL first, then type the density. The status line still says "cube100.stl - enter a positive density." until Build Drone is pressed.

## Restored afterwards

`GameData.dat` (the first-autograder dialog flag) and the app's registry settings (window size and position, last STL folder) were put back from a backup. The saved presets were never changed.
