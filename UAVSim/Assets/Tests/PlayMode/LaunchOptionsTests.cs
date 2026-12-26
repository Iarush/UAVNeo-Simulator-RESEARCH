using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace UAVSim.Tests.PlayMode
{
    /// <summary>
    /// The -uavsim-* launch options. A test cannot restart the process with other arguments, so it fills
    /// LaunchOptions.Current (what the command line is parsed into) and loads the main menu, as a launch does.
    /// Parsing is tested separately. Game types are reached by name, since an asmdef cannot reference
    /// Assembly-CSharp. The autostart tests need UDP ports 5064 and 5065 free.
    /// </summary>
    [Category("Launch")]
    public class LaunchOptionsTests
    {
        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private const int MenuScene = 0, FlightDemoScene = 2;

        private readonly List<string> errors = new List<string>();
        private object savedCollection, savedLevel, savedMode, savedInfo, savedPlayers, savedDirectory;
        private string folder;

        [SetUp]
        public void SetUp()
        {
            savedCollection = GetStatic("MainMenu", "prevCollectionIndex");
            savedLevel = GetStatic("MainMenu", "prevLevelIndex");
            savedMode = GetStatic("LevelManager", "LevelManagerMode");
            savedInfo = GetStatic("LevelManager", "LevelInfo");
            savedPlayers = GetStatic("LevelManager", "NumPlayers");
            savedDirectory = GetStatic("SavedDataManager", "DataDirectoryOverride");
            folder = Path.Combine(Application.temporaryCachePath, "LaunchOptionsTests-" + Guid.NewGuid().ToString("N"));
            SetOptions();
            ClosePython();
            errors.Clear();
            Application.logMessageReceived += OnLog;
        }

        [TearDown]
        public void TearDown()
        {
            Application.logMessageReceived -= OnLog;
            ClosePython();
            SetOptions();
            Time.timeScale = 1f;
            SetStatic("MainMenu", "prevCollectionIndex", savedCollection);
            SetStatic("MainMenu", "prevLevelIndex", savedLevel);
            SetStatic("LevelManager", "LevelManagerMode", savedMode);
            SetStatic("LevelManager", "LevelInfo", savedInfo);
            SetStatic("LevelManager", "NumPlayers", savedPlayers);
            SetStatic("SavedDataManager", "DataDirectoryOverride", savedDirectory);
        }

        [Test]
        public void Parse_ReadsOptionsAndDefaults()
        {
            object none = Parse("UAVSim.exe", "-logFile", "x.log");
            Assert.IsNull(Field(none, "LevelId"));
            Assert.AreEqual("Exploration", Field(none, "Mode").ToString());
            Assert.AreEqual(false, Field(none, "AutoStart"));
            Assert.IsNull(Field(none, "DataDirectory"));
            Assert.AreEqual(1f, Field(none, "TimeScale"));
            Assert.IsNull(Field(none, "DiagnosticsPath"));
            Assert.AreEqual(0f, Field(none, "ScreenshotInterval"));

            object all = Parse("UAVSim.exe", "-uavsim-level", "lab-c-line-follower", "-UAVSIM-MODE", "autograder", "-uavsim-autostart",
                "-uavsim-data-dir", "saves", "-uavsim-timescale", "0.5", "-uavsim-diagnostics", "run.csv", "-uavsim-screenshot-interval", "5");
            Assert.AreEqual("lab-c-line-follower", Field(all, "LevelId"));
            Assert.AreEqual("Autograder", Field(all, "Mode").ToString());
            Assert.AreEqual(true, Field(all, "AutoStart"));
            Assert.AreEqual("saves", Field(all, "DataDirectory"));
            Assert.AreEqual(0.5f, Field(all, "TimeScale"));
            Assert.AreEqual("run.csv", Field(all, "DiagnosticsPath"));
            Assert.AreEqual(5f, Field(all, "ScreenshotInterval"));

            Assert.IsEmpty(errors);
            LogAssert.ignoreFailingMessages = true; // the error is asserted below
            object bad = Parse("-uavsim-mode", "7", "-uavsim-timescale", "-1", "-uavsim-level");
            Assert.AreEqual("Exploration", Field(bad, "Mode").ToString());
            Assert.AreEqual(1f, Field(bad, "TimeScale"));
            Assert.IsNull(Field(bad, "LevelId"));
            Assert.AreEqual(1, errors.Count(e => e.Contains("Unknown mode [7]")));
        }

        [Test]
        public void LevelIds_AreUnique()
        {
            MethodInfo slug = Game("LaunchOptions").GetMethod("Slug");
            string[] ids = ((IEnumerable)GetStatic("LevelCollection", "LevelCollections")).Cast<object>()
                .SelectMany(collection => ((IEnumerable)Field(collection, "Levels")).Cast<object>())
                .Select(level => (string)slug.Invoke(null, new[] { Field(level, "DisplayName") })).ToArray();
            TestContext.WriteLine(string.Join("\n", ids));
            CollectionAssert.AllItemsAreUnique(ids);
            CollectionAssert.IsSubsetOf(new[] { "drone-world", "lab-c-line-follower", "lab-d-gate-navigation", "optical-flow-sandbox" }, ids);
        }

        [UnityTest]
        public IEnumerator NoOptions_StaysOnTheMenu()
        {
            yield return LoadMenu();
            Assert.AreEqual(MenuScene, SceneManager.GetActiveScene().buildIndex);
            Assert.AreEqual(Application.persistentDataPath + "/GameData.dat", GetStatic("SavedDataManager", "saveFilePath"));
            Assert.IsEmpty(errors, string.Join("\n", errors));
        }

        [UnityTest]
        public IEnumerator Level_LoadsOnceThenTheMenuShowsIt()
        {
            SetOptions(("LevelId", "Flight-Demo"));
            yield return LoadMenu();
            Assert.AreEqual(FlightDemoScene, SceneManager.GetActiveScene().buildIndex);
            Assert.AreEqual("Exploration", GetStatic("LevelManager", "LevelManagerMode").ToString());
            Assert.AreEqual(1f, Time.timeScale);
            ClosePython();

            yield return LoadMenu();
            Assert.AreEqual(MenuScene, SceneManager.GetActiveScene().buildIndex, "the level was loaded again");
            object menu = UnityEngine.Object.FindAnyObjectByType(Game("MainMenu"));
            Assert.AreEqual("Flight Demo", Field(menu.GetType().GetProperty("SelectedLevel").GetValue(menu), "DisplayName"));
            Assert.IsEmpty(errors, string.Join("\n", errors));
        }

        [UnityTest]
        public IEnumerator Level_InAutograderMode()
        {
            SetOptions(("LevelId", "lab-a-drone-control"), ("Mode", Enum.Parse(Game("LevelManagerMode"), "Autograder")));
            yield return LoadMenu();
            Assert.AreEqual(10, SceneManager.GetActiveScene().buildIndex);
            Assert.AreEqual("Autograder", GetStatic("LevelManager", "LevelManagerMode").ToString());
        }

        [UnityTest]
        public IEnumerator BadRequest_LogsAndStaysOnTheMenu([Values("no-such-level", "flight-demo")] string level)
        {
            LogAssert.ignoreFailingMessages = true; // the error is asserted below
            // Flight Demo exists but has no autograder.
            SetOptions(("LevelId", level), ("Mode", Enum.Parse(Game("LevelManagerMode"), "Autograder")));
            yield return LoadMenu();
            Assert.AreEqual(MenuScene, SceneManager.GetActiveScene().buildIndex);
            Assert.AreEqual(1, errors.Count, string.Join("\n", errors));
            StringAssert.Contains(level == "flight-demo" ? "does not support Autograder" : "Unknown level id [no-such-level]", errors[0]);
        }

        [UnityTest, Category("Python")]
        public IEnumerator AutoStart_StartsTheScriptOnConnect([Values(true, false)] bool autoStart)
        {
            SetOptions(("LevelId", "flight-demo"), ("AutoStart", autoStart));
            yield return LoadMenu();

            using (var client = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                client.Send(new byte[] { 1, 1 }, 2, new IPEndPoint(IPAddress.Loopback, 5064)); // connect, protocol version 1
                yield return WaitForPacket(client, 5f);
                Assert.Greater(client.Available, 0, "no reply to connect");
                var from = new IPEndPoint(IPAddress.Any, 0);
                Assert.AreEqual(new byte[] { 1, 0 }, client.Receive(ref from), "connect reply must come before unity_start");

                // The simulator blocks the main thread until the script answers, so answer from a worker.
                var calls = new List<byte>();
                client.Client.ReceiveTimeout = 2000;
                var script = System.Threading.Tasks.Task.Run(() =>
                {
                    var any = new IPEndPoint(IPAddress.Any, 0);
                    try
                    {
                        while (true)
                        {
                            byte call = client.Receive(ref any)[0];
                            lock (calls) calls.Add(call);
                            if (call != 2 && call != 3) return;
                            client.Send(new byte[] { 5 }, 1, new IPEndPoint(IPAddress.Loopback, 5065)); // python_finished
                        }
                    }
                    catch (SocketException) { }
                });
                float end = Time.realtimeSinceStartup + 1f;
                while (Time.realtimeSinceStartup < end) yield return null;
                byte[] received;
                lock (calls) received = calls.ToArray();
                ClosePython();
                Assert.IsTrue(script.Wait(5000), "the client did not finish");

                if (autoStart)
                {
                    Assert.Greater(received.Length, 1, "the script was not started");
                    Assert.AreEqual(2, received[0], "unity_start comes first");
                    Assert.IsTrue(received.Skip(1).All(call => call == 3), "only unity_update after it: " + BitConverter.ToString(received));
                }
                else
                {
                    Assert.IsEmpty(received, "started without -uavsim-autostart");
                }
            }
            Assert.IsEmpty(errors, string.Join("\n", errors));
        }

        [UnityTest]
        public IEnumerator DataDirDiagnosticsAndTimeScale()
        {
            string csv = Path.Combine(folder, "run", "run.csv");
            try
            {
                SetStatic("SavedDataManager", "DataDirectoryOverride", folder);
                Game("SavedDataManager").GetMethod("Save", Any).Invoke(null, null);
                Assert.IsTrue(File.Exists(Path.Combine(folder, "GameData.dat")), "save file not in -uavsim-data-dir");

                SetOptions(("LevelId", "flight-demo"), ("DiagnosticsPath", csv), ("TimeScale", 0.5f));
                yield return LoadMenu();
                Assert.AreEqual(0.5f, Time.timeScale);
                ClosePython();
                SetOptions();
                yield return LoadMenu(); // Leaving the level closes the file

                string[] lines = File.ReadAllLines(csv);
                Assert.AreEqual("time,frame,x,y,z,yaw,key_point,armed,mode", lines[0]);
                Assert.Greater(lines.Length, 2);
                string[] row = lines[1].Split(',');
                Assert.AreEqual(9, row.Length, lines[1]);
                Assert.AreEqual("0,0,Exploration", string.Join(",", row.Skip(6)));
                Assert.IsEmpty(errors, string.Join("\n", errors));
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        private void OnLog(string message, string stack, LogType type)
        {
            // The Unity AI Assistant package logs its own connection errors.
            if ((type == LogType.Error || type == LogType.Exception) && !message.Contains("connection.state_change")) errors.Add(message);
        }

        /// <summary>Loads the main menu and waits long enough for a requested level to load and start.</summary>
        private static IEnumerator LoadMenu()
        {
            SceneManager.LoadScene(MenuScene);
            for (int i = 0; i < 20; i++) yield return null;
        }

        private static IEnumerator WaitForPacket(UdpClient client, float seconds)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (client.Available == 0 && Time.realtimeSinceStartup < deadline) yield return null;
        }

        /// <summary>Resets the launch options to their defaults, then sets the given ones.</summary>
        private static void SetOptions(params (string name, object value)[] values)
        {
            object current = GetStatic("LaunchOptions", "Current"), defaults = Parse();
            foreach (FieldInfo field in current.GetType().GetFields()) field.SetValue(current, field.GetValue(defaults));
            foreach ((string name, object value) in values) current.GetType().GetField(name).SetValue(current, value);
            SetStatic("LaunchOptions", "wasLevelRequestTaken", false);
        }

        private static object Parse(params string[] args) => Game("LaunchOptions").GetMethod("Parse").Invoke(null, new object[] { args });

        private static void ClosePython()
        {
            object level = GetStatic("LevelManager", "instance");
            object python = ReferenceEquals(level, null) ? null : Field(level, "pythonInterface");
            python?.GetType().GetMethod("HandleExit").Invoke(python, null);
        }

        private static Type Game(string name)
        {
            Type type = Type.GetType(name + ", Assembly-CSharp");
            Assert.IsNotNull(type, name + " not found in Assembly-CSharp");
            return type;
        }

        private static object Field(object target, string name) => target.GetType().GetField(name, Any).GetValue(target);

        private static object GetStatic(string type, string name)
        {
            PropertyInfo property = Game(type).GetProperty(name, Any);
            return property != null ? property.GetValue(null) : Game(type).GetField(name, Any).GetValue(null);
        }

        private static void SetStatic(string type, string name, object value) => Game(type).GetField(name, Any).SetValue(null, value);
    }
}
