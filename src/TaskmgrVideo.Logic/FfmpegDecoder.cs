using System.Diagnostics;

namespace TaskmgrVideo.Logic;

public enum DecoderExitKind
{
    /// <summary>Stopped by the host on purpose.</summary>
    Stopped,

    /// <summary>No -stream_loop and the file reached its end.</summary>
    EndOfStream,

    /// <summary>FFmpeg bailed out (missing codec, unreadable file, ...).</summary>
    Error,
}

/// <summary>
/// Runs one FFmpeg process per playback session. FFmpeg decodes ahead as fast as it
/// can into a <see cref="FrameBuffer"/> (no real-time pacing), and the UI timer takes
/// the frame that is due on the wall clock, so decode jitter and slow frames are
/// absorbed by the queue instead of showing up as stutter. All frames are converted
/// to premultiplied BGRA here so the UI thread only has to memcpy into a Direct2D
/// bitmap.
/// </summary>
public sealed class FfmpegDecoder : IDisposable
{
    private readonly string _ffmpegPath;
    private readonly object _gate = new();
    private readonly Queue<string> _stderr = new();

    private Process? _process;
    private Thread? _reader;
    private Thread? _stderrPump;
    private volatile bool _running;
    private DecodeRequest? _request;
    private FrameBuffer? _buffer;
    private int _frameWidth;
    private int _frameHeight;
    private long _framesRead;
    private long _presentedFrames;
    private bool _disposed;
    private bool _firstFrameLogged;

    public FfmpegDecoder(string ffmpegPath) => _ffmpegPath = ffmpegPath;

    /// <summary>Raised once when the session stops producing frames.</summary>
    public event Action<DecoderExitKind, string>? Ended;

    public bool IsRunning => _running;

    public string LastError { get; private set; } = "";

    /// <summary>Queue depth, skipped frames, underruns, ... of the read-ahead buffer.</summary>
    public FrameBufferState BufferState => _buffer?.State ?? default;

    /// <summary>Estimated play head inside the source file (frames actually shown).</summary>
    public TimeSpan Position
    {
        get
        {
            var request = _request;
            if (request is null || request.Fps <= 0)
            {
                return TimeSpan.Zero;
            }

            var seconds = Interlocked.Read(ref _presentedFrames) / (double)request.Fps;
            var position = request.Start + TimeSpan.FromSeconds(seconds);
            var duration = request.Duration;
            if (duration is { Ticks: > 0 } && position > duration.Value && duration.Value.TotalSeconds > 0)
            {
                var remainder = position.TotalSeconds % duration.Value.TotalSeconds;
                position = TimeSpan.FromSeconds(remainder);
            }

            return position;
        }
    }

    public void Start(DecodeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!File.Exists(request.InputPath))
        {
            throw new FileNotFoundException("Video file not found.", request.InputPath);
        }

        Stop();

        var startInfo = new ProcessStartInfo(_ffmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        var arguments = FfmpegArguments.Build(request);
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        DebugLog.Write("ffmpeg", $"start {request.Width}x{request.Height}@{request.Fps} {request.Style} {request.EdgeColor}");
        DebugLog.Write("ffmpeg", _ffmpegPath + " " + string.Join(' ', arguments));

        var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException("FFmpeg process could not be started.");
        }

        lock (_gate)
        {
            _stderr.Clear();
        }

        var frameBytes = FfmpegArguments.FrameBytes(request);
        var outputBytes = request.Width * request.Height * 4;
        var buffer = new FrameBuffer(request.Fps, outputBytes);
        var converter = new FrameConverter(
            request.Style,
            request.EdgeColor,
            request.EdgeGain);

        LastError = "";
        _request = request;
        _buffer = buffer;
        _firstFrameLogged = false;
        Interlocked.Exchange(ref _framesRead, 0);
        Interlocked.Exchange(ref _presentedFrames, 0);
        _frameWidth = request.Width;
        _frameHeight = request.Height;
        _running = true;
        _process = process;

        _stderrPump = new Thread(() => PumpStderr(process))
        {
            IsBackground = true,
            Name = "TaskmgrVideo.ffmpeg.stderr",
        };
        _stderrPump.Start();

        _reader = new Thread(() => ReadFrames(process, request, frameBytes, outputBytes, converter, buffer))
        {
            IsBackground = true,
            Name = "TaskmgrVideo.ffmpeg.reader",
        };
        _reader.Start();
    }

    /// <summary>
    /// Copies the frame that is due at <paramref name="nowMilliseconds"/> (a monotonic
    /// clock) into <paramref name="buffer"/>. Returns false while the prebuffer is
    /// still filling or when no new frame is due yet.
    /// </summary>
    public bool TryTakeFrame(
        double nowMilliseconds,
        ref byte[]? buffer,
        out int width,
        out int height,
        out long sequence)
    {
        sequence = -1;
        width = _frameWidth;
        height = _frameHeight;

        var frames = _buffer;
        if (frames is null || !frames.TryTake(nowMilliseconds, ref buffer, out sequence))
        {
            return false;
        }

        Interlocked.Exchange(ref _presentedFrames, sequence + 1);
        return true;
    }

    public void Stop()
    {
        if (!_running && _process is null)
        {
            return;
        }

        _running = false;
        var process = _process;
        _process = null;
        _request = null;
        var buffer = _buffer;
        _buffer = null;
        buffer?.Abort();

        try
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception)
        {
            // Raced with natural exit.
        }

        // Stop() can be reached from the reader thread itself (decode failure path).
        if (_reader is not null && Thread.CurrentThread.ManagedThreadId != _reader.ManagedThreadId)
        {
            _reader.Join(500);
        }

        if (_stderrPump is not null && Thread.CurrentThread.ManagedThreadId != _stderrPump.ManagedThreadId)
        {
            _stderrPump.Join(200);
        }
        _reader = null;
        _stderrPump = null;

        try
        {
            process?.Dispose();
        }
        catch (Exception)
        {
            // ignore
        }

        Ended?.Invoke(DecoderExitKind.Stopped, "");
    }

    private void ReadFrames(
        Process process,
        DecodeRequest request,
        int frameBytes,
        int outputBytes,
        FrameConverter converter,
        FrameBuffer frames)
    {
        var width = request.Width;
        var height = request.Height;
        var source = new byte[frameBytes];

        try
        {
            var stream = process.StandardOutput.BaseStream;
            while (_running)
            {
                if (!ReadExactly(stream, source))
                {
                    break;
                }

                // Lease first: while the queue is full this blocks, FFmpeg blocks on the
                // pipe write, and no CPU is wasted on frames nobody could show.
                var target = frames.Lease(outputBytes);
                converter.Convert(source, target);
                if (!frames.Push(target))
                {
                    break;
                }

                if (!_firstFrameLogged)
                {
                    _firstFrameLogged = true;
                    DebugLog.Write("decode", $"first frame received ({width}x{height})");
                }

                Interlocked.Increment(ref _framesRead);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            if (_running)
            {
                LastError = ex.Message;
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }

        // No more frames will arrive: this also starts playback on a short clip that
        // never reached the prebuffer size.
        frames.Complete();

        if (!_running)
        {
            // Stop() owns the teardown and the event.
            return;
        }

        // Non-looping clip: let the UI play out what is still buffered before the
        // playback is declared finished.
        frames.WaitDrained(TimeSpan.FromSeconds(2));
        if (!_running)
        {
            return;
        }

        _running = false;
        var exitCode = -1;
        try
        {
            if (!process.WaitForExit(200))
            {
                process.Kill(entireProcessTree: true);
            }

            exitCode = process.HasExited ? process.ExitCode : -1;
        }
        catch (Exception)
        {
            // ignore
        }

        DebugLog.Write("decode", $"stream ended after {Interlocked.Read(ref _framesRead)} frames (exit {exitCode})");

        var tail = StderrTail();
        if (string.IsNullOrEmpty(LastError) && !string.IsNullOrEmpty(tail))
        {
            LastError = tail;
        }

        var kind = exitCode == 0 ? DecoderExitKind.EndOfStream : DecoderExitKind.Error;
        if (kind == DecoderExitKind.Error && string.IsNullOrEmpty(LastError))
        {
            LastError = $"FFmpeg exited with code {exitCode}.";
        }

        Ended?.Invoke(kind, LastError);
    }

    private void PumpStderr(Process process)
    {
        try
        {
            var reader = process.StandardError;
            while (_running && reader.ReadLine() is { } line)
            {
                lock (_gate)
                {
                    _stderr.Enqueue(line);
                    while (_stderr.Count > 24)
                    {
                        _stderr.Dequeue();
                    }
                }

                DebugLog.Write("ffmpeg", line);
            }
        }
        catch (Exception)
        {
            // Pipe closed during teardown.
        }
    }

    private string StderrTail()
    {
        lock (_gate)
        {
            return string.Join(" | ", _stderr);
        }
    }

    private static bool ReadExactly(Stream stream, byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = stream.Read(buffer, offset, buffer.Length - offset);
            if (read <= 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }
}