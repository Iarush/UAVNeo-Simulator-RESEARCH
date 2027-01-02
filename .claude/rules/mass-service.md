---
paths:
  - "UAVSim/Assets/MassService~/mass-properties/*.py"
  - "UAVSim/Assets/Scripts/Drone/MassServiceLauncher.cs"
  - "UAVSim/Assets/Scripts/Editor/MassServiceBuildStep.cs"
  - "tools/build-mass-service.ps1"
  - "tools/mass-service-requirements.txt"
---

# Python mass service

The student never starts Python by hand. Opening the import panel launches the service from a Python 3.13 shipped with the build, because student machines have only a WSL Python 3.9 and the `masscompose` package on PyPI needs 3.13 or later. Windows only: python.org publishes the embeddable package only for Windows.

Rejected alternatives: launching through `wsl.exe` (venv discovery, orphaned processes), a student-installed Windows Python (an extra manual step), and a PyInstaller exe (one build per OS, antivirus false positives). Porting the maths to C# remains the long-term option.

## Files

```
UAVSim/Assets/MassService~/      the ~ keeps the Unity importer out
  python/                        embeddable CPython + site-packages; build output, git-ignored, never committed
  mass-properties/               udp_listener.py (server), mass_composer.py (adapter); committed
```

- In a player the folder is `<Name>_Data/StreamingAssets/MassService/`, copied there by `MassServiceBuildStep`. `MassServiceLauncher.ResolveServiceRoot()` picks the right one.
- `masscompose` is a PyPI dependency like `numpy` and `trimesh`. Don't copy its source in. Versions are pinned in `tools/mass-service-requirements.txt`.
- These scripts are the copies Unity runs. The MassCompose originals differ, and an older copy in `uav-neo-installer` is superseded.

## Building the bundle

```
powershell -ExecutionPolicy Bypass -File tools\build-mass-service.ps1 -BuildPython <any python.exe with pip> [-Clean]
```

Pass `-BuildPython`: the default path no longer exists. That interpreter only runs pip. The script ends with a cube smoke test.

The script's `python313._pth` must list `..\mass-properties`. With a `._pth` file present Python doesn't add the script's own folder to `sys.path`, so without that line `import udp_listener` fails.

## Launcher

- `EnsureRunning()` is idempotent and runs from `ImportPageUI.OnEnable()`, which fires on every reopen. Default-drone students never pay for the service.
- It probes port 5070 with one byte that is not 40; any reply means the service is already running. Otherwise it starts `python.exe -u udp_listener.py --parent-pid <Unity pid>` and polls for up to about 10 s. Interpreter start takes about a second, so it launches when the panel opens, not in `Awake()`.
- The probe, spawn and wait run on a background thread. `ImportPageUI.Update()` polls `MassServiceLauncher.Current`.
- The service is single-threaded, so it can't answer a probe during a request. `CustomFrameLoader.RequestInFlight` lets the launcher report "busy" instead of "failed".
- On `Application.quitting` it kills only the process it started. If Unity crashes, the `--parent-pid` watch ends the service.
- The log is `mass-service.log` in `Application.persistentDataPath`.

## Service behaviour to preserve

- Binds `127.0.0.1` only.
- The parent watch uses `OpenProcess` + `WaitForSingleObject`. Don't use `os.kill(pid, 0)`: on Windows it sends CTRL_C_EVENT. Only "process gone" ends the service; if access is refused, it warns and keeps running.
- The path must be a local, existing `.stl`. UNC and device paths are refused, because opening one makes Windows authenticate to that server.
- Files are limited to 100 MiB and `MAX_TRIANGLES` (2,000,000), counted before the mesh loads. The limit was set so that the worst measured time × 3 stays under the 120 s client timeout; re-measure before raising either.
- Error replies are never empty and are capped at 1024 UTF-8 bytes. Socket `OSError`s are logged and the server keeps running.
- Unknown node types, and requests whose length doesn't match the node count, get a 255 error.

## Checking the maths

`tools/test-data/cube100.stl` (100 mm cube) at 1000 kg/m³, four 0.05 kg motors at CAD (±0.15, ±0.15, 0) and a 0.5 kg battery, checked against hand arithmetic:

| Battery | Mass | COM | Principal moments |
|---|---|---|---|
| at the origin | 1.7 kg | 0 | 0.006167 / 0.006167 / 0.010667 |
| at (0.1, 0, 0) | 1.7 kg | x = 0.02941 | 0.006167 / 0.009696 / 0.014196 |

Arm length is 0.2121 m in the first case.
