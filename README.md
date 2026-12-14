# BBC iPlayer Live TV for Jellyfin

A Jellyfin plugin that adds the BBC's live TV channels to **Live TV**, with the programme guide from iPlayer. The plugin adds an M3U tuner and an XMLTV guide to Jellyfin's Live TV settings for you, so the BBC channels are ordinary tuner channels: Jellyfin's DVR can record them, one-off or as a series.

Channels: BBC One, BBC Two, BBC Three, BBC Four, BBC News, BBC Parliament, CBBC, CBeebies, BBC Scotland, BBC ALBA and S4C. Optionally, BBC One Scotland, Wales and Northern Ireland and BBC Two Wales and Northern Ireland.

> **UK only.** The BBC only streams live TV to UK IP addresses, and it's the Jellyfin *server* that fetches the streams, so the server needs a UK connection. You should also hold a TV Licence to watch live TV.

## How it works

The approach follows the live TV part of [iPlayarr](https://github.com/Nikorag/iplayarr) (GPL-3.0). The plugin serves three things from Jellyfin itself, protected by a key it makes on first start:

- `/BbcLiveTv/playlist.m3u`: the channels, for Jellyfin's M3U tuner.
- `/BbcLiveTv/guide.xml`: the programme guide in XMLTV, read from iPlayer's `ibl.api.bbc.co.uk/ibl/v1/channels/<id>/schedule/<date>`, with titles, episode titles, synopses, categories, images, series and episode numbers where iPlayer gives them, and repeat flags.
- `/BbcLiveTv/stream/<channel>.m3u8`: a channel's stream. The plugin asks the BBC media selector (`open.live.bbc.co.uk/mediaselector/6/.../mediaset/iptv-all/vpid/<vpid>/format/json`) for the channel's HLS streams, takes the first CDN that answers, picks the best variant (or the best under the quality cap) and hands Jellyfin a playlist pointing straight at the BBC.

On start-up the plugin adds a tuner called **BBC iPlayer (plugin)** and its XMLTV guide under **Dashboard > Live TV**, and keeps their URLs up to date. Saving the plugin's settings refreshes the guide. If you remove them, they come back on the next restart. The plugin's settings page shows both URLs if you ever want to add them by hand.

## Install

### From the plugin repository (recommended)

1. In Jellyfin, go to **Dashboard > Plugins > Repositories** (or **Catalog > Settings** on newer versions) and add:
   `https://raw.githubusercontent.com/tescophil/jellyfin-plugin-bbc-livetv/main/manifest.json`
2. Find **BBC iPlayer Live TV** in the catalogue (category Live TV) and install it.
3. Restart Jellyfin.
4. The plugin adds its tuner and guide and refreshes the guide. The channels then appear in **Live TV**.

Jellyfin picks the right build for its version: builds whose third version number is even (e.g. 1.1.0.0) are for 10.11.x, odd ones (e.g. 1.1.1.0) are for 12.x.

### By hand

Unzip the build for your Jellyfin version from `dist/` into a new folder in Jellyfin's `plugins` folder (e.g. `/var/lib/jellyfin/plugins/BBC iPlayer Live TV/`, or `/config/plugins/...` in Docker), restart Jellyfin and run **Refresh Guide**.

## Status page

**BBC iPlayer Live TV** appears in the dashboard's menu, under Plugins. It has three tabs, refreshing every few seconds:

- **Status**: counts of people watching, recordings in progress, scheduled recordings and channels; a *Streaming now* table (channel, watching/recording, region, how long, CPU used by Jellyfin's ffmpeg for that channel, user, device and playback method with data rate) with a CPU bar for the BBC streams against the rest of the machine; *Coming up* (scheduled recordings, series or one-off); and a card per channel with when it was last streamed and how many times.
- **Channels**: counts by status, the last guide refresh (with a **Refresh Guide** button), and the channel list, where you can turn channels on and off and see each one's last problem.
- **Log**: what the plugin has done since Jellyfin started (setup, guide refreshes, streams opened, warnings and errors), filterable by kind.

CPU figures read `/proc`, so they show on Linux (including Docker) only. Stream counts are kept in `stream-stats.json` in the plugin's data folder.

## Settings

Open **Settings** from the status page:

- Turn channels on or off.
- Add the nations' own BBC One and BBC Two.
- Show or hide channel numbers (hidden by default).
- Set how many hours of guide data to load (default 28).
- Cap the stream quality.
- Turn programme images in the guide on or off.

**Guide hours** sets how far ahead the guide goes: 28 hours by default. Set it to 0 to follow Jellyfin's own **Dashboard > Live TV > Guide data days** instead. Jellyfin's setting still applies as an upper limit, and iPlayer publishes about a week ahead.

## Build

```sh
dotnet build -c Release                         # Jellyfin 10.11.x (net9.0)
dotnet build -c Release -p:JellyfinVersion=12   # Jellyfin 12.x (net10.0)
dotnet test
```

## Limitations

- The regional channels' ids are less well tested than the national ones.

## Releasing

```sh
python3 release.py 1.2.0.0 "What changed"   # builds both zips into dist/ and updates manifest.json
```

## Licence

GPL-3.0, as Jellyfin and iPlayarr are. Not affiliated with the BBC.

The channel logos in `images/channels` are from [tv-logo/tv-logos](https://github.com/tv-logo/tv-logos) (CC BY-SA), padded onto a 16:9 canvas with the logo inside the centre square (channel cards crop to a square, the guide shows the whole image). They remain the trademarks of their owners.
