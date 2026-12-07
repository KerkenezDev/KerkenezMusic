# Kerkenez Music

A lightweight, strictly local-only Windows desktop music player in the **Kerkenez Suite**, built with **.NET 10**, **libmpv over WASAPI**, a **zero-UI headless system tray daemon**, unencrypted human-readable **CSV playlists**, and an **offline algorithmic Mixes & Radio engine**.

## Highlights
- **Split-Process Zero-UI Daemon (`--daemon`) & Custom Dark Tray Popup**: Audio playback, Windows SMTC (`SystemMediaTransportControls`), global media keys, library watching, listening telemetry, and a custom Win32/GDI+ rounded dark tray popup (seek slider, scroll-wheel volume slider, scrollable & drag-reorderable Up Next queue, and Quick Play) run headlessly without loading WPF or WinForms. Closing the window exits the UI process cleanly.
- **Audiophile Audio Engine**: Powered by `libmpv` over WASAPI Shared & Exclusive modes, ReplayGain, logarithmic volume, gapless preloading, crossfade, and live codec/bitrate/sample-rate/bit-depth telemetry.
- **Local Folders, Unencrypted CSV Playlists & Browse Grids**: Watched folders (including automatic subfolder discovery under a default music root folder) act like playlists; custom playlists live as plain RFC 4180 UTF-8 CSV files under `%APPDATA%\Kerkenez\music\playlists\`, tolerant of manual edits and supporting M3U/M3U8 import/export and missing-file relinking. Browse your whole library in dedicated **Albums** and **Artists** grid views with multi-folder, multi-playlist, and multi-genre filtering.
- **Personalized Mixes, Daylist, Rediscover & Start Radio**: Locally generated **Daylist** (shifting across Morning, Afternoon, Evening, and Late Night), clustered **Daily Mixes**, **Rediscover**, **Taste Insights**, one-click **Save Mix as Playlist**, **Start Radio** from any track/album/artist/queue entry, and optional **Auto-Radio** when your queue finishes.
- **Frosted Dark Dynamic Cover-Art Theme & Lyrics**: Extracts saturated RGB stops off-thread into a full-window radial gradient while keeping outer chrome darker for crisp readability, paired with a distraction-free Expanded Now Playing view featuring smooth animated middle-anchored synced `.lrc` / embedded lyrics.
- **Multi-Source Queue, Smart Shuffle & Source Restore**: Mix and shuffle multiple folders, playlists, albums, artists, and mixes together with active source chips; turning Shuffle off restores original playlist order, and reopening the app restores your playing or last-played source view.
- **Localization**: Built-in English (`en`) and Turkish (`tr`) with live switching and automatic OS culture detection.

## How Mixes & the Local Recommendation Algorithm Work

Kerkenez Music builds Spotify-style mixes entirely offline on your own machine—zero cloud accounts, zero external APIs, and zero third-party tracking:

1. **Private Session Telemetry (`listening.db`)**
   - Stored separately from the metadata cache (`cache/metadata.db`) under `%APPDATA%\Kerkenez\music\listening.db`, so rebuilding the library index never erases your listening history.
   - Records active playback duration (excluding paused wall time), backward seek/rewind boosts, completion ratios, contextual time-of-day buckets (`Morning`, `Afternoon`, `Evening`, `Late Night`), and session transitions with 45-day exponential recency decay. Telemetry can be paused or reset anytime in **Settings**.
2. **Lyrics-Aware & Long-Tail Completion Scoring**
   - Long progressive/metal/rock tracks with ambient outros or extended guitar solos aren't penalized for tail skips: when a track has synced lyrics (`.lrc`, `SYLT`, or `SYNCEDLYRICS`), skipping after the final vocal line finishes (after actually listening through the vocals) counts as a **completed listen with zero skip penalty**. For long tracks without synced lyrics (`>= 4` min), skipping within the final 45 seconds after listening through the main body also counts as complete.
   - Early skips are weighted contextually against the current time window instead of permanently burying daytime favorites.
3. **Co-Occurrence Graph + Day-1 Cold Start**
   - Back-to-back tracks played in a session without early skips strengthen weighted track and artist co-occurrence edges—even when mixing multiple sources together.
   - Works out of the box from Day 1 by combining shared folders, shared CSV playlists, genres, artists/albums, and release years until your listening history takes over.
4. **Zero-Dependency Background Sonic Analysis**
   - On idle background threads, Windows Media Foundation decodes a short ~28s mid-track mono window (downsampled to ~11 kHz) and runs a managed 512-point FFT to measure **RMS energy, dynamic range, spectral centroid & rolloff (brightness/heaviness), low/mid/high frequency balance, onset flux, silence ratio, and BPM**.
   - Features are cached incrementally by file size + timestamp so unchanged files are only analyzed once, with no `ffmpeg` or external binaries required.
5. **Mixes & Radio Generation**
   - **Daylist**: Ranks tracks matching your active time-of-day listening profile and sonic mood.
   - **Daily Mix 1–4**: Runs K-Medoids++ vibe clustering over co-occurrence + sonic + metadata similarity with **"Why this mix?"** tags, underplayed discovery slots (~20%), and artist/album cooldowns.
   - **Rediscover**: Surfaces completed favorites you haven't played recently.
   - **Start Radio & Auto-Radio**: Walks track similarity using epsilon-greedy exploration (~18% discovery) while enforcing artist/album spacing and excluding tracks already played or queued.

## Build & Publish
```powershell
dotnet build KerkenezMusic.sln -c Release
dotnet test KerkenezMusic.sln -c Release
dotnet publish src/KerkenezMusic/KerkenezMusic.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ./publish
```

## CLI Switches
- `KerkenezMusic.exe` — Launches (or focuses) the desktop UI and connects to the background daemon.
- `KerkenezMusic.exe --daemon` (or `--tray`) — Starts only the headless Win32 system tray & audio daemon.
- `KerkenezMusic.exe --uninstall` (or `--uninstall --quiet`) — Unregisters shortcuts, startup entries, and Add/Remove Programs registration (interactive mode prompts whether to keep or delete your CSV playlists).
