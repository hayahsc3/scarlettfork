using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Step = Scarlett.Services.SettingsUpgrade.Step;

namespace Scarlett.Tests
{
    /// <summary>
    /// Settings files as released versions wrote them (Fixtures/Settings), read by this one: nothing the player set is lost, and
    /// what is kept differently now moves over once. Each has every setting its version saved, together in one file though no
    /// one device sets them all, and few at their default. Left out is only what that version itself dropped or moved as it
    /// started: BackButtonShortcuts (an unreleased build's), HoldShortcuts and PressShortcuts from 0.2.4, HighlightColor, a
    /// theme's own Accent and the device buttons' one Secondary from 0.2.6; and the lists it emptied are empty (GameWatts from
    /// 0.1.7, GameWattsBattery, GameWattsPlugged and GameFrameLimit from 0.2.5). The files are never changed to make a test
    /// pass; a release that saves something new gets a file of its own.
    /// </summary>
    public sealed class SettingsUpgradeTests
    {
        private static string Fixture(string name) =>
            File.ReadAllText(Path.Combine(LayoutCatalogTests.RepoRoot(), "Scarlett.Tests", "Fixtures", "Settings", name + ".json"));
        private static string Released(string version) => Fixture("settings-" + version);

        private static string Save(ScarlettSettingsData data) => JsonSerializer.Serialize(data, ScarlettJsonContext.Default.ScarlettSettingsData);
        private static ScarlettSettingsData Read(string json) => JsonSerializer.Deserialize(json, ScarlettJsonContext.Default.ScarlettSettingsData)!;

        private static AllyModel Ally(string board) => AllyModel.Models.Single(m => m.BoardPrefix == board);

        /// <summary>Upgrades as SettingsStore does and gives the steps that ran.</summary>
        private static List<Step> Upgrade(ScarlettSettingsData data, bool hasSettings = true, AllyModel? ally = null, bool legionGo = false,
            string theme = "scarlett.default", Action? ran = null)
        {
            var steps = new List<Step>();
            SettingsUpgrade.Run(data, hasSettings, ally, () => legionGo, () => theme, (step, _) => { steps.Add(step); ran?.Invoke(); });
            return steps;
        }

        /// <summary>The values in one file that another doesn't have, or has differently, by path. A null left out is no loss.</summary>
        private static IEnumerable<string> Lost(JsonNode? was, JsonNode? now, string path = "")
        {
            switch (was)
            {
                case null: return now == null ? [] : [$"{path}: was null, is {now.ToJsonString()}"];
                case JsonObject o:
                    return now is JsonObject n
                        ? o.SelectMany(p => Lost(p.Value, n[p.Key], path.Length == 0 ? p.Key : $"{path}.{p.Key}"))
                        : [$"{path}: gone"];
                case JsonArray a:
                    return now is JsonArray b && b.Count == a.Count
                        ? a.SelectMany((item, i) => Lost(item, b[i], $"{path}[{i}]"))
                        : [$"{path}: was {a.ToJsonString()}, is {now?.ToJsonString() ?? "gone"}"];
                default: return JsonNode.DeepEquals(was, now) ? [] : [$"{path}: was {was.ToJsonString()}, is {now?.ToJsonString() ?? "gone"}"];
            }
        }

        private static void AssertKept(string before, string after, params string[] moved)
        {
            var lost = Lost(JsonNode.Parse(before), JsonNode.Parse(after)).Where(l => !moved.Any(m => l.StartsWith(m, StringComparison.Ordinal))).ToList();
            Assert.True(lost.Count == 0, "The player's settings are lost in the update:" + Environment.NewLine + string.Join(Environment.NewLine, lost));
        }

        private static void AssertJson(string expected, object? actual) =>
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonSerializer.SerializeToNode(actual, actual!.GetType(), ScarlettJsonContext.Default)),
                $"Expected {expected}{Environment.NewLine}Is {JsonSerializer.Serialize(actual, actual.GetType(), ScarlettJsonContext.Default)}");

        public static TheoryData<string> Releases => new() { "0.1.0", "0.1.7", "0.1.9", "0.2.0", "0.2.4", "0.2.5", "0.2.6", "0.2.8" };

        [Theory]
        [MemberData(nameof(Releases))]
        public void EverythingAReleaseSavedIsRead(string version)
        {
            string file = Released(version);
            AssertKept(file, Save(Read(file)));
        }

        [Theory]
        [InlineData("0.1.0", new Step[0], new string[0])]
        [InlineData("0.1.7", new[] { Step.X20Profile }, new[] { "DeviceProfile:" })]
        [InlineData("0.1.9", new Step[0], new string[0])]
        [InlineData("0.2.0", new[] { Step.ButtonShortcuts }, new[] { "HoldShortcuts:", "PressShortcuts:" })]
        [InlineData("0.2.4", new[] { Step.Highlight, Step.DeviceButtonMaps }, new[] { "HighlightColor:", "DeviceButtons." })]
        [InlineData("0.2.5", new[] { Step.Highlight, Step.DeviceButtonMaps }, new[] { "HighlightColor:", "DeviceButtons." })]
        [InlineData("0.2.6", new Step[0], new string[0])]
        [InlineData("0.2.8", new Step[0], new string[0])]
        internal void AnUpdateMovesOnlyWhatIsKeptDifferentlyNow(string version, Step[] steps, string[] moved)
        {
            var data = Read(Released(version));
            Assert.Equal(steps, Upgrade(data));
            AssertKept(Released(version), Save(data), moved);
        }

        [Theory]
        [MemberData(nameof(Releases))]
        public void TheSecondStartChangesNothing(string version)
        {
            var data = Read(Released(version));
            Upgrade(data, legionGo: true, ally: Ally("RC74X"));
            string first = Save(data);
            var again = Read(first);
            Assert.Empty(Upgrade(again, legionGo: true, ally: Ally("RC74X")));
            Assert.Equal(first, Save(again));
        }

        // Handwritten values, so two settings that swap their names are noticed too.
        [Fact]
        public void TheFirstReleasesSettingsAreReadAsTheyWereSet()
        {
            var d = Read(Released("0.1.0"));
            Assert.Equal("RC73X", d.DeviceProfile);
            Assert.False(d.AutoSuspendOnSwitch);
            Assert.Equal(82, d.DefaultControllerMap[GamepadInputId.X]);
            Assert.Equal(32, d.GameControllerMaps["steam:1030300"][GamepadInputId.BackRight]);
            Assert.Equal(GamepadInputId.DPadLeft, d.DefaultPadRemap[GamepadInputId.BackLeft]);
            Assert.Equal(GamepadInputId.RStick, d.GamePadRemaps["xbox:Example.Racer_8wekyb3d8bbwe"][GamepadInputId.LStick]);
            Assert.Equal((18, 13, 25), (d.DefaultWatts, d.DefaultWattsBattery, d.DefaultWattsPlugged));
            Assert.Equal((12, 9, 17), (d.GameWatts["steam:1030300"], d.GameWattsBattery["steam:367520"], d.GameWattsPlugged["steam:367520"]));
            Assert.Equal(("compact", "bottom-left", "L"), (d.OverlayStyle, d.OverlayPos, d.OverlaySize));
            Assert.Equal(80, d.ChargeLimit);
            Assert.Equal("D:\\Games\\Epic", d.EpicInstallPath);
            // For SettingsStore to move into the Credential Locker.
            Assert.Equal(("the-players-sgdb-key", "the-players-itad-key"), (d.LegacySteamGridDbApiKey, d.LegacyIsThereAnyDealKey));
            var frozen = Assert.Single(d.Suspended);
            Assert.Equal(("steam:367520", 4312, 134100000000000001L, true), (frozen.Key, frozen.Pids[0], frozen.Starts[0], frozen.Paused));
            Assert.Equal(new DateTime(2026, 11, 2, 21, 15, 30, DateTimeKind.Utc).AddTicks(1234567), frozen.At);
        }

        [Fact]
        public void TheLatestReleasesSettingsAreReadAsTheyWereSet()
        {
            var d = Read(Released("0.2.8"));
            Assert.Equal(("0.2.8", "legion-go-2", "experimental"), (d.LastSeenVersion, d.DeviceProfile, d.UpdateChannel));
            Assert.Equal((5, 0), (d.IdleSleepBattery, d.IdleSleepPlugged));
            Assert.Equal(("battery", "dynamic", 40, 72), (d.DefaultPowerWayBattery, d.DefaultPowerWayPlugged, d.DefaultDynamicFpsBattery, d.DefaultDynamicFpsPlugged));
            Assert.Equal(new DateTime(2026, 12, 17, 23, 45, 0, DateTimeKind.Utc), d.BatteryLifeUntilUtc);
            Assert.False(d.OwnFrameLimiter);
            var preset = d.GamePresets["steam:367520"];
            Assert.Equal((true, 9, 17, 40), (preset.On, preset.WattsBattery, preset.WattsPlugged, preset.FrameLimit));
            Assert.Equal(("battery", "dynamic", 45, 90, 150), (preset.WayBattery, preset.WayPlugged, preset.DynamicFpsBattery, preset.DynamicFpsPlugged, preset.PlayMinutes));
            Assert.Equal((1280, 800, 60), (preset.Values.Width, preset.Values.Height, preset.Values.RefreshRate));
            Assert.Equal((1920, 1200, 144), (d.GamePresetNormal!.Width, d.GamePresetNormal.Height, d.GamePresetNormal.RefreshRate));
            Assert.Equal((GyroTarget.Mouse, GamepadInputId.LB, 140, 80), (d.DefaultGyro.Target, d.DefaultGyro.HoldButton, d.DefaultGyro.Sensitivity, d.DefaultGyro.VerticalScale));
            Assert.Equal(("slate", "theme"), (d.ThemeColors["scarlett.blades"].Background, d.ThemeColors["scarlett.blades"].Highlight));
            Assert.Equal(("power", true), (d.CommandCenterTiles![0].Id, d.CommandCenterTiles[0].Wide));
            Assert.Equal("76561190000000002", d.GameSteamAccounts["steam:367520"]);
        }

        // ── Button shortcuts and the device buttons' maps ───────────────

        [Fact]
        public void ButtonShortcutsOf020WorkEverywhereAsBefore()
        {
            var d = Read(Released("0.2.0"));
            Upgrade(d);
            Assert.Null(d.PressShortcuts);
            Assert.Null(d.HoldShortcuts);
            AssertJson("""
                { "Version": 2,
                  "InGames": { "library": { "Hold": { "Action": "screenshot" } }, "commandCenter": { "Press": { "Action": "keyboard" }, "Hold": { "Action": "none" } } },
                  "OutsideGames": { "library": { "Hold": { "Action": "screenshot" } }, "commandCenter": { "Press": { "Action": "keyboard" }, "Hold": { "Action": "none" } } },
                  "Games": {}, "LayerButtons": [] }
                """, d.DeviceButtons);
        }

        [Fact]
        public void ButtonMapsOf024DoTheSameOnAnAlly()
        {
            var d = Read(Released("0.2.4"));
            Upgrade(d);
            AssertJson("""
                { "Version": 2,
                  "InGames": { "commandCenter": { "Press": { "Action": "widget" } }, "library": { "Press": { "Action": "library" }, "Hold": { "Action": "taskview" } } },
                  "OutsideGames": { "library": { "Press": { "Key": 368 }, "Hold": { "Action": "screenshot" }, "Secondary": { "Action": "keyboard" } }, "commandCenter": { "Press": { "Action": "taskview" } } },
                  "Games": { "steam:367520": { "library": { "Press": { "Action": "record" } } } }, "LayerButtons": [] }
                """, d.DeviceButtons);
        }

        [Fact]
        public void ButtonMapsOf024StayWithTheirButtonsOnALegionGo()
        {
            var d = Read(Released("0.2.4"));
            Upgrade(d, legionGo: true);
            AssertJson("""
                { "Version": 2,
                  "InGames": { "library": { "Press": { "Action": "widget" } }, "commandCenter": { "Press": { "Action": "library" }, "Hold": { "Action": "none" } } },
                  "OutsideGames": { "commandCenter": { "Press": { "Key": 368 }, "Hold": { "Action": "screenshot" }, "Secondary": { "Action": "keyboard" } }, "library": { "Press": { "Action": "taskview" } } },
                  "Games": { "steam:367520": { "commandCenter": { "Press": { "Action": "record" } } } }, "LayerButtons": [] }
                """, d.DeviceButtons);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void SecondaryFunctionsOf025AreTheGlobalMapsNow(bool legionGo)
        {
            var d = Read(Released("0.2.5"));
            Upgrade(d, legionGo: legionGo); // Legion L and R had swapped by then: not again
            AssertJson("""
                { "Version": 2,
                  "InGames": { "y2": { "Press": { "Key": 32 } } },
                  "OutsideGames": { "commandCenter": { "Hold": { "Action": "taskmgr" }, "Secondary": { "Action": "screenshot" } }, "y3": { "Press": { "Pad": "LB" } }, "library": { "Secondary": { "Key": 13 } } },
                  "Games": { "steam:1030300": { "library": { "Press": { "Action": "none" } } } }, "LayerButtons": [ "m3" ] }
                """, d.DeviceButtons);
        }

        [Fact]
        public void BackButtonShortcutsBecomeSecondaryFunctions()
        {
            var d = Read("""
                { "BackButtonShortcuts": { "BackRight": { "A": 323, "B": 27 } }, "SecondaryFunctions": { "B": { "Key": 9 } } }
                """);
            Assert.Equal([Step.BackButtonShortcuts], Upgrade(d));
            Assert.Null(d.BackButtonShortcuts);
            Assert.Equal([GamepadInputId.BackRight], d.SecondaryPaddles);
            Assert.Equal(323, d.SecondaryFunctions[GamepadInputId.A].Key);
            Assert.Equal(9, d.SecondaryFunctions[GamepadInputId.B].Key); // set since: kept
        }

        // ── Colours ─────────────────────────────────────────────────────

        [Theory]
        [InlineData("0.2.4", "accent")]
        [InlineData("0.2.5", "orange")]
        public void TheHighlightStaysAndTheAccentIsUntouched(string version, string highlight)
        {
            var d = Read(Released(version));
            Upgrade(d);
            Assert.Null(d.HighlightColor);
            Assert.Equal("purple", d.AccentColor);
            var (theme, picks) = Assert.Single(d.ThemeColors);
            Assert.Equal(("scarlett.default", highlight), (theme, picks.Highlight));
        }

        [Theory]
        [InlineData("scarlett.blades", "pink")]
        [InlineData("scarlett.default", "blue")]
        [InlineData("example.other", "blue")]
        public void TheAccentOfTheThemeInUseIsTheOneAccent(string theme, string accent)
        {
            var d = Read("""
                { "AccentColor": "teal", "ThemeColors": { "scarlett.default": { "Accent": "blue", "Highlight": "white" }, "scarlett.blades": { "Accent": "pink" } } }
                """);
            Assert.Equal([Step.Accent], Upgrade(d, theme: theme));
            Assert.Equal(accent, d.AccentColor);
            AssertJson("""{ "scarlett.default": { "Highlight": "white" } }""", d.ThemeColors);
        }

        // ── The X20 ─────────────────────────────────────────────────────

        [Theory]
        [InlineData("RC73X", "RC74X")]
        [InlineData("RC74XA", "RC74X")]
        [InlineData(null, "RC74X")]
        [InlineData("desktop", "desktop")]
        public void AnX20GetsItsOwnProfileOnceAndALivingRoomPcStaysOne(string? saved, string expected)
        {
            var d = new ScarlettSettingsData { DeviceProfile = saved };
            Assert.Equal([Step.X20Profile], Upgrade(d, ally: Ally("RC74X")));
            Assert.Equal(expected, d.DeviceProfile);

            d = Read(Save(d));
            d.DeviceProfile = "RC73X"; // the player's own choice afterwards
            Assert.Empty(Upgrade(d, ally: Ally("RC74X")));
            Assert.Equal("RC73X", d.DeviceProfile);
        }

        [Fact]
        public void AnotherAllyKeepsItsProfile()
        {
            var d = new ScarlettSettingsData { DeviceProfile = "RC72L" };
            Assert.Empty(Upgrade(d, ally: Ally("RC72L")));
            Assert.Equal("RC72L", d.DeviceProfile);
        }

        // ── Clips ───────────────────────────────────────────────────────

        [Fact]
        public void ClipsAreOffOnANewInstallAndStayOnForThoseWhoHadThem()
        {
            var fresh = new ScarlettSettingsData();
            Assert.Empty(Upgrade(fresh, hasSettings: false));
            Assert.Equal("off", fresh.QuickResumeClipsWhere);
            Assert.False(fresh.ClipsRecord);

            var next = Read(Save(fresh));
            Upgrade(next);
            Assert.Equal("off", next.QuickResumeClipsWhere);

            var older = Read("{ \"OnboardingCompleted\": true }"); // saved before clips had the choice
            Upgrade(older);
            Assert.Equal("both", older.QuickResumeClipsWhere);
            Assert.True(older.ClipsRecord);
        }

        // ── The steps together ──────────────────────────────────────────

        private const string NeedsEveryStep = """
            { "DeviceProfile": "RC74XA", "BackButtonShortcuts": { "BackLeft": { "Y": 65 } }, "SecondaryPaddles": null, "SecondaryFunctions": null,
              "HoldShortcuts": { "library": "record" }, "HighlightColor": "pink", "AccentColor": "windows", "ThemeColors": { "scarlett.blades": { "Accent": "red" } },
              "DeviceButtons": { "OutsideGames": { "commandCenter": { "Press": { "Action": "screenshot" } } } } }
            """;

        [Fact]
        public void EveryStepRunsInOneStart()
        {
            var d = Read(NeedsEveryStep);
            Assert.Equal([Step.X20Profile, Step.BackButtonShortcuts, Step.ButtonShortcuts, Step.Highlight, Step.Accent, Step.DeviceButtonMaps],
                Upgrade(d, theme: "scarlett.blades"));
            Assert.Equal(("RC74X", "red", "pink"), (d.DeviceProfile, d.AccentColor, d.ThemeColors["scarlett.default"].Highlight));
            Assert.Equal(65, d.SecondaryFunctions[GamepadInputId.Y].Key);
            var maps = d.DeviceButtons!;
            Assert.Equal("record", maps.Global["library"].Hold!.Action);
            Assert.Equal("record", maps.InGames["library"].Hold!.Action);
            Assert.Equal("screenshot", maps.Global["commandCenter"].Press!.Action);
            Assert.Equal("menu", maps.InGames["commandCenter"].Press!.Action);
        }

        [Fact]
        public void ScarlettClosedAfterAnyStepFinishesAtTheNextStart()
        {
            var d = Read(NeedsEveryStep);
            var saves = new List<string>(); // SettingsStore saves as each step ends
            Upgrade(d, theme: "scarlett.blades", ran: () => saves.Add(Save(d)));
            string whole = Save(d);
            Assert.Equal(6, saves.Count);
            Assert.Equal(whole, saves[^1]);
            for (int i = 0; i < saves.Count; i++)
            {
                var next = Read(saves[i]);
                Upgrade(next, theme: "scarlett.blades");
                Assert.True(whole == Save(next), $"Closed after step {i + 1}, the settings end up as{Environment.NewLine}{Save(next)}");
            }
        }

        [Fact]
        public void SettingsUpToDateAskForNothing()
        {
            // Whether this is a Legion Go is looked up, and the theme store opened, only for settings that need it: this runs
            // before the window. (The Ally is looked up at every start: the X20 step needs it.)
            SettingsUpgrade.Run(Read(Released("0.2.8")), true, null, () => throw new InvalidOperationException("asked whether this is a Legion Go"),
                () => throw new InvalidOperationException("asked for the theme"), (step, _) => throw new InvalidOperationException($"ran {step}"));
        }

        // ── Games the player added ──────────────────────────────────────

        [Theory]
        [InlineData("manual-0.1.0")]
        [InlineData("emulated-0.2.0")]
        public void GamesAddedInAnOlderVersionAreRead(string file)
        {
            var games = JsonSerializer.Deserialize(Fixture(file), ScarlettJsonContext.Default.ListGame)!;
            AssertKept(Fixture(file), JsonSerializer.Serialize(games, ScarlettJsonContext.Default.ListGame));
        }
    }
}
