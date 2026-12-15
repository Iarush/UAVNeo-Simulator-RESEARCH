using UnityEngine;

public static class Settings
{
    #region Constants
    /// <summary>
    /// The default value of DepthRes.
    /// </summary>
    private const DepthResolution defaultDepthRes = DepthResolution.High;

    /// <summary>
    /// The default value of IsRealism. 
    /// </summary>
    private const bool defaultIsRealism = true;

    /// <summary>
    /// The default value of HideCarsInColorCamera.
    /// </summary>
    private const bool defaultHideCarsInColorCamera = false;

    /// <summary>
    /// The default value of Username.
    /// </summary>
    public const string DefaultUsername = "Default";

    /// <summary>
    /// The default fixed delta time (in seconds) chosen by Unity.
    /// </summary>
    public static readonly float DefaultFixedDeltaTime = Time.fixedDeltaTime;

    /// <summary>
    /// The divide factor corresponding to each DepthResolution.
    /// </summary>
    private static readonly int[] depthDivideFactors =
    {
        32,
        16,
        8
    };
    #endregion

    #region Public Interface
    /// <summary>
    /// Quality levels supported by the DroneSim (higher quality is more computationally intensive).
    /// </summary>
    public enum DepthResolution
    {
        Low,
        Moderate,
        High,
    }

    /// <summary>
    /// If true, Gaussian error is added to all sensor readings.
    /// </summary>
    public static bool IsRealism;

    /// <summary>
    /// If true, other cars do not show up in the color camera.
    /// </summary>
    public static bool HideCarsInColorCamera;

    /// <summary>
    /// If true, controller input is still sent in evaluation mode but best times are not recorded.
    /// </summary>
    public static bool CheatMode = false;

    /// <summary>
    /// The resolution to use for the depth camera.
    /// </summary>
    public static DepthResolution DepthRes;

    /// <summary>
    /// The user's OpenEdx username.
    /// </summary>
    public static string Username;

    /// <summary>
    /// Flight-tuning slider: max tilt (deg) for keyboard/controller flight. NaN = unset, which
    /// flies MPC_MAN_TILT_MAX from uav-neo.params. See FlightTuning.
    /// </summary>
    public static float FlightTiltMaxDeg = float.NaN;

    /// <summary>
    /// Flight-tuning slider: horizontal acceleration MPC_ACC_HOR (m/s^2) for keyboard/controller
    /// flight. NaN = unset, which flies the uav-neo.params value.
    /// </summary>
    public static float FlightAccHor = float.NaN;

    /// <summary>Flight-tuning slider: rotational inertia multiplier for keyboard/controller flight.</summary>
    public static float FlightInertiaScale = 1f;

    /// <summary>
    /// Copies the saved flight-tuning values into FlightTuning, the one place Flight reads them.
    /// Called by MainMenu.BeginSimulation, so a change applies from the next Begin.
    /// </summary>
    public static void ApplyFlightTuning()
    {
        FlightTuning.Set(Settings.FlightTiltMaxDeg, Settings.FlightAccHor, Settings.FlightInertiaScale);
    }

    /// <summary>
    /// The factor that the depth image is smaller than the color image along each axis.
    /// </summary>
    public static int DepthDivideFactor
    {
        get
        {
            return Settings.depthDivideFactors[(int)Settings.DepthRes];
        }
    }

    /// <summary>
    /// Restore all settings to the default values.
    /// </summary>
    public static void RestoreDefaults()
    {
        Settings.IsRealism = Settings.defaultIsRealism;
        Settings.HideCarsInColorCamera = Settings.defaultHideCarsInColorCamera;
        Settings.DepthRes = Settings.defaultDepthRes;
        Settings.Username = Settings.DefaultUsername;
        Settings.FlightTiltMaxDeg = float.NaN;
        Settings.FlightAccHor = float.NaN;
        PlayerPrefs.DeleteKey(RemovedDragScaleKey);
        Settings.FlightInertiaScale = 1f;
    }

    /// <summary>
    /// Save all settings to PlayerPrefs.
    /// </summary>
    public static void SaveSettings()
    {
        PlayerPrefs.SetInt("IsRealism", System.Convert.ToInt32(Settings.IsRealism));
        PlayerPrefs.SetInt("HideCarsInColorCamera", System.Convert.ToInt32(Settings.HideCarsInColorCamera));
        PlayerPrefs.SetInt("DepthRes", (int)Settings.DepthRes);
        PlayerPrefs.SetString("Username", Settings.Username);
        // Unset (NaN) tilt and acceleration are stored as a missing key, so they keep following uav-neo.params.
        SaveOptionalFloat("FlightTiltMaxDeg", Settings.FlightTiltMaxDeg);
        SaveOptionalFloat("FlightAccHor", Settings.FlightAccHor);
        PlayerPrefs.DeleteKey(RemovedDragScaleKey);
        PlayerPrefs.SetFloat("FlightInertiaScale", Settings.FlightInertiaScale);
        PlayerPrefs.Save();
    }

    /// <summary>PlayerPrefs key of the removed drag slider; deleted wherever it could linger.</summary>
    private const string RemovedDragScaleKey = "FlightDragScale";

    private static void SaveOptionalFloat(string key, float value)
    {
        if (float.IsFinite(value))
            PlayerPrefs.SetFloat(key, value);
        else
            PlayerPrefs.DeleteKey(key);
    }
    #endregion

    static Settings()
    {
        Settings.LoadSettings();
    }

    /// <summary>
    /// Load all settings from PlayerPrefs.
    /// </summary>
    private static void LoadSettings()
    {
        Settings.IsRealism = System.Convert.ToBoolean(PlayerPrefs.GetInt("IsRealism", System.Convert.ToInt32(Settings.defaultIsRealism)));
        Settings.HideCarsInColorCamera = System.Convert.ToBoolean(PlayerPrefs.GetInt("HideCarsInColorCamera", System.Convert.ToInt32(Settings.defaultHideCarsInColorCamera)));
        Settings.DepthRes = (DepthResolution)PlayerPrefs.GetInt("DepthRes", (int)Settings.defaultDepthRes);
        Settings.Username = PlayerPrefs.GetString("Username", Settings.DefaultUsername);

        // Clamped on load, so a hand-edited value cannot fly a broken model.
        Settings.FlightTiltMaxDeg = PlayerPrefs.HasKey("FlightTiltMaxDeg")
            ? FlightTuning.ClampOrDefault(PlayerPrefs.GetFloat("FlightTiltMaxDeg"), FlightTuning.TiltMinDeg, FlightTuning.TiltMaxDeg, float.NaN)
            : float.NaN;
        Settings.FlightAccHor = PlayerPrefs.HasKey("FlightAccHor")
            ? FlightTuning.ClampOrDefault(PlayerPrefs.GetFloat("FlightAccHor"), FlightTuning.AccHorMin, FlightTuning.AccHorMax, float.NaN)
            : float.NaN;
        // The drag slider was removed (owner 2026-12-14): drop any value an earlier build saved.
        PlayerPrefs.DeleteKey(RemovedDragScaleKey);
        Settings.FlightInertiaScale = FlightTuning.ClampOrDefault(PlayerPrefs.GetFloat("FlightInertiaScale", 1f), FlightTuning.InertiaScaleMin, FlightTuning.InertiaScaleMax, 1f);
    }
}
