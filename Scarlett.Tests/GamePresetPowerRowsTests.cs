using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// A game's own power, screen and frame rate limit as the Game preset editor and its summary line show them and as
    /// they are written: the plugged-in side, "Windows decides", and the edges the other preset tests leave out.
    /// </summary>
    public sealed class GamePresetPowerRowsTests
    {
        private static PresetValues Normal() => new()
        {
            Width = 1920, Height = 1200, RefreshRate = 144, Rsr = false, RsrSharpness = 40, Fsr4 = false, FrameGen = false,
            CpuBoost = true, FanMode = "auto",
        };

        // ── The power rows ──────────────────────────────────────────────

        [Fact]
        public void WindowsDecidesIsShownAsThatNotAsTheNormalLimit()
        {
            var preset = new GamePreset { On = true, WattsBattery = 0, WattsPlugged = -1 };
            Assert.Equal(0, GamePresetEdits.PowerOf(preset, plugged: false, null, 0, normalWatts: 15).Watts);
            Assert.Equal(25, GamePresetEdits.PowerOf(preset, plugged: true, null, 0, normalWatts: 25).Watts); // none of its own
        }

        [Fact]
        public void PluggedInFollowsTheNormalSettingsAndStopsWhenChanged()
        {
            var preset = new GamePreset
            {
                On = true, WayBattery = "battery", DynamicFpsBattery = 45, WattsBattery = 12, WattsPlugged = 30, NormalPowerPlugged = true,
            };
            Assert.True(GamePresetEdits.FollowNormalPower(preset, "dynamic", "dynamic", 40, 60));
            Assert.Equal(("dynamic", 60, -1), (preset.WayPlugged, preset.DynamicFpsPlugged, preset.WattsPlugged));
            Assert.Equal(("battery", 45, 12), (preset.WayBattery, preset.DynamicFpsBattery, preset.WattsBattery)); // its own
            Assert.False(GamePresetEdits.FollowNormalPower(preset, "dynamic", "dynamic", 40, 60)); // nothing new
            // Only the normal target moved: that counts too.
            Assert.True(GamePresetEdits.FollowNormalPower(preset, "dynamic", "dynamic", 40, 72));
            Assert.Equal(72, preset.DynamicFpsPlugged);

            // Changed for this game: it keeps what it followed, at the normal limit of 25 W, and only plugged in.
            GamePresetEdits.OwnPower(preset, plugged: true, normalWatts: 25);
            Assert.False(preset.NormalPowerPlugged);
            Assert.Equal(("dynamic", 72, 25), (preset.WayPlugged, preset.DynamicFpsPlugged, preset.WattsPlugged));
            Assert.Equal(12, preset.WattsBattery);
        }

        [Fact]
        public void TheSummaryNamesPluggedInOnlyWhereItPlaysDifferently()
        {
            static PowerView Dynamic(int fps, int watts) => new(PowerWay.Dynamic, watts, fps, 0, false);
            static PowerView Manual(int watts, int fps) => new(PowerWay.Manual, watts, fps, 0, false);
            // Dynamic is its target: the limit underneath isn't said.
            Assert.True(GamePresetEdits.SamePower(Dynamic(45, 15), Dynamic(45, 25)));
            Assert.False(GamePresetEdits.SamePower(Dynamic(45, 15), Dynamic(60, 15)));
            // Manual is its watts: a target left from Dynamic isn't said.
            Assert.True(GamePresetEdits.SamePower(Manual(15, 45), Manual(15, 60)));
            Assert.False(GamePresetEdits.SamePower(Manual(15, 45), Manual(25, 45)));
            Assert.False(GamePresetEdits.SamePower(Dynamic(45, 15), Manual(15, 45)));
        }

        [Fact]
        public void APlayTimeUnderHalfAnHourIsHalfAnHour()
        {
            // From an edited settings file. Asked to last five minutes, the battery would set no ceiling at all.
            var preset = new GamePreset { On = true, WayBattery = "battery", PlayMinutes = 5 };
            Assert.Equal(TimeSpan.FromMinutes(30), GamePresetEdits.PlayTimeAtLaunch(preset, control: true));
        }

        [Fact]
        public void SettingOnePowerLevelKeepsTheOthersThePlayerSet()
        {
            var preset = new[] { 7, 15, 20 };
            var set = new Dictionary<string, int> { ["turbo"] = 28 };
            var both = PowerLevelRules.WithLevel(set, "silent", 9, preset);
            Assert.Equal(new[] { 9, 15, 28 }, PowerLevelRules.Watts(preset, both, 5, 35));
            // Silent back at its preset: Turbo stays as set.
            Assert.Equal(new[] { 7, 15, 28 }, PowerLevelRules.Watts(preset, PowerLevelRules.WithLevel(both, "silent", 7, preset), 5, 35));
            Assert.Equal(28, Assert.Single(set).Value); // what was saved isn't touched until it is saved again
        }

        // ── The screen, the driver and the frame rate limit ─────────────

        [Theory]
        [InlineData(1920, 1080, 1920, 1200)]   // 16:9 on a 16:10 screen: only the height differs
        [InlineData(2560, 1440, 3440, 1440)]   // 16:9 on an ultrawide: only the width
        public void AResolutionThatDiffersOneWayIsWrittenAndNamed(int width, int height, int normalWidth, int normalHeight)
        {
            var normal = Normal();
            (normal.Width, normal.Height) = (normalWidth, normalHeight);
            var own = Normal();
            (own.Width, own.Height) = (width, height);
            var written = GamePresetRules.Changes(own, normal);
            Assert.Equal((width, height), (written.Width, written.Height));
            var part = Assert.Single(GamePresetEdits.Summary(new GamePreset(), own, normal, null, default, default, power: false));
            Assert.Equal((SummaryKind.Resolution, width, height), (part.Kind, part.Number, part.Second));
        }

        [Fact]
        public void ASharpnessAloneIsWrittenWhileRsrIsOn()
        {
            // The preset holds only a sharpness, and nothing is known of the normal RSR: what the driver has now decides.
            var target = new PresetValues { RsrSharpness = 70 };
            Assert.Equal(70, GamePresetRules.Changes(target, new PresetValues { Rsr = true, RsrSharpness = 40 }).RsrSharpness);
            Assert.Null(GamePresetRules.Changes(target, new PresetValues { Rsr = false, RsrSharpness = 40 }).RsrSharpness);
        }

        [Fact]
        public void AFrameLimitOfOffIsNamedOnlyWhereTheNormalOneIsOn()
        {
            static List<SummaryPart> Parts(int own, int? normal) =>
                GamePresetEdits.Summary(new GamePreset { FrameLimit = own }, Normal(), Normal(), normal, default, default, power: false);
            Assert.Empty(Parts(0, null)); // none chosen as the normal one
            Assert.Empty(Parts(0, 0));
            var off = Assert.Single(Parts(0, 40));
            Assert.Equal((SummaryKind.FrameLimit, 0), (off.Kind, off.Number));
        }

        [Fact]
        public void AValueBeyondTheListStepsToItsNearestEnd()
        {
            // A value the list doesn't have, above it and below it.
            var values = new[] { 60, 144 };
            Assert.Equal(144, GamePresetEdits.Stepped(values, 165, +1));
            Assert.Equal(144, GamePresetEdits.Stepped(values, 165, -1));
            Assert.Equal(60, GamePresetEdits.Stepped(values, 30, -1));
            Assert.Equal(60, GamePresetEdits.Stepped(values, 30, +1));
        }
    }
}
