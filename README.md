# BBC iPlayer Live TV for Jellyfin

A Jellyfin plugin that adds the BBC's live TV channels to **Live TV**, with the programme guide from iPlayer. No tuner, M3U or XMLTV setup is needed: the plugin is a Live TV service of its own.

Channels: BBC One, BBC Two, BBC Three, BBC Four, BBC News, BBC Parliament, CBBC, CBeebies, BBC Scotland, BBC ALBA and S4C. Optionally, BBC One Scotland, Wales and Northern Ireland and BBC Two Wales and Northern Ireland.

> **UK only.** The BBC only streams live TV to UK IP addresses, and it's the Jellyfin *server* that fetches the streams, so the server needs a UK connection. You should also hold a TV Licence to watch live TV.

## How it works

The approach follows the live TV part of [iPlayarr](https://github.com/Nikorag/iplayarr) (GPL-3.0):

- **Streams**: each channel's HLS playlists come from the BBC media selector (`open.live.bbc.co.uk/mediaselector/6/.../mediaset/iptv-all/vpid/<vpid>/format/json`). The plugin takes the first CDN that answers and picks the best variant (or the best under the bitrate you set), then hands it to Jellyfin, which remuxes or transcodes it for the client.
- **Guide**: each channel's schedule comes from iPlayer's `ibl.api.bbc.co.uk/ibl/v1/channels/<id>/schedule/<date>`, with titles, episode titles, synopses, categories and images.

## Install

### From the plugin repository (recommended)

1. In Jellyfin, go to **Dashboard > Plugins > Repositories** (or **Catalog > Settings** on newer versions) and add:
   `https://raw.githubusercontent.com/tescophil/jellyfin-plugin-bbc-livetv/main/manifest.json`
2. Find **BBC iPlayer Live TV** in the catalogue (category Live TV) and install it.
3. Restart Jellyfin.
4. Run **Dashboard > Scheduled Tasks > Refresh Guide**. The channels then appear in **Live TV**.

Jellyfin picks the right build for its version: builds whose third version number is even (e.g. 1.1.0.0) are for 10.11.x, odd ones (e.g. 1.1.1.0) are for 12.x.

### By hand

Unzip the build for your Jellyfin version from `dist/` into a new folder in Jellyfin's `plugins` folder (e.g. `/var/lib/jellyfin/plugins/BBC iPlayer Live TV/`, or `/config/plugins/...` in Docker), restart Jellyfin and run **Refresh Guide**.

## Settings

Dashboard > Plugins > BBC iPlayer Live TV:

- Turn channels on or off.
- Add the nations' own BBC One and BBC Two.
- Set how many hours of guide data to load (default 28).
- Cap the stream quality.
- Turn programme images in the guide on or off.

Run **Refresh Guide** after changing channels.

**Guide hours** sets how far ahead the guide goes: 28 hours by default. Set it to 0 to follow Jellyfin's own **Dashboard > Live TV > Guide data days** instead. Jellyfin's setting still applies as an upper limit, and iPlayer publishes about a week ahead.

## Build

```sh
dotnet build -c Release                         # Jellyfin 10.11.x (net9.0)
dotnet build -c Release -p:JellyfinVersion=12   # Jellyfin 12.x (net10.0)
dotnet test
```

## Limitations

- Recording BBC channels with Jellyfin's DVR isn't supported. Most programmes are on iPlayer afterwards.
- The regional channels' ids are less well tested than the national ones.

## Releasing

```sh
python3 release.py 1.2.0.0 "What changed"   # builds both zips into dist/ and updates manifest.json
```

## Licence

GPL-3.0, as Jellyfin and iPlayarr are. Not affiliated with the BBC.

Channel logos are loaded from [tv-logo/tv-logos](https://github.com/tv-logo/tv-logos) and remain the trademarks of their owners.
