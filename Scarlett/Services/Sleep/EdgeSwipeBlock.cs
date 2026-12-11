using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// Windows' swipes in from the screen edges (Task View from the bottom in Xbox mode, notifications from the right)
    /// held off while a sleep screen is up: a dark screen still takes touch, and a swipe there opened Task View under
    /// download mode on a Legion Go 2. Windows' own switch for it: a window that covers its display and has
    /// PKEY_EdgeGesture_DisableTouchWhenFullscreen set gets no edge swipes while it is in front. Set on the windows a sleep
    /// screen can have in front (the sleep screen itself, Scarlett's own window, the game it covers) and taken off again
    /// when the flow ends. Nothing is changed in Windows' settings. UI thread.
    /// </summary>
    internal static class EdgeSwipeBlock
    {
        private static readonly List<IntPtr> Held = new();

        /// <summary>Hold the edge swipes off on these windows (none twice, none empty), logging what took and what is in front.</summary>
        internal static void Hold(params IntPtr[] windows)
        {
            var said = new StringBuilder();
            foreach (var window in windows)
            {
                if (window == IntPtr.Zero || Held.Contains(window)) continue;
                int result = Set(window, true);
                if (result >= 0) Held.Add(window);
                said.Append(said.Length == 0 ? "" : ", ").Append(Describe(window)).Append(result >= 0 ? " held" : $" refused (0x{result:X8})");
            }
            if (said.Length > 0) DebugLogger.Log($"[Sleep] edge swipes off: {said}; in front: {Describe(GetForegroundWindow())}");
        }

        /// <summary>Give the edge swipes back on every window they were held off on.</summary>
        internal static void Release()
        {
            if (Held.Count == 0) return;
            int failed = 0;
            foreach (var window in Held)
                if (IsWindow(window) && Set(window, false) < 0) failed++;
            DebugLogger.Log($"[Sleep] edge swipes back on {Held.Count} window(s){(failed > 0 ? $", {failed} refused" : "")}");
            Held.Clear();
        }

        private static int Set(IntPtr window, bool off)
        {
            try
            {
                var iid = typeof(IPropertyStore).GUID;
                int result = SHGetPropertyStoreForWindow(window, ref iid, out var store);
                if (result < 0 || store == null) return result < 0 ? result : -1;
                try
                {
                    var key = new PropertyKey { Format = new Guid("32CE38B2-2C9A-41B1-9BC5-B3784394AA44"), Id = 2 };
                    var value = new PropVariant { Kind = 11 /* VT_BOOL */, Bool = off ? (short)-1 : (short)0 };
                    result = store.SetValue(ref key, ref value);
                    return result < 0 ? result : store.Commit();
                }
                finally { Marshal.ReleaseComObject(store); }
            }
            catch (Exception ex) { return ex.HResult < 0 ? ex.HResult : -1; }
        }

        private static string Describe(IntPtr window)
        {
            if (window == IntPtr.Zero) return "nothing";
            var name = new StringBuilder(128);
            GetClassName(window, name, name.Capacity);
            GetWindowThreadProcessId(window, out uint process);
            string owner = "?";
            try { using var p = System.Diagnostics.Process.GetProcessById((int)process); owner = p.ProcessName; } catch { }
            return $"{owner} [{name}]";
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
            [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
            [PreserveSig] int Commit();
        }

        [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Format; public uint Id; }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PropVariant
        {
            [FieldOffset(0)] public ushort Kind;
            [FieldOffset(8)] public short Bool;
        }

        [DllImport("shell32.dll")]
        private static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? store);

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int size);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    }
}
