---
paths:
  - "UAVSim/Assets/Scripts/Drone/Flight*.cs"
  - "UAVSim/Assets/Scripts/Drone/StickAccelerationXY.cs"
  - "UAVSim/Assets/Scripts/Drone/FrameStabilityEstimate.cs"
  - "UAVSim/Assets/Scripts/Drone/CrashSystem.cs"
  - "UAVSim/Assets/Scripts/Static/Settings.cs"
  - "UAVSim/Assets/Scripts/UI/SettingsUI.cs"
  - "UAVSim/Assets/StreamingAssets/Flight/*"
  - "UAVSim/Assets/Tests/PlayMode/Flight*.cs"
---

# Flight model

`Flight.cs` ports PX4 v1.17.0's attitude, rate, velocity and position loops plus control allocation, sub-stepped at 250 Hz inside the 0.02 s physics step. Specs: `.plans/real-flight-physics-spec.md`, `.plans/posctl-yaw-reversal-spec.md`, `.plans/flight-tuning-settings-spec.md`. Measurements are in `DEVLOG.md` under the matching phase.

## Configuration

- `FlightConfig` reads `uav-neo.params` (the real drone's PX4 parameters, extracted from QGC `.tlog` files by `tools/extract-px4-params.py`) and `flight-sim.json` (sim-only values), with built-in fallbacks.
- Every value in `flight-sim.json` carries its source. Give one for anything you add.
- Rate-loop gains are PX4 stock, not the file's. Owner exceptions: `MC_ROLL_P` / `MC_PITCH_P` are 6.5, and yaw 1.0 means 1 rad/s.

## Motors and drag

- Motors are sized to hover at `MPC_THR_HOVER`, with first-order lag. Each applies its force at its own position, so centre of mass and layout affect flight; yaw reaction comes from spin direction.
- Custom frames take motor positions from the propeller transforms. The stock drone uses an X layout from `armLength` (0.16 m), because its propeller visuals (about ±0.72 m) don't match its physics.
- When motors saturate, yaw gives way first (`MC_AIRMODE` 0 desaturation).
- Body drag is quadratic per axis, from the frame's bounds (`ConfigureDrag`). Rotor drag per motor is `F = −|ω|·c·v⊥`, with the PX4 Gazebo x500 coefficient converted per frame by `c·√(kf/8.54858e-6)`.

## Two control paths

| | Keyboard / controller | `send_pcmd` (Python, labs, autograder, races) |
|---|---|---|
| Control | PX4 POSCTL, `MPC_POS_MODE` 4 (`StickAccelerationXY`) | Pitch and roll set tilt, as before the PX4 work |
| Speed | `KeyboardMaxSpeed` 10 m/s and `KeyboardMaxClimbRate` 10 m/s, × `MaxSpeed` (0.5 by default) | set by the tilt |
| Takeoff | 3 m, up to 2 m/s, 1 s ramp (`keyboard*` keys) | 1 m, up to 0.6 m/s, ramp `MPC_TKO_RAMP_T` |
| Tuning sliders | apply | never apply |

- Tilt is limited to `MPC_MAN_TILT_MAX` (15°) by default on both paths. This deliberately differs from PX4 POSCTL, which uses `MPC_TILTMAX_AIR` (45°). For `send_pcmd` only the combined pitch/roll tilt is clamped, so smaller commands are bit-identical to before.
- `KeyboardMaxSpeed` replaces `MPC_VEL_MANUAL` in every mode-4 formula: a deliberate sim substitution.
- `MPC_POS_MODE` 3 selects the older smoothed-velocity ramp, kept as a fallback. Takeoff, landing and the `send_pcmd` hold also use the ramp. Other values fall back to 4 with a warning.
- The horizontal velocity integral uses PX4's tracking anti-windup. A clamp at g·tan(tilt) wound up at 15°.
- `LevelManager.ApplyFlightMode` sets `Flight.Mode` (`Pcmd` or `PosCtl`). `Update` calls it each frame, and `HandleStart` calls it before the script's `start()` runs, so a takeoff there is a script takeoff. An Exploration session can switch paths mid-flight (START / BACK).
- Landing is at 0.6 m/s with a land detector (ground contact or `MPC_THR_MIN`, slow for 0.5 s); motors spin down on disarm.
- Only `Relaunch()` writes velocities. Everywhere else, move the drone with forces.

## Tuning sliders

The Settings pane has max tilt (10–45°, default 15), horizontal acceleration `MPC_ACC_HOR` (1–8 m/s², default 3) and rotational inertia (×0.5–2, default 1).

- `Settings` saves them in PlayerPrefs, and `MainMenu.BeginSimulation` copies them into `FlightTuning` through `Settings.ApplyFlightTuning`. Only that method and tests write `FlightTuning`.
- Tilt and acceleration at their params-file values are saved as a missing key, so the defaults aren't hard-coded twice.
- `Flight` re-applies tuning at each mode switch, not per frame. Inertia is the only physical value that changes there. At default sliders the switch must assign identical values.
- The `send_pcmd` tilt clamp stays at `manTiltMaxDeg` whatever the slider says; `tiltMax` is the separate slider value.
- Above about 31° extra tilt does nothing at the default acceleration, because mode 4 asks for at most 2·`MPC_ACC_HOR`.
- At a scaled inertia the stock rate gains can overshoot the tilt limit, by an amount that varies between runs (up to about 24° at ×0.5). This is expected.
- There is deliberately no drag slider: PX4's braking profile doesn't depend on drag, so doubling drag lengthened the stop. `Settings` deletes the old `FlightDragScale` key.
- The slider rows are hand-built under `Settings/FlightTuning` in `Main.unity`. `SettingsUI` finds the other controls by type and child order (the username is the first `InputField`), so never add an `InputField` or `Toggle` to that pane.

## Collisions and stability

- Custom frames get a convex `MeshCollider` from `AddCustomFrameCollider`, and the prefab colliders are disabled.
- Propeller hitbox discs are children of the drone, not of the spinning propellers: a collider that moves relative to its `Rigidbody` lets fast hits sink into walls.
- `CrashSystem` indexes `MotorHealth` by corner.
- A warning fires when control authority (`TryControlAuthority`) leaves the band swept in `flight-sim.json`, or the rate error oscillates for 2 s. `FrameStabilityEstimate` gives the same estimate at Build Drone.

## Older documents

`docs/flight-audit-2026-10-13.md` and `docs/handoff-flight-fixes.md` describe the controller before the PX4 port. The inertia gain scaling they discuss is gone. Their unapplied drafts (Fix 2 and section 7) were written against that code and still need owner approval.
