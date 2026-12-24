# Discord integration: research and design

Status: design agreed; the owner ruled on all seven questions on 2026-12-16 (see [Rulings](#rulings)). Phase 1 tiles are on
PR #300; no Discord application has been registered yet and nothing has been sent to Discord. Plans carry no version or
date targets.

## Rulings

Made by the owner on 2026-12-16:

- **Discord application and voice scopes: yes.** The owner registers a Discord application for Scarlett on their own
  Developer Portal account and asks Discord for the RPC voice scopes (open question 1).
- **Blind toggles are fine for phase 1.** Mute and deafen send Discord's keybinds; the tiles say the state isn't known
  (open question 2).
- **Tiles first.** Phase 1 is tiles on the Command Center board; a Quick access tab comes later, once live voice exists
  (open question 5).
- **Rich Presence** has its application since 2026-12-23 (`RegisteredId` in `Scarlett/Services/DiscordPresence.cs`).
  Ruled the same day: it is off until the player turns it on, and Scarlett asks **once** whether to show their games.
- **Built in** (open question 7). Discord is part of Scarlett, not a plugin.
- **No bring-your-own-application set-up, ever** (open question 4). Voice must work for everyone through Scarlett's own
  application. The owner applies for the voice scopes. Until Discord approves them, the unapproved app's tester list
  (at most 50 named people) is for development only. If Discord refuses, Scarlett keeps the keybind tiles only.

- **Rich Presence for every game Scarlett launches** (open question 3), skipping games Discord detects itself, using
  Discord's list of detectable games where it can be read without an account (it can: see
  [Rich Presence design](#rich-presence-design)); without the list, every game is reported.
- **Social SDK next** (open question 6; ruled 2026-12-23, in place of "later"): its voice calls are tried right after
  Rich Presence, in a test program outside this repository.

Users asked for Discord in Scarlett (JuJoAr and riiivvaaas on the Scarlett Discord, 8–14 December: #suggestions
"Discord Integration", #general, #get-help): a Discord tab, or Discord in Quick access, with voice and calls. This page
says what Discord allows, what each route would give players, and proposes a first step.

## The short answer

- **Voice controls with live state** (who is talking, muted or not, leave) exist officially only through Discord's
  local RPC, and its voice scopes are "only available to approved partners". Without approval an app works for at most
  50 named testers. Scarlett would have to ask Discord, and Discord now steers new projects to the Social SDK instead.
- **The Social SDK** gives friends, presence, invites, direct messages and voice, but its voice is only in lobbies a
  game creates. It cannot join a server's voice channel or a DM call, which is what users asked for.
- **Reading and sending ordinary DMs or server chat** has no official route for an app like Scarlett. Tools that do it
  use the player's account token (self-bots) or modify the Discord client. Both break Discord's terms and can get the
  player's account closed. Scarlett should not do either.
- **What works today without anyone's approval:** the Discord desktop app itself (brought to the front, or its own
  overlay), Discord's global keybinds for mute and deafen, Windows' own microphone mute (already a Quick access tile),
  and Rich Presence ("Playing …") over the local pipe without signing in.

Recommended phase 1: Discord tiles on the Command Center board that use only those, plus Rich Presence for games
Discord cannot name, while the owner asks Discord for the voice scopes. Details in [Phases](#phases).

## Official routes

### Local RPC (the Discord desktop app's pipe)

The Discord desktop app listens on a named pipe, `\\?\pipe\discord-ipc-0` (up to `-9`). An app connects, sends a
handshake with its application's client ID, and gets `READY`. The old websocket on ports 6463–6472 is deprecated and
only for "old participants of private beta". [RPC docs](https://docs.discord.com/developers/topics/rpc)

What it can do, once the app is authorised:

| Command or event | What it gives | Scope |
| --- | --- | --- |
| `GET_SELECTED_VOICE_CHANNEL` | The voice channel or call the player is in, with members | `rpc` / `rpc.voice.read` |
| `SUBSCRIBE` `VOICE_STATE_*`, `SPEAKING_START/STOP` | Who joins, leaves, talks | `rpc.voice.read` |
| `GET_VOICE_SETTINGS`, `VOICE_SETTINGS_UPDATE` | Self-mute, self-deafen, devices | `rpc.voice.read` |
| `SET_VOICE_SETTINGS` | Mute, deafen, devices, volume | `rpc.voice.write` |
| `SET_USER_VOICE_SETTINGS` | One person's volume or local mute | `rpc.voice.write` |
| `SELECT_VOICE_CHANNEL` (null) | Leave the call or channel; or join one by ID | `rpc` |
| `NOTIFICATION_CREATE` | Notifications Discord pushes to the player (DMs, mentions, calls) | `rpc.notifications.read` |
| `SET_ACTIVITY` | Rich Presence | none when used without signing in (see below) |

The page does not map commands to scopes; the mapping above is read from the scope descriptions.

Authorisation: `AUTHORIZE` makes the Discord app show a prompt to the player; the code it returns is exchanged for a
token at `discord.com/api/oauth2/token` (with the app's client secret), and the token is sent with `AUTHENTICATE`.

**The catch.** The OAuth2 scope table marks `rpc`, `rpc.voice.read`, `rpc.voice.write`, `rpc.notifications.read` and
`rpc.activities.write` as "only available to approved partners". The RPC page says unapproved apps work only for
people on the app's tester list, at most 50, and that approval lifts the limit. There is no public form; the scope
page says to "speak to your Discord account representative". The same page recommends the Social SDK for new projects,
so approval for a new RPC app is uncertain. [OAuth2 scopes](https://docs.discord.com/developers/topics/oauth2#shared-resources-oauth2-scopes)

Who has it: Elgato's official Stream Deck Discord plugin has mute and deafen through this route, with the Discord
authorise prompt, which means Discord approved it. Before that plugin existed, the community Stream Deck plugin made every
user create their own Discord application and paste its client ID and secret, because the owner of an application is
always one of its testers. That works and is within the rules as far as the docs go, but asks too much of a player on a
handheld. [Elgato plugin](https://apps.elgato.com/plugins/com.elgato.discord),
[community plugin (archived)](https://github.com/fredemmott/StreamDeck-Discord)

### Rich Presence

Discord's docs describe Rich Presence **without signing in**: with the Discord desktop app running, an app sends
`SET_ACTIVITY` over the pipe under its own application ID, with no `AUTHORIZE` and no approval. Many small tools and
emulators do this. The top line reads "Playing <application name>"; the Social SDK docs say the name can
be overridden per activity, so it could read "Playing Super Metroid" with Scarlett as the small picture (unverified).
[Setting Rich Presence](https://docs.discord.com/developers/discord-social-sdk/development-guides/setting-rich-presence)

What Scarlett would add: Discord already detects most PC games by their process and shows "Playing <game>" on its own.
It cannot name emulated games (it shows the emulator) or many manually added ones. Scarlett knows those names. Sending
presence for a game Discord already detects risks showing it twice; the owner's ruling skips those (below).

**Discord's list of detectable games.** Discord doesn't document it, but it can be read without an account: arRPC
downloads it from `https://discord.com/api/v9/applications/detectable`. Checked 2026-12-16 with one plain request
(no account, nothing of the player sent): HTTP 200, `cache-control: public, max-age=3600`, an `ETag` and
`Last-Modified`, 13.5 MB of JSON (about 1.7 MB as Discord stores it compressed). It held 25,764 entries, each with
`id`, `name`, `aliases` and `executables`, but only 10,471 entries had executables: 11,188 Windows executable names
(`os: win32`), written as a file name (`hollow_knight.exe`) or a path ending (`x64/cyberpunk2077.exe`). Emulators are
in it as themselves (`retroarch.exe` is RetroArch), so an emulated game shows as its emulator, not as the game.
Discord's docs say detection and Rich Presence are "independent systems", and that Discord detects a game once it has
enough players and play time, so the list grows. Because it is undocumented it may change shape or go away without
notice; the design below then reports every game, as ruled.
[arRPC update_db.js](https://github.com/OpenAsar/arrpc/blob/main/update_db.js),
[Claim your game](https://docs.discord.com/developers/platform/claim-your-game)

**When both report the same game.** A user's presence is an array of activities, so nothing breaks. Discord doesn't
document which one the member list shows. Users report that the member list's "Playing" line shows one activity,
chosen among them, and that the profile's Activity tab shows the others, with only one plain detected game among
several Rich Presence ones. So the likely result is that the profile shows the game twice (detected, and "Scarlett"
with the game's name) while the member list shows one. Unverified; a test with the owner's account would settle it.
Using the game's own application ID to make the two merge would be posing as another developer's application; not
an option. [Gateway presence](https://docs.discord.com/developers/events/gateway-events#update-presence),
[Multiple Rich Presences (community)](https://support.discord.com/hc/en-us/community/posts/360052165293)

It needs a Discord application for Scarlett, registered by the owner in the Developer Portal (a client ID, no secret
in the app). Like the Xbox client ID, a Discord client ID isn't secret.

### Rich Presence design

As ruled and built, not yet tried with Discord. Everything runs on the player's device; Scarlett never signs in
to Discord for it.

1. **The list.** While Discord is installed and the setting is on, Scarlett fetches the detectable list at most once
   a week, with `If-None-Match` (the `ETag`), off the UI thread, and keeps only what it needs: each Windows executable
   name with its entry's ID and name (about 11,000 rows, a few hundred KB) in its local state. A fetch that fails, or
   a list whose shape it doesn't recognise, leaves the last good copy; with none, no game is skipped.
2. **The match**, when a game Scarlett launched is running: its program's path (lower case, `/` separators; Scarlett
   knows it from `PowerService.GameProcessIds` and `Game.RunsAs`) is detected when it ends with `/` + an executable
   name, or equals a name written `>name` (exact first part), as arRPC matches. Entries marked `is_launcher` don't
   count. Emulated games are never skipped: what Discord would detect there is the emulator, not the game.
3. **Detected:** Scarlett sends nothing; Discord shows the game itself.
4. **Not detected:** Scarlett connects to the pipe with its application ID (handshake only, no `AUTHORIZE`) and sends
   `SET_ACTIVITY` with the game's process ID (Discord drops an activity when that process ends) and:
   - `type` 0 (Playing), `details` the game's name, `state` where it comes from ("Steam", "Epic", "SNES · RetroArch",
     "Added by you"), `timestamps.start` when it started;
   - `status_display_type` 2, so the member list reads "Playing <game>" rather than "Playing Scarlett" (unverified
     over the pipe);
   - `assets.large_image` `scarlett` (the art asset uploaded with the application), `large_text` "Scarlett".
5. **Cleared** (`SET_ACTIVITY` with no activity) when the game is suspended by Quick Resume or closes, and sent again
   when it is resumed. Nothing is sent while Discord isn't running. When Discord starts during a game, Scarlett
   connects at the next change of window: nothing looks for it on a clock behind a game (Rest while playing).
6. **Setting:** Settings → In game → "Show what you play on Discord", **off until the player says yes** (ruled
   2026-12-23). Scarlett asks once, over Home, after a game was played with Discord installed; going back is a
   no, and once answered it isn't asked again. Before a yes nothing is sent, connected to or fetched. Discord's own "Share your activity" privacy setting still
   decides whether anyone sees it.
7. **Code shape:** pure rules (matching, the compact list, what to send for a game) linked into the tests, as
   `DiscordRules` is; the pipe and the fetch in a service beside `DiscordClient`. No new ShellPage code.

Unverified until built: `status_display_type` and the name over the pipe, Discord dropping the activity when the
game's process ends, and what a profile shows for an emulated game (RetroArch detected, plus Scarlett's activity).

### Discord Social SDK

The successor to the old Game SDK, for games. C++ (C++20), Unity and Unreal; Windows x64 and ARM64. Free, from the
Developer Portal. It talks to Discord's servers directly; the desktop app is only needed for sign-in hand-off and for
Rich Presence without sign-in. [Core features](https://docs.discord.com/developers/discord-social-sdk/core-concepts/core-features),
[Platform compatibility](https://docs.discord.com/developers/discord-social-sdk/core-concepts/platform-compatibility)

- **Sign-in** (account linking) through OAuth2: in the Discord app if it is running, else the browser.
- **Presence scope** (`openid sdk.social_layer_presence`): the player's Discord friends with online status and what
  they play, Rich Presence, game invites. No approval gate in the pages read.
- **Communication scope** (`openid sdk.social_layer`): adds direct messages, lobbies, lobby voice, linked channels.
  Rate-limited to 100 DMs and 100 lobby joins per 2 hours per application until Discord grants "Comms Access" after a
  review. To apply, the game must already have account linking, Rich Presence, game invites and a unified friends list.
  [Communication features](https://docs.discord.com/developers/discord-social-sdk/core-concepts/communication-features)
- **DMs:** one-to-one messages a player sends from the game appear in the friend's Discord with a controller icon, and
  messages may only be sent "in response to a user action". History is limited to 200 messages and 72 hours, and both
  players must have played the game. It is not a general DM inbox.
  [Sending direct messages](https://docs.discord.com/developers/discord-social-sdk/development-guides/sending-direct-messages)
- **Voice:** only "within lobbies" the game creates; "not available as a standalone service". It does not join a
  server's voice channels or DM calls. [Managing voice chat](https://docs.discord.com/developers/discord-social-sdk/development-guides/managing-voice-chat)

Whether a launcher may use it, and set presence for games it launches, is not in the docs I could read. The Social SDK
terms and the Developer Policy refused automated reading (HTTP 403), so they are **unread**; the owner should read
them before choosing this route. Scarlett is C#, so it would also need a thin native wrapper around the C++ library.

### Terms in brief

- Self-bots (running a user account through its token rather than OAuth2 and the bot API) are forbidden; Discord's
  support article says it detects them and that accounts can be closed.
  [Automated user accounts](https://support.discord.com/hc/articles/115002192352)
- The Terms of Service forbid "unauthorized software designed to modify the services", reverse engineering, and
  scraping by robots without written consent. Client mods (Vencord, BetterDiscord) and tools that inject into the web
  app fall under "modify". [Terms](https://discord.com/terms) (effective 15 December 2026)
- Using the API or SDK puts Scarlett under the Developer Terms and Developer Policy (unread, see above).

## What a Quick access panel could show and do

| Feature | Officially, how | Unofficially | Verdict |
| --- | --- | --- | --- |
| Voice: channel and who is talking | RPC `rpc.voice.read` (approved partners; ≤50 testers before) | User token | **Official with Discord's approval only** |
| Mute / deafen with the current state | RPC `rpc.voice.write` (approval) | User token | **Official with approval only** |
| Mute / deafen, blind toggle | Discord's own global keybinds, pressed by Scarlett | — | **Possible now** (state not known) |
| Mute the mic, any app | Windows microphone mute (Quick access's Microphone tile, already shipped) | — | **Possible now** (friends hear silence, Discord shows no mute icon) |
| Leave the call or channel | RPC `SELECT_VOICE_CHANNEL` null (`rpc`, approval); a "Disconnect" keybind may exist (unconfirmed) | User token | **Approval**, or keybind if it exists |
| Incoming call notification | RPC `rpc.notifications.read` (approval); Discord's own overlay; Windows toasts (Discord's are unreliable, see below) | User token | **Approval**, or Discord's overlay |
| Friends online, what they play | Social SDK presence scope (launcher eligibility unknown) | User token | **Possible officially if Discord accepts a launcher** |
| Read DMs | Social SDK: only messages within the game's context, 72 h | User token | **Not possible officially** as a general inbox |
| Send DMs to friends | Social SDK communication scope (rate-limited until Comms Access) | User token | **Officially limited**; appears in Discord with a game icon |
| Join a server voice channel or call from Scarlett itself | Only the Discord app or web app | User token + own voice client | **Not possible** for Scarlett's own code |

User-token routes are against the terms in every row; they are listed only so the table is complete. Recommend
against them in all cases, including in third-party plugins.

## Other options

### Discord's web app in a WebView2 panel

Scarlett already hosts WebView2 for Steam and Epic sign-in (`Controls/AccountSignIn.cs`, `Surfaces/Accounts/
SignInPanels*.cs`). A Quick access tab could hold `discord.com/app`.

- **Sign-in:** the web login page offers a QR code to scan with the Discord phone app, which suits a handheld. The
  session lives in Scarlett's WebView2 profile. Captcha prompts may appear (unverified in WebView2).
- **Voice:** WebView2 supports microphone capture and WebRTC once Scarlett grants the permission
  (`PermissionRequested`); Discord's web app supports voice in Chromium browsers. Voice stays up only while the
  WebView lives, so the panel would have to stay alive (hidden) during a call. It is a second Discord session: joining
  voice there moves the call away from the desktop app.
- **Performance:** a WebView2 instance costs a few hundred MB and keeps Discord's scripts running beside the game, which
  works against the 7 W target. Load only on first open; drop when no call is active.
- **Controller:** the web app has no controller navigation. Scarlett's desktop controls (pointer + on-screen keyboard)
  would drive it. Injecting CSS or scripts to make it controller-friendly would be modifying the service, which the
  terms forbid; reading its page to drive native tiles would be automating the account. Shown as-is, it is the official
  web app in a browser control, which the terms don't address either way.
- **Precedent:** Deckcord on the Steam Deck does this inside Steam's browser, but injects Vencord (a client mod) to get
  mute, deafen and disconnect into the Quick Access Menu. That injection is the part Scarlett should not copy.
  [Deckcord](https://github.com/marios8543/Deckcord)

Effort M. Gives full chat and voice without the desktop app, at a cost in memory, power and comfort.

### Driving the installed Discord app

- **Bring it to the front:** a player can add Discord to the library as an app today, and then it shows under Open
  now and Apps in Quick access. A dedicated tile could start it or switch to it in one press.
- **Its own overlay:** Discord rebuilt its overlay in 2025: widgets, an action bar with voice and video controls, and
  no longer injected into the game. It is toggled by a keybind (Toggle Overlay). Whether it shows over games in Xbox
  full screen mode, and whether it can be used with a controller, is unknown.
  [Discord blog, March 2025](https://discord.com/blog/player-release-q12025)
- **Global keybinds:** in Discord → Settings → Keybinds a player can set global keys for Toggle Mute, Toggle Deafen,
  Toggle Overlay and (reportedly) Disconnect from Voice Channel. Scarlett could press them with `SendInput`, as its
  desktop controls already do. Unverified: that Discord's keybind hook accepts injected keys, and that it works while a
  full-screen game has the focus. Toggles are blind: Scarlett can't read whether Discord is muted.
  [Keybinds](https://support.discord.com/hc/en-us/articles/225977308)
- **Notifications:** Scarlett could read Windows notifications (`UserNotificationListener`, a capability the player
  grants) and show Discord's as Scarlett toasts. Community reports say Discord's Windows toasts vanish within seconds
  and often never reach the notification centre, and calls may only ring. Too unreliable to promise; a spike at most.

### What others do

- **Discord's own overlay** is the closest thing to what users asked for, on any PC.
- **Xbox consoles** have official Discord voice (join channels, transfer calls to the console) through a Microsoft–
  Discord partnership. Not available to third parties. [Discord blog](https://discord.com/blog/see-whats-happening-on-discord-directly-from-your-xbox)
- **Xbox Game Bar** has no Discord widget that I could find; its Xbox Social widget is Xbox's own.
- **Steam overlay / Steam Deck:** no Discord integration. Deck players use Discord in desktop mode, Vesktop (a
  third-party client) or Deckcord (web app + Vencord). Those are client mods.
- **Playnite:** community add-ons set Rich Presence over the pipe with their own application ID (details unverified).
- **Stream Deck, SteelSeries, Logitech and similar:** mute/deafen through approved RPC access.
- **Armoury Crate, Legion Space:** no Discord features found.
- **arRPC** is an open reimplementation of Discord's RPC server for Discord's web app and third-party clients; not
  relevant to talking to the real Discord app.

## Scarlett's existing pieces

On origin/main (472ea0b4):

- **Quick access** is the game menu shown as a card in its own window beside the game (`GameMenuSurface.QuickMenu.cs`),
  with tabs Game, Achievements, Performance (Command Center board), Controller, System and plugin tabs
  (`MenuTab.Plugin`). The Command Center board (`CommandCenterBoard`, `GameMenuSurface.CommandCenter.cs`) takes Normal
  and Wide tiles that the player adds and arranges; Microphone, Keyboard and Record were added that way
  (`GameMenuSurface.ActionTiles.cs`). Discord tiles fit the same pattern.
- **Microphone tile** mutes the default Windows recording device (`CommandCenterBridge.MicrophoneMuted`), which already
  silences the player in Discord.
- **Friends** shows Steam, Epic and Xbox friends in one list (`FriendsViewModel`, `XboxFriends`, `EpicFriends`,
  `SteamCommunity`). Xbox chat was built on branch `xbox-chat` but is not in main (sends returned 200 but were not
  delivered). A Discord source would be one more service in this list.
- **Plugins** run sandboxed JavaScript with Quick access tabs drawn as rows (heading, text, value, toggle, choice,
  slider, button), `fetch` over https to declared domains only, never localhost, and by decision "no accounts and no
  tokens" (`docs/plugins.md`). A plugin cannot open Discord's pipe or hold a Discord token, so Discord would be built
  in. A later host API (say `discord.voice` events) could let plugins draw their own Discord tab without the token.
- **WebView2** is used for Steam and Epic sign-in and hidden Steam token renewal; nothing hosts a long-lived page in
  Quick access yet.

## Options ranked

| # | Option | Effort | Players get | Risks | Terms |
| --- | --- | --- | --- | --- | --- |
| 1 | Discord tiles: open/switch to Discord, toggle Discord's overlay, mute/deafen through keybinds; existing Microphone tile | S | One-press Discord and mute over a game | Blind toggles; keybind set-up in Discord; injected keys unverified | Clean |
| 2 | Rich Presence for games Discord can't name (emulated, manual) | S | Friends see the real game | Double "Playing" if mis-scoped; needs a Scarlett Discord app | Clean (documented, no sign-in) |
| 3 | RPC voice card: channel, who's talking, mute/deafen state, leave, call alerts | M | What users asked for, live | Needs Discord's approval; may be refused; one app controls voice at a time | Clean once approved |
| 4 | Discord friends (and later DMs) in Friends through the Social SDK | L | Discord friends beside Steam/Epic/Xbox; DM a friend | Launcher eligibility unknown; native wrapper; DMs limited and reviewed | Clean if Discord accepts |
| 5 | Discord web app in a WebView2 tab | M | Full chat and voice without the desktop app | Memory and power; mouse-style use; captcha; second session | Grey but defensible if shown unmodified |
| 6 | Bring-your-own Discord application for RPC voice (**ruled out**) | S on top of 3 | Option 3 without approval, for players who set it up | Hard set-up (client ID and secret per player) | Within the docs |
| ✗ | User token / self-bot, client mods, script injection | — | — | Player accounts can be closed | **Against the terms** |

## Phases

**Phase 1: no approval needed.**

- Discord tiles under their own heading on the Command Center board (PR #300): **Discord** (brings Discord up,
  starting it if needed), **Discord mute**, **Discord deafen** and **Discord overlay** (press F18, F19 and F20, which
  the player binds once to Discord's Toggle Mute, Toggle Deafen and Toggle Overlay; Settings → In game → Discord keys
  says how). Scarlett doesn't read Discord's own keybinds: they are kept next to the account token. The key tiles say
  the state isn't shown.
- **Rich Presence** for every game Scarlett launches that Discord doesn't detect itself
  ([design](#rich-presence-design)), once the owner has registered the application.
- The owner registers the application and asks Discord for `rpc.voice.read` and `rpc.voice.write`, with `rpc` (to
  leave a call) and `rpc.notifications.read` as optional. Until approval, the tester list is for development only.

**Phase 2: voice card, if Discord approves.** A Discord tab in Quick access (or a Wide tile): channel or call name,
members with a speaking ring, mute/deafen showing their real state, per-person volume, Leave; an incoming-call toast
over the game with "Open Discord". One sign-in through Discord's own prompt, token in Scarlett's secret store. The
phase-1 keybind tiles then read and show state.

If Discord refuses, nothing more is built: the keybind tiles stay.

**Later: social.** The Social SDK is looked at again once Discord has answered the voice-scope request: Discord
friends in Friends with what they play, invites, and later DMs to friends (communication scope, after Comms
Access), if Discord confirms a launcher may use it.

**Optional, experimental: Discord web tab** (option 5), only if players want chat without the desktop app and the
owner accepts the cost.

## Open questions

1. *(Ruled: yes.)* Should Scarlett have a Discord application (owner's Developer Portal account), and should the owner ask Discord for
   the RPC voice scopes? Everything past keybinds depends on it.
2. *(Ruled: yes, blind toggles.)* Are blind mute/deafen toggles acceptable for phase 1, or should voice wait for real state?
3. *(Ruled: every game Scarlett launches, skipping those Discord detects, by Discord's list where readable.)* Rich Presence: emulated and manual games only (proposed), every game, or off by default?
4. *(Ruled: no own-application set-up; keybind tiles only if refused.)* If Discord refuses the voice scopes: offer the bring-your-own-application set-up as an advanced option, fall back to
   keybinds only, or try the web tab?
5. *(Ruled: tiles first, a tab once live voice exists.)* A Discord tab in Quick access, or tiles on the Command Center board only?
6. *(Ruled: later, after the voice-scope answer.)* Is the Social SDK worth applying for (Discord friends in Friends), given its terms are unread here and its voice
   can't reach normal calls?
7. *(Ruled: built in.)* Discord built in, with a narrow plugin API later; or wait and do it as a first-party plugin once plugins can get
   host-held capabilities?

## Unverified (device or account checks, none done)

- Discord's global keybinds react to keys Scarlett injects, while a full-screen game has the focus, in Xbox full screen
  mode.
- Discord's 2025 overlay appears over games in Xbox full screen mode and can be used with a controller.
- The Rich Presence name override shows "Playing <game>" rather than "Playing Scarlett" over the pipe.
- Discord's web login, captcha and voice inside WebView2.
- The Social SDK terms and the Developer Policy (both refused automated reading).

## Sources

- [RPC](https://docs.discord.com/developers/topics/rpc) and [OAuth2 scopes](https://docs.discord.com/developers/topics/oauth2)
- Social SDK: [core features](https://docs.discord.com/developers/discord-social-sdk/core-concepts/core-features),
  [communication features](https://docs.discord.com/developers/discord-social-sdk/core-concepts/communication-features),
  [integration overview](https://docs.discord.com/developers/discord-social-sdk/core-concepts/integration-overview),
  [account linking](https://docs.discord.com/developers/discord-social-sdk/development-guides/account-linking-with-discord),
  [direct messages](https://docs.discord.com/developers/discord-social-sdk/development-guides/sending-direct-messages),
  [voice](https://docs.discord.com/developers/discord-social-sdk/development-guides/managing-voice-chat),
  [Rich Presence](https://docs.discord.com/developers/discord-social-sdk/development-guides/setting-rich-presence),
  [platforms](https://docs.discord.com/developers/discord-social-sdk/core-concepts/platform-compatibility),
  [product page](https://discord.com/developers/social-sdk)
- [Terms of Service](https://discord.com/terms), [self-bots](https://support.discord.com/hc/articles/115002192352),
  [keybinds](https://support.discord.com/hc/en-us/articles/225977308)
- [Overlay rebuild (2025)](https://discord.com/blog/player-release-q12025),
  [Discord on Xbox](https://discord.com/blog/see-whats-happening-on-discord-directly-from-your-xbox)
- [Elgato Discord plugin](https://apps.elgato.com/plugins/com.elgato.discord),
  [StreamDeck-Discord](https://github.com/fredemmott/StreamDeck-Discord), [Deckcord](https://github.com/marios8543/Deckcord),
  [arRPC](https://github.com/OpenAsar/arrpc), [Vesktop](https://github.com/Vencord/Vesktop)
