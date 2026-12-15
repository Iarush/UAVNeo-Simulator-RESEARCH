using UnityEngine;

/// <summary>
/// The student's flight-tuning sliders (.plans/flight-tuning-settings-spec.md), as Flight reads them:
/// max tilt, horizontal acceleration and an inertia multiplier. (A drag multiplier was built and
/// removed by the owner on 2026-12-14: in keyboard flight PX4 compensates drag, so it did not shorten
/// the coast. Drag stays at its physical value.)
/// This is the one seam between the saved Settings and the flight model:
/// <list type="bullet">
/// <item>Settings copies its saved values in here through <see cref="Settings.ApplyFlightTuning"/>,
/// which MainMenu.BeginSimulation calls. Nothing else writes it, so loading Settings
/// (its static constructor reads PlayerPrefs) never changes the flight by itself.</item>
/// <item>Flight applies these values only while keyboard/controller flies (ControlMode.PosCtl), at
/// Start() and at each ControlMode switch. send_pcmd (labs, autograder, races) always flies the PX4
/// defaults (owner decision 2026-12-13).</item>
/// <item>PlayMode tests call <see cref="ResetToDefaults"/> in their set-up, so a value saved in
/// PlayerPrefs on this machine cannot change a test result.</item>
/// </list>
/// NaN tilt and acceleration mean "use the params file" (MPC_MAN_TILT_MAX, MPC_ACC_HOR), so those
/// defaults are not written down a second time. At the defaults the flight is bit-identical to
/// the flight without this seam.
/// </summary>
public static class FlightTuning
{
    // Ranges (owner 2026-12-13, plan section 7 Q1).
    public const float TiltMinDeg = 10f, TiltMaxDeg = 45f;
    public const float AccHorMin = 1f, AccHorMax = 8f;
    public const float InertiaScaleMin = 0.5f, InertiaScaleMax = 2f;

    /// <summary>Max tilt (deg) for keyboard flight. NaN = MPC_MAN_TILT_MAX.</summary>
    public static float TiltDeg { get; private set; } = float.NaN;

    /// <summary>Horizontal acceleration (m/s^2), MPC_ACC_HOR for keyboard flight. NaN = MPC_ACC_HOR.</summary>
    public static float AccHor { get; private set; } = float.NaN;

    /// <summary>Multiplier on the principal moments of inertia.</summary>
    public static float InertiaScale { get; private set; } = 1f;

    /// <summary>True when every value is its default.</summary>
    public static bool IsDefault => float.IsNaN(TiltDeg) && float.IsNaN(AccHor) && InertiaScale == 1f;

    /// <summary>Sets all four, clamped to the ranges. NaN tilt or acceleration = the params file value.</summary>
    public static void Set(float tiltDeg, float accHor, float inertiaScale)
    {
        TiltDeg = ClampOrDefault(tiltDeg, TiltMinDeg, TiltMaxDeg, float.NaN);
        AccHor = ClampOrDefault(accHor, AccHorMin, AccHorMax, float.NaN);
        InertiaScale = ClampOrDefault(inertiaScale, InertiaScaleMin, InertiaScaleMax, 1f);
    }

    /// <summary>Back to the defaults: params-file tilt and acceleration, inertia x1.</summary>
    public static void ResetToDefaults() => Set(float.NaN, float.NaN, 1f);

    /// <summary>The tilt (deg) keyboard flight uses, given MPC_MAN_TILT_MAX.</summary>
    public static float EffectiveTiltDeg(float manTiltMaxDeg) => float.IsNaN(TiltDeg) ? manTiltMaxDeg : TiltDeg;

    /// <summary>The acceleration (m/s^2) keyboard flight uses, given MPC_ACC_HOR.</summary>
    public static float EffectiveAccHor(float mpcAccHor) => float.IsNaN(AccHor) ? mpcAccHor : AccHor;

    /// <summary>Clamps a finite value to [min, max]; a non-finite value gives the fallback.</summary>
    public static float ClampOrDefault(float value, float min, float max, float fallback) =>
        float.IsFinite(value) ? Mathf.Clamp(value, min, max) : fallback;
}
