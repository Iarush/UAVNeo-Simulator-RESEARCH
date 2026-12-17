using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace UAVSim.Tests.PlayMode
{
    /// <summary>
    /// Propeller disc hitboxes (Flight.AddPropellerHitboxes) and what CrashSystem does when one hits
    /// something: bounce and sparks. Uses the flight harness in FlightMotorTests.cs.
    /// </summary>
    public partial class FlightMotorTests
    {
        [UnityTest]
        public IEnumerator PropHitbox_PlacedOnEachProp_DefaultDrone() { yield return PlacementCheck(DefaultDrone()); }

        [UnityTest]
        public IEnumerator PropHitbox_PlacedOnEachProp_Cube() { yield return PlacementCheck(Cube(0f)); }

        [UnityTest]
        public IEnumerator PropHitbox_BouncesAndSparks_DefaultDrone() { yield return BounceCheck(DefaultDrone()); }

        [UnityTest]
        public IEnumerator PropHitbox_BouncesAndSparks_Cube() { yield return BounceCheck(Cube(0f)); }

        private List<Transform> Props()
        {
            var props = new List<Transform>();
            foreach (Transform t in drone.GetComponentsInChildren<Transform>(true))
                if (t.name.StartsWith("Propeller_")) props.Add(t);
            return props;
        }

        private IEnumerator PlacementCheck(Frame frame)
        {
            yield return Fly(frame, arm: false);
            yield return Steps(2);

            List<Transform> props = Props();
            Assert.AreEqual(4, props.Count);
            float firstRadius = 0f;
            foreach (Transform prop in props)
            {
                var disc = (MeshCollider)Call(flight, "GetPropellerHitbox", prop);
                Assert.IsTrue(disc != null && disc.enabled && disc.convex, $"{prop.name} has no disc");
                Assert.AreEqual(drone.transform, disc.transform.parent, "the disc must not turn with the propeller");

                // Against the rendered propeller: same centre, and a radius equal to half the blade span.
                Renderer r = prop.GetComponentInChildren<Renderer>();
                MeshFilter mf = prop.GetComponentInChildren<MeshFilter>();
                Vector3 mesh = mf.sharedMesh.bounds.size;
                float radius = disc.transform.localScale.x;
                // The blade is long and thin, so its longest mesh side is its diameter.
                float span = Mathf.Max(mesh.x, Mathf.Max(mesh.y, mesh.z)) * mf.transform.lossyScale.x;
                float offset = Vector3.Distance(disc.transform.position, r.bounds.center);
                float tilt = Vector3.Angle(disc.transform.up, drone.transform.up);
                tilt = Mathf.Min(tilt, 180f - tilt);
                Report($"{frame.name} {prop.name}: disc centre {drone.transform.InverseTransformPoint(disc.transform.position):F3} " +
                       $"radius {radius:F3} m (blade span {span:F3} m), thickness {disc.transform.localScale.y:F3} m, " +
                       $"offset from rendered prop {offset * 1000:F1} mm, axis tilt {tilt:F2} deg");
                Assert.Less(offset, 0.005f, "disc is off the propeller");
                Assert.AreEqual(span / 2f, radius, 0.01f * radius, "disc radius");
                Assert.Less(tilt, 1f, "disc is not flat");
                if (firstRadius == 0f) firstRadius = radius;
                Assert.AreEqual(firstRadius, radius, 0.001f, "the four discs differ in size");
                Assert.AreEqual(2, disc.gameObject.layer, "the depth camera would see the drone's own propeller");
            }

            // A broken-off arm takes its disc with it, and Repair brings it back.
            var arms = (Transform[])Get(crash, "propellerTransforms");
            var broken = (Collider)Call(flight, "GetPropellerHitbox", arms[0]);
            Call(crash, "DetachArmGroup", 0, arms[0].position);
            Assert.IsFalse(broken.enabled, "disc stayed after its arm broke off");
            Call(crash, "Repair");
            Assert.IsTrue(broken.enabled, "disc not restored by Repair");
            Assert.IsEmpty(errors, string.Join("\n", errors));
        }

        private IEnumerator BounceCheck(Frame frame)
        {
            yield return Fly(frame);
            yield return FastSteps(50);

            Vector3[] diagonals = { new Vector3(1, 0, 1), new Vector3(-1, 0, 1), new Vector3(-1, 0, -1), new Vector3(1, 0, -1) };
            List<Transform> props = Props();
            int trial = 0;
            // 1 m/s is under PhysX's 2 m/s bounce threshold, 5 m/s is over it.
            foreach (float speed in new[] { 1f, 5f })
                foreach (Vector3 diagonal in diagonals)
                {
                    Vector3 origin = new Vector3(0f, 60f + 6f * trial++, 0f);
                    Vector3 dir = diagonal.normalized;
                    rb.position = origin; rb.rotation = Quaternion.identity;
                    drone.transform.SetPositionAndRotation(origin, Quaternion.identity);
                    rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero;
                    Set(flight, "TargetAltitude", origin.y);
                    Call(crash, "Repair");
                    yield return Steps(5);

                    // Wall square to the diagonal, just beyond the disc that leads that way.
                    float reach = 0f;
                    foreach (Transform prop in props)
                    {
                        var disc = (Collider)Call(flight, "GetPropellerHitbox", prop);
                        Vector3 rel = disc.transform.position - drone.transform.position;
                        reach = Mathf.Max(reach, Vector3.Dot(rel, dir) + disc.transform.localScale.x);
                    }
                    GameObject wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    wall.name = "HitboxTestWall";
                    wall.transform.position = drone.transform.position + dir * (reach + 0.15f + 0.5f);
                    wall.transform.rotation = Quaternion.LookRotation(dir);
                    wall.transform.localScale = new Vector3(4f, 4f, 1f);
                    Physics.SyncTransforms();
                    foreach (ParticleSystem old in Object.FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None))
                        if (old.name == "MetalSparks") Object.DestroyImmediate(old.gameObject);

                    rb.linearVelocity = dir * speed;
                    float back = 0f;
                    int sparks = 0;
                    for (int f = 0; f < 60 && !(back < -0.3f && sparks > 0); f++)
                    {
                        yield return Steps(1);
                        back = Mathf.Min(back, Vector3.Dot(rb.linearVelocity, dir));
                        foreach (ParticleSystem ps in Object.FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None))
                            if (ps.name == "MetalSparks") sparks++;
                    }
                    Object.Destroy(wall);
                    Report($"{frame.name} hit {diagonal} at {speed} m/s: velocity towards the wall went to {back:F2} m/s; sparks {(sparks > 0 ? "yes" : "no")}");
                    Assert.Less(back, -0.3f, $"no bounce off the wall ({diagonal}, {speed} m/s)");
                    Assert.Greater(sparks, 0, $"no sparks ({diagonal}, {speed} m/s)");
                }
            Assert.IsEmpty(errors, string.Join("\n", errors));
        }
    }
}
