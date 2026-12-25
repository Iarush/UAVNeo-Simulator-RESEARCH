using System;
using System.Globalization;
using System.Linq;

/// <summary>
/// Player command-line options for automated runs (scenario tests and the Python handshake check).
/// Ported from upstream UAVSim v1.0.1. Documented for users in README.md, "Launch Options".
/// </summary>
/// <remarks>
/// <code>UAVSim.exe -uavsim-level lab-c-line-follower -uavsim-mode autograder -uavsim-autostart
///   -uavsim-data-dir DIR -uavsim-diagnostics run.csv -uavsim-screenshot-interval 5 -uavsim-timescale 1</code>
/// A level is named by the slug of its display name ("Lab C - Line Follower" is
/// lab-c-line-follower). Without -uavsim-level the player opens at the main menu as usual.
/// </remarks>
public static class LaunchOptions
{
    public class Options
    {
        /// <summary>The level to load straight from the main menu (slug of its display name).</summary>
        public string LevelId;

        /// <summary>The mode to load the level in.</summary>
        public LevelManagerMode Mode = LevelManagerMode.Exploration;

        /// <summary>Start user program mode when a Python program connects, without waiting for the start key.</summary>
        public bool AutoStart;

        /// <summary>A folder for saved data instead of Application.persistentDataPath, so runs never touch the user's saves.</summary>
        public string DataDirectory;

        /// <summary>Time scale for the level. The physics step scales with it, so values above 1 fly less accurately.</summary>
        public float TimeScale = 1;

        /// <summary>A CSV file to which RunDiagnostics writes the drone's pose every frame.</summary>
        public string DiagnosticsPath;

        /// <summary>Seconds between RunDiagnostics screenshots (0 = none).</summary>
        public float ScreenshotInterval;
    }

    /// <summary>
    /// The options this process was started with.
    /// </summary>
    public static readonly Options Current = LaunchOptions.Parse(Environment.GetCommandLineArgs());

    private static bool wasLevelRequestTaken;

    public static Options Parse(string[] args)
    {
        Options options = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            string next = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i].ToLowerInvariant())
            {
                case "-uavsim-level":
                    options.LevelId = next;
                    break;

                case "-uavsim-mode":
                    if (Enum.TryParse(next, true, out LevelManagerMode mode) && Enum.IsDefined(typeof(LevelManagerMode), mode))
                    {
                        options.Mode = mode;
                    }
                    else
                    {
                        UnityEngine.Debug.LogError($"Unknown mode [{next}] passed to -uavsim-mode; using {options.Mode}.");
                    }
                    break;

                case "-uavsim-autostart":
                    options.AutoStart = true;
                    break;

                case "-uavsim-data-dir":
                    options.DataDirectory = next;
                    break;

                case "-uavsim-timescale":
                    options.TimeScale = LaunchOptions.ParsePositive(next, options.TimeScale);
                    break;

                case "-uavsim-diagnostics":
                    options.DiagnosticsPath = next;
                    break;

                case "-uavsim-screenshot-interval":
                    options.ScreenshotInterval = LaunchOptions.ParsePositive(next, 0);
                    break;
            }
        }
        return options;
    }

    /// <summary>
    /// A display name as a level id: lower case, runs of other characters replaced by one dash.
    /// </summary>
    public static string Slug(string name)
    {
        string lower = new string((name ?? string.Empty).ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray());
        return string.Join("-", lower.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// The level requested with -uavsim-level, once per process (so returning to the main menu
    /// shows the menu instead of reloading the level).
    /// </summary>
    public static bool TryTakeLevelRequest(out LevelInfo level)
    {
        level = null;
        if (LaunchOptions.wasLevelRequestTaken || string.IsNullOrEmpty(LaunchOptions.Current.LevelId))
        {
            return false;
        }
        LaunchOptions.wasLevelRequestTaken = true;

        string requested = LaunchOptions.Current.LevelId.ToLowerInvariant();
        level = LevelCollection.LevelCollections
            .SelectMany(collection => collection.Levels)
            .FirstOrDefault(info => LaunchOptions.Slug(info.DisplayName) == requested);
        if (level == null)
        {
            UnityEngine.Debug.LogError($"Unknown level id [{LaunchOptions.Current.LevelId}] passed to -uavsim-level.");
        }
        return level != null;
    }

    private static float ParsePositive(string text, float fallback)
    {
        return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && value > 0 && !float.IsInfinity(value) ? value : fallback;
    }
}
