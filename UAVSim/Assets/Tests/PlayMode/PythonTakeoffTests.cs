using System.Collections;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace UAVSim.Tests.PlayMode
{
    /// <summary>
    /// A takeoff sent from a script's start() in Exploration mode must be a script takeoff (launchHeight),
    /// not a keyboard one (keyboardLaunchHeight). A loopback UDP client plays the script and the test calls
    /// LevelManager.HandleStart, the handler of the START button; the button press itself is not simulated.
    /// Uses the flight harness in FlightMotorTests.cs. Category "Python". Needs UDP ports 5064 and 5065 free.
    /// </summary>
    public partial class FlightMotorTests
    {
        private const byte StartHeader = 2, UpdateHeader = 3, TakeoffHeader = 37;

        [UnityTest, Category("Python")]
        public IEnumerator Python_TakeoffInStart_UsesScriptLaunchHeight()
        {
            // An earlier flight test may have left its level's Python sockets open.
            ClosePythonInterface();
            yield return Fly(DefaultDrone(), arm: false);
            yield return Settle();
            Assert.IsNotNull(PythonOfCurrentLevel(), "LevelManager has no PythonInterface: are UDP ports 5064/5065 in use?\n" + string.Join("\n", errors));
            object level = GetStatic(GameType("LevelManager"), "instance");
            float script = Cfg("Sim", "launchHeight"), keyboard = Cfg("Sim", "keyboardLaunchHeight");
            Assert.Greater(keyboard - script, 0.5f, "the two launch heights are too close for this test to tell apart");

            using (var client = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                try
                {
                    client.Client.ReceiveTimeout = 5000;
                    client.Send(new[] { ConnectHeader, ProtocolVersion }, 2, new IPEndPoint(IPAddress.Loopback, AsyncPort));
                    float deadline = Time.realtimeSinceStartup + 5f;
                    while (client.Available == 0 && Time.realtimeSinceStartup < deadline) yield return null;
                    Assert.Greater(client.Available, 0, "no reply to connect");
                    var from = new IPEndPoint(IPAddress.Any, 0);
                    Assert.AreEqual(new byte[] { ConnectHeader, 0 }, client.Receive(ref from), "connect reply");

                    // The state the bug needs: LevelManager itself put the drone in keyboard mode.
                    Assert.AreEqual("PosCtl", Get(flight, "Mode").ToString(), "mode before START");
                    Assert.IsFalse((bool)Get(flight, "IsArmed"), "armed before START");
                    float groundY = drone.transform.position.y;

                    // The script: takeoff() in start(), nothing in update(). The simulator blocks the main
                    // thread while it serves a script, so this runs on a worker until unity_exit.
                    byte[] takeoffReply = null;
                    Task scriptTask = Task.Run(() =>
                    {
                        var sim = new IPEndPoint(IPAddress.Loopback, SyncPort);
                        var any = new IPEndPoint(IPAddress.Any, 0);
                        while (true)
                        {
                            byte call = client.Receive(ref any)[0];
                            if (call == StartHeader)
                            {
                                client.Send(new[] { TakeoffHeader }, 1, sim);
                                takeoffReply = client.Receive(ref any);
                            }
                            else if (call != UpdateHeader)
                                return;
                            client.Send(new[] { FinishedHeader }, 1, sim);
                        }
                    });

                    Call(level, "HandleStart");
                    Assert.AreEqual(new byte[] { 1 }, takeoffReply, "takeoff reply");
                    string modeAfterStart = Get(flight, "Mode").ToString();
                    float target = (float)Get(flight, "TargetAltitude") - groundY;

                    for (int f = 0; f < 200 && (bool)Get(flight, "IsLaunching"); f++)
                        yield return FastSteps(10);
                    bool launching = (bool)Get(flight, "IsLaunching");
                    yield return FastSteps(50);
                    float height = drone.transform.position.y - groundY;

                    Report($"TAKEOFF IN START: mode after start() {modeAfterStart}, target {target:F3} m, height reached {height:F3} m " +
                           $"(script {script:F2} m, keyboard {keyboard:F2} m)");
                    Assert.IsFalse(launching, "takeoff never finished");
                    Assert.AreEqual(script, target, 0.01f, "takeoff target above the ground");
                    Assert.AreEqual(script, height, 0.1f, "height reached");
                    Assert.AreEqual("Pcmd", modeAfterStart, "mode after start()");
                    Assert.IsFalse(scriptTask.IsCompleted, "the script stopped early: " + scriptTask.Exception);
                }
                finally
                {
                    ClosePythonInterface();
                }
            }
            Assert.IsEmpty(errors, string.Join("\n", errors));
        }
    }
}
