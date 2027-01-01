<p align="center"><img src="docs/logo.png" alt="BBC TV for Jellyfin" width="480"></p>

<p align="center"><a href="https://jellywatch.app/hub/bbc-live-tv"><img src="https://jellywatch.app/hub/bbc-live-tv/badge.svg" alt="Listed on JellyWatch Hub"></a></p>

# BBC TV for Jellyfin

A Jellyfin plugin that adds the BBC's live TV channels to **Live TV**, with the programme guide from iPlayer.

> **UK only.** The BBC only streams live TV to UK IP addresses, and it's the Jellyfin *server* that fetches the streams, so the server needs a UK connection. You should also hold a TV Licence to watch live TV.

## Features

- **The BBC's live channels in Jellyfin Live TV:** BBC One, BBC Two, BBC Three, BBC Four, BBC News, BBC Parliament, CBBC, CBeebies, BBC Scotland, BBC ALBA and S4C, plus BBC One Scotland, Wales and Northern Ireland and BBC Two Wales and Northern Ireland. All of them are on by default, and you can turn any of them off in the Channels tab.
- **The iPlayer programme guide** with titles, episode titles, synopses, categories, programme images, series and episode numbers, and repeat flags. It covers 28 hours by default, and you can change that. Films, sport, news and children's programmes are marked so that they show in the matching sections of Jellyfin's Live TV.
- **Recording with Jellyfin's own DVR**, either one-off or as a series. The channels come from an ordinary M3U tuner and XMLTV guide.
- **Subtitles while you watch.** Jellyfin can't show subtitles on live channels itself, so this plugin passes them to the [Now and Next](https://github.com/tescophil/jellyfin-plugin-nownext) plugin (1.37 or later), which draws them over the picture. The BBC's own subtitles are used, with a colour for each speaker. They are only fetched while someone has them on, or the channel is being recorded.
  - **Yellow button** on the remote turns them on and off. They are matched to the picture, and can be shifted earlier or later on each device if a TV shows them out of step.
  - **CC badges** show which channels have subtitles, on this plugin's Channels tab and in Now and Next's guide: solid once words were seen, dashed when the channel only lists subtitles so far. The channel refresh looks for words, and so does watching with subtitles on.
- **Keeps playing when a stream breaks.** The stream is restarted by itself, from another BBC server when one fails. While a channel can't be played at all, you see its logo and "Sorry, this channel is temporarily unavailable" instead of a playback error, and it starts by itself when it is back.
- **No server lock-ups from a transcode that is too heavy.** If Jellyfin has to transcode a channel and the server can't do it in real time, the plugin stops it and tells that viewer so. Other viewers and recordings aren't affected.
- **Subtitles with your recordings.** When Jellyfin records a channel, the plugin saves its subtitles as an `.srt` file next to the recording, with the same name, so they show up in Jellyfin like any others (without the speakers' colours). The file appears when the recording ends. Several recordings at once each get their own, also on one channel, and whether or not someone is watching. It doesn't need Now and Next. Turn it off with **Save subtitles with recordings** in the Settings tab.
- **No setup.** The plugin adds its tuner and guide to Live TV by itself, and keeps them up to date. Like the Pluto TV and Plex TV plugins, it has a scheduled task, **Refresh BBC TV channels and check streams**, that runs at startup and every day at 3am. It checks the streams and duplicates, fetches the guide from iPlayer and saves it, and then, with **Refresh Jellyfin's guide after each channel refresh** on (the default), runs Jellyfin's Refresh Guide task so the new guide and any pending changes reach Live TV. Turn that setting off and the plugin never runs Refresh Guide itself, not even from **Refresh Channels**: changes wait for Jellyfin's own Refresh Guide.
- **Channel numbers:** optional. Use the BBC's own Freeview numbers or number the channels 1, 2, 3 in alphabetical order, add an offset, or give any channel its own number.
- **Duplicate check** shared with the Pluto TV and Plex TV plugins, so a channel isn't listed twice in Live TV. See [Duplicates](#duplicates).
- **Channel logos** sized to sit in proportion with other channels, both in the guide and on channel cards.
- **A status page in the dashboard menu** shows who's watching what, with CPU use and data rate, plus recordings now and coming up, channel history and health, and an activity log.
- **Builds for Jellyfin 10.11 and 12**, installed from this repository's plugin catalogue.

## Status page

**BBC TV** appears in the dashboard's menu, under Plugins. It refreshes every few seconds and has three tabs: Status, Channels and Log. Click **Show advanced** at the right of the tabs to add two more, Duplicates and Settings. The page remembers your choice.

### Status

![The Status tab](docs/status.png)

- **Counts** of people watching, recordings in progress, scheduled recordings and channels in Live TV.
- **Streaming now:** each BBC channel that's playing or recording. For each one it shows whether it's being watched or recorded, the programme, the region, how long it has been streaming and the CPU used to fetch that channel and to play it (re-encoding or repackaging it for a player). It also shows each viewer's name, device, app and address, and the playback method (direct stream or transcoding) with codecs, resolution and data rate. A bar compares the CPU used by the BBC streams with the rest of the machine.
- **Coming up:** scheduled recordings on BBC channels, shown 5 per page by default, each marked as a series or one-off recording.
- **Channels:** a card for each channel with when it was last streamed and how many times. You can search and sort the cards, and channels streaming now come first.

### Channels

![The Channels tab](docs/channels.png)

- **Counts** of channels by status: working, not streamed yet, failing and turned off. Click a count to filter the list.
- **Guide fetched:** when the plugin last fetched and saved the guide from iPlayer, with how many channels, programmes and hours it held. The **Refresh Channels** button runs the plugin's refresh task (the same as the 3am run, and like the Pluto TV and Plex TV plugins' buttons): it checks the streams, fetches the guide again and, only when **Refresh Jellyfin's guide after each channel refresh** is on, runs Jellyfin's Refresh Guide task. The bar shows only the plugin's own refresh; Jellyfin's Refresh Guide covers every tuner and shows its progress under **Dashboard > Scheduled Tasks**.
- **Channel list:** tick or untick a channel to add it to or remove it from Live TV. When channel numbers are on, each channel's number can be edited in the list. Type a number to set it by hand, or click ↺ to go back to the numbering scheme's number. The list shows each channel's region, group and status, and the last problem it had, such as a stream that the BBC refused. You can sort, filter and search it, and turn every channel shown on or off at once. Changes made here are saved straight away, but Jellyfin only picks them up at its next Refresh Guide, which **Refresh Channels** runs when **Refresh Jellyfin's guide after each channel refresh** is on. Until then the box above the list shows a pending changes message that lists them.

### Log

What the plugin has done since Jellyfin started: setting up the tuner and guide, guide refreshes, streams opened, warnings and errors. You can filter it by kind, copy it or clear it.

### Duplicates

Shown with **Show advanced**. The BBC, Pluto TV and Plex TV plugins share one duplicate check with a priority list, BBC, Pluto, Plex by default (highest first). A plugin only leaves a channel out when a tuner higher in the list has a **working** copy of it, so with the default list the BBC plugin leaves nothing out and the others leave out their copies of BBC channels.

- The BBC plugin publishes which of its channels work, from the streams opened and from asking the BBC's media selector for each channel's stream, to `livetv-dedupe/bbc.json` in Jellyfin's data folder. The other plugins read it. Each plugin's file also has the channels it left out and its priority list, so a change of priority works whichever plugin refreshes first.
- Use the same order in every plugin. If two plugins each put the other one higher, neither leaves channels out for the other, and the tab says so.
- The tab lists the channels left out, the other copy and why, channels kept because the other copy doesn't work or only its name is similar, and the other tuners seen. **Check now** runs the check again.
- Settings: turn the check on or off, the priority list (one per line, matched against each tuner's name and address in Live TV; a line `*` stands for every tuner not named, and without one, a tuner the list doesn't name, such as an aerial tuner, counts as higher than all of them), whether the other copy has to work, strict or loose name matching, whether to match similar names too when 70% or more of their programmes match (the same name is always a duplicate), and always-keep and always-leave-out lists.
- The check runs when Jellyfin fetches the channel list (Refresh Channels or Jellyfin's Refresh Guide task). Settings changes and a check that finds something new wait for **Refresh Channels**, like every other change.

## How it works

The plugin serves three things from Jellyfin itself, protected by a key it makes on first start:

- `/BbcLiveTv/playlist.m3u`: the channels, for Jellyfin's M3U tuner.
- `/BbcLiveTv/guide.xml`: the programme guide in XMLTV, from the guide saved at the last channel refresh (the scheduled task or **Refresh Channels**), as the Pluto TV and Plex TV plugins do. The plugin reads it from iPlayer's schedules (`ibl.api.bbc.co.uk/ibl/v1/channels/<id>/schedule/<date>`) and keeps it in `guide.json` in its data folder, so it survives a restart. A channel that isn't in the saved guide yet, such as one just turned on, is fetched when Jellyfin asks.
- `/BbcLiveTv/stream/<channel>.m3u8`: a channel's stream. The plugin asks the BBC's media selector (`open.live.bbc.co.uk/mediaselector/6/.../mediaset/iptv-all/vpid/<vpid>/format/json`) for the channel's HLS streams. It takes the first CDN that answers, picks the best variant (or the best under the quality cap), and copies that stream into one continuous MPEG-TS stream with Jellyfin's own ffmpeg (no re-encoding), the way the Pluto TV plugin does. Those channels have `/BbcLiveTv/live/<channel>.ts` addresses, so Jellyfin can hand the stream straight to the player instead of remuxing it to its own HLS. Some TVs, such as LG webOS, pause just after a channel starts when they play Jellyfin's HLS. Jellyfin only gets a playlist that points straight at the BBC if its ffmpeg can't be found.

On start-up the plugin adds a tuner called **BBC TV (plugin)** and its XMLTV guide under **Dashboard > Live TV**, and it keeps their URLs up to date. If you remove them, they come back on the next restart. Changes to the settings and the channel list wait for **Refresh Channels** or the daily channel refresh. The Settings tab shows both URLs in case you ever want to add them by hand.

Browsers can't play MPEG-TS directly, so Jellyfin repackages the channel for them with the video copied, which costs very little. After any playback error, Jellyfin's web player asks for the video to be re-encoded instead, until the channel is closed. For BBC channels only, the plugin has the first retry copied again. If the player then fails within a minute, it can't play the copy, and Jellyfin re-encodes as usual; if it played for longer, it is copied again. Each decision is in the Log tab.

Jellyfin plays and records the channels like any other tuner channel. The status page reads Jellyfin's sessions and DVR timers to see who's watching and what's recording. It finds the CPU use of each channel from the ffmpeg processes that are fetching it, and from those Jellyfin runs to re-encode or repackage it for a player. The figures cover about the last 10 seconds.

## Settings

The **Settings** tab of the status page (shown with **Show advanced**) has:

- **Channel numbers:** **Show channel numbers** is off by default, and without numbers Jellyfin lists the channels alphabetically. When it's on, choose one of two schemes:
  - **Use programme channel numbers:** the BBC's own Freeview numbers, using the HD number where there is one. These are BBC One 101, BBC Two 102, BBC Three 23, BBC Four 106, CBBC 203, CBeebies 204, BBC News 231, BBC Parliament 232, BBC Scotland 116, BBC ALBA 7 and S4C 104. The nations' BBC One and BBC Two share the national number on Freeview, so here they get a sub-number: BBC One Scotland 101.1, Wales 101.2 and Northern Ireland 101.3, and BBC Two Wales 102.2 and Northern Ireland 102.3.
  - **Sequential channel numbers:** numbers the channels that are turned on 1, 2, 3 and so on, in alphabetical order.

  **Offset** is added to every number in the chosen scheme. For example, 500 puts the BBC channels after another tuner's. A number set by hand in the Channels tab replaces the scheme's number, and the offset isn't added to it.
- **Guide:** how many hours ahead the guide goes, 28 by default. Set it to 0 to load everything iPlayer has, which is about a week. Jellyfin's own **Dashboard > Live TV > Guide data days** setting still applies as an upper limit. You can also turn programme pictures in the guide on or off here (off by default, see [Programme pictures](#programme-pictures)), and choose whether the daily channel refresh also runs Jellyfin's Refresh Guide task (**Refresh Jellyfin's guide after each channel refresh**, on by default).
- **Streams:** caps the stream quality.
- **Recordings:** saves subtitles with recordings, on by default.
- **Live TV setup:** the tuner and guide URLs, in case you ever need to add them by hand.

Turn channels on and off in the Channels tab. Settings changes that affect the channels or guide, and changes in the Channels tab, are listed as pending changes in the Channels tab until Jellyfin's next Refresh Guide. The plugin's refresh (the 3am run or **Refresh Channels**) runs one when **Refresh Jellyfin's guide after each channel refresh** is on; Jellyfin's own Refresh Guide task also picks them up. The schedule can be changed under **Dashboard > Sche## Programme pictures

**Programme pictures in the guide** (in the Guide settings) is **off** by default. With it off, every programme shows its
channel's logo instead, on a 16:9 card with an even margin, so the guide still looks tidy. On Jellyfin 12, films
also get a tall version of the card, so the logo fits the poster-shaped cards in the Movies list.

Turning it on gives each programme its own picture, but it costs a lot of time and disk space:

- **Refresh Guide is much slower.** Jellyfin downloads and saves a separate copy of every programme's picture each
  time it refreshes the guide. On one Raspberry Pi with a 7-day guide across all of its tuners, Refresh Guide took about **106 minutes**
  with pictures and about **20 minutes** without.
- **The pictures fill up the disk.** Jellyfin keeps every downloaded picture in its metadata folder. On the same
  server they took about **11 GB**.

The channel logos take almost no time and space: the plugin saves each logo once, and Jellyfin uses that one file
for every programme on the channel without downloading anything.

Changing the default only affects new installs. If you already have the plugin, your saved setting stays as it is.

duled Tasks**. Stream quality applies to the next stream opened.

## Install

### From the plugin repository (recommended)

1. In Jellyfin, go to **Dashboard > Plugins > Repositories** (or **Catalog > Settings** on newer versions) and add:
   `https://raw.githubusercontent.com/tescophil/jellyfin-plugin-bbc-livetv/main/manifest.json`
2. Find **BBC TV** in the catalogue (category Live TV) and install it.
3. Restart Jellyfin.
4. The plugin adds its tuner and guide and refreshes the guide once, the first time only. The channels then appear in **Live TV**.

**Want the other plugins too?** Use this address instead, in the same place. It lists BBC TV together with Pluto TV, Plex TV, Now and Next, Stream Monitor and WhisperSubs, so one repository covers them all ([jellyfin-plugins](https://github.com/tescophil/jellyfin-plugins)):

```
https://raw.githubusercontent.com/tescophil/jellyfin-plugins/main/manifest.json
```

Jellyfin picks the right build for its version: builds whose third version number is even (e.g. 1.1.0.0) are for 10.11.x, odd ones (e.g. 1.1.1.0) are for 12.x.

### By hand

Unzip the build for your Jellyfin version from `dist/` into a new folder in Jellyfin's `plugins` folder (e.g. `/var/lib/jellyfin/plugins/BBC TV/`, or `/config/plugins/...` in Docker), restart Jellyfin and run **Refresh Guide** (Dashboard > Scheduled Tasks).

## Build

Clone with `git clone --recurse-submodules`, because part of the code is in the
[repo shared with the Pluto TV and Plex TV plugins](https://github.com/tescophil/jellyfin-livetv-shared), in `shared/`.
That repo has its own tests.

```sh
dotnet build -c Release                         # Jellyfin 10.11.x (net9.0)
dotnet build -c Release -p:JellyfinVersion=12   # Jellyfin 12.x (net10.0)
dotnet test
```

## Limitations

- **UK only:** the Jellyfin server needs a UK IP address, because the BBC refuses streams elsewhere.
- **Regional channels:** the ids for the nations' BBC One and BBC Two are less well tested than the national channels.
- **CPU figures:** these read `/proc`, so they only show on Linux, including Docker.
- **Stored data:** the activity log is kept in memory and starts again when Jellyfin restarts. Stream counts are kept in `stream-stats.json` in the plugin's data folder.
- **Guide length:** iPlayer publishes about a week of schedule, and Jellyfin's **Guide data days** setting also limits how much of the guide it keeps.

## Releasing

```sh
python3 release.py 1.2.0.0 "What changed"   # builds both zips into dist/ and updates manifest.json
```

## Licence

GPL-3.0, as Jellyfin is. The way the plugin finds the BBC's live streams and schedules follows the live TV part of [iPlayarr](https://github.com/Nikorag/iplayarr) (GPL-3.0). Not affiliated with the BBC.

The channel logos in `images/channels` are from [tv-logo/tv-logos](https://github.com/tv-logo/tv-logos) (CC BY-SA). They are padded onto a 16:9 canvas with the logo inside the centre square, because channel cards crop to a square while the guide shows the whole image. They remain the trademarks of their owners.
