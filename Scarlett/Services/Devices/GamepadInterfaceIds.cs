using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// Which device <see cref="GamepadRestart"/> switches off and on in Windows: the USB interface (MI_xx) above the
    /// built-in gamepad's XInput HID collection (IG_ in its id), on a controller with these USB ids. The setup script
    /// (<see cref="GamepadRestartScript"/>) looks the collection up with <see cref="HidPattern"/>, goes up to its interface
    /// with <see cref="UsbPattern"/> (PowerShell's -match, which ignores case, as <see cref="IsGamepadCollection"/> and
    /// <see cref="IsSwitchableInterface"/> do here), and refuses the interfaces the device's own extra buttons and
    /// settings use (<see cref="KeepInterfaces"/>), so switching the gamepad never takes those away. Pure: the tests check
    /// the patterns and the matching.
    /// </summary>
    /// <param name="VendorId">The controller's USB vendor id.</param>
    /// <param name="ProductIds">Its product ids with an XInput gamepad, in the order the patterns list them.</param>
    /// <param name="KeepInterfaces">USB interface numbers (MI_xx) that must never be switched; empty for none.</param>
    /// <param name="ThroughXusb">
    /// The collection belongs to Windows' Xbox 360 controller driver (xusb22): its id carries no MI_, and its parent is a
    /// device that driver adds under the interface (USB\…&amp;IG_xx), so the interface is found further up. False: the
    /// collection's id names its interface and its parent is that interface (the ROG Ally).
    /// </param>
    internal sealed record GamepadInterfaceIds(ushort VendorId, ushort[] ProductIds, int[] KeepInterfaces, bool ThroughXusb)
    {
        /// <summary>
        /// The ROG Ally's controller: 1B4C on the Ally X and the Xbox Allys, 1ABE on the original ROG Ally. Its patterns
        /// are the ones GamepadRestart always used, character for character.
        /// </summary>
        internal static readonly GamepadInterfaceIds Ally = new(0x0B05, new ushort[] { 0x1B4C, 0x1ABE }, Array.Empty<int>(), ThroughXusb: false);

        /// <summary>How many parents up the interface may be: one where the collection's parent is it, three otherwise.</summary>
        internal int ParentHops => ThroughXusb ? 3 : 1;

        private string Products => string.Join("|", ProductIds.Select(p => p.ToString("X4")));

        /// <summary>The gamepad's XInput HID collection on this controller (IG_ in its id).</summary>
        internal string HidPattern => ThroughXusb
            ? $@"^HID\\VID_{VendorId:X4}&PID_({Products})(&MI_[0-9A-F]{{2}})?&IG_"
            : $@"^HID\\VID_{VendorId:X4}&PID_({Products})&MI_[0-9A-F]{{2}}&IG_";

        /// <summary>
        /// The interface above the collection: one USB interface (MI_) of the controller, never the whole composite
        /// device, which would take every other interface with it, nor the xusb22 device under the interface.
        /// </summary>
        internal string UsbPattern => ThroughXusb
            ? $@"^USB\\VID_{VendorId:X4}&PID_({Products})&MI_[0-9A-F]{{2}}\\"
            : $@"^USB\\VID_{VendorId:X4}&PID_({Products})&MI_";

        /// <summary>The interfaces that must stay on, as a pattern on a USB instance id; null when there are none.</summary>
        internal string? KeepPattern => KeepInterfaces.Length == 0 ? null
            : $@"&MI_({string.Join("|", KeepInterfaces.Select(mi => mi.ToString("X2")))})(\\|$)";

        /// <summary>Ids aren't words: with Turkish settings "mi" and "MI" would else be different (they are to -match).</summary>
        private const RegexOptions AnyCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        /// <summary>A HID instance id is the gamepad's XInput collection on this controller.</summary>
        internal bool IsGamepadCollection(string instanceId) => Regex.IsMatch(instanceId, HidPattern, AnyCase);

        /// <summary>A USB instance id is an interface of this controller that may be switched (not one kept on).</summary>
        internal bool IsSwitchableInterface(string instanceId) =>
            Regex.IsMatch(instanceId, UsbPattern, AnyCase)
            && (KeepPattern is not string keep || !Regex.IsMatch(instanceId, keep, AnyCase));

        /// <summary>
        /// The device the setup script picks, from the collection's parents nearest first (DEVPKEY_Device_Parent, one
        /// after the other): the first of up to <see cref="ParentHops"/> that is one of this controller's interfaces, or
        /// null when none is or that one is kept on (the script then stops without setting anything up). The script does
        /// the same in PowerShell; this is its rule, for the tests.
        /// </summary>
        internal string? InterfaceToSwitch(IEnumerable<string> parents)
        {
            foreach (var parent in parents.Take(ParentHops))
            {
                if (!Regex.IsMatch(parent, UsbPattern, AnyCase)) continue;
                return IsSwitchableInterface(parent) ? parent : null;
            }
            return null;
        }

        /// <summary>A gamepad with these USB ids (as Windows.Gaming.Input reports them) is this controller's XInput gamepad.</summary>
        internal bool Matches(ushort vendorId, ushort productId) => vendorId == VendorId && Array.IndexOf(ProductIds, productId) >= 0;
    }
}
