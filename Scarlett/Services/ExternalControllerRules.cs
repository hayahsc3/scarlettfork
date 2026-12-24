using System;
using System.Collections.Generic;
using System.Globalization;

namespace Scarlett.Services
{
    /// <summary>What ExternalControllerSwitch does next with the built-in controls (<see cref="ExternalControllerRules.Decide"/>).</summary>
    internal enum BuiltInStep
    {
        /// <summary>Nothing now: things are as they should be, or nothing may be decided (screen off, switching off failed).</summary>
        Nothing,
        /// <summary>Not yet: look again after <see cref="BuiltInDecision.After"/>.</summary>
        Wait,
        /// <summary>Hold the built-in controls off (or switch them off again: they came back while held).</summary>
        TurnOff,
        /// <summary>Let go of the hold and switch the built-in controls on.</summary>
        TurnOn,
        /// <summary>The other controller has been gone long enough: what was chosen for its connection is forgotten.</summary>
        Forget,
    }

    /// <summary>A step, how long to wait before looking again (<see cref="BuiltInStep.Wait"/>), and why, for the log.</summary>
    internal readonly record struct BuiltInDecision(BuiltInStep Step, TimeSpan After, string Why)
    {
        public static BuiltInDecision Do(BuiltInStep step, string why) => new(step, TimeSpan.Zero, why);
        public static BuiltInDecision WaitFor(TimeSpan after, string why) => new(BuiltInStep.Wait, after, why);
    }

    /// <summary>What ExternalControllerSwitch knows when it decides (<see cref="ExternalControllerRules.Decide"/>).</summary>
    /// <param name="OtherConnected">Another controller (an external gamepad) is connected now.</param>
    /// <param name="Held">The built-in controls are held off for it (Devices.ControllerPowerHold).</param>
    /// <param name="Wanted">The built-in controls should be off while another controller is connected: the player's choice for this connection, else the setting.</param>
    /// <param name="Chosen">The player chose on or off for this connection (the Command Center tile).</param>
    /// <param name="ScreenOff">The screen is off (asleep, or about to be): nothing is decided until it is on.</param>
    /// <param name="SleepFlow">Enhanced sleep's flow is running (going to sleep, download mode, waking): the controller is its to switch.</param>
    /// <param name="GameFrozen">A game is frozen in Quick Resume and Scarlett is in front: no game runs now that the switch could go off under.</param>
    /// <param name="SinceRemoved">Since another controller last disconnected (<see cref="TimeSpan.MaxValue"/>: not in this run).</param>
    /// <param name="SinceWake">Since the device last woke or the screen came on (<see cref="TimeSpan.MaxValue"/>: not in this run).</param>
    /// <param name="SinceQuickResume">Since Quick Resume's games last changed: a game just resumed is still settling (<see cref="TimeSpan.MaxValue"/>: not in this run).</param>
    /// <param name="OffFailed">Switching the built-in controls off failed during this connection: not tried again until it ends or the player asks.</param>
    /// <param name="BuiltInBack">The built-in gamepad came back while held (something else switched it on), and may be switched off again.</param>
    internal readonly record struct ExternalControllerFacts(bool OtherConnected, bool Held, bool Wanted, bool Chosen, bool ScreenOff,
        bool SleepFlow, bool GameFrozen, TimeSpan SinceRemoved, TimeSpan SinceWake, TimeSpan SinceQuickResume, bool OffFailed, bool BuiltInBack);

    /// <summary>A gamepad as Windows lists it: its USB ids and its name, which Windows is only asked for when the pad counts.</summary>
    internal readonly record struct ListedPad(ushort VendorId, ushort ProductId, Func<string> Name);

    /// <summary>
    /// The decisions of ExternalControllerSwitch, free of Windows calls, so they are tested: which gamepads count as
    /// another controller, and what to do with the built-in controls. Switching the built-in controls on comes first and
    /// isn't held back by anything but a short wait for the other controller to come back (a Bluetooth blip, or the
    /// reconnect after a wake), so no one is left without controls; switching them off waits for every frozen game to
    /// be resumed while Scarlett is in front (a controller change while a game is frozen can crash it once it runs) and for
    /// a resumed one to settle. A game frozen in the background while another one is played doesn't hold it back.
    /// </summary>
    internal static class ExternalControllerRules
    {
        /// <summary>How long the last other controller must be gone before the built-in controls come back on.</summary>
        public static readonly TimeSpan Debounce = TimeSpan.FromSeconds(1.5);

        /// <summary>How long after a wake a Bluetooth controller gets to connect again before the built-in controls come back on.</summary>
        public static readonly TimeSpan WakeGrace = TimeSpan.FromSeconds(5);

        /// <summary>How long a game that left Quick Resume runs before the built-in controls go off under it.</summary>
        public static readonly TimeSpan ResumeSettle = TimeSpan.FromSeconds(3);

        /// <summary>How often a frozen game is looked at again while Scarlett is in front (a game launched from Home doesn't change Quick Resume).</summary>
        public static readonly TimeSpan FrozenRecheck = TimeSpan.FromSeconds(5);

        /// <summary>How often Enhanced sleep's flow is looked at again while it runs.</summary>
        public static readonly TimeSpan SleepFlowRecheck = TimeSpan.FromSeconds(2);

        /// <summary>
        /// A gamepad with these USB ids, which Windows lists as a gamepad, is another controller: not a handheld's own
        /// (<paramref name="builtIn"/>), and not a virtual one, which comes and goes with the built-in controls: Steam
        /// Input's (vendor 28DE), or a pad-emulation driver's shown as a wired Xbox 360 controller (045E:028E). Those ids
        /// are also a real wired Xbox 360 controller's and what many third-party pads and receivers report (8BitDo's
        /// 2.4 GHz adapters among them), so they count when such a pad is plugged into USB (<paramref name="real360"/>,
        /// Xbox360Pads.ExternalCount: plugged in from outside, not virtual, not a handheld's own).
        /// </summary>
        public static bool IsOtherController(ushort vendorId, ushort productId, bool builtIn, bool real360) =>
            !builtIn && vendorId != 0x28DE && !(vendorId == 0x045E && productId == 0x028E && !real360);

        /// <summary>
        /// The other controllers among the gamepads Windows lists, by USB ids and name, leaving out the ids in
        /// <paramref name="tied"/> (they went with the built-in controls earlier in this run: <see cref="WentWithBuiltIn"/>).
        /// Pads shown as a wired Xbox 360 controller (045E:028E) count only as often as such devices are plugged in from
        /// outside: <paramref name="externalXbox360"/>, asked at most once, and only when there is such a pad.
        /// </summary>
        public static IEnumerable<(string Id, string Name)> Others(IEnumerable<ListedPad> pads, ICollection<string> tied,
            Func<ushort, ushort, bool> isBuiltIn, Func<int> externalXbox360)
        {
            int? external360 = null;
            foreach (var pad in pads)
            {
                ushort vid = pad.VendorId, pid = pad.ProductId;
                string id = $"{vid:X4}:{pid:X4}";
                if (tied.Contains(id)) continue;
                bool xbox360 = vid == 0x045E && pid == 0x028E;
                // 045E:028E is a real pad's, a virtual one's or a handheld's own: the devices say which (asked once per look).
                if (xbox360) external360 ??= externalXbox360();
                if (!IsOtherController(vid, pid, isBuiltIn(vid, pid), real360: external360 > 0)) continue;
                if (xbox360 && external360-- <= 0) continue;
                yield return (id, pad.Name());
            }
        }

        /// <summary>
        /// How soon after the built-in controls went off a counted controller must be gone to have gone with them.
        /// </summary>
        public static readonly TimeSpan TiedWindow = TimeSpan.FromSeconds(5);

        /// <summary>
        /// The loop guard: the controller the built-in controls went off for is gone within <see cref="TiedWindow"/> of
        /// that, so it was part of them (a handheld whose own gamepad Windows shows under other ids). They come back on at
        /// once and its ids don't count again, or the controls would go off and on for ever.
        /// </summary>
        /// <param name="anyCounted">A controller was counted when the built-in controls went off.</param>
        /// <param name="sinceOff">Since that switch ended (<see cref="TimeSpan.MaxValue"/>: none, or still under way).</param>
        public static bool WentWithBuiltIn(bool held, bool otherConnected, bool anyCounted, TimeSpan sinceOff) =>
            held && !otherConnected && anyCounted && sinceOff < TiedWindow;

        /// <summary>What <see cref="JudgeXbox360"/> says of a pad plugged in from outside.</summary>
        public const string External = "external";

        /// <summary>
        /// Whether a present 045E:028E device is a pad plugged in from outside (<see cref="External"/>), or why it isn't:
        /// "virtual", "handheld's own (…)" or "part of this PC". See Xbox360Pads for what tells them apart.
        /// </summary>
        /// <param name="partOfThisPc">Windows counts the device as part of this PC.</param>
        /// <param name="parents">The ids of the devices above it, the nearest first.</param>
        public static string JudgeXbox360(bool partOfThisPc, IEnumerable<string> parents, Func<ushort, ushort, bool> isBuiltIn)
        {
            if (partOfThisPc) return "part of this PC";
            bool nearest = true;
            foreach (var parentId in parents)
            {
                bool usb = parentId.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase);
                if (nearest && !usb) return $"virtual (under {parentId})";
                nearest = false;
                if (!usb) break;
                if (UsbIds(parentId) is (ushort vid, ushort pid) && isBuiltIn(vid, pid)) return $"handheld's own (under {parentId})";
            }
            return External;
        }

        /// <summary>The VID and PID in a device id such as USB\VID_0B05&PID_1ABE&MI_02\…, or null.</summary>
        private static (ushort, ushort)? UsbIds(string id)
        {
            int v = id.IndexOf("VID_", StringComparison.OrdinalIgnoreCase), p = id.IndexOf("PID_", StringComparison.OrdinalIgnoreCase);
            if (v < 0 || p < 0 || v + 8 > id.Length || p + 8 > id.Length) return null;
            return ushort.TryParse(id.AsSpan(v + 4, 4), NumberStyles.HexNumber, null, out var vid)
                && ushort.TryParse(id.AsSpan(p + 4, 4), NumberStyles.HexNumber, null, out var pid) ? (vid, pid) : null;
        }

        /// <summary>
        /// A controller Windows lists only as a generic game controller (not a gamepad: <paramref name="gamepad"/> is
        /// false), such as an 8BitDo pad paired over Bluetooth in its plain HID mode. Most games and Scarlett itself
        /// can't use it, so the built-in controls stay on and the player is told once how to connect it instead. Not a
        /// handheld's own controls (which have such parts of their own), Steam Input's, or a Sony pad (Scarlett reads a
        /// DualSense itself).
        /// </summary>
        public static bool IsGenericController(ushort vendorId, bool builtIn, bool gamepad) =>
            !gamepad && !builtIn && vendorId != 0x28DE && vendorId != 0x054C;

        public static BuiltInDecision Decide(in ExternalControllerFacts f)
        {
            if (f.ScreenOff) return BuiltInDecision.Do(BuiltInStep.Nothing, "the screen is off");
            if (f.SleepFlow) return BuiltInDecision.WaitFor(SleepFlowRecheck, "Enhanced sleep's flow is running");

            if (!f.OtherConnected)
            {
                if (!f.Held && !f.Chosen && !f.OffFailed) return BuiltInDecision.Do(BuiltInStep.Nothing, "no other controller");
                var left = Max(Debounce - f.SinceRemoved, WakeGrace - f.SinceWake);
                if (left > TimeSpan.Zero) return BuiltInDecision.WaitFor(left, "waiting for the other controller to come back");
                return f.Held
                    ? BuiltInDecision.Do(BuiltInStep.TurnOn, "the other controller is gone")
                    : BuiltInDecision.Do(BuiltInStep.Forget, "the other controller is gone");
            }

            if (!f.Wanted)
                return f.Held
                    ? BuiltInDecision.Do(BuiltInStep.TurnOn, f.Chosen ? "turned back on for this connection" : "the setting is off")
                    : BuiltInDecision.Do(BuiltInStep.Nothing, "left on");

            if (f.Held && !f.BuiltInBack) return BuiltInDecision.Do(BuiltInStep.Nothing, "held off");
            if (f.OffFailed && !f.Held) return BuiltInDecision.Do(BuiltInStep.Nothing, "switching off failed for this connection");
            if (f.GameFrozen) return BuiltInDecision.WaitFor(FrozenRecheck, "a game is frozen in Quick Resume and Scarlett is in front: switching off waits for a game to run");
            if (f.SinceQuickResume < ResumeSettle) return BuiltInDecision.WaitFor(ResumeSettle - f.SinceQuickResume, "a game just left Quick Resume");
            return BuiltInDecision.Do(BuiltInStep.TurnOff, f.Held ? "the built-in gamepad came back while held" : "another controller is connected");
        }

        private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
    }
}
