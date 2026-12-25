using System;
using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace UAVSim.Tests.PlayMode
{
    /// <summary>
    /// CustomDroneIndicator on objects made here, since the real UI is hand-built in the Editor. The import is
    /// written to the CustomFrameLoader statics directly; Build_ThenClear_FliesTheDefaultDrone in
    /// CustomFrameImportTests covers a real Build Drone. Game and TextMeshPro types are reached by name.
    /// </summary>
    public class CustomDroneIndicatorTests
    {
        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private GameObject host, panel;
        private Component script, label;
        private object savedPath, savedDensity;
        private object[] savedNodes;

        private static Type Loader => Game("CustomFrameLoader");
        private static IList Nodes => (IList)Loader.GetField("SelectedNodes").GetValue(null);

        [SetUp]
        public void SetUp()
        {
            savedPath = Loader.GetField("SelectedSTLPath").GetValue(null);
            savedDensity = Loader.GetField("SelectedDensity").GetValue(null);
            savedNodes = new object[Nodes.Count];
            Nodes.CopyTo(savedNodes, 0);
            Disarm();
        }

        [TearDown]
        public void TearDown()
        {
            if (host != null) Object.Destroy(host);
            if (panel != null) Object.Destroy(panel);
            Loader.GetField("SelectedSTLPath").SetValue(null, savedPath);
            Loader.GetField("SelectedDensity").SetValue(null, savedDensity);
            Nodes.Clear();
            foreach (object node in savedNodes) Nodes.Add(node);
        }

        [UnityTest]
        public IEnumerator Indicator_FollowsTheImport_AndClearResetsIt()
        {
            Make(withIndicator: true, withLabel: true);
            yield return null;
            Assert.IsFalse(panel.activeSelf, "shown with no import");

            // Browse alone stores the path; Begin would fall back to the default drone.
            Loader.GetField("SelectedSTLPath").SetValue(null, "C:/frames/my frame.stl");
            yield return null;
            Assert.IsFalse(panel.activeSelf, "shown for an STL that was not built");

            Arm("C:/frames/my frame.stl");
            yield return null;
            Assert.IsTrue(panel.activeSelf, "hidden with a built drone");
            Assert.AreEqual("Custom drone armed: my frame.stl", LabelText());

            Arm("C:/frames/other.stl");
            yield return null;
            Assert.AreEqual("Custom drone armed: other.stl", LabelText());

            script.GetType().GetMethod("ClearCustomDrone", Type.EmptyTypes).Invoke(script, null);
            Assert.IsFalse(panel.activeSelf, "still shown after Clear");
            Assert.AreEqual("", Loader.GetField("SelectedSTLPath").GetValue(null));
            Assert.AreEqual(1000f, Loader.GetField("SelectedDensity").GetValue(null));
            Assert.AreEqual(0, Nodes.Count);
            Assert.IsNull(Loader.GetField("cachedKey", Any).GetValue(null), "cached build kept");
            yield return null;
            Assert.IsFalse(panel.activeSelf);

            Arm("C:/frames/other.stl");
            yield return null;
            Assert.IsTrue(panel.activeSelf, "hidden after building again");
            Assert.AreEqual("Custom drone armed: other.stl", LabelText());
        }

        [UnityTest]
        public IEnumerator UnassignedFields_AreSafe([Values(false, true)] bool withLabel)
        {
            // Any exception or error log fails the test.
            Make(withIndicator: false, withLabel: withLabel);
            Arm("C:/frames/a.stl");
            yield return null;
            if (withLabel) Assert.AreEqual("Custom drone armed: a.stl", LabelText());
            script.GetType().GetMethod("ClearCustomDrone").Invoke(script, null);
            yield return null;
            Assert.AreEqual(0, Nodes.Count);
            if (withLabel) Assert.AreEqual("", LabelText());
        }

        [UnityTest]
        public IEnumerator ScriptOnItsOwnIndicator_WarnsAndKeepsRunning()
        {
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("cannot hide it"));
            host = new GameObject("indicator test host");
            host.SetActive(false);
            script = host.AddComponent(Game("CustomDroneIndicator"));
            script.GetType().GetField("indicator").SetValue(script, host);
            host.SetActive(true);
            yield return null;
            yield return null;
            Assert.IsTrue(host.activeSelf);
        }

        private void Make(bool withIndicator, bool withLabel)
        {
            host = new GameObject("indicator test host");
            host.SetActive(false); // so that the fields are set before Awake
            script = host.AddComponent(Game("CustomDroneIndicator"));
            panel = new GameObject("indicator test panel", typeof(RectTransform));
            if (withLabel)
            {
                label = panel.AddComponent(Type.GetType("TMPro.TextMeshProUGUI, Unity.TextMeshPro"));
                script.GetType().GetField("label").SetValue(script, label);
            }
            if (withIndicator) script.GetType().GetField("indicator").SetValue(script, panel);
            host.SetActive(true);
        }

        private string LabelText() => (string)label.GetType().GetProperty("text").GetValue(label);

        private static void Arm(string path)
        {
            Disarm();
            Type data = Loader.GetNestedType("NodeData");
            for (int i = 0; i < 4; i++) // type 0 is a motor
            {
                object node = Activator.CreateInstance(data);
                data.GetField("position").SetValue(node, new Vector3(i % 2 == 0 ? 0.15f : -0.15f, i < 2 ? 0.15f : -0.15f, 0f));
                data.GetField("massKg").SetValue(node, 0.05f);
                Nodes.Add(node);
            }
            Loader.GetField("SelectedDensity").SetValue(null, 1250f);
            Loader.GetField("SelectedSTLPath").SetValue(null, path);
        }

        private static void Disarm()
        {
            Loader.GetField("SelectedSTLPath").SetValue(null, "");
            Nodes.Clear();
        }

        private static Type Game(string name)
        {
            Type type = Type.GetType(name + ", Assembly-CSharp");
            Assert.IsNotNull(type, name + " not found in Assembly-CSharp");
            return type;
        }
    }
}
