using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Scarlett.Services
{
    /// <summary>
    /// Holds back Windows' own controller keys while desktop controls are on (the rule is GamepadKeyBlock): a low-level
    /// keyboard hook that swallows them for one window, the one desktop controls are on for, and only while that
    /// window is in front. Nothing else is touched: keyboard keys, the keys the Desktop map sends and the Xbox button
    /// pass. Over Game Bar, Start, a game or Scarlett itself desktop controls are off and so is this.
    /// The hook lives on a thread of its own that does nothing else, since Windows calls it for every key pressed
    /// anywhere and drops a hook that answers late. It is set only while there is a window to hold the keys back for,
    /// and it goes with Scarlett's process, so the controller can't be left without its Windows keys.
    /// </summary>
    internal static class GamepadKeyMute
    {
        private const int WH_KEYBOARD_LL = 13;
        private const uint WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104, WM_APP = 0x8000;

        private static readonly object Gate = new();
        private static readonly HookProc Proc = OnKey; // kept alive: Windows holds only a pointer to it
        private static readonly GamepadKeyBlock Block = new();
        private static Thread? _thread;
        private static uint _threadId;
        private static IntPtr _window;
        private static bool _failed;

        // The hook's thread only.
        private static IntPtr _hook;
        private static int _swallowed;

        /// <summary>
        /// Hold Windows' controller keys back while <paramref name="window"/> is in front, or stop with IntPtr.Zero.
        /// Any thread; returns at once.
        /// </summary>
        internal static void Set(IntPtr window)
        {
            lock (Gate)
            {
                if (Volatile.Read(ref _window) == window) return;
                Volatile.Write(ref _window, window);
                if (_failed) return;
                if (_thread == null)
                {
                    if (window == IntPtr.Zero) return;
                    using var ready = new ManualResetEventSlim();
                    var thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "GamepadKeyMute", Priority = ThreadPriority.AboveNormal };
                    thread.Start();
                    // The thread has to have its message queue before anything can be posted to it.
                    if (!ready.Wait(1000))
                    {
                        _failed = true;
                        DebugLogger.Log("[Desktop] Windows' controller keys can't be held back: the hook's thread didn't start");
                        return;
                    }
                    _thread = thread;
                }
                if (!PostThreadMessage(_threadId, WM_APP, IntPtr.Zero, IntPtr.Zero))
                    DebugLogger.Log($"[Desktop] Windows' controller keys: the hook's thread can't be reached ({Marshal.GetLastWin32Error()})");
            }
        }

        /// <summary>For the log: whether Windows' controller keys pass, or are held back while a window is in front.</summary>
        internal static string State
        {
            get
            {
                var window = Volatile.Read(ref _window);
                return window == IntPtr.Zero ? "pass" : $"held back over window 0x{window:X}";
            }
        }

        private static void Run(ManualResetEventSlim ready)
        {
            _threadId = GetCurrentThreadId();
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // makes the queue
            ready.Set();
            try
            {
                Apply();
                while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
                    if (message.Message == WM_APP) Apply();
            }
            catch (Exception ex) { DebugLogger.Log($"[Desktop] Windows' controller keys: {ex.GetType().Name} {ex.Message}"); }
            finally { Unhook(); }
        }

        /// <summary>Set the hook when there is a window to hold keys back for, take it away when there is none. The hook's thread.</summary>
        private static void Apply()
        {
            bool wanted = Volatile.Read(ref _window) != IntPtr.Zero;
            if (wanted && _hook == IntPtr.Zero)
            {
                Block.Reset();
                _swallowed = 0;
                _hook = SetWindowsHookEx(WH_KEYBOARD_LL, Proc, GetModuleHandle(null), 0);
                if (_hook == IntPtr.Zero)
                    DebugLogger.Log($"[Desktop] Windows' controller keys can't be held back: the hook was refused ({Marshal.GetLastWin32Error()})");
            }
            else if (!wanted) Unhook();
        }

        private static void Unhook()
        {
            if (_hook == IntPtr.Zero) return;
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
            if (_swallowed > 0) DebugLogger.Log($"[Desktop] Windows' controller keys held back: {_swallowed}");
        }

        /// <summary>Called by Windows on the hook's thread for every key event, before any program sees it.</summary>
        private static IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (code >= 0)
                {
                    int key = Marshal.ReadInt32(lParam); // KBDLLHOOKSTRUCT.vkCode
                    if (GamepadKeyBlock.IsGamepadKey(key))
                    {
                        uint message = (uint)wParam.ToInt64();
                        IntPtr window = Volatile.Read(ref _window);
                        bool inFront = window != IntPtr.Zero && GetForegroundWindow() == window;
                        if (Block.Swallows(key, message is WM_KEYDOWN or WM_SYSKEYDOWN, inFront))
                        {
                            _swallowed++;
                            return (IntPtr)1;
                        }
                    }
                }
            }
            catch { }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct Msg
        {
            public IntPtr Window;
            public uint Message;
            public IntPtr WParam, LParam;
            public uint Time;
            public int X, Y;
        }

        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern int GetMessage(out Msg message, IntPtr window, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool PeekMessage(out Msg message, IntPtr window, uint min, uint max, uint remove);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool PostThreadMessage(uint thread, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    }
}
