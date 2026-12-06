# Apollo Music

A Dalamud plugin that plays the Twitch stream of whoever is DJing at Apollo in a window in game, with the stream's
Twitch chat beside it. Anyone can install it: no Apollo login is needed to watch, listen or chat.

Open it with `/apollomusic` (`/apollomusic settings` for Settings, `/apollomusic stop` to stop the music).

## What it does

| Who | What |
| --- | --- |
| Everyone | **Listen** plays the DJ's stream: picture and sound, or sound only. Volume, mute and quality (audio only, 360p, 480p, 720p, source) are on the Listen tab. If the DJ goes offline or the stream drops, it keeps trying again every 30 seconds while it is on. The music keeps going with the window closed unless that is switched off in Settings. Optionally starts by itself whenever a DJ is on. |
| Everyone | **Chat**: the DJ's Twitch chat, live, beside the stream. Reading needs nothing. To type, sign in to Twitch under Settings: it shows a short code to confirm on twitch.tv, and messages go out as that person's own Twitch account, exactly as if typed on twitch.tv. The plugin never sees a Twitch password. |
| Owners and co-owners | **DJ booth** (Settings, after signing in with their apolloncc.org email and password): paste the DJ's Twitch link (or just the channel name) and press *Put this DJ on*. Every copy of the plugin switches to that DJ within about 15 seconds, and anyone already listening follows. *Take the DJ off* clears it. Same permission as the web app: owners, co-owners and the administrator, and only the administrator in maintenance mode. |

## Viewer count

The plugin plays the stream the way Twitch's own embedded player and other external players (Streamlink, VLC) do:
it asks Twitch for a playback token and plays Twitch's own video playlist, adverts included. Each person playing it
is one real viewer pulling the stream from Twitch. Whether Twitch counts a given player in the number it shows is
Twitch's decision and isn't documented; external players like this one have generally been counted. The plugin does
nothing to inflate the number: no extra connections, nothing while it isn't playing.

## Setting it up

Two one-time steps before it fully works:

### 1. Let the web app's database hold the DJ (needed for everything)

The DJ is one document, `night/music`, in the web app's Firestore: anyone can read it, owners and co-owners write
it. In `firestore.rules` of `lithkast/Apollo-web-app`, inside `match /night/{docId}`:

- add `|| docId == 'music'` to the `allow read` conditions, and
- add this to the `allow write` conditions:

```
                   // Apollo Music: the DJ's Twitch channel and the Twitch app chat signs in through
                   || (docId == 'music' && (isOwner() || (!maintenance() && ownerRole()))
                       && request.resource.data.keys().hasOnly(['channel', 'twitchClientId', 'by', 'at'])
                       && request.resource.data.channel is string
                       && request.resource.data.channel.size() <= 25
                       && request.resource.data.get('twitchClientId', '') is string
                       && request.resource.data.get('twitchClientId', '').size() <= 64
                       && request.resource.data.get('by', '') is string
                       && request.resource.data.get('by', '').size() <= 80
                       && (request.resource.data.get('at', null) == null || request.resource.data.at is number))
```

Then deploy the rules (`firebase deploy --only firestore:rules`). Until then the plugin says
"The Apollo web app doesn't have Apollo Music's update yet".

### 2. Register a Twitch app for chat sign-in (needed for typing in chat only)

1. Go to <https://dev.twitch.tv/console/apps>, sign in, and *Register Your Application*.
2. Name: anything (for example *Apollo Music*). OAuth Redirect URLs: `http://localhost`. Category: *Chat Bot* or
   *Application Integration*. **Client Type: Public.**
3. Copy the **Client ID** (there is no secret to copy for a public app, and none is needed).
4. In game, an owner or co-owner pastes it into *Twitch app for chat sign-in* in the DJ booth and saves.

Everyone's plugin picks it up from the web app, so there is nothing to rebuild.

## How it works

- `Twitch/TwitchStream.cs`: finds a live stream's qualities (playback token, then the HLS playlist).
- `Services/StreamPlayer.cs`: plays it with VLC (LibVLCSharp, VLC 3.0 shipped inside the plugin). Sound goes to the
  PC's speakers; video frames come back through `Services/VideoFrames.cs`.
- `Windows/VideoTexture.cs`: copies each frame onto a Direct3D 11 texture on the game's device for the window.
- `Twitch/TwitchChat.cs`: Twitch chat (IRC over a web socket), anonymous to read, signed in to send.
- `Twitch/TwitchAuth.cs`: Twitch's device code sign-in, and keeping the token fresh.
- `Services/MusicState.cs`: reads `night/music` (every 15 seconds while it matters, every 90 otherwise), the
  Apollo sign-in for owners, and keeps the player and chat on the DJ's channel.
- The web app client (`FirebaseClient.cs`, `Doc.cs`) and the Apollo look (`Theme.cs`) are ApolloNCC's, shared.

Saved settings: volume, quality and the switches, plus each sign-in's tokens (never a password).
