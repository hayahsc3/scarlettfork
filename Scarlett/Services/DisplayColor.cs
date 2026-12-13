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
    internal static class DisplayColor
    {
        /// <summary>The ends of every slider.</summary>
        public const int Min = -100, Max = 100, Step = 5;

        // The luminance weights saturation pulls the picture towards (Rec. 709).
        private const double LumR = 0.2126, LumG = 0.7152, LumB = 0.0722;

        /// <summary>The 5×5 matrix Magnification takes (row vectors: [r g b a 1] × M) for a look, 25 floats in row order.</summary>
        public static float[] MatrixFor(int brightness, int contrast, int saturation, int temperature)
        {
            double b = Math.Clamp(brightness, Min, Max) / 100.0 * 0.3;       // up to ±0.3 added to every channel
            double k = 1 + Math.Clamp(contrast, Min, Max) / 100.0;           // 0 (flat grey) … 2 (twice as hard)
            double sat = 1 + Math.Clamp(saturation, Min, Max) / 100.0;       // 0 (grey) … 2 (twice as vivid)
            double t = Math.Clamp(temperature, Min, Max) / 100.0;
            double[] gain = { 1 + 0.15 * t, 1, 1 - 0.25 * t };               // warmer: more red, less blue
            double[] lum = { LumR, LumG, LumB };

            var m = new float[25];
            for (int row = 0; row < 3; row++)
                for (int col = 0; col < 3; col++)
                {
                    double sat3 = (1 - sat) * lum[row] + (row == col ? sat : 0); // out[col] = sat·in[col] + (1-sat)·luminance(in)
                    m[row * 5 + col] = (float)(sat3 * k * gain[col]);
                }
            m[3 * 5 + 3] = 1; // alpha stays
            for (int col = 0; col < 3; col++) m[4 * 5 + col] = (float)(0.5 * (1 - k) * gain[col] + b);
            m[4 * 5 + 4] = 1;
            return m;
        }

        public static float[] MatrixFor(DisplayProfile p) => MatrixFor(p.Brightness, p.Contrast, p.Saturation, p.Temperature);

        /// <summary>The ready-made looks, in the order they are listed: their ID (what <c>DisplayProfileInUse</c> holds, after "@"), the name's string key and the sliders.</summary>
        public static readonly (string Id, string Key, DisplayProfile Look)[] Presets =
        {
            // Deep blacks and punchy colour, a little cool: the closest an LCD gets to an AMOLED panel.
            ("amoled", "DisplayPresetAmoled", new DisplayProfile { Brightness = -5, Contrast = 20, Saturation = 30, Temperature = -5 }),
            ("vivid", "DisplayPresetVivid", new DisplayProfile { Brightness = 5, Contrast = 10, Saturation = 45 }),
            ("cinema", "DisplayPresetCinema", new DisplayProfile { Brightness = -10, Contrast = 15, Saturation = -10, Temperature = 15 }),
        };

        /// <summary>What <c>DisplayProfileInUse</c> holds for a ready-made look.</summary>
        public static string PresetKey(string id) => "@" + id;

        /// <summary>The look in use: a ready-made one ("@id"), the saved profile named so, or the original picture.</summary>
        public static DisplayProfile InUse(ScarlettSettingsData d)
        {
            string use = d.DisplayProfileInUse;
            if (use.StartsWith('@') && Presets.FirstOrDefault(x => PresetKey(x.Id) == use) is { Look: { } look }) return look;
            return d.DisplayProfiles.FirstOrDefault(p => p.Name == use) ?? new DisplayProfile();
        }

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
