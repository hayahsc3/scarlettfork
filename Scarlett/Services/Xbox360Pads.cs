using Scarlett.Services.Devices;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    /// <summary>
    /// How many wired Xbox 360 controllers are plugged in from outside. The ids 045E:028E are a real one's, and also
    /// what many third-party pads and their USB receivers report (8BitDo's 2.4 GHz adapters, PowerA, and others), but
    /// pad-emulation drivers (ViGEm, which Handheld Companion and DS4Windows use) give their virtual pads the same ids,
    /// and a handheld's own gamepad can show under them too. Windows' gamepad list doesn't say which device a pad is,
    /// so this looks at the devices themselves. One counts when it is plugged into a USB hub (a virtual one hangs off
    /// its driver's bus, which Windows enumerates from the root), no USB device above it is a handheld's own
    /// controller (<see cref="Handheld.IsBuiltInGamepad"/>), and Windows doesn't count it as part of this PC (built-in
    /// devices share the PC's container; a plugged-in one has its own). Takes a few milliseconds. What it finds is logged
    /// when it changes.
    /// </summary>
    internal static class Xbox360Pads
    {
        private const string Prefix = @"USB\VID_045E&PID_028E\";
        private const uint FilterEnumerator = 0x1, FilterPresent = 0x100, CrSuccess = 0;
        private const int MaxAncestors = 6;
        private static string? _lastLog;

        /// <summary>The 045E:028E devices plugged in from outside (not virtual, not a handheld's own).</summary>
        internal static int ExternalCount()
        {
            int count = 0;
            var log = new System.Text.StringBuilder();
            try
            {
                const uint flags = FilterEnumerator | FilterPresent;
                if (CM_Get_Device_ID_List_Size(out uint size, "USB", flags) != CrSuccess || size == 0) return 0;
                var buffer = new char[size];
                if (CM_Get_Device_ID_List("USB", buffer, size, flags) != CrSuccess) return 0;
                foreach (var id in new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!id.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    string verdict = Judge(id);
                    if (verdict == ExternalControllerRules.External) count++;
                    log.Append($" {id} -> {verdict};");
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[ExternalController] couldn't list the USB devices: {ex.Message}"); }
            var line = log.Length == 0 ? "none" : log.ToString().Trim();
            if (line != _lastLog)
            {
                _lastLog = line;
                DebugLogger.Log($"[ExternalController] Xbox 360-style devices: {line}");
            }
            return count;
        }

        /// <summary>"external", or why the device isn't: "virtual", "handheld's own (…)" or "part of this PC".</summary>
        private static string Judge(string id)
        {
            if (CM_Locate_DevNode(out uint node, id, 0) != CrSuccess) return "not found";
            return ExternalControllerRules.JudgeXbox360(InLocalMachine(node), Parents(node), Handheld.IsBuiltInGamepad);
        }

        /// <summary>The ids of the devices above this one, the nearest first, as far as they can be read.</summary>
        private static IEnumerable<string> Parents(uint node)
        {
            uint current = node;
            for (int level = 0; level < MaxAncestors; level++)
            {
                if (CM_Get_Parent(out uint parent, current, 0) != CrSuccess || DeviceId(parent) is not { } parentId) yield break;
                yield return parentId;
                current = parent;
            }
        }

        /// <summary>Windows counts the device as part of this PC (DEVPKEY_Device_InLocalMachineContainer).</summary>
        private static bool InLocalMachine(uint node)
        {
            var key = new DevPropKey { Fmtid = new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), Pid = 4 };
            var value = new byte[1];
            uint size = 1;
            return CM_Get_DevNode_Property(node, ref key, out _, value, ref size, 0) == CrSuccess && size >= 1 && value[0] != 0;
        }

        private static string? DeviceId(uint node)
        {
            var buffer = new char[400];
            return CM_Get_Device_ID(node, buffer, (uint)buffer.Length, 0) == CrSuccess ? new string(buffer).TrimEnd('\0') : null;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DevPropKey { public Guid Fmtid; public uint Pid; }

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
        [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_PropertyW")]
        private static extern uint CM_Get_DevNode_Property(uint node, ref DevPropKey key, out uint type, [Out] byte[] buffer, ref uint size, uint flags);
    }
}
