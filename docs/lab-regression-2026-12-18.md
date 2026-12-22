# Lab regression, 2026-12-18

Checks the CLAUDE.md done-item "Lab code and `send_pcmd` meaning unchanged; flight timing is realistic for all drones" against the real-flight-physics work (phases 0–6). Every flight lab's `main_solution.py` was run, unmodified, against a pre-physics sim ("before") and the current sim ("after"), default drone only.

## Summary

- **One lab is worse now: w4m3 Trajectory.** It completes in both builds, but on HEAD its tracking errors are 1.2–3× larger. The orbit's max radius error is 1.6 m on a 2 m circle (0.50 m before), which no longer meets the README's "small max radius error". See [Regressions](#regressions).
- **No lab that passed before fails outright now.** Five labs passed at least once before (w2m2, w3m4, w4m1, w4m2, w4m3). All five complete on HEAD in 2 of 2 runs.
- **Takeoff is much more reliable on HEAD.** Before, the lab `Launcher` finished in only 7 of 34 runs: the old 7.5 m kinematic takeoff then descended on throttle, and stuck at 1.6 m in the 0.05 throttle deadband. On HEAD it finished in 24 of 24 runs, at 3.8–4.0 s and 0.90–0.91 m. So five labs that never got past takeoff before now reach their steps.
- **`send_pcmd` pitch/roll keep their tilt meaning.** Lab commands (≤ 0.5) are bit-identical. Yaw is deliberately slower: 1.0 = 1 rad/s instead of 200°/s, an owner decision of 2026-10-20. Throttle is unchanged. Details are under [`send_pcmd` meaning](#send_pcmd-meaning).
- **No lab code changed** for the physics work. See [Lab code](#lab-code).
- **Two problems found in the sim, not fixed:**
  - HEAD has no Python header 39 `physics_get_position`, which the lab library and upstream v1.0.1 have.
  - A `NullReferenceException` occurs when the Python client disappears mid-send.

  See [Sim problems found](#sim-problems-found).

## How it was run

| | Before | After |
|---|---|---|
| Sim | Upstream MITUavNeo `UAVSim_Windows_v1.0.1` player (commit `2f994ee`). Its `Flight.cs` is the pre-physics model, identical to this repo's `4613c45` / upstream `932080a`. | `UAVSim_Windows_v1.0.0` player from `origin/windows` `46a0d6a` ("rebuilt from main fab1a6b"). sha1-checked: `Assembly-CSharp.dll`, `flight-sim.json` and `uav-neo.params` match HEAD `fab1a6b`. |
| Level / start | Launch options `-uavsim-level <slug> -uavsim-autostart` | Main menu clicked by hand-automation (Orca, foreground, owner-approved), then **Begin Simulation**; Enter pressed after "Connection established" |
| Runs | 2 per lab. Labs that got stuck in takeoff got 2 more (w2m3, w2m4, w2m5, w2m6, w3m3, w4m1). 34 runs in all. | 2 per lab, 22 runs, plus 1 extra Lab C run with screenshots |
| Tuning | n/a | Python flight always uses PX4 defaults: the log shows `Tuning in use (send_pcmd: PX4 defaults): tilt 15.0 deg, MPC_ACC_HOR 3.00 m/s^2, inertia x1.00`. Saved keyboard sliders were not used. |

**Python and labs:**
- Interpreter: Windows CPython 3.9.25 in a uv venv, with the student `drone-venv`'s full `pip freeze` installed (numpy 1.26.2, opencv-python 4.8.1.78, …).
- Network: the labs reach the sim at `DRONE_SIM_IP=127.0.0.1`. WSL→Windows UDP is dropped by Windows Firewall even with Allow rules for `UAVSim.exe`, because those rules are Private-profile only and the WSL Hyper-V adapter is not Private. Loopback is not filtered.
- Lab copy: the installed `~/uav-neo-installer/drone-student/labs` and `library`, run from a checksum-verified scratch copy (174 files). All `main_solution.py`, solutions and `neo_lab.py` files are identical to `uav-neo-summer-course-labs` HEAD `5f5e87f`.

**Pass rule:** each lab's README "You're done when" section. The runner stops a run in one of three ways:
- 12 s after `Module complete`;
- at 300 s;
- after 90 s if `[launch] airborne` never appears ("launch-stuck").

Timings are seconds after START (the module banner).

## Per-lab results

Before and after are given as runs meeting the goal / runs. "Not reached" means takeoff never finished, so the steps never ran.

| Lab | Goal (README) | Before | After | Key timings (before → after) | Note |
|---|---|---|---|---|---|
| **w4m3 Trajectory** | Timed segment, 4-waypoint course and 2-lap orbit (r = 2 m) with **small** max error | **1/2** (1 launch-stuck) | **0/2: completes, errors too large** | Module complete 43.2 → 38.0 s (takeoff 5 s faster; steps are timed). Segment error 1.18 → 1.37–1.38 m. Course error 1.10 → 2.19–2.21 m. **Orbit radius error 0.50 → 1.59–1.62 m** | **Regression**: see below |
| w2m2 OpenCV | Hover; print white %, speckles, edge strength | 1/2 (1 launch-stuck) | 2/2 | Takeoff done 9.0 → 3.9–4.0 s. Module 18.4 → 13.0–13.4 s | Edge strength 0.72 → 0.48 (hovers at 0.90 m instead of 1.23 m, so the camera sees a different floor patch) |
| w2m3 Line regression (Lab C) | Step 1 pixel count in thousands; step 2 finite m, b; step 3 follow the line and land at its end | Not reached (0/4, launch-stuck) | Steps 1–2: 3/3. Step 3: partial | Step 1 126,203–126,418 px at 11.9–12.0 s. Step 3 ends 4.7–5.2 s after it starts | Step 3 follows the straight line to the first T-junction. The line is then out of view for `LOST_TIME` 3 s and it lands. It never turns onto a branch (screenshots, run 3). With no before data, cause not established. |
| w2m4 Gate markers (Lab D) | Detect ArUco on a gate, locate it, seek until the tag is ≥ 40 px | Not reached (0/4) | Not judged | Steps 1 and 2 each time out after 15 s. Step 3 (no timeout) runs to 300 s | README says to fly near a gate by hand first, so it cannot be judged unattended from spawn |
| w2m5 Distance (Lab D) | Measure tag, approach to ≤ 2 m | Not reached (0/4) | Not judged | Step 1 times out after 15 s. Step 2 (no timeout) runs to 300 s | Same manual-placement requirement as w2m4 |
| w2m6 Optical flow | Flow magnitude > 0; estimated velocity has the right sign and rough size | Not reached (0/4) | 2/2 (r1 rough) | Module 13.9–14.0 s. Flow 41.6 / 7.9 px per interval. Estimate vs true (x, z): (0.01, 0.06) vs (0.00, 0.17); (−0.00, 0.24) vs (0.00, 0.22) m/s | Sign right in both runs; r1 underestimates 3×. True speed is only 0.17–0.22 m/s against a 0.4 m/s request, because `send_velocity` is a lab-side P loop |
| w3m2 P altitude hold | Hold 0.5 m within 0.2 m for 3 s; then setpoints | **0/1** (stuck at 0.74 m; 1 launch-stuck) | **0/2** (stuck at 0.75 m) | Never completes in either build | **Same failure in both builds, not a regression.** At 0.75 m, KP 0.2 × 0.25 m = 0.05 throttle, which is the sim's stick deadband. Throttle is still a thrust offset, not the 12 m/s-per-unit velocity the lab assumes (`neo_lab.py:142`) |
| w3m3 PID | Step 1 hold 0.5 m; step 2 fly 4 m and stop; step 3 servo on a gate; step 4 track a reference with small error | Not reached (0/4) | Steps 1, 2, 4: 2/2. Step 3 not judged | Step 1 held 4.7 s after it starts (final 0.52–0.53 m). Step 2 "arrived" 8.0 s after it starts, with **estimated 3.10 m of 4.0 m**. Step 4 max error 0.29–0.30 m. Module 82.0–82.9 s | Step 3 prints "No gate seen; landing. Start facing a gate, up close", which needs manual placement. Step 2 stops about 0.9 m short by its own estimate (the arrive rule is "slower than 0.25 m/s after 5 s") |
| w3m4 Heading hold | Step 1 print heading after yawing at 0.15 for 4 s; step 2 hold 90° within 5° for 2 s | 1/2 (1 launch-stuck) | 2/2 | Step 1 heading 119.1° → 33.7° / 34.5°. Step 2 done 2.9 s → 6.5–6.6 s after it starts. Module 15.9 → 14.5–14.6 s | Matches the yaw change exactly: 0.15 × 200°/s × 4 s = 120°; 0.15 × 57.3°/s × 4 s = 34.4° |
| w4m1 Waypoint | Step 1 dead-reckoned position; step 2 reach (2 right, 4 fwd) within 0.5 m | 1/4 (3 launch-stuck) | 2/2 | Step 1 position (2.30, 2.30) → (1.84–1.88, 1.84–1.89) m. Step 2 arrived (1.84, 3.61) in 6.9 s → (2.10–2.11, 4.18–4.19) in 5.5–5.6 s | HEAD lands closer to the target |
| w4m2 Square | 3 m square, all four corners reached | 2/2 | 2/2 | Square (step start → corner 3) 18.3–18.5 → 21.0–22.6 s. Module 27.3–27.5 → 24.9–26.4 s | 15–20 % slower in the air; whole module faster because of takeoff |

**Run-to-run spread on HEAD:**
- Takeoff 3.8–4.0 s.
- Step and module times within 0.1–1.5 s.
- Errors within 0.03 m (w4m3) and 0.01 m (w3m3).
- Exceptions: w2m6 flow magnitude (41.6 vs 7.9 px) and its r1 velocity estimate.

**Spread before:** dominated by the bimodal takeoff (stuck at 1.6 m, or done at 1.14–1.24 m after 9.0 s).

## Regressions

### w4m3 Trajectory: tracking errors 1.2–3× larger

**What happens.** The lab's sim inner loop, `neo_lab.send_velocity` (`neo_lab.py:151-172`), turns velocity error into tilt and caps the command at `_SIM_TILT_LIMIT` 0.5 (`neo_lab.py:143`). On both builds that is 0.5 × 35° × MaxSpeed 0.5 = 8.75°.

**The orbit asks for more than that tilt can give:**
- The orbit is r = 2 m with a 6 s period: v = 2.09 m/s, needing v²/r ≈ 2.2 m/s² of centripetal acceleration.
- A real quad at 8.75° can produce at most g·tan 8.75° ≈ 1.5 m/s².
- So on HEAD the drone cannot hold the circle and swings wide.

**Likely cause: real-flight-physics phase 2**, "banking, brake drags, velocity snap … removed" (CLAUDE.md, Flight model):
- The pre-physics model braked any velocity perpendicular to the stick with `crossBrakeDrag` 6 N/(m/s) (`4613c45` `Flight.cs:209-213`, applied at `:893-905`). That steered the drone onto the commanded direction independently of tilt, so it could turn harder than its tilt allowed. Max horizontal speed before was 6.48 m/s.
- HEAD gets horizontal acceleration only from tilt, against physical body and rotor drag (phases 5 and 6).
- The course step's larger error has the same cause: it changes direction at each waypoint.

**Not a lab-code change, and not the 15° send_pcmd clamp.** The lab never commands more than 8.75°.

**Possible fixes, for the owner to decide (not done):**
- Raise `_SIM_TILT_LIMIT` in the lab library. 0.5 → about 0.75 gives about 13°, enough for 2.2 m/s². This is lab-side.
- Accept the larger errors as the physical result.

## `send_pcmd` meaning

File:line refs are at HEAD `fab1a6b`.

**Pitch and roll are still tilt, unchanged for lab-sized commands:**
- `Flight.cs:868` calls `PcmdTiltSetpoint` (`Flight.cs:1456-1467`): pitch = forward × `maxTiltAngle` × MaxSpeed, roll = −strafe × the same.
- `maxTiltAngle` is 35 (`Flight.cs:276`), loaded from `flight-sim.json` line 10 `pcmdMaxTiltDeg` 35 at `Flight.cs:1937`. `scale` is MaxSpeed (`Flight.cs:748`).
- New: the combined tilt is clamped at `manTiltMaxDeg` 15° (`Flight.cs:190`, loaded from `MPC_MAN_TILT_MAX` at `Flight.cs:1953`; `uav-neo.params` line 648).
- At the default MaxSpeed 0.5, only a combined command ≥ 0.857 reaches the clamp. Every lab command is ≤ 0.5 (≤ 8.75°), so lab tilt is bit-identical to before (`4613c45` `Flight.cs:683`, `:686`).

**Yaw changed on purpose:**
- `Flight.cs:763`: `desiredYawRate = YawSpeed × maxYawRate`. `maxYawRate` is 57.29578°/s = 1 rad/s per unit (`Flight.cs:282`, `flight-sim.json` line 11, loaded at `Flight.cs:1926`; owner decision 2026-10-20).
- It was 200°/s (`4613c45` `Flight.cs:162`), and yaw input also banked the drone up to 15° (`:185`). The banking was removed in phase 2.
- Measured: w3m4 step 1 turned 119.1° before and 33.7–34.5° on HEAD, matching 0.15 × rate × 4 s.

**Throttle is unchanged:**
- `Flight.cs:966`: `hoverThrust + VerticalSpeed × MaxSpeed × 1.8 × hoverThrust`, the same as `4613c45` `:723`.
- The deadband is unchanged: `StickDeadband` 0.05 (`Flight.cs:266`), versus 0.05 at `4613c45` `:654`.
- The labs' assumption of about 12 m/s per unit (`neo_lab.py:142`) does not match either build.

**Python side unchanged:**
- `PythonInterface.cs` is byte-identical between `4613c45` and HEAD. The `flight_send_pcmd` handler is at `:404`, `flight_takeoff` at `:463`, `flight_land` at `:473`.

**Takeoff changed (phase 4):**
- Before: a kinematic climb to 7.5 m (`4613c45` `Flight.cs:242`).
- Now: a physics climb to `launchHeight` 1.0 m (`flight-sim.json` line 6) at min(`MPC_TKO_SPEED` 1.5, `MPC_Z_VEL_MAX_UP` 0.6) m/s, with the `MPC_TKO_RAMP_T` 3 s ramp (`uav-neo.params` lines 659, 660, 686).
- Measured on HEAD: `Launcher` done at 3.8–4.0 s, every run.

**Verdict:** pitch/roll meaning unchanged, yaw rate deliberately 3.5× slower, throttle unchanged, takeoff now physical. Only w3m4's printed heading and its step 2 time visibly depend on the yaw change, and w3m4 still passes.

## Lab code

- `~/uav-neo-summer-course-labs`: git status clean at `5f5e87f`. No lab commits were made during the physics work (October–December). Its only recent commits are today's merge of upstream lab content dated 2026-07-23 (`445a96c`) and its fix-up (`5f5e87f`).
- The installed student copy that was run is identical to `5f5e87f` for every `main_solution.py`, solution file and `neo_lab.py`.
- After all runs, the student tree's 174 files still match their pre-run checksums.
- The lab library still expects 12 m/s of climb per unit throttle and a takeoff "impulse that overshoots" (`neo_lab.py:142`, `Launcher` docstring). Both describe the pre-physics sim, and neither is true on HEAD. Neither stops any lab.

## Sim problems found

Reported, not fixed:

1. **No `physics_get_position` (Python header 39) on HEAD.** *(2026-12-21: fixed in v1.1.0, PR #2; PlayMode tests and the real lab library pass.)*
   - The lab library defines it (`library/simulation/drone_core_sim.py:118`), and upstream v1.0.1 implements it (`2f994ee` `PythonInterface.cs:177`, `:474`). HEAD's `Header` enum ends at `flight_land` (`PythonInterface.cs:181`).
   - Calling it on HEAD logs `The function 39 is not supported by UAVSim` and the lab dies with `struct.error: unpack requires a buffer of 12 bytes`.
   - This breaks `NEO_RECORD` telemetry (`neo_lab.world_position`, `neo_lab.py:123-130`) and `labs/flights/*` (`flight.goto_position`). Those are not among the 11 labs here, but students may use them.
   - It is a fork/upstream gap, not a physics change. Because of it, the "after" runs have no telemetry CSV, and their timings come from the lab's console output.
2. **`NullReferenceException` in `PythonInterface.SendFragmented`.** Seen in 2 of 22 HEAD runs (w2m4 r1, w2m5 r2) when the Python process was killed during an image send. The harness hard-kills Python, which is not normal student use. The sim fell back to keyboard flight and kept running.

## Not covered

- **Custom frames.** The done-item says "all drones", but only the default drone was run.
- **A pre-physics build from this repo.** The Unity CLI has no licence here ("No valid Unity Editor license found"), so "before" is the upstream v1.0.1 player. Its `Flight.cs` matches the pre-physics model; other upstream files differ (launch options, header 39).
- **Gate labs.** w2m4, w2m5 and w3m3 step 3 need the drone placed near or facing a gate by hand, so they were not judged.
- **The student's WSL setup.** It was not used, because the firewall drops WSL→Windows UDP; the runs used a Windows interpreter with the same packages over loopback. On a student machine this blocking would stop the labs too. Worth checking separately.
- **Telemetry for HEAD runs.** Not recorded, because of problem 1.

## Commands

Scratch scripts were used: `run_before.ps1`, `run_after.ps1`, `run_lab.py`, `analyze.py`. They are not in the repo. The steps they run, which can be repeated by hand:

```powershell
# Before (upstream v1.0.1 player): level chosen and START pressed by launch options.
UAVSim_Windows_v1.0.1\UAVSim.exe -screen-fullscreen 0 -screen-width 960 -screen-height 540 `
  -uavsim-level <drone-world|lab-c-line-follower|lab-d-gate-navigation|optical-flow-sandbox> `
  -uavsim-autostart -uavsim-data-dir <dir> -uavsim-diagnostics <csv> -logFile <log>

# After (HEAD player): start it, pick the level in the menu, click Begin Simulation.
UAVSim_Windows_v1.0.0\UAVSim.exe

# Lab, from a Windows Python 3.9 with the drone-venv packages (both builds):
$env:PYTHONPATH = "<copy>\library"; $env:DRONE_SIM_IP = "127.0.0.1"
cd <copy>\labs\<week>\<module>; python -u main_solution.py -s
# On HEAD, press Enter in the sim after "Connection established".
# NEO_RECORD=<csv> was set for the before runs only (see problem 1).
```

Levels used:
- Drone World (Drone Environments): w2m2, w3m2, w3m4, w4m1, w4m2, w4m3.
- Lab C – Line Follower (UAV Neo Labs): w2m3.
- Lab D – Gate Navigation (UAV Neo Labs): w2m4, w2m5, w3m3.
- Optical Flow Sandbox (Drone Environments): w2m6.

## Follow-up: tilt limit 0.75

The owner asked for the lab-side fix suggested under [Regressions](#regressions).

**The change:**
- Repo: `uav-neo-summer-course-labs`, branch `sim-tilt-limit` (from `origin/main` `8c15c16`), commit `713a95f`.
- PR: https://github.com/Iarush/uav-neo-summer-course-labs/pull/2, merged 2026-12-21 (merge commit `3ccb150`).
- `labs/neo_lab.py:143`: `_SIM_TILT_LIMIT` goes from 0.5 to 0.75, which is 0.75 × 35° × MaxSpeed 0.5 ≈ 13.1°, still under the sim's 15° `send_pcmd` clamp.
- The real-drone branch of `send_velocity` does not use this constant.

**How it was run:** the same HEAD player and harness as above, with a scratch lab copy whose only difference is the edited `neo_lab.py`.

| w4m3 Trajectory | Before (pre-physics) | HEAD, limit 0.5 | HEAD, limit 0.75 (2 runs) |
|---|---|---|---|
| Segment max error | 1.18 m | 1.37–1.38 m | 1.36–1.37 m |
| Course max error | 1.10 m | 2.19–2.21 m | 1.75–1.76 m |
| **Orbit max radius error** | **0.50 m** | **1.59–1.62 m** | **0.51–0.59 m** |
| Module complete | 43.2 s | 38.0 s | 38.0 s |

**w4m3 result:** the orbit is back to its pre-physics error. The course error improves but stays above the pre-physics value, and the segment error is unchanged.

**The other labs, 1 run each at 0.75**, all matching the 0.5 results above:
- `send_velocity` labs:
  - w4m1 arrived at (2.11, 4.19) m in 5.5 s;
  - w4m2 square done in 20.5 s (21.0–22.6 s at 0.5);
  - w2m6 estimate (−0.02, 0.24) vs true (0.00, 0.22) m/s;
  - w3m3 step 1 held (0.52 m), step 2 "arrived" at an estimated 3.09 m, step 4 max error 0.29 m.
- Other flying labs:
  - w2m2 edge 0.48;
  - w2m3 the same 126k pixels, and step 3 stops at the first junction;
  - w3m4 34.1°, then 90° held;
  - w3m2 still stuck at 0.75 m (the throttle deadband, unrelated).
- `Launcher`, which also calls `send_velocity`: takeoff done at 3.9–4.0 s, 0.90–0.91 m, in every run.
- Not rerun: w2m4 and w2m5. They only time out without manual gate placement.

## Follow-up: WSL → Windows firewall

The owner asked: does the blocked WSL→sim UDP problem also hit the original MITUavNeo setup, or only the owner's?

**Both installers use the same mechanism.** The original `~/uav-neo-installer` (`6955440`) and the owner's fork `~/uav-neo-installer-RESEARCH` (`819f457`) work the same way:
- The library finds the sim IP as `DRONE_SIM_IP`, otherwise the WSL2 NAT default gateway (here `172.21.224.1`), otherwise `127.0.0.1` in mirrored mode (`drone_core_sim.py` `__resolve_sim_ip`).
- Neither installer writes `.wslconfig` or creates a firewall rule. `setup.sh` prints an orange "[IMPORTANT] Windows Firewall Configuration Required" block. In it, the student is told to run, once, **as Administrator**:
  ```
  New-NetFirewallRule -DisplayName "WSL2 UAVNeo Simulator" -Direction Inbound -InterfaceAlias <WSL adapter> -Action Allow -Protocol UDP -LocalPort 5064-5065
  ```
  This is original `setup.sh:380-395`, README step 5 and the README "Simulator won't connect" section. That section also gives mirrored networking as an alternative (Windows 11 22H2+).
- The fork's firewall block is identical, plus one line about allowing python.exe for the custom-frame service. Its `diagnose.py` is identical. The only difference that matters here is which sim each clones: the fork's `SIM_URL` is `Iarush/UAVNeo-Simulator-RESEARCH`.

**This machine:**
- Windows 11 Home build 26300, WSL 2.6.3, no `.wslconfig`, so NAT mode.
- `Get-NetConnectionProfile` lists only Wi-Fi (Private). The `vEthernet (WSL (Hyper-V firewall))` adapter (`172.21.224.1/20`) has no connection profile, so Windows Defender Firewall treats it as Public.
- The only `UAVSim.exe` rules are the four "Query User" rules from the first-run prompt, Inbound Allow for TCP and UDP, **Profile Private only**, for both the v1.0.1 and v1.0.0 paths.
- **The installer's `WSL2 UAVNeo Simulator` rule is not present.**
- The Hyper-V firewall for WSL is on (inbound to the VM Block, outbound Allow, loopback enabled). It does not filter WSL→host traffic.
- This session is not admin, so no rule could be added to test the fix.

**Direct test from WSL**, with the student `drone-venv` (Python 3.9.25), no `DRONE_SIM_IP`, run from a throwaway copy in `/tmp`:

| Player | Sim bound | Result |
|---|---|---|
| v1.0.1, `-uavsim-level drone-world -uavsim-autostart` | `0.0.0.0:5064/5065` | Stays at "awaiting connection" for 40 s. **Not reached** |
| HEAD v1.0.0, Begin clicked in Drone World | `0.0.0.0:5064/5065` | Same. **Not reached** |

- Control: Windows Python to `127.0.0.1` reached both players in every lab run above.
- `diagnose.py` run in the same session sent to both ports and got "No response". It still printed **"No issues detected"**, because its firewall check failed: `[Errno 8] Exec format error: 'powershell.exe'`. WSL interop is not working on this machine right now: the `WSLInterop` binfmt entry is missing, and `cmd.exe` fails the same way.
- The setup-time check that logged `[PASS] UDP send to simulator (172.21.224.1:5064-5065) — reachable` on 2026-12-15 only calls `sendto` and never waits for a reply (`setup.sh:764-781`). It passes with no sim running and no rule.

**Answer:**
- The cause is the firewall, not the sim. WSL traffic arrives on an adapter Windows treats as Public, and the sim's own rules from the first-run prompt are Private-only.
- This affects **the original setup and the owner's setup alike** on a stock student machine where the admin step is skipped. That step is the same in both installers and was not done here.
- Both players fail the same way, so it is not specific to the fork's sim.
- Not tested, because it needs admin: whether the installer's rule fixes it here.
- A known Windows rule, also not tested here: a *Block* rule for `UAVSim.exe` on Public, which Windows creates if the student cancels the first-run prompt, would override that Allow rule.

**Smallest fix:**
- **For the owner, no code:** run the installer's `New-NetFirewallRule … "WSL2 UAVNeo Simulator"` command once in an Administrator PowerShell, then rerun a lab from WSL.
- **For students (installer, both repos):** make the setup check real. It should send a request and wait for a reply while the sim is running, or say it cannot check without the sim, instead of reporting "reachable" after a bare `sendto`. `diagnose.py` should report "could not check" as an issue, not "No issues detected".
- Nothing needs to change in the sim.

**Also checked:**
- **The HEAD player has no launch options.** `-uavsim-level`, `-uavsim-autostart` and the rest are absent from HEAD's source (no `LaunchOptions.cs` at `fab1a6b`) and from the v1.0.0 player's `Assembly-CSharp.dll`.
- Upstream added them in v1.0.1 (`2f994ee`, 2026-12-05, `Scripts/Static/LaunchOptions.cs`, used by `LevelManager.cs`). This is a second upstream v1.0.1 feature the fork is missing, after header 39 `physics_get_position`.

## Follow-up 2026-12-21: firewall rule added, WSL route works

**The installer's command fails on this machine.** In an Administrator PowerShell, the README / `setup.sh` command
picks its adapter with `Get-NetAdapter -IncludeHidden | Where-Object { $_.Name -like '*WSL*' } | Select-Object -First 1`.
With WSL 2.6's Hyper-V firewall there are two matches, and the first is the hidden `vSwitch (WSL (Hyper-V firewall))`
(ifIndex 39), which has no IP interface. `New-NetFirewallRule` then fails with "The specified interface was not
found on the system." The right adapter is `vEthernet (WSL (Hyper-V firewall))` (ifIndex 42). This is a bug in
both installers' command (the fork's is identical); a student who copies it gets an error and no rule.

**Rule added here** (owner-approved, through a UAC prompt):
```
New-NetFirewallRule -DisplayName 'WSL2 UAVNeo Simulator' -Direction Inbound -InterfaceAlias 'vEthernet (WSL (Hyper-V firewall))' -Action Allow -Protocol UDP -LocalPort 5064-5065
```
Result: Inbound, Allow, Profile Any, enabled, on `vEthernet (WSL (Hyper-V firewall))`.

**WSL test after the rule**, student `drone-venv` (Python 3.9.25), no `DRONE_SIM_IP` (gateway `172.21.224.1`):

| Player | Result |
|---|---|
| v1.0.1, `-uavsim-level drone-world -uavsim-autostart` | "Connection established"; w3m4 Heading hold ran to "Module complete" (step 1 heading 117.9°, step 2 held 90.1°) |
| HEAD v1.0.0, Begin clicked in Drone World | "Connection established" (the run was not started: the harness did not see WSL's output in time to press START) |

**Conclusion:** the WSL→sim problem on this machine was the missing installer rule, now fixed. Suggested installer
fix (both repos, not done): select the adapter by `-like 'vEthernet (WSL*'` (or the one that has an IP interface)
instead of the first `*WSL*` match, and make the setup/diagnose checks wait for a reply.

**`physics_get_position`:** ported from upstream MITUavNeo/UAVNeo-Simulator#10 on branch
`feature/physics-get-position` (header 39 checked against the client enum: `flight_land` is 38 on both sides).
Not compiled or tested: the Unity CLI reports "No valid Unity Editor license found" and the licensing client
reports "No licenses were found"; Unity Hub is not installed.
