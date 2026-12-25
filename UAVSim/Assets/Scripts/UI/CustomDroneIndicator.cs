using System.IO;
using TMPro;
using UnityEngine;

/// <summary>
/// Shows on the main menu that a built custom drone will fly on the next Begin, and lets the student go back
/// to the default drone. The UI is hand-built in the Editor; this script only shows, hides and fills it, and
/// does nothing for a field that is not assigned.
/// </summary>
/// <remarks>
/// Put it on an object that stays active on the menu, not on <see cref="indicator"/> or inside it: hiding the
/// indicator would then also stop this script. A missing STL is only noticed on Begin, by CustomFrameLoader.
/// </remarks>
public class CustomDroneIndicator : MonoBehaviour
{
    /// <summary>CustomFrameLoader.SelectedDensity before any import.</summary>
    private const float DefaultDensity = 1000f;

    /// <summary>The object to show while a custom drone is armed. Holds the label and the Clear button.</summary>
    public GameObject indicator;

    /// <summary>Filled with the name of the armed STL file.</summary>
    public TMP_Text label;

    /// <summary>
    /// True if Begin will try to fly a custom drone: Build Drone has stored an STL and a valid motor layout.
    /// Picking an STL without building it does not count.
    /// </summary>
    public static bool IsCustomDroneArmed =>
        !string.IsNullOrWhiteSpace(CustomFrameLoader.SelectedSTLPath) &&
        CustomFrameLoader.SelectedNodes.Count > 0 &&
        MotorQuadrants.TryValidateMotorLayout(CustomFrameLoader.SelectedNodes, out _);

    private bool canHide;
    private string shownPath = string.Empty;

    private void Awake()
    {
        canHide = indicator != null && !transform.IsChildOf(indicator.transform);
        if (indicator != null && !canHide)
            Debug.LogWarning("[CustomDroneIndicator] This script is on or inside its own indicator, so it cannot hide it. Move the script to an object that stays active.", this);
    }

    private void OnEnable()
    {
        Refresh();
    }

    private void Update()
    {
        // Polled because Build Drone finishes in the background and has no event.
        Refresh();
    }

    /// <summary>
    /// Forgets the built custom drone, so Begin flies the default drone. Wired to the Clear button's On Click.
    /// The import panel keeps what is typed in it, so Build Drone can arm the same drone again.
    /// </summary>
    public void ClearCustomDrone()
    {
        CustomFrameLoader.SelectedSTLPath = string.Empty;
        CustomFrameLoader.SelectedDensity = DefaultDensity;
        CustomFrameLoader.SelectedNodes.Clear();
        CustomFrameLoader.ClearBuildCache();
        Refresh();
    }

    private void Refresh()
    {
        bool isArmed = IsCustomDroneArmed;
        string path = isArmed ? CustomFrameLoader.SelectedSTLPath : null;
        if (label != null && path != shownPath)
            label.text = isArmed ? $"Custom drone armed: {Path.GetFileName(path)}" : string.Empty;
        shownPath = path;

        if (canHide && indicator.activeSelf != isArmed)
            indicator.SetActive(isArmed);
    }
}
