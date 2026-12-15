using System;
using System.Reflection;
using NUnit.Framework;

namespace UAVSim.Tests.PlayMode
{
    /// <summary>
    /// Test isolation for the flight-tuning sliders (.plans/flight-tuning-settings-spec.md step 3).
    /// Batchmode tests share PlayerPrefs with the Editor on this machine, so a slider saved in a hand
    /// test would otherwise reach every flight test: MainMenu.BeginSimulation copies Settings into
    /// FlightTuning. Every flight fixture calls <see cref="ToDefaults"/> in its set-up. It resets the
    /// in-memory Settings fields and FlightTuning; it never writes PlayerPrefs.
    /// </summary>
    internal static class TuningIsolation
    {
        private const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

        private static Type Game(string name)
        {
            Type t = Type.GetType(name + ", Assembly-CSharp");
            Assert.IsNotNull(t, $"Game type {name} not found in Assembly-CSharp");
            return t;
        }

        /// <summary>All three sliders to default, in Settings (memory only) and in FlightTuning.</summary>
        public static void ToDefaults() => Set(float.NaN, float.NaN, 1f);

        /// <summary>
        /// Sets the three slider values as if saved and Begin pressed: Settings fields (memory only) and
        /// FlightTuning. NaN tilt or acceleration = the params file value.
        /// </summary>
        public static void Set(float tiltDeg, float accHor, float inertiaScale)
        {
            Type settings = Game("Settings");
            settings.GetField("FlightTiltMaxDeg", Static).SetValue(null, tiltDeg);
            settings.GetField("FlightAccHor", Static).SetValue(null, accHor);
            settings.GetField("FlightInertiaScale", Static).SetValue(null, inertiaScale);
            Game("FlightTuning").GetMethod("Set", Static).Invoke(null, new object[] { tiltDeg, accHor, inertiaScale });
        }
    }
}
