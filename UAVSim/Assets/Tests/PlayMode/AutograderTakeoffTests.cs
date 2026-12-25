using System;
using System.Collections;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace UAVSim.Tests.PlayMode
{
    /// <summary>
    /// takeoff() in a script's start() must work in every autograder trial. The first trial starts on the START
    /// button, later ones start by themselves as their level loads. A loopback UDP client plays the script in
    /// Lab A; the test calls the START button's handler, or lets -uavsim-autostart start trial 1, and ends trial 1
    /// through AutograderManager. Each trial must call start() exactly once. Uses the flight harness in FlightMotorTests.cs. Category "Python". Needs UDP ports 5064 and 5065 free.
    /// </summary>
    public partial class FlightMotorTests
    {
        [UnityTest, Category("Python")]
        public IEnumerator Autograder_TakeoffInStart_WorksInTrial2([Values(false, true)] bool autoStart)
        {
            ClosePythonInterface();
            yield return Fly(DefaultDrone(), arm: false); // For its set-up and log capture; Lab A is loaded below
            ClosePythonInterface();

            Type levelType = GameType("LevelManager");
            object savedMode = GetStatic(levelType, "LevelManagerMode"), savedInfo = GetStatic(levelType, "LevelInfo");
            object options = GetStatic(GameType("LaunchOptions"), "Current");
            FieldInfo autoStartOption = options.GetType().GetField("AutoStart");
            var client = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            try
            {
                Array collections = (Array)GetStatic(GameType("LevelCollection"), "LevelCollections");
                object labA = ((Array)Get(collections.GetValue(1), "Levels")).GetValue(0);
                SetStatic(levelType, "LevelManagerMode", Enum.Parse(GameType("LevelManagerMode"), "Autograder"));
                SetStatic(levelType, "LevelInfo", labA);
                int firstScene = (int)Get(labA, "AutograderBuildIndex");
                SceneManager.LoadScene(firstScene);
                yield return null;
                yield return null;
                Assert.IsNotNull(PythonOfCurrentLevel(), "no PythonInterface: are UDP ports 5064/5065 in use?\n" + string.Join("\n", errors));

                autoStartOption.SetValue(options, autoStart);
                client.Client.ReceiveTimeout = 20000;
                byte[] connectReply = null;
                int starts = 0, updatesBeforeStart = 0;
                Task script = Task.Run(() =>
                {
                    var sim = new IPEndPoint(IPAddress.Loopback, SyncPort);
                    var any = new IPEndPoint(IPAddress.Any, 0);
                    connectReply = client.Receive(ref any);
                    while (true)
                    {
                        byte call = client.Receive(ref any)[0];
                        if (call == StartHeader)
                        {
                            client.Send(new[] { TakeoffHeader }, 1, sim);
                            client.Receive(ref any);
                            starts++;
                        }
                        else if (call != UpdateHeader) return;
                        else if (starts == 0) updatesBeforeStart++;
                        client.Send(new[] { FinishedHeader }, 1, sim);
                    }
                });

                // After the script is listening: autostart may call it on the next frame
                client.Send(new[] { ConnectHeader, ProtocolVersion }, 2, new IPEndPoint(IPAddress.Loopback, AsyncPort));
                float deadline = Time.realtimeSinceStartup + 5f;
                while (connectReply == null && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.AreEqual(new byte[] { ConnectHeader, 0 }, connectReply, "connect reply");

                float[] heights = new float[2];
                for (int trial = 0; trial < 2; trial++)
                {
                    if (trial == 0 && autoStart)
                    {
                        while (starts == 0 && Time.realtimeSinceStartup < deadline) yield return null;
                        yield return null;
                    }
                    else if (trial == 0)
                    {
                        Call(GetStatic(levelType, "instance"), "HandleStart");
                    }
                    else
                    {
                        Call(GetStatic(GameType("AutograderManager"), "instance"), "FinishLevel");
                        while (SceneManager.GetActiveScene().buildIndex != firstScene + 1) yield return null;
                        for (int i = 0; i < 3; i++) yield return null;
                    }

                    drone = (Component)UnityEngine.Object.FindAnyObjectByType(GameType("Drone"));
                    flight = drone.GetComponent(GameType("Flight"));
                    float startTime = (float)Get(GetStatic(GameType("AutograderManager"), "instance"), "startTime");
                    float ground = (float)Get(flight, "groundY");
                    float target = (float)Get(flight, "TargetAltitude") - ground;
                    Assert.IsTrue((bool)Get(flight, "IsArmed"), $"trial {trial + 1}: not armed");
                    for (int f = 0; f < 200 && (bool)Get(flight, "IsLaunching"); f++) yield return FastSteps(10);
                    heights[trial] = drone.transform.position.y - ground;
                    Report($"AUTOGRADER TRIAL {trial + 1} (autostart {autoStart}): clock started {startTime - (Time.time - Time.timeSinceLevelLoad):F4} s after the level loaded, " +
                           $"starts {starts}, target {target:F3} m, height reached {heights[trial]:F3} m");
                    Assert.AreEqual(trial + 1, starts, "start() calls");
                }

                float expected = Cfg("Sim", "launchHeight");
                Assert.AreEqual(expected, heights[0], 0.1f, "trial 1 height");
                Assert.AreEqual(expected, heights[1], 0.1f, "trial 2 height");
                Assert.AreEqual(2, starts, "start() must run once per trial");
                Assert.AreEqual(0, updatesBeforeStart, "update() ran before start()");
                Assert.IsFalse(script.IsCompleted, "the script stopped early: " + script.Exception);
                Assert.IsEmpty(errors, string.Join("\n", errors));
            }
            finally
            {
                ClosePythonInterface();
                client.Close();
                autoStartOption.SetValue(options, false);
                SceneManager.LoadScene(0); // The autograder level needs the LevelInfo which is reset below
                SetStatic(levelType, "cachedPythonInterface", null);
                SetStatic(levelType, "LevelManagerMode", savedMode);
                SetStatic(levelType, "LevelInfo", savedInfo);
                GameType("AutograderManager").GetMethod("ResetAutograder").Invoke(null, null);
            }
        }
    }
}
