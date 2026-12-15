using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace UAVSim.Tests.PlayMode
{
    /// <summary>
    /// .plans/flight-tuning-settings-spec.md: the three flight-tuning sliders (max tilt, MPC_ACC_HOR,
    /// inertia x). The drag slider was removed by the owner on 2026-12-14 (PX4 position mode compensates
    /// drag, so it did not shorten the coast); drag stays physical and is checked unscaled here. Keyboard/controller (PosCtl) flies them, send_pcmd always the PX4 defaults
    /// (owner 2026-12-13); Flight re-applies them at each ControlMode switch. Uses the flight harness in
    /// FlightMotorTests.cs. Category "Tuning".
    /// </summary>
    public partial class FlightMotorTests
    {
        /// <summary>Step 3 of the plan: no saved slider value can reach a flight test.</summary>
        [SetUp]
        public void ResetFlightTuning() => TuningIsolation.ToDefaults();

        private const float NaN = float.NaN;

        private struct TuningInUse
        {
            public float tilt, acc, inertia, dragCd, rotorDrag;
            public Vector3 tensor;
            public override string ToString() => $"tilt {tilt:F2} deg, MPC_ACC_HOR {acc:F2} m/s^2, inertia x{inertia:F2}, Rigidbody inertia {tensor:F6}; drag Cd {dragCd:F3}, rotor drag c {rotorDrag:E4} (not tuned)";
        }

        private TuningInUse InUse() => new TuningInUse
        {
            tilt = (float)Get(flight, "TuningTiltDeg"),
            acc = (float)Get(flight, "TuningAccHor"),
            dragCd = (float)Get(flight, "dragCd"),
            rotorDrag = (float)Get(flight, "rotorDragSim"),
            inertia = (float)Get(flight, "TuningInertiaScale"),
            tensor = rb.inertiaTensor,
        };

        private bool Finite() =>
            float.IsFinite(drone.transform.position.x) && float.IsFinite(drone.transform.position.y) && float.IsFinite(drone.transform.position.z)
            && float.IsFinite(rb.linearVelocity.sqrMagnitude) && float.IsFinite(rb.angularVelocity.sqrMagnitude);

        // -------------------------------------------------------------------------------------
        // Evidence 1 (part): at default sliders a ControlMode switch changes nothing, bit for bit.
        // -------------------------------------------------------------------------------------

        private static readonly string[] TuningFields = { "tiltMax", "accHor", "dragCd", "rotorDragSim", "manTiltMaxDeg", "inertiaBody", "inertiaBodyInverse" };

        private Dictionary<string, object> SnapshotTuningFields()
        {
            var d = new Dictionary<string, object>();
            foreach (string f in TuningFields) d[f] = Get(flight, f);
            d["rb.inertiaTensor"] = rb.inertiaTensor;
            d["rb.inertiaTensorRotation"] = rb.inertiaTensorRotation;
            return d;
        }

        [UnityTest, Category("Tuning")]
        public IEnumerator Tuning_DefaultSwitchIsNoOp([Values("default", "cube")] string which)
        {
            yield return Fly(which == "default" ? DefaultDrone() : Cube(0.1f));
            var pcmd = SnapshotTuningFields();
            SetMode("PosCtl");
            var posctl = SnapshotTuningFields();
            yield return Steps(5);
            SetMode("Pcmd");
            var back = SnapshotTuningFields();
            var diffs = new List<string>();
            foreach (var kv in pcmd)
            {
                // Matrix4x4/Vector3 Equals compare every component exactly.
                if (!kv.Value.Equals(posctl[kv.Key])) diffs.Add($"{kv.Key}: Pcmd {kv.Value} vs PosCtl {posctl[kv.Key]}");
                if (!kv.Value.Equals(back[kv.Key])) diffs.Add($"{kv.Key}: Pcmd {kv.Value} vs back to Pcmd {back[kv.Key]}");
            }
            Report($"DEFAULT SWITCH {which}: {pcmd.Count} tuning values compared exactly over Pcmd -> PosCtl -> Pcmd; {diffs.Count} differ. In use: {InUse()}");
            Assert.IsEmpty(diffs, string.Join("\n", diffs));
            Assert.IsEmpty(errors, string.Join("\n", errors));
        }

        // -------------------------------------------------------------------------------------
        // Evidence 5 and the coordinator's switch check: send_pcmd flies the defaults whatever is
        // saved; keyboard flies the sliders; switching mid-hover is safe.
        // -------------------------------------------------------------------------------------

        [UnityTest, Category("Tuning")]
        public IEnumerator Tuning_PcmdFliesDefaults_KeyboardFliesSliders_SwitchMidHover()
        {
            float px4Tilt = Cfg("Px4", "MPC_MAN_TILT_MAX"), px4Acc = Cfg("Px4", "MPC_ACC_HOR");
            // As if the student saved these and pressed Begin: Settings (memory only) -> BeginSimulation -> FlightTuning.
            TuningIsolation.Set(45f, 6f, 2f);
            yield return Fly(DefaultDrone());
            yield return FastSteps(100);
            Vector3 unscaled = rb.inertiaTensor; // Fly() ends in Pcmd
            float cd0 = (float)Get(flight, "dragCd"), c0 = (float)Get(flight, "rotorDragSim");

            var phases = new List<string>();
            float worstTilt = 0f, worstAlt = 0f, worstRate = 0f;
            IEnumerator Phase(string mode, string label)
            {
                Vector3 p0 = drone.transform.position;
                SetMode(mode);
                TuningInUse u = InUse();
                float maxTilt = 0f, maxAlt = 0f, maxRate = 0f;
                for (int f = 0; f < 150; f++) // 3 s of hover after the switch
                {
                    yield return Steps(1);
                    Assert.IsTrue(Finite(), $"non-finite state after switching to {mode}");
                    maxTilt = Mathf.Max(maxTilt, Tilt(drone.transform));
                    maxAlt = Mathf.Max(maxAlt, Mathf.Abs(drone.transform.position.y - p0.y));
                    maxRate = Mathf.Max(maxRate, rb.angularVelocity.magnitude * Mathf.Rad2Deg);
                }
                worstTilt = Mathf.Max(worstTilt, maxTilt); worstAlt = Mathf.Max(worstAlt, maxAlt); worstRate = Mathf.Max(worstRate, maxRate);
                phases.Add($"{label}: {u}; 3 s after the switch max tilt {maxTilt:F3} deg, max altitude change {maxAlt * 1000:F2} mm, max body rate {maxRate:F3} deg/s");
                Assert.AreEqual(cd0, u.dragCd, 0f, "drag Cd must never change");
                Assert.AreEqual(c0, u.rotorDrag, 0f, "rotor drag must never change");
                if (mode == "Pcmd")
                {
                    Assert.AreEqual(px4Tilt, u.tilt, 1e-4f, "send_pcmd tilt must be MPC_MAN_TILT_MAX");
                    Assert.AreEqual(px4Acc, u.acc, 0f, "send_pcmd MPC_ACC_HOR");
                    Assert.AreEqual(1f, u.inertia, 0f, "send_pcmd inertia");
                    Assert.AreEqual(unscaled, u.tensor, "send_pcmd inertia tensor must be unscaled");
                }
                else
                {
                    Assert.AreEqual(45f, u.tilt, 1e-4f, "keyboard tilt slider");
                    Assert.AreEqual(6f, u.acc, 0f, "keyboard acceleration slider");
                    Assert.AreEqual(2f, u.inertia, 0f, "keyboard inertia slider");
                    Assert.AreEqual(2f * unscaled, u.tensor, "keyboard inertia tensor must be x2");
                }
            }

            TuningInUse start = InUse();
            phases.Add($"after Fly (send_pcmd): {start}");
            yield return Phase("PosCtl", "switch to keyboard");
            yield return Phase("Pcmd", "switch to send_pcmd");
            yield return Phase("PosCtl", "switch to keyboard again");

            // send_pcmd at full pitch + roll keeps its own 15 deg combined clamp with the tilt slider at 45.
            SetMode("Pcmd");
            Set(flight, "MaxSpeed", 1f);
            float pcmdTilt = 0f;
            for (int f = 0; f < 150; f++) { Set(flight, "ForwardSpeed", 1f); Set(flight, "StrafeSpeed", 1f); yield return Steps(1); pcmdTilt = Mathf.Max(pcmdTilt, Tilt(drone.transform)); }
            Set(flight, "ForwardSpeed", 0f); Set(flight, "StrafeSpeed", 0f);

            Report("TUNING SCOPE (sliders saved as tilt 45, acc 6, inertia x2): " + string.Join(" | ", phases) +
                   $" | worst over the three switches: tilt {worstTilt:F3} deg, altitude {worstAlt * 1000:F2} mm, body rate {worstRate:F3} deg/s" +
                   $" | send_pcmd pitch 1 + roll 1 at MaxSpeed 1 with tilt slider 45: max tilt {pcmdTilt:F2} deg");
            Assert.LessOrEqual(worstTilt, 1f, "attitude spike at a mode switch");
            Assert.LessOrEqual(worstAlt, 0.05f, "altitude spike at a mode switch");
            Assert.LessOrEqual(pcmdTilt, 15.5f, "send_pcmd tilt clamp");
            Assert.IsEmpty(errors, string.Join("\n", errors));
        }

        /// <summary>Evidence 4: the send_pcmd formula with the tilt slider at 45: the clamp is MPC_MAN_TILT_MAX, not the slider.</summary>
        [UnityTest, Category("Tuning")]
        public IEnumerator Tuning_PcmdCombinedTiltStays15AtSlider45()
        {
            TuningIsolation.Set(45f, NaN, 1f);
            yield return Fly(DefaultDrone());
            SetMode("Pcmd");
            Set(flight, "MaxSpeed", 1f);
            float limit = (float)Get(flight, "manTiltMaxDeg");
            var m = GameType("Flight").GetMethod("PcmdTiltSetpoint", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            var sp = (Vector2)m.Invoke(null, new object[] { 1f, 1f, Cfg("Sim", "pcmdMaxTiltDeg"), 1f, limit });
            float maxTilt = 0f;
            var trace = new List<float>();
            for (int f = 0; f < 200; f++)
            {
                Set(flight, "ForwardSpeed", 1f); Set(flight, "StrafeSpeed", 1f);
                yield return Steps(1);
                float t = Tilt(drone.transform);
                maxTilt = Mathf.Max(maxTilt, t);
                if (f >= 150) trace.Add(t);
            }
            float mean = 0f; foreach (float t in trace) mean += t; mean /= trace.Count;
            Report($"SEND_PCMD with tilt slider 45 (in use {InUse()}): clamp manTiltMaxDeg {limit:F2}; setpoint for pitch 1 + roll 1 at MaxSpeed 1 = ({sp.x:F3}, {sp.y:F3}) deg, combined {sp.magnitude:F3} deg; " +
                   $"flown max tilt {maxTilt:F2} deg, mean over the last 1 s {mean:F2} deg");
            Assert.AreEqual(15f, sp.magnitude, 1e-3f, "combined send_pcmd tilt setpoint");
            Assert.LessOrEqual(maxTilt, 15.5f);
            Assert.IsEmpty(errors, string.Join("\n", errors));
        }

        // -------------------------------------------------------------------------------------
        // Evidence 2: tilt sweep of the yaw reversal at MaxSpeed 0.5.
        // -------------------------------------------------------------------------------------

        [UnityTest, Category("Tuning")]
        public IEnumerator Tuning_TiltSweep_YawReversal([Values(15f, 25f, 35f, 45f)] float tilt)
        {
            TuningIsolation.Set(tilt, NaN, 1f);
            ReversalResult r = default;
            yield return FlyReversal(0.5f, -1, x => r = x);
            Report($"TILT SWEEP slider {tilt:F0} deg (in use {InUse()}): cruise {r.cruise:F3} m/s, t_half {r.tHalf:F2} s, overshoot {r.overshoot:F2} m, " +
                   $"max tilt {r.maxTilt:F2} deg (whole test {r.maxTiltAll:F2}), physics floor {r.floorHeading:F2} s, t_half / floor {r.tHalf / r.floorHeading:F2}, altitude change {r.altChange:F3} m");
            Assert.LessOrEqual(r.maxTiltAll, tilt + 0.5f, "tilt over the slider");
            Assert.IsFalse(float.IsNaN(r.tHalf), "never reached half speed along the new heading");
            Assert.IsEmpty(errors, string.Join("\n", errors));
        }

        // -------------------------------------------------------------------------------------
        // Evidence 3: each knob moves the flight the expected way.
        // -------------------------------------------------------------------------------------

        private struct StopResult { public float cruise, cruiseTilt, stopTime, stopDistance, speedLost05; }

        /// <summary>Keyboard forward at MaxSpeed 0.5 until steady, then release: stop time and distance.</summary>
        private IEnumerator ReleaseStop(float accHor, Action<StopResult> done)
        {
            TuningIsolation.Set(NaN, accHor, 1f);
            yield return Fly(DefaultDrone());
            ClearSky();
            SetMode("PosCtl");
            ForcePosMode(4);
            Set(flight, "MaxSpeed", 0.5f);
            yield return FastSteps(100);
            float dt = Time.fixedDeltaTime;
            Vector3 h0 = Flat(drone.transform.forward);
            var window = new Queue<float>();
            var tilts = new Queue<float>();
            for (int f = 0; f < 1500; f++)
            {
                Set(flight, "ForwardSpeed", 1f);
                yield return Steps(1);
                window.Enqueue(Vector3.Dot(rb.linearVelocity, h0)); tilts.Enqueue(Tilt(drone.transform));
                if (window.Count > 50) { window.Dequeue(); tilts.Dequeue(); }
                if (window.Count == 50)
                {
                    float lo = float.MaxValue, hi = float.MinValue, sum = 0f;
                    foreach (float s in window) { lo = Mathf.Min(lo, s); hi = Mathf.Max(hi, s); sum += s; }
                    if (sum / 50f > 0.5f && hi - lo <= 0.02f * (sum / 50f) && f > 500) break;
                }
            }
            var r = new StopResult { stopTime = NaN, stopDistance = NaN };
            foreach (float s in window) r.cruise += s; r.cruise /= window.Count;
            foreach (float s in tilts) r.cruiseTilt += s; r.cruiseTilt /= tilts.Count;
            Vector3 start = drone.transform.position;
            float v0 = Vector3.Dot(rb.linearVelocity, h0);
            Set(flight, "ForwardSpeed", 0f);
            for (int f = 1; f <= 600; f++)
            {
                yield return Steps(1);
                float v = Vector3.Dot(rb.linearVelocity, h0);
                if (f == 25) r.speedLost05 = v0 - v;
                if (float.IsNaN(r.stopTime) && v <= 0f) { r.stopTime = f * dt; r.stopDistance = Vector3.Dot(drone.transform.position - start, h0); }
            }
            Assert.IsTrue(Finite(), "non-finite state");
            Assert.IsEmpty(errors, string.Join("\n", errors));
            done(r);
        }

        private static string Fmt(StopResult r) =>
            $"cruise {r.cruise:F3} m/s at mean tilt {r.cruiseTilt:F2} deg; after release: speed lost in 0.5 s {r.speedLost05:F3} m/s, stopped after {r.stopTime:F2} s in {r.stopDistance:F3} m";

        [UnityTest, Category("Tuning")]
        public IEnumerator Tuning_AccelerationShortensReleaseStop()
        {
            var res = new Dictionary<float, StopResult>();
            foreach (float a in new[] { 1f, 3f, 6f, 8f })
                yield return ReleaseStop(a, r => res[a] = r);
            var parts = new List<string>();
            foreach (var kv in res) parts.Add($"MPC_ACC_HOR {kv.Key:F0}: {Fmt(kv.Value)}");
            Report("ACCELERATION knob (tilt 15): " + string.Join(" | ", parts));
            Assert.Less(res[6f].stopDistance, res[3f].stopDistance, "acceleration 6 should stop shorter than 3");
            Assert.Less(res[3f].stopDistance, res[1f].stopDistance, "acceleration 3 should stop shorter than 1");
            Assert.LessOrEqual(res[8f].stopDistance, res[6f].stopDistance + 0.01f, "acceleration 8 should not stop longer than 6");
        }


        /// <summary>Keyboard yaw step and forward-stick attitude step at an inertia multiplier.</summary>
        private IEnumerator AttitudeStep(float inertia, Action<float, float, float> done)
        {
            TuningIsolation.Set(NaN, NaN, inertia);
            yield return Fly(DefaultDrone());
            ClearSky();
            SetMode("PosCtl");
            ForcePosMode(4);
            Set(flight, "MaxSpeed", 0.5f);
            yield return FastSteps(100);
            float dt = Time.fixedDeltaTime;
            float yawTarget = Cfg("Px4", "MPC_MAN_Y_MAX") * Mathf.Deg2Rad;

            // Yaw: time to 63 % of MPC_MAN_Y_MAX, sampled every sub-step-sized frame is not possible, so
            // the crossing is interpolated between physics steps.
            float tYaw = NaN, prev = 0f;
            for (int f = 1; f <= 100 && float.IsNaN(tYaw); f++)
            {
                Set(flight, "YawSpeed", 1f);
                yield return Steps(1);
                float rate = drone.transform.InverseTransformDirection(rb.angularVelocity).y;
                float level = 0.632f * yawTarget;
                if (rate >= level) tYaw = (f - 1 + (level - prev) / Mathf.Max(rate - prev, 1e-6f)) * dt;
                prev = rate;
            }
            Set(flight, "YawSpeed", 0f);
            yield return FastSteps(150);

            // Attitude: time from the forward stick to 5 deg tilt, and the rate-loop angular
            // acceleration in the first step.
            float tTilt = NaN, prevTilt = Tilt(drone.transform), firstAcc = NaN;
            Vector3 w0 = rb.angularVelocity;
            for (int f = 1; f <= 150 && float.IsNaN(tTilt); f++)
            {
                Set(flight, "ForwardSpeed", 1f);
                yield return Steps(1);
                float t = Tilt(drone.transform);
                if (float.IsNaN(firstAcc) && (rb.angularVelocity - w0).magnitude > 1e-4f) firstAcc = (rb.angularVelocity - w0).magnitude / (f * dt);
                if (t >= 5f) tTilt = (f - 1 + (5f - prevTilt) / Mathf.Max(t - prevTilt, 1e-6f)) * dt;
                prevTilt = t;
            }
            Set(flight, "ForwardSpeed", 0f);
            Assert.IsTrue(Finite(), "non-finite state");
            Assert.IsEmpty(errors, string.Join("\n", errors));
            done(tYaw, tTilt, firstAcc);
        }

        [UnityTest, Category("Tuning")]
        public IEnumerator Tuning_InertiaSlowsAttitudeStep()
        {
            var yaw = new Dictionary<float, float>(); var tilt = new Dictionary<float, float>();
            var parts = new List<string>();
            foreach (float k in new[] { 0.5f, 1f, 2f })
            {
                yield return AttitudeStep(k, (y, t, a) => { yaw[k] = y; tilt[k] = t; parts.Add($"inertia x{k:F1}: yaw rate 63 % of MPC_MAN_Y_MAX after {y * 1000:F1} ms; forward stick to 5 deg tilt after {t * 1000:F1} ms; first-step angular acceleration {a:F2} rad/s^2"); });
            }
            Report("INERTIA knob (default drone, keyboard): " + string.Join(" | ", parts));
            Assert.Greater(yaw[2f], yaw[1f], "inertia x2 should slow the yaw step");
            Assert.Greater(yaw[1f], yaw[0.5f], "inertia x0.5 should speed up the yaw step");
            Assert.GreaterOrEqual(tilt[2f], tilt[1f], "inertia x2 should not tilt faster");
        }

        /// <summary>No crash or NaN at inertia 0.5x and 2x on three frames; stability warnings are reported.</summary>
        [UnityTest, Category("Tuning")]
        public IEnumerator Tuning_InertiaExtremes_NoCrashOrNaN([Values("default", "cube", "7inch")] string which, [Values(0.5f, 2f)] float inertia)
        {
            var warnings = new List<string>();
            void OnWarn(string m, string s, LogType t) { if (t == LogType.Warning && m.Contains("Stability warning")) warnings.Add(m); }
            Application.logMessageReceived += OnWarn;
            try
            {
                TuningIsolation.Set(NaN, NaN, inertia);
                Frame frame = which == "default" ? DefaultDrone() : which == "cube" ? Cube(0f) : SevenInch();
                yield return Fly(frame);
                SetMode("PosCtl");
                Set(flight, "MaxSpeed", 0.5f);
                Vector3 authority = (Vector3)Get(flight, "ControlAuthority");
                float target = drone.transform.position.y;
                float maxTilt = 0f, maxAlt = 0f;
                bool crashed = false;
                for (int f = 0; f < 600; f++) // forward 3 s, forward + yaw 3 s, release 6 s
                {
                    Set(flight, "ForwardSpeed", f < 300 ? 1f : 0f);
                    Set(flight, "YawSpeed", f >= 150 && f < 300 ? 1f : 0f);
                    yield return Steps(1);
                    Assert.IsTrue(Finite(), $"non-finite state at step {f}");
                    maxTilt = Mathf.Max(maxTilt, Tilt(drone.transform));
                    maxAlt = Mathf.Max(maxAlt, Mathf.Abs(drone.transform.position.y - target));
                    crashed |= crash != null && (bool)Get(crash, "IsDestroyed");
                }
                Report($"INERTIA x{inertia:F1} on {frame.name} (in use {InUse()}): control authority roll {authority.z:F0} pitch {authority.x:F0} yaw {authority.y:F0} rad/s^2 per unit torque; " +
                       $"max tilt {maxTilt:F2} deg, max altitude change {maxAlt:F3} m, crashed {crashed}; stability warnings: {(warnings.Count == 0 ? "none" : string.Join(" / ", warnings))}");
                Assert.IsFalse(crashed, "crashed");
                // The peak tilt is reported, not asserted (owner 2026-12-14): with the PX4 stock rate gains the
                // attitude can overshoot the tilt limit at a scaled inertia (measured up to 23.7 deg at 0.5x and
                // 16.7 deg at 2x), and the peak varies between runs with the launch transient.
                Assert.Less(maxAlt, 1f, "left its altitude");
                Assert.IsEmpty(errors, string.Join("\n", errors));
            }
            finally { Application.logMessageReceived -= OnWarn; }
        }
    }
}
