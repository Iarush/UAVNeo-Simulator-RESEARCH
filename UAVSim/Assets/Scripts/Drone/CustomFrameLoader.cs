using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

/// <summary>
/// Requests calculated mass properties for a user-selected STL and replaces the default
/// drone visual when the request and mesh load both succeed.
/// </summary>
[DefaultExecutionOrder(-100)]
public class CustomFrameLoader : MonoBehaviour
{
    public enum NodeType : byte
    {
        Motor = 0,
        Battery = 1,
        FlightController = 2,
        OffboardComputer = 3
    }

    [Serializable]
    public struct NodeData
    {
        public NodeType type;
        public Vector3 position;
        public float massKg;
    }

    /// <summary>Set by the custom-frame UI before the drone prefab is instantiated.</summary>
    public static string SelectedSTLPath = "";

    /// <summary>Material density sent to the mass-properties service.</summary>
    public static float SelectedDensity = 1000f;

    /// <summary>Mass nodes sent to the mass-properties service.</summary>
    public static readonly List<NodeData> SelectedNodes = new List<NodeData>();

    /// <summary>
    /// Local-space bounds of the most recently loaded custom STL mesh (identity-transform child
    /// of the drone root, so this is also drone-relative). Null until a custom frame has actually
    /// replaced the default visual. Read by DroneCameraZoom to auto-fit the chase camera.
    /// </summary>
    public Bounds? CustomFrameBounds { get; private set; }

    /// <summary>
    /// Visual-only scale applied to a custom frame (its mesh and its propeller positions), read from
    /// the default drone's visual so imported frames are drawn at the same scale as the stock one
    /// (DronePlayer.prefab scales the uav-neo model 4.5x; the real drone is about 0.32 m across, and
    /// physics uses real size). 1 until a custom frame has loaded. Physics (mass, COM, inertia, motor
    /// positions, drag) stays at real size: Flight divides this out of the propeller positions and the
    /// mesh bounds. The convex collider is NOT divided out: it follows the visual, like the stock
    /// drone's prefab box colliders, so ground contact matches what is drawn.
    /// </summary>
    public float VisualScale { get; private set; } = 1f;

    /// <summary>Drone-relative bounds of the custom frame as drawn (mesh bounds x <see cref="VisualScale"/>). Null until one has loaded.</summary>
    public Bounds? CustomFrameVisualBounds =>
        CustomFrameBounds.HasValue ? new Bounds(CustomFrameBounds.Value.center * VisualScale, CustomFrameBounds.Value.size * VisualScale) : (Bounds?)null;

    [Header("Custom frame visual (assign in the prefab)")]
    [SerializeField]
    [Tooltip("Dedicated child that exists only to host the imported STL mesh. Needs a MeshFilter " +
             "and a MeshRenderer with a material. Keep it a direct child of the drone root with an " +
             "identity transform - the STL arrives in metres, Unity Y-up, drone-root relative.")]
    private MeshFilter customFrameVisual;

    [SerializeField]
    [Tooltip("Default body roots deactivated when a custom frame loads. Must NOT contain " +
             "Propeller_0-3, which stay active so the propellers remain visible and keep spinning.")]
    private GameObject[] defaultBodyObjects;

    /// <summary>Mass properties returned by the service, already converted to Unity Y-up.</summary>
    public struct MassPropertiesResult
    {
        public Vector3 com;
        public Vector3 moments;
        public Quaternion rotation;
        public float armLength;
    }

    /// <summary>
    /// Identifies one Build Drone request: the inputs sent to the service plus the STL's size and
    /// last write time, so an edited or replaced file never matches an older result.
    /// </summary>
    public sealed class BuildKey
    {
        public readonly string path;
        public readonly float density;
        public readonly NodeData[] nodes;
        public readonly long fileLength;
        public readonly DateTime lastWriteUtc;

        private BuildKey(string path, float density, NodeData[] nodes, long fileLength, DateTime lastWriteUtc)
        {
            this.path = path;
            this.density = density;
            this.nodes = nodes;
            this.fileLength = fileLength;
            this.lastWriteUtc = lastWriteUtc;
        }

        /// <summary>Thread-safe (file metadata only). False if the file cannot be read.</summary>
        public static bool TryCreate(string path, float density, IReadOnlyList<NodeData> nodes, out BuildKey key)
        {
            key = null;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                    return false;
                var copy = new NodeData[nodes.Count];
                for (int i = 0; i < copy.Length; i++)
                    copy[i] = nodes[i];
                key = new BuildKey(path, density, copy, info.Length, info.LastWriteTimeUtc);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public bool Matches(BuildKey other)
        {
            if (other == null || other.path != path || other.density != density ||
                other.fileLength != fileLength || other.lastWriteUtc != lastWriteUtc ||
                other.nodes.Length != nodes.Length)
                return false;
            for (int i = 0; i < nodes.Length; i++)
            {
                NodeData a = nodes[i], b = other.nodes[i];
                if (a.type != b.type || a.massKg != b.massKg ||
                    a.position.x != b.position.x || a.position.y != b.position.y || a.position.z != b.position.z)
                    return false;
            }
            return true;
        }
    }

    private const byte RequestHeader = 40;
    private const byte ResponseHeader = 41;
    private const int ResponseLength = 45;
    private const int ServicePort = 5070;

    /// <summary>
    /// Timeout for the live request in Awake(). Awake() runs on the main thread, so the whole scene
    /// freezes while it waits. It is only reached when no result from Build Drone is cached for the
    /// current statics (for example Begin pressed while the build was still computing is NOT this
    /// case: then the statics are empty and the default drone flies).
    /// </summary>
    public const int TimeoutMilliseconds = 30000;

    /// <summary>Timeout for the background request started by Build Drone (does not block the UI).</summary>
    public const int BuildTimeoutMilliseconds = 120000;

    private static readonly object CacheGate = new object();
    private static BuildKey cachedKey;
    private static MassPropertiesResult cachedResult;

    private static int requestsInFlight;

    /// <summary>
    /// True while any TryRequestMassProperties call is waiting for the service. The service is
    /// single-threaded, so MassServiceLauncher's short probe gets no reply then; it reads this to
    /// report "busy" rather than "failed".
    /// </summary>
    public static bool RequestInFlight => Interlocked.CompareExchange(ref requestsInFlight, 0, 0) > 0;

    /// <summary>Stores the result of a successful Build Drone request (main thread).</summary>
    public static void StoreBuildResult(BuildKey key, MassPropertiesResult result)
    {
        lock (CacheGate)
        {
            cachedKey = key;
            cachedResult = result;
        }
    }

    /// <summary>Forgets any Build Drone result, so it can never fly with other statics.</summary>
    public static void ClearBuildCache()
    {
        lock (CacheGate)
        {
            cachedKey = null;
            cachedResult = default;
        }
    }

    /// <summary>
    /// The Build Drone result, if its key matches the current statics and the STL on disk is
    /// unchanged since it was computed.
    /// </summary>
    private static bool TryGetCachedResult(out MassPropertiesResult result)
    {
        result = default;
        BuildKey stored;
        lock (CacheGate)
        {
            stored = cachedKey;
            result = cachedResult;
        }
        return stored != null &&
               BuildKey.TryCreate(SelectedSTLPath, SelectedDensity, SelectedNodes, out BuildKey current) &&
               stored.Matches(current);
    }

    private void Awake()
    {
        if (string.IsNullOrWhiteSpace(SelectedSTLPath))
            return;

        if (!File.Exists(SelectedSTLPath))
        {
            Debug.LogError($"[CustomFrameLoader] Selected STL file does not exist: {SelectedSTLPath}. Using the default drone.");
            return;
        }

        // Checked before any socket traffic, and shared with the node placement UI so the two can
        // never disagree. This also guarantees RepositionPropellers below cannot hit its own
        // failure paths, which fail soft after the mesh and mass properties are already applied.
        if (!MotorQuadrants.TryValidateMotorLayout(SelectedNodes, out string layoutError))
        {
            Debug.LogError($"[CustomFrameLoader] {layoutError} The import pipeline currently " +
                           "supports quadcopters only - hexacopters and octocopters are not " +
                           "supported. Using the default drone.");
            return;
        }

        MassPropertiesResult mass;
        if (TryGetCachedResult(out mass))
        {
            Debug.Log("[CustomFrameLoader] Using mass properties computed at Build Drone.");
        }
        else if (!TryRequestMassProperties(SelectedSTLPath, SelectedDensity, SelectedNodes,
                                           TimeoutMilliseconds, out mass, out string requestError))
        {
            Debug.LogError($"[CustomFrameLoader] {requestError} Using the default drone.");
            return;
        }
        Vector3 com = mass.com, moments = mass.moments;
        Quaternion rotation = mass.rotation;
        float armLength = mass.armLength;
        Debug.Log($"[CustomFrameLoader] Mass properties: com={com:F4} moments=({moments.x:F6},{moments.y:F6},{moments.z:F6}) rotation={rotation} armLength={armLength:F4}");

        if (!StlMeshLoader.TryLoadStl(SelectedSTLPath, out Mesh mesh))
            return;

        Flight flight = GetComponent<Flight>();
        if (flight == null)
        {
            Debug.LogError("[CustomFrameLoader] Flight component is missing. Using the default drone.");
            Destroy(mesh);
            return;
        }

        // The service response carries no mass (locked protocol), so total mass is mesh volume
        // x density + node masses, from the same mesh and nodes the service was given.
        float totalMass = SignedVolume(mesh) * SelectedDensity;
        foreach (NodeData node in SelectedNodes)
            totalMass += node.massKg;
        if (!IsFinite(totalMass) || totalMass <= 0f)
        {
            Debug.LogError($"[CustomFrameLoader] Computed total mass {totalMass} kg is invalid. Using the default drone.");
            Destroy(mesh);
            return;
        }
        Debug.Log($"[CustomFrameLoader] Total mass: {totalMass:F5} kg");

        // Do all fallible work first so a failure never partially changes the drone.
        ReplaceDefaultVisual(mesh);
        // ReplaceDefaultVisual destroys mesh on failure (e.g. customFrameVisual unassigned), so
        // only record bounds once we can see it actually landed on the visual.
        if (customFrameVisual != null && customFrameVisual.sharedMesh == mesh)
        {
            this.CustomFrameBounds = mesh.bounds;
            this.VisualScale = ReadDefaultVisualScale();
            customFrameVisual.transform.localScale = Vector3.one * this.VisualScale;
            Debug.Log($"[CustomFrameLoader] Visual scale {this.VisualScale:F3}x (same as the default drone; physics stays real size). Mesh bounds {mesh.bounds.size:F4} m -> drawn {this.CustomFrameVisualBounds.Value.size:F4} m.");
        }
        flight.ApplyCustomMassProperties(com, moments, rotation, armLength, totalMass);
        RepositionPropellers();
    }

    /// <summary>
    /// Moves the propeller visuals to match the motor nodes supplied for this custom frame,
    /// matching each Motor node to a corner with MotorQuadrants.ClassifyUnity (the same rule
    /// PropellerSpin and the panel validation use: +Z front, -X left).
    /// </summary>
    private void RepositionPropellers()
    {
        Vector3? fl = null, fr = null, bl = null, br = null;
        foreach (NodeData node in SelectedNodes)
        {
            if (node.type != NodeType.Motor)
                continue;

            // Node positions are defined in the same Z-up frame as the STL/mass-properties
            // service, so they need the same axis conversion as the mesh/com (they're already
            // meter-scale, not millimeters, so no MillimetersToMeters scale here).
            Vector3 position = StlMeshLoader.ConvertZUpToYUp(node.position);

            bool alreadyAssigned;
            switch (MotorQuadrants.ClassifyUnity(position))
            {
                case MotorQuadrants.Quadrant.FrontLeft: alreadyAssigned = fl.HasValue; fl = position; break;
                case MotorQuadrants.Quadrant.FrontRight: alreadyAssigned = fr.HasValue; fr = position; break;
                case MotorQuadrants.Quadrant.BackLeft: alreadyAssigned = bl.HasValue; bl = position; break;
                default: alreadyAssigned = br.HasValue; br = position; break;
            }

            if (alreadyAssigned)
            {
                Debug.LogError("[CustomFrameLoader] More than one motor node maps to the same propeller corner. Propeller positions were not overridden.");
                return;
            }
        }

        if (!fl.HasValue || !fr.HasValue || !bl.HasValue || !br.HasValue)
        {
            Debug.LogError($"[CustomFrameLoader] Expected exactly one motor node in each of the FL/FR/BL/BR quadrants (found FL={fl.HasValue}, FR={fr.HasValue}, BL={bl.HasValue}, BR={br.HasValue}). Propeller positions were not overridden.");
            return;
        }

        // Flight's motor mixing assumes a symmetric ideal X-quad (single armLength for all
        // 4 motors) - log actual positions so we can check how far this frame is from that.
        // These are the real-size positions; the propellers are drawn at VisualScale times these.
        Debug.Log($"[CustomFrameLoader] Motor positions (Unity-local, post-conversion): FL={fl.Value:F4} FR={fr.Value:F4} BL={bl.Value:F4} BR={br.Value:F4}");

        PropellerSpin propellerSpin = GetComponent<PropellerSpin>();
        if (propellerSpin == null)
        {
            Debug.LogError("[CustomFrameLoader] PropellerSpin component is missing. Propeller positions were not overridden.");
            return;
        }

        float s = this.VisualScale;
        propellerSpin.SetPropellerPositions(new[] { fl.Value * s, fr.Value * s, bl.Value * s, br.Value * s });
    }

    /// <summary>
    /// The scale the default drone's visual is drawn at: the lossy scale of the transform the stock
    /// propellers hang from (the prefab's 4.5x DroneModel). Read here so there is no second 4.5.
    /// Returns 1 with a warning if it cannot be found or is not uniform.
    /// </summary>
    private float ReadDefaultVisualScale()
    {
        foreach (Transform t in GetComponentsInChildren<Transform>(true))
        {
            if (!t.name.StartsWith("Propeller_") || t.parent == null)
                continue;
            Vector3 s = t.parent.lossyScale;
            float mean = (s.x + s.y + s.z) / 3f;
            if (IsFinite(mean) && mean > 0f && Mathf.Abs(s.x - mean) < 1e-3f * mean && Mathf.Abs(s.y - mean) < 1e-3f * mean && Mathf.Abs(s.z - mean) < 1e-3f * mean)
                return mean;
            break;
        }
        Debug.LogWarning("[CustomFrameLoader] Could not read the default visual's uniform scale; drawing the custom frame at 1x.");
        return 1f;
    }

    /// <summary>
    /// The one implementation of the locked wire protocol: sends the request for path, density
    /// and nodes to 127.0.0.1:5070 and validates the reply. Thread-safe: it touches no Unity
    /// object and does not log, so Build Drone can call it from a worker thread. On failure,
    /// error is the reason without the "[CustomFrameLoader]" prefix or the fallback sentence.
    /// </summary>
    public static bool TryRequestMassProperties(string path, float density, IReadOnlyList<NodeData> nodes,
                                                int timeoutMilliseconds, out MassPropertiesResult result, out string error)
    {
        result = default;
        error = null;
        Interlocked.Increment(ref requestsInFlight);
        try
        {
            byte[] request = BuildRequest(path, density, nodes);
            IPEndPoint server = new IPEndPoint(IPAddress.Loopback, ServicePort);
            using (UdpClient client = new UdpClient())
            {
                client.Client.ReceiveTimeout = timeoutMilliseconds;
                client.Send(request, request.Length, server);
                IPEndPoint responseEndpoint = server;
                byte[] response = client.Receive(ref responseEndpoint);

                if (response == null || response.Length == 0)
                {
                    error = $"Invalid mass-properties response length (expected {ResponseLength}, received {response?.Length ?? 0}).";
                    return false;
                }

                if (response[0] == byte.MaxValue)
                {
                    if (response.Length < 5)
                    {
                        error = "Malformed error response from the mass-properties service.";
                        return false;
                    }

                    uint messageLength = BitConverter.ToUInt32(response, 1);
                    if (messageLength > response.Length - 5)
                    {
                        error = "Malformed error response from the mass-properties service.";
                        return false;
                    }

                    string message = Encoding.UTF8.GetString(response, 5, (int)messageLength).Trim();
                    if (message.Length == 0)
                        message = "(no message)";
                    char last = message[message.Length - 1];
                    if (last != '.' && last != '!' && last != '?')
                        message += ".";
                    error = $"Mass-properties service error: {message}";
                    return false;
                }

                if (response[0] != ResponseHeader)
                {
                    error = $"Unexpected mass-properties response header {response[0]} (expected {ResponseHeader}).";
                    return false;
                }
                if (response.Length != ResponseLength)
                {
                    error = $"Invalid mass-properties response length (expected {ResponseLength}, received {response.Length}).";
                    return false;
                }

                // Same Z-up frame as the STL mesh, so it needs the same axis conversion.
                // Unlike the raw mesh vertices, the service already returns this in meters
                // (confirmed from logged output: moments/armLength are already sane SI-unit
                // magnitudes with no scaling applied), so no MillimetersToMeters here.
                Vector3 com = StlMeshLoader.ConvertZUpToYUp(new Vector3(ReadFloat(response, 1), ReadFloat(response, 5), ReadFloat(response, 9)));
                Vector3 moments = new Vector3(ReadFloat(response, 13), ReadFloat(response, 17), ReadFloat(response, 21));
                // Same Z-up frame as com/mesh, so it needs the same axis conversion. The conversion
                // is a reflection, so the rotation is converted, not pre-multiplied; the moments
                // keep the service's order.
                Quaternion rawRotation = new Quaternion(ReadFloat(response, 25), ReadFloat(response, 29), ReadFloat(response, 33), ReadFloat(response, 37));
                Quaternion rotation = StlMeshLoader.ConvertZUpToYUpPrincipalAxes(rawRotation);
                float armLength = ReadFloat(response, 41);
                // armLength needs its own IsFinite check: com/moments/rotation get one via
                // IsValid, but every comparison with NaN is false, so a NaN armLength would slip
                // straight through "armLength <= 0f" and reach Flight.armEffective.
                if (!IsValid(com) || !IsValid(moments) || !IsValid(rotation) ||
                    moments.x <= 0f || moments.y <= 0f || moments.z <= 0f ||
                    !IsFinite(armLength) || armLength <= 0f)
                {
                    error = $"Mass-properties response contains invalid values (com={com:F4} moments=({moments.x:F6},{moments.y:F6},{moments.z:F6}) rotation={rotation} armLength={armLength:F4}).";
                    return false;
                }

                result = new MassPropertiesResult { com = com, moments = moments, rotation = rotation, armLength = armLength };
                return true;
            }
        }
        catch (SocketException e)
        {
            error = e.SocketErrorCode == SocketError.TimedOut
                ? $"No response received from the mass-properties service within {timeoutMilliseconds / 1000} seconds."
                : $"Socket error while contacting the mass-properties service: {e}";
        }
        catch (Exception e)
        {
            error = $"Could not request mass properties: {e}.";
        }
        finally
        {
            Interlocked.Decrement(ref requestsInFlight);
        }
        return false;
    }

    private static byte[] BuildRequest(string path, float density, IReadOnlyList<NodeData> nodes)
    {
        byte[] pathBytes = Encoding.UTF8.GetBytes(path);
        using (MemoryStream stream = new MemoryStream(1 + 4 + 4 + pathBytes.Length + 4 + nodes.Count * 17))
        using (BinaryWriter writer = new BinaryWriter(stream, Encoding.UTF8))
        {
            writer.Write(RequestHeader);
            writer.Write(density);
            writer.Write((uint)pathBytes.Length);
            writer.Write(pathBytes);
            writer.Write((uint)nodes.Count);
            foreach (NodeData node in nodes)
            {
                writer.Write((byte)node.type);
                writer.Write(node.position.x);
                writer.Write(node.position.y);
                writer.Write(node.position.z);
                writer.Write(node.massKg);
            }
            return stream.ToArray();
        }
    }

    private static float ReadFloat(byte[] data, int offset)
    {
        return BitConverter.ToSingle(data, offset);
    }

    private static bool IsValid(Vector3 value)
    {
        return IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);
    }

    private static bool IsValid(Quaternion value)
    {
        float sqrMagnitude = value.x * value.x + value.y * value.y + value.z * value.z + value.w * value.w;
        return IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z) && IsFinite(value.w) && sqrMagnitude > 0f;
    }

    private static bool IsFinite(float value)
    {
        return !float.IsNaN(value) && !float.IsInfinity(value);
    }

    /// <summary>Enclosed volume (m^3) of a closed mesh, summed over origin-based tetrahedra.</summary>
    private static float SignedVolume(Mesh mesh)
    {
        Vector3[] v = mesh.vertices;
        int[] t = mesh.triangles;
        double sum = 0.0;
        for (int i = 0; i < t.Length; i += 3)
            sum += Vector3.Dot(v[t[i]], Vector3.Cross(v[t[i + 1]], v[t[i + 2]]));
        return (float)(sum / 6.0);
    }

    private void ReplaceDefaultVisual(Mesh mesh)
    {
        // The custom mesh goes onto a dedicated child assigned in the prefab, never onto a node
        // of the imported FBX. Selecting a target by name previously tested only the candidate's
        // OWN GameObject name, so a mesh node parented under Propeller_* was not excluded and the
        // frame could land on a transform PropellerSpin rotates.
        if (customFrameVisual == null)
        {
            Debug.LogError("[CustomFrameLoader] customFrameVisual is not assigned on this prefab. Using the default drone.", this);
            Destroy(mesh);
            return;
        }

        MeshRenderer renderer = customFrameVisual.GetComponent<MeshRenderer>();
        if (renderer == null)
        {
            Debug.LogError("[CustomFrameLoader] customFrameVisual has no MeshRenderer on the same GameObject. Using the default drone.", this);
            Destroy(mesh);
            return;
        }

        customFrameVisual.sharedMesh = mesh;
        customFrameVisual.gameObject.SetActive(true);
        renderer.enabled = true;

        if (defaultBodyObjects == null || defaultBodyObjects.Length == 0)
        {
            Debug.LogWarning("[CustomFrameLoader] defaultBodyObjects is empty, so the default body will render on top of the custom frame.", this);
            return;
        }

        // Only the default body is hidden. Propeller_0-3 must stay active so they remain visible
        // and keep spinning, so they must not live under any of these roots.
        foreach (GameObject bodyObject in defaultBodyObjects)
        {
            if (bodyObject == null)
                continue;

            foreach (Transform descendant in bodyObject.GetComponentsInChildren<Transform>(true))
            {
                if (descendant.name.StartsWith("Propeller_"))
                {
                    Debug.LogWarning($"[CustomFrameLoader] '{descendant.name}' is inside default body root " +
                                     $"'{bodyObject.name}', so hiding that root also hides the propeller. " +
                                     "Reassign defaultBodyObjects to roots that exclude the propellers.", descendant);
                }
            }

            bodyObject.SetActive(false);
        }
    }
}
