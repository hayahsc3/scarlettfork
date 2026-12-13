using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>The colour maths and the ready-made looks of <see cref="DisplayColor"/> (no Windows here, so the tests link this file).</summary>
    internal static partial class DisplayColor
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
        public static DisplayProfile Find(string use, IEnumerable<DisplayProfile> profiles)
        {
            if (use.StartsWith('@') && Presets.FirstOrDefault(x => PresetKey(x.Id) == use) is { Look: { } look }) return look;
            return profiles.FirstOrDefault(p => p.Name == use) ?? new DisplayProfile();
        }
    }
}
