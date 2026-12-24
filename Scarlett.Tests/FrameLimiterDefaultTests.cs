using Scarlett.Models;
using Scarlett.Services.FrameLimiter;
using System;
using System.IO;
using System.Text.Json;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Scarlett's frame limiter is on by default: new installs and settings saved without the switch read as on; a saved value is kept.</summary>
    public sealed class FrameLimiterDefaultTests
    {
        private static string Source(params string[] parts) =>
            File.ReadAllText(Path.Combine([LayoutCatalogTests.RepoRoot(), .. parts]));

        private static ScarlettSettingsData Read(string json) =>
            JsonSerializer.Deserialize(json, ScarlettJsonContext.Default.ScarlettSettingsData)!;

        [Fact]
        public void NewSettingsAreOn() => Assert.True(new ScarlettSettingsData().OwnFrameLimiter);

        [Theory]
        [InlineData("{}")]
        [InlineData("{ \"DefaultFrameLimit\": 40 }")]
        public void SettingsSavedWithoutTheSwitchReadAsOn(string json) => Assert.True(Read(json).OwnFrameLimiter);

        [Theory]
        [InlineData("{ \"OwnFrameLimiter\": false }", false)]
        [InlineData("{ \"OwnFrameLimiter\": true }", true)]
        public void ASavedValueIsKept(string json, bool expected) => Assert.Equal(expected, Read(json).OwnFrameLimiter);

        [Fact]
        public void OffSavedSurvivesARoundTrip()
        {
            string json = JsonSerializer.Serialize(new ScarlettSettingsData { OwnFrameLimiter = false }, ScarlettJsonContext.Default.ScarlettSettingsData);
            Assert.False(Read(json).OwnFrameLimiter);
        }

        [Fact]
        public void OnStillDoesNothingWithoutALimit() =>
            Assert.Equal(new LimiterChoice(LimiterAction.Nothing, LimiterReason.LimitOff),
                LimiterDecision.Decide(new LimiterFacts { SwitchOn = true, Limit = 0, GameInFront = true, Pid = 4242, LibraryInBuild = true }));

        [Fact]
        public void OnStillRefusesSmartAppControlAnd32BitGames()
        {
            var good = new LimiterFacts
            {
                SwitchOn = LimiterDecision.OnByDefault, Limit = 40, GameInFront = true, Pid = 4242, LibraryInBuild = true,
                Api = PresentApi.Dxgi, Opened = true, Is64Bit = true,
            };
            Assert.Equal(LimiterAction.Load, LimiterDecision.Decide(good).Action);
            Assert.Equal(LimiterReason.SmartAppControl, LimiterDecision.Decide(good with { SmartAppControlOn = true }).Reason);
            Assert.Equal(LimiterReason.NotX64, LimiterDecision.Decide(good with { Is64Bit = false }).Reason);
        }

        [Fact]
        public void TheLabelDropsExperimentalAndTheRiskSentenceStays()
        {
            foreach (string lang in new[] { "en-US", "es-ES", "id-ID", "it-IT", "pt-BR", "zh-CN" })
            {
                string resw = Source("Scarlett", "Strings", lang, "Resources.resw");
                int at = resw.IndexOf("<data name=\"OwnFrameLimiter\"", StringComparison.Ordinal);
                Assert.True(at >= 0, lang);
                int from = resw.IndexOf("<value>", at, StringComparison.Ordinal);
                string label = resw[from..resw.IndexOf("</value>", from, StringComparison.Ordinal)];
                foreach (string word in new[] { "xperiment", "ksperiment", "sperimentale", "实验" })
                    Assert.DoesNotContain(word, label);
            }
            string en = Source("Scarlett", "Strings", "en-US", "Resources.resw");
            Assert.Contains("could refuse to start, kick you or ban your account. Turn it off if a game misbehaves.", en);
        }
    }
}
