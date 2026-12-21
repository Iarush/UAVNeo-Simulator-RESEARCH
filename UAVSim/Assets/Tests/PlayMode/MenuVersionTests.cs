using System;
using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace UAVSim.Tests.PlayMode
{
    /// <summary>The main-menu version label shows PlayerSettings.bundleVersion (Application.version).</summary>
    public class MenuVersionTests
    {
        [UnityTest]
        public IEnumerator MenuLabel_ShowsApplicationVersion()
        {
            SceneManager.LoadScene(0);
            yield return null;
            yield return null;

            Type menuType = Type.GetType("MainMenu, Assembly-CSharp");
            Assert.IsNotNull(menuType, "MainMenu not found in Assembly-CSharp");
            UnityEngine.Object menu = UnityEngine.Object.FindAnyObjectByType(menuType);
            Assert.IsNotNull(menu, "MainMenu not found in the menu scene");
            FieldInfo field = menuType.GetField("versionText", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(field, "MainMenu.versionText not found");
            var label = field.GetValue(menu) as Text;
            Assert.IsTrue(label != null, "versionText is not wired in Main.unity");
            Assert.IsTrue(label.isActiveAndEnabled, "the version label is hidden");
            Assert.AreEqual("Release v" + Application.version, label.text);
        }
    }
}
