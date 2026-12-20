# ApolloNCC

A Dalamud plugin for FFXIV made specifically for the Apollo Night Club and Casino venue.
Staff only: you sign in with the same email and password you use on apolloncc.org.

## Installing

1. In game, type `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, paste this link, click the plus, and save:

   ```
   https://github.com/lithkast/ApolloNCC/releases/latest/download/repo.json
   ```

3. Type `/xlplugins`, search for **ApolloNCC** and install it. Updates arrive like any other plugin's.

Open it in game with `/apollo` (`/apollo settings` jumps to Settings).

## How it works

The plugin is a second front end to the Apollo web app (`lithkast/Apollo-web-app`). It signs
in to the site's Firebase project as the staff member and reads and writes the same rows the
site does, so the site's own database rules decide what each login may see and change.
Clocking in and out goes through the same code as Hermes' slash commands in Discord.

Nothing is stored by the plugin except the sign-in (a refresh token, never the password) and
two alert switches.

## What works today

| Tab | Who sees it | What it does |
| --- | --- | --- |
| HR | Every staff login | Clock in / out and PF clock in / out (party finder, shouts or both), with tonight's hours and pay worked out as the site does: shift pay, promotion pay, booking fees, reception bonus, bar buyout share. Your bookings with time left. Managers and assistant managers also see their department; owners and co-owners see everyone, can clock anyone in and out (shift, party finders and shouts), and get Hermes' "to review" list and the collab-night switch. **Pay** beside a name trades your target what that person is still owed tonight: the plugin asks for the trade and puts the gil in, you press Trade. Over 1,000,000 gil it asks again for each further trade. |
| Reception | Logins that can edit Reception on the site | Add a booking (patron can be filled from your target), see the total and the reception bonus, put yourself down as tonight's receptionist, send a staff member a "time's up" tell. Edit a booking (extend the hours, change guests, VIP or room) or remove it. |
| Security | Everyone (Blacklist); bouncers, their managers, owners (the rest) | Blacklist search, current bookings, patron warnings (logins that can edit the Blacklist on the site can also remove one), alerts when a blacklisted player is nearby. |
| Bar | Every staff login | The menu by section: pick a drink to see its picture, price, in-game item, description and preparation macro. "Say it" announces the drink in /say; "Make it" plays the preparation macro in chat. Bar managers and owners record a bar buyout (it quotes what to collect and how the bartenders split it) and can remove one. |
| Casino | Logins that can see Casino on the site | A dealer picks a shift and a game, goes on shift, and enters the game's profit once (a reminder comes every two hours). Each shift's gross profit and dealer list on the site are worked out from those lines, and the dealer's share shows here and in their HR total. The dealer manager and owners assign dealers, correct games and profits, and remove lines. |
| Raffle | Owners and co-owners | Starting pot, add tickets (from target or typed, with an optional Discord name and whether the gil was collected), close and reopen, Raffle Pick (Hermes draws and announces the winner; the plugin yells it), and the announcement macro. |
| Settings | Everyone | Sign in / out, Discord link code for Hermes, alert switches. Owners, co-owners and Front of House managers also get greeter mode: while they are on the clock and inside the venue, each new arrival gets one welcome tell with a message they can edit. |

Not built yet: shouts, the dealer / reception / host macro sets, VIP lookup.

## What the web app needs

Reading everything, bookings, the collab switch, the bar, the casino and the Discord link
work against the site as it is. These need the `plugin-updates` branch of the web
app deployed:

- the clock buttons (a `pluginClock` function)
- patron warnings and telling the rest of security about a banned player (`warnings` and
  `sightings` collections)
- tells reaching someone who is on an alt (`presence` collection)
- the raffle's starting pot, close / reopen and Raffle Pick (`night/raffle`, a `rafflePick`
  function, and Hermes' `/raffle...` commands)

Apollo Music's `night/music` rule is on that branch too.

Until then the plugin says so where it matters instead of failing silently.

## Phone remote

The Apollo Android app can control Apollo Music and Fit Swap through ApolloNCC, and owners can start a pay trade from it. Switch it on in **Settings > Phone
remote** (it is off until you do), and sign in to the app with the same staff login. The phone can press play, stop,
volume, mute, quality and the six outfit buttons, and nothing else: it can't type in chat or run a command. It needs the
`remoteCommands`, `remoteState` and `remoteArt` rules in the web app, and Apollo Music 1.1.0 and Fit Swap 1.1.0.

`Tests/RemoteLink.Tests/run.mjs` tests it against a local Firebase emulator.

## Alts

The sign-in is saved per game install, not per character, so every alt uses the same staff
login: clocking in on an alt clocks in the person. The plugin tells the web app which
character is logged in so Reception's tells reach the right one.

## Building

Needs the .NET 10 SDK and Dalamud's dev files (installed by XIVLauncher, or pointed to
with `DALAMUD_HOME`).

```bash
dotnet build -c Release
```

Every push builds on GitHub Actions (the `Build` workflow), as a check.

## Dance Loop

This repository also holds **Dance Loop** (`DanceLoop/`), a small plugin of its own with nothing
to do with the venue: `/danceloop` keeps doing the default `/dance` until you move, use another
emote, or type `/danceloop` again. It shows up in the plugin installer from the same repository
link as ApolloNCC.

## Apollo Music

This repository also holds **Apollo Music** (`ApolloMusic/`), a plugin for anyone, staff or not: `/apollomusic`
plays the Twitch stream of the DJ on at Apollo (picture and sound, or sound only) with the stream's Twitch chat
beside it. Watching and listening need no sign-in; typing in chat needs the listener's own Twitch sign-in. Owners and
co-owners sign in with their apolloncc.org login in its Settings to choose the DJ. It installs from the same
repository link. It needs one rule added to the web app and a Twitch app registered once: see
[ApolloMusic/README.md](ApolloMusic/README.md).

## Fit Swap

**Fit Swap** (`FitSwap/`) is another small plugin of its own: a Stream Deck style panel of six outfit
buttons that you keep at the side of the screen. Each button is either a saved **Glamourer design** or
one of your **Glamour Dresser plates**, with a picture you choose so you can tell them apart. Press a
button to change into that outfit; the last one you pressed lights up.

- `/fitswap` shows or hides the deck (it stays where you drag it; it can be locked in place).
- `/fitswap settings`, the cog on the deck, or right-clicking a key sets up the buttons: what each one
  wears, its name, and its picture (PNG, JPG, WebP and others; it is copied into the plugin's own folder,
  so the original can be moved or deleted).
- `/fitswap 1` to `/fitswap 6` change outfit from a macro.

Glamourer designs need Glamourer installed. Plates use the game's own `/glamourplate`, so they work
where the game allows plates (cities, inns and other sanctuaries); by default Glamourer's gear changes
are undone first so the plate isn't hidden under a design.

## Releasing an update

Raise `<Version>` in the plugin's `.csproj` (`ApolloNCC/ApolloNCC.csproj`, `DanceLoop/DanceLoop.csproj`,
`ApolloMusic/ApolloMusic.csproj` or `FitSwap/FitSwap.csproj`) and push. Then on GitHub: Actions > **Release** > Run workflow,
with a line about what changed. Every release carries every plugin; Dalamud offers an update
for a plugin only when its version went up.

## Layout

```
ApolloNCC/
  Plugin.cs            entry point, /apollo command, per-frame tick
  Configuration.cs     the saved sign-in and alert switches
  Api/                 Firebase sign-in, Firestore and functions client; the web app's rows
  Services/            state and polling, who sees what, venue time and pay sums, alerts, chat
  Windows/             main window, the site's colours, one file per tab
```

`Services/Venue.cs` and `Services/Access.cs` mirror logic in the web app
(`functions/clock.js`, `public/index.html`). When pay rules or roles change there, change
them here too.
