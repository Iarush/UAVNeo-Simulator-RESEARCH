using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace UAVSim.Tests.PlayMode
{
    /// <summary>
    /// CAD (right-handed Z-up: +X right, +Y forward, +Z up) must arrive in Unity (+X right, +Y up,
    /// +Z forward) unchanged in shape: the right way up and not mirrored. A cube cannot show this,
    /// so the frame here is deliberately lopsided: a slab with a post up (+Z) over the back-left, a
    /// long tab toward +X and a shorter one toward +Y. Uses the flight harness in FlightMotorTests.cs.
    /// </summary>
    public partial class FlightMotorTests
    {
        private const double AsymDensity = 1000;

        // Boxes in CAD millimetres (min, max). 0.1 mm gaps keep each a separate closed shell.
        private static readonly (Vector3 min, Vector3 max)[] AsymBoxes =
        {
            (new Vector3(-50f, -50f, -5f), new Vector3(50f, 50f, 5f)),       // slab
            (new Vector3(-30f, -30f, 5.1f), new Vector3(-10f, -10f, 45f)),   // post, +Z
            (new Vector3(50.1f, -10f, -5f), new Vector3(90f, 10f, 5f)),      // tab, +X
            (new Vector3(-5f, 50.1f, -5f), new Vector3(5f, 70f, 5f)),        // tab, +Y
        };

        private static Vector3 Swap(Vector3 v) => new Vector3(v.x, v.z, v.y);

        [UnityTest]
        public IEnumerator Orientation_AsymmetricFrame_UprightAndNotMirrored()
        {
            string stl = Path.Combine(Application.temporaryCachePath, "asymmetric_frame.stl");
            WriteBoxStl(stl);
            var frame = new Frame
            {
                name = "asymmetric", stl = stl, density = (float)AsymDensity,
                nodes = new List<Node>
                {
                    new Node(0, 0.15f, 0.15f, 0f, 0.05f), new Node(0, -0.15f, 0.15f, 0f, 0.05f),
                    new Node(0, 0.15f, -0.15f, 0f, 0.05f), new Node(0, -0.15f, -0.15f, 0f, 0.05f),
                    new Node(1, 0.02f, 0.03f, 0.01f, 0.2f),
                },
            };
            yield return Fly(frame, false);
            Assert.IsEmpty(errors, string.Join("\n", errors));

            // Mesh: post up, +X tab on +X, +Y tab forward (+Z).
            var loader = drone.GetComponent(GameType("CustomFrameLoader"));
            var visual = (MeshFilter)Get(loader, "customFrameVisual");
            Mesh mesh = visual.sharedMesh;
            Bounds b = mesh.bounds;
            Report($"mesh bounds min {b.min:F4} max {b.max:F4}");
            AssertNear(new Vector3(-0.05f, -0.005f, -0.05f), b.min, 1e-6f, "mesh min");
            AssertNear(new Vector3(0.09f, 0.045f, 0.07f), b.max, 1e-6f, "mesh max");

            Vector3[] v = mesh.vertices, n = mesh.normals;
            int[] t = mesh.triangles;
            double volume = 0;
            for (int i = 0; i < v.Length; i++)
            {
                if (v[i].y > 0.04f) Assert.IsTrue(v[i].x < 0f && v[i].z < 0f, $"post vertex not at back-left: {v[i]:F4}");
                if (v[i].x > 0.08f) Assert.Less(Mathf.Abs(v[i].z), 0.011f, $"+X tab vertex: {v[i]:F4}");
                if (v[i].z > 0.06f) Assert.Less(Mathf.Abs(v[i].x), 0.006f, $"+Y tab vertex: {v[i]:F4}");
            }
            for (int i = 0; i < t.Length; i += 3)
            {
                Vector3 a = v[t[i]], c1 = v[t[i + 1]], c2 = v[t[i + 2]];
                Assert.Greater(Vector3.Dot(Vector3.Cross(c1 - a, c2 - a), n[t[i]]), 0f, "triangle wound against its normal");
                volume += Vector3.Dot(a, Vector3.Cross(c1, c2)) / 6.0;
            }

            // Independent mass properties in CAD: boxes plus point masses.
            double mass = 0, expectedVolume = 0;
            Vector3 moment = Vector3.zero;
            var parts = new List<(float m, Vector3 c, Vector3 size)>();
            foreach (var box in AsymBoxes)
            {
                Vector3 size = (box.max - box.min) * 0.001f, centre = (box.max + box.min) * 0.0005f;
                double vol = (double)size.x * size.y * size.z;
                expectedVolume += vol;
                parts.Add(((float)(AsymDensity * vol), centre, size));
            }
            foreach (Node node in frame.nodes) parts.Add((node.kg, node.cad, Vector3.zero));
            foreach (var p in parts) { mass += p.m; moment += p.m * p.c; }
            Vector3 com = moment / (float)mass;
            var cad = new float[3, 3];
            foreach (var p in parts)
            {
                Vector3 d = p.c - com;
                for (int i = 0; i < 3; i++)
                {
                    cad[i, i] += p.m * (d.sqrMagnitude + (p.size.sqrMagnitude - p.size[i] * p.size[i]) / 12f);
                    for (int j = 0; j < 3; j++) cad[i, j] -= p.m * d[i] * d[j];
                }
            }

            Assert.AreEqual(expectedVolume, volume, expectedVolume * 1e-4, "signed volume (winding)");
            Assert.AreEqual(mass, rb.mass, mass * 1e-4, "mass");
            Report($"COM CAD {com:F6} -> Unity expected {Swap(com):F6}, rigidbody {rb.centerOfMass:F6}");
            AssertNear(Swap(com), rb.centerOfMass, 1e-5f, "COM");

            // Unity tensor = P I P (indices y and z exchanged), off-diagonal terms included.
            Matrix4x4 r = Matrix4x4.Rotate(rb.inertiaTensorRotation);
            Vector3 moments = rb.inertiaTensor;
            int[] swap = { 0, 2, 1 };
            float scale = Mathf.Max(cad[0, 0], cad[1, 1], cad[2, 2]), worst = 0f;
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                {
                    float actual = r[i, 0] * moments.x * r[j, 0] + r[i, 1] * moments.y * r[j, 1] + r[i, 2] * moments.z * r[j, 2];
                    worst = Mathf.Max(worst, Mathf.Abs(actual - cad[swap[i], swap[j]]) / scale);
                }
            Report($"inertia tensor max rel err {worst:E2}; CAD products xy {cad[0, 1]:E3} xz {cad[0, 2]:E3} yz {cad[1, 2]:E3}");
            Assert.Less(worst, 1e-4f, "inertia tensor");
        }

        [UnityTest]
        public IEnumerator Orientation_RotationConversionMatchesAxisSwap()
        {
            yield return null;
            var convert = GameType("StlMeshLoader").GetMethod("ConvertZUpToYUpRotation");
            Random.InitState(1);
            float worst = 0f;
            for (int i = 0; i < 200; i++)
            {
                Quaternion q = Random.rotationUniform;
                Vector3 v = Random.insideUnitSphere;
                var converted = (Quaternion)convert.Invoke(null, new object[] { q });
                worst = Mathf.Max(worst, (converted * Swap(v) - Swap(q * v)).magnitude);
            }
            Report($"q' * swap(v) vs swap(q * v): worst {worst:E2}");
            Assert.Less(worst, 1e-5f);
        }

        private static void AssertNear(Vector3 expected, Vector3 actual, float tolerance, string what) =>
            Assert.Less((expected - actual).magnitude, tolerance, $"{what}: expected {expected:F6}, got {actual:F6}");

        // Twelve outward triangles per box, counter-clockwise from outside (the STL convention).
        private static void WriteBoxStl(string path)
        {
            int[][] faces =
            {
                new[] { 0, 2, 3, 1 }, new[] { 4, 5, 7, 6 }, // -Z, +Z (corner bits: x=1, y=2, z=4)
                new[] { 0, 1, 5, 4 }, new[] { 2, 6, 7, 3 }, // -Y, +Y
                new[] { 0, 4, 6, 2 }, new[] { 1, 3, 7, 5 }, // -X, +X
            };
            var s = new StringBuilder("solid asym\n");
            foreach (var box in AsymBoxes)
            {
                Vector3 Corner(int i) => new Vector3((i & 1) == 0 ? box.min.x : box.max.x, (i & 2) == 0 ? box.min.y : box.max.y, (i & 4) == 0 ? box.min.z : box.max.z);
                foreach (int[] f in faces)
                    foreach (int[] tri in new[] { new[] { f[0], f[1], f[2] }, new[] { f[0], f[2], f[3] } })
                    {
                        Vector3 a = Corner(tri[0]), b = Corner(tri[1]), c = Corner(tri[2]);
                        Vector3 n = Vector3.Cross(b - a, c - a).normalized;
                        Assert.Greater(Vector3.Dot(n, a - (box.min + box.max) * 0.5f), 0f, "test STL face is inward");
                        s.Append(string.Format(CultureInfo.InvariantCulture, " facet normal {0} {1} {2}\n  outer loop\n", n.x, n.y, n.z));
                        foreach (Vector3 p in new[] { a, b, c })
                            s.Append(string.Format(CultureInfo.InvariantCulture, "   vertex {0} {1} {2}\n", p.x, p.y, p.z));
                        s.Append("  endloop\n endfacet\n");
                    }
            }
            s.Append("endsolid asym\n");
            File.WriteAllText(path, s.ToString());
        }
    }
}
