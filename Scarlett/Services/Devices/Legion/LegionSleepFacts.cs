using Scarlett.Services.Power;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// What Enhanced sleep needs to know about a Legion Go, kept pure so the tests can check it. Enhanced sleep itself has
    /// not been tried on a Legion yet.
    /// </summary>
    internal static class LegionSleepFacts
    {
        /// <summary>
        /// How far in from its edge the power button's centre is, as a share of the lit screen's width. Every Legion's
        /// button is round. Measured on the top and front views in Lenovo's user guides, each mapped onto the screen
        /// through the body (and the volume keys, seen in both): the Go 2's line drawing
        /// (https://download.lenovo.com/pccbbs/pubs/legion_go_8/user_guide/en/index.html) puts it a quarter of the way in
        /// from the left, the original Go's (https://download.lenovo.com/pccbbs/pubs/legion_go_8apu1/user_guide/en/index.html)
        /// and the Go S's (https://download.lenovo.com/pccbbs/pubs/legion_go_s_8arp1/user_guide/en/go_s_win.html) pictures
        /// close to the right corner. Drawings, so about a percent either way.
        /// </summary>
        internal static double HintInset(LegionModel model) => model.Id switch
        {
            "legion-go-2" => 0.242,
            "legion-go-s" => 0.048,
            _ => 0.034,
        };

        /// <summary>How wide the round power button is, as a share of the lit screen's width (from the same drawings).</summary>
        internal static double ButtonDiameter(LegionModel model) => model.Id switch
        {
            "legion-go-2" => 0.061,
            "legion-go-s" => 0.048,
            _ => 0.05,
        };

        /// <summary>
        /// The power button is on the top edge at the LEFT: the Legion Go 2 (Lenovo's user guide,
        /// https://download.lenovo.com/pccbbs/pubs/legion_go_8/user_guide/en/index.html). The original Go and the Go S
        /// have it on the top edge at the right.
        /// </summary>
        internal static bool PowerButtonOnLeft(LegionModel model) => model.Id == "legion-go-2";

        /// <summary>
        /// The gamepad GamepadRestart switches on this controller: the USB interface carrying the XInput gamepad, never
        /// one of the interfaces Scarlett reads or writes the controller through.
        /// Go and Go 2: one USB composite device (the tablet's receiver) carries both controllers, attached or detached;
        /// its product id says the mode, and only 6182 / 61EB (Xbox mode, LegionButtons) have an XInput gamepad, so in
        /// any other mode there is nothing to switch. Read on a Go 2 (83N0, 17EF:61EB attached, 2026-12-11): interface 0
        /// is the gamepad ("Xbox 360 Controller for Windows", class XnaComposite, so Windows' xusb22 driver), and its HID
        /// collection is HID\VID_17EF&amp;PID_61EB&amp;IG_02 under USB\VID_17EF&amp;PID_61EB&amp;IG_02, a device xusb22
        /// adds under the interface; interface 1 is the keyboard, mouse and touchpad, interface 2 the vendor collection
        /// Legion L / R, the back buttons, the touchpad switch and the back-button remap use, interface 3 another HID
        /// device (the Go 2's LampArray). So 0 is switched and 1–3 are kept on. The original Go is taken to be laid out
        /// the same (InputPlumber reads its vendor reports on interface 2 too and takes the gamepad from its own xpad
        /// device: https://github.com/ShadowBlip/InputPlumber/blob/main/rootfs/usr/share/inputplumber/devices/50-legion_go.yaml).
        /// Go S: built-in controls 1A86:E310 / E311; Legion L / R come on interface 6 and settings go to interface 3
        /// (LegionButtons, LegionHid), both kept on; which interface its gamepad is on was not read on one
        /// (https://github.com/ShadowBlip/InputPlumber/blob/main/rootfs/usr/share/inputplumber/devices/50-legion_go_s.yaml).
        /// </summary>
        internal static GamepadInterfaceIds Gamepad(LegionControllerKind kind) => kind == LegionControllerKind.Detachable
            ? new GamepadInterfaceIds(0x17EF, new ushort[] { 0x6182, 0x61EB }, new[] { 1, 2, 3 }, ThroughXusb: true)
            : new GamepadInterfaceIds(0x1A86, new ushort[] { 0xE310, 0xE311 }, new[] { 3, 6 }, ThroughXusb: true);
    }
}
