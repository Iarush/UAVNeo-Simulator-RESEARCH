---
paths:
  - "UAVSim/Assets/Tests/PlayMode/**"
---

# PlayMode tests

The run command and memory limits are in the root `CLAUDE.md`.

- **Categories:** `Baseline` (slow 20 s, 5-frame hover trace), `Sweep` (stability band sweep), `YawReversal`, `Tuning`, `Import` (uses the real bundled service), `Python`, `Launch` (launch options).
- **The bundled Python must be built** for `CustomFrameImportTests` and `Drone7InchTests`; see `.claude/rules/mass-service.md`. `Drone7InchTests` starts the service itself in `OneTimeSetUp`.
- **Most flight test files are parts of one class.** The control, takeoff, drag, hitbox and yaw files are `partial class FlightMotorTests`, so `-testFilter` needs a test name, not the file name.
- **Isolate tuning.** Every flight fixture calls `TuningIsolation.ToDefaults()` in its set-up, so slider values saved on the machine can't change results. It changes only in-memory values, never PlayerPrefs.
- **Compare steady-state values, not launch numbers.** `Fly()` loads the scene and spawns the drone on real-time frames before switching to fixed steps, so the launch transient differs between runs of unchanged code.
- **Set the control mode explicitly.** Keyboard and `send_pcmd` differ in takeoff height, speed and tuning. The tests in `FlightPosCtlTests.cs` force `MPC_POS_MODE` 3 to cover the fallback.
- **Hovering doesn't prove balance.** A frame with an off-centre centre of mass hovered as well as a balanced one, so test the motor split or the response instead.
- **Don't run import tests before Python tests in one batch.** `CustomFrameImportTests` leaves its level's UDP ports (5064 and 5065) open, so Python tests later in the same Unity process fail with "are UDP ports 5064/5065 in use?". Give them separate batches.
