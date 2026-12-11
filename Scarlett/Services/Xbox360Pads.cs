using System;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    /// <summary>
    /// Whether a real wired Xbox 360 controller is plugged in. The ids 045E:028E are a real one's, and also what
    /// many third-party pads and their USB receivers report (8BitDo's 2.4 GHz adapters, PowerA, and others), but
    /// pad-emulation drivers (ViGEm, which Handheld Companion and DS4Windows use) give their virtual pads the same
    /// ids. Windows' gamepad list doesn't say which device a pad is, so this looks at the devices themselves: a real
    /// one is plugged into a USB hub (its parent is a USB device), a virtual one hangs off its driver's bus, which
    /// Windows enumerates from the root. Takes a few milliseconds.
    /// </summary>
    internal static class Xbox360Pads
    {
        private const string Prefix = @"USB\VID_045E&PID_028E\";
        private const uint FilterEnumerator = 0x1, FilterPresent = 0x100, CrSuccess = 0;

        /// <summary>At least one 045E:028E device is plugged into a USB hub (not a pad-emulation driver's bus).</summary>
        internal static bool RealPresent()
        {
            try
            {
                const uint flags = FilterEnumerator | FilterPresent;
                if (CM_Get_Device_ID_List_Size(out uint size, "USB", flags) != CrSuccess || size == 0) return false;
                var buffer = new char[size];
                if (CM_Get_Device_ID_List("USB", buffer, size, flags) != CrSuccess) return false;
                foreach (var id in new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!id.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    if (ParentId(id) is string parent && parent.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[ExternalController] couldn't list the USB devices: {ex.Message}"); }
            return false;
        }

        private static string? ParentId(string id)
        {
            if (CM_Locate_DevNode(out uint node, id, 0) != CrSuccess) return null;
            if (CM_Get_Parent(out uint parent, node, 0) != CrSuccess) return null;
            var buffer = new char[400];
            return CM_Get_Device_ID(parent, buffer, (uint)buffer.Length, 0) == CrSuccess ? new string(buffer).TrimEnd('\0') : null;
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_ID_List_SizeW")]
        private static extern uint CM_Get_Device_ID_List_Size(out uint size, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_ID_ListW")]
        private static extern uint CM_Get_Device_ID_List(string filter, [Out] char[] buffer, uint length, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Locate_DevNodeW")]
        private static extern uint CM_Locate_DevNode(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll")]
        private static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_IDW")]
        private static extern uint CM_Get_Device_ID(uint node, [Out] char[] buffer, uint length, uint flags);
    }
}
