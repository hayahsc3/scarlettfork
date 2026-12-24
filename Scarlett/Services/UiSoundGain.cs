using System.Linq;
using System;
using System.IO;

namespace Scarlett.Services
{
    /// <summary>
    /// Sound gain (Settings → Language and sound): the navigation sounds are Windows' own (the Focus, Invoke, Show, Hide,
    /// MoveNext, MovePrevious and GoBack files in <c>Windows\Media</c>, raw 48 kHz 16-bit mono), recorded quiet, and
    /// ElementSoundPlayer's volume is already at its top. They are played from here with a gain in dB on top, run
    /// through a soft limiter above 80% of full scale so a loud one bends instead of clipping. The sounds stay Windows'.
    /// No WinUI: linked into the tests.
    /// </summary>
    internal static class UiSoundGain
    {
        public const int SampleRate = 48000;

        /// <summary>The gain steps: 2 dB each, up to <see cref="MaxDb"/>.</summary>
        public const int StepDb = 2, MaxDb = 30;

        /// <summary>The Windows file names for a sound kind: Focus has five variants, the others one.</summary>
        public static string[] Files(string kind) => kind == "Focus"
            ? new[] { "Focus0", "Focus1", "Focus2", "Focus3", "Focus4" }.Select(Raw).ToArray()
            : kind is "GoBack" or "Hide" or "Invoke" or "MoveNext" or "MovePrevious" or "Show" ? new[] { Raw(kind) } : Array.Empty<string>();

        private static string Raw(string name) => name + "_48000Hz.raw";

        public static string MediaFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media");

        /// <summary>The samples of a raw 16-bit little-endian mono file, or null when it can't be read.</summary>
        public static short[]? ReadRaw(string path)
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                if (bytes.Length < 2) return null;
                var s = new short[bytes.Length / 2];
                Buffer.BlockCopy(bytes, 0, s, 0, s.Length * 2);
                return s;
            }
            catch { return null; }
        }

        /// <summary>The gain as a factor: +6 dB doubles the amplitude.</summary>
        public static double Factor(int db) => Math.Pow(10, Math.Clamp(db, 0, MaxDb) / 20.0);

        private const double Knee = 0.8;

        /// <summary>A sample (-1..1) times the gain; above the knee it bends toward full scale and never reaches it.</summary>
        public static double Limit(double x)
        {
            double a = Math.Abs(x);
            if (a <= Knee) return x;
            double bent = Knee + (1 - Knee) * Math.Tanh((a - Knee) / (1 - Knee));
            return Math.Sign(x) * bent;
        }

        /// <summary>The WAV file's bytes for <paramref name="samples"/> with <paramref name="db"/> of gain.</summary>
        public static byte[] Wav(short[] samples, int db)
        {
            double factor = Factor(db);
            int data = samples.Length * 2;
            using var ms = new MemoryStream(44 + data);
            using var w = new BinaryWriter(ms);
            w.Write("RIFF"u8); w.Write(36 + data); w.Write("WAVE"u8);
            w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(SampleRate); w.Write(SampleRate * 2); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8); w.Write(data);
            foreach (var s in samples)
                w.Write((short)Math.Round(Math.Clamp(Limit(s / 32768.0 * factor), -1.0, 1.0) * short.MaxValue));
            return ms.ToArray();
        }
    }
}
