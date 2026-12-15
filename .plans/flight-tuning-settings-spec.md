# Flight Tuning Sliders in the Settings Panel: Plan

Interview date: 2026-12-13. Owner of decisions: the project owner. Branch: `feature/real-flight-physics` (or a branch from it; ask before choosing).
Status: **plan only, nothing built.** Decisions D1–D4 were made by the owner on 2026-12-13. The open questions in §7 still need the owner before work starts.

---

## 1. Problem (as reported)

When flying with the keyboard (PX4 POSCTL, mode 4), the owner finds that the direction of travel follows the nose too weakly after a yaw. The owner also wants students to be able to adjust how the drone carries its momentum, so they can tune the sim by eye until it matches their real drone.

## 2. Diagnosis (from reading the code and DEVLOG 2026-11-22)

- **The stick already follows the nose.** `StickAccelerationXY.RotateIntoHeadingFrameXY` uses the current yaw while the drone is yawing (yaw setpoint NaN), as PX4 does. The lag comes from momentum, not from the stick mapping.
- **The tilt limit is what caps the turn.** Horizontal acceleration is at most g·tan(tilt). That is 2.63 m/s² at 15°. Phase 6 measured the 180° reversal at t_half **3.80 s**. The physics floor at 15° is **2.96 s**, so the drone is at 1.29 × the floor. Retuning the controller cannot gain much.
- **15° is a sim deviation (phase 6, D6).** PX4 POSCTL limits tilt with `MPC_TILTMAX_AIR`, which is 45° in `uav-neo.params`. `MPC_MAN_TILT_MAX` (15°) is for the stabilized modes. The real Neo can therefore lean further in a hard reversal; mode 4 asks for up to 2·`MPC_ACC_HOR` = 6 m/s², about 31°.
- **Mass alone does not change how the turn feels.** Motors are sized so hover is at `MPC_THR_HOVER`, so thrust scales with mass and g·tan(tilt) stays the same. Only drag/mass changes it a little. Rotational inertia changes how fast the drone tilts (about 0.1 s of the 3.8 s), not the momentum carry. The owner still wants the inertia slider (D1); its effect will be small, and the help text must say so.

## 3. Decisions (owner, 2026-12-13)

| # | Topic | Decision |
|---|---|---|
| D1 | Knobs | Four: **max tilt**, **horizontal acceleration (`MPC_ACC_HOR`)**, **drag strength multiplier**, **rotational inertia multiplier**. |
| D2 | Default tilt | **15° stays the default.** Every slider at its default gives today's flight bit for bit. |
| D3 | Where | **The main-menu Settings panel** (`SettingsUI` / `Settings`), not the flight screen or the import panel. |
| D4 | Realism rule | Each knob only scales a real physical or PX4 value. No velocity writes, no extra forces (the phase-2 rule "only `Relaunch()` writes velocities" stands). |

## 4. Knobs

| Knob | Default | Range (proposed, §7 Q1) | What it changes in `Flight.cs` | Expected effect |
|---|---|---|---|---|
| Max tilt (°) | 15 (`MPC_MAN_TILT_MAX`) | 10–45 | `tiltMax` (`ConfigureController`, `:1606`): the mode-4 `applyTiltLimit` (`:846`, `:1151`), the velocity loop's `limitTilt` (`:912`), takeoff, landing and the hold | Main knob for turning. At 45° the floor drops well below 1 s |
| Acceleration (m/s²) | 3 (`MPC_ACC_HOR`) | 1–8 | `accHor` (`:1601`): mode-4 stick acceleration and virtual drag (2·`MPC_ACC_HOR`/speed), and the mode-3/hold ramp clamp (`:866`) | Snappier start and stop. It only helps the turn once the tilt allows it |
| Drag strength (×) | 1.0 | 0–3 | `dragCd` (`ConfigureDrag`, `:1389`) and `rotorDragSim` (`:1199`), both × the multiplier | How fast it slows on its own; also lowers top speed a little |
| Rotational inertia (×) | 1.0 | 0.5–2 | `Ixx/Iyy/Izz` in `Start()` (`:605`), so `rBody.inertiaTensor`, `inertiaBody` and `inertiaBodyInverse` | How quickly it tilts and yaws. Small effect on momentum carry. PX4 rate gains are fixed, so high values can oscillate; the phase-5 stability warning reports this |

**send_pcmd is not touched.** The combined-tilt clamp in `PcmdTiltSetpoint` keeps `manTiltMaxDeg` (15°) whatever the tilt slider says, so lab code keeps its meaning. To do this, split `tiltMax` (slider) from `manTiltMaxDeg` (still read from the params file). Today they hold the same value.

**Mass is not a knob.** Its effect cancels (§2). Do not add it.

## 5. Build steps

1. **Data: `Settings` (static, PlayerPrefs).** Add `FlightTiltMaxDeg`, `FlightAccHor`, `FlightDragScale` and `FlightInertiaScale`, with defaults, load, save and `RestoreDefaults`, following the existing pattern. Clamp to the ranges on load, so a hand-edited value cannot fly a broken model.
   - **Default-tilt source:** the default must equal `MPC_MAN_TILT_MAX` and the default acceleration must equal `MPC_ACC_HOR` from `uav-neo.params`. Prefer storing "unset" (for example NaN or a flag) so `Flight` falls back to the params file, rather than hard-coding 15 and 3 a second time.
2. **Flight reads them once, at `Start()`/`ConfigureController`.** Changes apply on the next Begin, not mid-flight (the panel is on the main menu). Log one line with the four values in use, next to the existing `[Flight] PX4 position control:` log.
3. **Test isolation (important).** Batchmode tests share PlayerPrefs with the Editor on this machine. A slider value saved during a hand test would silently change every PlayMode test result. Give `Flight` one seam (for example a static `FlightTuning` that `Settings` writes and tests reset in `[SetUp]`), and make every flight test fixture reset it to defaults.
4. **UI: built by hand in the Editor (no procedural UI).** The owner (or Claude via Unity MCP in the Editor, with the owner's OK) adds to the Settings pane in `Main.unity`, for each knob, a `Label`, a legacy `UnityEngine.UI.Slider` (the pane uses legacy UI: `Dropdown`, `Toggle`, `InputField`) and a value `Text` (e.g. "15°", "1.0×"). One short help line, e.g. "Higher tilt = sharper turns. Real PX4 position mode allows 45°."
   - `SettingsUI` finds controls by **type and child order** (`GetComponentsInChildren<Dropdown/Toggle>`, `GetComponentInChildren<InputField>`). Sliders are a new type, so they do not shift those arrays, but **do not add any `InputField` or `Toggle`**: the username field is found as the first `InputField`. Wire the sliders as `public Slider` / `public Text` fields assigned in the Inspector instead of by index.
   - `SaveSettings` writes them, `Cancel` restores them (via `UpdateInputs`), `RestoreDefaultSetting` resets them. Sliders update their value label on `onValueChanged`.
   - Check that the pane still fits the 800 × 450 canvas; if not, put the new rows in a hand-built `ScrollRect` like `NodeScroll`.
5. **Docs:** CLAUDE.md Flight model section (a "Tuning sliders" bullet), README controls/settings section, DEVLOG entry with the measurements below.

## 6. Acceptance tests (Unity CLI, Editor closed, one Unity at a time; see the handoff memory notes)

1. **Defaults are bit-identical.** With all four at default, `Baseline_HoverTrace`, `FlightYawReversalTests` and `FlightDragStabilityTests` (`-testCategory "!Sweep"`) give the same numbers as the 2026-11-22 run.
2. **Tilt sweep (numbers for the owner).** Yaw reversal at MaxSpeed 0.5 with tilt 15, 25, 35 and 45°: report t_half, overshoot, max tilt and the floor for each. Expect t_half to fall as tilt rises, and max tilt never to exceed the slider + 0.5°.
3. **Each knob moves in the expected direction:** acceleration up → shorter release stop; drag × 2 → shorter coast; inertia × 2 → slower attitude step response, and no crash or NaN at 0.5× and 2× on the default drone, cube and 7-inch frames (stability warning allowed, and logged).
4. **send_pcmd unchanged:** with tilt at 45°, a send_pcmd pitch+roll command of 1.0 at MaxSpeed 1.0 still tops out at 15.0° combined tilt.
5. **Persistence:** set the sliders, Save, restart Unity, check they come back; Restore Defaults returns 15 / 3 / 1.0 / 1.0; Cancel discards changes.
6. **Hand check by the owner:** tilt at 30–45° and a forward + 180° yaw; does it feel like the real Neo?

## 7. Open questions for the owner

1. **Ranges:** are 10–45°, 1–8 m/s², drag 0–3× and inertia 0.5–2× right? (Proposed above.)
2. **Who sees them:** should the sliders also apply to the labs and autograder runs, or only to keyboard/controller flight? Applying them to labs means a student's saved setting changes their lab results (send_pcmd tilt clamp stays 15° either way).
3. **Per drone or global:** Settings is global. Should a preset also store its own tuning? (Not in this plan unless the owner asks.)
4. **Lab regression:** run it once after this change (existing decision: once at the end of all physics work)?

## 8. Out of scope

- Mass multiplier (no effect, §2), climb rate, yaw rate, and anything that changes the send_pcmd formula.
- Live tuning during flight.
- Changing the default from 15°.
