# Host events reference

Status: **internal, phase 3**. The bus is built and fed. Scarlett's own screens subscribe to the two events between
them ([below](#between-scarletts-own-screens)); nothing subscribes to the others yet. Plugins get it in phase 6
through `scarlett.events.on(...)` (see [modular-architecture.md](modular-architecture.md#4-plugin-runtime)). Until
phase 5 nothing here is public, so names and payloads can still change. Once they ship, a name never changes, and a
changed payload gets a new name.

Code: `Scarlett/HostApi/`. `EventBus` is the bus, `HostEvent.cs` has the names and payload records, `GameInfo` is the
projected game, and `HostEvents` is the launcher's bus plus the calls its sources make.

## Events

| Name | Payload | When it fires | Source | Thread |
| --- | --- | --- | --- | --- |
| `game.started` | `GameInfo` | A game launched from Scarlett has its window up and is handed the screen (the loading screen's "Ready"). | `LaunchMonitor.Poll` | Pool thread |
| `game.exited` | `GameInfo` | A game Scarlett launched has been gone for two checks in a row, about 4 s after it ends. This is the same rule the shell uses to return to Home. It also fires when a game in Quick Resume ends: closed to make room, force closed with X, or ended on its own while frozen. | `LaunchMonitor.GameRunning`, `QuickResume` | Pool thread from a launch. UI thread from Quick Resume. |
| `game.suspended` | `GameInfo` | A game joined Quick Resume: frozen by the player, or frozen for sleep by Enhanced sleep. | `QuickResume.Add` | UI thread |
| `game.resumed` | `GameInfo` | A game in Quick Resume was unfrozen to be played. It fires before its window is back in front. | `QuickResume.ResumeAsync` | The caller's thread. That's the UI thread, except for the Command Center widget's test hook. |
| `library.changed` | none | Games were added, removed, hidden, renamed or launched, or a rescan found a difference. Ask for the games again. | `LibraryService.Changed` | Any. Rescans after a store's folders change run on a pool thread, and most of the player's own changes run on the UI thread. |
| `device.sleep` | none | Enhanced sleep's flow is about to ask Windows to sleep. Its animation is done, games are frozen, and in download mode the downloads are done or paused. | `SleepCoordinator.Begin` | UI thread |
| `device.wake` | `Slept` (bool) | Scarlett is running again after `device.sleep`. `Slept` is false when Windows didn't sleep after all, because the screen never went off and Scarlett gave up. | `SleepCoordinator.Begin` | UI thread |

Every `device.sleep` is followed by one `device.wake`. A game's events follow its states: `game.started` or
`game.resumed` (running), `game.suspended`, `game.exited`. An event that would leave a game in the state it's already in
is dropped (`GameLifecycle`). That covers a game closed from Quick Resume and also seen gone by its launch's watch (one
`game.exited`), and a game Quick Resume couldn't close that it froze again (no second `game.suspended`). A game never
seen before takes any event, so after a restart a frozen game's first event can be `game.resumed` or `game.exited`.

### What isn't covered yet

- Apps (Library → Apps) get no game events. Games started outside Scarlett aren't seen either.
- Only the latest launch is watched for its exit. A game left running when another starts (one Quick Resume couldn't
  freeze, such as an anti-cheat game) reports no `game.exited`.
- `game.suspended` doesn't say whether the game was frozen for sleep.
- `device.sleep` and `device.wake` come from Enhanced sleep only. With Enhanced sleep off, Windows' own sleep isn't
  reported yet. The power notifications `OverlayService` gets (`QuickResume.OnSystemWake`) are where that would come
  from. Download mode's dark screen isn't sleep. The events fire when it ends in real sleep.

## Between Scarlett's own screens

Two events aren't offered to plugins (they aren't in `EventNames.All`). Settings publishes them, so its rows don't have
to know which screens show a setting.

| Name | Payload | When it fires | Source | Thread |
| --- | --- | --- | --- | --- |
| `setting.changed` | `Setting`: the setting's name in `ScarlettSettingsData` | A row in Settings changed a setting and saved it. | The Settings rows (`Saved`; the power defaults after `PowerService.SetDefaultWatts` has saved) | UI thread |
| `artwork.cleared` | none | Settings → Library → Re-download all artwork deleted the cached art. | That row | UI thread |

Who follows `setting.changed`, in the order they subscribed, all before the row's own code goes on:

1. The shell applies the settings (navigation sounds, the header's clock and status). Every setting.
2. Home draws its own part again: the hero and the row for `HideHomeGameLogos`, the hero for `MinimalHomeUi`,
   `HidePlayStats` and `QuickResumeFrameHero`, the main button for `StartGamesWithA`, Quick Resume's cards for `HomeQuickResume` and `QuickResumeClipsWhere`,
   the hero's line for `DefaultWattsBattery` and `DefaultWattsPlugged` (Settings → Performance's power defaults).
3. The Library builds again for `HidePlayStats`. It is made before Home, so it runs before it; the two don't touch
   each other's views. An open game page follows `HideHomeGameLogos` (its art is looked up again) and `MinimalHomeUi`;
   it is made before Home too.
4. The shell again: the tabs for `HideGamePass`, `HideStore` and `HideFriends`; every screen laid out again for
   `HomeTileStyle`, `RecentCount`, `AchievementPopups`, `HomeQuickResume`, `HideEmulatedCartridges` and
   `SteamGridDbApiKey` (which first forgets the art that wasn't found); the name for `ProfileName`; the update dot for
   `UpdateNotify`; an update check for `AutoUpdate` turned on; the living room's power hand-back for `DeviceProfile`.

For `artwork.cleared`, Home lets go of the hero's art and the shell lays every screen out again.

A setting saved outside the Settings rows (first-run setup, the in-game menu, the Command Center widget) publishes
neither: those places update what they change themselves, as before. `SettingsStore.Changed` still fires on every save,
for the services that read the settings again.

## Subscribing

```csharp
using var sub = HostEvents.Bus.Subscribe<GameStarted>(e => Log(e.Game.Title));
using var ui = HostEvents.Bus.Subscribe<LibraryChanged>(_ => Rebuild(), post: a => dispatcher.TryEnqueue(() => a()));
```

- Subscriptions are disposable, and disposing one twice is harmless. A subscription disposed during a publish, or
  before its posted call gets its turn, isn't called.
- Handlers for an event type run in the order they subscribed. A handler that publishes runs the inner event's
  handlers before the outer event moves on to its next handler (depth first). Subscriptions match the exact payload
  type.
- By default a handler runs on the publishing thread, synchronously, so the source waits for it. `device.sleep`'s
  handlers hold up the sleep, and `game.started`'s hold up the handover. Keep them short, or pass `post` to run them
  elsewhere: the UI dispatcher for UI work, or a plugin's worker thread in phase 6.
- A handler that throws, or a `post` that throws, is logged to LaunchTrace.log as
  `[Events] <owner>'s <event> handler failed`. The other handlers still run, and the source never sees the exception.
  `owner` defaults to `scarlett`. Plugins will pass their ID.
- Sources publish through a builder (`Publish(() => new GameStarted(...))`), so nothing is projected or looked up while
  nothing listens. A builder that returns null publishes nothing, and one that throws is logged.

## GameInfo

The projected, plugin-safe view of a game (`GameInfo.From(Game, secondsPlayed)`):

| Field | Meaning |
| --- | --- |
| `Id` | Opaque and stable: `g-` and 16 hex digits of a SHA-256 of the library key. It's the same on every run and device, so a plugin can keep notes per game. |
| `Title` | The name Scarlett shows. If the player renamed the game, it's their name. |
| `Source` | `steam`, `xbox`, `epic`, `gog`, `manual`, `emulated`, or `unknown` for a game no longer in the library. |
| `Installed` | True for library games. |
| `LastPlayed` | Null when the game has never been played. |
| `Playtime` | Total time played, as PlayStats records it, or null when nothing is recorded. |
| `Played` | Has a last-played time or some play time. |
| `Artwork` | `Cover`, `Landscape`, `Hero` and `Logo` URLs. They're filled for Steam games only, because Steam publishes art on its CDN under the app ID. Other stores' art comes from lookups (some with the player's SteamGridDB key) and is cached as local files, so it's left out. |

It never carries the library key, store IDs, the install folder, the launch target, launch arguments, the working
folder, the program a game runs as, local artwork files or anything about accounts. The one exception is the Steam
app ID inside Steam's public artwork URLs. `GameInfoTests` checks the field list and that none of a game's private
values reach the JSON.

**Request-scoped IDs are not added yet.** The plugin message contract hands out "opaque request-scoped game IDs":
`collectLibrary`'s rows carry them, and the reply may only use IDs from that request
([extension-design.md](extension-design.md)). They belong to the JSON contract and the Jint host in phase 6, where each
call is a request. In-process events need an ID a plugin can keep, so they use `GameInfo.Id`. When requests exist, a
request-scoped ID can map to `GameInfo.Id` inside the request without changing anything here.
