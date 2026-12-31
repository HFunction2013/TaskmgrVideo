using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using TaskmgrVideo.Logic;
using Forms = System.Windows.Forms;

namespace TaskmgrVideo.App;

/// <summary>
/// Tray application: follows the Taskmgr chart, keeps one FFmpeg session alive and
/// paints the newest decoded frame into the click-through overlay.
/// </summary>
internal sealed class TrayContext : ApplicationContext
{
    private const int TickMilliseconds = 15;

    /// <summary>Stable-geometry ticks (~0.5 s) before the pipeline is rebuilt.</summary>
    private const int RestartDelayTicks = 33;

    private readonly string _settingsPath;
    private readonly PlaybackSettings _settings;
    private readonly TaskmgrTracker _tracker = new();
    private readonly E2eOptions? _e2e;
    private Forms.Timer? _e2eTimer;

    private readonly SynchronizationContext? _sync;
    private readonly Forms.Timer _timer;

    private IOverlay? _overlay;
    private FfmpegDecoder? _decoder;
    private NotifyIcon? _tray;
    private LogWindow? _logWindow;

    private string? _ffmpegPath;
    private string? _ffprobePath;
    private string? _videoPath;
    private MediaInfo? _media;

    private byte[]? _frameBuffer;
    private LayoutBox _layout;
    private LayoutBox _pendingLayout;
    private bool _layoutValid;
    private int _restartCountdown;
    private long _ticks;
    private bool _playing;
    private bool _seekToStart;
    private bool _paused;
    private double _pauseAccumMs;
    private long _pausedClockMs;
    private int _volume = 100;
    private bool _muted;
    private TimeSpan? _seekTarget;
    private TimeSpan _audioStart;
    private bool _audioPending;
    private bool _audioSuspended;
    private AudioPlayer? _audio;
    private KeyboardHook? _keys;
    private string _problem = "";
    private string _status = Strings.StatusIdle;

    // Rolling statistics for the debug log (1 line per second while playing).
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _lastStatMilliseconds;
    private int _framesShown;
    private int _framesShownAtLastStat;
    private long _ticksAtLastStat;
    private string _lastHiddenReason = "";

    private DateTime _selfTestUntil = DateTime.MinValue;
    private byte[]? _selfTestFrame;
    private DateTime _selfTestProbeAt = DateTime.MaxValue;
    private DateTime _nextZOrderCheck = DateTime.MinValue;

    private ToolStripMenuItem? _playItem;
    private ToolStripMenuItem? _loopItem;
    private ToolStripMenuItem? _styleItem;
    private ToolStripMenuItem? _fitItem;
    private ToolStripMenuItem? _colorItem;
    private ToolStripMenuItem? _strengthItem;
    private ToolStripMenuItem? _backdropItem;
    private ToolStripMenuItem? _statusItem;
    private ToolStripMenuItem? _ffmpegInfoItem;
    private ToolStripMenuItem? _debugItem;
    private ToolStripMenuItem? _logItem;
    private ToolStripMenuItem? _advancedItem;
    private ToolStripMenuItem? _backendItem;
    private ToolStripMenuItem? _gdiBackendItem;
    private ToolStripMenuItem? _d2dBackendItem;
    private ToolStripMenuItem? _languageItem;
    private ToolStripMenuItem? _englishItem;
    private ToolStripMenuItem? _chineseItem;

    private readonly Dictionary<ToolStripMenuItem, FitMode> _fitItems = new();
    private readonly Dictionary<ToolStripMenuItem, EdgeStyle> _styleItems = new();
    private readonly Dictionary<ToolStripMenuItem, EdgeColor> _colorItems = new();
    private readonly Dictionary<ToolStripMenuItem, EdgeStrength> _strengthItems = new();
    private readonly Dictionary<ToolStripMenuItem, Backdrop> _backdropItems = new();

    public TrayContext(IOverlay overlay, E2eOptions? e2e = null)
    {
        _overlay = overlay;
        _e2e = e2e;
        _sync = SynchronizationContext.Current;
        _settingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "TaskmgrVideo",
            "settings.json");
        _settings = PlaybackSettings.Load(_settingsPath);
        Strings.Apply(_settings.Language);

        if (e2e?.FfmpegPath is { Length: > 0 } ffmpegOverride)
        {
            // Passed on the command line only; never written back to the settings file.
            _settings.FfmpegPath = ffmpegOverride;
        }

        LocateFfmpeg();

        _videoPath = e2e?.VideoPath ?? _settings.VideoPath;
        if (!string.IsNullOrEmpty(_videoPath) && File.Exists(_videoPath))
        {
            ProbeMedia();
        }

        _timer = new Forms.Timer { Interval = TickMilliseconds };
        _timer.Tick += OnTick;

        BuildTray();
        if (_e2e is null)
        {
            // Unattended runs never install the hook: the harness sends keystrokes.
            _keys = new KeyboardHook(OnGlobalKey);
        }

        _timer.Start();

        UpdateTip();

        if (_e2e is not null)
        {
            StartE2E();
            return;
        }

        if (_settings.DebugMode || Environment.GetCommandLineArgs().Any(a =>
                a is "--debug" or "-d"))
        {
            _settings.DebugMode = true;
            OpenLogWindow();
            LogDiagnostics();
        }
    }

    /// <summary>
    /// Unattended run for CI: log to a file (no log window, which would steal the
    /// foreground from Taskmgr), start playback right away, stop after N seconds
    /// and dump the log.
    /// </summary>
    private void StartE2E()
    {
        var e2e = _e2e!;
        _settings.DebugMode = true; // FFmpeg diagnostics and the per-second stats line
        DebugLog.Enabled = true;
        LogDiagnostics();
        DebugLog.Write(
            "e2e",
            $"mode: {e2e.Seconds:0.#} s, video '{_videoPath}', ffmpeg '{_ffmpegPath ?? "(none)"}', log '{e2e.LogPath ?? "(none)"}'");

        if (_ffmpegPath is null || string.IsNullOrEmpty(_videoPath) || !File.Exists(_videoPath))
        {
            DebugLog.Write("e2e", "FAIL: missing ffmpeg or video file");
            FinishE2E(2);
            return;
        }

        StartPlayback();

        _e2eTimer = new Forms.Timer { Interval = (int)Math.Max(500, e2e.Seconds * 1000) };
        _e2eTimer.Tick += (_, _) =>
        {
            _e2eTimer?.Stop();
            DebugLog.Write(
                "e2e",
                $"done: frames shown {_framesShown}, ticks {_ticks}, status '{_status}', problem '{(_problem.Length == 0 ? "none" : _problem)}'");
            FinishE2E(0);
        };
        _e2eTimer.Start();
    }

    private void FinishE2E(int exitCode)
    {
        var logPath = _e2e?.LogPath;
        if (!string.IsNullOrEmpty(logPath))
        {
            try
            {
                var directory = Path.GetDirectoryName(logPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllText(logPath, DebugLog.Text().Replace("\r\n", "\n") + "\n", new UTF8Encoding(false));
            }
            catch (Exception)
            {
                // Nothing else we can do in unattended mode.
            }
        }

        Environment.ExitCode = exitCode;
        ExitPlayer();
    }

    private void BuildTray()
    {
        var menu = new ContextMenuStrip();

        _playItem = new ToolStripMenuItem(Strings.TrayPlay, null, (_, _) => TogglePlay());
        menu.Items.Add(_playItem);

        menu.Items.Add(new ToolStripMenuItem(Strings.TrayChoose, null, (_, _) => ChooseVideo()));
        menu.Items.Add(new ToolStripSeparator());

        _loopItem = new ToolStripMenuItem(Strings.TrayLoop, null, (_, _) => SetLoop(!_settings.Loop));
        menu.Items.Add(_loopItem);

        _fitItem = new ToolStripMenuItem(Strings.TrayFit);
        AddEnumItems(_fitItem, _fitItems, Strings.FitName, mode => SetFit(mode));
        menu.Items.Add(_fitItem);

        _styleItem = new ToolStripMenuItem(Strings.TrayStyle);
        AddEnumItems(_styleItem, _styleItems, Strings.StyleName, style => SetStyle(style));
        menu.Items.Add(_styleItem);

        _colorItem = new ToolStripMenuItem(Strings.TrayEdgeColor);
        AddEnumItems(_colorItem, _colorItems, Strings.ColorName, color => SetEdgeColor(color));
        menu.Items.Add(_colorItem);

        _strengthItem = new ToolStripMenuItem(Strings.TrayStrength);
        AddEnumItems(_strengthItem, _strengthItems, Strings.StrengthName, strength => SetStrength(strength));
        menu.Items.Add(_strengthItem);

        _backdropItem = new ToolStripMenuItem(Strings.TrayBackdrop);
        AddEnumItems(_backdropItem, _backdropItems, Strings.BackdropName, backdrop => SetBackdrop(backdrop));
        menu.Items.Add(_backdropItem);

        menu.Items.Add(new ToolStripSeparator());

        _advancedItem = new ToolStripMenuItem(Strings.TrayAdvanced);
        var advanced = _advancedItem;
        _statusItem = new ToolStripMenuItem(Strings.TrayStatus) { Enabled = false };
        advanced.DropDownItems.Add(_statusItem);

        _ffmpegInfoItem = new ToolStripMenuItem(Strings.TrayFfmpegPath) { Enabled = false };
        advanced.DropDownItems.Add(_ffmpegInfoItem);

        advanced.DropDownItems.Add(
            new ToolStripMenuItem(Strings.TraySetFfmpeg, null, (_, _) => ChooseFfmpeg()));
        advanced.DropDownItems.Add(
            new ToolStripMenuItem(Strings.TrayDownloadFfmpeg, null, (_, _) => OpenFfmpegDownload()));

        _debugItem = new ToolStripMenuItem(Strings.TrayDebugBorder, null, (_, _) => SetDebugBorder(!_settings.ShowDebugStatus))
        {
            CheckOnClick = false,
        };
        advanced.DropDownItems.Add(_debugItem);

        _logItem = new ToolStripMenuItem(Strings.TrayLogWindow, null, (_, _) => SetDebugMode(!_settings.DebugMode))
        {
            CheckOnClick = false,
        };
        advanced.DropDownItems.Add(_logItem);

        advanced.DropDownItems.Add(new ToolStripMenuItem(Strings.TraySaveFrame, null, (_, _) => SaveFrame()));
        advanced.DropDownItems.Add(new ToolStripMenuItem(Strings.TraySelfTest, null, (_, _) => RunSelfTest()));

        if (Win32.IsProcessElevated(Environment.ProcessId) == false)
        {
            // A non-elevated topmost window can never cover an elevated Taskmgr.
            advanced.DropDownItems.Add(
                new ToolStripMenuItem(Strings.TrayRestartElevated, null, (_, _) => RestartElevated()));
        }

        _backendItem = new ToolStripMenuItem(Strings.TrayBackendLabel);
        _gdiBackendItem = new ToolStripMenuItem(Strings.BackendName(OverlayBackend.Gdi), null, (_, _) => SetBackend(OverlayBackend.Gdi));
        _d2dBackendItem = new ToolStripMenuItem(Strings.BackendName(OverlayBackend.Direct2D), null, (_, _) => SetBackend(OverlayBackend.Direct2D));
        _backendItem.DropDownItems.Add(_gdiBackendItem);
        _backendItem.DropDownItems.Add(_d2dBackendItem);
        advanced.DropDownItems.Add(_backendItem);

        _languageItem = new ToolStripMenuItem(Strings.TrayLanguage);
        _englishItem = new ToolStripMenuItem("English", null, (_, _) => SetLanguage(Language.English));
        _chineseItem = new ToolStripMenuItem("简体中文", null, (_, _) => SetLanguage(Language.Chinese));
        _languageItem.DropDownItems.Add(_englishItem);
        _languageItem.DropDownItems.Add(_chineseItem);
        advanced.DropDownItems.Add(_languageItem);

        menu.Items.Add(advanced);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem(Strings.TrayExit, null, (_, _) => ExitPlayer()));

        _tray = new NotifyIcon
        {
            Icon = LoadIcon(),
            Visible = true,
            Text = Strings.AppName,
            ContextMenuStrip = menu,
        };
        _tray.DoubleClick += (_, _) => TogglePlay();

        ApplyStrings();
        SyncMenu();
    }

    private void AddEnumItems<T>(
        ToolStripMenuItem parent,
        Dictionary<ToolStripMenuItem, T> map,
        Func<T, string> label,
        Action<T> onSelect)
        where T : struct, Enum
    {
        foreach (var value in Enum.GetValues<T>())
        {
            var item = new ToolStripMenuItem(label(value), null, (_, _) => onSelect(value));
            map[item] = value;
            parent.DropDownItems.Add(item);
        }
    }

    /// <summary>Re-applies localized captions after a language switch.</summary>
    private void ApplyStrings()
    {
        if (_tray?.ContextMenuStrip is not { } menu)
        {
            return;
        }

        if (_playItem is not null)
        {
            _playItem.Text = _playing ? Strings.TrayStop : Strings.TrayPlay;
        }

        if (menu.Items.Count >= 3)
        {
            menu.Items[1].Text = Strings.TrayChoose;
        }

        if (_loopItem is not null)
        {
            _loopItem.Text = Strings.TrayLoop;
        }

        if (_fitItem is not null)
        {
            _fitItem.Text = Strings.TrayFit;
            Relabel(_fitItems, Strings.FitName);
        }

        if (_styleItem is not null)
        {
            _styleItem.Text = Strings.TrayStyle;
            Relabel(_styleItems, Strings.StyleName);
        }

        if (_colorItem is not null)
        {
            _colorItem.Text = Strings.TrayEdgeColor;
            Relabel(_colorItems, Strings.ColorName);
        }

        if (_strengthItem is not null)
        {
            _strengthItem.Text = Strings.TrayStrength;
            Relabel(_strengthItems, Strings.StrengthName);
        }

        if (_backdropItem is not null)
        {
            _backdropItem.Text = Strings.TrayBackdrop;
            Relabel(_backdropItems, Strings.BackdropName);
        }

        if (menu.Items.Count >= 3 && menu.Items[menu.Items.Count - 1] is ToolStripMenuItem exit)
        {
            exit.Text = Strings.TrayExit;
        }

        if (_advancedItem is not null)
        {
            _advancedItem.Text = Strings.TrayAdvanced;
        }

        if (_statusItem is not null)
        {
            _statusItem.Text = Strings.TrayStatus;
        }

        if (_ffmpegInfoItem is not null)
        {
            _ffmpegInfoItem.Text = Strings.TrayFfmpegPath;
        }

        if (_debugItem is not null)
        {
            _debugItem.Text = Strings.TrayDebugBorder;
        }

        if (_logItem is not null)
        {
            _logItem.Text = Strings.TrayLogWindow;
        }

        if (_logWindow is not null && !_logWindow.IsDisposed)
        {
            _logWindow.Text = Strings.LogWindowTitle;
        }

        if (_languageItem is not null)
        {
            _languageItem.Text = Strings.TrayLanguage;
        }

        if (_backendItem is not null)
        {
            _backendItem.Text = Strings.TrayBackendLabel;
            RelabelBackend();
        }
    }

    private static void Relabel<T>(Dictionary<ToolStripMenuItem, T> map, Func<T, string> label)
    {
        foreach (var (item, value) in map)
        {
            item.Text = label(value);
        }
    }

    private void SyncMenu()
    {
        if (_playItem is not null)
        {
            _playItem.Text = _playing ? Strings.TrayStop : Strings.TrayPlay;
        }

        if (_loopItem is not null)
        {
            _loopItem.Checked = _settings.Loop;
        }

        foreach (var (item, value) in _fitItems)
        {
            item.Checked = value == _settings.Fit;
        }

        foreach (var (item, value) in _styleItems)
        {
            item.Checked = value == _settings.Style;
        }

        foreach (var (item, value) in _colorItems)
        {
            item.Checked = value == _settings.EdgeColor;
        }

        foreach (var (item, value) in _strengthItems)
        {
            item.Checked = value == _settings.EdgeStrength;
        }

        foreach (var (item, value) in _backdropItems)
        {
            item.Checked = value == _settings.Backdrop;
        }

        if (_debugItem is not null)
        {
            _debugItem.Checked = _settings.ShowDebugStatus;
        }

        if (_logItem is not null)
        {
            _logItem.Checked = _settings.DebugMode;
        }

        if (_englishItem is not null)
        {
            _englishItem.Checked = !Strings.Chinese;
        }

        if (_chineseItem is not null)
        {
            _chineseItem.Checked = Strings.Chinese;
        }

        if (_gdiBackendItem is not null)
        {
            _gdiBackendItem.Checked = _settings.Backend == OverlayBackend.Gdi;
            _gdiBackendItem.Text = Strings.BackendName(OverlayBackend.Gdi);
        }

        if (_d2dBackendItem is not null)
        {
            _d2dBackendItem.Checked = _settings.Backend == OverlayBackend.Direct2D;
            _d2dBackendItem.Text = Strings.BackendName(OverlayBackend.Direct2D);
        }

        if (_ffmpegInfoItem is not null)
        {
            _ffmpegInfoItem.Text = _ffmpegPath is null
                ? $"{Strings.TrayFfmpegPath}: {Strings.StatusNoFfmpeg}"
                : $"{Strings.TrayFfmpegPath}: {_ffmpegPath}";
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        try
        {
            Tick();
        }
        catch (Exception ex)
        {
            // A tray app must survive one bad frame or one lost window handle.
            FailPlayback(ex.Message);
        }
    }

    private void Tick()
    {
        _ticks++;
        var roi = _tracker.Poll();

        var selfTesting = _selfTestUntil > DateTime.UtcNow;

        if (roi is null || (!_playing && !selfTesting) || _overlay is null)
        {
            if (DebugLog.Enabled)
            {
                var reason = roi is null ? "no visible Taskmgr chart" : _playing ? "overlay missing" : "not playing";
                LogHiddenReason(reason);
                DebugLog.WriteEvery("idle-heartbeat", "player", "waiting: " + reason, TimeSpan.FromSeconds(5));
            }

            _overlay?.Hide();
            SuspendAudioForHide();
            if ((_ticks & 31) == 0)
            {
                UpdateTip(roi);
            }

            return;
        }

        if (!roi.Value.Foreground && !selfTesting)
        {
            if (DebugLog.Enabled)
            {
                LogHiddenReason("Taskmgr is not the foreground window");
            }

            _overlay.Hide();
            SuspendAudioForHide();
            if ((_ticks & 31) == 0)
            {
                UpdateTip(roi);
            }

            return;
        }

        _lastHiddenReason = "";

        // The self-test is the diagnostic of last resort: it paints a solid block through
        // the same path the video takes, so it must run even while nothing is playing and
        // even though opening the tray menu took the foreground away from Taskmgr.
        if (selfTesting)
        {
            ShowOverlay(roi.Value);
            DrawSelfTest(roi.Value);
            if (DateTime.UtcNow >= _selfTestProbeAt)
            {
                _selfTestProbeAt = DateTime.MaxValue;
                ProbeSelfTest(roi.Value);
            }

            return;
        }

        ResumeAudioAfterHide();
        SyncPipeline(roi.Value);
        if (_decoder is null || !_layoutValid)
        {
            _overlay.Hide();
            return;
        }

        ShowOverlay(roi.Value);
        KeepAboveTaskmgr(roi.Value);

        // While paused the playback clock stands still so the last shown frame stays
        // on the chart; resuming continues the same timeline.
        var nowMs = _paused
            ? _pausedClockMs
            : _clock.Elapsed.TotalMilliseconds - _pauseAccumMs;
        if (_decoder.TryTakeFrame(nowMs, ref _frameBuffer, out var frameWidth, out var frameHeight, out _)
            && _frameBuffer is not null)
        {
            if (_audioPending)
            {
                _audioPending = false;
                StartAudio();
            }

            _status = $"{Strings.StatusPlaying} {frameWidth}x{frameHeight} → {roi.Value.Width}x{roi.Value.Height}";
            _framesShown++;
            _overlay.Render(
                _frameBuffer,
                frameWidth,
                frameHeight,
                _layout,
                _settings.BackdropAlpha,
                _settings.ShowDebugStatus);
        }
        else if (_decoder.BufferState.Buffering)
        {
            // The read-ahead queue is still filling: showing anything now would be the
            // first frame of a stuttery rollout.
            _status = Strings.StatusBuffering;
        }

        if (_paused)
        {
            _status = Strings.StatusPaused;
        }

        if ((_ticks & 31) == 0)
        {
            UpdateTip(roi);
        }

        LogStats(roi.Value);
    }

    /// <summary>Places the overlay over the chart with whichever backend is active.</summary>
    private void ShowOverlay(ChartRoi roi)
    {
        if (_overlay is null)
        {
            return;
        }

        _overlay.Show(roi.X, roi.Y, roi.Width, roi.Height);
    }

    private void LogHiddenReason(string reason)
    {
        if (reason == _lastHiddenReason)
        {
            return;
        }

        _lastHiddenReason = reason;
        DebugLog.Write("player", "overlay hidden: " + reason);
    }

    /// <summary>One compact line per second: throughput, geometry and play head.</summary>
    private void LogStats(ChartRoi roi)
    {
        if (!DebugLog.Enabled)
        {
            return;
        }

        var now = _clock.ElapsedMilliseconds;
        if (now - _lastStatMilliseconds < 1000)
        {
            return;
        }

        var seconds = Math.Max(1, now - _lastStatMilliseconds) / 1000.0;
        var shown = _framesShown - _framesShownAtLastStat;
        var ticks = _ticks - _ticksAtLastStat;
        _lastStatMilliseconds = now;
        _framesShownAtLastStat = _framesShown;
        _ticksAtLastStat = _ticks;

        var stats = _frameBuffer is null
            ? default
            : FrameStats.Compute(_frameBuffer, _layout.DecodeWidth, _layout.DecodeHeight);

        if (stats.NonZeroRatio < 0.003)
        {
            DebugLog.WriteEvery(
                "mask-faint",
                "player",
                $"mask is almost empty ({stats.NonZeroRatio:P1} of pixels): try a higher edge strength or a brighter source",
                TimeSpan.FromSeconds(5));
        }

        // WindowFromPoint skips WS_EX_TRANSPARENT windows, so it cannot answer "are we on
        // top"; the backend reports its real visibility and window rectangle instead.
        var geometry = _overlay is null
            ? "no overlay"
            : Win32.GetWindowRect(_overlay.Handle, out var rect)
                ? $"win {rect.Width}x{rect.Height}@{rect.Left},{rect.Top}"
                : "win rect failed";

        var buffer = _decoder?.BufferState ?? default;
        DebugLog.Write(
            "player",
            string.Format(
                CultureInfo.InvariantCulture,
                "{0:0.0} fps | {1} frames shown / {2} ticks | chart {3}x{4} | decode {5}x{6} | buf {14}/{15} skip {16} under {17} | pos {7:hh\\:mm\\:ss\\.fff} | mask max {8} mean {9:0.0} nonzero {10:P1} | {11} | {13} | {12}",
                shown / seconds,
                shown,
                ticks,
                roi.Width,
                roi.Height,
                _layout.DecodeWidth,
                _layout.DecodeHeight,
                _decoder?.Position ?? TimeSpan.Zero,
                stats.MaxAlpha,
                stats.MeanAlpha,
                stats.NonZeroRatio,
                _overlay?.WindowStatus ?? "no overlay",
                _paused ? "paused" : _playing ? "playing" : "idle",
                geometry,
                buffer.Buffered,
                buffer.Capacity,
                buffer.Skipped,
                buffer.Underruns));
    }

    private void LogDiagnostics()
    {
        var version = typeof(TrayContext).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? "unknown";

        DebugLog.Write("app", $"TaskmgrVideo {version} on {Environment.OSVersion}");
        DebugLog.Write("app", $"settings: {_settingsPath}");
        DebugLog.Write(
            "app",
            $"video: {_videoPath ?? "(none)"} | fit {_settings.Fit} | style {_settings.Style} | color {_settings.EdgeColor} | strength {_settings.EdgeStrength}");
        DebugLog.Write("app", $"ffmpeg: {_ffmpegPath ?? "(not found)"}");
        DebugLog.Write("app", $"ffprobe: {_ffprobePath ?? "(not found)"}");

        var self = Win32.IsProcessElevated(Environment.ProcessId);
        var taskmgr = _tracker.MainHandle != IntPtr.Zero ? Win32.IsWindowProcessElevated(_tracker.MainHandle) : null;

        DebugLog.Write("app", $"elevated: self={Format(self)} taskmgr={Format(taskmgr)}");

        if (self == false && taskmgr == true)
        {
            // The overlay is a topmost window of a medium-integrity process, so an
            // elevated Taskmgr always paints over it.
            DebugLog.Write("app", "WARNING: Taskmgr runs elevated but we do not; the overlay cannot appear above it");
        }

        static string Format(bool? value) => value switch
        {
            true => "yes",
            false => "no",
            _ => "unknown",
        };

        if (_media is { } media)
        {
            DebugLog.Write(
                "app",
                $"media: {media.Aspect:0.###} aspect, duration {media.Duration?.ToString() ?? "unknown"}");
        }
    }

    /// <summary>Keeps the decode session in sync with the chart geometry and the settings.</summary>
    private void SyncPipeline(ChartRoi roi)
    {
        var aspect = _media?.Aspect ?? 16.0 / 9.0;
        var layout = LayoutMath.Compute(roi.Width, roi.Height, aspect, _settings.Fit);

        if (!_layoutValid || _decoder is null)
        {
            StartDecoder(layout);
            return;
        }

        if (!_decoder.IsRunning)
        {
            return;
        }

        if (LayoutMath.SizeChanged(_layout, layout))
        {
            // Dragging/resizing Taskmgr produces a burst of sizes: wait for a stable
            // one before paying for another FFmpeg process.
            _pendingLayout = layout;
            if (_restartCountdown <= 0)
            {
                _restartCountdown = RestartDelayTicks;
            }
            else if (--_restartCountdown <= 0)
            {
                DebugLog.Write(
                    "player",
                    $"chart resize settled: {roi.Width}x{roi.Height} -> decode {_pendingLayout.DecodeWidth}x{_pendingLayout.DecodeHeight}");
                StartDecoder(_pendingLayout);
            }

            return;
        }

        _restartCountdown = 0;
        _layout = layout;
    }

    private void StartDecoder(LayoutBox layout)
    {
        if (_overlay is null || _ffmpegPath is null)
        {
            return;
        }

        if (string.IsNullOrEmpty(_videoPath) || !File.Exists(_videoPath))
        {
            FailPlayback(Strings.MsgVideoMissing);
            return;
        }

        if (layout.DecodeWidth < 4 || layout.DecodeHeight < 4)
        {
            return;
        }

        var position = _seekTarget ?? (_seekToStart ? TimeSpan.Zero : _decoder?.Position ?? TimeSpan.Zero);
        _seekTarget = null;
        try
        {
            if (_decoder is null)
            {
                _decoder = new FfmpegDecoder(_ffmpegPath);
                _decoder.Ended += OnDecoderEnded;
            }

            _decoder.Start(_settings.ToRequest(
                _videoPath,
                layout.DecodeWidth,
                layout.DecodeHeight,
                position,
                _media?.Duration));

            _layout = layout;
            _pendingLayout = layout;
            _layoutValid = true;
            _restartCountdown = 0;
            _seekToStart = false;
            _problem = "";
            // The audio session is started (or restarted) once the first video frame
            // is on screen, so sound and picture enter together after the prebuffer.
            _audioStart = position;
            _audioPending = true;
            _audio?.Stop();
            _status = Strings.StatusBuffering;
            var buffer = _decoder.BufferState;
            DebugLog.Write(
                "player",
                $"pipeline started: canvas {layout.Width:0}x{layout.Height:0}, decode {layout.DecodeWidth}x{layout.DecodeHeight}, at {position:hh\\:mm\\:ss\\.fff}, prebuffer {buffer.PrebufferTarget} frames, queue {buffer.Capacity}");
        }
        catch (Exception ex)
        {
            FailPlayback(ex.Message);
        }
    }

    private void OnDecoderEnded(DecoderExitKind kind, string message)
    {
        if (kind == DecoderExitKind.Stopped)
        {
            return;
        }

        void Handle()
        {
            if (!_playing)
            {
                return;
            }

            if (kind == DecoderExitKind.EndOfStream)
            {
                StopPlayback();
                return;
            }

            FailPlayback(string.IsNullOrWhiteSpace(message) ? "unknown FFmpeg error" : message);
        }

        if (_sync is not null)
        {
            _sync.Post(_ => Handle(), null);
        }
        else
        {
            Handle();
        }
    }

    private void FailPlayback(string message)
    {
        DebugLog.Write("player", "playback failed: " + message);
        _playing = false;
        _problem = message;
        _audioPending = false;
        _audio?.Stop();
        ResetTransport();
        _layoutValid = false;
        _restartCountdown = 0;
        try
        {
            _decoder?.Stop();
        }
        catch (Exception)
        {
            // ignored
        }

        _overlay?.Hide();
        _status = message;
        SyncMenu();
        UpdateTip();
        _tray?.ShowBalloonTip(4000, Strings.AppName, message, ToolTipIcon.Warning);
    }

    private void TogglePlay()
    {
        if (_playing)
        {
            StopPlayback();
        }
        else
        {
            StartPlayback();
        }
    }

    private void StartPlayback()
    {
        if (_ffmpegPath is null)
        {
            MessageBox.Show(Strings.MsgNoFfmpeg, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (string.IsNullOrEmpty(_videoPath) || !File.Exists(_videoPath))
        {
            if (!ChooseVideo())
            {
                return;
            }
        }

        _playing = true;
        _problem = "";
        _layoutValid = false;
        _restartCountdown = 0;
        _status = Strings.StatusBuffering;
        SyncMenu();
        UpdateTip();
    }

    private void StopPlayback()
    {
        _playing = false;
        _layoutValid = false;
        _restartCountdown = 0;
        _audioPending = false;
        _audio?.Stop();
        ResetTransport();
        try
        {
            _decoder?.Stop();
        }
        catch (Exception)
        {
            // ignored
        }

        _overlay?.Hide();
        _status = Strings.StatusIdle;
        SyncMenu();
        UpdateTip();
    }

    /// <summary>Keyboard hook filter: only the playback keys, only while Taskmgr is in front.</summary>
    private bool OnGlobalKey(int virtualKey)
    {
        if (_e2e is not null || !_playing)
        {
            return false;
        }

        var command = PlayerHotkeys.Map(virtualKey);
        if (command is null || !_tracker.IsForegroundActive())
        {
            return false;
        }

        // Never do the work inside the hook callback: restarting the pipeline can take
        // hundreds of milliseconds and Windows drops slow low-level hooks.
        void Run()
        {
            try
            {
                HandleCommand(command.Value);
            }
            catch (Exception ex)
            {
                FailPlayback(ex.Message);
            }
        }

        if (_sync is not null)
        {
            _sync.Post(_ => Run(), null);
        }
        else
        {
            Run();
        }

        return true;
    }

    /// <summary>Taskmgr went away or lost the foreground: hold the sound with the picture.</summary>
    private void SuspendAudioForHide()
    {
        if (_paused || _audioSuspended || _audio is not { IsActive: true })
        {
            return;
        }

        _audioSuspended = true;
        _audio.Pause();
    }

    /// <summary>
    /// Taskmgr is visible again. The video jumps to the newest buffered frame, so the
    /// audio restarts from that play head instead of continuing from where it paused.
    /// </summary>
    private void ResumeAudioAfterHide()
    {
        if (!_audioSuspended)
        {
            return;
        }

        _audioSuspended = false;
        if (_paused || !_playing || _decoder is null)
        {
            return;
        }

        _audioStart = _decoder.Position;
        _audioPending = true;
        _audio?.Stop();
    }

    private void HandleCommand(PlayerCommand command)
    {
        switch (command)
        {
            case PlayerCommand.TogglePause:
                SetPaused(!_paused);
                break;
            case PlayerCommand.SeekBackward:
                SeekBy(-PlayerHotkeys.SeekSeconds);
                break;
            case PlayerCommand.SeekForward:
                SeekBy(PlayerHotkeys.SeekSeconds);
                break;
            case PlayerCommand.VolumeUp:
            case PlayerCommand.VolumeDown:
                var volume = PlayerHotkeys.AdjustVolume(_volume, command);
                if (volume != _volume)
                {
                    _volume = volume;
                    _audio?.SetVolume(_volume);
                    DebugLog.Write("keys", $"volume {_volume}%{(_muted ? " (muted)" : "")}");
                }

                break;
            case PlayerCommand.ToggleMute:
                _muted = !_muted;
                _audio?.SetMuted(_muted);
                DebugLog.Write("keys", _muted ? "muted" : $"unmuted (volume {_volume}%)");
                break;
        }
    }

    private void SetPaused(bool paused)
    {
        if (paused == _paused)
        {
            return;
        }

        if (paused)
        {
            _pausedClockMs = (long)Math.Round(_clock.Elapsed.TotalMilliseconds - _pauseAccumMs);
            _paused = true;
            _audio?.Pause();
            _status = Strings.StatusPaused;
        }
        else
        {
            _pauseAccumMs = _clock.Elapsed.TotalMilliseconds - _pausedClockMs;
            _paused = false;
            _audio?.Resume();
            _status = Strings.StatusBuffering;
        }

        DebugLog.Write("keys", paused ? "paused" : "resumed");
        UpdateTip();
    }

    private void SeekBy(double deltaSeconds)
    {
        if (_decoder is null || !_layoutValid)
        {
            return;
        }

        var current = _decoder.Position;
        var target = SeekMath.Resolve(current, deltaSeconds, _media?.Duration, _settings.Loop);
        DebugLog.Write("keys", $"seek {current:hh\\:mm\\:ss\\.fff} -> {target:hh\\:mm\\:ss\\.fff}");
        _seekTarget = target;
        // Restart the video decoder at the target; the audio session follows when
        // the first frame of the new position is on screen.
        StartDecoder(_layout);
    }

    private void StartAudio()
    {
        if (_ffmpegPath is null || string.IsNullOrEmpty(_videoPath))
        {
            return;
        }

        _audio ??= new AudioPlayer();
        _audio.Start(
            _ffmpegPath,
            _videoPath,
            _settings.Loop,
            _audioStart,
            _volume,
            _muted,
            _paused,
            _settings.DebugMode);
    }

    private void ResetTransport()
    {
        _paused = false;
        _pauseAccumMs = 0;
        _pausedClockMs = 0;
        _seekTarget = null;
        _audioSuspended = false;
    }

    private bool ChooseVideo()
    {
        using var dialog = new OpenFileDialog
        {
            Title = Strings.TrayChoose,
            Filter = Strings.Chinese
                ? "视频文件|*.mp4;*.mkv;*.mov;*.webm;*.avi;*.gif;*.m4v;*.ts;*.flv|所有文件|*.*"
                : "Video files|*.mp4;*.mkv;*.mov;*.webm;*.avi;*.gif;*.m4v;*.ts;*.flv|All files|*.*",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog() != DialogResult.OK)
        {
            return false;
        }

        _videoPath = dialog.FileName;
        _settings.VideoPath = _videoPath;
        _seekToStart = true;
        Save();
        ProbeMedia();
        _layoutValid = false;
        _problem = "";
        SyncMenu();
        UpdateTip();
        return true;
    }

    private void ChooseFfmpeg()
    {
        using var dialog = new OpenFileDialog
        {
            Title = Strings.TraySetFfmpeg,
            Filter = "ffmpeg|ffmpeg.exe|Executable|*.exe",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog() != DialogResult.OK)
        {
            return;
        }

        _settings.FfmpegPath = dialog.FileName;
        Save();
        LocateFfmpeg();
        DebugLog.Write("app", $"ffmpeg path set to {_ffmpegPath ?? "(not found)"}");
        ReloadPipeline();
        SyncMenu();
        UpdateTip();
    }

    private static void OpenFfmpegDownload()
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://ffmpeg.org/download.html") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not open the browser: {ex}");
        }
    }

    private void LocateFfmpeg()
    {
        _ffmpegPath = FfmpegLocator.FindFfmpeg(_settings.FfmpegPath, AppContext.BaseDirectory);
        var directory = _ffmpegPath is null
            ? AppContext.BaseDirectory
            : Path.GetDirectoryName(_ffmpegPath) ?? AppContext.BaseDirectory;
        _ffprobePath = FfmpegLocator.FindFfprobe(null, directory);
    }

    private void ProbeMedia()
    {
        _media = string.IsNullOrEmpty(_videoPath) || _ffprobePath is null
            ? null
            : MediaProbe.Probe(_ffprobePath, _videoPath, TimeSpan.FromSeconds(5));
    }

    private void ReloadPipeline()
    {
        _layoutValid = false;
        _restartCountdown = 0;
    }

    private void SetLoop(bool loop)
    {
        _settings.Loop = loop;
        Save();
        ReloadPipeline();
        SyncMenu();
    }

    private void SetFit(FitMode fit)
    {
        _settings.Fit = fit;
        Save();
        ReloadPipeline();
        SyncMenu();
    }

    private void SetStyle(EdgeStyle style)
    {
        _settings.Style = style;
        Save();
        ReloadPipeline();
        SyncMenu();
    }

    private void SetEdgeColor(EdgeColor color)
    {
        _settings.EdgeColor = color;
        Save();
        ReloadPipeline();
        SyncMenu();
    }

    private void SetStrength(EdgeStrength strength)
    {
        _settings.EdgeStrength = strength;
        Save();
        ReloadPipeline();
        SyncMenu();
    }

    private void SetBackdrop(Backdrop backdrop)
    {
        _settings.Backdrop = backdrop;
        Save();
        SyncMenu();
    }

    private void SetDebugBorder(bool enabled)
    {
        _settings.ShowDebugStatus = enabled;
        Save();
        SyncMenu();
    }

    private void SetDebugMode(bool enabled)
    {
        _settings.DebugMode = enabled;
        Save();

        try
        {
            if (enabled)
            {
                OpenLogWindow();
                DebugLog.Write("app", "debug log enabled");
                LogDiagnostics();

                // The running FFmpeg process was started quiet; rebuild it with -loglevel info.
                if (_playing && _layoutValid)
                {
                    DebugLog.Write("player", "restarting pipeline to pick up verbose FFmpeg logging");
                    StartDecoder(_layout);
                }
            }
            else
            {
                DebugLog.Enabled = false;
                _logWindow?.Hide();
            }
        }
        finally
        {
            SyncMenu();
        }
    }

    private void OpenLogWindow()
    {
        DebugLog.Enabled = true;
        _logWindow ??= new LogWindow();
        if (!_logWindow.Visible)
        {
            // Top-right corner of the primary screen, clear of the Taskmgr window.
            var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1024, 768);
            if (_logWindow.Bounds.IsEmpty || !_logWindow.Visible)
            {
                _logWindow.Location = new Point(
                    Math.Max(area.Left + 20, area.Right - _logWindow.Width - 20),
                    area.Top + 20);
            }

            _logWindow.Show();
        }

        _logWindow.BringToFront();
    }

    private void RelabelBackend()
    {
        if (_gdiBackendItem is not null)
        {
            _gdiBackendItem.Text = Strings.BackendName(OverlayBackend.Gdi);
        }

        if (_d2dBackendItem is not null)
        {
            _d2dBackendItem.Text = Strings.BackendName(OverlayBackend.Direct2D);
        }
    }

    private void SetBackend(OverlayBackend backend)
    {
        if (_settings.Backend == backend)
        {
            return;
        }

        _settings.Backend = backend;
        Save();
        DebugLog.Write("overlay", $"switching backend to {backend} (was {_overlay?.GetType().Name ?? "null"})");
        var wasPlaying = _playing;
        _playing = false;
        _layoutValid = false;
        try
        {
            _decoder?.Stop();
        }
        catch (Exception)
        {
            // ignored
        }

        _overlay?.Dispose();
        try
        {
            _overlay = OverlayFactory.Create(backend, _tracker.ChartHandle);
        }
        catch (Exception ex)
        {
            FailPlayback(ex.Message);
            return;
        }

        DebugLog.Write("overlay", $"backend ready: {_overlay.WindowStatus}");
        if (wasPlaying)
        {
            StartPlayback();
        }

        SyncMenu();
    }

    /// <summary>
    /// Paints a solid block through the exact same overlay path for three seconds. If
    /// nothing shows up, the window layer is at fault; if it shows, the mask is just faint.
    /// </summary>
    private void RunSelfTest()
    {
        _selfTestUntil = DateTime.UtcNow.AddSeconds(3);
        _selfTestProbeAt = DateTime.UtcNow.AddMilliseconds(800);
        DebugLog.Write("overlay", "self-test: solid block for 3 s");
    }

    /// <summary>
    /// Reads the desktop back under the overlay while the self-test block is up. If the
    /// pixels are there, the window layer works and the mask is the only suspect; if they
    /// are not, the z-order report says whether Taskmgr sits above us.
    /// </summary>
    private void ProbeSelfTest(ChartRoi roi)
    {
        if (_overlay is null)
        {
            return;
        }

        var (r, g, b) = EdgeTuning.Rgb(_settings.EdgeColor);
        var x = roi.X;
        var y = roi.Y;

        var ok = ScreenProbe.TrySample(
            x,
            y,
            roi.Width,
            roi.Height,
            r,
            g,
            b,
            out var avgR,
            out var avgG,
            out var avgB,
            out var match,
            out var error);

        var (mine, taskmgr) = ScreenProbe.ZOrderRank(_overlay.Handle, roi.MainHwnd);
        var taskmgrTopmost = roi.MainHwnd != IntPtr.Zero
            && (Win32.GetWindowLongPtr(roi.MainHwnd, Win32.GwlExStyle).ToInt64() & Win32.WsExTopmost) != 0;

        DebugLog.Write(
            "probe",
            ok
                ? $"screen under overlay: match {match:0.0}% (want {r},{g},{b}, got {avgR},{avgG},{avgB}) | z-order me #{mine} taskmgr #{taskmgr} | taskmgr topmost={taskmgrTopmost} | dpi {Win32.GetDpiForWindow(roi.MainHwnd)} | overlay {_overlay.WindowStatus}"
                : $"screen probe failed: {error} | z-order me #{mine} taskmgr #{taskmgr} | taskmgr topmost={taskmgrTopmost}");
    }

    /// <summary>
    /// A topmost overlay loses to Taskmgr whenever Taskmgr is raised inside the topmost
    /// band (its own "always on top" option, or a re-activation). Re-assert ours.
    /// </summary>
    private void KeepAboveTaskmgr(ChartRoi roi)
    {
        if (_overlay is null || _overlay.Handle == IntPtr.Zero)
        {
            return;
        }

        if (DateTime.UtcNow < _nextZOrderCheck)
        {
            return;
        }

        _nextZOrderCheck = DateTime.UtcNow.AddSeconds(1);
        var (mine, taskmgr) = ScreenProbe.ZOrderRank(_overlay.Handle, roi.MainHwnd);
        if (mine < 0 || taskmgr < 0)
        {
            return;
        }

        if (taskmgr < mine)
        {
            var raised = Win32.SetWindowPos(
                _overlay.Handle,
                Win32.HwndTopmost,
                0,
                0,
                0,
                0,
                Win32.SwpNoMove | Win32.SwpNoSize | Win32.SwpNoActivate);
            DebugLog.WriteEvery(
                "zorder-raise",
                "overlay",
                $"Taskmgr was above the overlay (me #{mine}, Taskmgr #{taskmgr}); re-raised={raised}",
                TimeSpan.FromSeconds(10));
        }
    }

    private void DrawSelfTest(ChartRoi roi)
    {
        if (_overlay is null)
        {
            return;
        }

        var width = Math.Max(4, roi.Width);
        var height = Math.Max(4, roi.Height);
        if (_selfTestFrame is null || _selfTestFrame.Length != width * height * 4)
        {
            _selfTestFrame = new byte[width * height * 4];
            var (r, g, b) = EdgeTuning.Rgb(_settings.EdgeColor);
            for (var i = 0; i < _selfTestFrame.Length; i += 4)
            {
                _selfTestFrame[i] = b;
                _selfTestFrame[i + 1] = g;
                _selfTestFrame[i + 2] = r;
                _selfTestFrame[i + 3] = 255;
            }
        }

        _overlay.Render(
            _selfTestFrame,
            width,
            height,
            new LayoutBox(width, height, 0f, 0f, width, height),
            _settings.BackdropAlpha,
            _settings.ShowDebugStatus);
    }

    private void RestartElevated()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath ?? "TaskmgrVideo.exe")
            {
                UseShellExecute = true,
                Verb = "runas",
            });
            ExitPlayer();
        }
        catch (Exception ex)
        {
            DebugLog.Write("app", "elevated restart failed: " + ex.Message);
            MessageBox.Show(Strings.MsgElevationFailed, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>Dumps what the overlay backend actually composited, for bug reports.</summary>
    private void SaveFrame()
    {
        if (_overlay is null)
        {
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Title = Strings.TraySaveFrame,
            Filter = "PNG image|*.png",
            FileName = $"TaskmgrVideo-frame-{DateTime.Now:yyyyMMdd-HHmmss}.png",
        };

        if (dialog.ShowDialog() != DialogResult.OK)
        {
            return;
        }

        var ok = _overlay.TrySaveFrame(dialog.FileName);
        DebugLog.Write(
            "overlay",
            ok ? $"frame saved: {dialog.FileName}" : "this backend cannot export a frame (Direct2D keeps it on the GPU)");

        if (!ok)
        {
            MessageBox.Show(
                Strings.MsgFrameNotSaved,
                Strings.AppName,
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
    }

    private void SetLanguage(Language language)
    {
        _settings.Language = language;
        Strings.Apply(language);
        Save();
        ApplyStrings();
        SyncMenu();
        UpdateTip();
    }

    private void Save() => _settings.Save(_settingsPath);

    private void UpdateTip(ChartRoi? roi = null)
    {
        string tip;
        if (_ffmpegPath is null)
        {
            tip = $"{Strings.AppName} · {Strings.StatusNoFfmpeg}";
        }
        else if (!string.IsNullOrEmpty(_problem))
        {
            tip = $"{Strings.AppName} · {_problem}";
        }
        else if (!_playing)
        {
            tip = $"{Strings.AppName} · {Strings.StatusIdle}";
        }
        else if (roi is null)
        {
            tip = $"{Strings.AppName} · {Strings.StatusWaitingChart}";
        }
        else
        {
            tip = $"{Strings.AppName} · {_status}";
        }

        if (_tray is not null)
        {
            _tray.Text = tip.Length <= 63 ? tip : tip[..60] + "…";
        }

        if (_statusItem is not null)
        {
            var details = new List<string> { _status };
            if (_videoPath is not null)
            {
                details.Add(Path.GetFileName(_videoPath));
            }

            if (_decoder is { IsRunning: true })
            {
                details.Add($"{_layout.DecodeWidth}x{_layout.DecodeHeight}");
            }

            _statusItem.Text = $"{Strings.TrayStatus}: {string.Join(" · ", details)}";
        }
    }

    private static Icon LoadIcon()
    {
        try
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path))
            {
                var icon = Icon.ExtractAssociatedIcon(path);
                if (icon is not null)
                {
                    return icon;
                }
            }
        }
        catch (Exception)
        {
            // fall through
        }

        return SystemIcons.Application;
    }

    private void ExitPlayer()
    {
        _timer.Stop();
        _e2eTimer?.Stop();
        _e2eTimer?.Dispose();
        _e2eTimer = null;
        StopPlayback();

        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }

        _keys?.Dispose();
        _keys = null;
        _audio?.Dispose();
        _audio = null;
        _decoder?.Dispose();
        _decoder = null;

        if (_logWindow is not null)
        {
            // LogWindow cancels user closes and only hides, so force the real teardown.
            _logWindow.Dispose();
            _logWindow = null;
        }

        _overlay?.Dispose();
        _overlay = null;

        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer?.Dispose();
            _tray?.Dispose();
            _keys?.Dispose();
            _audio?.Dispose();
            _decoder?.Dispose();
            _overlay?.Dispose();
        }

        base.Dispose(disposing);
    }
}