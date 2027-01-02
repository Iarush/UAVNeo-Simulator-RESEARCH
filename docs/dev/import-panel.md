---
paths:
  - "UAVSim/Assets/Scripts/UI/ImportPageUI.cs"
  - "UAVSim/Assets/Scripts/UI/NodePlacementUI.cs"
  - "UAVSim/Assets/Scripts/UI/MainMenu.cs"
  - "UAVSim/Assets/Scripts/UI/CustomDroneBuilderUI.cs"
  - "UAVSim/Assets/Scripts/UI/DronePreviewOrbit.cs"
  - "UAVSim/Assets/Scripts/Drone/DronePresetStore.cs"
---

# Import panel and presets

`CustomDroneImportPanel` in `Main.unity` is one hand-built panel. `ImportPageUI` owns the STL path, density, preset row, Build Drone and status text; `NodePlacementUI`, on the same GameObject, owns the node table. The panel never starts the simulation: Build Drone stores the import, **Back** calls `ImportPageUI.Close`, and the menu's **Begin** flies it.

`CustomDroneBuilderUI` and `DronePreviewOrbit` are orphaned. Don't copy their patterns: `OnConfirmClicked` converts with `ConvertYUpToZUp` and starts the sim. `NodePlacementUI.TryStoreNodes` is the pattern to follow: clear `SelectedNodes`, add each node's position verbatim, stop.

## Node table

- All 12 rows exist in the scene (`Node00`–`Node11`, under `All Nodes` in the `NodeScroll` scroll view). 6 show at start, and at least 4 always show (`MinShownRows`).
- **+ Add Row** shows the next hidden row. **- Remove Row** clears and hides the last one, so a re-added row is blank. Hidden rows are ignored.
- To raise the cap, duplicate rows in the Editor and keep the stripes alternating.
- The paste box resizes the table to the pasted line count and rejects more than 12.
- `Content` uses a `VerticalLayoutGroup` and `ContentSizeFitter`, so the scroll range needs no layout code. Each part has a fixed-height `LayoutElement`, except `All Nodes`, whose own layout group gives its height.

## Status text

`statusText` has two lines: the page's message and the mass-service state. Send every page message through `SetStatus`, so neither line overwrites the other. Node validation messages go to `Node Info Text`.

## Presets

A preset is a saved copy of one import: STL path, density and the filled node rows (4–12, CAD Z-up metres). It feeds the same panel fields as hand entry, so nothing downstream knows about presets.

- **Storage:** `DronePresetStore` writes one file, `Application.persistentDataPath/drone_presets.json`, through a `.tmp` and `File.Replace`, so a crash mid-write leaves the old file.
- **STL copies:** saving also copies the STL to `drone_preset_stls/<new id>/<file name>` beside the preset file, and records it in the preset's `stlCopy`. `stlPath` stays the file the student picked, so older app versions still read the file. Each save makes a new copy and deletes the replaced one only after the preset file is written, unless a build or a built drone still uses it (that copy is then left on disk). Saving a preset again from its own copy keeps that copy.
- **If the copy fails**, the preset is saved with only `stlPath`, and the reason is shown and logged.
- **Tests must set `DronePresetStore.DataDirectoryOverride`** to a temporary folder before saving a preset.
- **Bad data:** an unreadable file loads as an empty list, and the next save moves it aside as `drone_presets.json.unreadable-<timestamp>`. Entries that fail the structural checks are skipped with a warning.
- **Save** runs the same checks as Build Drone, so an invalid layout can't be saved. Names match case-insensitively after trimming; saving an existing name overwrites it.
- **Select** (`OnPresetSelected`) fills the rows first; if they don't fit, nothing changes. It writes only to the panel's fields, never the statics.
- **Two paths on the panel:** `selectedPath` is the file that is built (the stored copy, if there is one); `originalPath` is what the panel shows and what a preset records. Set both through `SetPath`.
- **Missing STL:** only when there is neither a copy nor the original (presets saved before copies existed are not changed on load). It is reported on selection, and Build Drone refuses it. The student can re-browse and resave.
- `OnEnable` reloads the file and rebuilds the dropdown with `ClearOptions` / `AddOptions`. It restores the path from `SelectedSTLPath` only when the panel has none, so an unbuilt path survives Back and reopen.
- **Known limit:** choosing the preset already shown does nothing, because `TMP_Dropdown` fires only on a change.
