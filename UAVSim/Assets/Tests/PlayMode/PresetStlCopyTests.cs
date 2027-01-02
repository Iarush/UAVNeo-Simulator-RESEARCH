using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace UAVSim.Tests.PlayMode
{
    /// <summary>
    /// Saving a preset stores a copy of its STL. Drives the real import panel; presets and STLs live in a temporary
    /// folder (DronePresetStore.DataDirectoryOverride, reset by TearDown), never in the user's preset file.
    /// </summary>
    public partial class CustomFrameImportTests
    {
        private string PresetJson => Path.Combine(tempDir, "data", "drone_presets.json");
        private string CopyFolder => Path.Combine(tempDir, "data", "drone_preset_stls");

        /// <summary>Every file in the copy folder, so left-over temporary files count too.</summary>
        private string[] Copies() => Directory.Exists(CopyFolder) ? Directory.GetFiles(CopyFolder, "*", SearchOption.AllDirectories) : new string[0];

        [UnityTest, Order(20)]
        public IEnumerator PresetCopy_OriginalDeleted_StillBuildsAndFlies()
        {
            yield return EnsureService();
            string original = UsePresetFolder("mine/frame.stl", null);
            Component page = null;
            yield return OpenPanel(original, "1000", p => page = p);
            SavePreset(page, "Cube");
            StringAssert.Contains("Saved preset 'Cube' (5 nodes).", StatusOf(page));
            File.Delete(original);

            // As after a restart: a new panel, which knows only the preset file.
            yield return OpenPanel(null, "", p => page = p);
            SelectPreset(page, "Cube");
            StringAssert.Contains("Loaded preset 'Cube'", StatusOf(page));
            Assert.AreEqual("File Path: " + original, TextOf(page, "selectedPathText"), "the panel must show the original file");

            Call(page, "OnBuildDroneClicked");
            yield return WaitForBuild(page);
            StringAssert.Contains("Built frame.stl at 1000", StatusOf(page));
            string copy = Copies().Single();
            Assert.AreEqual(Path.GetFullPath(copy), Path.GetFullPath((string)GetStatic(GameType("CustomFrameLoader"), "SelectedSTLPath")));

            // Saving again from the stored copy must not disturb the drone which was built from it.
            SavePreset(page, "cube");
            StringAssert.Contains("Updated preset 'cube'", StatusOf(page));
            Assert.AreEqual(copy, Copies().Single());
            Assert.AreEqual(original, Field(Presets().Single(), "stlPath"), "the original path was lost");

            yield return Begin(r => { });
            Assert.IsTrue(logLines.Contains(CacheLine), "Awake did not use the Build Drone result");
            Assert.IsFalse(errors.Exists(e => e.Contains("Using the default drone")), string.Join("\n", errors));
            Assert.AreEqual(1.7f, DroneMass(), 1e-4f, "Rigidbody mass");

            // Back at the menu the panel is refilled from the built drone, whose path is the copy.
            yield return OpenPanelAsIs(p => page = p);
            Assert.AreEqual("File Path: " + original, TextOf(page, "selectedPathText"), "after returning from flight");
        }

        [UnityTest, Order(21)]
        public IEnumerator PresetCopy_OldFormatPreset_UsesItsPathUnchanged()
        {
            string original = UsePresetFolder("mine/frame.stl", "old");
            Directory.CreateDirectory(Path.GetDirectoryName(PresetJson));
            string node(int type, string x, string y, string kg) => $"{{\"type\":{type},\"x\":{x},\"y\":{y},\"z\":0.0,\"massKg\":{kg}}}";
            string json = "{\"version\":1,\"presets\":[{\"name\":\"Old\",\"stlPath\":\"" + original.Replace("\\", "\\\\") + "\",\"density\":1000.0,\"nodes\":[" +
                          string.Join(",", node(0, "0.1", "0.1", "0.05"), node(0, "-0.1", "0.1", "0.05"), node(0, "-0.1", "-0.1", "0.05"), node(0, "0.1", "-0.1", "0.05")) + "]}]}";
            File.WriteAllText(PresetJson, json);

            Component page = null;
            yield return OpenPanel(null, "", p => page = p);
            SelectPreset(page, "Old");
            StringAssert.Contains("Loaded preset 'Old'", StatusOf(page));
            Assert.AreEqual(original, PrivateField(page, "selectedPath"));

            File.Delete(original);
            yield return OpenPanel(null, "", p => page = p);
            SelectPreset(page, "Old");
            StringAssert.Contains("Preset 'Old': frame.stl was not found.", StatusOf(page));
            Assert.AreEqual(json, File.ReadAllText(PresetJson), "loading changed the preset file");
            Assert.IsEmpty(Copies(), "loading made a copy");
        }

        [UnityTest, Order(22)]
        public IEnumerator PresetCopy_Overwrite_ReplacesTheCopy()
        {
            string first = UsePresetFolder("a/first.stl", "first"), second = UsePresetFolder("b/second.stl", "second");
            File.SetAttributes(first, FileAttributes.ReadOnly); // its copy must still be replaceable
            Component page = null;
            yield return OpenPanel(first, "1000", p => page = p);
            SavePreset(page, "P");
            string firstCopy = Copies().Single();
            File.SetAttributes(first, FileAttributes.Normal);

            // Kept while a built drone still uses it.
            SetStatic(GameType("CustomFrameLoader"), "SelectedSTLPath", firstCopy);
            SetPaths(page, second);
            SavePreset(page, "P");
            StringAssert.Contains("Updated preset 'P'", StatusOf(page));
            Assert.AreEqual(2, Copies().Length, "the copy in use was deleted");
            string secondCopy = Copies().Single(c => c != firstCopy);
            Assert.AreEqual("second", File.ReadAllText(secondCopy));

            SetStatic(GameType("CustomFrameLoader"), "SelectedSTLPath", "");
            SetPaths(page, first);
            SavePreset(page, "P");
            Assert.IsFalse(File.Exists(secondCopy), "the replaced copy was left behind");
            Assert.AreEqual("first", File.ReadAllText(CopyOf(Presets().Single())));
        }

        [UnityTest, Order(23)]
        public IEnumerator PresetCopy_SavedFromACopyUnderANewName_IsIndependent()
        {
            string original = UsePresetFolder("mine/frame.stl", "data");
            Component page = null;
            yield return OpenPanel(original, "1000", p => page = p);
            SavePreset(page, "A");
            File.Delete(original);
            SelectPreset(page, "A");
            SavePreset(page, "B");

            object a = Presets().Single(p => (string)Field(p, "name") == "A"), b = Presets().Single(p => (string)Field(p, "name") == "B");
            Assert.AreNotEqual(CopyOf(a), CopyOf(b));
            Assert.AreEqual("data", File.ReadAllText(CopyOf(a)));
            Assert.AreEqual("data", File.ReadAllText(CopyOf(b)));
            Assert.AreEqual(original, Field(b, "stlPath"));
        }

        [UnityTest, Order(24)]
        public IEnumerator PresetCopy_CopyFails_PresetIsSavedWithItsPath()
        {
            string first = UsePresetFolder("a/first.stl", "first"), second = UsePresetFolder("b/second.stl", "second");
            Component page = null;
            yield return OpenPanel(first, "1000", p => page = p);
            SavePreset(page, "P");
            string firstCopy = Copies().Single();

            SetPaths(page, second);
            errors.Clear();
            using (new FileStream(second, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                SavePreset(page, "P");
            Debug.Log("[PresetTest] " + StatusOf(page));
            StringAssert.Contains("Updated preset 'P' (5 nodes), but its STL could not be copied", StatusOf(page));
            Assert.IsTrue(errors.Exists(e => e.Contains("[DronePresetStore] Could not copy " + second)), string.Join("\n", errors));
            Assert.AreEqual(second, Field(Presets().Single(), "stlPath"));
            CollectionAssert.AreEqual(new[] { firstCopy }, Copies(), "the old copy must survive, with nothing half-written");
            Assert.AreEqual("first", File.ReadAllText(firstCopy));
            SelectPreset(page, "P");
            Assert.AreEqual(second, PrivateField(page, "selectedPath"));
        }

        [UnityTest, Order(25)]
        public IEnumerator PresetCopy_PresetFileNotWritten_KeepsTheOldPresetAndCopy()
        {
            string first = UsePresetFolder("a/first.stl", "first"), second = UsePresetFolder("b/second.stl", "second");
            Component page = null;
            yield return OpenPanel(first, "1000", p => page = p);
            SavePreset(page, "P");
            string json = File.ReadAllText(PresetJson), firstCopy = Copies().Single();

            Directory.CreateDirectory(PresetJson + ".tmp"); // the preset file is written through this name
            SetPaths(page, second);
            SavePreset(page, "P");
            StringAssert.Contains("Could not save the preset", StatusOf(page));
            Assert.AreEqual(json, File.ReadAllText(PresetJson));
            CollectionAssert.AreEqual(new[] { firstCopy }, Copies());
        }

        [UnityTest, Order(26)]
        public IEnumerator PresetCopy_SameFileNamesAndOddPresetNames_StayApart()
        {
            string a = UsePresetFolder("a/frame.stl", "a"), b = UsePresetFolder("b/frame.stl", "b");
            Component page = null;
            yield return OpenPanel(a, "1000", p => page = p);
            SavePreset(page, "../../up");
            SetPaths(page, b);
            SavePreset(page, "C:\\x:*?");

            Assert.AreEqual(2, Presets().Length);
            CollectionAssert.AreEquivalent(new[] { "a", "b" }, Presets().Select(p => File.ReadAllText(CopyOf(p))));
            Assert.IsTrue(Copies().All(c => Path.GetFileName(c) == "frame.stl"));
            CollectionAssert.AreEquivalent(new[] { "drone_presets.json" }, Directory.GetFiles(Path.Combine(tempDir, "data")).Select(Path.GetFileName));

            // A preset file edited by hand cannot point outside the copy folder.
            object preset = Presets()[0];
            string id = Path.GetFileName(Path.GetDirectoryName(CopyOf(preset)));
            foreach (string bad in new[] { "../drone_presets.json", "../../a/frame.stl", id + "/../x.stl", id + "/..\\x.stl", a, id })
            {
                preset.GetType().GetField("stlCopy").SetValue(preset, bad);
                Assert.AreEqual(Field(preset, "stlPath"), CopyOf(preset), bad);
            }
        }

        // ================================================================
        // Helpers
        // ================================================================

        /// <summary>Sends presets to a temporary folder and writes one STL there; null text copies the test cube.</summary>
        private string UsePresetFolder(string stlName, string text)
        {
            tempDir = tempDir ?? Path.Combine(Path.GetTempPath(), "uavsim-import-test-" + Guid.NewGuid().ToString("N"));
            SetStatic(GameType("DronePresetStore"), "DataDirectoryOverride", Path.Combine(tempDir, "data"));
            string path = Path.GetFullPath(Path.Combine(tempDir, stlName));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (text == null)
                File.Copy(CubeStl, path);
            else
                File.WriteAllText(path, text);
            return path;
        }

        private void SavePreset(Component page, string name)
        {
            StringAssert.StartsWith(tempDir, (string)GameType("DronePresetStore").GetProperty("FilePath").GetValue(null), "must not touch the user's presets");
            object input = page.GetType().GetField("presetNameInput").GetValue(page);
            input.GetType().GetProperty("text").SetValue(input, name);
            Call(page, "OnSavePresetClicked");
        }

        private static void SelectPreset(Component page, string name)
        {
            var presets = (IList)PrivateField(page, "presets");
            int index = presets.Cast<object>().ToList().FindIndex(p => (string)Field(p, "name") == name);
            Assert.GreaterOrEqual(index, 0, "no preset " + name);
            page.GetType().GetMethod("OnPresetSelected").Invoke(page, new object[] { index + 1 });
        }

        private static object[] Presets() => ((IList)GameType("DronePresetStore").GetMethod("LoadAll").Invoke(null, null)).Cast<object>().ToArray();

        private static string CopyOf(object preset) => (string)GameType("DronePresetStore").GetMethod("ResolveStl").Invoke(null, new[] { preset });

        private static object Field(object target, string name) => target.GetType().GetField(name).GetValue(target);

        private static object PrivateField(Component page, string name) =>
            page.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(page);

        private static string TextOf(Component page, string field)
        {
            object text = Field(page, field);
            return (string)text.GetType().GetProperty("text").GetValue(text);
        }

        private static IEnumerator WaitForBuild(Component page)
        {
            float deadline = Time.realtimeSinceStartup + 60f;
            while (PrivateField(page, "buildJob") != null && Time.realtimeSinceStartup < deadline) yield return null;
        }
    }
}
