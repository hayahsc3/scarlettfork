using System;
using System.IO;

namespace Scarlett.Services
{
    /// <summary>
    /// The louder navigation sounds (Settings → Language and sound → Sound boost): short clicks and tones made here as
    /// 16-bit mono WAV, since the stock ones are recorded quiet and ElementSoundPlayer's own volume is already at its top.
    /// A louder level is a fuller tone driven harder into a soft limiter, never past full scale. No WinUI: linked into the tests.
    /// </summary>
    internal static class UiSoundSynth
    {
        public const int SampleRate = 44100;

        /// <summary>Boost levels: 0 is the stock sounds, 1..3 the synthesized ones, each louder.</summary>
        public const int MaxLevel = 3;

        /// <summary>The loudness of a level as the peak it is driven to (0–1) and the drive into the limiter.</summary>
        private static (double Peak, double Drive) Level(int level) => level switch
        {
            1 => (0.55, 1.5),
            2 => (0.80, 2.5),
            _ => (0.98, 4.0),
        };

        /// <summary>A sound's pitch (Hz), length (ms) and how fast it dies away (higher is shorter).</summary>
        public readonly record struct Voice(double Hz, int Ms, double Decay);

        public static Voice VoiceOf(string kind) => kind switch
        {
            "Focus" => new(1250, 45, 70),
            "MoveNext" => new(1000, 60, 55),
            "MovePrevious" => new(850, 60, 55),
            "Invoke" => new(1500, 90, 40),
            "Show" => new(700, 140, 28),
            "Hide" => new(520, 140, 28),
            "GoBack" => new(600, 100, 38),
            _ => new(1100, 60, 55),
        };

        /// <summary>The WAV file's bytes for <paramref name="voice"/> at <paramref name="level"/> (clamped to 1..<see cref="MaxLevel"/>).</summary>
        public static byte[] Wav(Voice voice, int level)
        {
            level = Math.Clamp(level, 1, MaxLevel);
            var (peak, drive) = Level(level);
            int count = SampleRate * voice.Ms / 1000;
            var samples = new short[count];
            double norm = Math.Tanh(drive);
            for (int i = 0; i < count; i++)
            {
                double t = (double)i / SampleRate;
                double env = Math.Exp(-voice.Decay * t);
                // A short attack so it doesn't pop, then the tone with its second and third harmonics for body.
                double attack = Math.Min(1.0, i / (SampleRate * 0.002));
                double w = 2 * Math.PI * voice.Hz * t;
                double raw = (Math.Sin(w) + 0.5 * Math.Sin(2 * w) + 0.25 * Math.Sin(3 * w)) / 1.75;
                double driven = Math.Tanh(raw * env * attack * drive) / norm;
                samples[i] = (short)Math.Round(Math.Clamp(driven * peak, -1.0, 1.0) * short.MaxValue);
            }
            return Pack(samples);
        }

        private static byte[] Pack(short[] samples)
        {
            int data = samples.Length * 2;
            using var ms = new MemoryStream(44 + data);
            using var w = new BinaryWriter(ms);
            w.Write("RIFF"u8); w.Write(36 + data); w.Write("WAVE"u8);
            w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(SampleRate); w.Write(SampleRate * 2); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8); w.Write(data);
            foreach (var s in samples) w.Write(s);
            return ms.ToArray();
        }
    }
}
