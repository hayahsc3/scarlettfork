using Scarlett.Models;
using System;
using System.Linq;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    /// <summary>
    /// The screen's brightness, contrast, saturation and temperature: Scarlett puts a colour matrix over the whole desktop
    /// through Windows' Magnification API (the same one the Magnifier's colour filters use), so it works on any GPU and
    /// for any game Windows composes (borderless and windowed; a game with exclusive full screen may skip it). The effect
    /// lasts while Scarlett runs and is undone when it closes. What the matrix does is <see cref="MatrixFor"/> (tested).
    /// </summary>
    internal static partial class DisplayColor
    {
        /// <summary>The look in use now.</summary>
        public static DisplayProfile InUse(ScarlettSettingsData d) => Find(d.DisplayProfileInUse, d.DisplayProfiles);

        // ── Windows ──────────────────────────────────────────────────

        [StructLayout(LayoutKind.Sequential)]
        private struct MagColorEffect { [MarshalAs(UnmanagedType.ByValArray, SizeConst = 25)] public float[] Transform; }

        [DllImport("Magnification.dll")] private static extern bool MagInitialize();
        [DllImport("Magnification.dll")] private static extern bool MagUninitialize();
        [DllImport("Magnification.dll")] private static extern bool MagSetFullscreenColorEffect(ref MagColorEffect effect);

        private static bool _started;
        private static bool _failedNoted;
        private static Microsoft.UI.Dispatching.DispatcherQueue? _ui;

        /// <summary>Once, at start (UI thread: Magnification belongs to the thread that starts it): applies the saved look.</summary>
        public static void Start(Microsoft.UI.Dispatching.DispatcherQueue ui)
        {
            _ui = ui;
            Apply();
        }

        /// <summary>The system resumed from sleep (any thread): the look goes on again once the picture has settled.</summary>
        public static void OnSystemWake()
        {
            if (_ui is not { } ui) return;
            ui.TryEnqueue(() =>
            {
                var timer = ui.CreateTimer();
                timer.Interval = TimeSpan.FromSeconds(2);
                timer.IsRepeating = false;
                timer.Tick += (_, _) => Apply();
                timer.Start();
            });
        }

        /// <summary>Puts the look in use (the saved one) on the screen. UI thread.</summary>
        public static void Apply()
        {
            try
            {
                var look = InUse(SettingsStore.Data);
                if (look.IsNeutral && !_started) return; // nothing to undo, nothing to start
                if (!_started)
                {
                    if (!MagInitialize()) { NoteFailed("MagInitialize failed"); return; }
                    _started = true;
                }
                var effect = new MagColorEffect { Transform = MatrixFor(look) };
                if (!MagSetFullscreenColorEffect(ref effect)) NoteFailed("MagSetFullscreenColorEffect refused the look");
            }
            catch (Exception ex) { NoteFailed(ex.Message); }
        }

        /// <summary>Scarlett is closing: the original picture back.</summary>
        public static void ShutDown()
        {
            if (!_started) return;
            try { MagUninitialize(); } catch { }
            _started = false;
        }

        private static void NoteFailed(string why)
        {
            if (_failedNoted) return;
            _failedNoted = true;
            DebugLogger.Log($"[DisplayColor] {why}");
        }
    }
}
