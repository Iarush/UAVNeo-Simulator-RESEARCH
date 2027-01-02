# Built-player stutter — spec

Date: 2026-12-15. Source: `Jitter.mp4` (commit `ac68041` on `origin/updated-physics-installer`, 11.8 s, 30 fps recording) and an interview with the owner.

## Symptom (owner's description)

- Seen in the **built player** on a powerful PC. Default drone, Default Flight, controller, chase camera (other cameras not tried).
- **Everything stutters:** the whole view jumps, and the drone also shakes on screen. It is not the drone rocking in attitude, and not the propellers.
- **Only when moving**, and **worse at speed**. Not reported while hovering or on the ground.
- **Less at high FPS**, but a little remains when climbing, and then too everything stutters.
- The in-game counter shows **FPS 19–27 (≈ 38–52 ms per frame)** for the whole clip, against the 60 FPS cap (`PerformanceOptimizer`: vSync off, `targetFrameRate` 60). The owner says this frame rate is wrong for that PC as well.
- The Editor machine is too slow to compare. The v1.0.0 build has not been compared.

## Reading of the evidence

The stutter is a **frame-pacing problem**, not a flight-model oscillation:

1. "Everything stutters" plus "worse at speed" plus "less at high FPS" is the signature of uneven frame times: at speed, each irregular frame shows a bigger jump of the world.
2. The physics step is 0.02 s (50 Hz). At about 23 FPS a frame holds 2 or 3 physics steps, unevenly. `Flight.Start` sets `RigidbodyInterpolation.Interpolate`, and no script writes the drone's transform directly (grep of `Drone/`, `LevelManagement/`, `UI/`), so the drone itself should be interpolated smoothly. Interpolation does not hide frame-time spikes.
3. The chase camera (`Drone.LateUpdate`) follows with `Vector3.Lerp(cam, target, 8 * Time.deltaTime)`. Its lag behind the drone is about speed / 8, and it depends on `deltaTime`. When frame times vary, that lag changes from frame to frame, so the drone moves on screen against the background: "the drone shakes on screen", larger at speed. This is a secondary effect that amplifies the frame-time problem; it is not the root cause.
4. The root cause is therefore **whatever keeps the build at ~20 FPS with uneven frames on a strong PC.** Not yet identified.

## Not the cause (checked)

- Per-frame logging in flight: none (all `Debug.Log` in `Flight.cs` are one-off events).
- Sync GPU readbacks (`CameraModule.Render()` + `ReadPixels`): only when Python asks for an image (`mustUpdate…` flags), not every frame in Default Flight.
- `Time.maximumDeltaTime` 0.1 s is above the observed 44 ms, so time is not being dropped.

## Candidates to measure (order)

1. **Profile the built player** (Development Build + Autoconnect Profiler, same PC, same flight): find what fills the 44 ms — CPU main thread (scripts, physics), render thread, or GPU. This settles the cause; everything below is a guess until then.
2. Extra cameras rendering every frame: the downward camera feeding the HUD minimap (enabled, renders to a RenderTexture each frame), the colour/depth cameras, and their resolution at the recorded 2230 × 1442 window.
3. Physics cost: `Flight.FixedUpdate` with 5 sub-steps, `ContinuousDynamic` collision, and the convex `MeshCollider` (custom frames only). Check `Physics.Simulate` / `FixedUpdate` time and the count of fixed steps per frame.
4. Quality settings in the build (shadows, MSAA, quality level picked for the standalone player) versus the Editor.
5. Regression check: run the v1.0.0 build on the same PC with the same flight. Same FPS → not caused by real-flight-physics.

## Fixes to consider once the cause is known

- Remove the frame-time cost found in step 1 (the main fix; also fixes the low FPS the owner wants solved).
- Make the chase camera frame-rate independent so remaining frame-time variation does not shake the drone on screen: use an exponential smoothing factor `1 - exp(-k·dt)`, or follow the interpolated position with a critically damped spring (`Vector3.SmoothDamp`). Visual only; does not touch `Flight`, labs or `send_pcmd`.
- Do not change the physics step or interpolation mode without a measurement showing they matter.

## Done when

- The build runs near the 60 FPS cap on the powerful PC, with even frame times in the profiler.
- Flying fast and climbing in the chase camera shows no visible stutter of the world or the drone.
- Flight behaviour and tests unchanged (camera change is visual only).
