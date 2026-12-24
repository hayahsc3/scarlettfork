using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class LaunchIdentityTests
    {
        [Fact]
        public void StoreAppAddedByHandIsKnownByItsPackageFamily()
        {
            var xboxApp = new Game
            {
                Source = GameSource.Manual, IsApp = true, LaunchKind = LaunchKind.Aumid,
                SourceId = "Microsoft.GamingApp_8wekyb3d8bbwe!Microsoft.Xbox.App",
                LaunchTarget = "Microsoft.GamingApp_8wekyb3d8bbwe!Microsoft.Xbox.App",
            };
            Assert.Equal("Microsoft.GamingApp_8wekyb3d8bbwe", LaunchIdentity.PackageFamily(xboxApp));
            Assert.Null(LaunchIdentity.InstallDir(xboxApp));
        }

        [Fact]
        public void XboxGameKeepsItsStoreFamily()
        {
            var game = new Game { Source = GameSource.Xbox, SourceId = "Fam_abc", LaunchKind = LaunchKind.Aumid, LaunchTarget = "Fam_abc!Game" };
            Assert.Equal("Fam_abc", LaunchIdentity.PackageFamily(game));
        }

        [Fact]
        public void ProgramsHaveNoPackageFamily()
        {
            var exe = new Game { Source = GameSource.Manual, LaunchKind = LaunchKind.Exe, LaunchTarget = @"C:\Tools\app.exe" };
            var uri = new Game { Source = GameSource.Manual, LaunchKind = LaunchKind.Uri, LaunchTarget = "steam://rungameid/1" };
            Assert.Null(LaunchIdentity.PackageFamily(exe));
            Assert.Null(LaunchIdentity.PackageFamily(uri));
        }

        [Fact]
        public void ShortcutIsFollowedToTheProgramsFolder()
        {
            var app = new Game
            {
                Source = GameSource.Manual, IsApp = true, LaunchKind = LaunchKind.Exe,
                LaunchTarget = @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Discord.lnk",
            };
            Assert.Equal(@"C:\Apps\Discord\", LaunchIdentity.InstallDir(app, _ => @"C:\Apps\Discord\Discord.exe"));
            // An unreadable shortcut gives no folder rather than the Start menu's.
            Assert.Null(LaunchIdentity.InstallDir(app, _ => null));
        }

        [Fact]
        public void DriveRootsAreTooBroad()
        {
            var game = new Game { Source = GameSource.Manual, LaunchKind = LaunchKind.Exe, LaunchTarget = @"D:\game.exe" };
            Assert.Null(LaunchIdentity.InstallDir(game));
            game.InstallDir = @"D:\Games\Thing";
            Assert.Equal(@"D:\Games\Thing\", LaunchIdentity.InstallDir(game));
        }

        // ── Games added by hand: which processes are theirs ─────────────

        private static Game Manual(string target, LaunchKind kind = LaunchKind.Exe, string? runsAs = null) =>
            new() { Source = GameSource.Manual, LaunchKind = kind, LaunchTarget = target, RunsAs = runsAs };

        private static bool Matches(Game game, string path, bool exact, Func<string, string?>? shortcut = null) =>
            LaunchIdentity.Matches(game, LaunchIdentity.InstallDir(game, shortcut), LaunchIdentity.Programs(game, shortcut), path, null, exact);

        private static bool Runs(Game game, string path, bool exact = false) =>
            LaunchIdentity.IsRunning(game, LaunchIdentity.InstallDir(game), LaunchIdentity.Programs(game), path, null, exact);

        [Fact]
        public void GameBehindALauncherIsKnownOnceItsProgramIsNoted()
        {
            // The player added the launcher; the game it starts lives somewhere else.
            var game = Manual(@"D:\Games\Thing\Launcher.exe");
            Assert.True(Matches(game, @"D:\Games\Thing\Launcher.exe", exact: true));
            Assert.False(Matches(game, @"E:\Thing Data\bin\thing.exe", exact: true));
            Assert.False(Matches(game, @"E:\Thing Data\bin\thing.exe", exact: false));

            game.RunsAs = @"E:\Thing Data\bin\thing.exe";
            Assert.True(Matches(game, @"e:\thing data\BIN\Thing.exe", exact: true));
            Assert.True(Matches(game, @"D:\Games\Thing\Launcher.exe", exact: true));
        }

        [Fact]
        public void ProgramInTheGamesFolderCountsOnlyWhereAWrongMatchIsHarmless()
        {
            // An Unreal game: the program added starts the real one in a subfolder.
            var game = Manual(@"D:\Games\Thing\Thing.exe");
            const string real = @"D:\Games\Thing\Thing\Binaries\Win64\Thing-Win64-Shipping.exe";
            Assert.True(Matches(game, real, exact: false));
            Assert.False(Matches(game, real, exact: true));
            game.RunsAs = real;
            Assert.True(Matches(game, real, exact: true));
        }

        [Fact]
        public void ShortcutIsKnownByTheProgramItPointsAt()
        {
            var game = Manual(@"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Thing.lnk");
            Func<string, string?> shortcut = _ => @"D:\Games\Thing\thing.exe";
            Assert.Equal(new[] { @"D:\Games\Thing\thing.exe" }, LaunchIdentity.Programs(game, shortcut));
            Assert.True(Matches(game, @"D:\Games\Thing\thing.exe", exact: true, shortcut));
            // The shortcut's own folder (the Start menu) is never the game's.
            Assert.False(Matches(game, @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\other.exe", exact: false, shortcut));
            // A shortcut that can't be read, or to something that isn't a program, names no program.
            Assert.Empty(LaunchIdentity.Programs(game, _ => null));
            Assert.Empty(LaunchIdentity.Programs(game, _ => @"D:\Games\Thing\start.bat"));
        }

        [Fact]
        public void BatchFilesAndLinksNameNoProgramUntilOneIsNoted()
        {
            Assert.Empty(LaunchIdentity.Programs(Manual(@"D:\Games\Thing\start.bat")));
            Assert.Empty(LaunchIdentity.Programs(Manual("uplay://launch/1/0", LaunchKind.Uri)));
            Assert.Equal(new[] { @"D:\Games\Thing\thing.exe" },
                LaunchIdentity.Programs(Manual("uplay://launch/1/0", LaunchKind.Uri, runsAs: @"D:\Games\Thing\thing.exe")));
            // The noted program isn't listed twice when it's the one that was added.
            Assert.Single(LaunchIdentity.Programs(Manual(@"D:\Games\Thing\thing.exe", runsAs: @"d:\games\thing\THING.exe")));
        }

        [Fact]
        public void StoreGamesAreKnownByFolderAndByWhatTheyRunAs()
        {
            var game = new Game { Source = GameSource.Steam, SourceId = "10", LaunchKind = LaunchKind.Uri, LaunchTarget = "steam://rungameid/10",
                InstallDir = @"D:\Steam\steamapps\common\Thing" };
            // A store game's launch target is a link, not a program; nothing is known until it runs as something.
            Assert.Empty(LaunchIdentity.Programs(game));
            Assert.True(Matches(game, @"D:\Steam\steamapps\common\Thing\bin\thing.exe", exact: true));
            Assert.False(Matches(game, @"D:\Steam\steamapps\common\Thing Two\thing.exe", exact: true));

            // A store game installed outside its store's folder is known by what it really runs as, once noted.
            game.RunsAs = @"E:\Silver Palace\Binaries\Win64\SilverPalaceClient-Win64-Shipping.exe";
            Assert.True(Matches(game, @"e:\silver palace\binaries\win64\silverpalaceclient-win64-shipping.exe", exact: true));
            Assert.False(Matches(game, @"E:\Silver Palace\Other.exe", exact: true));
        }

        [Fact]
        public void TheToolThatDownloadsEpicGamesIsNotAnyOfThem()
        {
            // Games installed through Scarlett are started by Legendary, which downloads and updates them too. Download
            // mode froze an update of Fortnite: its downloader counted as the game running.
            const string tool = @"C:\Users\me\AppData\Local\Packages\Scarlett\LocalState\tools\legendary-0.21.1.exe";
            var game = new Game { Source = GameSource.Epic, SourceId = "Fortnite", LaunchKind = LaunchKind.Exe,
                LaunchTarget = tool, InstallDir = @"C:\Games\Epic\Fortnite" };
            const string own = @"C:\Games\Epic\Fortnite\FortniteGame\Binaries\Win64\FortniteClient-Win64-Shipping.exe";
            Assert.Empty(LaunchIdentity.Programs(game));
            Assert.False(Matches(game, tool, exact: false)); // what Quick Resume freezes and closing a game ends
            Assert.False(Runs(game, tool));                  // what Home lists as running
            Assert.True(Matches(game, own, exact: false));
            Assert.True(Runs(game, own));
            // Also once the game has been seen to run.
            game.RunsAs = own;
            Assert.False(Matches(game, tool, exact: false));
            Assert.True(Runs(game, own));
        }

        [Fact]
        public void AStoreGamesOwnStartProgramStillCounts()
        {
            var game = new Game { Source = GameSource.Gog, SourceId = "1", LaunchKind = LaunchKind.Exe,
                LaunchTarget = @"d:\gog\thing\bin\thing.exe", InstallDir = @"D:\GOG\Thing\" };
            Assert.Equal(new[] { game.LaunchTarget }, LaunchIdentity.Programs(game));
            // A folder that only begins alike is another one.
            game.LaunchTarget = @"D:\GOG\Thing Two\thing.exe";
            Assert.Empty(LaunchIdentity.Programs(game));
            // An emulated game runs as its emulator, which is never in the game's folder.
            var emulated = new Game { Source = GameSource.Emulated, SourceId = @"D:\Roms\a.iso", LaunchKind = LaunchKind.Exe,
                LaunchTarget = @"D:\Emulators\Dolphin\Dolphin.exe", InstallDir = @"D:\Roms" };
            Assert.Equal(new[] { emulated.LaunchTarget }, LaunchIdentity.Programs(emulated));
        }

        [Fact]
        public void AStoreGamesLauncherInTheGamesFolderBelongsToTheTitleButIsNotTheGameRunning()
        {
            // Silver Palace: its launcher is installed in the game's own folder and stays running after the game ends.
            var game = new Game { Source = GameSource.Epic, SourceId = "x", LaunchKind = LaunchKind.Uri,
                LaunchTarget = "com.epicgames.launcher://apps/x", InstallDir = @"C:\Games\SilverPalace" };
            const string launcher = @"C:\Games\SilverPalace\epic\1.2.8\SilverPalaceLauncherGlobal.exe";
            const string monitor = @"C:\Games\SilverPalace\epic\1.2.8\SilverPalaceMonitorGlobal.exe";
            const string shipped = @"C:\Games\SilverPalace\epic\Game\Binaries\Win64\Game-Win64-Shipping.exe";
            // Until something is noted, the folder is what the game is known by — the launcher and the monitor included.
            Assert.True(Matches(game, launcher, exact: false));
            // The game's own program belongs to the title wherever it runs, and so does the folder's launcher: a
            // launch follows everything the folder knows.
            game.RunsAs = shipped;
            Assert.True(Matches(game, shipped, exact: false));
            Assert.True(Matches(game, launcher, exact: false));
            // But the launcher left in the folder is not the game running: it must not keep the title running.
            Assert.True(Runs(game, shipped));
            Assert.False(Runs(game, launcher));
            Assert.False(Runs(game, monitor));
        }

        [Fact]
        public void TheProgramALaunchLearnedWhileItWatchesIsUsedRightAway()
        {
            // The Witcher 3: a launch freezes its programs (the launcher it was asked to start) before the game is
            // seen, learns the game runs as another program, and hands over — then the game restarts its own process
            // under that learned path. Matching must consult the game's current RunsAs, not only the frozen list.
            var game = new Game
            {
                Source = GameSource.Gog, LaunchKind = LaunchKind.Exe,
                LaunchTarget = @"C:\Games\Witcher 3\bin\x64\REDprelauncher.exe",
            };
            const string dir = @"C:\Games\Witcher 3\";
            var frozen = LaunchIdentity.Programs(game);
            const string learned = @"C:\Games\Witcher 3\bin\x64_dx12\witcher3.exe";
            game.RunsAs = learned;
            Assert.True(LaunchIdentity.Matches(game, dir, frozen, learned, null));
            // Another program in the folder — a launcher outliving the game, as Silver Palace's — belongs to the
            // title (a launch follows it), but it is not the game running.
            const string redlauncher = @"C:\Games\Witcher 3\bin\x64\REDlauncher.exe";
            Assert.True(LaunchIdentity.Matches(game, dir, frozen, redlauncher, null));
            Assert.False(LaunchIdentity.IsRunning(game, dir, frozen, redlauncher, null));
        }

        [Fact]
        public void AGamesOtherExeIsFollowedWhileWhatItRunsAsIsKnown()
        {
            // A game switching exe (DX11 to DX12): the new exe is in the folder, so it belongs to the title and a
            // launch follows it, though the noted program is the old one — and once the launch has seen the new exe
            // run, that's what the title runs as.
            var game = new Game { Source = GameSource.Steam, SourceId = "10", LaunchKind = LaunchKind.Uri,
                LaunchTarget = "steam://rungameid/10", InstallDir = @"D:\Games\Thing", RunsAs = @"D:\Games\Thing\thing_dx11.exe" };
            var dir = LaunchIdentity.InstallDir(game);
            var programs = LaunchIdentity.Programs(game);
            const string dx12 = @"D:\Games\Thing\thing_dx12.exe";
            Assert.True(LaunchIdentity.Matches(game, dir, programs, dx12, null));      // belongs: a launch follows it
            Assert.False(LaunchIdentity.IsRunning(game, dir, programs, dx12, null));   // not the noted program...
            game.RunsAs = dx12;                                                         // ...until the launch notes it
            Assert.True(LaunchIdentity.IsRunning(game, dir, programs, dx12, null));
        }

        [Fact]
        public void WithoutANotedProgramTheFolderAndProgramsAreWhatRuns()
        {
            var game = new Game { Source = GameSource.Gog, LaunchKind = LaunchKind.Exe, LaunchTarget = @"D:\Games\Thing\start.bat" };
            var dir = LaunchIdentity.InstallDir(game);
            var programs = LaunchIdentity.Programs(game);
            Assert.True(LaunchIdentity.IsRunning(game, dir, programs, @"D:\Games\Thing\thing.exe", null));
            // A title added by hand, where a wrong match does harm: only its exact programs, not the folder.
            var manual = Manual(@"D:\Games\Thing\Launcher.exe");
            var mdir = LaunchIdentity.InstallDir(manual);
            var mprograms = LaunchIdentity.Programs(manual);
            Assert.True(LaunchIdentity.IsRunning(manual, mdir, mprograms, @"D:\Games\Thing\Launcher.exe", null, exactManual: true));
            Assert.False(LaunchIdentity.IsRunning(manual, mdir, mprograms, @"D:\Games\Thing\other.exe", null, exactManual: true));
        }

        [Fact]
        public void StoreAppAddedAsAGameIsKnownByItsPackageFamily()
        {
            var game = Manual("Fam_abc!Game", LaunchKind.Aumid);
            Assert.True(LaunchIdentity.Matches(game, null, LaunchIdentity.Programs(game), @"C:\Program Files\WindowsApps\Fam\game.exe", "fam_ABC", exactManual: true));
            Assert.False(LaunchIdentity.Matches(game, null, LaunchIdentity.Programs(game), @"C:\Program Files\WindowsApps\Fam\game.exe", "Other_abc", exactManual: true));
            Assert.False(LaunchIdentity.Matches(game, null, LaunchIdentity.Programs(game), @"C:\Program Files\WindowsApps\Fam\game.exe", null, exactManual: true));
        }

        [Fact]
        public void SteamShortcutUsesTheSteamGamesFolder()
        {
            var shortcut = Manual("steam://rungameid/1030300", LaunchKind.Uri);
            Assert.Equal("1030300", LaunchIdentity.SteamAppId(shortcut));
            Assert.Equal(@"D:\Steam\steamapps\common\Thing\",
                LaunchIdentity.InstallDir(shortcut, steamFolder: app => app == "1030300" ? @"D:\Steam\steamapps\common\Thing" : null));
            Assert.Null(LaunchIdentity.InstallDir(shortcut));
            // A shortcut to a non-Steam game has a 64-bit id that no Steam folder belongs to.
            var nonSteam = Manual("steam://rungameid/13194139533312000000", LaunchKind.Uri);
            Assert.Null(LaunchIdentity.SteamAppId(nonSteam));
            Assert.Null(LaunchIdentity.InstallDir(nonSteam, steamFolder: _ => @"D:\wrong"));
            Assert.Null(LaunchIdentity.SteamAppId(Manual(@"D:\Games\Thing\thing.exe")));
        }

        [Fact]
        public void FoldersManyProgramsShareAreNotAGamesFolder()
        {
            var shared = new[] { @"C:\Users\me\Desktop", @"C:\Program Files", @"C:\Users\me\Downloads\" };
            bool Shared(string dir) => LaunchIdentity.IsSharedFolder(dir, shared, @"C:\Windows");

            Assert.True(Shared(@"C:\Users\me\Desktop\"));
            Assert.True(Shared(@"c:\users\me\downloads"));
            Assert.True(Shared(@"C:\Windows\System32\"));
            Assert.True(Shared(@"C:\Windows"));
            // A folder of the game's own inside one of them is fine, and so is a folder that only starts the same.
            Assert.False(Shared(@"C:\Program Files\Thing\"));
            Assert.False(Shared(@"C:\Users\me\Desktop\Thing\"));
            Assert.False(Shared(@"C:\WindowsGames\Thing\"));

            // A batch file on the desktop: the desktop isn't the game's folder.
            var onDesktop = Manual(@"C:\Users\me\Desktop\start thing.bat");
            Assert.Null(LaunchIdentity.InstallDir(onDesktop, shared: Shared));
            Assert.Equal(@"C:\Users\me\Desktop\", LaunchIdentity.InstallDir(onDesktop));
            Assert.Equal(@"C:\Program Files\Thing\", LaunchIdentity.InstallDir(Manual(@"C:\Program Files\Thing\thing.exe"), shared: Shared));
        }

        [Fact]
        public void AStoreClientsInstallFolderIsTheTreeItsHelpersRunFrom()
        {
            var shared = new[] { @"C:\Program Files", @"C:\Program Files (x86)" };
            bool Shared(string dir) => LaunchIdentity.IsSharedFolder(dir, shared, @"C:\Windows");
            // Epic's web helper runs deep in the client's binaries and its CEF subprocess in a sibling tree: the
            // client's folder is the Epic Games one, not the whole of Program Files (x86).
            Assert.Equal(@"C:\Program Files (x86)\Epic Games\",
                LaunchIdentity.ClientInstallFolder(@"C:\Program Files (x86)\Epic Games\Launcher\Portal\Binaries\Win64", Shared));
            // Steam's helper in its root: the Steam folder itself.
            Assert.Equal(@"C:\Program Files (x86)\Steam\",
                LaunchIdentity.ClientInstallFolder(@"C:\Program Files (x86)\Steam", Shared));
            // A program on a folder many share, or none known: no tree of its own to tell.
            Assert.Null(LaunchIdentity.ClientInstallFolder(@"C:\Windows\System32", Shared));
            Assert.Null(LaunchIdentity.ClientInstallFolder(null, Shared));
        }

        [Fact]
        public void AStoreClientsOwnHelperIsToldFromTheGameOrLauncherItStarts()
        {
            var clientPids = new HashSet<uint> { 100 };
            var steamTree = new List<string> { @"C:\Program Files (x86)\Steam\" };
            // Epic's CEF subprocess: a direct child of the client, running from the client's own tree, and belonging to
            // no title — the client's own plumbing, left out of the family.
            Assert.True(LaunchIdentity.IsClientHelper(
                @"C:\Program Files (x86)\Epic Games\Launcher\Engine\Binaries\Win64\UnrealCEFSubProcess.exe",
                100, clientPids, new List<string> { @"C:\Program Files (x86)\Epic Games\" }, belongsToTitle: false));
            // A Steam game in the client's tree (steamapps\common) belongs by folder: followed wherever it runs.
            Assert.False(LaunchIdentity.IsClientHelper(
                @"C:\Program Files (x86)\Steam\steamapps\common\Thing\thing.exe",
                100, clientPids, steamTree, belongsToTitle: true));
            // An external launcher the client started, outside the client's tree: followed, whatever it belongs to.
            Assert.False(LaunchIdentity.IsClientHelper(
                @"D:\Games\Witcher 3\bin\x64\REDlauncher.exe", 100, clientPids, steamTree, belongsToTitle: false));
            // A process the client didn't start: not the client's helper, whatever it runs from.
            Assert.False(LaunchIdentity.IsClientHelper(
                @"C:\Program Files (x86)\Steam\steam.exe", 999, clientPids, steamTree, belongsToTitle: false));
            // No tree to tell (the client's own folder is one many programs share): nothing is excluded.
            Assert.False(LaunchIdentity.IsClientHelper(
                @"C:\Program Files (x86)\Steam\steam.exe", 100, clientPids, null, belongsToTitle: false));
        }

        [Fact]
        public void WhatALaunchStartedThatTheFolderDoesNotKnowIsASidekick()
        {
            // The Witcher 3's and Cyberpunk 2077's REDprelauncher hands over to REDlauncher, installed outside the
            // game's folder: the launch's own program started it, the folder match doesn't know it.
            Assert.True(LaunchIdentity.IsSidekick(followChildren: false, tracked: true, matchesGame: false));
        }

        [Fact]
        public void TheGamesOwnFolderIsNeverASidekick()
        {
            // The game's process (or a launcher in its folder) is the title, however it got started.
            Assert.False(LaunchIdentity.IsSidekick(followChildren: false, tracked: true, matchesGame: true));
        }

        [Fact]
        public void AHandAddedTitleHasNoSidekicksItsFamilyIsHowTheGameIsFound()
        {
            Assert.False(LaunchIdentity.IsSidekick(followChildren: true, tracked: true, matchesGame: false));
        }

        [Fact]
        public void AStoreGamesLaunchFollowsNothingSoNothingIsASidekick()
        {
            // Steam / Epic / Xbox launches start no process of their own to follow: the family stays empty.
            Assert.False(LaunchIdentity.IsSidekick(followChildren: false, tracked: false, matchesGame: false));
        }
    }
}
