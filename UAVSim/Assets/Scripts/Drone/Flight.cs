using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Accurate quadrotor flight physics based on the full 6-DOF equations of motion.
///
/// Reference: Wil Selby, "System Modeling" (ArduCopter research)
/// https://wilselby.com/research/arducopter/modeling/
///
/// Implements:
///   - 4-motor model (spec .plans/real-flight-physics-spec.md, phase 1): motors auto-sized to
///     hover at MPC_THR_HOVER, first-order spin-up/down lag (sub-stepped), each motor's thrust
///     applied at its own position, yaw reaction KM * thrust per motor
///   - Allocation from the frame's real motor positions about the centre of mass
///   - Translational dynamics: gravity + thrust (rotated to global frame) + aerodynamic drag
///   - Rotational dynamics: motor torques + propeller gyroscopic effects
///     (rigid-body gyroscopic term wxIw is handled by Unity's Rigidbody inertia tensor)
///   - PX4 v1.17.0 attitude and rate loops, allocation with MC_AIRMODE 0 desaturation (phase 1)
///   - PX4 velocity/position loops (phase 2): with no horizontal input the drone brakes by
///     tilting (velocity setpoint ramped to zero at MPC_ACC_HOR) and then holds position;
///     altitude hold through the PX4 vertical loop. Nothing writes the velocity in flight.
///   - Arm/disarm (phase 4): physics takeoff at min(MPC_TKO_SPEED, MPC_Z_VEL_MAX_UP) to
///     launchHeight; landing at min(MPC_LAND_SPEED, MPC_Z_VEL_MAX_DN) with a land detector;
///     motors spin up and down through the lag model
///   - Phase 6 (.plans/posctl-yaw-reversal-spec.md): keyboard POSCTL runs PX4 MPC_POS_MODE 4
///     (StickAccelerationXY.cs) or, with MPC_POS_MODE 3, the smoothed-velocity ramp; tilt limited
///     to MPC_MAN_TILT_MAX (15 deg) on every path; rotor drag per motor (PX4 Gazebo x500 coefficient)
///
/// The user-facing API remains unchanged: ForwardSpeed, StrafeSpeed, VerticalSpeed,
/// YawSpeed as [-1, 1] inputs, plus MaxSpeed as a scaling factor.
/// Internally, these inputs are translated to desired attitude angles and thrust,
/// which are then achieved through a PD controller that computes individual motor speeds.
/// </summary>
public class Flight : DroneModule
{
    #region Constants â€” Physical Parameters

    /// <summary>
    /// The default value of MaxSpeed (user-facing throttle scale, 0-1).
    /// 0.50 gives responsive flight out-of-the-box; user can still bump up to 1.0.
    /// </summary>
    public const float DefaultMaxSpeed = 0.50f;

    // --------- Drone Geometry ---------

    /// <summary>
    /// Distance from the center of mass to each motor (meters).
    /// Measured from propeller center positions in our OBJ model.
    /// </summary>
    private float armLength = 0.16f;

    // --------- Motor / Propeller Model ---------
    // Spec: .plans/real-flight-physics-spec.md, section 4.2. Every frame's motors are auto-sized
    // so it hovers at MPC_THR_HOVER: Tmax = m*g / (4 * MPC_THR_HOVER) per motor.

    /// <summary>Maximum thrust of one motor (N), set per frame in Start().</summary>
    private float motorThrustMax = 1f;

    /// <summary>
    /// Thrust coefficient kf (N/(rad/s)^2), per frame: Tmax / motorSpeedMax^2. Only used to show
    /// thrust as a motor speed (MotorSpeeds), so the propeller spin range is the same for every frame.
    /// </summary>
    private float kf = 9.13e-6f;

    /// <summary>
    /// Yaw reaction moment per unit thrust (m), PX4 CA_ROTOR*_KM.
    /// </summary>
    private float yawMomentPerThrust = 0.05f;

    /// <summary>Motor time constants (s) for spin-up and spin-down (flight-sim.json).</summary>
    private float motorTauUp = 0.0125f;
    private float motorTauDown = 0.025f;

    /// <summary>Motor sub-steps per FixedUpdate (flight-sim.json).</summary>
    private int subSteps = 5;

    /// <summary>
    /// Propeller moment of inertia about the spin axis (kg*m^2).
    /// Used for the propeller gyroscopic effect: JTP * Omega_r * (w x z_body).
    /// </summary>
    private const float JTP = 3.36e-5f;

    /// <summary>
    /// Maximum motor angular velocity (rad/s). Approx 12000 RPM.
    /// </summary>
    private const float motorSpeedMax = 1256.6f;

    /// <summary>
    /// Minimum motor angular velocity (rad/s). Motors idle at 0.
    /// </summary>
    private const float motorSpeedMin = 0f;

    // --------- Inertia Tensor ---------
    // Set on the Rigidbody in Start() so Unity computes wxIw automatically.

    /// <summary>Moment of inertia about the X axis (pitch). kg*m^2.
    /// Very low for racing-style snap response.</summary>
    private float Ixx = 0.003f;

    /// <summary>Moment of inertia about the Y axis (yaw). kg*m^2.
    /// Halved for quick yaw flicks.</summary>
    private float Iyy = 0.006f;

    /// <summary>Moment of inertia about the Z axis (roll). kg*m^2.
    /// Very low for racing-style snap response.</summary>
    private float Izz = 0.003f;

    // --------- Aerodynamic Drag ---------

    // Spec 4.2 item 6: per body axis F = -1/2 * rho * Cd * A_axis * |v_axis| * v_axis, with
    // A_axis = projected bounds area x dragFillFactor (flight-sim.json), set per frame in Start().

    /// <summary>Air density at sea level (kg/m^3).</summary>
    private const float AirDensity = 1.225f;

    /// <summary>Drag coefficient Cd (flight-sim.json dragCd).</summary>
    private float dragCd = 1.0f;

    /// <summary>Drag area per body axis (m^2): x = side, y = top, z = front. Set in ConfigureDrag().</summary>
    private Vector3 dragArea = new Vector3(0.01f, 0.01f, 0.01f);

    /// <summary>
    /// Rotational drag coefficient (N*m/(rad/s)), flight-sim.json angularDragCoeff.
    /// </summary>
    private float angularDragCoeff = 0.005f;

    /// <summary>
    /// Rotor drag (spec .plans/posctl-yaw-reversal-spec.md D8), Gazebo MulticopterMotorModel form:
    /// per rotor F = -|omega| * c * v_perp, with v_perp the airflow at the rotor across its axis.
    /// c in this sim's units (N per rad/s per m/s), converted per frame in ConfigureMotors from the
    /// PX4 x500 coefficient so the force at a given thrust and airspeed matches it.
    /// </summary>
    private float rotorDragSim = 0f;

    /// <summary>Per-motor rotor drag summed over the sub-steps (body axes, N).</summary>
    private readonly Vector3[] rotorDragSum = new Vector3[4];

    /// <summary>
    /// Rotor drag of one rotor (body axes, N): -|omega| * c * v_perp, omega = sqrt(T / kf) from its
    /// thrust T, v_perp = <paramref name="airflowBody"/> (rotor velocity through still air) without
    /// its component along the rotor axis (body up). Zero at zero airspeed.
    /// </summary>
    private Vector3 RotorDrag(Vector3 airflowBody, float thrust)
    {
        if (this.rotorDragSim <= 0f || thrust <= 0f) return Vector3.zero;
        airflowBody.y = 0f;
        float omega = Mathf.Sqrt(thrust / this.kf);
        return -this.rotorDragSim * omega * airflowBody;
    }

    // --------- PX4 attitude and rate loops (v1.17.0 stock gains, FlightConfig.Px4StockGains) ---------
    // Vectors are in Unity body axes: x = pitch, y = yaw, z = roll.

    private Vector3 attitudeP;      // MC_PITCH_P, MC_YAW_P, MC_ROLL_P
    private float yawWeight;        // MC_YAW_WEIGHT
    private Vector3 rateMax;        // MC_PITCHRATE_MAX, MC_YAWRATE_MAX, MC_ROLLRATE_MAX (rad/s)
    private Vector3 rateP, rateI, rateD, rateFF, rateIntLim; // K already multiplied into P, I, D
    private Vector3 rateIntegral;
    private Vector3 previousRate;
    private bool haveRate;
    private Vector3 saturationPositive, saturationNegative; // 1 = that axis saturated last allocation

    /// <summary>PX4-normalised mix (motor command per unit normalised torque) and its column scales.</summary>
    private float[,] mixNormalised = new float[4, 3]; // columns: pitch(x), yaw(y), roll(z)

    /// <summary>Body-frame inertia tensor and its inverse (for sub-step rate propagation).</summary>
    private Matrix4x4 inertiaBody = Matrix4x4.identity;
    private Matrix4x4 inertiaBodyInverse = Matrix4x4.identity;

    /// <summary>PX4 ControlAllocationSequentialDesaturation: extra yaw headroom.</summary>
    private const float MinimumYawMargin = 0.15f;

    // --------- PX4 velocity and position loops (spec phase 2) ---------
    // PX4 v1.17.0 src/modules/mc_pos_control/PositionControl/PositionControl.cpp. The MPC_* values
    // come from the real drone's params file (they equal the PX4 defaults). World axes: y is up.

    private float xyP, xyVelP, xyVelI, xyVelD;   // MPC_XY_P, MPC_XY_VEL_P/I/D_ACC
    private float zP, zVelP, zVelI, zVelD;       // MPC_Z_P, MPC_Z_VEL_P/I/D_ACC
    private float xyVelMax, zVelMaxUp, zVelMaxDown, accHor, tiltMax, thrMin, thrMax;

    /// <summary>
    /// MPC_TILTMAX_AIR (rad), loaded but not used: real PX4 POSCTL limits the velocity loop to it
    /// (45 deg), but the owner chose MPC_MAN_TILT_MAX (15 deg) for every path (2026-11-22, spec
    /// .plans/posctl-yaw-reversal-spec.md D6). <see cref="tiltMax"/> holds that value.
    /// </summary>
    private float tiltMaxAir;

    /// <summary>MPC_MAN_TILT_MAX (deg): the send_pcmd combined-tilt clamp (D7), never changed by the
    /// tilt slider. tiltMax is the same in rad unless keyboard flight uses a tilt slider value.</summary>
    private float manTiltMaxDeg = 15f;

    // --------- Flight-tuning sliders (FlightTuning, .plans/flight-tuning-settings-spec.md) ---------
    // The unscaled values, read once in Start(); ApplyTuning() derives tiltMax, accHor and the
    // inertia from them for the current ControlMode. Drag is not tuned (owner 2026-12-14).

    private bool tuningConfigured;
    private float accHorPx4;          // MPC_ACC_HOR
    private float appliedInertiaScale = 1f;

    /// <summary>The tilt limit in use (deg): the tilt slider in keyboard flight, MPC_MAN_TILT_MAX otherwise.</summary>
    public float TuningTiltDeg => this.tiltMax * Mathf.Rad2Deg;
    /// <summary>The MPC_ACC_HOR in use (m/s^2).</summary>
    public float TuningAccHor => this.accHor;
    /// <summary>The inertia multiplier in use.</summary>
    public float TuningInertiaScale => this.appliedInertiaScale;

    /// <summary>
    /// Smallest mode-4 velocity scale (m/s). MaxSpeed can be lowered to 0 from the keyboard, and the
    /// PX4 drag coefficient is 2 * MPC_ACC_HOR / velocity scale, so the scale must stay above 0.
    /// </summary>
    private const float MinStickVelocityScale = 0.1f;
    private float velManual, manualYawRate;      // MPC_VEL_MANUAL (m/s), MPC_MAN_Y_MAX (deg/s)
    private float accUpMax, accDownMax;          // MPC_ACC_UP_MAX, MPC_ACC_DOWN_MAX (m/s^2)
    private float climbSetpoint;                 // keyboard climb-rate setpoint, ramped (m/s)
    private Vector3 velIntegral;                 // m/s^2
    private Vector3 previousVelocity;
    private bool haveVelocity;

    /// <summary>Hold: velocity setpoint ramped to zero at MPC_ACC_HOR, then a position lock.</summary>
    private bool holding;
    private Vector2 brakeVelocitySetpoint;
    private Vector2 setpointAcceleration;        // the ramp's acceleration, jerk-limited (m/s^2)
    private float jerkMax;                       // MPC_JERK_MAX (m/s^3)
    private float accHorMax;                     // MPC_ACC_HOR_MAX (m/s^2), braking
    private bool positionLocked;
    private Vector2 lockedPosition;

    /// <summary>Heading (deg) held while there is no yaw input; NaN while yawing.</summary>
    private float yawLock = float.NaN;

    /// <summary>
    /// Keyboard speed (m/s) at 1.0 x MaxSpeed. Replaces the real drone's MPC_VEL_MANUAL (1 m/s),
    /// which felt too slow to fly by hand. 10 m/s gives 5 m/s at the default MaxSpeed 0.5, about
    /// the top speed the owner flies the real Neo at (owner 2026-11-22; was 30 m/s from 2026-10-20).
    /// In MPC_POS_MODE 4 it stands in for MPC_VEL_MANUAL in every StickAccelerationXY formula.
    /// </summary>
    public const float KeyboardMaxSpeed = 10f;

    /// <summary>
    /// MPC_POS_MODE from uav-neo.params: 4 = PX4 StickAccelerationXY (acceleration based, the real
    /// drone's setting), 3 = the smoothed-velocity ramp kept as a fallback. Other values: 4, with a warning.
    /// </summary>
    private int posMode = 4;
    private static bool posModeWarned;

    /// <summary>The mode-4 stick shaping while the keyboard path is active; null otherwise (PX4 creates
    /// the flight task anew when it activates).</summary>
    private StickAccelerationXY stickAcceleration;

    /// <summary>The velocity setpoint the velocity loop used last step (PX4 _velocity_setpoint_feedback).</summary>
    private Vector2 velocitySetpointFeedback = new Vector2(float.NaN, float.NaN);

    /// <summary>Horizontal velocity setpoint (world x, z) the velocity loop tracked in the last step (telemetry/tests).</summary>
    public Vector2 HorizontalVelocitySetpoint { get; private set; }

    /// <summary>Horizontal acceleration feed-forward (world x, z) of the last step (telemetry/tests).</summary>
    public Vector2 HorizontalAccelerationSetpoint { get; private set; }

    /// <summary>
    /// Keyboard climb/descent rate (m/s) at 1.0 x MaxSpeed. Replaces the real drone's
    /// MPC_Z_VEL_MAX_UP/DN (0.6 m/s), which felt too slow to fly by hand (owner 2026-10-20).
    /// </summary>
    public const float KeyboardMaxClimbRate = 10f;

    /// <summary>Stick values below this count as released (as before).</summary>
    private const float StickDeadband = 0.05f;

    /// <summary>The position lock engages once the brake setpoint is zero and the speed is below this (m/s).</summary>
    private const float PositionLockSpeed = 0.1f;

    // --------- User Input Limits ---------

    /// <summary>
    /// send_pcmd tilt (degrees) at 1.0 x MaxSpeed (flight-sim.json pcmdMaxTiltDeg).
    /// </summary>
    private float maxTiltAngle = 35f;

    /// <summary>
    /// Maximum yaw rate the user can command (degrees/second), from flight-sim.json
    /// (pcmdMaxYawRateDegS: 1 rad/s, the real drone's limit).
    /// </summary>
    private float maxYawRate = 57.29578f;

    /// <summary>
    /// Maximum additional vertical thrust as a fraction of hover thrust.
    /// 1.8 = very punchy vertical movement.
    /// </summary>
    private const float maxVerticalThrustFraction = 1.8f;

    /// <summary>
    /// Maximum angular velocity magnitude (rad/s) before safety clamping: 1.5x the largest PX4
    /// rate limit, so it never cuts into what the rate loop commands (set in ConfigureController).
    /// </summary>
    private float maxAngularVelocity = 3.0f;

    /// <summary>
    /// Maximum tilt compensation factor for altitude hold under tilt.
    /// </summary>
    private const float maxTiltCompensation = 1.15f;

    // --------- Takeoff and landing (spec phase 4, section 4.5) ---------

    /// <summary>Height above the ground (m) the takeoff climbs to (flight-sim.json launchHeight).</summary>
    private float launchAltitude = 1.0f;

    /// <summary>Takeoff climb rate min(MPC_TKO_SPEED, MPC_Z_VEL_MAX_UP) and landing descent rate
    /// min(MPC_LAND_SPEED, MPC_Z_VEL_MAX_DN), m/s.</summary>
    private float takeoffSpeed = 0.6f, landSpeed = 0.6f;

    /// <summary>PX4 smooth takeoff (TakeoffHandling, MPC_TKO_RAMP_T): the climb-rate limit ramps
    /// from 0 to takeoffSpeed over this time (s) after arming.</summary>
    private float takeoffRampTime = 3f;

    /// <summary>Keyboard/controller takeoff (flight-sim.json keyboard*): higher and faster than the
    /// send_pcmd takeoff above, which labs rely on.</summary>
    private float keyboardLaunchAltitude = 3f, keyboardTakeoffSpeed = 2f, keyboardTakeoffRampTime = 1f;

    private float LaunchAltitudeForMode => this.Mode == ControlMode.PosCtl ? this.keyboardLaunchAltitude : this.launchAltitude;
    private float launchTime;

    /// <summary>Acceleration of the takeoff/landing climb setpoint, jerk-limited at MPC_JERK_MAX (m/s^2).</summary>
    private float climbAcceleration;

    /// <summary>The takeoff ends once within this distance of its height (m) and this vertical speed (m/s).</summary>
    private const float LaunchDoneDistance = 0.05f, LaunchDoneSpeed = 0.1f;

    /// <summary>Land detector: ground contact (or thrust at MPC_THR_MIN) with |vertical speed| below
    /// LandedSpeed for LandedTime seconds disarms.</summary>
    private const float LandedSpeed = 0.2f, LandedTime = 0.5f;
    private float landedTimer;

    /// <summary>Set by OnCollisionStay when a collider below the drone touches it; read once per step.</summary>
    private bool groundContact;

    #endregion

    #region Public Interface

    /// <summary>
    /// The input forward/backward speed, ranging from -1 (full backward) to 1 (full forward).
    /// </summary>
    public float ForwardSpeed { get; set; } = 0;

    /// <summary>
    /// The input strafe (left/right) speed, ranging from -1 (full left) to 1 (full right).
    /// </summary>
    public float StrafeSpeed { get; set; } = 0;

    /// <summary>
    /// The input vertical speed, ranging from -1 (full descent) to 1 (full ascent).
    /// </summary>
    public float VerticalSpeed { get; set; } = 0;

    /// <summary>
    /// The input yaw rotation, ranging from -1 (full left) to 1 (full right).
    /// </summary>
    public float YawSpeed { get; set; } = 0;

    /// <summary>
    /// Who is flying (spec section 4.4). Pcmd: Python send_pcmd, tilt meaning. PosCtl:
    /// keyboard/controller, PX4 position mode (sticks command velocity, release brakes and holds).
    /// </summary>
    public enum ControlMode { Pcmd, PosCtl }

    /// <summary>
    /// The input path, set by LevelManager when the simulation mode changes. Switching it re-applies
    /// the flight-tuning sliders (FlightTuning): keyboard (PosCtl) flies them, send_pcmd the PX4
    /// defaults. At default sliders the switch changes nothing.
    /// </summary>
    public ControlMode Mode
    {
        get => this.mode;
        set
        {
            if (this.mode == value) return;
            this.mode = value;
            if (this.tuningConfigured && ApplyTuning())
                CheckControlAuthority();
        }
    }
    private ControlMode mode = ControlMode.Pcmd;

    /// <summary>
    /// The max speed multiplier set by the user, ranging from 0 to 1.
    /// </summary>
    public float MaxSpeed { get; set; } = Flight.DefaultMaxSpeed;

    /// <summary>
    /// Current motor angular velocities (rad/s) for all 4 motors.
    /// Index 0 = front-right, 1 = front-left, 2 = back-left, 3 = back-right.
    /// </summary>
    public float[] MotorSpeeds { get; private set; } = new float[4];

    /// <summary>
    /// Current thrust of each motor (N) after the spin-up/down lag, same order as MotorSpeeds.
    /// </summary>
    public float[] MotorThrusts { get; private set; } = new float[4];

    /// <summary>
    /// Normalised motor commands (0-1, PX4 actuator_motors), after crash damage, same order.
    /// </summary>
    public float[] MotorCommands { get; private set; } = new float[4];

    /// <summary>
    /// Motor positions in the drone's local frame (from the propellers), same order.
    /// </summary>
    public Vector3[] MotorPositions { get; private set; } = new Vector3[4];

    /// <summary>Maximum thrust of one motor (N): weight / (4 * MPC_THR_HOVER).</summary>
    public float MotorThrustMax => this.motorThrustMax;

    /// <summary>
    /// Current motor RPMs for visualization / telemetry.
    /// </summary>
    public float[] MotorRPMs
    {
        get
        {
            float[] rpms = new float[4];
            for (int i = 0; i < 4; i++)
            {
                rpms[i] = MotorSpeeds[i] * 60f / (2f * Mathf.PI);
            }
            return rpms;
        }
    }

    /// <summary>
    /// Whether the drone is armed (motors active). Starts false.
    /// </summary>
    public bool IsArmed { get; private set; } = false;

    /// <summary>
    /// Whether the drone is currently in the auto-launch ascent phase.
    /// </summary>
    public bool IsLaunching { get; private set; } = false;

    /// <summary>
    /// Whether the drone is in auto-land mode (descending gently to ground, then disarming).
    /// </summary>
    public bool IsLanding { get; private set; } = false;

    /// <summary>
    /// The current target altitude for altitude hold (world Y coordinate).
    /// </summary>
    public float TargetAltitude { get; private set; } = 0f;

    /// <summary>
    /// The Y position of the ground where the drone spawned. Used as landing target.
    /// </summary>
    private float groundY = 0f;

    /// <summary>
    /// Arms the drone and begins the physics takeoff: the motors spin up through the lag model
    /// and the PX4 vertical loop climbs at the takeoff speed to launchAltitude above the
    /// current position, then holds altitude and position.
    /// </summary>
    public void Arm()
    {
        if (IsArmed) return;
        IsArmed = true;
        IsLaunching = true;
        IsLanding = false;
        groundY = this.transform.position.y;
        TargetAltitude = this.transform.position.y + this.LaunchAltitudeForMode;
        ResetPositionController();
        ResetRateController();

        Debug.Log($"[Flight] Armed! Launching to altitude {TargetAltitude:F2}m");
    }

    /// <summary>
    /// Re-triggers the auto-launch sequence (used after crash respawn/reset).
    /// Only works if the drone is already armed.
    /// </summary>
    public void Relaunch()
    {
        if (!IsArmed) return;
        IsLaunching = true;
        IsLanding = false;
        groundY = this.transform.position.y;
        TargetAltitude = this.transform.position.y + this.LaunchAltitudeForMode;

        // Clean start for relaunch (a respawn is a teleport)
        this.rBody.linearVelocity = Vector3.zero;
        this.rBody.angularVelocity = Vector3.zero;
        ResetPositionController();

        Debug.Log($"[Flight] Relaunching to altitude {TargetAltitude:F1}m");
    }

    /// <summary>
    /// Begins the auto-land: the drone descends at the landing speed, holding position, onto
    /// whatever surface is below (ground, rooftops, etc.), and disarms once the land detector
    /// sees it resting there.
    /// </summary>
    public void BeginLanding()
    {
        if (!IsArmed || IsLanding) return;
        IsLanding = true;
        IsLaunching = false;
        this.landedTimer = 0f;

        // Clear all user inputs
        this.ForwardSpeed = 0;
        this.StrafeSpeed = 0;
        this.VerticalSpeed = 0;
        this.YawSpeed = 0;

        Debug.Log($"[Flight] Landing initiated - descending at {this.landSpeed:F2} m/s");
    }

    /// <summary>
    /// Disarms the drone (called when the land detector triggers). The motors spin down
    /// through the lag model; nothing writes the velocity.
    /// </summary>
    private void FinishDisarm()
    {
        IsArmed = false;
        IsLanding = false;
        IsLaunching = false;
        this.ForwardSpeed = 0;
        this.StrafeSpeed = 0;
        this.VerticalSpeed = 0;
        this.YawSpeed = 0;
        TargetAltitude = this.transform.position.y;
        Debug.Log("[Flight] Landed and disarmed");
    }

    /// <summary>Ground contact for the land detector: a contact whose normal points up.</summary>
    private void OnCollisionStay(Collision collision)
    {
        for (int i = 0; i < collision.contactCount; i++)
            if (collision.GetContact(i).normal.y > 0.7f)
            {
                this.groundContact = true;
                return;
            }
    }

    /// <summary>
    /// Stops all drone movement (sets all inputs to zero).
    /// Does NOT disarm the drone.
    /// </summary>
    public void Stop()
    {
        this.ForwardSpeed = 0;
        this.StrafeSpeed = 0;
        this.VerticalSpeed = 0;
        this.YawSpeed = 0;
    }

    #endregion

    #region Private State

    /// <summary>
    /// The rigidbody of the drone.
    /// </summary>
    private Rigidbody rBody;

    // These retain the existing Rigidbody defaults until a custom frame supplies values.
    private Vector3 customCenterOfMass = Vector3.zero;
    private Quaternion customInertiaRotation = Quaternion.identity;
    private float customMass = 0f; // 0 = keep the prefab's Rigidbody mass

    /// <summary>
    /// +1 for a propeller that turns clockwise seen from above (FL, BR), -1 for counter-clockwise
    /// (FR, BL), in MotorSpeeds order. Unity is left-handed, so clockwise from above is a positive
    /// rotation about +Y, and the reaction torque on the body is -spinCW * KM * T about +Y.
    /// </summary>
    private static readonly float[] spinCW = { -1f, 1f, -1f, 1f };

    /// <summary>
    /// Allocation: motor thrusts (N) = allocation * (total thrust, torque x, torque y, torque z),
    /// torques about the centre of mass in body axes. Inverse of the effectiveness matrix built
    /// from the frame's real motor positions in Start().
    /// </summary>
    private float[,] allocation = new float[4, 4];

    /// <summary>
    /// Effectiveness: (total thrust, torque x, torque y, torque z) per newton of each motor.
    /// </summary>
    private float[,] effectiveness = new float[4, 4];


    /// <summary>
    /// Reference to the CrashSystem for damage state queries.
    /// </summary>
    private CrashSystem crashSystem;

    #endregion

    protected override void Awake()
    {
        this.rBody = this.GetComponent<Rigidbody>();
        this.crashSystem = this.GetComponent<CrashSystem>();
        base.Awake();
    }

    /// <summary>
    /// Applies mass properties calculated for a custom drone frame before Start configures
    /// the Rigidbody.
    /// </summary>
    public void ApplyCustomMassProperties(Vector3 com, Vector3 principalMoments,
        Quaternion inertiaRotation, float newArmLength, float totalMassKg)
    {
        this.customMass = totalMassKg;
        this.Ixx = principalMoments.x;
        this.Iyy = principalMoments.y;
        this.Izz = principalMoments.z;
        this.armLength = newArmLength;
        this.customCenterOfMass = com;
        this.customInertiaRotation = inertiaRotation;
    }

    private void Start()
    {
        // Colliders first: the mass properties below are explicit and must be set after any
        // collider change, which would otherwise make Unity recompute them.
        if (this.customMass > 0f)
            AddCustomFrameCollider();
        AddPropellerHitboxes();

        // === Configure Rigidbody for accurate physics ===
        this.rBody.useGravity = true;
        this.rBody.linearDamping = 0f;
        this.rBody.angularDamping = 0f;

        // Mass first: the inertia tensor below is absolute and must not be rescaled by it.
        if (this.customMass > 0f)
            this.rBody.mass = this.customMass;

        // Explicitly set center of mass (the transform origin by default).
        // Without this, Unity computes CoM from the collider shape, which can
        // be offset and causes the drone to behave as if its CoG shifts with tilt.
        this.rBody.centerOfMass = this.customCenterOfMass;

        // Set the inertia tensor so Unity correctly computes the rigid-body
        // gyroscopic term (w x Iw) in Euler's rotation equations. Unscaled here; the inertia
        // slider, if any, is applied by ApplyTuning() below.
        ApplyInertia(1f);

        ConfigureController();

        this.rBody.constraints = RigidbodyConstraints.None;
        this.rBody.maxAngularVelocity = maxAngularVelocity * 2f;
        this.rBody.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        this.rBody.interpolation = RigidbodyInterpolation.Interpolate;

        Debug.Log($"[Flight] Applied to rigidbody: mass={this.rBody.mass:F4} centerOfMass={this.rBody.centerOfMass:F4} inertiaTensor={this.rBody.inertiaTensor:F6} inertiaTensorRotation={this.rBody.inertiaTensorRotation} armLength={this.armLength:F4}");

        ConfigureMotors();
        ConfigureDrag();

        // Flight-tuning sliders for the current ControlMode; later switches re-apply them (Mode).
        this.accHorPx4 = this.accHor;
        this.tuningConfigured = true;
        ApplyTuning();

        CheckControlAuthority();

        // Initialize target altitude and ground reference
        TargetAltitude = this.transform.position.y;
        groundY = this.transform.position.y;
    }

    private void FixedUpdate()
    {
        // ================================================================
        // 0. ARM CHECK â€” if not armed, the motors spin down (lag) and nothing else runs
        // ================================================================
        bool touchingGround = this.groundContact;
        this.groundContact = false;
        if (!IsArmed)
        {
            SpinDownStep();
            return;
        }

        // ================================================================
        // 0a. LAND DETECTOR (PX4-style, simplified): resting on a surface, or the collective
        //     at MPC_THR_MIN, with low vertical speed for LandedTime -> disarm.
        // ================================================================
        if (IsLanding)
        {
            float collective = 0f;
            for (int i = 0; i < 4; i++) collective += this.MotorCommands[i];
            bool resting = touchingGround || collective <= 4f * this.thrMin + 1e-3f;
            if (resting && Mathf.Abs(this.rBody.linearVelocity.y) < LandedSpeed)
                this.landedTimer += Time.fixedDeltaTime;
            else
                this.landedTimer = 0f;
            if (this.landedTimer >= LandedTime)
            {
                FinishDisarm();
                SpinDownStep();
                return;
            }
        }

        // ================================================================
        // 0b. CRASH CHECK â€” skip all motor logic if drone is destroyed
        // ================================================================
        if (crashSystem != null && crashSystem.IsDestroyed)
        {
            ZeroMotors();
            return;
        }

        // ================================================================
        // 1. READ CURRENT STATE
        // ================================================================

        float dt = Time.fixedDeltaTime;
        Vector3 angVelBody = this.transform.InverseTransformDirection(this.rBody.angularVelocity);
        float p = angVelBody.x; // pitch rate
        float r = angVelBody.z; // roll rate

        Vector3 velocity = this.rBody.linearVelocity;
        Vector3 acceleration = this.haveVelocity ? (velocity - this.previousVelocity) / dt : Vector3.zero;
        this.previousVelocity = velocity;
        this.haveVelocity = true;

        // ================================================================
        // 2. TAKEOFF: physics climb through the vertical loop (section 4 below). Horizontal input
        //    ends the takeoff early; it completes once at its height and nearly still.
        // ================================================================
        if (IsLaunching)
        {
            if (Mathf.Abs(this.ForwardSpeed) >= StickDeadband || Mathf.Abs(this.StrafeSpeed) >= StickDeadband)
            {
                IsLaunching = false;
                TargetAltitude = this.transform.position.y;
                Debug.Log("[Flight] User took over during launch - exiting launch stabilization");
            }
            else if (Mathf.Abs(TargetAltitude - this.transform.position.y) < LaunchDoneDistance && Mathf.Abs(velocity.y) < LaunchDoneSpeed)
            {
                IsLaunching = false;
                // Hand over to altitude hold at TargetAltitude (a leftover keyboard climb setpoint
                // would otherwise re-target the current height).
                this.climbSetpoint = 0f;
                this.climbAcceleration = 0f;
                Debug.Log($"[Flight] Launch complete - entering altitude hold at {this.transform.position.y - this.groundY:F2} m above ground");
            }
        }

        float scale = this.MaxSpeed;
        float gravity = Physics.gravity.magnitude;
        float mass = this.rBody.mass;
        float hoverThrust = mass * gravity;
        float heading = this.transform.eulerAngles.y;
        bool horizontalInput = Mathf.Abs(this.ForwardSpeed) >= StickDeadband || Mathf.Abs(this.StrafeSpeed) >= StickDeadband;
        // Takeoff and landing own the vertical axis; throttle input is ignored meanwhile.
        bool autoVertical = IsLaunching || IsLanding;
        bool verticalInput = !autoVertical && Mathf.Abs(this.VerticalSpeed) >= StickDeadband;
        bool posCtl = this.Mode == ControlMode.PosCtl;

        // ================================================================
        // 3. YAW: yaw 1.0 = pcmdMaxYawRateDegS (send_pcmd) or MPC_MAN_Y_MAX (keyboard) about
        //    world up, no banking. The heading is held when the yaw input is released.
        // ================================================================
        float desiredYawRate = this.YawSpeed * (posCtl ? this.manualYawRate : maxYawRate) * Mathf.Deg2Rad;
        if (this.YawSpeed != 0f)
            this.yawLock = float.NaN;
        else if (float.IsNaN(this.yawLock))
            this.yawLock = heading;
        float yawSetpoint = float.IsNaN(this.yawLock) ? heading : this.yawLock;

        // ================================================================
        // 4. VERTICAL: send_pcmd throttle = thrust offset (as before); keyboard triggers = climb
        //    rate up to MPC_Z_VEL_MAX_UP/DN x MaxSpeed; released = PX4 altitude hold
        //    (PositionControl _positionControl/_velocityControl, z axis), limited by MPC_Z_VEL_MAX_UP/DN.
        // ================================================================
        float accelerationUp = 0f;
        bool directThrust = verticalInput && !posCtl;
        // Keyboard climb release: the climb setpoint ramps back to zero before the altitude locks.
        bool climbStopping = posCtl && !verticalInput && !autoVertical && this.climbSetpoint != 0f;
        if (verticalInput || climbStopping)
            TargetAltitude = this.transform.position.y;
        if (directThrust)
        {
            this.velIntegral.y = 0f;
        }
        else
        {
            float vzSetpoint, accelerationFeedForward = 0f;
            if (verticalInput || climbStopping || autoVertical)
            {
                // Keyboard climb, takeoff and landing: the setpoint ramps at MPC_ACC_UP_MAX /
                // MPC_ACC_DOWN_MAX, and that acceleration is fed forward (PX4 trajectory setpoint),
                // so the loop does not overshoot. Takeoff climbs at takeoffSpeed toward TargetAltitude;
                // landing descends at landSpeed until the land detector disarms.
                float target = verticalInput ? this.VerticalSpeed * KeyboardMaxClimbRate * scale : 0f;
                if (IsLaunching)
                {
                    this.launchTime += dt;
                    float speed = posCtl ? this.keyboardTakeoffSpeed : this.takeoffSpeed;
                    float rampTime = posCtl ? this.keyboardTakeoffRampTime : this.takeoffRampTime;
                    float climbLimit = speed * Mathf.Clamp01(this.launchTime / Mathf.Max(rampTime, dt));
                    target = Mathf.Clamp(this.zP * (TargetAltitude - this.transform.position.y), -this.zVelMaxDown, climbLimit);
                }
                else if (IsLanding)
                    target = -this.landSpeed;
                float rampAcceleration = target > this.climbSetpoint ? this.accUpMax : this.accDownMax;
                float ramped;
                if (autoVertical)
                {
                    // Jerk-limited, as the horizontal ramp, so the climb rate does not overshoot
                    // when the setpoint stops changing.
                    float error = target - this.climbSetpoint;
                    float wanted = Mathf.Sign(error) * Mathf.Min(rampAcceleration, Mathf.Sqrt(2f * this.jerkMax * Mathf.Abs(error)));
                    this.climbAcceleration = Mathf.MoveTowards(this.climbAcceleration, wanted, this.jerkMax * dt);
                    float step = this.climbAcceleration * dt;
                    if (Mathf.Abs(step) >= Mathf.Abs(error) && step * error > 0f)
                    {
                        step = error;
                        this.climbAcceleration = 0f;
                    }
                    ramped = this.climbSetpoint + step;
                }
                else
                {
                    this.climbAcceleration = 0f;
                    ramped = Mathf.MoveTowards(this.climbSetpoint, target, rampAcceleration * dt);
                }
                accelerationFeedForward = (ramped - this.climbSetpoint) / dt;
                this.climbSetpoint = vzSetpoint = ramped;
            }
            else
            {
                vzSetpoint = Mathf.Clamp(this.zP * (TargetAltitude - this.transform.position.y), -this.zVelMaxDown, this.zVelMaxUp);
                this.climbSetpoint = posCtl ? 0f : velocity.y;
            }
            float vzError = vzSetpoint - velocity.y;
            accelerationUp = accelerationFeedForward + this.zVelP * vzError + this.velIntegral.y - this.zVelD * acceleration.y;
            this.velIntegral.y = Mathf.Clamp(this.velIntegral.y + this.zVelI * vzError * dt, -gravity, gravity);
        }

        // ================================================================
        // 5. HORIZONTAL -> ATTITUDE SETPOINT
        //    Tilt input (send_pcmd meaning): pitch/roll = value x pcmdMaxTiltDeg x MaxSpeed,
        //    combined tilt clamped at MPC_MAN_TILT_MAX.
        //    Keyboard (PX4 POSCTL), MPC_POS_MODE 4: StickAccelerationXY turns the sticks into an
        //    acceleration with a virtual drag (steady speed KeyboardMaxSpeed x MaxSpeed), a brake
        //    boost on release and a position lock once stopped.
        //    MPC_POS_MODE 3, and send_pcmd hold: the velocity setpoint ramps toward its target
        //    (keyboard: KeyboardMaxSpeed x MaxSpeed in the heading frame; released: zero, then the
        //    position locks). Takeoff and landing use the hold. The PX4 velocity loop turns the
        //    setpoints into an acceleration, so the drone stops only by tilting.
        // ================================================================
        Quaternion attitudeSetpoint;
        bool horizontalLoop = false;
        Vector2 arwVelocityError = Vector2.zero, arwAccelerationSetpoint = Vector2.zero;
        Vector3 arwBodyUp = Vector3.up;
        // Keyboard/controller POSCTL with MPC_POS_MODE 4: PX4 FlightTaskManualAcceleration
        // (StickAccelerationXY). Takeoff and landing keep the hold below, as PX4 runs its own
        // takeoff and land tasks there; mode 4 activates when the keyboard takes over.
        bool stickAccelerationPath = posCtl && this.posMode == 4 && !IsLaunching && !IsLanding;
        if (!stickAccelerationPath)
            this.stickAcceleration = null;
        if (horizontalInput && !posCtl)
        {
            this.holding = false;
            this.positionLocked = false;
            this.velIntegral.x = this.velIntegral.z = 0f;
            // send_pcmd meaning unchanged; the combined tilt is clamped at MPC_MAN_TILT_MAX (D7).
            Vector2 tilt = PcmdTiltSetpoint(this.ForwardSpeed, this.StrafeSpeed, maxTiltAngle, scale, this.manTiltMaxDeg);
            attitudeSetpoint = Quaternion.Euler(tilt.x, yawSetpoint, tilt.y);
            this.velocitySetpointFeedback = new Vector2(float.NaN, float.NaN);
            this.HorizontalVelocitySetpoint = this.HorizontalAccelerationSetpoint = new Vector2(float.NaN, float.NaN);
        }
        else
        {
            Vector2 horizontalVelocity = new Vector2(velocity.x, velocity.z);
            Vector2 position = new Vector2(this.transform.position.x, this.transform.position.z);
            Vector2 velocitySetpoint, accelerationFeedForward;
            if (stickAccelerationPath)
            {
                if (this.stickAcceleration == null)
                    ActivateStickAcceleration(horizontalVelocity);
                StickAccelerationXY sticks = this.stickAcceleration;
                // D5: KeyboardMaxSpeed x MaxSpeed stands in for MPC_VEL_MANUAL.
                sticks.VelocityScale = Mathf.Max(this.velManual * scale, MinStickVelocityScale);
                sticks.TiltLimit = this.tiltMax;
                sticks.Gravity = gravity;
                Vector2 stick = horizontalInput ? new Vector2(this.ForwardSpeed, this.StrafeSpeed) : Vector2.zero;
                // The yaw setpoint is NaN while yawing, so the stick follows the current heading
                // (Sticks::rotateIntoHeadingFrameXY).
                sticks.GenerateSetpoints(stick, heading, this.yawLock, position, this.velocitySetpointFeedback, dt);
                // PositionControl::_positionControl: P on the locked position plus the velocity feed-forward.
                velocitySetpoint = sticks.PositionLocked
                    ? Vector2.ClampMagnitude(this.xyP * (sticks.PositionSetpoint - position) + sticks.VelocitySetpoint, this.xyVelMax)
                    : sticks.VelocitySetpoint;
                accelerationFeedForward = sticks.AccelerationSetpoint;
                this.holding = false;
                this.positionLocked = false;
            }
            else
            {
                if (!this.holding)
                {
                    this.holding = true;
                    this.brakeVelocitySetpoint = horizontalVelocity;
                    this.setpointAcceleration = Vector2.ClampMagnitude(new Vector2(acceleration.x, acceleration.z), this.accHor);
                }
                Vector2 velocityTarget = Vector2.zero;
                if (horizontalInput)
                {
                    Vector3 stick = Quaternion.Euler(0f, yawSetpoint, 0f) * new Vector3(this.StrafeSpeed, 0f, this.ForwardSpeed);
                    velocityTarget = Vector2.ClampMagnitude(new Vector2(stick.x, stick.z), 1f) * this.velManual * scale;
                    this.positionLocked = false;
                }
                // Jerk-limited ramp (PX4 trajectory, MPC_ACC_HOR / MPC_JERK_MAX): the acceleration builds
                // up and dies away at MPC_JERK_MAX, so the drone tilts in and out smoothly instead of
                // stepping. The wanted acceleration shrinks near the target so the setpoint lands on it.
                Vector2 setpointError = velocityTarget - this.brakeVelocitySetpoint;
                // MPC_ACC_HOR_MAX for speeding up, turning and braking (owner 2026-10-20: MPC_ACC_HOR felt sluggish).
                float rampAcceleration = this.accHorMax;
                Vector2 wantedAcceleration = setpointError.normalized * Mathf.Min(rampAcceleration,Mathf.Sqrt(2f * this.jerkMax * setpointError.magnitude));
                this.setpointAcceleration = Vector2.MoveTowards(this.setpointAcceleration, wantedAcceleration, this.jerkMax * dt);
                Vector2 step = this.setpointAcceleration * dt;
                if (step.magnitude >= setpointError.magnitude && Vector2.Dot(step, setpointError) > 0f)
                {
                    step = setpointError;
                    this.setpointAcceleration = Vector2.zero;
                }
                this.brakeVelocitySetpoint += step;
                // The ramp's acceleration is fed forward, as PX4 does with the trajectory setpoint.
                accelerationFeedForward = this.positionLocked ? Vector2.zero : step / dt;
                if (!horizontalInput && !this.positionLocked && this.brakeVelocitySetpoint == Vector2.zero && horizontalVelocity.magnitude < PositionLockSpeed)
                {
                    this.positionLocked = true;
                    this.lockedPosition = position;
                }

                velocitySetpoint = this.positionLocked
                    ? Vector2.ClampMagnitude(this.xyP * (this.lockedPosition - position), this.xyVelMax)
                    : this.brakeVelocitySetpoint;
            }
            this.velocitySetpointFeedback = velocitySetpoint;
            this.HorizontalVelocitySetpoint = velocitySetpoint;
            this.HorizontalAccelerationSetpoint = accelerationFeedForward;

            Vector2 velocityError = velocitySetpoint - horizontalVelocity;
            Vector2 integral = new Vector2(this.velIntegral.x, this.velIntegral.z);
            Vector2 accelerationXY = accelerationFeedForward + this.xyVelP * velocityError + integral - this.xyVelD * new Vector2(acceleration.x, acceleration.z);

            // ControlMath::limitTilt + bodyzToAttitude: thrust axis from the horizontal acceleration.
            Vector3 bodyUp = new Vector3(accelerationXY.x, gravity, accelerationXY.y).normalized;
            bodyUp = Vector3.RotateTowards(Vector3.up, bodyUp, this.tiltMax, 0f);
            attitudeSetpoint = AttitudeFromThrustAxis(bodyUp, yawSetpoint);

            // The integral is updated below, once the collective thrust is known (anti-windup).
            horizontalLoop = true;
            arwVelocityError = velocityError;
            arwAccelerationSetpoint = accelerationXY;
            arwBodyUp = bodyUp;
        }

        // Collective thrust (N).
        float desiredTotalThrust;
        if (directThrust)
        {
            // As before: hover + offset, with a capped tilt compensation.
            desiredTotalThrust = hoverThrust + this.VerticalSpeed * scale * maxVerticalThrustFraction * hoverThrust;
            float tiltFactor = Vector3.Dot(this.transform.up, Vector3.up);
            if (tiltFactor > 0.01f)
                desiredTotalThrust *= Mathf.Min(1f / tiltFactor, maxTiltCompensation);
        }
        else
        {
            // PX4 _accelerationControl: hover-normalised, divided by the setpoint tilt, MPC_THR_MIN/MAX.
            float cosTilt = Mathf.Max(Vector3.Dot(attitudeSetpoint * Vector3.up, Vector3.up), 0.1f);
            desiredTotalThrust = mass * (gravity + accelerationUp) / cosTilt;
        }
        float allMotors = 4f * this.motorThrustMax;
        desiredTotalThrust = Mathf.Clamp(desiredTotalThrust, this.thrMin * allMotors, this.thrMax * allMotors);

        if (horizontalLoop)
        {
            // PX4 v1.17.0 PositionControl::_velocityControl, horizontal integral with tracking
            // anti-windup (Rundqwist 1990): when the thrust cannot produce the commanded horizontal
            // acceleration (tilt limit, thrust limits), the integrator input is reduced by
            // 2/MPC_XY_VEL_P_ACC x the shortfall. Replaces the earlier clamp of the integral at
            // g*tan(tilt limit), which PX4 does not have and which wound up once the 15 deg limit
            // made saturation common (phase 6, DEVLOG 2026-11-22).
            Vector2 produced = new Vector2(arwBodyUp.x, arwBodyUp.z) * (desiredTotalThrust / mass);
            Vector2 integralInput = arwVelocityError;
            if (arwAccelerationSetpoint.sqrMagnitude > produced.sqrMagnitude)
                integralInput -= (2f / this.xyVelP) * (arwAccelerationSetpoint - produced);
            if (float.IsFinite(integralInput.x) && float.IsFinite(integralInput.y))
            {
                this.velIntegral.x += this.xyVelI * integralInput.x * dt;
                this.velIntegral.z += this.xyVelI * integralInput.y * dt;
            }
        }

        // ================================================================
        // 6. PX4 ATTITUDE LOOP (once per FixedUpdate) -> RATE SETPOINT
        //    PX4 v1.17.0 src/modules/mc_att_control/AttitudeControl/AttitudeControl.cpp:
        //    reduced attitude (tilt first, yaw weighted by MC_YAW_WEIGHT), rate_sp = P * error
        //    plus the yaw-rate feed-forward, limited by MC_*RATE_MAX.
        // ================================================================

        Quaternion attitude = this.transform.rotation;
        Vector3 rateSetpoint = AttitudeControl(attitude, attitudeSetpoint, desiredYawRate);

        // ================================================================
        // 7. RATE LOOP + ALLOCATION + MOTOR LAG, SUB-STEPPED (subSteps per FixedUpdate)
        //    Rate loop: PX4 src/lib/rate_control/rate_control.cpp. Allocation: PX4
        //    ControlAllocationPseudoInverse (normalised mix) + ControlAllocationSequentialDesaturation
        //    with MC_AIRMODE 0. Between sub-steps the rate is propagated from the torque applied:
        //    w += I^-1 (tau - w x Iw) dt. PhysX gets the sub-step-averaged forces once per FixedUpdate.
        // ================================================================

        float Fmax = this.motorThrustMax;
        float dtSub = Time.fixedDeltaTime / this.subSteps;
        float globalScale = crashSystem != null ? crashSystem.MotorOutputScale : 1f;
        float[] thrustSum = new float[4];
        Vector3[] rotorDragSum = this.rotorDragSum;
        for (int i = 0; i < 4; i++) rotorDragSum[i] = Vector3.zero;
        Vector3 rate = angVelBody;
        Vector3 velocityBody = this.transform.InverseTransformDirection(velocity);

        for (int s = 0; s < this.subSteps; s++)
        {
            Vector3 torqueNormalised = RateControl(rate, rateSetpoint, dtSub);
            Allocate(torqueNormalised, desiredTotalThrust, this.MotorCommands);

            // Crash damage scales the command of that corner's motor.
            if (crashSystem != null)
                for (int i = 0; i < 4; i++)
                    this.MotorCommands[i] *= crashSystem.MotorHealth[i] * globalScale;

            Vector3 torque = -this.angularDragCoeff * rate;
            for (int i = 0; i < 4; i++)
            {
                float t = MotorLagStep(this.MotorThrusts[i], this.MotorCommands[i] * Fmax, dtSub, this.motorTauUp, this.motorTauDown);
                this.MotorThrusts[i] = t;
                thrustSum[i] += t;
                Vector3 d = this.MotorPositions[i] - this.rBody.centerOfMass;
                torque += new Vector3(-d.z * t, -spinCW[i] * this.yawMomentPerThrust * t, d.x * t);

                // Rotor drag at this rotor: airflow = body velocity + w x r, minus its component
                // along the rotor axis (body up), times this rotor's speed (Gazebo form).
                Vector3 drag = RotorDrag(velocityBody + Vector3.Cross(rate, d), t);
                rotorDragSum[i] += drag;
                torque += Vector3.Cross(d, drag);
            }

            Vector3 Iw = this.inertiaBody.MultiplyVector(rate);
            rate += this.inertiaBodyInverse.MultiplyVector(torque - Vector3.Cross(rate, Iw)) * dtSub;
        }

        // ================================================================
        // 8. APPLY FORCES AND TORQUES (sub-step averages)
        // ================================================================

        float tauYawReaction = 0f;
        float Omega_r = 0f;
        for (int i = 0; i < 4; i++)
        {
            float avg = thrustSum[i] / this.subSteps;
            float wi = Mathf.Clamp(Mathf.Sqrt(this.MotorThrusts[i] / kf), motorSpeedMin, motorSpeedMax);
            this.MotorSpeeds[i] = wi;

            // Each motor pushes along body up at its own position; its rotor drag acts there too.
            Vector3 motorForce = this.transform.up * avg + this.transform.TransformDirection(rotorDragSum[i] / this.subSteps);
            this.rBody.AddForceAtPosition(motorForce, this.transform.TransformPoint(this.MotorPositions[i]));
            tauYawReaction += -spinCW[i] * this.yawMomentPerThrust * avg;
            Omega_r += spinCW[i] * wi;
        }

        // Motor drag-torque reaction about body up
        this.rBody.AddRelativeTorque(new Vector3(0f, tauYawReaction, 0f));

        // Propeller gyroscopic effect
        Vector3 propGyro = JTP * Omega_r * new Vector3(-r, 0f, p);
        this.rBody.AddRelativeTorque(propGyro);

        // Aerodynamic drag, quadratic per body axis from this frame's projected area.
        // No brake forces: the drone stops only by tilting.
        this.rBody.AddRelativeForce(DragForce(this.transform.InverseTransformDirection(velocity), this.dragArea, this.dragCd));

        DetectOscillation(rateSetpoint - angVelBody);

        // Aerodynamic angular drag
        this.rBody.AddRelativeTorque(-angularDragCoeff * angVelBody);
    }

    /// <summary>
    /// Disarmed: motor commands are 0 and each motor's thrust decays through the lag model,
    /// still pushing at its own position until it has spun down.
    /// </summary>
    private void SpinDownStep()
    {
        float dtSub = Time.fixedDeltaTime / this.subSteps;
        for (int i = 0; i < 4; i++)
        {
            this.MotorCommands[i] = 0f;
            if (this.MotorThrusts[i] <= 0f) { this.MotorSpeeds[i] = 0f; continue; }

            float sum = 0f, t = this.MotorThrusts[i];
            for (int s = 0; s < this.subSteps; s++)
            {
                t = MotorLagStep(t, 0f, dtSub, this.motorTauUp, this.motorTauDown);
                sum += t;
            }
            if (t < 1e-4f * this.motorThrustMax) t = 0f;
            this.MotorThrusts[i] = t;
            this.MotorSpeeds[i] = Mathf.Clamp(Mathf.Sqrt(t / kf), motorSpeedMin, motorSpeedMax);
            this.rBody.AddForceAtPosition(this.transform.up * (sum / this.subSteps), this.transform.TransformPoint(this.MotorPositions[i]));
        }
    }

    /// <summary>
    /// Custom frames touch the ground through a convex MeshCollider on the imported mesh (Unity
    /// simplifies the hull to at most 255 faces); the prefab's box colliders, sized for the stock
    /// body, are disabled. Falls back to a box around the mesh bounds if the hull cannot be made.
    /// The collider sits on the visual's transform, so it is at the visual scale
    /// (CustomFrameLoader.VisualScale), like the stock drone's box colliders (about 1 m for a 0.32 m
    /// drone): ground contact and landing height match what is drawn. Mass, COM and inertia are
    /// explicit, so the larger collider does not change them.
    /// </summary>
    private void AddCustomFrameCollider()
    {
        CustomFrameLoader loader = this.GetComponent<CustomFrameLoader>();
        MeshFilter visual = null;
        foreach (MeshFilter mf in this.GetComponentsInChildren<MeshFilter>(false))
            if (mf.sharedMesh != null && loader != null && mf.sharedMesh.bounds == loader.CustomFrameBounds)
                visual = mf;
        if (visual == null)
        {
            Debug.LogWarning("[Flight] Custom frame mesh not found; keeping the prefab's colliders.");
            return;
        }

        foreach (Collider c in this.GetComponentsInChildren<Collider>(true))
            if (!c.isTrigger) c.enabled = false;

        // PhysX convex cooking slows down steeply with the vertex count (measured on a subdivided
        // cube: 30k triangles 1.3 s, 120k 26 s, 252k 93 s; 1M did not finish in 9 min and used
        // 14 GB), all on the main thread. Large frames are cooked from their support points
        // instead; small frames (the 7-inch and cube fixtures) keep the full mesh, as before.
        Mesh hullSource = visual.sharedMesh.vertexCount > HullFullMeshMaxVertices
            ? BuildSupportPointMesh(visual.sharedMesh)
            : visual.sharedMesh;
        // AddComponent picks up the MeshFilter's mesh by itself, so the source is swapped in
        // before convex is switched on; the other order cooks the full mesh as a convex hull.
        MeshCollider hull = visual.gameObject.AddComponent<MeshCollider>();
        hull.sharedMesh = hullSource;
        hull.convex = true;
        if (hull.sharedMesh == null || hull.bounds.size.sqrMagnitude <= 0f)
        {
            Destroy(hull);
            BoxCollider box = visual.gameObject.AddComponent<BoxCollider>();
            box.center = visual.sharedMesh.bounds.center;
            box.size = visual.sharedMesh.bounds.size;
            Debug.LogWarning("[Flight] Convex hull failed for the custom frame; using a box around its bounds.");
            return;
        }
        Debug.Log($"[Flight] Custom frame collider: convex MeshCollider on '{visual.name}', bounds {hull.bounds.size:F4} m" +
                  (hullSource == visual.sharedMesh ? "" : $" (from {hullSource.vertexCount} support points of {visual.sharedMesh.vertexCount} vertices)"));
    }

    /// <summary>Name of the child that carries each propeller's disc collider.</summary>
    public const string PropellerHitboxName = "PropellerHitbox";

    /// <summary>Sides of the polygonal disc; the 24-gon's radius is within 0.9% of a true circle.</summary>
    private const int PropellerHitboxSides = 24;

    /// <summary>Thinnest the disc may be, as a fraction of its radius, so fast hits do not tunnel through it.</summary>
    private const float PropellerHitboxMinThicknessRatio = 0.06f;

    /// <summary>Restitution of the discs (PhysX only applies it above the project's 2 m/s bounce
    /// threshold; CrashSystem adds the push for slower hits).</summary>
    private const float PropellerBounciness = 0.5f;

    private static Mesh propellerDiscMesh;

    private readonly Dictionary<Transform, Collider> propellerHitboxes = new Dictionary<Transform, Collider>();

    /// <summary>The disc collider standing for a Propeller_N transform, or null if it has none.</summary>
    public Collider GetPropellerHitbox(Transform propeller)
    {
        return propeller != null && this.propellerHitboxes.TryGetValue(propeller, out Collider c) ? c : null;
    }

    /// <summary>
    /// Gives each Propeller_N a flat disc collider (convex 24-sided prism, 48 vertices, one shared
    /// mesh for all props) the size of the propeller as drawn, so props hit walls instead of passing
    /// through them. The disc is sized from the propeller's own mesh bounds at Start, after
    /// PropellerSpin.SetPropellerPositions has scaled the props for a custom frame, so it follows
    /// any prop size. It is a child of the drone, not of the propeller: PropellerSpin turns the
    /// propeller every frame, and a collider that moves relative to its Rigidbody lets fast hits
    /// sink into walls (by a different amount on each prop). Mass, COM and inertia are explicit, so
    /// the extra colliders do not change them. CrashSystem disables a disc when its arm breaks off.
    /// </summary>
    private void AddPropellerHitboxes()
    {
        if (propellerDiscMesh == null)
            propellerDiscMesh = BuildDiscMesh(PropellerHitboxSides);

        var bounce = new PhysicsMaterial("PropellerBounce")
        {
            bounciness = PropellerBounciness,
            bounceCombine = PhysicsMaterialCombine.Maximum,
            dynamicFriction = 0.2f,
            staticFriction = 0.2f,
            frictionCombine = PhysicsMaterialCombine.Minimum,
        };

        this.propellerHitboxes.Clear();
        foreach (Transform prop in this.GetComponentsInChildren<Transform>(true))
        {
            if (!prop.name.StartsWith("Propeller_")) continue;

            // Propeller-local bounds of every mesh under the prop (the spin axis is local Y).
            bool any = false;
            Bounds b = default;
            foreach (MeshFilter mf in prop.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                Bounds mb = mf.sharedMesh.bounds;
                for (int c = 0; c < 8; c++)
                {
                    Vector3 corner = mb.center + Vector3.Scale(mb.extents,
                        new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
                    Vector3 p = prop.InverseTransformPoint(mf.transform.TransformPoint(corner));
                    if (!any) { b = new Bounds(p, Vector3.zero); any = true; }
                    else b.Encapsulate(p);
                }
            }
            if (!any) continue;

            // As drawn, in metres. The drone root is unscaled.
            Vector3 ls = prop.lossyScale;
            float planScale = Mathf.Max(Mathf.Abs(ls.x), Mathf.Abs(ls.z));
            float radius = Mathf.Max(b.extents.x, b.extents.z) * planScale;
            if (radius <= 0f) continue;
            float thickness = Mathf.Max(b.size.y * Mathf.Abs(ls.y), radius * PropellerHitboxMinThicknessRatio);

            GameObject go = new GameObject(PropellerHitboxName);
            // "Ignore Raycast": the discs still collide, but the depth camera and level raycasts
            // (Constants.IgnoreUIMask) do not see the drone's own propellers.
            go.layer = 2;
            go.transform.SetParent(this.transform, false);
            go.transform.localPosition = this.transform.InverseTransformPoint(prop.TransformPoint(b.center));
            // The disc is symmetric, so only its axis matters (a flipped prop axis gives the same disc).
            go.transform.localRotation = Quaternion.FromToRotation(Vector3.up,
                this.transform.InverseTransformDirection(prop.up));
            go.transform.localScale = new Vector3(radius, thickness, radius);

            MeshCollider mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = propellerDiscMesh;
            mc.convex = true;
            mc.sharedMaterial = bounce;
            this.propellerHitboxes[prop] = mc;

            Debug.Log($"[Flight] Propeller hitbox for '{prop.name}': centre {go.transform.localPosition:F3}, disc radius {radius:F3} m, thickness {thickness:F3} m (as drawn).");
        }
        if (this.propellerHitboxes.Count == 0)
            Debug.LogWarning("[Flight] No propeller meshes found; propellers have no hitbox.");
    }

    /// <summary>Unit disc: radius 1 in XZ, height 1 centred on the origin, axis Y.</summary>
    private static Mesh BuildDiscMesh(int sides)
    {
        var verts = new Vector3[sides * 2];
        var tris = new List<int>();
        for (int i = 0; i < sides; i++)
        {
            float a = i * 2f * Mathf.PI / sides;
            float x = Mathf.Cos(a), z = Mathf.Sin(a);
            verts[i] = new Vector3(x, 0.5f, z);
            verts[i + sides] = new Vector3(x, -0.5f, z);
        }
        for (int i = 1; i < sides - 1; i++)
        {
            tris.Add(0); tris.Add(i + 1); tris.Add(i);
            tris.Add(sides); tris.Add(sides + i); tris.Add(sides + i + 1);
        }
        for (int i = 0; i < sides; i++)
        {
            int j = (i + 1) % sides;
            tris.Add(i); tris.Add(j); tris.Add(sides + i);
            tris.Add(j); tris.Add(sides + j); tris.Add(sides + i);
        }
        var m = new Mesh { name = "PropellerDisc" };
        m.vertices = verts;
        m.SetTriangles(tris, 0);
        m.RecalculateBounds();
        return m;
    }

    /// <summary>Above this many vertices the convex hull is cooked from support points (see AddCustomFrameCollider).</summary>
    private const int HullFullMeshMaxVertices = 30000;

    /// <summary>Directions sampled for the support points; the hull is exact at them and lies inside the true hull.</summary>
    private const int HullSupportDirections = 256;

    /// <summary>Grid cells per side for the candidate pre-filter in BuildSupportPointMesh.</summary>
    private const int HullCandidateGrid = 128;

    /// <summary>
    /// A small mesh holding, for each of HullSupportDirections directions spread evenly over the
    /// sphere (Fibonacci lattice) plus the six axes, the vertex farthest along it. Its convex hull
    /// lies inside the frame's hull, with exact bounds; elsewhere it is inside by at most about
    /// 1% of the frame's size from the direction spacing plus one candidate-grid cell (1/128 of
    /// the bounds). The triangles are a fan: convex cooking uses only the points.
    ///
    /// Candidates first (one pass): for each axis, the bounds are split into a grid of columns
    /// along it, and only the lowest and highest vertex of each column is kept. A vertex that is
    /// farthest along some direction is, within one cell, the top or bottom of its column along
    /// that direction's largest axis, so the direction pass then scans at most 6 x 128^2 points
    /// instead of every vertex.
    /// </summary>
    private static Mesh BuildSupportPointMesh(Mesh source)
    {
        Vector3[] all = source.vertices;
        Bounds bounds = source.bounds;
        Vector3 min = bounds.min, size = bounds.size;
        const int g = HullCandidateGrid;
        var candidateSet = new HashSet<int>();
        for (int axis = 0; axis < 3; axis++)
        {
            int b = (axis + 1) % 3, c = (axis + 2) % 3;
            float sb = size[b] > 0f ? g / size[b] : 0f, sc = size[c] > 0f ? g / size[c] : 0f;
            int[] lo = new int[g * g], hi = new int[g * g];
            for (int i = 0; i < lo.Length; i++) { lo[i] = -1; hi[i] = -1; }
            for (int i = 0; i < all.Length; i++)
            {
                Vector3 v = all[i];
                int cb = Mathf.Clamp((int)((v[b] - min[b]) * sb), 0, g - 1);
                int cc = Mathf.Clamp((int)((v[c] - min[c]) * sc), 0, g - 1);
                int cell = cb * g + cc;
                if (lo[cell] < 0 || v[axis] < all[lo[cell]][axis]) lo[cell] = i;
                if (hi[cell] < 0 || v[axis] > all[hi[cell]][axis]) hi[cell] = i;
            }
            for (int i = 0; i < lo.Length; i++)
            {
                if (lo[i] >= 0) candidateSet.Add(lo[i]);
                if (hi[i] >= 0) candidateSet.Add(hi[i]);
            }
        }
        var vertices = new Vector3[candidateSet.Count];
        {
            int n = 0;
            foreach (int index in candidateSet)
                vertices[n++] = all[index];
        }

        var directions = new List<Vector3>(HullSupportDirections + 6)
        {
            Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back
        };
        float golden = Mathf.PI * (3f - Mathf.Sqrt(5f));
        for (int i = 0; i < HullSupportDirections; i++)
        {
            float y = 1f - 2f * (i + 0.5f) / HullSupportDirections;
            float r = Mathf.Sqrt(1f - y * y);
            directions.Add(new Vector3(Mathf.Cos(golden * i) * r, y, Mathf.Sin(golden * i) * r));
        }

        int k = directions.Count;
        float[] dx = new float[k], dy = new float[k], dz = new float[k], best = new float[k];
        int[] bestIndex = new int[k];
        for (int d = 0; d < k; d++)
        {
            dx[d] = directions[d].x; dy[d] = directions[d].y; dz[d] = directions[d].z;
            best[d] = float.NegativeInfinity;
        }
        for (int i = 0; i < vertices.Length; i++)
        {
            float x = vertices[i].x, y = vertices[i].y, z = vertices[i].z;
            for (int d = 0; d < k; d++)
            {
                float dot = x * dx[d] + y * dy[d] + z * dz[d];
                if (dot > best[d]) { best[d] = dot; bestIndex[d] = i; }
            }
        }

        var unique = new List<int>();
        var seen = new HashSet<int>();
        foreach (int index in bestIndex)
            if (seen.Add(index)) unique.Add(index);

        var points = new Vector3[unique.Count];
        for (int i = 0; i < points.Length; i++)
            points[i] = vertices[unique[i]];
        var fan = new int[Mathf.Max(0, points.Length - 2) * 3];
        for (int i = 0, t = 0; i + 2 < points.Length; i++)
        {
            fan[t++] = 0; fan[t++] = i + 1; fan[t++] = i + 2;
        }

        var mesh = new Mesh { name = source.name + " (hull points)" };
        mesh.vertices = points;
        mesh.triangles = fan;
        mesh.RecalculateBounds();
        return mesh;
    }

    /// <summary>
    /// PX4 ControlMath::bodyzToAttitude: the attitude whose up axis is <paramref name="bodyUp"/>
    /// and whose heading is <paramref name="yawDeg"/> (degrees about world up).
    /// </summary>
    private static Quaternion AttitudeFromThrustAxis(Vector3 bodyUp, float yawDeg)
    {
        Vector3 headingForward = Quaternion.Euler(0f, yawDeg, 0f) * Vector3.forward;
        Vector3 right = Vector3.Cross(bodyUp, headingForward);
        if (right.sqrMagnitude < 1e-8f) right = Quaternion.Euler(0f, yawDeg, 0f) * Vector3.right;
        Vector3 forward = Vector3.Cross(right.normalized, bodyUp);
        return Quaternion.LookRotation(forward, bodyUp);
    }

    /// <summary>Clears the hold, heading lock and velocity-loop state (arm, launch end, relaunch).</summary>
    private void ResetPositionController()
    {
        this.velIntegral = Vector3.zero;
        this.haveVelocity = false;
        this.holding = false;
        this.positionLocked = false;
        this.yawLock = float.NaN;
        this.climbSetpoint = 0f;
        this.climbAcceleration = 0f;
        this.landedTimer = 0f;
        this.launchTime = 0f;
        this.stickAcceleration = null;
        this.velocitySetpointFeedback = new Vector2(float.NaN, float.NaN);
        this.HorizontalVelocitySetpoint = this.HorizontalAccelerationSetpoint = new Vector2(float.NaN, float.NaN);
    }

    /// <summary>
    /// PX4 FlightTaskManualAcceleration::activate: a fresh StickAccelerationXY, position unlocked,
    /// velocity and acceleration from the last trajectory setpoint (the measured velocity if the
    /// last step had none, e.g. a send_pcmd tilt).
    /// </summary>
    private void ActivateStickAcceleration(Vector2 horizontalVelocity)
    {
        var sticks = new StickAccelerationXY { AccHor = this.accHor, JerkMax = this.jerkMax, TiltLimit = this.tiltMax };
        sticks.ResetPosition();
        Vector2 lastVelocity = this.HorizontalVelocitySetpoint;
        sticks.ResetVelocity(float.IsFinite(lastVelocity.x) && float.IsFinite(lastVelocity.y) ? lastVelocity : horizontalVelocity);
        sticks.ResetAcceleration(this.HorizontalAccelerationSetpoint);
        this.stickAcceleration = sticks;
    }

    /// <summary>
    /// send_pcmd tilt (deg): pitch = forward x pcmdMaxTiltDeg x MaxSpeed, roll = -strafe x the same,
    /// as before; the combined tilt (the length of (pitch, roll)) is clamped at
    /// <paramref name="limitDeg"/> keeping its direction (spec D7). Below the limit the result is
    /// exactly the old formula.
    /// </summary>
    public static Vector2 PcmdTiltSetpoint(float forward, float strafe, float maxTiltDeg, float scale, float limitDeg)
    {
        float desiredPitch = forward * maxTiltDeg * scale;
        float desiredRoll = -strafe * maxTiltDeg * scale;
        float combined = Mathf.Sqrt(desiredPitch * desiredPitch + desiredRoll * desiredRoll);
        if (combined > limitDeg)
        {
            float k = limitDeg / combined;
            desiredPitch *= k;
            desiredRoll *= k;
        }
        return new Vector2(desiredPitch, desiredRoll);
    }

    /// <summary>
    /// Sizes the motors for this frame, finds their positions and builds the allocation.
    /// Runs in Start(), after the Rigidbody has its mass and centre of mass.
    /// </summary>
    private void ConfigureMotors()
    {
        float hover = FlightConfig.Px4("MPC_THR_HOVER");
        this.yawMomentPerThrust = FlightConfig.Px4("CA_ROTOR0_KM");
        this.motorTauUp = FlightConfig.Sim("motorTimeConstantUp");
        this.motorTauDown = FlightConfig.Sim("motorTimeConstantDown");
        this.subSteps = Mathf.Max(1, Mathf.RoundToInt(FlightConfig.Sim("subSteps")));

        this.motorThrustMax = this.rBody.mass * Physics.gravity.magnitude / (4f * hover);
        this.kf = this.motorThrustMax / (motorSpeedMax * motorSpeedMax);

        // Rotor drag (D8): the x500 coefficient c is per rad/s of ITS motor (kf_x500). The same
        // thrust T spins this sim's motor at sqrt(T/kf) instead of sqrt(T/kf_x500), so
        // c_sim = c * sqrt(kf / kf_x500) gives the same force at the same thrust and airspeed.
        float rotorDragSource = FlightConfig.Sim("rotorDragCoeff");
        float rotorDragSourceKf = FlightConfig.Sim("rotorDragMotorConstant");
        this.rotorDragSim = rotorDragSource > 0f && rotorDragSourceKf > 0f ? rotorDragSource * Mathf.Sqrt(this.kf / rotorDragSourceKf) : 0f;
        float hoverPerRotor = this.motorThrustMax * hover;
        Debug.Log($"[Flight] Rotor drag: c {rotorDragSource:E4} (x500, kf {rotorDragSourceKf:E4}) -> c_sim {this.rotorDragSim:E4} N/(rad/s)/(m/s) for kf {this.kf:E4}; " +
                  $"at hover ({hoverPerRotor:F3} N per rotor) {this.rotorDragSim * Mathf.Sqrt(hoverPerRotor / this.kf):F4} N per m/s per rotor");

        // The stock prefab's propeller visuals sit at about 0.72 m, far outside its physical
        // 0.16 m arm and 0.003 kg*m^2 inertia, so only a custom frame (propellers moved onto its
        // motors by CustomFrameLoader) takes positions from the propellers.
        string source;
        if (this.customMass > 0f)
            source = FindMotorPositions(this.MotorPositions) ? "propellers" : "fallback X layout from armLength";
        else
        {
            FallbackMotorPositions(this.MotorPositions, this.armLength);
            source = "stock X layout from armLength";
        }
        if (!BuildAllocation(this.MotorPositions, this.rBody.centerOfMass, this.yawMomentPerThrust, this.allocation))
        {
            Debug.LogError("[Flight] Motor layout gives no control authority on some axis; using the fallback X layout.");
            FallbackMotorPositions(this.MotorPositions, this.armLength);
            source = "fallback X layout from armLength";
            BuildAllocation(this.MotorPositions, this.rBody.centerOfMass, this.yawMomentPerThrust, this.allocation);
        }
        BuildNormalisedMix();

        Debug.Log($"[Flight] Motors: Tmax={this.motorThrustMax:F3} N each (hover at {hover:F2}), kf={this.kf:E3}, KM={this.yawMomentPerThrust:F3}, " +
                  $"tau up/down={this.motorTauUp:F4}/{this.motorTauDown:F4} s, {this.subSteps} sub-steps; positions from {source}: " +
                  $"FR {this.MotorPositions[0]:F4} FL {this.MotorPositions[1]:F4} BL {this.MotorPositions[2]:F4} BR {this.MotorPositions[3]:F4}");
    }

    /// <summary>
    /// Motor positions in the drone's local frame, taken from the four Propeller_N objects
    /// (which CustomFrameLoader has already moved onto a custom frame's motors) and keyed by
    /// corner. Returns false and fills the fallback X layout if there is not one per corner.
    /// </summary>
    private bool FindMotorPositions(Vector3[] positions)
    {
        bool[] seen = new bool[4];
        int count = 0;
        // The propellers are drawn at the frame's visual scale (CustomFrameLoader.VisualScale);
        // physics uses real size, so divide it out.
        CustomFrameLoader loader = this.GetComponent<CustomFrameLoader>();
        float visualScale = loader != null && loader.VisualScale > 0f ? loader.VisualScale : 1f;
        foreach (Transform t in this.GetComponentsInChildren<Transform>(true))
        {
            if (!t.name.StartsWith("Propeller_")) continue;
            Vector3 local = this.transform.InverseTransformPoint(t.position) / visualScale;
            int index = MotorQuadrants.MotorIndex(MotorQuadrants.ClassifyUnity(local));
            if (seen[index]) { count = -1; break; }
            seen[index] = true;
            positions[index] = local;
            count++;
        }
        if (count == 4) return true;

        Debug.LogWarning("[Flight] Did not find one propeller per corner; motor positions use an X layout from armLength.");
        FallbackMotorPositions(positions, this.armLength);
        return false;
    }

    private static void FallbackMotorPositions(Vector3[] positions, float arm)
    {
        float a = arm / Mathf.Sqrt(2f);
        positions[0] = new Vector3(a, 0f, a);    // FR
        positions[1] = new Vector3(-a, 0f, a);   // FL
        positions[2] = new Vector3(-a, 0f, -a);  // BL
        positions[3] = new Vector3(a, 0f, -a);   // BR
    }

    /// <summary>
    /// Builds the allocation (inverse effectiveness): thrust of motor i =
    /// A[i,0]*total + A[i,1]*torqueX + A[i,2]*torqueY + A[i,3]*torqueZ (body axes, about the COM).
    /// A motor at d (from the COM) with thrust T along body up gives torque d x (0, T, 0) =
    /// (-d.z*T, 0, d.x*T), plus the yaw reaction -spinCW*KM*T about up.
    /// </summary>
    private bool BuildAllocation(Vector3[] positions, Vector3 com, float km, float[,] result)
        => ComputeAllocation(positions, com, km, result, this.effectiveness);

    private static bool ComputeAllocation(Vector3[] positions, Vector3 com, float km, float[,] result, float[,] effectiveness)
    {
        double[,] b = new double[4, 4];
        for (int i = 0; i < 4; i++)
        {
            Vector3 d = positions[i] - com;
            b[0, i] = 1.0;
            b[1, i] = -d.z;
            b[2, i] = -spinCW[i] * km;
            b[3, i] = d.x;
            if (effectiveness != null)
                for (int a = 0; a < 4; a++) effectiveness[a, i] = (float)b[a, i];
        }
        if (!Invert4(b, out double[,] inv)) return false;
        for (int i = 0; i < 4; i++)
            for (int j = 0; j < 4; j++)
            {
                if (!double.IsFinite(inv[i, j])) return false;
                result[i, j] = (float)inv[i, j];
            }
        return true;
    }

    /// <summary>Gauss-Jordan inverse with partial pivoting; false if (near) singular.</summary>
    private static bool Invert4(double[,] m, out double[,] inv)
    {
        const int n = 4;
        double[,] a = (double[,])m.Clone();
        inv = new double[n, n];
        for (int i = 0; i < n; i++) inv[i, i] = 1.0;

        for (int c = 0; c < n; c++)
        {
            int pivot = c;
            for (int r = c + 1; r < n; r++)
                if (System.Math.Abs(a[r, c]) > System.Math.Abs(a[pivot, c])) pivot = r;
            if (System.Math.Abs(a[pivot, c]) < 1e-9) return false;
            for (int k = 0; k < n; k++)
            {
                (a[c, k], a[pivot, k]) = (a[pivot, k], a[c, k]);
                (inv[c, k], inv[pivot, k]) = (inv[pivot, k], inv[c, k]);
            }
            double scale = 1.0 / a[c, c];
            for (int k = 0; k < n; k++) { a[c, k] *= scale; inv[c, k] *= scale; }
            for (int r = 0; r < n; r++)
            {
                if (r == c) continue;
                double f = a[r, c];
                if (f == 0.0) continue;
                for (int k = 0; k < n; k++) { a[r, k] -= f * a[c, k]; inv[r, k] -= f * inv[c, k]; }
            }
        }
        return true;
    }

    /// <summary>
    /// One step of the first-order motor model: thrust moves toward target with time constant
    /// tauUp when rising and tauDown when falling (exact for a constant target over dt).
    /// </summary>
    public static float MotorLagStep(float thrust, float target, float dt, float tauUp, float tauDown)
    {
        float tau = target > thrust ? tauUp : tauDown;
        if (tau <= 0f) return target;
        return thrust + (target - thrust) * (1f - Mathf.Exp(-dt / tau));
    }

    private void ZeroMotors()
    {
        for (int i = 0; i < 4; i++)
        {
            this.MotorSpeeds[i] = 0f;
            this.MotorThrusts[i] = 0f;
            this.MotorCommands[i] = 0f;
        }
    }

    /// <summary>
    /// Normalizes a Unity Euler angle (0-360) to the range [-180, 180].
    /// </summary>
    private static float NormalizeAngle(float angle)
    {
        if (angle > 180f) angle -= 360f;
        return angle;
    }

    #region Drag and stability warning (spec 4.2 item 6, 4.7)

    /// <summary>Drag area per body axis (m^2): x = side, y = top, z = front.</summary>
    public Vector3 DragArea => this.dragArea;

    /// <summary>Control authority per body axis (pitch, yaw, roll), see <see cref="TryControlAuthority"/>.</summary>
    public Vector3 ControlAuthority { get; private set; }

    /// <summary>The stability warning shown for this frame, or null.</summary>
    public string StabilityWarning { get; private set; }

    /// <summary>
    /// Quadratic drag in body axes: -1/2 * rho * Cd * A_axis * |v_axis| * v_axis per axis.
    /// </summary>
    public static Vector3 DragForce(Vector3 velocityBody, Vector3 area, float cd)
    {
        float k = 0.5f * AirDensity * cd;
        return new Vector3(
            -k * area.x * Mathf.Abs(velocityBody.x) * velocityBody.x,
            -k * area.y * Mathf.Abs(velocityBody.y) * velocityBody.y,
            -k * area.z * Mathf.Abs(velocityBody.z) * velocityBody.z);
    }

    /// <summary>
    /// Drag areas from this frame's bounds in body axes, times dragFillFactor. A custom frame uses
    /// its imported mesh. The stock body's renderers are drawn at about 6x its physical size
    /// (propellers at about 0.72 m against a 0.16 m arm, see ConfigureMotors), so its bounds are
    /// scaled by physical arm / visual propeller arm, like its motor positions.
    /// </summary>
    private void ConfigureDrag()
    {
        this.dragCd = FlightConfig.Sim("dragCd");
        float fill = FlightConfig.Sim("dragFillFactor");

        bool any = false;
        Bounds b = new Bounds();
        void Add(Bounds local, Transform t)
        {
            Vector3 c = local.center, e = local.extents;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = c + Vector3.Scale(e, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                Vector3 p = this.transform.InverseTransformPoint(t.TransformPoint(corner));
                if (!any) { b = new Bounds(p, Vector3.zero); any = true; }
                else b.Encapsulate(p);
            }
        }

        string source;
        CustomFrameLoader loader = this.GetComponent<CustomFrameLoader>();
        if (this.customMass > 0f && loader != null && loader.CustomFrameBounds.HasValue)
        {
            foreach (MeshFilter mf in this.GetComponentsInChildren<MeshFilter>(false))
                if (mf.sharedMesh != null && mf.sharedMesh.bounds == loader.CustomFrameBounds)
                    Add(mf.sharedMesh.bounds, mf.transform);
            // The mesh is drawn at the visual scale; drag uses the real size.
            float visualScale = loader.VisualScale > 0f ? loader.VisualScale : 1f;
            b = new Bounds(b.center / visualScale, b.size / visualScale);
            source = "custom frame mesh";
        }
        else
        {
            foreach (Renderer r in this.GetComponentsInChildren<Renderer>(false))
                if (r is MeshRenderer || r is SkinnedMeshRenderer)
                    Add(r.localBounds, r.transform);
            float visualArm = 0f; int n = 0;
            foreach (Transform t in this.GetComponentsInChildren<Transform>(true))
            {
                if (!t.name.StartsWith("Propeller_")) continue;
                Vector3 local = this.transform.InverseTransformPoint(t.position);
                visualArm += new Vector2(local.x, local.z).magnitude;
                n++;
            }
            float scale = n > 0 && visualArm > 0f ? this.armLength / (visualArm / n) : 1f;
            b = new Bounds(b.center * scale, b.size * scale);
            source = $"stock renderers x {scale:F3}";
        }

        if (!any || b.size.x <= 0f || b.size.y <= 0f || b.size.z <= 0f)
        {
            float span = 2f * this.armLength / Mathf.Sqrt(2f);
            b = new Bounds(Vector3.zero, new Vector3(span, 0.25f * span, span));
            source = "box from armLength (no bounds found)";
        }

        Vector3 size = b.size;
        this.dragArea = fill * new Vector3(size.y * size.z, size.x * size.z, size.x * size.y);
        Debug.Log($"[Flight] Drag: Cd {this.dragCd:F2}, bounds {size:F4} m from {source}, fill {fill:F2} -> area side/top/front {this.dragArea:F5} m^2");
    }

    /// <summary>
    /// PX4 normalisation scales of a mix mu (u per N*m, columns pitch, yaw, roll): roll and pitch
    /// share sqrt(|col|^2 / (n/2)), yaw uses its largest entry.
    /// </summary>
    private static void MixScales(float[,] mu, out float rollPitch, out float yaw)
    {
        float RollPitchScale(int a)
        {
            float sq = 0f; int n = 0;
            for (int i = 0; i < 4; i++) { sq += mu[i, a] * mu[i, a]; if (Mathf.Abs(mu[i, a]) > 1e-3f) n++; }
            return n > 0 ? Mathf.Sqrt(sq / (n / 2f)) : 1f;
        }
        rollPitch = Mathf.Max(RollPitchScale(0), RollPitchScale(2));
        yaw = float.MinValue;
        for (int i = 0; i < 4; i++) yaw = Mathf.Max(yaw, mu[i, 1]);
    }

    /// <summary>
    /// Control authority of a frame per body axis (pitch, yaw, roll), in rad/s^2 per unit of PX4
    /// normalised torque: the physical torque one unit of rate-loop output makes (allocation from
    /// the real motor positions, normalised as PX4 does) divided by the inertia about that axis.
    /// The PX4 stock rate gains act on this, so it decides whether they suit the frame.
    /// Positions and COM in Unity body axes (m); motors sized to hover at MPC_THR_HOVER.
    /// </summary>
    public static bool TryControlAuthority(Vector3[] motorPositions, Vector3 com, float massKg, Vector3 inertiaDiagonal, out Vector3 authority)
    {
        authority = Vector3.zero;
        float thrustMax = massKg * Physics.gravity.magnitude / (4f * FlightConfig.Px4("MPC_THR_HOVER"));
        var alloc = new float[4, 4];
        if (!(thrustMax > 0f) || !ComputeAllocation(motorPositions, com, FlightConfig.Px4("CA_ROTOR0_KM"), alloc, null))
            return false;
        var mu = new float[4, 3];
        for (int i = 0; i < 4; i++)
            for (int a = 0; a < 3; a++)
                mu[i, a] = alloc[i, a + 1] / thrustMax;
        MixScales(mu, out float rp, out float yaw);
        if (!(rp > 0f) || !(yaw > 0f) || !(inertiaDiagonal.x > 0f) || !(inertiaDiagonal.y > 0f) || !(inertiaDiagonal.z > 0f))
            return false;
        authority = new Vector3(1f / rp / inertiaDiagonal.x, 1f / yaw / inertiaDiagonal.y, 1f / rp / inertiaDiagonal.z);
        return float.IsFinite(authority.x) && float.IsFinite(authority.y) && float.IsFinite(authority.z);
    }

    /// <summary>
    /// Checks an authority against the stability band in flight-sim.json (roll/pitch and yaw
    /// ranges, measured by the phase 5 sweep). Null when inside, else which axes are out.
    /// </summary>
    public static string DescribeAuthorityProblem(Vector3 authority)
    {
        float rpMin = FlightConfig.Sim("stabilityRollPitchMin"), rpMax = FlightConfig.Sim("stabilityRollPitchMax");
        float yMin = FlightConfig.Sim("stabilityYawMin"), yMax = FlightConfig.Sim("stabilityYawMax");
        var problems = new List<string>();
        void Check(string axis, float value, float min, float max)
        {
            if (value < min) problems.Add($"{axis} too sluggish ({value:F0} < {min:F0})");
            else if (value > max) problems.Add($"{axis} too twitchy ({value:F0} > {max:F0})");
        }
        Check("roll", authority.z, rpMin, rpMax);
        Check("pitch", authority.x, rpMin, rpMax);
        Check("yaw", authority.y, yMin, yMax);
        return problems.Count == 0 ? null : string.Join(", ", problems);
    }

    /// <summary>Spec 4.7: warn in flight when this frame's authority is outside the band.</summary>
    private void CheckControlAuthority()
    {
        this.StabilityWarning = null;
        Vector3 inertiaDiagonal = new Vector3(this.inertiaBody.m00, this.inertiaBody.m11, this.inertiaBody.m22);
        if (!TryControlAuthority(this.MotorPositions, this.rBody.centerOfMass, this.rBody.mass, inertiaDiagonal, out Vector3 authority))
            return;
        this.ControlAuthority = authority;
        Debug.Log($"[Flight] Control authority (rad/s^2 per unit torque): roll {authority.z:F0}, pitch {authority.x:F0}, yaw {authority.y:F0}");
        string problem = DescribeAuthorityProblem(authority);
        if (problem != null)
            WarnUnstable($"This frame may be unstable with PX4 stock gains: {problem}.");
    }

    /// <summary>Rate error above which a sign change counts as an oscillation swing (rad/s).</summary>
    private const float OscillationRateError = 0.5f;
    /// <summary>Longest gap between swings that still counts as one oscillation (s).</summary>
    private const float OscillationMaxHalfPeriod = 0.25f;
    /// <summary>How long the swings must continue before the warning (s).</summary>
    private const float OscillationWarnTime = 2f;

    private readonly float[] oscillationLastSwing = { -1f, -1f, -1f };
    private readonly float[] oscillationRun = new float[3];
    private readonly float[] oscillationSign = new float[3];
    private bool oscillationWarned;

    /// <summary>
    /// Spec 4.7: sustained attitude oscillation = the rate error keeps changing sign, beyond
    /// OscillationRateError, at least every OscillationMaxHalfPeriod for OscillationWarnTime.
    /// </summary>
    private void DetectOscillation(Vector3 rateError)
    {
        if (this.oscillationWarned) return;
        float now = Time.fixedTime;
        for (int a = 0; a < 3; a++)
        {
            float e = rateError[a];
            if (Mathf.Abs(e) < OscillationRateError) continue;
            float sign = Mathf.Sign(e);
            if (sign == this.oscillationSign[a]) continue;
            this.oscillationSign[a] = sign;
            float gap = now - this.oscillationLastSwing[a];
            this.oscillationRun[a] = this.oscillationLastSwing[a] >= 0f && gap <= OscillationMaxHalfPeriod ? this.oscillationRun[a] + gap : 0f;
            this.oscillationLastSwing[a] = now;
            if (this.oscillationRun[a] >= OscillationWarnTime)
            {
                this.oscillationWarned = true;
                string axis = a == 0 ? "pitch" : a == 1 ? "yaw" : "roll";
                WarnUnstable($"Sustained {axis} oscillation: this frame is unstable with PX4 stock gains.");
                return;
            }
        }
    }

    private void WarnUnstable(string message)
    {
        this.StabilityWarning = message;
        Debug.LogWarning($"[Flight] Stability warning: {message}");
        try { LevelManager.ShowMessage(message, Color.yellow, 10f); }
        catch (System.Exception) { /* no HUD in this scene */ }
    }

    #endregion

    #region Flight-tuning sliders

    /// <summary>
    /// Sets the inertia tensor (Rigidbody and the body-frame copies used between sub-steps) to the
    /// frame's principal moments x <paramref name="scale"/>. At scale 1 these are exactly the
    /// unscaled values.
    /// </summary>
    private void ApplyInertia(float scale)
    {
        Vector3 principal = new Vector3(this.Ixx * scale, this.Iyy * scale, this.Izz * scale);
        this.rBody.inertiaTensor = principal;
        this.rBody.inertiaTensorRotation = this.customInertiaRotation;

        // Body-frame tensor R * diag(principal) * R^T, used to propagate the rate between sub-steps.
        Matrix4x4 R = Matrix4x4.Rotate(this.customInertiaRotation);
        this.inertiaBody = R * Matrix4x4.Scale(principal) * R.transpose;
        this.inertiaBodyInverse = R * Matrix4x4.Scale(new Vector3(1f / principal.x, 1f / principal.y, 1f / principal.z)) * R.transpose;
        this.appliedInertiaScale = scale;
    }

    /// <summary>
    /// Applies the flight-tuning sliders for the current ControlMode (owner decision 2026-12-13):
    /// keyboard/controller (PosCtl) flies FlightTuning, send_pcmd always flies the PX4 defaults.
    /// Runs at Start() and at each ControlMode switch, never per frame. Each knob only scales a real
    /// PX4 or physical value: no velocity writes, no extra forces. The send_pcmd combined-tilt clamp
    /// keeps manTiltMaxDeg whatever the tilt slider says. Returns true if the inertia changed.
    /// </summary>
    private bool ApplyTuning()
    {
        bool keyboard = this.mode == ControlMode.PosCtl;
        float tiltDeg = keyboard ? FlightTuning.EffectiveTiltDeg(this.manTiltMaxDeg) : this.manTiltMaxDeg;
        float inertia = keyboard ? FlightTuning.InertiaScale : 1f;

        this.tiltMax = tiltDeg * Mathf.Deg2Rad;
        this.accHor = keyboard ? FlightTuning.EffectiveAccHor(this.accHorPx4) : this.accHorPx4;
        if (this.stickAcceleration != null)
            this.stickAcceleration.AccHor = this.accHor;

        bool inertiaChanged = inertia != this.appliedInertiaScale;
        if (inertiaChanged)
            ApplyInertia(inertia);

        Debug.Log($"[Flight] Tuning in use ({(keyboard ? "keyboard: flight-tuning sliders" : "send_pcmd: PX4 defaults")}): " +
                  $"tilt {tiltDeg:F1} deg, MPC_ACC_HOR {this.accHor:F2} m/s^2, inertia x{inertia:F2}" +
                  $"{(FlightTuning.IsDefault ? " (all sliders at default)" : "")}");
        return inertiaChanged;
    }

    #endregion

    #region PX4 attitude and rate control

    /// <summary>Loads the PX4 stock gains and the real drone's rate limits.</summary>
    private void ConfigureController()
    {
        this.attitudeP = new Vector3(FlightConfig.Px4StockGains.PitchP, FlightConfig.Px4StockGains.YawP, FlightConfig.Px4StockGains.RollP);
        this.yawWeight = FlightConfig.Px4("MC_YAW_WEIGHT");
        this.maxYawRate = FlightConfig.Sim("pcmdMaxYawRateDegS");
        this.rateMax = new Vector3(FlightConfig.Px4("MC_PITCHRATE_MAX"), FlightConfig.Px4("MC_YAWRATE_MAX"), FlightConfig.Px4("MC_ROLLRATE_MAX")) * Mathf.Deg2Rad;

        // mc_rate_control: P, I and D are multiplied by K; FF is not.
        Vector3 k = new Vector3(FlightConfig.Px4StockGains.PitchRateK, FlightConfig.Px4StockGains.YawRateK, FlightConfig.Px4StockGains.RollRateK);
        this.rateP = Vector3.Scale(k, new Vector3(FlightConfig.Px4StockGains.PitchRateP, FlightConfig.Px4StockGains.YawRateP, FlightConfig.Px4StockGains.RollRateP));
        this.rateI = Vector3.Scale(k, new Vector3(FlightConfig.Px4StockGains.PitchRateI, FlightConfig.Px4StockGains.YawRateI, FlightConfig.Px4StockGains.RollRateI));
        this.rateD = Vector3.Scale(k, new Vector3(FlightConfig.Px4StockGains.PitchRateD, FlightConfig.Px4StockGains.YawRateD, FlightConfig.Px4StockGains.RollRateD));
        this.rateFF = new Vector3(FlightConfig.Px4StockGains.PitchRateFF, FlightConfig.Px4StockGains.YawRateFF, FlightConfig.Px4StockGains.RollRateFF);
        this.rateIntLim = new Vector3(FlightConfig.Px4StockGains.PitchRateIntLim, FlightConfig.Px4StockGains.YawRateIntLim, FlightConfig.Px4StockGains.RollRateIntLim);

        this.maxTiltAngle = FlightConfig.Sim("pcmdMaxTiltDeg");
        this.xyP = FlightConfig.Px4("MPC_XY_P");
        this.xyVelP = FlightConfig.Px4("MPC_XY_VEL_P_ACC");
        this.xyVelI = FlightConfig.Px4("MPC_XY_VEL_I_ACC");
        this.xyVelD = FlightConfig.Px4("MPC_XY_VEL_D_ACC");
        this.zP = FlightConfig.Px4("MPC_Z_P");
        this.zVelP = FlightConfig.Px4("MPC_Z_VEL_P_ACC");
        this.zVelI = FlightConfig.Px4("MPC_Z_VEL_I_ACC");
        this.zVelD = FlightConfig.Px4("MPC_Z_VEL_D_ACC");
        this.xyVelMax = FlightConfig.Px4("MPC_XY_VEL_MAX");
        this.zVelMaxUp = FlightConfig.Px4("MPC_Z_VEL_MAX_UP");
        this.zVelMaxDown = FlightConfig.Px4("MPC_Z_VEL_MAX_DN");
        this.accHor = FlightConfig.Px4("MPC_ACC_HOR");
        // D6 (owner 2026-11-22): MPC_MAN_TILT_MAX (15 deg) on every path, a deliberate deviation from
        // PX4 POSCTL, whose velocity loop uses MPC_TILTMAX_AIR (45 deg). See tiltMaxAir.
        this.tiltMaxAir = FlightConfig.Px4("MPC_TILTMAX_AIR") * Mathf.Deg2Rad;
        this.manTiltMaxDeg = FlightConfig.Px4("MPC_MAN_TILT_MAX");
        this.tiltMax = this.manTiltMaxDeg * Mathf.Deg2Rad;
        int mode = Mathf.RoundToInt(FlightConfig.Px4("MPC_POS_MODE"));
        if (mode != 3 && mode != 4)
        {
            if (!posModeWarned)
                Debug.LogWarning($"[Flight] MPC_POS_MODE {mode} is not supported (3 or 4); using 4 (acceleration based).");
            posModeWarned = true;
            mode = 4;
        }
        this.posMode = mode;
        this.thrMin = FlightConfig.Px4("MPC_THR_MIN");
        this.thrMax = FlightConfig.Px4("MPC_THR_MAX");
        this.velManual = KeyboardMaxSpeed;
        this.jerkMax = FlightConfig.Px4("MPC_JERK_MAX");
        this.accHorMax = FlightConfig.Px4("MPC_ACC_HOR_MAX");
        this.manualYawRate = FlightConfig.Px4("MPC_MAN_Y_MAX");
        this.accUpMax = FlightConfig.Px4("MPC_ACC_UP_MAX");
        this.accDownMax = FlightConfig.Px4("MPC_ACC_DOWN_MAX");
        this.launchAltitude = FlightConfig.Sim("launchHeight");
        this.takeoffSpeed = Mathf.Min(FlightConfig.Px4("MPC_TKO_SPEED"), this.zVelMaxUp);
        this.landSpeed = Mathf.Min(FlightConfig.Px4("MPC_LAND_SPEED"), this.zVelMaxDown);
        this.takeoffRampTime = FlightConfig.Px4("MPC_TKO_RAMP_T");
        this.keyboardLaunchAltitude = FlightConfig.Sim("keyboardLaunchHeight");
        this.keyboardTakeoffSpeed = FlightConfig.Sim("keyboardTakeoffSpeed");
        this.keyboardTakeoffRampTime = FlightConfig.Sim("keyboardTakeoffRampTime");
        ResetPositionController();

        this.angularDragCoeff = FlightConfig.Sim("angularDragCoeff");
        this.maxAngularVelocity = 1.5f * Mathf.Max(this.rateMax.x, Mathf.Max(this.rateMax.y, this.rateMax.z));
        ResetRateController();

        Debug.Log($"[Flight] PX4 position control: MPC_POS_MODE {this.posMode}, tilt limit {this.manTiltMaxDeg:F1} deg (MPC_MAN_TILT_MAX), keyboard speed {KeyboardMaxSpeed:F1} m/s x MaxSpeed");
        Debug.Log($"[Flight] PX4 controller: attitude P (pitch, yaw, roll) {this.attitudeP}, yaw weight {this.yawWeight}, " +
                  $"rate max {this.rateMax * Mathf.Rad2Deg} deg/s, rate P {this.rateP:F3} I {this.rateI:F3} D {this.rateD:F4}");
    }

    private void ResetRateController()
    {
        this.rateIntegral = Vector3.zero;
        this.haveRate = false;
        this.saturationPositive = Vector3.zero;
        this.saturationNegative = Vector3.zero;
    }

    /// <summary>
    /// PX4 AttitudeControl::update (src/modules/mc_att_control/AttitudeControl/AttitudeControl.cpp,
    /// v1.17.0). Body-axis rate setpoint (rad/s) from the attitude and its setpoint; the yaw-rate
    /// setpoint (about world up) is fed forward. Unity quaternions, body up = +Y.
    /// </summary>
    private Vector3 AttitudeControl(Quaternion q, Quaternion qd, float yawRateSetpoint)
    {
        // Reduced attitude: the shortest rotation that tilts the thrust axis onto the setpoint's.
        Vector3 ez = q * Vector3.up, ezd = qd * Vector3.up;
        Quaternion qdRed = Quaternion.FromToRotation(ez, ezd) * q;

        // Mix in only yaw_weight of the remaining yaw rotation.
        Quaternion qMix = Canonical(Quaternion.Inverse(qdRed) * qd);
        float w = Mathf.Clamp(qMix.w, -1f, 1f), y = Mathf.Clamp(qMix.y, -1f, 1f);
        qd = qdRed * new Quaternion(0f, Mathf.Sin(this.yawWeight * Mathf.Asin(y)), 0f, Mathf.Cos(this.yawWeight * Mathf.Acos(w)));

        Quaternion qe = Canonical(Quaternion.Inverse(q) * qd);
        Vector3 eq = 2f * new Vector3(qe.x, qe.y, qe.z);
        Vector3 rateSp = Vector3.Scale(eq, this.attitudeP);

        rateSp += (Quaternion.Inverse(q) * Vector3.up) * yawRateSetpoint;

        for (int a = 0; a < 3; a++)
            rateSp[a] = Mathf.Clamp(rateSp[a], -this.rateMax[a], this.rateMax[a]);
        return rateSp;
    }

    private static Quaternion Canonical(Quaternion q) => q.w < 0f ? new Quaternion(-q.x, -q.y, -q.z, -q.w) : q;

    /// <summary>
    /// PX4 RateControl::update (src/lib/rate_control/rate_control.cpp, v1.17.0): normalised torque
    /// = P*e + I + FF*sp - D*angular_accel, integrator with saturation anti-windup, the 400 deg/s
    /// I-factor and MC_*_INT_LIM.
    /// </summary>
    private Vector3 RateControl(Vector3 rate, Vector3 rateSp, float dt)
    {
        Vector3 error = rateSp - rate;
        Vector3 accel = this.haveRate ? (rate - this.previousRate) / dt : Vector3.zero;
        this.previousRate = rate;
        this.haveRate = true;

        Vector3 torque = Vector3.Scale(this.rateP, error) + this.rateIntegral - Vector3.Scale(this.rateD, accel) + Vector3.Scale(this.rateFF, rateSp);

        for (int a = 0; a < 3; a++)
        {
            float e = error[a];
            if (this.saturationPositive[a] > 0f) e = Mathf.Min(e, 0f);
            if (this.saturationNegative[a] > 0f) e = Mathf.Max(e, 0f);
            float iFactor = e / (400f * Mathf.Deg2Rad);
            iFactor = Mathf.Max(0f, 1f - iFactor * iFactor);
            float ri = this.rateIntegral[a] + iFactor * this.rateI[a] * e * dt;
            if (float.IsFinite(ri))
                this.rateIntegral[a] = Mathf.Clamp(ri, -this.rateIntLim[a], this.rateIntLim[a]);
        }
        return torque;
    }

    /// <summary>
    /// PX4 ControlAllocationPseudoInverse::updateControlAllocationMatrixScale/normalize (v1.17.0):
    /// the mix (motor command u per unit torque) from this frame's allocation, with the roll and
    /// pitch columns scaled together by sqrt(|col|^2 / (n/2)) and yaw by its largest entry.
    /// </summary>
    private void BuildNormalisedMix()
    {
        // allocation columns: 0 thrust, 1 torque x (pitch), 2 torque y (yaw), 3 torque z (roll); in N.
        float[,] mu = new float[4, 3];
        for (int i = 0; i < 4; i++)
            for (int a = 0; a < 3; a++)
                mu[i, a] = this.allocation[i, a + 1] / this.motorThrustMax;

        MixScales(mu, out float rp, out float yaw);

        float[] scale = { rp, yaw, rp };
        for (int i = 0; i < 4; i++)
            for (int a = 0; a < 3; a++)
            {
                float v = scale[a] > float.Epsilon ? mu[i, a] / scale[a] : mu[i, a];
                this.mixNormalised[i, a] = Mathf.Abs(v) < 1e-3f ? 0f : v;
            }

        // Physical torque per unit normalised torque (the stability warning uses the same scales).
        Debug.Log($"[Flight] Allocation scale: roll/pitch {rp:F4}, yaw {yaw:F4} (u per N*m); " +
                  $"full normalised torque = {1f / rp:F4} N*m roll/pitch, {1f / yaw:F4} N*m yaw");
    }

    private readonly float[] allocIdeal = new float[4];
    private readonly float[] allocThrustZ = new float[4];
    private readonly float[] allocAxis = new float[4];

    /// <summary>
    /// PX4 ControlAllocationSequentialDesaturation with MC_AIRMODE 0 (mixAirmodeDisabled + mixYaw):
    /// roll/pitch/thrust first, thrust may only rise to unsaturate, then roll and pitch are
    /// desaturated, yaw is added last with 15% extra headroom and gives way first.
    /// Collective thrust uses this frame's lever-rule column in newtons. Sets the saturation flags
    /// the rate integrators use.
    /// </summary>
    private void Allocate(Vector3 torqueNormalised, float thrustN, float[] u)
    {
        float meanThrust = 0f;
        for (int i = 0; i < 4; i++) meanThrust += Mathf.Abs(this.allocation[i, 0]);
        meanThrust /= 4f;

        for (int i = 0; i < 4; i++)
        {
            float thrustPart = this.allocation[i, 0] * thrustN / this.motorThrustMax;
            u[i] = thrustPart + this.mixNormalised[i, 0] * torqueNormalised.x + this.mixNormalised[i, 2] * torqueNormalised.z;
            allocIdeal[i] = u[i] + this.mixNormalised[i, 1] * torqueNormalised.y;
            allocThrustZ[i] = this.allocation[i, 0] / meanThrust;
        }

        Desaturate(u, allocThrustZ, 1f, true);
        for (int i = 0; i < 4; i++) allocAxis[i] = this.mixNormalised[i, 2];
        Desaturate(u, allocAxis, 1f, false); // roll
        for (int i = 0; i < 4; i++) allocAxis[i] = this.mixNormalised[i, 0];
        Desaturate(u, allocAxis, 1f, false); // pitch

        // mixYaw
        for (int i = 0; i < 4; i++)
        {
            allocAxis[i] = this.mixNormalised[i, 1];
            u[i] += allocAxis[i] * torqueNormalised.y;
        }
        Desaturate(u, allocAxis, 1f + MinimumYawMargin, false);
        Desaturate(u, allocThrustZ, 1f, true);

        for (int i = 0; i < 4; i++) u[i] = Mathf.Clamp01(u[i]);

        // Saturation flags (PX4 ControlAllocator: unallocated torque per axis).
        for (int a = 0; a < 3; a++)
        {
            float unallocated = 0f;
            for (int i = 0; i < 4; i++)
                unallocated += this.effectiveness[a + 1, i] * (allocIdeal[i] - u[i]) * this.motorThrustMax;
            this.saturationPositive[a] = unallocated > 1e-5f ? 1f : 0f;
            this.saturationNegative[a] = unallocated < -1e-5f ? 1f : 0f;
        }
    }

    /// <summary>PX4 ControlAllocationSequentialDesaturation::desaturateActuators (actuator range 0..max).</summary>
    private static void Desaturate(float[] u, float[] direction, float max, bool increaseOnly)
    {
        float gain = DesaturationGain(direction, u, max);
        if (increaseOnly && gain < 0f) return;
        for (int i = 0; i < 4; i++) u[i] += gain * direction[i];
        gain = 0.5f * DesaturationGain(direction, u, max);
        for (int i = 0; i < 4; i++) u[i] += gain * direction[i];
    }

    private static float DesaturationGain(float[] direction, float[] u, float max)
    {
        float kMin = 0f, kMax = 0f;
        for (int i = 0; i < 4; i++)
        {
            if (Mathf.Abs(direction[i]) < 0.2f) continue;
            if (u[i] < 0f)
            {
                float k = -u[i] / direction[i];
                if (k < kMin) kMin = k;
                if (k > kMax) kMax = k;
            }
            if (u[i] > max)
            {
                float k = (max - u[i]) / direction[i];
                if (k < kMin) kMin = k;
                if (k > kMax) kMax = k;
            }
        }
        return kMin + kMax;
    }

    #endregion
}
