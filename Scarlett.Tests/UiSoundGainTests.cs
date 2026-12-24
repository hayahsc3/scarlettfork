using Scarlett.Services;
using System;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Sound gain: Windows' own navigation sounds with dB on top, valid WAV, never clipping.</summary>
    public class UiSoundGainTests
    {
        private static short[] Samples(byte[] wav)
        {
            var s = new short[(wav.Length - 44) / 2];
            Buffer.BlockCopy(wav, 44, s, 0, s.Length * 2);
            return s;
        }

        private static readonly short[] Quiet = { 0, 400, -800, 1200, -1600, 800, 0, -400 };

        [Fact]
        public void Six_decibels_double_a_quiet_sample_to_the_ear()
        {
            Assert.Equal(1.9953, UiSoundGain.Factor(6), 3); // 6 dB is a factor of 1.995, "double" to the ear
            var loud = Samples(UiSoundGain.Wav(Quiet, 6));
            for (int i = 0; i < Quiet.Length; i++)
                Assert.InRange(Math.Abs(loud[i] - Quiet[i] * UiSoundGain.Factor(6)), 0, 2);
        }

        [Fact]
        public void No_gain_leaves_the_samples_as_they_are()
        {
            var same = Samples(UiSoundGain.Wav(Quiet, 0));
            for (int i = 0; i < Quiet.Length; i++) Assert.InRange(Math.Abs(same[i] - Quiet[i]), 0, 1);
        }

        [Fact]
        public void A_loud_one_bends_below_full_scale_and_keeps_its_direction()
        {
            var peaks = new short[] { 20000, -20000, 32767, -32768, 1000 };
            var out30 = Samples(UiSoundGain.Wav(peaks, UiSoundGain.MaxDb));
            Assert.All(out30, v => Assert.InRange((int)v, -short.MaxValue, short.MaxValue));
            Assert.True(out30[0] > 0 && out30[1] < 0 && out30[2] > 0 && out30[3] < 0);
            Assert.True(out30[2] >= out30[0]);
        }

        [Fact]
        public void The_limiter_is_continuous_at_its_knee_and_rises_with_the_input()
        {
            Assert.Equal(0.8, UiSoundGain.Limit(0.8), 6);
            double previous = 0;
            for (double x = 0; x <= 4; x += 0.25)
            {
                double y = UiSoundGain.Limit(x);
                Assert.True(y >= previous && y < 1.0);
                previous = y;
            }
        }

        [Fact]
        public void The_gain_is_held_to_its_range_and_the_file_is_a_mono_wav()
        {
            Assert.Equal(UiSoundGain.Factor(0), UiSoundGain.Factor(-8));
            Assert.Equal(UiSoundGain.Factor(UiSoundGain.MaxDb), UiSoundGain.Factor(99));
            var wav = UiSoundGain.Wav(Quiet, 4);
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
            Assert.Equal(44 + Quiet.Length * 2, wav.Length);
            Assert.Equal(UiSoundGain.SampleRate, BitConverter.ToInt32(wav, 24));
        }

        [Theory]
        [InlineData("Focus", 5)] [InlineData("Invoke", 1)] [InlineData("GoBack", 1)] [InlineData("MovePrevious", 1)] [InlineData("Nonsense", 0)]
        public void Each_kind_names_the_windows_files(string kind, int count)
        {
            var files = UiSoundGain.Files(kind);
            Assert.Equal(count, files.Length);
            Assert.All(files, f => Assert.EndsWith("_48000Hz.raw", f));
        }
    }
}
