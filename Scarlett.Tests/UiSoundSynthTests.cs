using Scarlett.Services;
using System;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Sound boost: the synthesized navigation sounds are valid WAV files, louder with each level, and never clip.</summary>
    public class UiSoundSynthTests
    {
        private static short[] Samples(byte[] wav)
        {
            var s = new short[(wav.Length - 44) / 2];
            Buffer.BlockCopy(wav, 44, s, 0, s.Length * 2);
            return s;
        }

        private static double Rms(short[] s)
        {
            double sum = 0;
            foreach (var v in s) sum += (double)v * v;
            return Math.Sqrt(sum / s.Length);
        }

        [Theory]
        [InlineData("Focus")] [InlineData("Invoke")] [InlineData("Show")] [InlineData("GoBack")] [InlineData("Other")]
        public void The_file_is_a_mono_16_bit_wav_of_the_voice_length(string kind)
        {
            var voice = UiSoundSynth.VoiceOf(kind);
            var wav = UiSoundSynth.Wav(voice, 2);
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
            Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
            Assert.Equal(44 + UiSoundSynth.SampleRate * voice.Ms / 1000 * 2, wav.Length);
            Assert.Equal(wav.Length - 8, BitConverter.ToInt32(wav, 4));
        }

        [Fact]
        public void Each_level_is_louder_than_the_one_before_and_none_passes_full_scale()
        {
            var voice = UiSoundSynth.VoiceOf("Focus");
            double previous = 0;
            for (int level = 1; level <= UiSoundSynth.MaxLevel; level++)
            {
                var s = Samples(UiSoundSynth.Wav(voice, level));
                double rms = Rms(s);
                Assert.True(rms > previous, $"level {level} is not louder");
                Assert.All(s, v => Assert.InRange((int)v, -short.MaxValue, short.MaxValue));
                previous = rms;
            }
        }

        [Fact]
        public void A_level_outside_the_range_is_held_to_it()
        {
            var voice = UiSoundSynth.VoiceOf("Invoke");
            Assert.Equal(UiSoundSynth.Wav(voice, 1), UiSoundSynth.Wav(voice, -4));
            Assert.Equal(UiSoundSynth.Wav(voice, UiSoundSynth.MaxLevel), UiSoundSynth.Wav(voice, 99));
        }
    }
}
