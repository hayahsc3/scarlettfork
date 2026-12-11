using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    // ── Raw report log on a Legion Go (developer) ───────────────────
    // The same switch as on the Ally: off unless LocalState\dev-button-log exists when Scarlett starts. While on:
    //   · the controller's vendor reports (usage page 0xFFA0) are logged, first 32 bytes. They stream about 42 times a
    //     second with the sticks and motion in them, so a button report is logged only when its header or its button
    //     bytes (LegionButtons: front, face, back, extra and the wheel) change; any other report is logged when its
    //     header changes, or at most once a second;
    //   · keys typed by the controller's own keyboard interface (a Legion controller's USB ids only: no other
    //     keyboard's keys are read), for buttons the controller turns into keys;
    //   · system keys (AllyButtonsRawLog: never typing keys).
    // Everything goes to the usual log with "[AllyButtons] raw legion".
    public static partial class AllyButtons
    {
        private static readonly Dictionary<IntPtr, (byte[] Seen, long At)> _legionRawLast = new();

        /// <summary>Called on the Legion listener's thread once its vendor collection is registered.</summary>
        private static void StartLegionRawLog(IntPtr hwnd)
        {
            var keys = new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x06, dwFlags = 0x00000100 /* RIDEV_INPUTSINK */, hwndTarget = hwnd };
            bool keyboardOn = RegisterRawInputDevices(new[] { keys }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
            DebugLogger.Log("[AllyButtons] raw legion: report log on (dev-button-log): vendor reports when their buttons change"
                + (keyboardOn ? ", the controller's keys" : $"; keyboard registration failed: {Marshal.GetLastWin32Error()}"));
            SetTimer(hwnd, RawLogTimer, 200, IntPtr.Zero);
            StartSystemKeyLog();
        }

        /// <summary>
        /// Whether a keyboard's key may be read: only a Legion controller's own (Lenovo's detachable controllers, the
        /// Go S's built-in ones). Decided from the device's path, before its key is read.
        /// </summary>
        private static bool IsLegionControllerKeyboard(IntPtr device)
        {
            if (_rawSources.TryGetValue(device, out var known)) return !known.Ignored;
            string name = DeviceName(device);
            bool own = LegionButtons.IsControllerPath(name);
            _rawSources[device] = new RawSource { Tag = "key " + RawTag(name), Ignored = !own };
            if (own) DebugLogger.Log($"[AllyButtons] raw legion: controller keyboard {RawTag(name)}: {name}");
            return own;
        }

        /// <summary>Logs one vendor report of a Legion controller, when it says something new (see the notes above).</summary>
        private static void LogLegionRaw(IntPtr device, ReadOnlySpan<byte> report)
        {
            if (report.IsEmpty) return;
            byte[] seen;
            bool buttons = LegionButtons.FrontByteOf(report) is int at && report.Length > at + 7;
            if (buttons)
            {
                int front = LegionButtons.FrontByteOf(report)!.Value;
                // Header, the four button bytes, and the wheel's byte (0x80 idle; 0x81 up, 0xFF down on the Go).
                seen = new[] { report[0], report[1], report[2], report[front], report[front + 1], report[front + 2], report[front + 3], report[front + 7] };
            }
            else seen = report[..Math.Min(3, report.Length)].ToArray();
            long now = Environment.TickCount64;
            if (_legionRawLast.TryGetValue(device, out var last) && last.Seen.AsSpan().SequenceEqual(seen)
                && (buttons || now - last.At < 1000)) return;
            _legionRawLast[device] = (seen, now);
            string decoded = buttons && LegionButtons.Decode(Power.LegionControllerKind.Detachable, report) is { } held && held != 0 ? $" ({held})" : "";
            DebugLogger.Log($"[AllyButtons] raw legion size={report.Length}: {BitConverter.ToString(report[..Math.Min(32, report.Length)].ToArray())}{decoded}");
        }
    }
}
