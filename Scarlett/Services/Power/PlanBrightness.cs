using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// The brightness Windows' power plans keep ("Display brightness" of their Display settings), and
    /// <see cref="BrightnessHold"/> over the built-in screen: every plan Scarlett makes active for power goes through
    /// <see cref="Keep"/>, so a game's power mode never brings a brightness of its own.
    /// </summary>
    internal static class PlanBrightness
    {
        private static readonly BrightnessHold Hold = new(new Device());

        /// <summary>
        /// Makes <paramref name="plan"/> active through <paramref name="activate"/> with the brightness kept as it is
        /// (<see cref="BrightnessHold.Keep"/>). Blocks for the brightness read: off the UI thread.
        /// </summary>
        public static void Keep(Guid plan, Action activate) => _ = Hold.Keep(plan, activate);

        private sealed class Device : IPlanBrightnessDevice
        {
            private static Guid _subgroup = new("7516b95f-f776-4464-8c53-06167f40cc99"); // display
            private static Guid _setting = new("aded5e82-b909-4619-9949-f5d71dac0bcb");  // display brightness

            // Never waits longer than this for the display's answer (usually well under a tenth of it): the power limits wait
            // for the plan switch this comes before. No answer in time is as a display that doesn't report it.
            private static readonly TimeSpan LevelWait = TimeSpan.FromSeconds(1);

            public int? Level()
            {
                var read = Task.Run(ScreenBrightness.Get);
                return read.Wait(LevelWait) ? read.Result : null;
            }

            public void SetLevel(int percent) => ScreenBrightness.Set(percent);
            public int Changes => ScreenBrightness.Changes;
            public bool Dark => Sleep.ScreenPower.IsOff;

            public (uint Ac, uint Dc)? Stored(Guid plan)
            {
                if (PowerReadACValueIndex(IntPtr.Zero, ref plan, ref _subgroup, ref _setting, out uint ac) != 0) return null;
                if (PowerReadDCValueIndex(IntPtr.Zero, ref plan, ref _subgroup, ref _setting, out uint dc) != 0) return null;
                return (ac, dc);
            }

            public bool Store(Guid plan, uint percent)
            {
                uint ac = PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref _subgroup, ref _setting, percent);
                uint dc = PowerWriteDCValueIndex(IntPtr.Zero, ref plan, ref _subgroup, ref _setting, percent);
                return ac == 0 && dc == 0;
            }

            public void Log(string message) => DebugLogger.Log($"[Brightness] {message}");
        }

        [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint value);
    }
}
