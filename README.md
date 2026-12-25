# UAVSim, prebuilt Windows player

This branch holds the prebuilt Windows player of UAVSim (`UAVSim_Windows_v1.1.0/UAVSim.exe`). It includes its own bundled Python for the custom drone frame import, so there is nothing to install.

- Built 2026-12-25 at commit `e0eb96d` (PR #2 into `main`). DroneWorld lighting was re-baked by Unity during this build.
- Windows only.
- `UAVSim_Data/sharedassets4.assets.resS` is over 100 MB, over GitHub's 100 MB file limit, so it is stored with Git LFS. Install Git LFS (`git lfs install`) before you clone, or that file will be a small pointer text file and the player will not run.

To run: clone this branch and start `UAVSim_Windows_v1.1.0/UAVSim.exe`.
