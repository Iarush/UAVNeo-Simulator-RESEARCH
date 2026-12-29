using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using SimpleFileBrowser;
using TMPro;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Binds the hand-built custom drone panel: pick an STL, enter a material density, and fill the
/// node table below them (bound by <see cref="NodePlacementUI"/> on the same panel). Build Drone
/// asks the mass service for the frame's mass properties on a background thread and, if that
/// succeeds, stores all three into the CustomFrameLoader statics and caches the result for
/// CustomFrameLoader.Awake(). It does not start the simulation.
/// </summary>
public class ImportPageUI : MonoBehaviour
{
    private const string NoPathLabel = "File Path: (none selected)";
    private const float MinStatusFontSize = 8f;

    public TMP_Text selectedPathText;
    public TMP_InputField densityInput;
    public TMP_Text statusText;

    /// <summary>Node table on this panel. Build Drone stores its rows with the path and density.</summary>
    public NodePlacementUI nodePlacement;

    /// <summary>
    /// Saved presets (see <see cref="DronePresetStore"/>). Option 0 is a prompt; option i is
    /// preset i - 1. Its On Value Changed is wired to <see cref="OnPresetSelected"/> in the Editor.
    /// </summary>
    [Header("Presets")]
    public TMP_Dropdown presetDropdown;
    /// <summary>Name to save under. Filled with the preset's name when one is selected.</summary>
    public TMP_InputField presetNameInput;

    // The picked path is tracked here rather than read back out of selectedPathText, since that
    // label carries placeholder text ("File Path: ...") that would otherwise read as a valid
    // selection during confirm-time validation.
    private string selectedPath;
    // What the panel shows and a preset records: the file the student picked. Differs from selectedPath only when a
    // preset was loaded from its stored copy.
    private string originalPath;

    // statusText carries two things: the page's own message, and a second line with the mass
    // service state. Both are kept here and recombined by SetStatus/RefreshStatus so neither
    // overwrites the other.
    private string pageMessage = string.Empty;
    // True while pageMessage is about the picked STL and the typed density, so typing must update it.
    private bool messageShowsDensity;
    private int shownServiceVersion = -1;

    // Presets as last read from disk, in dropdown order (option i + 1).
    private List<DronePreset> presets = new List<DronePreset>();
    private string selectedPresetName;

    /// <summary>
    /// One Build Drone request. The worker thread fills the result fields and sets done last;
    /// Update applies it on the main thread. Held per panel instance: if the scene changes while
    /// it runs, the thread finishes on its own and its result is simply dropped.
    /// </summary>
    private sealed class BuildJob
    {
        public string path;
        public float density;
        public List<CustomFrameLoader.NodeData> nodes;
        public CustomFrameLoader.BuildKey key;
        public bool ok;
        public CustomFrameLoader.MassPropertiesResult result;
        public string error;
        public bool momentsOk;
        public FrameStabilityEstimate.MeshMoments moments;
        public string momentsError;
        public long clickMs;
        public long elapsedMs;
        public volatile bool done;
    }

    private const string ComputingMessage = "Computing mass properties...";
    private BuildJob buildJob;

    private void Awake()
    {
        if (densityInput != null)
            densityInput.onValueChanged.AddListener(_ => OnDensityChanged());

        // A long build error shrinks to stay inside the box instead of running over the table below it.
        if (statusText != null)
        {
            statusText.fontSizeMax = statusText.fontSize;
            statusText.fontSizeMin = MinStatusFontSize;
            statusText.enableAutoSizing = true;
            statusText.overflowMode = TextOverflowModes.Ellipsis;
        }
    }

    private void OnEnable()
    {
        // Started here rather than in CustomFrameLoader.Awake(): the bundled interpreter takes
        // about a second to come up, and Build Drone needs it to compute the mass properties.
        // Only the custom-frame path pays for it; default-drone students never open this panel.
        MassServiceLauncher.EnsureRunning();

        // Restored from the statics only when this panel has no path of its own yet (first open,
        // or after the scene reloads on return from flight), so Back and reopen keeps whatever the
        // panel showed - including a path filled from a preset but not yet built.
        // Presets are re-read on every open, so the list always matches the file.
        RefreshPresetDropdown(selectedPresetName);
        if (selectedPath == null && !string.IsNullOrEmpty(CustomFrameLoader.SelectedSTLPath))
        {
            string built = CustomFrameLoader.SelectedSTLPath;
            SetPath(built, presets.Find(p => DronePresetStore.IsCopyOf(p, built))?.stlPath ?? built);
        }
        else
            SetPath(selectedPath, originalPath);

        if (buildJob != null)
            SetStatus(ComputingMessage);
        else
            ShowSelection();
    }

    private void SetPath(string path, string original)
    {
        selectedPath = path;
        originalPath = original;
        if (selectedPathText != null)
            selectedPathText.text = path == null ? NoPathLabel : $"File Path: {original}";
    }

    private void Update()
    {
        if (buildJob != null && buildJob.done)
            FinishBuild();

        if (MassServiceLauncher.Current.version != shownServiceVersion)
            RefreshStatus();
    }

    /// <summary>Hides this panel, returning the user to the main menu.</summary>
    public void Close()
    {
        gameObject.SetActive(false);
    }

    public void OnBrowseButtonClicked()
    {
        FileBrowser.SetFilters(true, new FileBrowser.Filter("STL Files", ".stl"));
        FileBrowser.SetDefaultFilter(".stl");
        FileBrowser.ShowLoadDialog(
            OnStlPicked,
            OnStlPickCancelled,
            FileBrowser.PickMode.Files,
            false, null, null,
            "Select Drone STL", "Select");
    }

    private void OnStlPicked(string[] paths)
    {
        if (paths == null || paths.Length == 0)
        {
            OnStlPickCancelled();
            return;
        }

        string path = paths[0];
        SetPath(path, path);
        CustomFrameLoader.SelectedSTLPath = path;

        // Node positions belong to the STL they were placed against, and SelectedNodes is a
        // static that outlives the scene. Clearing here makes it impossible to fly a new frame
        // carrying a previous frame's nodes - only NodePlacementUI repopulates the list.
        CustomFrameLoader.SelectedNodes.Clear();

        ShowSelection();
    }

    private void OnStlPickCancelled()
    {
        SetStatus("No file selected.");
    }

    /// <summary>
    /// Validates the STL, density and node table together, then computes the mass properties on a
    /// background thread (see <see cref="FinishBuild"/>), which stores all three into the
    /// CustomFrameLoader statics on success. Does not start the simulation - the student presses
    /// Back, then Begin on the main menu.
    /// </summary>
    public void OnBuildDroneClicked()
    {
        var clickTimer = Stopwatch.StartNew();
        if (buildJob != null)
            return; // the button is off while a build runs; ignore a stray call

        if (string.IsNullOrEmpty(selectedPath))
        {
            SetStatus("Select an STL file before building.");
            return;
        }

        if (!File.Exists(selectedPath))
        {
            SetStatus($"{Path.GetFileName(originalPath)} was not found - browse to it again.");
            return;
        }

        if (!TryReadDensity(out float density))
        {
            SetStatus("Density must be a positive number.");
            messageShowsDensity = true;
            return;
        }

        if (nodePlacement == null)
        {
            Debug.LogError("[ImportPageUI] nodePlacement is not assigned - cannot read the node table.", this);
            SetStatus("Could not read the node table - see console.");
            return;
        }

        // Its own message shows under the table when a row is invalid.
        if (!nodePlacement.TryGetNodesForBuild(out List<CustomFrameLoader.NodeData> nodes))
        {
            ShowSelection();
            return;
        }

        if (!CustomFrameLoader.BuildKey.TryCreate(selectedPath, density, nodes, out CustomFrameLoader.BuildKey key))
        {
            SetStatus($"{Path.GetFileName(originalPath)} could not be read - browse to it again.");
            return;
        }

        // A new build replaces the old one outright: until this one succeeds nothing is stored, so
        // Begin flies the default drone rather than an earlier build by accident.
        CustomFrameLoader.SelectedSTLPath = string.Empty;
        CustomFrameLoader.SelectedNodes.Clear();
        CustomFrameLoader.ClearBuildCache();

        var job = new BuildJob { path = selectedPath, density = density, nodes = nodes, key = key, clickMs = clickTimer.ElapsedMilliseconds };
        buildJob = job;
        nodePlacement.SetBuildInProgress(true);
        SetStatus(ComputingMessage);

        var worker = new Thread(() => RunBuild(job))
        {
            IsBackground = true,
            Name = "MassPropertiesBuild"
        };
        worker.Start();
    }

    /// <summary>Worker thread: no Unity API calls, no logging. Never throws.</summary>
    private static void RunBuild(BuildJob job)
    {
        var timer = Stopwatch.StartNew();
        try
        {
            job.ok = CustomFrameLoader.TryRequestMassProperties(job.path, job.density, job.nodes,
                CustomFrameLoader.BuildTimeoutMilliseconds, out job.result, out job.error);
            // The stability estimate's STL parse and volume integrals, here rather than on the
            // main thread (about 4 s at 1M triangles); FinishBuild only adds the nodes.
            if (job.ok)
                job.momentsOk = FrameStabilityEstimate.TryComputeMoments(job.path, out job.moments, out job.momentsError);
        }
        catch (System.Exception e)
        {
            job.ok = false;
            job.error = $"Could not request mass properties: {e.Message}.";
        }
        job.elapsedMs = timer.ElapsedMilliseconds;
        job.done = true;
    }

    /// <summary>Main thread: applies a finished build to the statics, or reports why it failed.</summary>
    private void FinishBuild()
    {
        var finishTimer = Stopwatch.StartNew();
        BuildJob job = buildJob;
        buildJob = null;
        if (nodePlacement != null)
            nodePlacement.SetBuildInProgress(false);
        string fileName = Path.GetFileName(job.path);

        if (!job.ok)
        {
            Debug.LogError($"[ImportPageUI] Build Drone failed for {fileName} after {job.elapsedMs} ms: {job.error}");
            // The status box holds two lines and the service names the file by its full path, which the log line
            // above keeps.
            SetStatus($"Build failed: {job.error.Replace(job.path, fileName)}");
            // The service may have been busy or down; refresh its status line.
            MassServiceLauncher.EnsureRunning();
            return;
        }

        if (nodePlacement != null)
            nodePlacement.StoreBuiltNodes(job.nodes);
        CustomFrameLoader.SelectedSTLPath = job.path;
        CustomFrameLoader.SelectedDensity = job.density;
        CustomFrameLoader.StoreBuildResult(job.key, job.result);
        Debug.Log($"[ImportPageUI] Mass properties for {fileName} computed in {job.elapsedMs} ms: " +
                  $"com={job.result.com:F4} moments=({job.result.moments.x:F6},{job.result.moments.y:F6},{job.result.moments.z:F6}) armLength={job.result.armLength:F4}");

        // Spec 4.7: control-authority estimate, from the moments the worker computed. Total mass is
        // not in the service reply (locked protocol); Flight logs it when the frame loads.
        string stability = job.momentsOk
            ? FrameStabilityEstimate.Warn(job.moments, job.density, CustomFrameLoader.SelectedNodes)
            : FrameStabilityEstimate.WarnNoEstimate(job.momentsError);
        SetStatus($"Built {fileName} at {job.density.ToString(CultureInfo.InvariantCulture)} kg/m^3: mass properties ready " +
                  $"(arm {job.result.armLength.ToString("F3", CultureInfo.InvariantCulture)} m, {job.elapsedMs / 1000f:F1} s)." +
                  (stability == null ? "" : " " + stability));
        MassServiceLauncher.EnsureRunning();
        Debug.Log($"[ImportPageUI] Build Drone main-thread time: click {job.clickMs} ms, finish {finishTimer.ElapsedMilliseconds} ms (background {job.elapsedMs} ms).");
    }

    // ================================================================
    // Presets
    // ================================================================

    /// <summary>
    /// Fills the path, density and node rows from the chosen preset. Writes only to this panel's
    /// fields: the CustomFrameLoader statics change only when the student presses Build Drone.
    /// </summary>
    public void OnPresetSelected(int index)
    {
        if (index <= 0 || index > presets.Count)
            return;

        DronePreset preset = presets[index - 1];

        if (nodePlacement == null)
        {
            Debug.LogError("[ImportPageUI] nodePlacement is not assigned - cannot fill the node table.", this);
            SetStatus("Could not fill the node table - see console.");
            return;
        }

        // Rows first: if the preset does not fit the table, nothing on the panel changes.
        if (!nodePlacement.TryShowNodes(preset.nodes, out string nodeMessage))
        {
            SetStatus($"Preset '{preset.name}' could not be loaded: {nodeMessage}");
            return;
        }

        selectedPresetName = preset.name;
        SetPath(DronePresetStore.ResolveStl(preset), preset.stlPath);
        if (densityInput != null)
            densityInput.text = preset.density.ToString("R", CultureInfo.InvariantCulture);
        if (presetNameInput != null)
            presetNameInput.text = preset.name;

        // Presets without a stored copy break when the original is moved or renamed: say so here
        // rather than only when Build Drone is pressed.
        SetStatus(File.Exists(selectedPath)
            ? $"Loaded preset '{preset.name}' - press Build Drone to use it."
            : $"Preset '{preset.name}': {Path.GetFileName(originalPath)} was not found. Browse to it, then save the preset again.");
    }

    /// <summary>
    /// Saves the STL path, density and shown node rows under the typed name, replacing a preset
    /// of the same name. Uses the same checks as Build Drone, so a preset always builds.
    /// </summary>
    public void OnSavePresetClicked()
    {
        string presetName = presetNameInput != null ? presetNameInput.text.Trim() : string.Empty;
        if (presetName.Length == 0)
        {
            SetStatus("Type a name for the preset, then press Save Preset.");
            return;
        }

        if (presetName.Length > DronePresetStore.MaxNameLength)
        {
            SetStatus($"Preset names can be at most {DronePresetStore.MaxNameLength} characters.");
            return;
        }

        if (string.IsNullOrEmpty(selectedPath))
        {
            SetStatus("Select an STL file before saving a preset.");
            return;
        }

        if (!File.Exists(selectedPath))
        {
            SetStatus($"{Path.GetFileName(originalPath)} was not found - browse to it again before saving.");
            return;
        }

        if (!TryReadDensity(out float density))
        {
            SetStatus("Density must be a positive number.");
            return;
        }

        if (nodePlacement == null)
        {
            Debug.LogError("[ImportPageUI] nodePlacement is not assigned - cannot read the node table.", this);
            SetStatus("Could not read the node table - see console.");
            return;
        }

        // The reason is already shown under the table by the live validation.
        if (!nodePlacement.TryGetValidNodes(out List<CustomFrameLoader.NodeData> nodes, out _))
        {
            SetStatus("Fix the node table before saving - see the message below it.");
            return;
        }

        var preset = new DronePreset
        {
            name = presetName,
            stlPath = originalPath,
            density = density
        };
        foreach (CustomFrameLoader.NodeData node in nodes)
        {
            preset.nodes.Add(new DronePresetNode
            {
                type = (int)node.type,
                x = node.position.x,
                y = node.position.y,
                z = node.position.z,
                massKg = node.massKg
            });
        }

        // Building and flying read the STL by path, so a copy that a build uses must outlive this save.
        string[] inUse = { selectedPath, CustomFrameLoader.SelectedSTLPath, buildJob?.path };
        if (!DronePresetStore.Save(preset, selectedPath, inUse, out bool replaced, out string copyError, out string error))
        {
            SetStatus($"Could not save the preset: {error}");
            return;
        }

        selectedPresetName = preset.name;
        RefreshPresetDropdown(selectedPresetName);
        SetStatus($"{(replaced ? "Updated" : "Saved")} preset '{preset.name}' ({nodes.Count} nodes)" + (copyError.Length == 0
            ? "."
            : $", but its STL could not be copied, so it needs the original file to stay where it is: {copyError}"));
    }

    /// <summary>
    /// Re-reads the preset file and rebuilds the dropdown's option list (ClearOptions/AddOptions on
    /// the hand-built dropdown), selecting the named preset if it still exists. Does not fire
    /// OnPresetSelected.
    /// </summary>
    private void RefreshPresetDropdown(string selectName)
    {
        presets = DronePresetStore.LoadAll();

        if (presetDropdown == null)
            return;

        var options = new List<string>
        {
            presets.Count == 0 ? "(no saved presets)" : "Choose a preset..."
        };
        foreach (DronePreset preset in presets)
            options.Add(preset.name);

        presetDropdown.ClearOptions();
        presetDropdown.AddOptions(options);

        int index = presets.FindIndex(p => DronePresetStore.SameName(p.name, selectName)) + 1;
        if (index == 0)
            selectedPresetName = null;
        presetDropdown.SetValueWithoutNotify(index);
        presetDropdown.RefreshShownValue();
    }

    /// <summary>Shows the picked STL and whether the density is usable, and keeps that current as it is typed.</summary>
    private void ShowSelection()
    {
        SetStatus(selectedPath == null ? string.Empty : DescribeSelection(originalPath));
        messageShowsDensity = selectedPath != null;
    }

    private void OnDensityChanged()
    {
        if (messageShowsDensity)
            ShowSelection();
    }

    private void SetStatus(string message)
    {
        messageShowsDensity = false;
        pageMessage = message;
        RefreshStatus();
    }

    private void RefreshStatus()
    {
        MassServiceLauncher.Status service = MassServiceLauncher.Current;
        shownServiceVersion = service.version;

        if (statusText == null)
            return;

        string serviceLine = service.state == MassServiceLauncher.State.NotStarted
            ? string.Empty
            : $"Mass service: {service.message}";

        if (string.IsNullOrEmpty(pageMessage))
            statusText.text = serviceLine;
        else if (string.IsNullOrEmpty(serviceLine))
            statusText.text = pageMessage;
        else
            statusText.text = $"{pageMessage}\n{serviceLine}";
    }

    private string DescribeSelection(string path)
    {
        string fileName = Path.GetFileName(path);
        return TryReadDensity(out float density)
            ? $"{fileName} - density {density.ToString(CultureInfo.InvariantCulture)} kg/m^3 will be used."
            : $"{fileName} - enter a positive density.";
    }

    private bool TryReadDensity(out float density)
    {
        density = 0f;
        return densityInput != null &&
               float.TryParse(densityInput.text, NumberStyles.Float, CultureInfo.InvariantCulture, out density) &&
               density > 0f;
    }
}
