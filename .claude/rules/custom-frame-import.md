---
paths:
  - "UAVSim/Assets/Scripts/Drone/CustomFrameLoader.cs"
  - "UAVSim/Assets/Scripts/Drone/StlMeshLoader.cs"
  - "UAVSim/Assets/Scripts/Drone/MotorQuadrants.cs"
  - "UAVSim/Assets/Scripts/Drone/PropellerSpin.cs"
  - "UAVSim/Assets/Scripts/Drone/FrameStabilityEstimate.cs"
  - "UAVSim/Assets/Scripts/UI/ImportPageUI.cs"
  - "UAVSim/Assets/MassService~/mass-properties/*.py"
---

# Custom frame import

## Flow

1. **Build Drone** (`ImportPageUI.OnBuildDroneClicked`) validates, clears the statics and the cache, then calls `CustomFrameLoader.TryRequestMassProperties` on a background thread, along with the STL parse for `FrameStabilityEstimate`.
2. On success the main thread writes `SelectedSTLPath`, `SelectedDensity` and `SelectedNodes`, and stores the result with `StoreBuildResult`. The `BuildKey` covers path, density, every node, and the STL's length and last-write time. On failure it shows the reason and writes no statics.
3. **Begin** (`MainMenu.BeginSimulation`) loads the flight scene. If a build is still computing, the statics are empty and the default drone flies.
4. `CustomFrameLoader.Awake()` (`[DefaultExecutionOrder(-100)]`) checks the layout with `MotorQuadrants.TryValidateMotorLayout`, then uses the cached result if its key still matches. Otherwise it makes a live request, which blocks the scene while it waits.
5. Then: `StlMeshLoader.TryLoadStl` → total mass (mesh volume × density + node masses; the reply carries no mass) → `ReplaceDefaultVisual` → `Flight.ApplyCustomMassProperties` → `RepositionPropellers`.

To start an import from code or a test, set the statics and load the flight scene. `CustomFrameLoader` has no entry-point method that starts an import or loads a scene. `TryRequestMassProperties` only sends the request; it runs on worker threads, so keep it free of Unity object access and logging.

Every failure logs `[CustomFrameLoader] <reason> Using the default drone.` Do the fallible work before changing the drone, so a failure never leaves it half-converted.

## Wire protocol (locked)

UDP to `127.0.0.1:5070`, little-endian. Receive timeouts: `BuildTimeoutMilliseconds` 120 s for Build Drone, `TimeoutMilliseconds` 30 s for the blocking request in `Awake()`.

Request:

| Offset | Type | Value |
|---|---|---|
| 0 | `byte` | header 40 |
| 1 | `float32` | density (kg/m³) |
| 5 | `uint32` | path length in bytes |
| 9 | `byte[]` | STL path, UTF-8 |
| 9+len | `uint32` | node count |
| … | node[] | 17 bytes each: `byte` type, `float32` x, y, z, massKg |

Node types: `Motor = 0`, `Battery = 1`, `FlightController = 2`, `OffboardComputer = 3`.

Success reply, exactly 45 bytes:

| Offset | Type | Field |
|---|---|---|
| 0 | `byte` | header 41 |
| 1, 5, 9 | `float32` | centre of mass x, y, z |
| 13, 17, 21 | `float32` | principal moments |
| 25, 29, 33, 37 | `float32` | inertia rotation quaternion x, y, z, w |
| 41 | `float32` | arm length |

The client rejects the reply unless all values are finite, the quaternion is non-zero, and the moments and arm length are positive.

Error reply: `byte` 255, `uint32` message length at 1, UTF-8 message from 5. Any packet whose first byte is not 40 gets an error reply, so a one-byte datagram works as a liveness probe.

## Coordinates

- `SelectedNodes[].position` stays in CAD Z-up metres, stored verbatim as typed. Conversion happens on the way back in.
- The loaded mesh ends in Unity Y-up metres. `StlMeshLoader.AddTriangle` is the single funnel for ASCII and binary parsing; it applies mm → m and the axis swap once.
- CAD → Unity is `(x, y, z) → (x, z, y)`. It keeps the geometry upright and unmirrored, but as a coordinate map it is a reflection (determinant −1), so:
  - `AddTriangle` also swaps the 2nd and 3rd vertex to keep faces wound outward. Removing either swap without the other inverts the faces.
  - Rotations are converted, never pre-multiplied: `ConvertZUpToYUpRotation(q)` = `(−x, −z, −y, w)`.
  - The service's principal-axis rotation goes through `ConvertZUpToYUpPrincipalAxes`, which adds a quarter turn about X so that the moments can keep the service's order.
- A symmetric test cube hides orientation mistakes. Use an asymmetric frame to check them.

## Motor corners

- `MotorQuadrants.ClassifyUnity` holds the only copy of the corner rule. `Classify` converts from CAD and calls it; the panel, the loader and `PropellerSpin` all use it.
- In CAD terms, front is `y >= 0` and left is `x < 0`, so a motor on the origin is front-right. Z is ignored.
- The split planes pass through the **CAD file's origin**, not the centre of mass or the bounds centre. A model exported with its origin at a corner puts all four motors in one quadrant and is rejected.
- `Flight` motor index order is FR 0, FL 1, BL 2, BR 3. Get it from `MotorQuadrants.MotorIndex`; never cast a `Quadrant` to an index.

## Visual scale

Custom frames are drawn at the default drone's visual scale (4.5x, read at runtime as `CustomFrameLoader.VisualScale`), while physics stays real size.

- The mesh and propeller positions are drawn scaled. `Flight` divides the scale back out for motor positions, allocation, authority and drag.
- The convex ground-contact collider is deliberately at visual scale, like the stock box collider, so contact matches what is drawn.
- `CustomFrameBounds` is unscaled; `CustomFrameVisualBounds` is as drawn and is what the zoom fit uses.

## Ruled out: don't re-chase

The visual spin seen on the mock drone is still unexplained. Two causes were ruled out: an Animator or animation clip, and `AddForceAtPosition` using local instead of world space.
