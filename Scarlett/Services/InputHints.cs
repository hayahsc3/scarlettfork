using Microsoft.UI.Dispatching;
using Scarlett.Models;
using System;

namespace Scarlett.Services
{
    /// <summary>
    /// Tells <see cref="PadFace"/> about the keyboard and the mouse, so the prompts show keys to someone who uses them. A key
    /// counts everywhere. The mouse counts on a living-room PC only: a handheld's trackpad and gyro are part of its controller,
    /// and its player would see the buttons change under a brushing thumb. Nothing runs in the background: a timer looks once,
    /// a moment after a key or the first movement, whether a controller sent it.
    /// UI thread.
    /// </summary>
    internal static class InputHints
    {
        private static DispatcherQueueTimer? _settle;
        private static bool _realKey;

        /// <summary>Someone sits at a real keyboard: a key of it was used, and no controller or finger since.</summary>
        internal static bool KeysInUse => _realKey && PadFace.Keyboard;

        /// <summary>Start with the UI thread's dispatcher (MainWindow).</summary>
        internal static void Init(DispatcherQueue dispatcher)
        {
            _settle = dispatcher.CreateTimer();
            _settle.Interval = TimeSpan.FromMilliseconds(PadFace.SettleMs + 10);
            _settle.IsRepeating = false;
            _settle.Tick += (_, _) => { if (!PadFace.Settle(Environment.TickCount64)) _settle.Start(); };
        }

        /// <summary>A key that is one of Scarlett's buttons, or a shortcut of its own. Not one typed on the touch keyboard.</summary>
        internal static void Key()
        {
            if (_realKey && PadFace.Keyboard) return;
            if (OnScreenKeyboard.Up(out _)) return;
            _realKey = true;
            if (PadFace.Keyboard) return; // the mouse brought the keys before
            PadFace.KeyUsed(Environment.TickCount64);
            Look();
        }

        /// <summary>The mouse or trackpad really moved, or a button or the wheel was used, over Scarlett.</summary>
        internal static void Mouse()
        {
            bool counts = DeviceProfile.IsLivingRoom && !PadFace.Keyboard;
            PadFace.MouseUsed(Environment.TickCount64, counts);
            if (!counts) return;
            _realKey = false; // a controller was used since the last key, or sent it: the mouse alone doesn't mean a keyboard
            Look();
        }

        /// <summary>A finger on the screen: whoever used the keyboard before may have put it away, so the touch keyboard is offered again.</summary>
        internal static void Touch() => _realKey = false;

        private static void Look()
        {
            if (_settle is { IsRunning: false }) _settle.Start();
        }
    }
}
