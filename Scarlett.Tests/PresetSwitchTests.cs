using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The player's own screen, graphics, boost and fan settings survive a game preset, wherever Scarlett is ended: the
    /// device, the settings file and the runs are played here, each switch by PresetSwitch.Run, whose order GamePresets uses.
    /// Not tested: GamePresets' own reading, writing and locking behind it.
    /// </summary>
    public sealed class PresetSwitchTests
    {
        private static PresetValues Own() => new()
        {
            Width = 1920, Height = 1080, RefreshRate = 120, Rsr = true, RsrSharpness = 40, Fsr4 = false, FrameGen = false, CpuBoost = true, FanMode = "auto", StopBoosting = false,
        };

        private static PresetValues Silksong() => new()
        {
            Width = 1280, Height = 720, RefreshRate = 60, Rsr = false, RsrSharpness = 80, Fsr4 = true, FrameGen = true, CpuBoost = false, FanMode = "quiet", StopBoosting = true,
        };

        /// <summary>As Silksong's, with RSR on: its sharpness is only written then.</summary>
        private static PresetValues Hades()
        {
            var values = Silksong();
            values.Rsr = true;
            return values;
        }

        // On the device. With RSR off its sharpness isn't written, so the driver keeps the player's 40.
        private const string OwnText = "1920×1080 120 Hz RSR on (40) FSR 4 off AFMF off boost on power boost on fans auto";
        private const string SilksongText = "1280×720 60 Hz RSR off (40) FSR 4 on AFMF on boost off power boost stopped fans quiet";
        private const string HadesText = "1280×720 60 Hz RSR on (80) FSR 4 on AFMF on boost off power boost stopped fans quiet";

        private static readonly PresetChoices Everything = new(
            new[] { (1920, 1080, 120), (1920, 1080, 60), (1280, 720, 120), (1280, 720, 60) }, true, true, true, true, new[] { "auto", "quiet", "turbo" }, StopBoosting: true);

        /// <summary>A device and its settings file, over as many runs of Scarlett as the test needs.</summary>
        private sealed class Device
        {
            public PresetValues Live = Own();
            /// <summary>What is on disk, and what Scarlett has in memory: only a save takes the second to the first.</summary>
            public PresetSwitch.State File;
            private PresetSwitch.State _settings;
            public PresetChoices Choices = Everything;
            private PresetWriteQueue<PresetValues?>? _queue;

            public string Text => GamePresetRules.Describe(Live);

            /// <summary>Scarlett starts again: only what is on the device and in the file is left.</summary>
            public void Restart()
            {
                _queue = null;
                _settings = File;
            }

            /// <summary>
            /// The game in front changed (null: none). <paramref name="diesAfter"/>: Scarlett is ended once that many
            /// settings of this switch are written.
            /// </summary>
            public void Front(string? game, PresetValues? preset, int diesAfter = int.MaxValue)
            {
                _queue ??= new PresetWriteQueue<PresetValues?>(File.Applied, known: !File.Unfinished);
                if (!_queue.Request(game, preset)) return;
                while (_queue.TakeNext(out var want, out var values))
                {
                    try
                    {
                        PresetSwitch.Run(want, values, Choices, Live.Copy(), change: step => _settings = step(_settings), save: () => File = _settings,
                            write: (target, _) =>
                            {
                                var writes = Writes(GamePresetRules.Changes(target, Live));
                                foreach (var write in writes.Take(diesAfter)) write();
                                if (diesAfter <= writes.Count) throw new OperationCanceledException("Scarlett was ended here");
                            });
                    }
                    catch (OperationCanceledException) { return; }
                }
            }

            private List<Action> Writes(PresetValues c)
            {
                var all = new List<Action>();
                if (c.Width != null) all.Add(() => { Live.Width = c.Width; Live.Height = c.Height; });
                if (c.RefreshRate != null) all.Add(() => Live.RefreshRate = c.RefreshRate);
                if (c.Rsr != null) all.Add(() => Live.Rsr = c.Rsr);
                if (c.RsrSharpness != null) all.Add(() => Live.RsrSharpness = c.RsrSharpness);
                if (c.Fsr4 != null) all.Add(() => Live.Fsr4 = c.Fsr4);
                if (c.FrameGen != null) all.Add(() => Live.FrameGen = c.FrameGen);
                if (c.CpuBoost != null) all.Add(() => Live.CpuBoost = c.CpuBoost);
                if (c.StopBoosting != null) all.Add(() => Live.StopBoosting = c.StopBoosting);
                if (c.FanMode != null) all.Add(() => Live.FanMode = c.FanMode);
                return all;
            }
        }

        [Fact]
        public void TheGamesHereDifferFromTheOwnSettingsInEverything()
        {
            // So a crash can fall between any two writes. RSR is on in both for Hades: its sharpness is written then.
            foreach (var p in typeof(PresetValues).GetProperties())
            {
                Assert.False(Equals(p.GetValue(Own()), p.GetValue(Silksong())), $"{p.Name} is the same in both: these tests would miss it");
                if (p.Name != nameof(PresetValues.Rsr)) Assert.False(Equals(p.GetValue(Own()), p.GetValue(Hades())), $"{p.Name} is the same in Hades");
            }
        }

        [Fact]
        public void EachStepIsSavedBeforeTheNext()
        {
            var steps = new List<string>();
            var state = default(PresetSwitch.State);
            PresetSwitch.Run("silksong", Silksong(), Everything, Own(),
                change: step => { state = step(state); steps.Add(state.Unfinished ? "started" : "finished"); },
                save: () => steps.Add("saved"), write: (_, _) => steps.Add("written"));
            Assert.Equal(new[] { "started", "saved", "written", "finished", "saved" }, steps);
        }

        [Fact]
        public void AGamesPresetGoesInForceAndTheOwnSettingsComeBackAfterIt()
        {
            foreach (var (game, text) in new[] { (Silksong(), SilksongText), (Hades(), HadesText) })
            {
                var device = new Device();
                device.Front("game", game);
                Assert.Equal(text, device.Text);
                Assert.False(device.File.Unfinished, "the switch is done, yet the next start would write it again");
                device.Front(null, null);
                Assert.Equal(OwnText, device.Text);
                Assert.Equal(default, device.File);
            }
        }

        [Theory]
        [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)] [InlineData(8)]
        public void EndedWhileAPresetGoesInForceTheOwnSettingsStillComeBack(int written)
        {
            foreach (var game in new[] { Silksong(), Hades() })
            {
                var device = new Device();
                device.Front("game", game, diesAfter: written);
                Assert.True(device.File.Unfinished, "ended in the middle of a switch, and the file says it finished");
                device.Restart();
                device.Front(null, null); // the game is gone by then
                Assert.Equal(OwnText, device.Text);
                Assert.Equal(default, device.File);
            }
        }

        [Theory]
        [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)] [InlineData(8)]
        public void EndedWhileTheOwnSettingsComeBackTheNextStartFinishesIt(int written)
        {
            foreach (var game in new[] { Silksong(), Hades() })
            {
                var device = new Device();
                device.Front("game", game);
                device.Front(null, null, diesAfter: written);
                Assert.True(device.File.Unfinished, "ended in the middle of a switch, and the file says it finished");
                device.Restart();
                device.Front(null, null);
                Assert.Equal(OwnText, device.Text);
                Assert.Equal(default, device.File);
            }
        }

        [Fact]
        public void CrashAfterCrashNeverTurnsAGamesSettingsIntoTheOwnOnes()
        {
            var device = new Device();
            device.Front("silksong", Silksong(), diesAfter: 3);
            device.Restart();
            device.Front("silksong", Silksong(), diesAfter: 2); // still running: written once more, and ended again
            device.Restart();
            device.Front(null, null, diesAfter: 1);
            device.Restart();
            device.Front("silksong", Silksong());
            Assert.Equal(SilksongText, device.Text);
            device.Restart();
            device.Front(null, null);
            Assert.Equal(OwnText, device.Text);
        }

        [Fact]
        public void FromOneGameStraightToAnotherTheOwnSettingsAreStillTheOwnOnes()
        {
            var device = new Device();
            device.Front("silksong", Silksong());
            // Holds only a refresh rate: the rest is the player's own, not what the game before it had.
            device.Front("hades", new PresetValues { RefreshRate = 60 });
            Assert.Equal("1920×1080 60 Hz RSR on (40) FSR 4 off AFMF off boost on power boost on fans auto", device.Text);
            device.Front(null, null);
            Assert.Equal(OwnText, device.Text);
        }

        [Fact]
        public void ClosedOverAGameTheNextStartPutsTheOwnSettingsBack()
        {
            var device = new Device();
            device.Front("silksong", Silksong());
            device.Restart(); // Scarlett closed properly: nothing is put back then
            Assert.Equal("silksong", device.File.Applied);
            device.Front(null, null);
            Assert.Equal(OwnText, device.Text);
        }

        [Fact]
        public void AModeTheScreenNoLongerHasIsTheOwnOne()
        {
            // The preset was made on a docked screen; the handheld's own has neither its resolution nor its rate.
            var device = new Device();
            device.Front("silksong", new PresetValues { Width = 3840, Height = 2160, RefreshRate = 165, FanMode = "loud", Fsr4 = true });
            Assert.Equal("1920×1080 120 Hz RSR on (40) FSR 4 on AFMF off boost on power boost on fans auto", device.Text);
            device.Front(null, null);
            Assert.Equal(OwnText, device.Text);
        }

        [Fact]
        public void AnOwnSettingChangedDuringTheSwitchIsTheOneThatComesBack()
        {
            // Changed over Home while the preset was still being written (GamePresets.Keep saves it beside the switch).
            PresetSwitch.State settings = default, file = default;
            PresetSwitch.Run("silksong", Silksong(), Everything, Own(), change: step => settings = step(settings), save: () => file = settings,
                write: (_, _) => settings = settings with
                {
                    Normal = GamePresetRules.With(settings.Normal!, PresetPart.FanMode, new PresetValues { FanMode = "turbo" }),
                });
            Assert.False(file.Unfinished);
            Assert.Equal("turbo", file.Normal?.FanMode);
            Assert.Equal(120, file.Normal?.RefreshRate);
        }

        [Fact]
        public void TheWriteIsToldTheOwnSettingsNotTheGamesNorTheDevices()
        {
            // Going back asks for the player's own RSR by this when the driver can't say yet how it has it.
            PresetSwitch.State settings = default;
            var told = new List<string>();
            void Switch(string? game, PresetValues? preset, PresetValues live) => PresetSwitch.Run(game, preset, Everything, live,
                change: step => settings = step(settings), save: () => { }, write: (_, normal) =>
                {
                    told.Add(GamePresetRules.Describe(normal));
                    normal.RefreshRate = 60; // its own copy: what is kept stays
                });
            Switch("silksong", Silksong(), Own());
            Switch("hades", Hades(), Silksong());
            Switch(null, null, Hades());
            Assert.Equal(new[] { OwnText, OwnText, OwnText }, told);
        }

        [Fact]
        public void TheKeptSettingsAreNotTheOnesHandedOut()
        {
            var live = Own();
            var (begun, _) = PresetSwitch.Begin(default, "silksong", Silksong(), Everything, live);
            live.RefreshRate = 60; // what the device has moves on
            Assert.Equal(120, begun.Normal!.RefreshRate);
            PresetSwitch.Kept(begun)!.FanMode = "quiet"; // the editor changes its copy
            Assert.Equal("auto", begun.Normal.FanMode);
        }

        [Fact]
        public void TheKeptSettingsCountOnlyWhileTheDeviceMayHaveAGames()
        {
            Assert.Equal(120, PresetSwitch.Kept(new("silksong", Own(), false))?.RefreshRate);
            Assert.Equal(120, PresetSwitch.Kept(new(null, Own(), true))?.RefreshRate); // going back, not finished
            Assert.Null(PresetSwitch.Kept(new(null, Own(), false))); // the device has the player's own
            Assert.Null(PresetSwitch.Kept(new("silksong", null, false)));
        }

        // ── Nothing a preset holds is forgotten ─────────────────────

        public static IEnumerable<object[]> Held() => typeof(PresetValues).GetProperties().Select(p => new object[] { p.Name });

        [Theory]
        [MemberData(nameof(Held))]
        public void EverySettingAPresetHoldsGoesInForceAndBack(string name)
        {
            var property = typeof(PresetValues).GetProperty(name)!;
            var game = Silksong();
            // RSR's sharpness counts while RSR is on; it is on in both here.
            var own = Own();
            own.Rsr = game.Rsr = name == nameof(PresetValues.Rsr) ? null : true;
            if (name == nameof(PresetValues.Rsr)) (own.Rsr, game.Rsr) = (false, true);
            var there = GamePresetRules.Changes(GamePresetRules.Target(game, own), own);
            Assert.True(Equals(property.GetValue(game), property.GetValue(there)), $"{name}: the game's value isn't written when its preset goes in force");
            var back = GamePresetRules.Changes(GamePresetRules.Target(null, own), game);
            Assert.True(Equals(property.GetValue(own), property.GetValue(back)), $"{name}: the player's own value isn't written back after the game");
            var alone = new PresetValues();
            property.SetValue(alone, property.GetValue(game));
            Assert.False(GamePresetRules.IsEmpty(alone), $"{name}: a change of only this is taken for no change");
        }

        [Fact]
        public void EveryFieldOfAPresetIsCopiedToAnotherGame()
        {
            var source = new GamePreset
            {
                On = true, WattsBattery = 9, WattsPlugged = 22, FrameLimit = 45, WayBattery = "battery", WayPlugged = "dynamic", DynamicFpsBattery = 40,
                DynamicFpsPlugged = 72, NormalPowerBattery = true, NormalPowerPlugged = true, PlayMinutes = 150, Values = Silksong(),
            };
            var fresh = new GamePreset();
            var copy = GamePresetEdits.CopyOf(source);
            foreach (var p in typeof(GamePreset).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.Name != nameof(GamePreset.Values)))
            {
                Assert.False(Equals(p.GetValue(source), p.GetValue(fresh)), $"{p.Name}: new in GamePreset, give it a value in this test");
                Assert.True(Equals(p.GetValue(source), p.GetValue(copy)), $"{p.Name} is lost when a preset is copied to another game");
            }
            Assert.Equal(GamePresetRules.Describe(Silksong()), GamePresetRules.Describe(copy.Values));
        }

        // ── Which power applies ─────────────────────────────────────

        [Theory]
        [InlineData(false, "battery", 40)]
        [InlineData(true, "dynamic", 72)]
        public void AGamesOwnWayAndTargetFollowThePowerSource(bool plugged, string way, int fps)
        {
            var preset = new GamePreset { On = true, WayBattery = "battery", WayPlugged = "dynamic", DynamicFpsBattery = 40, DynamicFpsPlugged = 72 };
            Assert.Equal(way, GamePresetRules.Way(preset, plugged, "normal-battery", "normal-plugged"));
            Assert.Equal(fps, GamePresetRules.DynamicFps(preset, plugged, 30, 60));
        }

        [Theory]
        [InlineData(false, "battery", 30)]
        [InlineData(true, "dynamic", 60)]
        public void WithoutAPresetOnTheNormalWayAndTargetFollowThePowerSource(bool plugged, string way, int fps)
        {
            var off = new GamePreset { On = false, WayBattery = "x", WayPlugged = "y", DynamicFpsBattery = 99, DynamicFpsPlugged = 98 };
            foreach (var preset in new[] { null, off })
            {
                Assert.Equal(way, GamePresetRules.Way(preset, plugged, "battery", "dynamic"));
                Assert.Equal(fps, GamePresetRules.DynamicFps(preset, plugged, 30, 60));
            }
        }

        [Fact]
        public void AGameOnManualStaysOnManualWhateverTheNormalWayIs()
        {
            var manual = new GamePreset { On = true, WattsBattery = 10 };
            Assert.Null(GamePresetRules.Way(manual, plugged: false, "dynamic", "dynamic"));
            Assert.Null(GamePresetRules.Way(manual, plugged: true, "dynamic", "dynamic"));
            Assert.Equal(0, GamePresetRules.DynamicFps(manual, plugged: false, 45, 45)); // never chosen, not the normal target
        }

        [Fact]
        public void AGamesLimitOfZeroIsWindowsDecidesNotTheNormalLimit()
        {
            var preset = new GamePreset { On = true, WattsBattery = 0, WattsPlugged = -7 };
            Assert.Equal(0, GamePresetRules.Watts(preset, plugged: false));
            Assert.Equal(-1, GamePresetRules.Watts(preset, plugged: true)); // anything below 0 is the normal limit
        }
    }
}
