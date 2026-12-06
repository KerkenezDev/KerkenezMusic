# Kerkenez Music

A lightweight, strictly local-only Windows desktop music player in the **Kerkenez Suite**, built with **.NET 10**, **libmpv over WASAPI**, a **zero-UI headless system tray daemon**, and unencrypted human-readable **CSV playlists**.

## Highlights
- **Split-Process Zero-UI Daemon (`--daemon`)**: Audio playback, Windows SMTC (`SystemMediaTransportControls`), global media keys, library watching, and native Win32 tray controls run headlessly without loading WPF or WinForms. Closing the window exits the UI process completely (0 MB UI RAM).
- **Audiophile Audio Engine**: Powered by `libmpv` over WASAPI Shared & Exclusive modes, ReplayGain, logarithmic volume, gapless preloading, and live codec/bitrate/sample-rate/bit-depth telemetry.
- **Local Folders & Unencrypted CSV Playlists**: Watched folders (including automatic subfolder discovery under a default music root folder) act like playlists; custom playlists live as plain RFC 4180 UTF-8 CSV files under `%APPDATA%\Kerkenez\music\playlists\`, tolerant of external manual edits and supporting M3U/M3U8 import/export and missing-file relinking.
- **Frosted Dark Dynamic Cover-Art Theme**: Extracts 2–3 saturated RGB colors off-thread into a full-window radial gradient while keeping outer chrome darker for crisp readability, plus a 2-column Expanded Now Playing & synced `.lrc` / embedded lyrics view.
- **Multi-Source Queue & Shuffle**: Mix and shuffle multiple local folders and CSV playlists together, with active source chips for one-click source removal mid-shuffle.
- **Localization**: Built-in English (`en`) and Turkish (`tr`) with live switching and automatic OS culture detection.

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
