# Lab regression: gate labs and custom frames, 2026-12-25

Runs what [lab-regression-2026-12-18.md](lab-regression-2026-12-18.md) left out: the gate labs, and every flight lab on custom frames. All runs are on the v1.1.0 Windows release build (from `e0eb96d`).

## Summary

- **The gate labs pass with the default drone.** w2m4, w2m5 and w3m3 (all four steps) met their README goals in 2 of 2 runs, once the drone was flown to a gate and the labs were started with `NEO_NO_LAUNCH=1`.
- **The READMEs' own gate procedure does not work.** Flying to a gate and then pressing Enter leaves the lab stuck in its takeoff step (problem 1).
- **Custom frames fly the labs.** No crash in flight control, no stability warning and no fallback to the default drone in any run. Of the 14 labs, both frames pass 10 outright and fail w3m2 exactly as the default drone does. The other three are below.
- **Three labs behave differently on a custom frame:**
  - **w3m3 step 3: the asymmetric frame never locked onto the gate, in 4 runs of about 150 s each.** The default drone and the cube locked within 15 s. The cause is not established.
  - w2m3: the asymmetric frame stops about 10 m short of the line in both runs, so steps 2 and 3 never complete. The cube got there in 1 of 2 runs.
  - w2m6: step 1 prints zero flow on both frames in every run (README wants more than 0). Step 2 works on the cube; on the asymmetric frame the sign was wrong in 1 of 2 runs.
- **w4m3 meets its goal on all three drones at the 0.75 tilt limit.** Orbit radius error is 0.36–0.37 m (default), 0.33–0.34 m (cube) and 0.11 m (asymmetric) on a clear floor. In Drone World the same lab can hit a gate, which gave 1.60 m in one default run.

## How it was run

| | |
|---|---|
| Sim | `UAVSim_Windows_v1.1.0` player built from `e0eb96d` |
| Labs | `uav-neo-summer-course-labs` commit **`3ccb150`** (`_SIM_TILT_LIMIT` **0.75**), run from a scratch copy, not edited. The installed student tree still has 0.5; it was not used or changed. The flight-lab solution files are the same in both; the tilt limit is the difference that affects flight |
| Python | Windows CPython 3.9.25 with the student packages, over loopback, as on 12-18 |
| Input | Hand-automation of the UAVSim window: menu, import panel, keyboard flight, Enter for START. The level was restarted before every lab |
| Telemetry | `NEO_RECORD` (the labs' own option), which works now that v1.1.0 has `physics_get_position` |
| Pass rule | Each README's "You're done when" section |

**Frames**, all built through the import panel and confirmed in the app log (`Applied to rigidbody`):

| Frame | Mass | Centre of mass (Unity, m) | Moments (kg·m²) |
|---|---|---|---|
| Default drone | 2.000 kg | 0, 0, 0 | 0.0030 / 0.0060 / 0.0030 |
| Cube: `tools/test-data/cube100.stl` at 1000 kg/m³, four 0.05 kg motors at (±0.15, ±0.15, 0), 0.5 kg battery at the origin | 1.700 kg | 0, 0, 0 | 0.006167 / 0.006167 / 0.010667 |
| Asymmetric: a saved 7-node preset, front-heavy | 0.6155 kg | 0, 0.0266, 0.0104 | 0.002546 / 0.003304 / 0.005494 |

**Gate placement.** Lab D, using the gate 25 m straight ahead of the pad. `L` to launch, about 2.6 s of climb (to roughly 17.5–18 m), then 0.9 s forward (0.5 s for w3m3). Before START, the labs' own `detect_gate` was run on a camera frame and saw 2–3 tags of 31–34 px in every judged run. The labs were started with `NEO_NO_LAUNCH=1`, their documented switch for a drone that is already in the air.

## Results

Runs meeting the README goal / runs. "Default 12-18" is the HEAD result from the earlier report.

| Lab | Default 12-18 | Default now | Cube | Asymmetric |
|---|---|---|---|---|
| w2m2 OpenCV | 2/2 | 1/1 | 1/1 | 1/1 |
| w2m3 Line regression | Partial | Partial 2/2 | Steps 1–2: 1/2 | Step 1 only, 0/2 |
| **w2m4 Gate markers** | Not judged | **2/2** | 1/1 | 1/1 |
| **w2m5 Distance** | Not judged | **2/2** | 1/1 | 1/1 |
| w2m6 Optical flow | 2/2 | 2/2 | Step 1 0/2, step 2 2/2 | Step 1 0/2, step 2 1/2 |
| w3m2 P altitude hold | 0/2 | 0/1 | 0/2 | 0/2 |
| **w3m3 PID, all 4 steps** | Step 3 not judged | **2/2** | 1/1 | Steps 1–2 4/4, **step 3 0/4**, step 4 not reached |
| w3m4 Heading hold | 2/2 | 1/1 | 1/1 | 1/1 |
| w4m1 Waypoint | 2/2 | 1/1 | 1/1 | 1/1 |
| w4m2 Square | 2/2 | 1/1 | 1/1 | 1/1 |
| w4m3 Trajectory, clear floor (Lab D) | – | 2/2 | 2/2 | 2/2 |
| w4m3 Trajectory, Drone World | 2/2 at 0.75 | 0/1, hit a gate | 1/1 | 1/1, clipped something once |
| flights: maneuver, waypoint, shape | Not run | 1/1 each | 1/1 each | 1/1 each |

Two more default w2m4 runs, made to find a working procedure, did not reach the gate and are not in the table: one with the normal launcher (problem 1) and one from a lower start (problem 2).

w2m2 is counted as passing by the 12-18 rule (all three steps run and print). On every drone the plain floor gave 0.0 % white pixels and 0 speckles, though the README expects a positive speckle count.

### Measurements

Times are seconds after START.

| Lab | Default | Cube | Asymmetric |
|---|---|---|---|
| Takeoff (`Launcher`) | 3.9 s, 0.90–0.91 m | 3.9 s, 0.90–0.91 m | 3.9 s, 0.90–0.91 m |
| w2m2 edge strength | 0.50 | 0.45 | 0.48 |
| w2m4 step 3, gate reached | 10.6 / 7.2 s | 5.7 s | 5.6 s |
| w2m5 stop, estimated distance | 1.98 / 2.00 m | 2.00 m | 2.00 m |
| w3m2 stuck height | 0.75 m | 0.75 m | 0.75 m |
| w3m3 step 1, final height | 0.45 / 0.44 m | 0.45 m | 0.45 m |
| w3m3 step 2, estimated of 4.0 m (true travel) | 3.09 m (3.11 m) | 3.08 m (3.10 m) | 3.07–3.11 m (3.12–3.13 m, first two runs) |
| w3m3 step 4, max error | 0.29 m | 0.30 m | Not reached |
| w3m4 step 1 heading; held | 33.8°; 88.6° | 33.5°; 88.6° | 33.2°; 88.7° |
| w4m1 arrived (target 2, 4) | (2.11, 4.19), 13.5 s | (2.11, 4.18), 13.5 s | (1.86, 3.59), 15.3 s |
| w4m2 module | 25.6 s | 23.0 s | 23.5 s |
| w4m3 segment / course max error | 1.36 / 1.72 m | 1.37 / 1.73 m | 1.47 / 1.61 m |
| w4m3 orbit max radius error, clear floor | 0.37 / 0.36 m | 0.33 / 0.34 m | 0.11 / 0.11 m |
| w4m3 orbit, Drone World | 1.60 m (hit a gate) | 0.37 m | 0.23 m |
| flights: maneuver / waypoint / shape | 11.4 / 10.3 / 39.6 s | 11.4 / 9.9 / 39.0 s | 11.4 / 10.0 / 40.1 s |

The asymmetric frame is slower at the same tilt command: 1.58 m/s after 8 s of w2m3's forward pitch, against 2.17 m/s (cube) and 2.20 m/s (default). That fits a light frame with more drag for its mass. It explains the slower w4m1 arrival and the short w2m3 run.

## Labs that did not fully pass

### w3m3 step 3, asymmetric frame
The step turns until the gate is centred and holds that for 1 s. Any frame in which no tag decodes resets the hold.

| Frame | Time to lock |
|---|---|
| Default | 5.0 s, 14.7 s |
| Cube | 9.9 s |
| Asymmetric | Never: 151, 151, 154 and 155 s, when the run was stopped |

- **Not placement height.** The first two asymmetric runs hovered slightly lower than the other drones (gate centre at 208–211 px, against 219–222), so two more were flown from higher up (235–238 px). They failed the same way.
- **No sign of unstable flight.** During the step, heading wander (standard deviation 1.2–1.6° against 1.2–1.5°), average yaw rate and the slow forward creep the lab makes when it loses the tags were all like the other drones'.
- So tag dropouts (problem 2) happen on every frame, but chance alone does not explain 3 of 3 against 0 of 4. **Cause not established.** Camera frames were not recorded during the step; that is the next thing to check.

### w2m3 Line regression
Steps 1 and 2 each fly forward for 8 s on a fixed pitch command, then step 2 fits whatever line is under the camera, with no timeout.

| | Forward position when step 2 looks | Result |
|---|---|---|
| Default | about 33.1 m | Line found, 2/2 |
| Cube | about 32.5 m | Found once, missed once: right at the edge of view |
| Asymmetric | about 22.8 m | Missed, 2/2. Hovers there with no line in view |

Step 3 is still partial on the drones that reach it: it lands 3–5 s after it starts, as on 12-18. This is an open-loop lab tuned to one drone's speed, not a flight fault.

### w2m6 Optical flow
Step 1 prints the flow from the last frame pair only: 12.7 and 14.1 px on the default drone, 0.000 in all four custom-frame runs. All drones had moved the same distance (0.67–0.71 m). The likely cause is the view: the custom frames sit lower (sim height at START 0.41–0.47 m, against 0.59 m), so at the same 0.9 m climb the downward camera may see only the plain launch pad. The screenshots show a plain grey view there, but this was not proved.

Step 2, estimated against true forward speed: default 0.10 / 0.17 and 0.31 / 0.24 m/s; cube 0.15 / 0.16 and 0.12 / 0.16; asymmetric 0.24 / 0.20 and **−0.10 / 0.19** (wrong sign).

### w3m2 P altitude hold
Stuck at 0.75 m on every drone. KP 0.2 × 0.25 m = 0.05 throttle, which is the sim's deadband. Same as before the physics work.

### w4m3 in Drone World
The default run shows speed jumps of 33–62 m/s² at about 0.9 m height, starting 19.8 s in, during the course step. No tilt can do that, so it is contact, and the screenshot shows the drone among gates. The orbit error was 1.60 m. The asymmetric run had one such jump and still finished at 0.23 m. On a clear floor (Lab D, away from the gates) there were none in six runs. **Run w4m3 where there is room.**

## Problems found, not fixed

1. **Lab `Launcher` hangs if the drone is already flying at START.** `takeoff()` does nothing when armed, so the launcher climbs on throttle. Near its target that command is 0.6 m/s ÷ 12 = 0.05, inside the sim's 0.05 deadband. It stopped 0.40 m up for 100 s and no step ran. The w2m4, w2m5 and w3m3 READMEs tell students to do exactly this and do not mention `NEO_NO_LAUNCH=1`.
2. **Gate tags decode unreliably.** In still hovers, 0–2 of a gate's 4 tags decode, depending on height and position. Level with the gate centre (about 15.6 m) none did at the three closest positions tried. From 17.5–19 m, with bright sky behind the top tags, both top tags decoded almost every frame. Likely cause: the tag's black border touches the dark gate frame, with no light margin. When w2m4 loses the tags its search yaws away; one such run did not reach the gate in 77 s.
3. **Tag size.** w2m5 assumes 0.30 m tags. Lab D's are much larger (about 2.3 m, estimated from 30 px at 25 m), so its "2 m" stop is really about 15 m from the gate.
4. **w3m2's deadband stall** and **w2m3's fixed-time approach**, above.
5. One `NullReferenceException` in `PythonInterface.SendFragmented`, when a lab was killed from outside. Already known from 12-18.

Problems 1, 3 and 4 are in the lab code or its assumptions. Problem 2 is in the sim's gate models.

## Not covered

- Most passing labs had one run per custom frame, as asked. Only failures were repeated.
- Gate runs all used one gate and a hand-picked height, chosen because tags decode there.
- The asymmetric frame's Drone World contact was not traced to an object.
- Six lab starts were discarded because the window did not get focus or the level did not load. All were rerun, and none is counted above.
- Python from WSL, races and the autograder.

## State afterwards

- UAVSim closed, simulator lock released.
- The app's saved settings were restored from a backup taken before the runs and compared equal. The save data and drone presets were unchanged.
- The installed student tree matches its checksums from before the runs (175 files).
