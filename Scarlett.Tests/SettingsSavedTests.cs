using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>What the player sets is in the settings file and comes back from it: the real settings class through the real JSON context.</summary>
    public sealed class SettingsSavedTests
    {
        private static string Save(ScarlettSettingsData data) => JsonSerializer.Serialize(data, ScarlettJsonContext.Default.ScarlettSettingsData);
        private static ScarlettSettingsData Read(string json) => JsonSerializer.Deserialize(json, ScarlettJsonContext.Default.ScarlettSettingsData)!;

        private static void AssertNone(IReadOnlyCollection<string> problems, string what) =>
            Assert.True(problems.Count == 0, what + Environment.NewLine + string.Join(Environment.NewLine, problems));

        [Fact]
        public void EverySettingSurvivesARestart()
        {
            var set = SavedValues.Changed<ScarlettSettingsData>();
            AssertNone(SavedValues.Differences(set, Read(Save(set))), "Settings the player changed that are lost when Scarlett starts again:");
        }

        [Fact]
        public void EverySettingTurnedOffStaysOff()
        {
            // A setting whose default is on, left out of the file for being "off", would come back on.
            var off = SavedValues.Off<ScarlettSettingsData>();
            AssertNone(SavedValues.Differences(off, Read(Save(off))), "Settings turned off, emptied or cleared that come back when Scarlett starts again:");
        }

        [Fact]
        public void TheseAndNoOthersAreKeptOutOfTheFile()
        {
            var meant = new Dictionary<string, string>
            {
                ["ScarlettSettingsData.SteamGridDbApiKey"] = "a secret: in the Credential Locker",
                ["ScarlettSettingsData.IsThereAnyDealKey"] = "a secret: in the Credential Locker",
            };
            AssertNone(SavedValues.LeftOut(typeof(ScarlettSettingsData)).Where(name => !meant.ContainsKey(name)).ToList(),
                "Not saved (JsonIgnore, or no public setter), so lost at every start. If that is meant, list it here with the reason:");
        }

        [Fact]
        public void KeysOfOtherServicesAreNeverWrittenToTheFile()
        {
            Services.SecretStore.Set("SteamGridDB", "sgdb-secret");
            Services.SecretStore.Set("IsThereAnyDeal", "itad-secret");
            try
            {
                string json = Save(new ScarlettSettingsData());
                Assert.DoesNotContain("secret", json);
                Assert.DoesNotContain("ApiKey", json);
                Assert.DoesNotContain("AnyDealKey", json);
            }
            finally
            {
                Services.SecretStore.Set("SteamGridDB", null);
                Services.SecretStore.Set("IsThereAnyDeal", null);
            }
        }

        /// <summary>What a setting is until the player changes it, and in a file from before it existed. A change here changes Scarlett for everybody who never touched it.</summary>
        private static readonly Dictionary<string, object?> Defaults = new()
        {
            ["OnboardingCompleted"] = false, ["LastSeenVersion"] = null, ["DeviceProfile"] = null,
            ["InterfaceSize"] = 100, ["SettingsLayout"] = "rail", ["ReduceMotion"] = false, ["AccentColor"] = "windows",
            ["AutoSuspendOnSwitch"] = true, ["EnhancedSleep"] = false, ["SleepAnimation"] = "lights-out", ["DownloadMode"] = "on",
            ["Hibernate"] = "off", ["HibernateBudget"] = 1.0, ["IdleSleepBattery"] = 10, ["IdleSleepPlugged"] = 30,
            ["HideGamePass"] = false, ["HideStore"] = false, ["HideFriends"] = false, ["HidePlayStats"] = false,
            ["AchievementPopups"] = "auto", ["AchievementPopupStyle"] = "capsule", ["AchievementPopupPosition"] = "bottom",
            // Null: Scarlett leaves the device's own value alone until the player picks one.
            ["StickLighting"] = null, ["XboxButtonLight"] = null, ["DefaultDeadZones"] = null, ["DefaultVibration"] = null,
            ["PowerButtonLight"] = null, ["LegionController"] = null, ["DefaultFrameLimit"] = null, ["ChargeLimit"] = null,
            ["DeviceButtons"] = null, ["PowerLevelOf"] = null, ["CommandCenterTiles"] = null, ["QuickTabOrder"] = null,
            ["SecondaryHidesOwnPress"] = true, ["BuiltInControlsOffForOtherController"] = true,
            ["Clock24h"] = false, ["UpdateNotify"] = true, ["AutoUpdate"] = false, ["UpdateChannel"] = null, ["AutomaticGameUpdates"] = false,
            ["Sounds"] = true, ["RecentCount"] = 10, ["LaunchBoxMetadataEnabled"] = false, ["LaunchGogViaGalaxy"] = false,
            ["ScarlettPowerControl"] = false, ["DefaultWattsBattery"] = 0, ["DefaultWattsPlugged"] = 0,
            ["DefaultPowerWayBattery"] = null, ["DefaultPowerWayPlugged"] = null, ["OwnFrameLimiter"] = true,
            ["CpuBoostOff"] = false, ["FanMode"] = null, ["StopBoosting"] = false, ["BoostLimits"] = null,
            ["OverlayStyle"] = "off", ["OverlayPos"] = "top-right", ["OverlaySize"] = "M",
            ["InGameMenu"] = true, ["InGameMenuPause"] = true, ["GameMenuLayout"] = "top", ["QuickAccessReplacesGameBar"] = false,
            ["XboxButtonMenu"] = false, ["HomeQuickResume"] = "row", ["HomeTileStyle"] = "square", ["HideHomeGameLogos"] = false,
            ["StartGamesWithA"] = false, ["HideEmulatedCartridges"] = false, ["MinimalHomeUi"] = false,
            ["QuickResumeClips"] = true, ["QuickResumeClipsWhere"] = "both", ["QuickResumeClipOffset"] = 10, ["QuickResumeFrameHero"] = false,
        };

        [Fact]
        public void ASettingMissingFromTheFileHasItsDefault()
        {
            var read = Read("{}");
            var changed = new List<string>();
            foreach (var (name, expected) in Defaults)
            {
                var setting = typeof(ScarlettSettingsData).GetProperty(name);
                Assert.True(setting != null, $"There is no setting \"{name}\" any more. Renamed, it no longer reads what players have saved under that name.");
                var value = setting!.GetValue(read);
                if (!Equals(value, expected)) changed.Add($"{name}: expected {expected ?? "null"}, is {value ?? "null"}");
            }
            AssertNone(changed, "Players who never set these would find them changed:");
            Assert.Equal(new[] { "fps", "cpu", "gpu", "temp", "apu", "draw", "ram", "bat" }, read.OverlayItems);
            Assert.Equal((100, 100), (read.DefaultTriggers.Left, read.DefaultTriggers.Right));
            Assert.Equal((false, GamepadInputId.LT, 100, GyroTarget.RightStick, GyroStickMode.Pause),
                (read.DefaultGyro.Enabled, read.DefaultGyro.HoldButton, read.DefaultGyro.Sensitivity, read.DefaultGyro.Target, read.DefaultGyro.WithStick));
            Assert.Equal((true, 50, 50, "scroll", "pointer"), (read.DesktopControls.Enabled, read.DesktopControls.PointerSpeed,
                read.DesktopControls.ScrollSpeed, read.DesktopControls.LeftStick, read.DesktopControls.RightStick));
        }

        [Fact]
        public void ASavedPartMissingAValueHasItsDefault()
        {
            // As a preset, a pair of triggers or gyro settings of an older version read after one of their values was added.
            var read = Read("""
                { "GamePresets": { "steam:367520": { "On": true } }, "GameTriggers": { "steam:367520": { "Left": 20 } }, "LegionController": {},
                  "GameDeadZones": { "steam:367520": {} }, "StickLighting": { "Colour": "red" }, "CustomEmulators": [ { "Id": "custom-mesen" } ] }
                """);
            var preset = read.GamePresets["steam:367520"];
            Assert.Equal((true, -1, -1), (preset.On, preset.WattsBattery, preset.WattsPlugged)); // -1: the normal limit, not 0 W
            Assert.Null(preset.FrameLimit);
            Assert.NotNull(preset.Values);
            Assert.Equal((20, 100), (read.GameTriggers["steam:367520"].Left, read.GameTriggers["steam:367520"].Right));
            Assert.True(read.LegionController!.TouchpadOn);
            Assert.Equal((0, 100, 0, 100), (read.GameDeadZones["steam:367520"].LeftInner, read.GameDeadZones["steam:367520"].LeftOuter,
                read.GameDeadZones["steam:367520"].RightInner, read.GameDeadZones["steam:367520"].RightOuter));
            Assert.Equal((true, 3, "red", "static"), (read.StickLighting!.On, read.StickLighting.Brightness, read.StickLighting.Colour, read.StickLighting.Effect));
            Assert.Equal("{rom}", read.CustomEmulators![0].Arguments);
        }

        [Fact]
        public void ButtonsAndChoicesAreSavedAsWords()
        {
            // As numbers they would mean another button once one is added in the middle.
            string json = Save(new ScarlettSettingsData
            {
                DefaultControllerMap = { [GamepadInputId.View] = 65 },
                DefaultPadRemap = { [GamepadInputId.BackLeft] = GamepadInputId.DPadLeft },
                SecondaryPaddles = { GamepadInputId.BackRight },
                DefaultGyro = { HoldButton = GamepadInputId.RB, TurnAxis = GyroTurnAxis.Roll, WithStick = GyroStickMode.Both, Target = GyroTarget.Mouse },
            });
            foreach (string word in new[] { "\"View\": 65", "\"BackLeft\": \"DPadLeft\"", "\"BackRight\"", "\"HoldButton\": \"RB\"", "\"TurnAxis\": \"Roll\"",
                         "\"WithStick\": \"Both\"", "\"Target\": \"Mouse\"" })
                Assert.Contains(word, json);
        }

        [Fact]
        public void WhatANewerScarlettAddedIsPassedOver()
        {
            var read = Read("""
                { "FromTheFuture": { "A": [1, { "B": null }] }, "Clock24h": true, "AlsoNew": "x",
                  "DefaultGyro": { "NewCurve": [0.5], "Sensitivity": 140 }, "Suspended": [ { "Key": "steam:367520", "NewFact": 3 } ], "RecentCount": 15 }
                """);
            Assert.True(read.Clock24h);
            Assert.Equal(140, read.DefaultGyro.Sensitivity);
            Assert.Equal("steam:367520", read.Suspended.Single().Key);
            Assert.Equal(15, read.RecentCount);
        }

        [Fact]
        public void EveryDeviceChoiceSavedIsStillADevice()
        {
            foreach (string id in new[] { "RC71L", "RC72L", "RC73X", "RC73Y", "RC74X", "legion-go", "legion-go-2", "legion-go-s", "handheld", "desktop" })
                Assert.True(DeviceProfile.All.Any(device => device.Id == id), $"Players who chose \"{id}\" would be shown as another device.");
        }
    }
}
