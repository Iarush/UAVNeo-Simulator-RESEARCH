using System;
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
    /// Python header 39, physics_get_position: a loopback UDP client connects the way the lab library does
    /// and must get 12 bytes, little-endian float32 x (east), y (up), z (north) in metres. Uses the flight
    /// harness in FlightMotorTests.cs. Category "Python". Needs UDP ports 5064 and 5065 free.
    /// </summary>
    public partial class FlightMotorTests
    {
        private const byte ConnectHeader = 1, FinishedHeader = 5, PositionHeader = 39, ProtocolVersion = 1;
        private const int SyncPort = 5065, AsyncPort = 5064;

        [Test, Category("Python")]
        public void PythonHeader_GetPositionIs39()
        {
            Type header = GameType("PythonInterface").GetNestedType("Header", AnyMember);
            Assert.IsNotNull(header, "PythonInterface.Header not found");
            Assert.AreEqual((int)PositionHeader, Convert.ToInt32(Enum.Parse(header, "physics_get_position")));
        }

        [UnityTest, Category("Python")]
        public IEnumerator Python_GetPosition_Returns12BytesOfTransformPosition()
        {
            // An earlier flight test may have left its level's Python sockets open.
            ClosePythonInterface();
            yield return Fly(DefaultDrone(), arm: false);
            object python = PythonOfCurrentLevel();
            Assert.IsNotNull(python, "LevelManager has no PythonInterface: are UDP ports 5064/5065 in use?\n" + string.Join("\n", errors));

            using (var client = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                try
                {
                    client.Client.ReceiveTimeout = 3000;
                    client.Send(new[] { ConnectHeader, ProtocolVersion }, 2, new IPEndPoint(IPAddress.Loopback, AsyncPort));
                    float deadline = Time.realtimeSinceStartup + 5f;
                    while (client.Available == 0 && Time.realtimeSinceStartup < deadline) yield return null;
                    Assert.Greater(client.Available, 0, "no reply to connect");
                    var from = new IPEndPoint(IPAddress.Any, 0);
                    Assert.AreEqual(new byte[] { ConnectHeader, 0 }, client.Receive(ref from), "connect reply");

                    // A different value on every axis, so a swapped axis or sign fails.
                    drone.transform.position += new Vector3(1.25f, 2.5f, -3.75f);
                    Vector3 expected = drone.transform.position;

                    // HandleUpdate blocks the main thread while it serves Python, so the client runs on a worker.
                    Task<byte[]> script = Task.Run(() =>
                    {
                        var sim = new IPEndPoint(IPAddress.Loopback, SyncPort);
                        var any = new IPEndPoint(IPAddress.Any, 0);
                        client.Receive(ref any); // unity_update
                        client.Send(new[] { PositionHeader }, 1, sim);
                        byte[] data = client.Receive(ref any);
                        client.Send(new[] { FinishedHeader }, 1, sim);
                        return data;
                    });
                    Call(python, "HandleUpdate");
                    Assert.IsTrue(script.Wait(5000), "the client did not finish");
                    byte[] reply = script.Result;

                    Report($"GET POSITION: {reply.Length} bytes {BitConverter.ToString(reply)}, transform.position {expected:F6}");
                    Assert.IsTrue(BitConverter.IsLittleEndian);
                    Assert.AreEqual(12, reply.Length);
                    Assert.AreEqual(expected.x, BitConverter.ToSingle(reply, 0), 0f, "x (east)");
                    Assert.AreEqual(expected.y, BitConverter.ToSingle(reply, 4), 0f, "y (up)");
                    Assert.AreEqual(expected.z, BitConverter.ToSingle(reply, 8), 0f, "z (north)");
                    Assert.AreEqual(expected, (Vector3)Get(Get(drone, "Physics"), "Position"), "PhysicsModule.Position");
                }
                finally
                {
                    ClosePythonInterface();
                }
            }
            Assert.IsEmpty(errors, string.Join("\n", errors));
        }

        private static object PythonOfCurrentLevel()
        {
            object level = GetStatic(GameType("LevelManager"), "instance");
            return ReferenceEquals(level, null) ? null : Get(level, "pythonInterface");
        }

        private static void ClosePythonInterface()
        {
            object python = PythonOfCurrentLevel();
            if (python != null) Call(python, "HandleExit");
        }
    }
}
