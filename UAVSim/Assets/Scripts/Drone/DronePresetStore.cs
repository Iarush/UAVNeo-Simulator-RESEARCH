using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

/// <summary>
/// One saved import: the STL path, density and node rows a student entered on the custom drone
/// panel. Node positions are in the STL/CAD Z-up frame in metres, exactly as typed, the same frame
/// as <see cref="CustomFrameLoader.NodeData.position"/>.
/// </summary>
[Serializable]
public class DronePreset
{
    public string name;
    /// <summary>The file the student picked. Shown on the panel, and loaded when there is no stored copy.</summary>
    public string stlPath;
    /// <summary>
    /// The stored copy, "(id)/(file name)" in <see cref="DronePresetStore.StlFolder"/>. Empty if there is none, as in
    /// presets saved before copies existed. Older versions of the app ignore it and use stlPath.
    /// </summary>
    public string stlCopy;
    public float density;
    public List<DronePresetNode> nodes = new List<DronePresetNode>();
}

[Serializable]
public class DronePresetNode
{
    /// <summary>The <see cref="CustomFrameLoader.NodeType"/> value.</summary>
    public int type;
    public float x;
    public float y;
    public float z;
    public float massKg;
}

/// <summary>
/// Reads and writes drone presets as one JSON file in Application.persistentDataPath. Pure data,
/// no UI: <see cref="ImportPageUI"/> calls it.
///
/// Every save rewrites the whole file through a temporary file, so a crash mid-write leaves the
/// previous file intact. A file that cannot be read gives an empty list and a logged reason, and is
/// moved aside on the next save rather than overwritten.
///
/// Saving also copies the STL into <see cref="StlFolder"/>. Every copy gets a folder of its own named by a new id, so
/// equal file names cannot collide, no path comes from a preset's name, and the old copy stays until the preset
/// file which replaces it is written.
/// </summary>
public static class DronePresetStore
{
    private const string FileName = "drone_presets.json";
    private const string StlFolderName = "drone_preset_stls";
    private const int FileVersion = 1;

    /// <summary>Longest preset name accepted, so names fit the dropdown.</summary>
    public const int MaxNameLength = 40;

    [Serializable]
    private class PresetFile
    {
        public int version = FileVersion;
        public List<DronePreset> presets = new List<DronePreset>();
    }

    /// <summary>A folder to use instead of Application.persistentDataPath. Set by tests.</summary>
    public static string DataDirectoryOverride = null;

    private static string DataDirectory => DataDirectoryOverride ?? Application.persistentDataPath;

    public static string FilePath => Path.Combine(DataDirectory, FileName);

    /// <summary>Holds the presets' STL copies, beside the preset file.</summary>
    public static string StlFolder => Path.Combine(DataDirectory, StlFolderName);

    /// <summary>
    /// The STL to load for a preset: its stored copy, or the original path if there is no copy (any more).
    /// </summary>
    public static string ResolveStl(DronePreset preset)
    {
        string copy = CopyPath(preset);
        if (copy != null && File.Exists(copy))
            return copy;
        if (!string.IsNullOrEmpty(preset.stlCopy))
            Debug.LogWarning($"[DronePresetStore] The stored STL of preset '{preset.name}' is missing ({preset.stlCopy}); using {preset.stlPath}.");
        return preset.stlPath;
    }

    /// <summary>True if the path is this preset's stored copy.</summary>
    public static bool IsCopyOf(DronePreset preset, string path)
    {
        string copy = CopyPath(preset);
        return copy != null && SamePath(copy, path);
    }

    /// <summary>
    /// Returns every readable preset, sorted by name. Never throws: a missing file gives an empty
    /// list, and an unreadable file or entry is logged and skipped.
    /// </summary>
    public static List<DronePreset> LoadAll()
    {
        TryReadFile(out List<DronePreset> presets);
        return presets;
    }

    /// <summary>
    /// Saves the preset with a copy of its STL, replacing any existing preset with the same name (case-insensitive).
    /// If the STL cannot be copied, the preset is still saved and uses its original path.
    /// </summary>
    /// <param name="sourceStl">The file to copy: the original, or a stored copy the preset was loaded from.</param>
    /// <param name="inUse">STL paths still needed by the caller; an old copy among them is not deleted.</param>
    /// <param name="replaced">True when a preset with this name already existed.</param>
    /// <param name="copyError">Why the STL was not copied; empty if it was.</param>
    /// <param name="error">Why the save failed; empty on success.</param>
    public static bool Save(DronePreset preset, string sourceStl, ICollection<string> inUse, out bool replaced, out string copyError, out string error)
    {
        replaced = false;
        copyError = string.Empty;

        if (!IsValid(preset, out error))
            return false;

        preset.name = preset.name.Trim();

        if (!TryReadFile(out List<DronePreset> presets))
        {
            // Keep the unreadable file for inspection instead of silently overwriting it.
            string asidePath = FilePath + ".unreadable-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            try
            {
                File.Move(FilePath, asidePath);
                Debug.LogWarning($"[DronePresetStore] Moved the unreadable preset file to {asidePath}.");
            }
            catch (Exception e)
            {
                error = $"The preset file could not be read or moved aside: {e.Message}";
                Debug.LogError($"[DronePresetStore] {error}");
                return false;
            }
        }

        int existing = presets.FindIndex(p => SameName(p.name, preset.name));
        replaced = existing >= 0;
        DronePreset old = replaced ? presets[existing] : null;

        // Saved again from its own copy: that file is already right, and a built drone may be using it.
        bool keepsCopy = old != null && IsCopyOf(old, sourceStl);
        if (keepsCopy)
            preset.stlCopy = old.stlCopy;
        else
            preset.stlCopy = CopyStl(sourceStl, out copyError);

        if (replaced)
            presets[existing] = preset;
        else
            presets.Add(preset);
        Sort(presets);

        string json = JsonUtility.ToJson(new PresetFile { presets = presets }, true);
        string tempPath = FilePath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllText(tempPath, json);
            if (File.Exists(FilePath))
                File.Replace(tempPath, FilePath, null);
            else
                File.Move(tempPath, FilePath);
        }
        catch (Exception e)
        {
            error = $"Could not write {FilePath}: {e.Message}";
            Debug.LogError($"[DronePresetStore] {error}");
            try { File.Delete(tempPath); } catch (Exception) { /* best effort */ }
            if (!keepsCopy)
                DeleteCopy(CopyPath(preset));
            return false;
        }

        // Only now does nothing refer to the old copy. It is kept if the new one failed.
        string oldCopy = old == null || keepsCopy || copyError.Length > 0 ? null : CopyPath(old);
        if (oldCopy != null && !presets.Exists(p => IsCopyOf(p, oldCopy)) &&
            (inUse == null || !new List<string>(inUse).Exists(p => SamePath(p, oldCopy))))
            DeleteCopy(oldCopy);

        error = string.Empty;
        return true;
    }

    /// <summary>
    /// Copies an STL into a new folder under <see cref="StlFolder"/>, through a temporary name so that a copy cut
    /// short is never taken for a whole one.
    /// </summary>
    /// <returns>The value for <see cref="DronePreset.stlCopy"/>, or an empty string if it failed.</returns>
    private static string CopyStl(string source, out string error)
    {
        string folder = null, tempPath = null;
        try
        {
            string id = Guid.NewGuid().ToString("N");
            string fileName = Path.GetFileName(source);
            if (!fileName.EndsWith(".stl", StringComparison.OrdinalIgnoreCase))
                throw new IOException($"{fileName} is not a .stl file");
            folder = Path.Combine(StlFolder, id);
            tempPath = Path.Combine(folder, id + ".tmp");
            Directory.CreateDirectory(folder);
            File.Copy(source, tempPath);
            File.SetAttributes(tempPath, FileAttributes.Normal); // a read-only original must not make the copy undeletable
            File.Move(tempPath, Path.Combine(folder, fileName));
            error = string.Empty;
            return id + "/" + fileName;
        }
        catch (Exception e)
        {
            error = e.Message;
            Debug.LogError($"[DronePresetStore] Could not copy {source} to {folder ?? StlFolder}: {e.Message}");
            DeleteCopy(tempPath);
            return string.Empty;
        }
    }

    /// <summary>
    /// The full path of a preset's stored copy, or null if it has none. The preset file can be edited by hand, so
    /// anything but "(id)/(name).stl" is refused: a copy is read, and deleted, only inside its own folder.
    /// </summary>
    private static string CopyPath(DronePreset preset)
    {
        string[] parts = (preset.stlCopy ?? string.Empty).Split('/');
        if (parts.Length != 2 || !Guid.TryParseExact(parts[0], "N", out _) || parts[1] != Path.GetFileName(parts[1]) ||
            parts[1].IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !parts[1].EndsWith(".stl", StringComparison.OrdinalIgnoreCase))
            return null;
        return Path.Combine(StlFolder, parts[0], parts[1]);
    }

    /// <summary>Deletes one file under <see cref="StlFolder"/> and its folder if that is then empty. Best effort.</summary>
    private static void DeleteCopy(string path)
    {
        if (path == null)
            return;
        try
        {
            File.Delete(path);
            Directory.Delete(Path.GetDirectoryName(path));
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[DronePresetStore] Could not remove the old STL copy {path}: {e.Message}");
        }
    }

    private static bool SamePath(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            return false;
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static bool SameName(string a, string b)
    {
        return string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// False only when the file exists but cannot be read or parsed. Presets is always non-null.
    /// </summary>
    private static bool TryReadFile(out List<DronePreset> presets)
    {
        presets = new List<DronePreset>();

        string path = FilePath;
        if (!File.Exists(path))
            return true;

        PresetFile file;
        try
        {
            file = JsonUtility.FromJson<PresetFile>(File.ReadAllText(path));
        }
        catch (Exception e)
        {
            Debug.LogError($"[DronePresetStore] Could not read {path}; no presets loaded. {e.Message}");
            return false;
        }

        if (file == null || file.presets == null)
        {
            Debug.LogError($"[DronePresetStore] {path} holds no preset list; no presets loaded.");
            return false;
        }

        foreach (DronePreset preset in file.presets)
        {
            if (!IsValid(preset, out string reason))
            {
                Debug.LogWarning($"[DronePresetStore] Skipped preset '{preset?.name}' in {path}: {reason}");
                continue;
            }
            if (presets.Exists(p => SameName(p.name, preset.name)))
            {
                Debug.LogWarning($"[DronePresetStore] Skipped duplicate preset name '{preset.name}' in {path}.");
                continue;
            }
            presets.Add(preset);
        }

        Sort(presets);
        return true;
    }

    /// <summary>
    /// Structural checks only. The motor layout is checked by the panel before saving, with the
    /// same validator the loader uses.
    /// </summary>
    private static bool IsValid(DronePreset preset, out string reason)
    {
        if (preset == null)
        {
            reason = "missing preset.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(preset.name))
        {
            reason = "the name is empty.";
            return false;
        }
        if (preset.name.Trim().Length > MaxNameLength)
        {
            reason = $"the name is longer than {MaxNameLength} characters.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(preset.stlPath))
        {
            reason = "no STL path.";
            return false;
        }
        if (!(preset.density > 0f) || float.IsInfinity(preset.density))
        {
            reason = "density must be a positive number.";
            return false;
        }
        if (preset.nodes == null || preset.nodes.Count < MotorQuadrants.RequiredMotorCount)
        {
            reason = $"needs at least {MotorQuadrants.RequiredMotorCount} nodes.";
            return false;
        }
        foreach (DronePresetNode node in preset.nodes)
        {
            if (node == null || node.type < 0 || node.type > byte.MaxValue ||
                !Enum.IsDefined(typeof(CustomFrameLoader.NodeType), (byte)node.type))
            {
                reason = "a node has an unknown type.";
                return false;
            }
            if (!IsFinite(node.x) || !IsFinite(node.y) || !IsFinite(node.z) || !(node.massKg > 0f) || float.IsInfinity(node.massKg))
            {
                reason = "a node has an invalid position or mass.";
                return false;
            }
        }

        reason = string.Empty;
        return true;
    }

    private static bool IsFinite(float value)
    {
        return !float.IsNaN(value) && !float.IsInfinity(value);
    }

    private static void Sort(List<DronePreset> presets)
    {
        presets.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
    }
}
