# SSDM v1.0.0 — Feature Parity Checklist

Status key: ✅ implemented · 🟡 partial · ❌ missing / roadmap

## Core download manager

| Feature | Status | Notes |
|---|---|---|
| Multi-connection segmented download (Range) | ✅ | Up to 32 connections, auto fallback to single connection |
| Pause / resume | ✅ | Segment map persisted; crash/restart safe |
| Queue with concurrency limit | ✅ | Default 3 concurrent |
| Categories sidebar + filters | ✅ | Compressed/Documents/Music/Programs/Video/Finished/Unfinished |
| Custom categories (extensions + folder) | ✅ | Tools → Custom Categories |
| Add URL dialog (name auto-detect, folder picker) | ✅ | Start now / Download later |
| Progress, size, status, time left, transfer rate, last try | ✅ | Per-download row + progress bar |
| Clipboard monitoring with prompt | ✅ | Toggleable, capture exclusions apply |
| Duplicate detection | ✅ | Warns, keeps both files with numbered name |
| Search/filter box | ✅ | |
| Properties dialog (URL, size, path, dates, referer, SHA-256) | ✅ | |
| Re-download / refresh download address | ✅ | |
| Import/export download list | ✅ | Text URLs, batch patterns on import |
| Open file / open folder / remove / delete file | ✅ | Context menu + double-click |
| Bandwidth graph + lifetime total | ✅ | Bottom of main window |
| Download-complete dialog + optional sound | ✅ | Toggleable; quiet mode = tray only |
| System tray (open/pause all/resume all/exit) | ✅ | Minimize-to-tray, start minimized |
| Start with Windows | ✅ | Registry Run key, Windows-guarded |
| Portable mode (`portable.txt` beside EXE) | ✅ | |
| English / বাংলা UI | 🟡 | Main UI strings localized; some dialog text still English |
| About dialog | ✅ | |
| Check for updates | 🟡 | Manual only, configurable URL; no update server ships with v1 |

## Queues, scheduler, batch, grabber

| Feature | Status | Notes |
|---|---|---|
| Multiple queues (create/rename/delete) | ✅ | Queues & Scheduler dialog |
| Assign downloads to a queue | ✅ | Queue picker in Add URL dialog |
| Start/stop queue, move items up/down | ✅ | |
| Schedule queue start date/time | ✅ | |
| Exit / shut down PC when queue finishes | ✅ | Off by default; shutdown asks for confirmation |
| Batch download (paste list) | ✅ | |
| Numbered pattern expansion `file[01-10].zip` | ✅ | Tested |
| Site Grabber | 🟡 | Depth 1, extension filter, same-domain option |
| Speed limiter (global + per-download field) | ✅ | Global in Options; per-download stored on item |
| Proxy (HTTP, auth, system proxy option) | ✅ | Options → Proxy |
| Site authentication (HTTP Basic) | ✅ | Stored locally only — see README warning |
| Temporary folder + move on complete | ✅ | |
| Post-download virus-scan command hook | ✅ | `{file}` placeholder |
| Torrent / magnet | ❌ | Detected with explanation + hand-off to default torrent client; native engine is roadmap |

## Browser integration

| Feature | Status | Notes |
|---|---|---|
| Chrome/Edge MV3 extension | ✅ | Load-unpacked distribution |
| Firefox variant | ✅ | `manifest.firefox.json`, same codebase |
| Floating "Download with SSDM" button on videos | ✅ | MutationObserver + SPA navigation handling |
| Works on YouTube & Facebook players | ✅ | Network stream sniffing (googlevideo/fbcdn) + quality labels |
| Quality selection | ✅ | itag/resolution labels in button panel + popup |
| Context menu: link/video/audio | ✅ | "Download with SSDM" |
| Context menu: download all links | ✅ | |
| Popup listing page media | ✅ | |
| Referer + cookies sent to SSDM | ✅ | Localhost listener `127.0.0.1:48765` only |
| Per-site "don't capture" toggle | ✅ | Extension popup |
| Capture exclusions (extension/domain/min size) | ✅ | SSDM Options → Browser & Capture |
| DRM services (Netflix, Prime, Disney+, Spotify…) | ❌ | Cannot be downloaded — by design/law |
| Cross-origin iframe / canvas players | 🟡 | May not expose a `<video>`; popup/sniffing still helps |

## Streaming

| Feature | Status | Notes |
|---|---|---|
| HLS (.m3u8) download with quality pick | ✅ | Segments joined to .ts; .mp4 remux if ffmpeg on PATH |
| DASH (.mpd) download | ❌ | Detected and explained; roadmap |

## Improvements over IDM (from user complaints)

Research summary: IDM reviews (Trustpilot ~3/5, forums) repeatedly cite
paid-license lockouts and "fake serial" popups, an outdated interface
with no dark mode, a browser extension that breaks/gets disabled, video
capture offering only low quality or fragmented files, resume failures
losing large-download progress, no torrent support, Windows-only,
heavy resource use, intrusive download capture, and update prompts.

| Complaint | SSDM answer | Status |
|---|---|---|
| Paid license, 30-day trial lockout, serial popups | Completely free, no key/trial/nag screens ever | ✅ |
| Outdated UI, no dark mode | Modern UI, Light/Dark/System themes | ✅ |
| Extension breaks, video panel stops working | MV3 extension, SPA-aware overlay, stream sniffing with quality choice | ✅ |
| Only low quality / fragmented TS | Quality picker; HLS joined to one file, MP4 remux via ffmpeg | ✅ |
| Resume failures, progress resets | Segment state persisted continuously + sidecar file; per-segment retry with backoff; bytes never discarded on error | ✅ |
| No torrent/magnet | Detection + hand-off now; native engine roadmap | 🟡 |
| Windows-only | Windows EXE in v1; engine/UI are cross-platform (.NET + Avalonia) | 🟡 |
| Heavy resource use | 2 Hz UI refresh, no busy loops, single EXE | ✅ |
| Intrusive capture | Exclusion lists, min size, per-site disable, quiet mode, clipboard toggle | ✅ |
| Update prompts | Manual update check only, never blocks downloads | ✅ |
| Checksum verification (extra) | Optional expected SHA-256 + computed hash in Properties | ✅ |
