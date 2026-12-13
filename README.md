# BBC iPlayer Live TV for Jellyfin

A Jellyfin plugin that adds the BBC's live TV channels to **Live TV**, with the programme guide from iPlayer. No tuner, M3U or XMLTV setup is needed: the plugin is a Live TV service of its own.

Channels: BBC One, BBC Two, BBC Three, BBC Four, BBC News, BBC Parliament, CBBC, CBeebies, BBC Scotland, BBC ALBA and S4C. Optionally, BBC One Scotland, Wales and Northern Ireland and BBC Two Wales and Northern Ireland.

> **UK only.** The BBC only streams live TV to UK IP addresses, and it's the Jellyfin *server* that fetches the streams, so the server needs a UK connection. You should also hold a TV Licence to watch live TV.

## How it works

The approach follows the live TV part of [iPlayarr](https://github.com/Nikorag/iplayarr) (GPL-3.0):

- **Streams**: each channel's HLS playlists come from the BBC media selector (`open.live.bbc.co.uk/mediaselector/6/.../mediaset/iptv-all/vpid/<vpid>/format/json`). The plugin takes the first CDN that answers and picks the best variant (or the best under the bitrate you set), then hands it to Jellyfin, which remuxes or transcodes it for the client.
- **Guide**: each channel's schedule comes from iPlayer's `ibl.api.bbc.co.uk/ibl/v1/channels/<id>/schedule/<date>`, with titles, episode titles, synopses, categories and images.

## Install

Pick the zip that matches your Jellyfin version:

| Jellyfin | Zip |
| --- | --- |
| 10.11.x | `bbc-iplayer-livetv_1.0.0.0_jellyfin-10.11.zip` |
| 12.x | `bbc-iplayer-livetv_1.0.0.0_jellyfin-12.zip` |

1. Stop Jellyfin.
2. Unzip into a new folder in Jellyfin's `plugins` folder, e.g. `/var/lib/jellyfin/plugins/BBC iPlayer Live TV_1.0.0.0/` (Docker: `/config/plugins/...`).
3. Start Jellyfin. The plugin shows under **Dashboard > Plugins**.
4. Run **Dashboard > Scheduled Tasks > Refresh Guide**. The channels then appear in **Live TV**.

## Settings

Dashboard > Plugins > BBC iPlayer Live TV:

- Turn channels on or off.
- Add the nations' own BBC One and BBC Two.
- Cap the stream quality.
- Turn programme images in the guide on or off.

Run **Refresh Guide** after changing channels.

## Build

```sh
dotnet build -c Release                         # Jellyfin 10.11.x (net9.0)
dotnet build -c Release -p:JellyfinVersion=12   # Jellyfin 12.x (net10.0)
dotnet test
```

## Limitations

- Recording BBC channels with Jellyfin's DVR isn't supported. Most programmes are on iPlayer afterwards.
- No channel logos yet.
- The regional channels' ids are less well tested than the national ones.

## Licence

GPL-3.0, as Jellyfin and iPlayarr are. Not affiliated with the BBC.
