using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Handles the main menu.
/// </summary>
public class MainMenu : MonoBehaviour
{
    #region Set in Unity Editor
    /// <summary>
    /// The game object containing the elements which allow the user to select the number of drones to spawn in the level.
    /// </summary>
    [SerializeField]
    private GameObject numDrones;

    /// <summary>
    /// The version label in the corner of the menu. Start sets it from PlayerSettings.bundleVersion (Application.version).
    /// </summary>
    [SerializeField]
    private Text versionText;
    #endregion

    #region Constants
    /// <summary>
    /// The keys of the Konami Code.
    /// </summary>
    public static KeyCode[] KonamiCodes =
    {
        KeyCode.UpArrow,
        KeyCode.UpArrow,
        KeyCode.DownArrow,
        KeyCode.DownArrow,
        KeyCode.LeftArrow,
        KeyCode.RightArrow,
        KeyCode.LeftArrow,
        KeyCode.RightArrow,
        KeyCode.B,
        KeyCode.A
    };

    /// <summary>
    /// The LevelManagerModes are shown for a raceable level.
    /// </summary>
    private static List<Dropdown.OptionData> ModeOptionsWithRace = new List<Dropdown.OptionData>()
    {
        new Dropdown.OptionData("Exploration"),
        new Dropdown.OptionData("Autograder"),
        new Dropdown.OptionData("Race")
    };

    /// <summary>
    /// The LevelManagerModes shown for a non-raceable level.
    /// </summary>
    private static List<Dropdown.OptionData> ModeOptionsWithoutRace = new List<Dropdown.OptionData>()
    {
        new Dropdown.OptionData("Exploration"),
        new Dropdown.OptionData("Autograder")
    };

    /// <summary>
    /// The LevelManagerModes shown for a level which only supports exploration mode.
    /// </summary>
    private static List<Dropdown.OptionData> ModeOptionsWithoutAutograder = new List<Dropdown.OptionData>()
    {
        new Dropdown.OptionData("Exploration"),
    };
    #endregion

    #region Public Interface
    /// <summary>
    /// Loads the level selected in the dropdown menu.
    /// </summary>
    public void BeginSimulation()
    {
        // The saved flight-tuning sliders apply from this Begin (keyboard/controller flight only).
        Settings.ApplyFlightTuning();

        // Cache the current level and collection indices so we remember them the next time we load the main menu
        MainMenu.prevCollectionIndex = this.dropdowns[(int)Dropdowns.CollectionSelect].value;
        MainMenu.prevLevelIndex = this.dropdowns[(int)Dropdowns.LevelSelect].value;

        LevelManager.NumPlayers = this.dropdowns[(int)Dropdowns.NumDrones].value + 1;
        LevelManager.LevelManagerMode = (LevelManagerMode)this.dropdowns[(int)Dropdowns.Mode].value;

        LevelManager.LevelInfo = this.SelectedLevel;
        int buildIndex = MainMenu.GetBuildIndex(this.SelectedLevel, LevelManager.LevelManagerMode);

        // If this is the first time the user has selected an autograder without setting their username, show dialog reminding them to set their username
        if (LevelManager.LevelManagerMode == LevelManagerMode.Autograder &&
            !SavedDataManager.Data.WasUsernameDialogShown &&
            Settings.Username == Settings.DefaultUsername)
        {
            this.usernamePane.Initialize(buildIndex);
            this.usernamePane.gameObject.SetActive(true);            
            SavedDataManager.Data.WasUsernameDialogShown = true;
            SavedDataManager.Save();
        }
        else
        {
            SceneManager.LoadScene(buildIndex, LoadSceneMode.Single);
        }
    }

    /// <summary>
    /// Loads a level directly with one drone, as BeginSimulation does for the menu's selection but without the
    /// username reminder. Used by the -uavsim-level launch option.
    /// </summary>
    /// <param name="level">The level to load.</param>
    /// <param name="mode">The mode in which to load it.</param>
    /// <returns>False, with an error logged, if the level does not support the mode.</returns>
    public static bool LoadLevel(LevelInfo level, LevelManagerMode mode)
    {
        if ((mode == LevelManagerMode.Autograder && level.AutograderLevels == null) || (mode == LevelManagerMode.Race && !level.IsRaceable))
        {
            Debug.LogError($"The level [{level.DisplayName}] does not support {mode} mode.");
            return false;
        }

        Settings.ApplyFlightTuning();

        // Remember the level, so that returning to the main menu shows it selected
        MainMenu.prevCollectionIndex = System.Array.FindIndex(LevelCollection.LevelCollections, x => System.Array.IndexOf(x.Levels, level) >= 0);
        MainMenu.prevLevelIndex = System.Array.IndexOf(LevelCollection.LevelCollections[MainMenu.prevCollectionIndex].Levels, level);

        LevelManager.NumPlayers = 1;
        LevelManager.LevelManagerMode = mode;
        LevelManager.LevelInfo = level;
        SceneManager.LoadScene(MainMenu.GetBuildIndex(level, mode), LoadSceneMode.Single);
        return true;
    }

    /// <summary>
    /// Shows the controls screen.
    /// </summary>
    public void ShowControls()
    {
        this.controllsPane.gameObject.SetActive(true);
    }

    /// <summary>
    /// Shows the settings screen.
    /// </summary>
    public void ShowSettings()
    {
        this.settingsPane.gameObject.SetActive(true);
    }

    /// <summary>
    /// Show the best times screen.
    /// </summary>
    public void ShowBestTimes()
    {
        this.bestTimesPane.UpdateEntries();
        this.bestTimesPane.gameObject.SetActive(true);
    }

    /// <summary>
    /// Shows the custom drone STL import screen.
    /// </summary>
    public void ShowCustomDroneBuilder()
    {
        if (this.customDroneImportPane != null)
        {
            this.customDroneImportPane.gameObject.SetActive(true);
        }
        else
        {
            Debug.LogError("ImportPageUI was not found in MainMenu hierarchy.");
        }
    }

    /// <summary>
    /// Handles when the user selects a new value in the level collection dropdown.
    /// </summary>
    /// <remarks>This overload exists to be called from Unity, since Unity cannot call functions with multiple parameters.</remarks>
    public void HandleLevelCollectionDropdownChange()
    {
        this.HandleLevelCollectionDropdownChange(0, LevelManagerMode.Exploration, 1);
    }

    /// <summary>
    /// Handles when the user selects a new value in the level collection dropdown.
    /// </summary>
    /// <param name="selectedLevel">The index of the level which should be selected by default in the level select menu.</param>
    /// <param name="mode">The LevelManagerMode which should be selected.</param>
    /// <param name="numDrones">The number of drones which should be selected.</param>
    public void HandleLevelCollectionDropdownChange(int selectedLevel, LevelManagerMode mode, int numDrones)
    {
        Dropdown levelSelect = this.dropdowns[(int)Dropdowns.LevelSelect];
        levelSelect.ClearOptions();
        levelSelect.AddOptions(this.SelectedLevelCollection.LevelNames);
        levelSelect.value = selectedLevel;

        this.HandleLevelDropdownChange(mode, numDrones);
    }

    /// <summary>
    /// Handles when the user selects a new value in the level dropdown.
    /// </summary>
    /// <remarks>This overload exists to be called from Unity, since Unity cannot call functions with multiple parameters.</remarks>
    public void HandleLevelDropdownChange()
    {
        this.HandleLevelDropdownChange(LevelManagerMode.Exploration, 1);
    }

    /// <summary>
    /// Handles when the user selects a new value in the level dropdown.
    /// </summary>
    /// <param name="mode">The LevelManagerMode which should be selected.</param>
    /// <param name="numDrones">The number of drones which should be selected.</param>
    public void HandleLevelDropdownChange(LevelManagerMode mode, int numDrones)
    {
        // Adjust mode dropdown to show/hide "Race" option based on level
        Dropdown modeDropdown = this.dropdowns[(int)Dropdowns.Mode];
        List<Dropdown.OptionData> modeOptions = 
            SelectedLevel.IsRaceable ? MainMenu.ModeOptionsWithRace
            :  SelectedLevel.AutograderLevels != null ? MainMenu.ModeOptionsWithoutRace : MainMenu.ModeOptionsWithoutAutograder;
        if (modeDropdown.options.Count != modeOptions.Count)
        {
            modeDropdown.options = modeOptions;
            modeDropdown.interactable = modeOptions.Count > 1;
        }

        modeDropdown.value = (int)mode;

        // Show and populate the numDrones dropdown if the level supports multiple drones
        Dropdown numDroneDropdown = this.dropdowns[(int)Dropdowns.NumDrones];
        if (this.SelectedLevel.MaxDrones > 1)
        {
            if (this.SelectedLevel.MaxDrones != numDroneDropdown.options.Count)
            {
                List<string> options = new List<string>(this.SelectedLevel.MaxDrones);
                for (int i = 1; i <= this.SelectedLevel.MaxDrones; i++)
                {
                    options.Add(i.ToString());
                }
                numDroneDropdown.ClearOptions();
                numDroneDropdown.AddOptions(options);
            }
            this.numDrones.SetActive(true);
        }
        else
        {
            this.numDrones.SetActive(false);
        }

        // Regardless of whether it is shown, we always set the dropdown value since it determines NumPlayers when the level is loaded
        numDroneDropdown.value = numDrones - 1;
    }

    /// <summary>
    /// Handles when the user selects a new value in the num drones dropdown.
    /// </summary>
    public void HandleNumDronesChange()
    {
        // Lock the mode dropdown to "Race" if the user chcose multiple drones
        Dropdown modeDropdown = this.dropdowns[(int)Dropdowns.Mode];
        if (this.dropdowns[(int)Dropdowns.NumDrones].value > 0)
        {
            modeDropdown.value = (int)LevelManagerMode.Race;
            modeDropdown.interactable = false;
        }
        else
        {
            modeDropdown.interactable = true;
        }
    }

    /// <summary>
    /// Close the program.
    /// </summary>
    public void Exit()
    {
#if UNITY_EDITOR
        // Application.Quit is a no-op in the Editor, so stop Play mode instead.
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit(0);
#endif
    }

    /// <summary>
    /// The current level collection selected in the dropdown menu.
    /// </summary>
    public LevelCollection SelectedLevelCollection
    {
        get
        {
            return LevelCollection.LevelCollections[this.dropdowns[(int)Dropdowns.CollectionSelect].value];
        }
    }

    /// <summary>
    /// The current level selected in the dropdown menu.
    /// </summary>
    public LevelInfo SelectedLevel
    {
        get
        {
            return SelectedLevelCollection.Levels[this.dropdowns[(int)Dropdowns.LevelSelect].value];
        }
    }
    #endregion

    /// <summary>
    /// The dropdown menus in the main menu, with values corresponding to the index in dropdowns.
    /// </summary>
    private enum Dropdowns
    {
        CollectionSelect = 0,
        LevelSelect = 1,
        Mode = 2,
        NumDrones = 3
    }

    /// <summary>
    /// The index of the level collection selected the last time we loaded the main menu.
    /// </summary>
    private static int prevCollectionIndex = 0;

    /// <summary>
    /// The index of the level selected the last time we loaded the main menu.
    /// </summary>
    private static int prevLevelIndex = 0;

    /// <summary>
    /// The dropdown menus in the main menu.
    /// </summary>
    private Dropdown[] dropdowns;

    /// <summary>
    /// The screen which shows the controls.
    /// </summary>
    private ControllsUI controllsPane;

    /// <summary>
    /// The screen which allows the user to adjust settings.
    /// </summary>
    private SettingsUI settingsPane;

    /// <summary>
    /// The screen which shows the user's best times.
    /// </summary>
    private BestTimesUI bestTimesPane;

    /// <summary>
    /// The screen which prompts the user to set their username.
    /// </summary>
    private NoUsernameUI usernamePane;

    /// <summary>
    /// The screen which lets the user import a custom drone STL.
    /// </summary>
    private ImportPageUI customDroneImportPane;

    /// <summary>
    /// The index of the next key in the Konami Code which the user must press.
    /// </summary>
    private int konamiCodeIndex = 0;

    private void Awake()
    {
        this.dropdowns = this.GetComponentsInChildren<Dropdown>();

        this.controllsPane = this.GetComponentInChildren<ControllsUI>();
        this.settingsPane = this.GetComponentInChildren<SettingsUI>();
        this.bestTimesPane = this.GetComponentInChildren<BestTimesUI>();
        this.usernamePane = this.GetComponentInChildren<NoUsernameUI>();
        // Include inactive objects so the pane is still found once Start() has hidden it (and on
        // any later reload where it was saved hidden) - the default search skips inactive objects.
        this.customDroneImportPane = this.GetComponentInChildren<ImportPageUI>(true);

        if (LevelInfo.WinableLevels.Count != SavedDataManager.Data.BestTimes.Length)
        {
            Debug.LogError("Best times do not align with current levels. Clearing best time data.");
            SavedDataManager.Data.ClearBestTimes();
            SavedDataManager.Save();
        }
    }

    private void Start()
    {
        if (this.versionText != null)
        {
            this.versionText.text = $"Release v{Application.version}";
        }

        // Hide panes
        this.controllsPane.gameObject.SetActive(false);
        this.settingsPane.gameObject.SetActive(false);
        this.bestTimesPane.gameObject.SetActive(false);
        this.usernamePane.gameObject.SetActive(false);

        if (this.customDroneImportPane != null)
        {
            this.customDroneImportPane.gameObject.SetActive(false);
        }

        this.numDrones.SetActive(false);

        // Populate level collection dropdown
        Dropdown collectionSelect = this.dropdowns[(int)Dropdowns.CollectionSelect];
        collectionSelect.ClearOptions();
        List<string> collectionDisplayNames = new List<string>(LevelCollection.LevelCollections.Length);
        foreach (LevelCollection levelCollection in LevelCollection.LevelCollections)
        {
            collectionDisplayNames.Add(levelCollection.DisplayName);
        }
        collectionSelect.AddOptions(collectionDisplayNames);
        collectionSelect.value = MainMenu.prevCollectionIndex;

        // Begin with the previous level selection
        this.HandleLevelCollectionDropdownChange(MainMenu.prevLevelIndex, LevelManager.LevelManagerMode, LevelManager.NumPlayers);

        // An automated run (-uavsim-level) goes straight to its level, once per process
        if (LaunchOptions.TryTakeLevelRequest(out LevelInfo requested))
        {
            MainMenu.LoadLevel(requested, LaunchOptions.Current.Mode);
        }
    }

    /// <summary>
    /// The build index of the scene to load for a level in a mode.
    /// </summary>
    private static int GetBuildIndex(LevelInfo level, LevelManagerMode mode)
    {
        // If the level has random maps, choose one of them for autograder or race mode. Otherwise, or in Exploration, use the default scene
        if (level.HasRandomMaps && mode != LevelManagerMode.Exploration)
        {
            return level.RandomSceneBuildIndices[UnityEngine.Random.Range(0, level.RandomSceneBuildIndices.Length)];
        }
        return mode == LevelManagerMode.Autograder ? level.AutograderBuildIndex : level.BuildIndex;
    }

    private void Update()
    {
        if (Input.GetKeyDown(MainMenu.KonamiCodes[this.konamiCodeIndex]))
        {
            this.konamiCodeIndex++;
            if (this.konamiCodeIndex == MainMenu.KonamiCodes.Length)
            {
                print("Cheat mode activated");
                Settings.CheatMode = true;
                this.konamiCodeIndex = 0;
            }
        }
        else if (Input.anyKeyDown)
        {
            this.konamiCodeIndex = 0;
        }
    }
}
