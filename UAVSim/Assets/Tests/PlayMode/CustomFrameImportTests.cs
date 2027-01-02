using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;

namespace UAVSim.Tests.PlayMode
{
    /// <summary>
    /// Build Drone computes the mass properties in the background and caches them; Awake() uses the
    /// cache, or falls back to a live request when the statics no longer match it.
    ///
    /// Drives the real panel: Main.unity, MainMenu.ShowCustomDroneBuilder, the node rows filled
    /// through NodePlacementUI.TryShowNodes, ImportPageUI.OnBuildDroneClicked, then
    /// MainMenu.BeginSimulation. Uses the bundled service (MassServiceLauncher.EnsureRunning).
    /// Game code lives in Assembly-CSharp, which an asmdef cannot reference, so game types are
    /// reached by name. tools/test-data/cube100.stl is only read.
    /// </summary>
    [Category("Import")]
    public partial class CustomFrameImportTests
    {
        private const int ServicePort = 5070;
        private const string CacheLine = "[CustomFrameLoader] Using mass properties computed at Build Drone.";

        private static string CubeStl => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "tools", "test-data", "cube100.stl"));
        private static string ListenerPy => Path.Combine(Application.dataPath, "MassService~", "mass-properties", "udp_listener.py");

        // Battery 0.5 kg at the origin, four 0.05 kg motors at (+-0.15, +-0.15, 0) CAD Z-up metres.
        private static readonly (int type, Vector3 cad, float kg)[] CubeNodes =
        {
            (0, new Vector3(0.15f, 0.15f, 0f), 0.05f),
            (0, new Vector3(-0.15f, 0.15f, 0f), 0.05f),
            (0, new Vector3(-0.15f, -0.15f, 0f), 0.05f),
            (0, new Vector3(0.15f, -0.15f, 0f), 0.05f),
            (1, Vector3.zero, 0.5f),
        };

        private readonly List<string> logLines = new List<string>();
        private readonly List<string> errors = new List<string>();
        private string savedPath;
        private float savedDensity;
        private readonly List<object> savedNodes = new List<object>();
        private string tempDir;

        [SetUp]
        public void SetUp()
        {
            TuningIsolation.ToDefaults();
            Type loader = GameType("CustomFrameLoader");
            savedPath = (string)GetStatic(loader, "SelectedSTLPath") ?? "";
            savedDensity = (float)GetStatic(loader, "SelectedDensity");
            savedNodes.Clear();
            foreach (object n in (IList)GetStatic(loader, "SelectedNodes")) savedNodes.Add(n);
            logLines.Clear();
            errors.Clear();
            LogAssert.ignoreFailingMessages = true;
            Application.logMessageReceived += OnLog;
        }

        [TearDown]
        public void TearDown()
        {
            Application.logMessageReceived -= OnLog;
            Type loader = GameType("CustomFrameLoader");
            SetStatic(loader, "SelectedSTLPath", savedPath);
            SetStatic(loader, "SelectedDensity", savedDensity);
            IList nodes = (IList)GetStatic(loader, "SelectedNodes");
            nodes.Clear();
            foreach (object n in savedNodes) nodes.Add(n);
            loader.GetMethod("ClearBuildCache", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
            SetStatic(GameType("DronePresetStore"), "DataDirectoryOverride", null);
            if (tempDir != null && Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, true); } catch (IOException) { }
                tempDir = null;
            }
        }

        private void OnLog(string message, string stack, LogType type)
        {
            logLines.Add(message);
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                errors.Add($"{type}: {message}");
        }

        // ================================================================
        // Tests
        // ================================================================

        [UnityTest, Order(1)]
        public IEnumerator Build_ComputesInBackground_AwakeUsesCache()
        {
            Assert.IsTrue(File.Exists(CubeStl), $"Missing {CubeStl}");
            yield return EnsureService();
            yield return Build(CubeStl, 1000f, r => { });

            yield return Begin(r => { });
            Assert.IsTrue(logLines.Contains(CacheLine), "Awake did not use the Build Drone result:\n" + string.Join("\n", logLines.FindAll(l => l.Contains("CustomFrameLoader"))));
            Assert.IsFalse(errors.Exists(e => e.Contains("Using the default drone")), string.Join("\n", errors));
            Assert.AreEqual(1.7f, DroneMass(), 1e-4f, "Rigidbody mass");
        }

        [UnityTest, Order(2)]
        public IEnumerator Build_ThenDensityChanged_AwakeFallsBackToLiveRequest()
        {
            Assert.IsTrue(File.Exists(CubeStl), $"Missing {CubeStl}");
            yield return EnsureService();
            yield return Build(CubeStl, 1000f, r => { });

            // The statics no longer match the cached key, so the cache must not be used.
            SetStatic(GameType("CustomFrameLoader"), "SelectedDensity", 2000f);
            yield return Begin(r => { });
            Assert.IsFalse(logLines.Contains(CacheLine), "Awake used a cache that does not match the statics");
            Assert.IsTrue(logLines.Exists(l => l.StartsWith("[CustomFrameLoader] Mass properties:")), "No live mass-properties request in Awake");
            Assert.IsFalse(errors.Exists(e => e.Contains("Using the default drone")), string.Join("\n", errors));
            // 1e-3 m^3 x 2000 kg/m^3 + 0.7 kg of nodes.
            Assert.AreEqual(2.7f, DroneMass(), 1e-4f, "Rigidbody mass");
        }

        [UnityTest, Order(2)]
        public IEnumerator Build_ThenClear_FliesTheDefaultDrone()
        {
            Assert.IsTrue(File.Exists(CubeStl), $"Missing {CubeStl}");
            yield return EnsureService();
            yield return Build(CubeStl, 1000f, r => { });

            Type loader = GameType("CustomFrameLoader");
            FieldInfo cachedKey = loader.GetField("cachedKey", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(cachedKey.GetValue(null), "Build Drone cached no result, so this test shows nothing");

            // The real Clear button is hand-built in the Editor, so the script goes on an object made here.
            Component indicator = new GameObject("ClearTest").AddComponent(GameType("CustomDroneIndicator"));
            Call(indicator, "ClearCustomDrone");
            Assert.AreEqual("", (string)GetStatic(loader, "SelectedSTLPath"));
            Assert.IsNull(cachedKey.GetValue(null), "the cached build was kept");

            yield return Begin(r => { });
            Assert.IsFalse(logLines.Exists(l => l.StartsWith("[CustomFrameLoader]")), "The loader ran:\n" + string.Join("\n", logLines.FindAll(l => l.Contains("CustomFrameLoader"))));
            Assert.AreNotEqual(1.7f, DroneMass(), "Rigidbody still has the cube's mass");
        }

        [UnityTest, Order(3)]
        public IEnumerator MainThread_LargeMeshes_ParseAndConvexHull(
            [Values(50, 145, 289)] int n) // 30k, 252k, 1.0M triangles
        {
            string stl = MakeSubdividedCubeStl(n, out int triangles);

            // The two main-thread costs a large frame adds at Begin: Awake's STL parse and
            // Flight.Start's convex MeshCollider (same calls as Flight.AddCustomFrameCollider).
            Type meshLoader = GameType("StlMeshLoader");
            object[] args = { stl, null };
            var sw = Stopwatch.StartNew();
            bool parsed = (bool)meshLoader.GetMethod("TryLoadStl").Invoke(null, args);
            long parseMs = sw.ElapsedMilliseconds;
            Assert.IsTrue(parsed, "StlMeshLoader could not parse the STL");
            var mesh = (Mesh)args[1];
            if (mesh.vertexCount > 65535)
                Assert.AreEqual(UnityEngine.Rendering.IndexFormat.UInt32, mesh.indexFormat, "more than 65535 vertices needs 32-bit indices");
            Assert.AreEqual(triangles * 3, mesh.vertexCount);
            Assert.AreEqual(triangles * 3, mesh.triangles.Length);
            Debug.Log($"[ImportTest] {triangles} triangles: StlMeshLoader.TryLoadStl {parseMs} ms, indexFormat {mesh.indexFormat}; cooking convex hull...");

            // Same rule as Flight.AddCustomFrameCollider: above the threshold, cook from support points.
            Type flightType = GameType("Flight");
            int maxVertices = (int)flightType.GetField("HullFullMeshMaxVertices", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
            // A MeshFilter like the real CustomFrameVisual: AddComponent<MeshCollider> picks its mesh up.
            var host = new GameObject("ImportTestHull");
            host.AddComponent<MeshFilter>().sharedMesh = mesh;
            sw.Restart();
            Mesh source = mesh.vertexCount > maxVertices
                ? (Mesh)flightType.GetMethod("BuildSupportPointMesh", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { mesh })
                : mesh;
            long pointsMs = sw.ElapsedMilliseconds;
            MeshCollider hull = host.AddComponent<MeshCollider>();
            hull.sharedMesh = source;
            hull.convex = true;
            long hullMs = sw.ElapsedMilliseconds;
            Vector3 hullSize = hull.bounds.size;
            Debug.Log($"[ImportTest] {triangles} triangles: convex MeshCollider {hullMs} ms total" +
                      (source == mesh ? " (full mesh)" : $" ({source.vertexCount} support points found in {pointsMs} ms)") +
                      $", hull bounds {hullSize:F4}");
            UnityEngine.Object.Destroy(host);
            if (source != mesh) UnityEngine.Object.Destroy(source);
            UnityEngine.Object.Destroy(mesh);
            yield return null;
            Assert.AreEqual(0.1f, hullSize.x, 1e-3f, "convex hull bounds");
        }

        [UnityTest, Order(4)]
        public IEnumerator Build_OneMillionTriangles_ComputesAndFlies()
        {
            int maxTriangles = ReadMaxTriangles();
            if (maxTriangles < 1_000_000)
                Assert.Ignore($"udp_listener.py MAX_TRIANGLES is {maxTriangles}, below 1,000,000; skipped.");

            string stl = MakeMillionTriangleStl(out _);
            yield return EnsureService();
            long buildMs = 0;
            yield return Build(stl, 1000f, ms => buildMs = ms);
            Debug.Log("[ImportTest] " + logLines.Find(l => l.StartsWith("[ImportPageUI] Build Drone main-thread time:")));
            AssertBuildMainThreadUnder(500);
            long beginMs = 0;
            yield return Begin(ms => beginMs = ms);
            Debug.Log($"[ImportTest] 1M triangles: background compute {buildMs} ms, Begin to first flight frame {beginMs} ms");
            Assert.IsTrue(logLines.Contains(CacheLine), "Awake did not use the Build Drone result");
            Assert.IsFalse(errors.Exists(e => e.Contains("Using the default drone")), string.Join("\n", errors));
            Assert.AreEqual(1.7f, DroneMass(), 1e-3f, "Rigidbody mass");
        }

        [UnityTest, Order(5)]
        public IEnumerator Build_OneMillionTriangles_ReopenPanelDuringCompute_NeverFailed()
        {
            int maxTriangles = ReadMaxTriangles();
            if (maxTriangles < 1_000_000)
                Assert.Ignore($"udp_listener.py MAX_TRIANGLES is {maxTriangles}, below 1,000,000; skipped.");

            string stl = MakeMillionTriangleStl(out _);
            yield return EnsureService();
            var statuses = new List<string>();
            bool stillComputingAtReopen = false;

            IEnumerator CloseAndReopen(Component page)
            {
                Type pageType = page.GetType();
                object statusText = pageType.GetField("statusText").GetValue(page);
                string Status() => (string)statusText.GetType().GetProperty("text").GetValue(statusText);
                FieldInfo jobField = pageType.GetField("buildJob", BindingFlags.NonPublic | BindingFlags.Instance);

                yield return Watch(1f, Status, statuses);
                Call(page, "Close");
                Assert.IsFalse(page.gameObject.activeInHierarchy, "Close did not hide the panel");
                yield return Watch(1f, Status, statuses);

                UnityEngine.Object menu = UnityEngine.Object.FindAnyObjectByType(GameType("MainMenu"));
                Call(menu, "ShowCustomDroneBuilder");
                stillComputingAtReopen = jobField.GetValue(page) != null && !logLines.Exists(l => l.StartsWith("[ImportPageUI] Mass properties for"));
                // The launcher's probe gets no reply while the service computes (300 ms), then reports busy.
                float deadline = Time.realtimeSinceStartup + 5f;
                while (Time.realtimeSinceStartup < deadline && !Status().Contains("Mass service: ready (busy"))
                {
                    statuses.Add(Status());
                    yield return null;
                }
                statuses.Add(Status());
                Debug.Log($"[ImportTest] Status after reopening during the compute: {Status().Replace("\n", " | ")}");
                Assert.IsTrue(Status().Contains("Mass service: ready (busy computing mass properties)"),
                    "Reopened panel did not show the busy text: " + Status());
                yield return Watch(1f, Status, statuses);
            }

            yield return Build(stl, 1000f, ms => { }, CloseAndReopen);
            Assert.IsTrue(stillComputingAtReopen, "The compute finished before the panel was reopened; the test did not exercise the busy path");
            string bad = statuses.Find(t => t.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.IsNull(bad, "Status showed a failure during the compute: " + bad);
            object current = GameType("MassServiceLauncher").GetProperty("Current", BindingFlags.Public | BindingFlags.Static).GetValue(null);
            Assert.AreNotEqual("Failed", current.GetType().GetField("state").GetValue(current).ToString(), "Launcher ended in Failed");
            Assert.IsFalse(errors.Exists(e => e.Contains("MassServiceLauncher")), string.Join("\n", errors));
        }

        [UnityTest, Order(6)]
        public IEnumerator StabilityEstimate_BackgroundMoments_MatchPreviousMainThreadCode(
            [Values("cube100", "1M")] string mesh)
        {
            string stl = mesh == "1M" ? MakeMillionTriangleStl(out _) : CubeStl;
            IList nodes = MakeNodeDataList();

            // Before: the pre-change FrameStabilityEstimate.TryEstimate, copied verbatim below.
            Vector3 before = ReferenceEstimate(stl, 1000f, nodes);

            // After: what Build Drone now does, moments on a worker thread, the rest on the main thread.
            Type fse = GameType("FrameStabilityEstimate");
            object[] momentArgs = { stl, null, null };
            bool momentsOk = false;
            var worker = new System.Threading.Thread(() =>
                momentsOk = (bool)fse.GetMethod("TryComputeMoments").Invoke(null, momentArgs));
            var sw = Stopwatch.StartNew();
            worker.Start();
            while (worker.IsAlive)
                yield return null;
            long workerMs = sw.ElapsedMilliseconds;
            Assert.IsTrue(momentsOk, $"TryComputeMoments: {momentArgs[2]}");
            sw.Restart();
            MethodInfo fromMoments = fse.GetMethod("TryEstimate", new[] { fse.GetNestedType("MeshMoments"), typeof(float), nodes.GetType().GetInterface("IReadOnlyList`1"), typeof(Vector3).MakeByRefType(), typeof(string).MakeByRefType() });
            object[] estArgs = { momentArgs[1], 1000f, nodes, null, null };
            Assert.IsTrue((bool)fromMoments.Invoke(null, estArgs), $"TryEstimate(moments): {estArgs[4]}");
            long mainMs = sw.ElapsedMilliseconds;
            var after = (Vector3)estArgs[3];

            // And the public path-based entry point, which still goes through the Mesh.
            MethodInfo fromPath = fse.GetMethod("TryEstimate", new[] { typeof(string), typeof(float), nodes.GetType().GetInterface("IReadOnlyList`1"), typeof(Vector3).MakeByRefType(), typeof(string).MakeByRefType() });
            object[] pathArgs = { stl, 1000f, nodes, null, null };
            Assert.IsTrue((bool)fromPath.Invoke(null, pathArgs), $"TryEstimate(path): {pathArgs[4]}");
            var viaPath = (Vector3)pathArgs[3];

            Debug.Log($"[ImportTest] Stability estimate {mesh}: before ({before.x:R}, {before.y:R}, {before.z:R}), " +
                      $"after ({after.x:R}, {after.y:R}, {after.z:R}), path ({viaPath.x:R}, {viaPath.y:R}, {viaPath.z:R}); " +
                      $"worker {workerMs} ms, main thread {mainMs} ms");
            Assert.IsTrue(before.x == after.x && before.y == after.y && before.z == after.z, "background estimate differs from the previous code");
            Assert.IsTrue(before.x == viaPath.x && before.y == viaPath.y && before.z == viaPath.z, "path estimate differs from the previous code");
        }

        /// <summary>FrameStabilityEstimate.TryEstimate as it was before the background split (2026-12-15), via reflection.</summary>
        private static Vector3 ReferenceEstimate(string stlPath, float density, IList nodes)
        {
            object[] args = { stlPath, null };
            Assert.IsTrue((bool)GameType("StlMeshLoader").GetMethod("TryLoadStl").Invoke(null, args));
            var mesh = (Mesh)args[1];

            double volume = 0;
            Vector3 first = Vector3.zero;
            Matrix4x4 second = Matrix4x4.zero;
            Vector3[] v = mesh.vertices;
            int[] tri = mesh.triangles;
            for (int t = 0; t + 2 < tri.Length; t += 3)
            {
                Vector3 a = v[tri[t]], b = v[tri[t + 1]], c = v[tri[t + 2]];
                float vol = Vector3.Dot(a, Vector3.Cross(b, c)) / 6f;
                volume += vol;
                Vector3 s = a + b + c;
                first += vol * s / 4f;
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                        second[i, j] += vol / 20f * (a[i] * a[j] + b[i] * b[j] + c[i] * c[j] + s[i] * s[j]);
            }
            UnityEngine.Object.Destroy(mesh);

            float sign = volume < 0 ? -1f : 1f;
            float meshMass = density * (float)(sign * volume);
            Vector3 moment = density * sign * first;
            Matrix4x4 secondMass = second;
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    secondMass[i, j] *= density * sign;

            Type loader = GameType("CustomFrameLoader"), quadrants = GameType("MotorQuadrants");
            Type dataType = loader.GetNestedType("NodeData");
            MethodInfo convert = GameType("StlMeshLoader").GetMethod("ConvertZUpToYUp");
            MethodInfo classify = quadrants.GetMethod("ClassifyUnity");
            MethodInfo motorIndex = quadrants.GetMethod("MotorIndex");
            float mass = meshMass;
            var motors = new Vector3[4];
            var seen = new bool[4];
            foreach (object n in nodes)
            {
                Vector3 p = (Vector3)convert.Invoke(null, new[] { dataType.GetField("position").GetValue(n) });
                float kg = (float)dataType.GetField("massKg").GetValue(n);
                mass += kg;
                moment += kg * p;
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                        secondMass[i, j] += kg * p[i] * p[j];
                if (Convert.ToInt32(dataType.GetField("type").GetValue(n)) == 0)
                {
                    int index = (int)motorIndex.Invoke(null, new[] { classify.Invoke(null, new object[] { p }) });
                    motors[index] = p;
                    seen[index] = true;
                }
            }
            Assert.IsTrue(mass > 0f && seen[0] && seen[1] && seen[2] && seen[3]);

            Vector3 com = moment / mass;
            float Sxx = secondMass[0, 0] - mass * com.x * com.x;
            float Syy = secondMass[1, 1] - mass * com.y * com.y;
            float Szz = secondMass[2, 2] - mass * com.z * com.z;
            Vector3 inertia = new Vector3(Syy + Szz, Sxx + Szz, Sxx + Syy);

            object[] authArgs = { motors, com, mass, inertia, null };
            Assert.IsTrue((bool)GameType("Flight").GetMethod("TryControlAuthority").Invoke(null, authArgs));
            return (Vector3)authArgs[4];
        }

        private static IList MakeNodeDataList()
        {
            Type loader = GameType("CustomFrameLoader");
            Type dataType = loader.GetNestedType("NodeData"), typeType = loader.GetNestedType("NodeType");
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(dataType));
            foreach (var n in CubeNodes)
            {
                object d = Activator.CreateInstance(dataType);
                dataType.GetField("type").SetValue(d, Enum.ToObject(typeType, (byte)n.type));
                dataType.GetField("position").SetValue(d, n.cad);
                dataType.GetField("massKg").SetValue(d, n.kg);
                list.Add(d);
            }
            return list;
        }

        private static IEnumerator Watch(float seconds, Func<string> status, List<string> into)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < end)
            {
                into.Add(status());
                yield return null;
            }
        }

        private void AssertBuildMainThreadUnder(long maxFinishMs)
        {
            string line = logLines.Find(l => l.StartsWith("[ImportPageUI] Build Drone main-thread time:"));
            Assert.IsNotNull(line, "No main-thread timing line");
            Match m = Regex.Match(line, @"click (\d+) ms, finish (\d+) ms");
            Assert.IsTrue(m.Success, line);
            long total = long.Parse(m.Groups[1].Value) + long.Parse(m.Groups[2].Value);
            Assert.Less(total, maxFinishMs, line);
        }

        private string MakeMillionTriangleStl(out int triangles) => MakeSubdividedCubeStl(289, out triangles); // 12 * 289^2 = 1,002,252

        [UnityTest, Order(7)]
        public IEnumerator Status_FollowsTheTypedDensity()
        {
            Component page = null;
            yield return OpenPanel(CubeStl, "", p => page = p);
            page.GetType().GetMethod("OnStlPicked", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(page, new object[] { new[] { CubeStl } });
            StringAssert.Contains("cube100.stl - enter a positive density.", StatusOf(page));

            SetDensity(page, "1000");
            StringAssert.Contains("cube100.stl - density 1000 kg/m^3 will be used.", StatusOf(page));
            SetDensity(page, "-1");
            StringAssert.Contains("cube100.stl - enter a positive density.", StatusOf(page));

            Call(page, "OnBuildDroneClicked");
            StringAssert.Contains("Density must be a positive number.", StatusOf(page));
            SetDensity(page, "1250");
            StringAssert.Contains("cube100.stl - density 1250 kg/m^3 will be used.", StatusOf(page));

            // Typing must not replace a message about something else.
            Call(page, "OnStlPickCancelled");
            SetDensity(page, "1000");
            StringAssert.Contains("No file selected.", StatusOf(page));
        }

        [UnityTest, Order(8)]
        public IEnumerator Status_LongBuildErrorStaysInItsBox()
        {
            yield return EnsureService();
            tempDir = Path.Combine(Path.GetTempPath(), "uavsim-import-test-" + Guid.NewGuid().ToString("N"));
            string folder = Path.Combine(tempDir, "a long folder name for a student project", "another long folder name inside it");
            Directory.CreateDirectory(folder);
            string stl = Path.Combine(folder, "bad.stl");
            File.WriteAllText(stl, "this is not an STL file");

            Component page = null;
            yield return OpenPanel(stl, "1000", p => page = p);
            Call(page, "OnBuildDroneClicked");
            FieldInfo job = page.GetType().GetField("buildJob", BindingFlags.NonPublic | BindingFlags.Instance);
            float deadline = Time.realtimeSinceStartup + 30f;
            while (job.GetValue(page) != null && Time.realtimeSinceStartup < deadline) yield return null;
            deadline = Time.realtimeSinceStartup + 5f;
            while (!StatusOf(page).Contains("Mass service: ready") && Time.realtimeSinceStartup < deadline) yield return null;
            yield return null;

            object text = page.GetType().GetField("statusText").GetValue(page);
            text.GetType().GetMethod("ForceMeshUpdate", new[] { typeof(bool), typeof(bool) }).Invoke(text, new object[] { false, false });
            float height = ((Bounds)text.GetType().GetProperty("textBounds").GetValue(text)).size.y;
            float box = ((Component)text).GetComponent<RectTransform>().rect.height;
            Debug.Log($"[ImportTest] Status is {height:F1} px tall in a {box:F1} px box, font size {text.GetType().GetProperty("fontSize").GetValue(text)}, " +
                      $"truncated {text.GetType().GetProperty("isTextTruncated").GetValue(text)}: {StatusOf(page).Replace("\n", " | ")}");
            StringAssert.Contains("STL file 'bad.stl' contains no triangles", StatusOf(page));
            StringAssert.Contains("Mass service: ready", StatusOf(page));
            Assert.LessOrEqual(height, box + 0.5f, "the status runs over the table below it");
            Assert.AreEqual(false, text.GetType().GetProperty("isTextTruncated").GetValue(text), "the reason is cut off");
            Assert.IsTrue(errors.Exists(e => e.Contains("Build Drone failed") && e.Contains(stl)), "the log lost the full path:\n" + string.Join("\n", errors));
        }

        private string MakeSubdividedCubeStl(int n, out int triangles)
        {
            tempDir = Path.Combine(Path.GetTempPath(), "uavsim-import-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string stl = Path.Combine(tempDir, $"cube100_n{n}.stl");
            triangles = WriteSubdividedCube(stl, 100f, n);
            Debug.Log($"[ImportTest] Wrote {stl}: {triangles} triangles, {new FileInfo(stl).Length / 1e6:F1} MB");
            return stl;
        }

        // ================================================================
        // Helpers
        // ================================================================

        /// <summary>Opens the panel, fills it, presses Build Drone and waits for the background result.</summary>
        /// <param name="whileComputing">Optional: runs right after Build Drone is pressed, while the
        /// background request is still going, given the ImportPageUI.</param>
        private IEnumerator Build(string stl, float density, Action<long> elapsedMs, Func<Component, IEnumerator> whileComputing = null)
        {
            Component page = null;
            yield return OpenPanel(stl, density.ToString(System.Globalization.CultureInfo.InvariantCulture), p => page = p);
            Type pageType = page.GetType();
            object nodeUi = pageType.GetField("nodePlacement").GetValue(page);

            Type loader = GameType("CustomFrameLoader");
            var button = (UnityEngine.UI.Button)nodeUi.GetType().GetField("buildDroneButton").GetValue(nodeUi);

            var sw = Stopwatch.StartNew();
            Call(page, "OnBuildDroneClicked");
            // Statics are cleared at once and only written when the background request succeeds.
            Assert.AreEqual("", (string)GetStatic(loader, "SelectedSTLPath"), "Statics not cleared when the build started");
            if (button != null)
                Assert.IsFalse(button.interactable, "Build Drone should be off while computing");

            if (whileComputing != null)
                yield return whileComputing(page);

            float deadline = Time.realtimeSinceStartup + 130f;
            object statusText = pageType.GetField("statusText").GetValue(page);
            string Status() => statusText == null ? "" : (string)statusText.GetType().GetProperty("text").GetValue(statusText);
            while (Time.realtimeSinceStartup < deadline &&
                   pageType.GetField("buildJob", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(page) != null)
                yield return null;
            sw.Stop();
            elapsedMs(sw.ElapsedMilliseconds);
            Debug.Log($"[ImportTest] Build of {Path.GetFileName(stl)} finished in {sw.ElapsedMilliseconds} ms. Status: {Status()}");

            Assert.AreEqual(stl, (string)GetStatic(loader, "SelectedSTLPath"), "Build did not store the statics. Status: " + Status());
            Assert.AreEqual(density, (float)GetStatic(loader, "SelectedDensity"));
            Assert.AreEqual(CubeNodes.Length, ((IList)GetStatic(loader, "SelectedNodes")).Count);
            if (button != null)
                Assert.IsTrue(button.interactable, "Build Drone should be back on after the build");
            Assert.IsFalse((Status()).Contains("failed"), "Status: " + Status());
        }

        /// <summary>Loads the menu, opens the import panel and fills in the path, density and cube nodes.</summary>
        private IEnumerator OpenPanel(string stl, string density, Action<Component> opened)
        {
            Component page = null;
            yield return OpenPanelAsIs(p => page = p);
            Type pageType = page.GetType();
            SetPaths(page, stl);
            SetDensity(page, density);

            object nodeUi = pageType.GetField("nodePlacement").GetValue(page);
            Type presetNode = GameType("DronePresetNode");
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(presetNode));
            foreach (var n in CubeNodes)
            {
                object p = Activator.CreateInstance(presetNode);
                presetNode.GetField("type").SetValue(p, n.type);
                presetNode.GetField("x").SetValue(p, n.cad.x);
                presetNode.GetField("y").SetValue(p, n.cad.y);
                presetNode.GetField("z").SetValue(p, n.cad.z);
                presetNode.GetField("massKg").SetValue(p, n.kg);
                list.Add(p);
            }
            object[] showArgs = { list, null };
            Assert.IsTrue((bool)nodeUi.GetType().GetMethod("TryShowNodes").Invoke(nodeUi, showArgs), $"TryShowNodes: {showArgs[1]}");
            yield return null;

            opened(page);
        }

        /// <summary>Loads the menu and opens the import panel, leaving its fields as the panel sets them.</summary>
        private IEnumerator OpenPanelAsIs(Action<Component> opened)
        {
            // Set here, in the test body: the framework resets it per test, after [SetUp]. Loading
            // the flight scene a second time in one run logs a PythonInterface port-bind
            // exception (pre-existing, as in FlightMotorTests); errors are asserted by name instead.
            LogAssert.ignoreFailingMessages = true;
            SceneManager.LoadScene(0);
            yield return null;
            yield return null;

            UnityEngine.Object menu = UnityEngine.Object.FindAnyObjectByType(GameType("MainMenu"));
            Assert.IsNotNull(menu, "MainMenu not found");
            Call(menu, "ShowCustomDroneBuilder");
            yield return null;
            yield return null; // NodePlacementUI.Start binds listeners and validates

            var page = (Component)UnityEngine.Object.FindAnyObjectByType(GameType("ImportPageUI"), FindObjectsInactive.Include);
            Assert.IsNotNull(page, "ImportPageUI not found");
            Assert.IsTrue(page.gameObject.activeInHierarchy, "Import panel did not open");

            opened(page);
        }

        /// <summary>As if the file had been picked, without clearing the import statics.</summary>
        private static void SetPaths(Component page, string stl)
        {
            foreach (string field in new[] { "selectedPath", "originalPath" })
                page.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance).SetValue(page, stl);
        }

        private static void SetDensity(Component page, string text)
        {
            object input = page.GetType().GetField("densityInput").GetValue(page);
            input.GetType().GetProperty("text").SetValue(input, text);
        }

        private static string StatusOf(Component page)
        {
            object text = page.GetType().GetField("statusText").GetValue(page);
            return (string)text.GetType().GetProperty("text").GetValue(text);
        }

        /// <summary>Presses Begin and waits for the drone; reports Begin-to-first-flight-frame time.</summary>
        private IEnumerator Begin(Action<long> elapsedMs)
        {
            logLines.Clear();
            errors.Clear();
            UnityEngine.Object menu = UnityEngine.Object.FindAnyObjectByType(GameType("MainMenu"));
            Assert.IsNotNull(menu, "MainMenu not found");
            var sw = Stopwatch.StartNew();
            Call(menu, "BeginSimulation");

            Component drone = null;
            float deadline = Time.realtimeSinceStartup + 90f;
            while (drone == null && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
                drone = (Component)UnityEngine.Object.FindAnyObjectByType(GameType("Drone"));
            }
            Assert.IsNotNull(drone, "No Drone after BeginSimulation");
            yield return null; // Flight.Start (collider, Rigidbody) has run by the end of this frame
            sw.Stop();
            elapsedMs(sw.ElapsedMilliseconds);
            for (int i = 0; i < 3; i++) yield return null;
        }

        private static float DroneMass()
        {
            var drone = (Component)UnityEngine.Object.FindAnyObjectByType(GameType("Drone"));
            Assert.IsNotNull(drone);
            return drone.GetComponent<Rigidbody>().mass;
        }

        private static int ReadMaxTriangles()
        {
            Match m = Regex.Match(File.ReadAllText(ListenerPy), @"^MAX_TRIANGLES\s*=\s*([\d_]+)", RegexOptions.Multiline);
            return m.Success ? int.Parse(m.Groups[1].Value.Replace("_", "")) : 0;
        }

        /// <summary>
        /// Binary STL of a cube of side sizeMm centred on the origin, each face split into n x n
        /// squares (two triangles each), outward winding. Every vertex is taken from one integer
        /// lattice, so shared vertices are bit-identical on every face: watertight.
        /// </summary>
        private static int WriteSubdividedCube(string path, float sizeMm, int n)
        {
            int count = 12 * n * n;
            float h = sizeMm / 2f;
            float C(int k) => -h + sizeMm * k / n;
            using (var w = new BinaryWriter(File.Create(path)))
            {
                w.Write(new byte[80]);
                w.Write((uint)count);
                // Outward normal, then in-plane axes u, v with u x v = normal (right-handed).
                Vector3Int[] normals = { Vector3Int.right, Vector3Int.left, Vector3Int.up, Vector3Int.down, Vector3Int.forward, Vector3Int.back };
                foreach (Vector3Int nrm in normals)
                {
                    Vector3Int u = nrm.x != 0 ? Vector3Int.up : Vector3Int.right;
                    var v = new Vector3Int(nrm.y * u.z - nrm.z * u.y, nrm.z * u.x - nrm.x * u.z, nrm.x * u.y - nrm.y * u.x);
                    // Corner of the face from which +u, +v run over 0..n.
                    Vector3Int start = default;
                    for (int axis = 0; axis < 3; axis++)
                        start[axis] = nrm[axis] > 0 || u[axis] < 0 || v[axis] < 0 ? n : 0;
                    Vector3 P(int i, int j)
                    {
                        Vector3Int k = start + u * i + v * j;
                        return new Vector3(C(k.x), C(k.y), C(k.z));
                    }
                    var nf = (Vector3)nrm;
                    for (int i = 0; i < n; i++)
                    for (int j = 0; j < n; j++)
                    {
                        Vector3 p00 = P(i, j), p10 = P(i + 1, j), p11 = P(i + 1, j + 1), p01 = P(i, j + 1);
                        WriteTri(w, nf, p00, p10, p11);
                        WriteTri(w, nf, p00, p11, p01);
                    }
                }
            }
            return count;
        }

        private static void WriteTri(BinaryWriter w, Vector3 n, Vector3 a, Vector3 b, Vector3 c)
        {
            foreach (Vector3 p in new[] { n, a, b, c }) { w.Write(p.x); w.Write(p.y); w.Write(p.z); }
            w.Write((ushort)0);
        }

        private static IEnumerator EnsureService()
        {
            if (ServiceResponds()) yield break;
            GameType("MassServiceLauncher").GetMethod("EnsureRunning", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
            float deadline = Time.realtimeSinceStartup + 20f;
            while (Time.realtimeSinceStartup < deadline)
            {
                yield return null;
                if (ServiceResponds()) yield break;
            }
            Assert.Fail($"Bundled mass service not answering on 127.0.0.1:{ServicePort}.");
        }

        private static bool ServiceResponds()
        {
            try
            {
                using (var client = new UdpClient())
                {
                    client.Client.ReceiveTimeout = 300;
                    var ep = new IPEndPoint(IPAddress.Loopback, ServicePort);
                    client.Send(new byte[] { 0 }, 1, ep);
                    var remote = new IPEndPoint(IPAddress.Any, 0);
                    byte[] reply = client.Receive(ref remote);
                    return reply.Length > 0 && reply[0] == 255;
                }
            }
            catch (SocketException) { return false; }
        }

        private static Type GameType(string name)
        {
            Type t = Type.GetType(name + ", Assembly-CSharp");
            Assert.IsNotNull(t, $"Type {name} not found in Assembly-CSharp");
            return t;
        }

        private static object GetStatic(Type t, string field) =>
            t.GetField(field, BindingFlags.Public | BindingFlags.Static).GetValue(null);

        private static void SetStatic(Type t, string field, object value) =>
            t.GetField(field, BindingFlags.Public | BindingFlags.Static).SetValue(null, value);

        private static void Call(object target, string method) =>
            target.GetType().GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Invoke(target, null);
    }
}
