using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace UAVSim.Tests.PlayMode
{
    /// <summary>
    /// A Python program that disappears while UAVSim sends it an image (32 fragments, each acknowledged) must
    /// only lose its own connection: no exception, and the next program connects and is served. "closes" shuts
    /// the socket; "silent" leaves it open, and in the sync case answers only after UAVSim gave up. UAVSim
    /// waits for its 5 s timeout in every case. Uses the flight harness in FlightMotorTests.cs. Category "Python".
    /// Needs UDP ports 5064 and 5065 free.
    /// </summary>
    public partial class FlightMotorTests
    {
        private const byte SendNextHeader = 6, ColorImageHeader = 12, DownwardImageHeader = 33;
        private const int FragmentBytes = 640 * 480 * 4 / 32;

        [UnityTest, Category("Python")]
        public IEnumerator Python_DisconnectMidImage_NextScriptWorks(
            [Values(ColorImageHeader, DownwardImageHeader)] byte imageHeader, [Values("closes", "silent")] string how)
        {
            ClosePythonInterface();
            yield return Fly(DefaultDrone(), arm: false);
            object python = PythonOfCurrentLevel();
            Assert.IsNotNull(python, "LevelManager has no PythonInterface: are UDP ports 5064/5065 in use?\n" + string.Join("\n", errors));

            using (UdpClient lost = NewClient(), next = NewClient())
            {
                try
                {
                    yield return ConnectScript(lost);
                    Task<int> script = Task.Run(() =>
                    {
                        var sim = new IPEndPoint(IPAddress.Loopback, SyncPort);
                        var any = new IPEndPoint(IPAddress.Any, 0);
                        lost.Receive(ref any); // unity_update
                        lost.Send(new[] { imageHeader }, 1, sim);
                        int bytes = lost.Receive(ref any).Length;
                        if (how == "closes") lost.Close();
                        return bytes;
                    });

                    Exception thrown = null;
                    try { Call(python, "HandleUpdate"); }
                    catch (TargetInvocationException e) { thrown = e.InnerException; }
                    Assert.IsTrue(script.Wait(5000), "the client did not finish");
                    Report($"DISCONNECT {imageHeader} {how}: HandleUpdate threw {(thrown == null ? "nothing" : thrown.GetType().Name)}; logged: {string.Join(" | ", errors)}");

                    Assert.AreEqual(FragmentBytes, script.Result, "bytes in the first fragment");
                    Assert.IsNull(thrown, "HandleUpdate threw: " + thrown);
                    Assert.IsEmpty((bool[])Get(python, "ConnectedPrograms"), "the lost script is still connected");
                    Assert.IsTrue(errors.Exists(e => e.Contains("from Python")), "the lost script was not reported");
                    yield return null; // LevelManager.Update handles the disconnect
                    if (how == "silent") lost.Send(new[] { SendNextHeader }, 1, new IPEndPoint(IPAddress.Loopback, SyncPort));
                    errors.Clear();

                    yield return ConnectScript(next);
                    Task<byte[]> nextScript = Task.Run(() => AskPosition(next));
                    Call(python, "HandleUpdate");
                    Assert.IsTrue(nextScript.Wait(5000), "the next script did not finish");
                    Assert.AreEqual(12, nextScript.Result.Length, "the next script's reply");
                    Assert.AreEqual(new[] { true }, (bool[])Get(python, "ConnectedPrograms"), "the next script was dropped");
                    Assert.IsEmpty(errors, string.Join("\n", errors));
                }
                finally
                {
                    ClosePythonInterface();
                }
            }
        }

        [UnityTest, Category("Python")]
        public IEnumerator Python_AsyncDisconnectMidImage_NextScriptConnects([Values("closes", "silent")] string how)
        {
            ClosePythonInterface();
            yield return Fly(DefaultDrone(), arm: false);
            Assert.IsNotNull(PythonOfCurrentLevel(), "LevelManager has no PythonInterface: are UDP ports 5064/5065 in use?\n" + string.Join("\n", errors));

            // The async client logs from its own thread, which the harness's logMessageReceived does not see.
            var asyncErrors = new ConcurrentQueue<string>();
            Application.LogCallback onLog = (message, stack, type) =>
            {
                if (type == LogType.Error || type == LogType.Exception) asyncErrors.Enqueue(message);
            };
            Application.logMessageReceivedThreaded += onLog;

            using (UdpClient notebook = NewClient(), next = NewClient())
            {
                try
                {
                    notebook.Send(new[] { ColorImageHeader }, 1, new IPEndPoint(IPAddress.Loopback, AsyncPort));
                    yield return WaitForPacket(notebook, "no image fragment");
                    var from = new IPEndPoint(IPAddress.Any, 0);
                    Assert.AreEqual(FragmentBytes, notebook.Receive(ref from).Length, "bytes in the first fragment");
                    if (how == "closes") notebook.Close();

                    yield return ConnectScript(next);
                    Report($"ASYNC DISCONNECT {how}: next script connected; logged: {string.Join(" | ", asyncErrors)}");
                    Assert.AreEqual(1, asyncErrors.Count, "expected only the report of the lost program:\n" + string.Join("\n", asyncErrors));
                    StringAssert.Contains("stopped responding while UAVSim was sending", asyncErrors.First());
                }
                finally
                {
                    Application.logMessageReceivedThreaded -= onLog;
                    ClosePythonInterface();
                }
            }
        }

        /// <summary>
        /// A script killed while it waits for START must not keep the drone. "START first" lets UAVSim find out by
        /// calling it, which fails with a connection reset, and sends it an error packet that causes another one.
        /// </summary>
        [UnityTest, Category("Python")]
        public IEnumerator Python_KilledWhileIdle_NextScriptWorks([Values("connect", "START first")] string how)
        {
            ClosePythonInterface();
            yield return Fly(DefaultDrone(), arm: false);
            object python = PythonOfCurrentLevel();
            Assert.IsNotNull(python, "LevelManager has no PythonInterface: are UDP ports 5064/5065 in use?\n" + string.Join("\n", errors));

            using (UdpClient killed = NewClient(), next = NewClient())
            {
                try
                {
                    yield return ConnectScript(killed);
                    killed.Close();
                    if (how == "START first")
                    {
                        Call(python, "HandleStart");
                        Assert.IsTrue(errors.Exists(e => e.Contains("from Python")), "the killed script was not reported");
                        Assert.IsEmpty((bool[])Get(python, "ConnectedPrograms"), "the killed script is still connected");
                        yield return null; // LevelManager.Update handles the disconnect
                        errors.Clear();
                    }

                    yield return ConnectScript(next);
                    for (int call = 0; call < 2; call++)
                    {
                        Task<byte[]> script = Task.Run(() => AskPosition(next));
                        Call(python, "HandleUpdate");
                        Assert.IsTrue(script.Wait(6000), "the next script did not finish");
                        Assert.AreEqual(12, script.Result.Length, "the next script's reply");
                    }
                    Assert.AreEqual(new[] { true }, (bool[])Get(python, "ConnectedPrograms"), "the next script was dropped");
                    Assert.IsEmpty(errors, string.Join("\n", errors));
                }
                finally
                {
                    ClosePythonInterface();
                }
            }
        }

        /// <param name="address">Python binds its socket to every address; the other clients here bind to loopback.</param>
        [UnityTest, Category("Python")]
        public IEnumerator Python_SecondLiveScript_IsRefused([Values("127.0.0.1", "0.0.0.0")] string address)
        {
            ClosePythonInterface();
            yield return Fly(DefaultDrone(), arm: false);
            object python = PythonOfCurrentLevel();
            Assert.IsNotNull(python, "LevelManager has no PythonInterface: are UDP ports 5064/5065 in use?\n" + string.Join("\n", errors));

            using (UdpClient first = new UdpClient(new IPEndPoint(IPAddress.Parse(address), 0)), second = NewClient())
            {
                try
                {
                    first.Client.ReceiveTimeout = 5000;
                    yield return ConnectScript(first);
                    second.Send(new[] { ConnectHeader, ProtocolVersion }, 2, new IPEndPoint(IPAddress.Loopback, AsyncPort));
                    yield return WaitForPacket(second, "no reply to the second script");
                    var from = new IPEndPoint(IPAddress.Any, 0);
                    Assert.AreEqual(new byte[] { 0, 3 }, second.Receive(ref from), "expected error, no_free_car");

                    Task<byte[]> script = Task.Run(() => AskPosition(first));
                    Call(python, "HandleUpdate");
                    Assert.IsTrue(script.Wait(6000), "the first script did not finish");
                    Assert.AreEqual(12, script.Result.Length, "the first script's reply");
                    Assert.AreEqual(new[] { true }, (bool[])Get(python, "ConnectedPrograms"));
                }
                finally
                {
                    ClosePythonInterface();
                }
            }
        }

        private static UdpClient NewClient()
        {
            var client = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            client.Client.ReceiveTimeout = 5000;
            return client;
        }

        /// <summary>Connects the way the lab library does: repeats the request every 0.25 s until it is answered.</summary>
        private static IEnumerator ConnectScript(UdpClient client)
        {
            float deadline = Time.realtimeSinceStartup + 8f, nextTry = 0f;
            while (client.Available == 0 && Time.realtimeSinceStartup < deadline)
            {
                if (Time.realtimeSinceStartup >= nextTry)
                {
                    client.Send(new[] { ConnectHeader, ProtocolVersion }, 2, new IPEndPoint(IPAddress.Loopback, AsyncPort));
                    nextTry = Time.realtimeSinceStartup + 0.25f;
                }
                yield return null;
            }
            Assert.Greater(client.Available, 0, "no reply to connect");
            var from = new IPEndPoint(IPAddress.Any, 0);
            Assert.AreEqual(new byte[] { ConnectHeader, 0 }, client.Receive(ref from), "connect reply");
        }

        private static IEnumerator WaitForPacket(UdpClient client, string message)
        {
            float deadline = Time.realtimeSinceStartup + 5f;
            while (client.Available == 0 && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.Greater(client.Available, 0, message);
        }

        /// <summary>One update() that calls get_position. Returns the reply; run it on a worker thread.</summary>
        private static byte[] AskPosition(UdpClient client)
        {
            var sim = new IPEndPoint(IPAddress.Loopback, SyncPort);
            var any = new IPEndPoint(IPAddress.Any, 0);
            client.Receive(ref any); // unity_update
            client.Send(new[] { PositionHeader }, 1, sim);
            byte[] data = client.Receive(ref any);
            client.Send(new[] { FinishedHeader }, 1, sim);
            return data;
        }
    }
}
