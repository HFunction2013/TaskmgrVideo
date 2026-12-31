# TaskmgrVideo

Play a video **inside the Windows Task Manager performance chart** — FFmpeg decodes the
frames, an edge pass turns them into neon line art, and a click-through overlay paints them
on top of the live CPU graph.

```text
Task Manager → Performance → CPU
┌───────────────────────────────────────────────┐
│  %  Utilization                                │
│  100 ┤                                         │
│      │      ╱╲    ┌─┐   ╱╲        ← your video │
│   50 ┤  ╱╲ ╱  ╲   │ │  ╱  ╲   ╱╲    as edges  │
│      │ ╱  V    ╲__╱ ╲_╱    ╲_╱  ╲             │
│    0 ┴──────────────────────────────────────   │
└───────────────────────────────────────────────┘
```

- **FFmpeg does the decoding** through a `rawvideo` pipe and decodes ahead into a read-ahead buffer, so playback does not stutter on a slow frame.
- **`edgedetect` + `lut` run inside the filter graph**, the player only uploads the mask.
- **Direct2D** turns the mask into premultiplied pixels, tinted with the Task Manager blue.
- The overlay **never takes focus and never eats clicks** — Task Manager keeps working.
- **Sound is played too**: a second FFmpeg process turns the audio track into 16-bit stereo PCM and streams it to the default output device (waveOut); the volume / mute keys adjust it on the fly, and clips without audio just play silently.

## What it looks like

| Frame decoded by FFmpeg | Same frame after the edge pass |
|---|---|
| ![source](docs/preview-source.png) | ![edges](docs/preview-edge.png) |

The right image is the actual player output (edge mask tinted with the Task Manager blue and
composited over a dark background). Sample frame: [picsum.photos](https://picsum.photos).

Captured on the real GitHub Actions `windows-2022` desktop by the end-to-end workflow —
the neon frame painted over the live Task Manager CPU chart:

![TaskmgrVideo running on the CI desktop](docs/ci-e2e.png)

## Requirements

- Windows 10 2004 (20H1) / Windows 11, x64
- [FFmpeg](https://ffmpeg.org/download.html) — `ffmpeg.exe` (and optionally `ffprobe.exe`)
- One of the two release zips:
  - `TaskmgrVideo-<ver>-win-x64.zip` — **~1 MB**, needs the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)
  - `TaskmgrVideo-<ver>-win-x64-with-ffmpeg.zip` — **~70 MB**, the same plus a bundled FFmpeg (LGPL shared build)
  - `TaskmgrVideo-<ver>-win-x64-standalone.zip` — **~66 MB**, self-contained, no runtime install
  - `TaskmgrVideo-<ver>-win-x64-standalone-with-ffmpeg.zip` — **~135 MB**, the same plus bundled FFmpeg

  Pick a `with-ffmpeg` package if you do not have FFmpeg on `PATH`; otherwise the smaller package plus your own FFmpeg works. Bundled binaries live in `ffmpeg\` next to the exe and are used automatically; most of that download is libavcodec, not the player.

Put `ffmpeg.exe`… anywhere findable:

1. `TaskmgrVideo.exe` folder, or an `ffmpeg\` / `ffmpeg\bin\` / `tools\` subfolder
2. anywhere on `PATH`
3. or point **Advanced → Set ffmpeg path…** at it

## Use

1. Unzip, run `TaskmgrVideo.exe` (it lives in the tray).
2. Open **Task Manager → Performance → CPU**.
3. Tray → **Choose video…**, then **Play video** (or double-click the tray icon).
4. Switch to Task Manager: the video starts playing the moment the chart is in front, and it
   hides itself when Task Manager loses focus.

Tray menu:

| Item | What it does |
|---|---|
| Play video / Stop | Start or stop the decode session |
| Choose video… | Pick the source file (mp4/mkv/mov/webm/avi/gif/…) |
| Loop | Loop the clip (default on) |
| Fit | Cover (fill + crop, default) · Contain (letterbox) · Stretch |
| Style | Edge outline only (default) · Plain video |
| Edge color | Task Manager blue (default) · White · Amber |
| Edge strength | Low · Medium · High — how many edges survive |
| Backdrop | Darken the chart behind the video: Off · Light · Strong |
| Advanced | Status, FFmpeg path, debug border, **debug log window**, language (English / 简体中文) |

Settings live in `%APPDATA%\TaskmgrVideo\settings.json`.

### Keyboard shortcuts

Active only while the Task Manager window is in the foreground and a video is loaded; the
player consumes exactly these keys (they never reach Task Manager), everything else passes
through untouched.

| Key | Action |
|---|---|
| `Space` | Pause / resume (the last frame stays on the chart) |
| `→` / `←` | Seek forward / backward 5 s |
| `↑` / `↓` | Volume +5 / −5 (0–100, default 100) |
| `M` | Mute toggle |

## Renderers

The video is painted by an external overlay window that is a direct port of
[CS-LX/CPURacer](https://github.com/CS-LX/CPURacer)'s `NativeExternalOverlay`:

- a `WS_POPUP` window with `WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`,
- `DwmExtendFrameIntoClientArea(hwnd, -1, -1, -1, -1)` so the client area is glass and per-pixel alpha shows,
- `SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA)` instead of an `UpdateLayeredWindow` DIB blit,
- a Direct2D `ID2D1HwndRenderTarget` cleared to transparent every frame.

That is the configuration known to draw on the Windows 10 builds where every earlier backend
(UpdateLayeredWindow DIB, chart child window, ...) produced nothing.

| Backend | How it draws | Notes |
| --- | --- | --- |
| **External overlay** (default) | CPURacer's topmost layered window + DWM glass + Direct2D | The reference implementation |
| GDI layered (legacy) | Topmost layered window, `UpdateLayeredWindow` | Kept only because it can export the composed frame as PNG |

Settings written by 1.x store a `Backend` the current build no longer honours; they are migrated to
the external overlay on load.

## How it works

```text
TaskmgrTracker ──chart rect──▶ LayoutMath ──decode size──▶ FfmpegDecoder
      │                            │                            │
      │                       destination rect          premultiplied BGRA
      │                            ▼                            ▼
      └──────────────────────▶ VideoOverlay ◀─── buffered frames ┘
```

- `TaskmgrTracker` finds `TaskManagerWindow` → the largest visible `CvChartWindow`, caches both
  handles and re-discovers only when one goes away. Per tick it costs four cheap queries.
- `LayoutMath` maps the chart rectangle onto the video aspect ratio and caps the decode at
  ~1280×720 pixels; Direct2D scales the bitmap up, so a maximized window does not push a 4K
  frame through the pipe 30 times a second.
- `FfmpegDecoder` owns one FFmpeg process per session and a reader thread. FFmpeg is **not**
  paced to real time: it decodes and filters as fast as it can into a bounded read-ahead
  `FrameBuffer` (0.5 s prebuffer before the first frame, 1 s queue, at most 64 MB). Once the
  queue is full the reader blocks and FFmpeg blocks on the pipe write, so nothing is wasted on
  frames nobody can show.
- The UI timer asks the buffer for the frame that is **due on the wall clock** at the target
  frame rate. If the decoder falls behind, the clock holds at the newest available frame
  (playback slows down a little instead of skipping); if the UI stalls, stale frames are
  skipped to stay on schedule; after the overlay was hidden, playback jumps to the newest
  frame. A non-looping clip plays out its buffer before the end is reported. Frames are
  converted to premultiplied BGRA with a 256-entry lookup table on the reader thread, so the
  UI thread only copies the frame it draws.
- The filter graph runs `scale` → (`format=gray`, `edgedetect`, `dilation`, `lut`) →
  `fps`, with `fps` last so the frames it duplicates never go through edge detection again.
  The chain only uses LGPL filters (no `eq`), so it also works with the bundled LGPL FFmpeg.
- Audio runs on its own FFmpeg process (`-vn -ac 2 -ar 44100 -f s16le pipe:1`) feeding a
  waveOut ring of five 60 ms buffers; volume and mute are applied in software on the reader
  thread before each block is queued.
- Resizing Task Manager rebuilds the pipeline only after the geometry stays stable for ~0.5 s,
  and resumes at the current play head.
- The debug log window prints one line per second while playing, including
  `buf <queued>/<capacity> skip <dropped> under <decoder underruns>` for the read-ahead buffer.

## Build

```powershell
.\build.cmd                 # Debug
.\build.cmd Release         # Release
.\test.cmd                  # unit + FFmpeg decode tests
.\pack-release.cmd          # all four zips in dist\ (set FFMPEG_DIR to include the bundled ones)
```

Requires the .NET 8 SDK. The App project is `net8.0-windows` (WinForms + Direct2D via Vortice);
`TaskmgrVideo.Logic` is plain `net8.0` so the decode pipeline, filter graph and layout math are
testable on any OS — the test suite runs a real FFmpeg decode when one is installed.

## End-to-end check (CI)

`.github/workflows/e2e.yml` is a manual (`workflow_dispatch`) job on a real Windows desktop
(`windows-2022`). `tools/e2e/run-e2e.ps1` starts Task Manager, switches it to
Performance → CPU through UI Automation, runs the player unattended, takes desktop and
chart screenshots and checks the log for frames actually shown. The log, screenshots, the
Task Manager window tree and `summary.txt` are uploaded as workflow artifacts.

The unattended switch used by the harness:

```powershell
TaskmgrVideo.exe --e2e <seconds> [--video <file>] [--ffmpeg <ffmpeg.exe>] [--log <file>]
```

It starts playback by itself, never shows a message box or the log window (so Task Manager
keeps the foreground), writes the debug log to `--log` and exits after `<seconds>`.

## Known limits

- The overlay follows whichever performance chart is visible (CPU, Memory, …), not only CPU.
- Hiding the window pauses rendering: decoding fills the read-ahead buffer (≤ 1 s) and then
  waits on the pipe. Stop the playback from the tray to free the CPU completely.
- Task Manager running elevated does not block anything here (the overlay only reads geometry).
- Audio plays through the default Windows output device; a file without an audio track (or a
  machine with no output device) simply plays silently.
- The playback keys are handled by a low-level keyboard hook: while Task Manager is in front
  and a video is loaded, Space / arrows / M belong to the player.

## Credits

The overlay-on-Taskmgr idea and the layered/Direct2D window recipe come from
[CS-LX/CPURacer](https://github.com/CS-LX/CPURacer) (a lunar-lander on the CPU graph) and
[svr2kos2/TaskmgrPlayer](https://github.com/svr2kos2/TaskmgrPlayer). This project keeps the
window plumbing and replaces the game with an FFmpeg edge-video pipeline.

MIT licensed.