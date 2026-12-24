using System;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    internal sealed class LivingRoomHotkeys(IntPtr window, Action menu, Action home) : IDisposable
    {
        private const int MenuId = 1, HomeId = 2;
        private const uint Modifiers = 0x4006; // Ctrl + Shift, no repeats
        private readonly UIntPtr _subclassId = new(0x5343u);
        private SubclassProc? _proc;
        private bool _menuRegistered, _homeRegistered, _withHome;

        /// <param name="home">Ctrl+Shift+H too (a living-room PC's way back to Scarlett); Ctrl+Shift+M alone otherwise.</param>
        internal void Enable(bool home)
        {
            if (_proc != null && _withHome == home) return;
            Dispose();
            _withHome = home;
            _proc = Dispatch;
            if (!SetWindowSubclass(window, _proc, _subclassId, UIntPtr.Zero))
            {
                _proc = null;
                DebugLogger.Log("[Input] could not install living-room hotkeys");
                return;
            }
            _menuRegistered = RegisterHotKey(window, MenuId, Modifiers, 'M');
            _homeRegistered = home && RegisterHotKey(window, HomeId, Modifiers, 'H');
            if (!_menuRegistered || (home && !_homeRegistered))
                DebugLogger.Log($"[Input] hotkey registration: menu={_menuRegistered}, home={_homeRegistered}");
        }

        public void Dispose()
        {
            if (_proc == null) return;
            if (_menuRegistered) UnregisterHotKey(window, MenuId);
            if (_homeRegistered) UnregisterHotKey(window, HomeId);
            RemoveWindowSubclass(window, _proc, _subclassId);
            _menuRegistered = _homeRegistered = false;
            _proc = null;
        }

        private IntPtr Dispatch(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
        {
            if (message == 0x0312 /* WM_HOTKEY */)
            {
                InputHints.Key(); // what opens shows keys
                if (wParam.ToInt32() == MenuId) { menu(); return IntPtr.Zero; }
                if (wParam.ToInt32() == HomeId) { home(); return IntPtr.Zero; }
            }
            return DefSubclassProc(hwnd, message, wParam, lParam);
        }

        private delegate IntPtr SubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);
        [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, UIntPtr data);
        [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);
        [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    }
}
