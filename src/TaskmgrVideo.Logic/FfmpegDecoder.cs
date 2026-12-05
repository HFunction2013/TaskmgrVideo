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
/// Runs one FFmpeg process per playback session and keeps the newest decoded frame
/// available to the renderer. All frames are converted to premultiplied BGRA here so
/// the UI thread only has to memcpy into a Direct2D bitmap.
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
    private byte[]? _front;
    private int _frameWidth;
    private int _frameHeight;
    private long _version;
    private long _framesRead;
    private bool _disposed;
    private bool _firstFrameLogged;

    public FfmpegDecoder(string ffmpegPath) => _ffmpegPath = ffmpegPath;

    /// <summary>Raised once when the session stops producing frames.</summary>
    public event Action<DecoderExitKind, string>? Ended;

    public bool IsRunning => _running;

    public string LastError { get; private set; } = "";

    /// <summary>Estimated play head inside the source file.</summary>
    public TimeSpan Position
    {
        get
        {
            var request = _request;
            if (request is null || request.Fps <= 0)
            {
                return TimeSpan.Zero;
            }

            var seconds = Interlocked.Read(ref _framesRead) / (double)request.Fps;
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

        LastError = "";
        _request = request;
        _firstFrameLogged = false;
        Interlocked.Exchange(ref _framesRead, 0);
        _frameWidth = request.Width;
        _frameHeight = request.Height;
        _running = true;
        _process = process;

        var frameBytes = FfmpegArguments.FrameBytes(request);
        var converter = new FrameConverter(
            request.Style,
            request.EdgeColor,
            request.EdgeGain);

        _stderrPump = new Thread(() => PumpStderr(process))
        {
            IsBackground = true,
            Name = "TaskmgrVideo.ffmpeg.stderr",
        };
        _stderrPump.Start();

        _reader = new Thread(() => ReadFrames(process, request, frameBytes, converter))
        {
            IsBackground = true,
            Name = "TaskmgrVideo.ffmpeg.reader",
        };
        _reader.Start();
    }

    /// <summary>
    /// Copies the newest frame if it is newer than <paramref name="sinceVersion"/>.
    /// The copy happens under the publish lock so the producer never overwrites it.
    /// </summary>
    public bool TryCopyLatest(
        long sinceVersion,
        ref byte[]? buffer,
        out int width,
        out int height,
        out long version)
    {
        lock (_gate)
        {
            if (_front is null || _version == sinceVersion)
            {
                width = 0;
                height = 0;
                version = sinceVersion;
                return false;
            }

            if (buffer is null || buffer.Length < _front.Length)
            {
                buffer = new byte[_front.Length];
            }

            Buffer.BlockCopy(_front, 0, buffer, 0, _front.Length);
            width = _frameWidth;
            height = _frameHeight;
            version = _version;
            return true;
        }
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

    private void ReadFrames(Process process, DecodeRequest request, int frameBytes, FrameConverter converter)
    {
        var width = request.Width;
        var height = request.Height;
        var source = new byte[frameBytes];
        var bufferA = new byte[width * height * 4];
        var bufferB = new byte[bufferA.Length];
        var target = bufferA;
        byte[]? lastPublished = null;

        try
        {
            var stream = process.StandardOutput.BaseStream;
            while (_running)
            {
                if (lastPublished is not null && ReferenceEquals(target, lastPublished))
                {
                    target = ReferenceEquals(target, bufferA) ? bufferB : bufferA;
                }

                if (!ReadExactly(stream, source))
                {
                    break;
                }

                converter.Convert(source, target);
                lock (_gate)
                {
                    _front = target;
                    _frameWidth = width;
                    _frameHeight = height;
                    _version++;
                }

                if (!_firstFrameLogged)
                {
                    _firstFrameLogged = true;
                    DebugLog.Write("decode", $"first frame received ({width}x{height})");
                }

                lastPublished = target;
                Interlocked.Increment(ref _framesRead);
                target = ReferenceEquals(target, bufferA) ? bufferB : bufferA;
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

        if (!_running)
        {
            // Stop() owns the teardown and the event.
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