using Scarlett.Models;
using Scarlett.Plugins;
using Scarlett.Services.Library;
using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The other files Scarlett keeps: every value in them comes back, and a damaged one costs no more than itself.</summary>
    public sealed class SavedListsTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "scarlett-saved-" + Guid.NewGuid().ToString("N"));

        public SavedListsTests() => Directory.CreateDirectory(_folder);

        public void Dispose() => Directory.Delete(_folder, recursive: true);

        private static void AssertSurvives<T>(JsonTypeInfo<T> type, T value)
        {
            var lost = SavedValues.Differences(value, JsonSerializer.Deserialize(JsonSerializer.Serialize(value, type), type));
            Assert.True(lost.Count == 0, $"Lost from the {typeof(T).Name} file when Scarlett starts again:{Environment.NewLine}{string.Join(Environment.NewLine, lost)}");
        }

        [Fact]
        public void EveryValueOfALibraryGameSurvives()
        {
            AssertSurvives(ScarlettJsonContext.Default.ListGame, new List<Game> { SavedValues.Changed<Game>(), SavedValues.Off<Game>() });
            Assert.Empty(SavedValues.LeftOut(typeof(Game)));
        }

        [Fact]
        public void AGamesStoreAndWayToStartAreSavedAsWords()
        {
            string json = JsonSerializer.Serialize(new List<Game> { new() { Source = GameSource.Manual, LaunchKind = LaunchKind.Exe } }, ScarlettJsonContext.Default.ListGame);
            Assert.Contains("\"Source\": \"Manual\"", json);
            Assert.Contains("\"LaunchKind\": \"Exe\"", json);
        }

        [Fact]
        public void EveryValueOfAStoreItemSurvives()
        {
            AssertSurvives(ScarlettJsonContext.Default.ListStoreItem, new List<StoreItem> { SavedValues.Changed<StoreItem>(), SavedValues.Off<StoreItem>() });
            // "View all" tiles are made for a shelf as it is shown, never kept.
            Assert.Equal(["StoreItem.OpensList"], SavedValues.LeftOut(typeof(StoreItem)));
        }

        [Fact]
        public void WhatFriendsPlayedSurvives()
        {
            AssertSurvives(ScarlettJsonContext.Default.ListFriendPlay, new List<FriendPlay> { SavedValues.Changed<FriendPlay>() });
            Assert.Empty(SavedValues.LeftOut(typeof(FriendPlay)));
        }

        [Fact]
        public void AchievementsFirstSeenSurvive()
        {
            AssertSurvives(ScarlettJsonContext.Default.AchievementLedgerData, SavedValues.Changed<AchievementLedgerData>());
            Assert.Empty(SavedValues.LeftOut(typeof(AchievementLedgerData)));
            AssertSurvives(ScarlettJsonContext.Default.DictionaryStringXboxTitleLookup,
                new Dictionary<string, XboxTitleLookup> { ["Example.Racer_8wekyb3d8bbwe"] = SavedValues.Changed<XboxTitleLookup>() });
            Assert.Empty(SavedValues.LeftOut(typeof(XboxTitleLookup)));
        }

        [Fact]
        public void SleepsRecordedByAnOlderVersionAreRead()
        {
            string path = Path.Combine(_folder, SleepHistoryFile.FileName);
            File.WriteAllText(path, """
                {"version":1,"sleeps":[
                  {"start":"nonsense","minutes":5},
                  {"start":"2026-12-01T22:30:00.0000000Z","minutes":412.5,"onBattery":true,"wokeOnBattery":true,"startPercent":81.25,"endPercent":79.5,"timeoutSeconds":1800,"hibernated":true}]}
                """);
            // The damaged entry is passed over, the good one after it isn't.
            var sleep = Assert.Single(new SleepHistoryFile(path).Load());
            Assert.Equal(new SleepRecord
            {
                Start = new DateTime(2026, 12, 1, 22, 30, 0, DateTimeKind.Utc), Minutes = 412.5, OnBattery = true, WokeOnBattery = true,
                StartPercent = 81.25, EndPercent = 79.5, TimeoutSeconds = 1800, Hibernated = true,
            }, sleep);
        }

        [Theory]
        [InlineData("")]
        [InlineData("{ \"minutes\": 45, \"no")]
        [InlineData("[1, 2]")]
        public void APluginWithDamagedDataStartsEmptyAndCanSaveAgain(string damaged)
        {
            string path = Path.Combine(_folder, "data.json");
            File.WriteAllText(path, damaged);
            var storage = new PluginStorage(path);
            Assert.Empty(storage.Keys);
            Assert.Null(storage.Set("minutes", "50"));
            storage.Flush();
            var again = new PluginStorage(path);
            Assert.Equal(["minutes"], again.Keys);
            Assert.Equal("50", again.Get("minutes"));
        }

        [Fact]
        public void APluginsRemovedValueStaysRemovedAndTheOthersStay()
        {
            string path = Path.Combine(_folder, "data.json");
            var storage = new PluginStorage(path);
            storage.Set("a \"quoted\" key é", "\"text é\"");
            storage.Set("gone", "1");
            storage.Flush();
            storage.Remove("gone");
            storage.Flush();
            var again = new PluginStorage(path);
            Assert.Equal(["a \"quoted\" key é"], again.Keys);
            Assert.Equal("text é", JsonSerializer.Deserialize<string>(again.Get("a \"quoted\" key é")!));
            Assert.Equal(storage.Bytes, again.Bytes);
        }
    }
}
