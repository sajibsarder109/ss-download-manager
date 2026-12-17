# SS Download Manager (SSDM) — v1.0.0

A fast, modern Windows download manager with browser video capture.
**Completely free — no serial key, no trial period, no registration popups, ever.**

SSDM is original software: all code, branding, icons and text were written
from scratch. It is inspired by the general idea of classic download
managers but contains no third-party proprietary code or assets.

> Downloading from some websites may conflict with those sites' terms of
> service. You are responsible for respecting copyright and site terms.

## Highlights

- **Multi-connection segmented downloads** (up to 32 connections) with
  pause/resume that survives crashes and restarts — segment state is saved
  to disk continuously, so downloaded bytes are never thrown away.
- **Browser extension** (Chrome, Edge, Firefox) with a floating
  "⬇ Download with SSDM" button on web videos — including YouTube and
  Facebook — plus quality selection, context menus and a media popup.
- **HLS streaming download** (.m3u8): pick a quality, segments are joined
  into one file (.ts, or .mp4 when ffmpeg is installed).
- **Queues & scheduler**: multiple queues, scheduled start times,
  optional exit/shutdown when a queue finishes.
- **Batch download** with numbered patterns (`file[01-10].zip`),
  **Site Grabber**, speed limiter, proxy support, site logins,
  custom categories, clipboard monitoring, system tray, dark mode,
  English/বাংলা UI, portable mode.

See **FEATURES.md** for the full feature-parity checklist.

## Install

1. Download `SSDM-v1.0.0-win-x64.zip` and extract it anywhere.
2. Run `SSDM.exe`. No installer and no .NET install needed (self-contained).
   - The EXE is not code-signed yet, so Windows SmartScreen may show a
     warning the first time: choose **More info → Run anyway**.
3. Install the browser extension by following **EXTENSION-INSTALL.txt**
   (Chrome / Edge / Firefox, step by step, English + বাংলা).

**Portable mode:** create an empty file named `portable.txt` next to
`SSDM.exe` and SSDM will keep all settings/data beside the EXE instead of
in `%AppData%\SSDM`.

## How the browser integration works

The extension talks to the SSDM app over a localhost-only HTTP listener
(`127.0.0.1:48765`, `POST /add`). Nothing is exposed to your network or
the internet. The extension sends the download URL, the page URL as
referer, and cookies for the download domain (so downloads that need your
login can work). You control capture in Options → Browser & Capture:
excluded extensions/domains, minimum size, quiet mode, and the video
button toggle. The extension popup also has a per-site
"Don't capture on this site" switch.

Known limits: DRM-protected services (Netflix, Prime Video, Disney+,
Spotify, …) cannot be downloaded. Cross-origin iframe/canvas players may
not expose a video element. Blob/MSE players are handled by network
stream detection, which usually yields HLS/DASH manifests; DASH (.mpd)
downloading is on the roadmap. The extension is distributed as
"load unpacked" rather than through the Chrome Web Store.

## Privacy & credentials

- Settings, download list and queues are stored locally only
  (`%AppData%\SSDM`, or beside the EXE in portable mode).
- If you enter a site username/password or proxy password, it is stored
  in that local settings file in plain text — only use it on your own PC.
- Update checks are manual only (Help → Check for Updates) and never
  interrupt downloads. There is no telemetry.

## Resource use

SSDM is a single self-contained EXE (~96 MB on disk, mostly the .NET
runtime). The UI refreshes twice a second and there are no busy loops,
so idle CPU use is near zero.

## Rebuild from source

Requirements: .NET SDK 10 (any OS; the Windows EXE is cross-published).

```bash
# from this folder
dotnet build src/SSDM.App/SSDM.App.csproj -c Release
dotnet run --project tests/SSDM.EngineTest -c Release   # automated checks
dotnet publish src/SSDM.App/SSDM.App.csproj -c Release -r win-x64 \
  --self-contained true -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true -o publish/win-x64
```

Layout:

- `src/SSDM.Core/` — download engine, HLS, queues/scheduler, persistence,
  browser listener, batch/site-grabber helpers (UI-agnostic, tested).
- `src/SSDM.App/` — Avalonia UI (Windows EXE).
- `browser-extension/` — Chrome/Edge/Firefox extension (MV3).
- `tests/SSDM.EngineTest/` — automated engine/listener checks.


## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

SSDM releases are built from this public repository. Only the project maintainer (Sajib Sarder, GitHub: sajibsarder109) can approve releases for signing.
