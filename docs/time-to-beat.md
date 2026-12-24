# Time to beat

How long a game takes, on its page: the main story, with extras, and everything. The figures are IGDB's, told by its
players. Scarlett never asks IGDB itself: a daily job in the theme catalogue's repository makes one file, and every
Scarlett downloads that same file, at most once a day and not on a metered connection, and looks games up on the device. So nobody learns which games a
player has, and no key is in the app.

**The file isn't published yet.** It waits for IGDB's written permission. Until it is there Scarlett shows nothing
about times, in Settings too, and the day it appears every Scarlett picks it up, without an update.

## The file

`https://eltarras.github.io/scarlett-catalogue/v1/time-to-beat.json`, at most 8 MB:

```json
{ "format": 1, "source": "IGDB", "made": "2026-12-23T04:00:00Z", "games": [
  { "name": "Elden Ring", "times": [2610, 6900, 10410], "players": 29, "steam": ["1245620"], "xbox": ["9P3J32CTXLRZ"] },
  { "name": "Super Mario World", "times": [180, 330, 600], "players": 12, "systems": ["snes", "gba"] }
] }
```

| Name | What it is |
| --- | --- |
| `format` | 1. Scarlett leaves a file with another number alone and keeps the one it has |
| `times` | minutes for the main story, with extras, and everything; 0 for one that isn't known |
| `players` | how many players told IGDB a time |
| `steam`, `xbox`, `gog` | the game's IDs in those stores (Steam's app ID, the Microsoft Store's product ID, GOG's product ID) |
| `systems` | the systems it came out on that Scarlett knows emulated games by (`EmuPlatforms`' IDs), for a match by name |

A file with no games takes the times away again on every device.

## Rules

Both the job and Scarlett (`GameTimes.Of`) leave a game out when:

- fewer than 3 players told a time;
- the times don't rise from the story to everything (a sign of a game without an end, or of mixed-up answers).

The job also leaves out games without a single-player or co-op mode, which Scarlett can't see in the file.

## Which game (`GameTimesFile.Find`)

1. The player's own pick (Options → Game details → Look up details), whatever it finds: one pick puts both the
   description and the times right. "No match" has no times.
2. An emulated game: its exact name, on its own system.
3. Any other: the player's own copy's ID, Steam's, then Xbox's, then GOG's. Only then the Steam or Xbox game the page
   matched by its exact title, which can be a remake's.

A LaunchBox record picked for a PC game has no store's ID, so such a game has no times.

An ID or a name on a system that two games in the file share finds nothing, also when one of the two isn't worth showing.
The job counts every game IGDB has a time for before it leaves any out; a namesake without any time can't be seen. Apps, add-ons and hardware have no times.

## On the page

`gamepage.times` (Surfaces/GamePage/GamePageSurface.Times.cs) shows only the times that are known. Whole hours from 10,
halves below. The bars are one line cut at the times, filled by the player's hours; they compare hours, not progress, so
there is no percentage. No bars for a game not played, or with Time played and achievements off. A layout without the part
gets a chip, "About 115 h to beat": the time with extras, else the story's.

## Trying it without the file

In a Debug build, a file named `dev-catalogue` in LocalState with the path of a folder makes that folder stand in for the
catalogue: put a made-up `v1\time-to-beat.json` in it.
