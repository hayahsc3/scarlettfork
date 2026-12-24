using Scarlett.Services.Library;
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class EpicNewLauncherTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "scarlett-eglv2-" + Guid.NewGuid().ToString("N"));

        public EpicNewLauncherTests() => Directory.CreateDirectory(_dir);
        public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { } }

        private const string Header = """{"version":1,"writtenAt":"2026-12-01T10:00:00Z","entries":0}""";

        private static string Line(string id, string app, string item = "item", bool complete = true, string? parent = null, string dir = @"D:\\Epic\\Game") =>
            $$"""{"installationId":"{{id}}","complete":{{(complete ? "true" : "false")}},"dir":"{{dir}}","platform":"Windows","namespace":"ns","itemId":"{{item}}","artifactId":"{{app}}"{{(parent == null ? "" : $",\"parentInstallationId\":\"{parent}\"")}}}""";

        private void Log(params string[] lines) => File.WriteAllLines(Path.Combine(_dir, EpicNewLauncher.InstallLog), lines);

        private void Write(string relative, string text)
        {
            var file = Path.Combine(_dir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }

        [Fact]
        public void TheLastLineOfAnInstallIsItsStateNow()
        {
            var installs = EpicNewLauncher.Replay(new[]
            {
                Header,
                Line("A", "Fortnite", complete: false),
                Line("B", "Sugar"),
                Line("A", "Fortnite"),
                """{"installationId":"B","deleted":true}""",
                "",
                """{"installationId":"C","complete":tr""", // cut off while the launcher was writing
            });

            var only = Assert.Single(installs);
            Assert.Equal("Fortnite", only.AppName);
            Assert.True(only.Complete);
            Assert.Equal(@"D:\Epic\Game", only.Dir);
            Assert.Equal("ns", only.Namespace);
            Assert.Equal("item", only.ItemId);
        }

        [Fact]
        public void NoLauncherMeansNoGames() => Assert.Empty(EpicNewLauncher.InstalledGames(_dir));

        [Fact]
        public void UnfinishedInstallsAndAddOnsAreLeftOut()
        {
            Log(Header, Line("A", "Fortnite", dir: @"D:\\Epic\\Fortnite"), Line("B", "Half", complete: false), Line("C", "Dlc", parent: "A"));

            var game = Assert.Single(EpicNewLauncher.InstalledGames(_dir));
            Assert.Equal("Fortnite", game.AppName);
            Assert.Equal("Fortnite", game.Name); // nothing names it, so its folder does
        }

        [Fact]
        public void AGameKnownFromBeforeStaysWhileTheLauncherUpdatesIt()
        {
            Log(Header, Line("A", "Fortnite", complete: false, dir: @"D:\\Epic\\Fortnite"), Line("B", "FirstDownload", complete: false),
                Line("C", "Dlc", complete: false, parent: "A"));

            var game = Assert.Single(EpicNewLauncher.InstalledGames(_dir, null, out int unfinished, app => app is "Fortnite" or "Dlc"));

            Assert.Equal("Fortnite", game.AppName);
            Assert.Equal(@"D:\Epic\Fortnite", game.Dir);
            Assert.Equal(1, unfinished); // the first download
        }

        [Fact]
        public void AFinishedInstallComesBeforeAnUnfinishedRecordOfTheSameGame()
        {
            Log(Header, Line("A", "Fortnite", complete: false, dir: @"D:\\Old\\Fortnite"), Line("B", "Fortnite", dir: @"D:\\Epic\\Fortnite"));

            var game = Assert.Single(EpicNewLauncher.InstalledGames(_dir, null, out _, _ => true));

            Assert.Equal(@"D:\Epic\Fortnite", game.Dir);
        }

        [Fact]
        public void TheNameComesFromTheKeptManifestThenWindowsThenTheCaches()
        {
            Log(Header, Line("A", "AppA", "itemA"), Line("B", "AppB", "itemB"), Line("C", "AppC", "itemC"), Line("D", "AppD", "itemD"));
            Write(@"import-scan\v1-items\A.item", """{"DisplayName":"Kept Name","AppName":"AppA","MainGameAppName":"AppA","AppCategories":["public","games","applications"]}""");
            Write(@"cache\prod\catalog-cache.json", """{"items":{"itemA":{"item":{"title":"Catalog A"}},"itemC":{"item":{"title":"Catalog C","mainGameItem":null,"categories":[{"path":"games"}]}}}}""");
            Write(@"cache\prod\account\abc\library-cache.json", """{"items":[{"title":"Library D","appId":{"itemId":"itemD"}},{"title":"Library C","appId":{"itemId":"itemC"}}]}""");

            var games = EpicNewLauncher.InstalledGames(_dir, app => app == "AppB" ? "Windows Name" : null)
                .ToDictionary(game => game.AppName, game => game.Name);

            Assert.Equal("Kept Name", games["AppA"]);
            Assert.Equal("Windows Name", games["AppB"]);
            Assert.Equal("Catalog C", games["AppC"]);
            Assert.Equal("Library D", games["AppD"]);
        }

        [Fact]
        public void WhatIsNotAGameIsLeftOut()
        {
            Log(Header, Line("A", "UE_5.6", "engine"), Line("B", "Expansion", "dlc"), Line("C", "Plugin", "plugin"), Line("D", "Game", "game"));
            Write(@"import-scan\v1-items\A.item", """{"DisplayName":"Unreal Engine","AppName":"UE_5.6","AppCategories":["public","engines"]}""");
            Write(@"cache\prod\catalog-cache.json", """{"items":{"dlc":{"item":{"title":"Expansion","mainGameItem":{"id":"game"},"categories":[{"path":"games"}]}},"plugin":{"item":{"title":"Plugin","categories":[{"path":"plugins"}]}},"game":{"item":{"title":"Game","categories":[{"path":"games"},{"path":"applications"}]}}}}""");

            Assert.Equal("Game", Assert.Single(EpicNewLauncher.InstalledGames(_dir)).Name);
        }

        // The shape of the files on a device that moved to launcher 0.133 with one game ready and one waiting for
        // an update (ids of the installs made up, long lists cut short).
        private const string DeviceHeader = """{"version":1,"writtenAt":"2026-12-10T16:55:52Z","entries":2}""";
        private const string DeviceReady = """{"installationId":"11AA22BB33CC44DD55EE66FF77AA88BB","complete":true,"dir":"C:\\Program Files\\Epic Games\\GTAVEnhanced","platform":"Windows","namespace":"b0cd075465c44f87be3b505ac04a2e46","itemId":"122e5e90b7b8424d930be8bc1a7e05fb","artifactId":"8769e24080ea413b8ebca3f1b8c50951","version":"1.0.1158.16_v7","tags":[""],"sidecar":{"revision":0},"launchCommand":"","launchExecutable":"PlayGTAV.exe","writtenAt":"2026-12-10T16:53:58Z"}""";
        private const string DeviceWaiting = """{"installationId":"99FF88EE77DD66CC55BB44AA33FF22EE","complete":false,"dir":"C:\\Program Files\\Epic Games\\Fortnite","platform":"Windows","namespace":"fn","itemId":"4fe75bbc5a674f4f9b356b5c90567da5","artifactId":"Fortnite","version":"++Fortnite+Release-44.00-CL-61384392-Windows","tags":["","FortniteBR","Startup"],"pendingVersion":"++Fortnite+Release-44.00-CL-61384392-Windows","pendingTags":["","FortniteBR","Startup"],"resumesV1Components":true,"sidecar":{"revision":0},"launchCommand":"","launchExecutable":"FortniteGame/Binaries/Win64/FortniteBootstrapper.exe","writtenAt":"2026-12-10T16:53:58Z"}""";

        [Fact]
        public void ADeviceThatMovedToTheNewLauncherListsItsReadyGame()
        {
            Log(DeviceHeader, DeviceReady, DeviceWaiting);
            Write(@"import-scan\v1-items\11AA22BB33CC44DD55EE66FF77AA88BB.item", """
                {
                  "FormatVersion": 0,
                  "bIsIncompleteInstall": false,
                  "LaunchExecutable": "PlayGTAV.exe",
                  "bIsApplication": true,
                  "AppCategories": ["games", "applications"],
                  "DisplayName": "Grand Theft Auto V Enhanced",
                  "InstallationGuid": "11AA22BB33CC44DD55EE66FF77AA88BB",
                  "InstallLocation": "C:\\Program Files\\Epic Games\\GTAVEnhanced",
                  "InstallSize": 103346963483,
                  "MainWindowProcessName": "GTA5_Enhanced.exe",
                  "ProcessNames": ["PlayGTAV.exe"],
                  "CatalogNamespace": "b0cd075465c44f87be3b505ac04a2e46",
                  "CatalogItemId": "122e5e90b7b8424d930be8bc1a7e05fb",
                  "AppName": "8769e24080ea413b8ebca3f1b8c50951",
                  "MainGameCatalogNamespace": "",
                  "MainGameCatalogItemId": "",
                  "MainGameAppName": ""
                }
                """);
            Write(@"import-scan\v1-items\99FF88EE77DD66CC55BB44AA33FF22EE.item",
                """{"bIsIncompleteInstall":true,"AppCategories":["games","applications"],"DisplayName":"Fortnite","AppName":"Fortnite","MainGameAppName":""}""");
            Write(@"import-scan\imported.json", """{"version":1,"gamesImported":2}""");

            var game = Assert.Single(EpicNewLauncher.InstalledGames(_dir, null, out int unfinished));

            Assert.Equal(1, unfinished);
            Assert.Equal("8769e24080ea413b8ebca3f1b8c50951", game.AppName);
            Assert.Equal("Grand Theft Auto V Enhanced", game.Name);
            Assert.Equal(@"C:\Program Files\Epic Games\GTAVEnhanced", game.Dir);
            Assert.Equal("b0cd075465c44f87be3b505ac04a2e46", game.Namespace);
            Assert.Equal("122e5e90b7b8424d930be8bc1a7e05fb", game.ItemId);
        }

        [Fact]
        public void AGameInstalledByTheNewLauncherIsNamedByItsCaches()
        {
            // No kept manifest and no installed apps entry: what the launcher's own caches look like on a device.
            Log(DeviceHeader, DeviceReady);
            Write(@"cache\prod\catalog-cache.json", """
                {"items":{
                  "122e5e90b7b8424d930be8bc1a7e05fb":{"item":{"id":"122e5e90b7b8424d930be8bc1a7e05fb","namespace":"b0cd075465c44f87be3b505ac04a2e46",
                    "title":"Grand Theft Auto V Enhanced","keyImages":[{"type":"DieselGameBox","url":"https://example.invalid/a.jpg","width":2560,"height":1440,"localUrl":null}],
                    "categories":[{"path":"games"},{"path":"applications"}],
                    "releaseInfo":[{"appId":"8769e24080ea413b8ebca3f1b8c50951","platform":["Windows"],"compatibleApps":null}],
                    "mainGameItem":null,"customAttributes":{"FolderName":{"type":"STRING","value":"GTAVEnhanced"}},"dlcItemList":null,
                    "entitlementType":"EXECUTABLE","itemType":"DURABLE","status":"ACTIVE"},"expiresAt":1796928532928,"cachedAt":1796926732928}},
                 "schemaVersion":1,"locale":"en-US"}
                """);
            Write(@"cache\prod\account\0123456789abcdef0123456789abcdef\library-cache.json", """
                {"items":[{"relationshipId":"b0cd075465c44f87be3b505ac04a2e46:122e5e90b7b8424d930be8bc1a7e05fb:8769e24080ea413b8ebca3f1b8c50951",
                  "appId":{"namespaceId":"b0cd075465c44f87be3b505ac04a2e46","itemId":"122e5e90b7b8424d930be8bc1a7e05fb","appName":"8769e24080ea413b8ebca3f1b8c50951"},
                  "recordType":"APPLICATION","acquisitionDate":"2025-03-03T19:58:16.654Z","tags":[{"id":"1216","name":"Action","groupName":"genre"}],
                  "title":"Library Title","owned":true}],
                 "expiresAt":1796932828857,"cachedAt":1796926732921,"schemaVersion":3}
                """);

            Assert.Equal("Grand Theft Auto V Enhanced", Assert.Single(EpicNewLauncher.InstalledGames(_dir)).Name);
        }

        [Fact]
        public void AGameShowsUpOnceItsUpdateIsDone()
        {
            Log(DeviceHeader, DeviceReady, DeviceWaiting, DeviceWaiting.Replace("\"complete\":false", "\"complete\":true"));

            Assert.Equal(new[] { "8769e24080ea413b8ebca3f1b8c50951", "Fortnite" },
                EpicNewLauncher.InstalledGames(_dir).Select(game => game.AppName).OrderBy(app => app, StringComparer.Ordinal).ToArray());
        }

        [Fact]
        public void TheLogIsReadWhileTheLauncherHasItOpen()
        {
            Log(DeviceHeader, DeviceReady);
            using var held = new FileStream(Path.Combine(_dir, EpicNewLauncher.InstallLog), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

            Assert.Single(EpicNewLauncher.InstalledGames(_dir));
        }

        [Fact]
        public void ABrokenCacheStillListsTheGame()
        {
            Log(Header, Line("A", "AppA", dir: @"D:\\Epic\\Alan Wake 2\\"));
            Write(@"cache\prod\catalog-cache.json", "{ not json");

            Assert.Equal("Alan Wake 2", Assert.Single(EpicNewLauncher.InstalledGames(_dir)).Name);
        }
    }
}
