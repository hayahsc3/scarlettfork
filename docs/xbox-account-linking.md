# Xbox account linking

Scarlett signs in to Xbox the way community tools do, not through an integration approved by Microsoft. It reads the
player's Xbox friends, Xbox achievements and Xbox messages. The only thing it writes to Xbox Live is a message the
player writes to a friend, sent when they press send; it never marks messages read or changes anything else. Microsoft
can stop this working at any time. Xbox games themselves still use the Xbox app's account.

## Why not the official route

Microsoft's route for third-party apps is Xbox services through Partner Center and the GDK. That gives a title access to
its own data: the standard Xbox social graph and achievements are title-scoped, so it would not show friends' presence
in other games or the achievements of other games, which is what a launcher needs.
[Xbox social services](https://learn.microsoft.com/en-us/gaming/gdk/docs/services/community/live-social-overview?view=gdk-2610)

## How it works

1. **App registration.** Scarlett has its own app registration in Microsoft Entra: personal Microsoft accounts only,
   with "Allow public client flows" turned on, no redirect URI and no client secret. Its Application (client) ID is
   `XboxFriends.ClientId` in `Scarlett/Services/Library/XboxFriends.cs`. Client IDs aren't secret. While it is empty,
   Xbox sign-in shows as "Coming soon".
2. **Sign-in.** Device code flow with the scope `XboxLive.signin offline_access`: Scarlett shows a code to enter at
   microsoft.com/link, so it works with a controller. The refresh token is kept in Scarlett's secret store.
3. **Xbox Live tokens.** The Microsoft account token is exchanged at `user.auth.xboxlive.com` for an Xbox Live user
   token (`RpsTicket` `d=<token>`), then at `xsts.auth.xboxlive.com` for an XSTS token for `http://xboxlive.com`. The
   XSTS claims give the gamertag and XUID.
4. **Friends.** `peoplehub.xboxlive.com`, with presence, on the Friends page.
5. **Achievements.** A game's package family name is matched to its Xbox title through `titlehub.xboxlive.com`, and its
   achievements are read from `achievements.xboxlive.com`. Unlocks go into the same record as Steam's and Epic's, under
   the account `xbox:<XUID>`. While an Xbox game runs it is checked every minute. Xbox Game Bar shows its own unlock
   notification, so Scarlett's pop-up only shows for Xbox games when Achievement pop-ups is set to Always.
6. **Messages.** `xblmessaging.xboxlive.com`, contract version 1, with the same XSTS token (`XboxChat`):
   - `GET /network/Xbox/users/me/inbox/primary?maxItems=20`: the newest conversations. The Secondary folder (requests
     from people who aren't friends) isn't read, and only one-to-one conversations are shown.
   - `GET /network/Xbox/users/me/conversations/users/xuid(<XUID>)?maxItems=20`: a conversation's messages, newest first,
     with a `continuationToken` for the page before. Parts that aren't text show as a short note.
   - `POST https://msg.xboxlive.com/users/xuid(<own XUID>)/outbox`, contract version 3, with
     `{"header":{"recipients":[{"xuid":<friend's XUID>}]},"messageText":"…"}`: sends a message of at most 250 characters,
     only on the player's press (a quick reply, Send or Enter), and never again by itself. Microsoft documents this
     request, without naming a version, and with "a valid gold subscription" as a condition; whether that still holds
     isn't known.

   Messages posted to `xblmessaging.xboxlive.com` got a 200 and an id in December 2026 and never arrived; other projects
   with their own sign-in report the same, and one reports that the outbox delivers. Confirmed from Scarlett on 2026-12-23, on one device and one account.
   The outbox answers 200 with nothing in it, even when the friend has blocked the player, so a message counts as sent
   only once the conversation, read again, lists it; otherwise it shows as "Not confirmed". The log gets the status and
   the names of fields, never the text, a name or an id.

   The inbox is read every 30 seconds while Scarlett is in front, and not at all behind a game or another app, asleep
   or with the screen off (`ChatFeed`, `MessagePopupRule`). After a failure it is read less often, up to every five
   minutes. The first read after Scarlett starts is a baseline, so older messages aren't announced. "Unread" is
   Scarlett's own: a message from the friend newer than when the conversation was last opened in Scarlett, or Xbox's
   `isRead` before that. Messages stay in memory; `chat-opened.json` holds only when each conversation was last opened.

## Not verified yet

- That a message sent from Scarlett arrives, and why the ones in December 2026 didn't.
- Loading older messages with `continuationToken` as a query parameter.
- That a new app registration is still allowed to request `XboxLive.signin` and get an Xbox Live user token.
- The friends and achievements answers against the real service, and Game Bar's notification on the Ally.
