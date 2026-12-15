using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Manages the settings pane of the main menu.
/// </summary>
public class SettingsUI : MonoBehaviour
{
    #region Set in Unity Editor
    // Flight-tuning sliders (.plans/flight-tuning-settings-spec.md), hand-built in Main.unity and
    // assigned in the Inspector. Each has a value label. Unassigned sliders are skipped, so the
    // pane keeps working without them. Keyboard/controller flight only; send_pcmd flies defaults.

    [Header("Flight tuning (keyboard/controller flight only)")]
    [Tooltip("Max tilt (deg), 10-45. Default MPC_MAN_TILT_MAX (15).")]
    public Slider tiltSlider;
    public Text tiltValueText;

    [Tooltip("Horizontal acceleration MPC_ACC_HOR (m/s^2), 1-8. Default from uav-neo.params (3).")]
    public Slider accelSlider;
    public Text accelValueText;

    [Tooltip("Rotational inertia multiplier, 0.5-2. Default 1.")]
    public Slider inertiaSlider;
    public Text inertiaValueText;
    #endregion

    #region Public Interface
    /// <summary>
    /// Restore the default settings.
    /// </summary>
    public void RestoreDefaultSetting()
    {
        Settings.RestoreDefaults();
        SavedDataManager.Data.ClearCustomization();
        this.UpdateInputs();
    }

    /// <summary>
    /// Save current settings and close the settings screen.
    /// </summary>
    public void SaveSettings()
    {
        Settings.IsRealism = this.toggles[(int)Toggles.IsRealism].isOn;
        Settings.HideCarsInColorCamera = this.toggles[(int)Toggles.HideCarsInColorCamera].isOn;
        Settings.DepthRes = (Settings.DepthResolution)this.dropdowns[(int)Dropdowns.DepthRes].value;
        Settings.Username = this.username.text;

        // A tilt or acceleration equal to the params-file value is saved as "unset", so it keeps
        // following uav-neo.params.
        if (this.tiltSlider != null)
            Settings.FlightTiltMaxDeg = SameAs(this.tiltSlider.value, DefaultTiltDeg) ? float.NaN : this.tiltSlider.value;
        if (this.accelSlider != null)
            Settings.FlightAccHor = SameAs(this.accelSlider.value, DefaultAccHor) ? float.NaN : this.accelSlider.value;
        if (this.inertiaSlider != null)
            Settings.FlightInertiaScale = SameAs(this.inertiaSlider.value, 1f) ? 1f : this.inertiaSlider.value;

        Settings.SaveSettings();
        this.gameObject.SetActive(false);
    }

    /// <summary>
    /// Close the settings screen without saving any changes.
    /// </summary>
    public void Cancel()
    {
        this.UpdateInputs();
        this.gameObject.SetActive(false);
    }

    public void ColorChanged()
    {
        // TODO: update on fly
    }
    #endregion

    /// <summary>
    /// The dropdown menus in the main menu.
    /// </summary>
    private enum Dropdowns
    {
        DepthRes
    }

    /// <summary>
    /// The toggles (check boxes) in the main menu.
    /// </summary>
    private enum Toggles
    {
        IsRealism = 0,
        HideCarsInColorCamera = 1,
    }

    /// <summary>
    /// The dropdown menus in the settings pane.
    /// </summary>
    private Dropdown[] dropdowns;

    /// <summary>
    /// The toggles (check boxes) in the settings pane.
    /// </summary>
    private Toggle[] toggles;

    /// <summary>
    /// The input field in which the user enters their OpenEdx username.
    /// </summary>
    private InputField username;

    private void Awake()
    {
        this.dropdowns = this.GetComponentsInChildren<Dropdown>();
        this.toggles = this.GetComponentsInChildren<Toggle>();
        this.username = this.GetComponentInChildren<InputField>();

        // Ranges and step sizes come from FlightTuning, so the scene cannot disagree with the clamp.
        SetUpSlider(this.tiltSlider, FlightTuning.TiltMinDeg, FlightTuning.TiltMaxDeg, 1f, this.tiltValueText, v => $"{v:F0}\u00B0");
        SetUpSlider(this.accelSlider, FlightTuning.AccHorMin, FlightTuning.AccHorMax, 0.1f, this.accelValueText, v => $"{v:F1} m/s\u00B2");
        SetUpSlider(this.inertiaSlider, FlightTuning.InertiaScaleMin, FlightTuning.InertiaScaleMax, 0.05f, this.inertiaValueText, v => $"{v:F2}\u00D7");
    }

    /// <summary>MPC_MAN_TILT_MAX from uav-neo.params: the tilt slider's default.</summary>
    private static float DefaultTiltDeg => FlightConfig.Px4("MPC_MAN_TILT_MAX");

    /// <summary>MPC_ACC_HOR from uav-neo.params: the acceleration slider's default.</summary>
    private static float DefaultAccHor => FlightConfig.Px4("MPC_ACC_HOR");

    private static bool SameAs(float a, float b) => Mathf.Abs(a - b) < 1e-4f;

    /// <summary>
    /// Sets an existing slider's range and snaps its value to <paramref name="step"/>; its label
    /// follows the value. Writes properties only, creates nothing.
    /// </summary>
    private static void SetUpSlider(Slider slider, float min, float max, float step, Text label, System.Func<float, string> format)
    {
        if (slider == null) return;
        slider.wholeNumbers = false;
        slider.minValue = min;
        slider.maxValue = max;
        slider.onValueChanged.AddListener(v =>
        {
            float snapped = Mathf.Clamp(min + Mathf.Round((v - min) / step) * step, min, max);
            if (snapped != v)
                slider.SetValueWithoutNotify(snapped);
            if (label != null)
                label.text = format(snapped);
        });
    }

    /// <summary>Shows a value on a slider and its label.</summary>
    private static void ShowSlider(Slider slider, float value)
    {
        if (slider == null) return;
        slider.value = value;
        // onValueChanged does not fire when the value is unchanged, so refresh the label too.
        slider.onValueChanged.Invoke(slider.value);
    }

    private void Start()
    {
        this.UpdateInputs();
    }

    /// <summary>
    /// Update all input values on the settings pane with the current settings.
    /// </summary>
    private void UpdateInputs()
    {
        this.toggles[(int)Toggles.IsRealism].isOn = Settings.IsRealism;
        this.toggles[(int)Toggles.HideCarsInColorCamera].isOn = Settings.HideCarsInColorCamera;
        this.dropdowns[(int)Dropdowns.DepthRes].value = (int)Settings.DepthRes;
        this.username.text = Settings.Username;

        ShowSlider(this.tiltSlider, float.IsNaN(Settings.FlightTiltMaxDeg) ? DefaultTiltDeg : Settings.FlightTiltMaxDeg);
        ShowSlider(this.accelSlider, float.IsNaN(Settings.FlightAccHor) ? DefaultAccHor : Settings.FlightAccHor);
        ShowSlider(this.inertiaSlider, Settings.FlightInertiaScale);
    }
}
