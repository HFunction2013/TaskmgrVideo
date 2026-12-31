using System.Diagnostics;
using System.Runtime.InteropServices;
using TaskmgrVideo.Logic;

namespace TaskmgrVideo.App;

/// <summary>
/// Plays the audio track of the current video. A second FFmpeg process emits
/// signed 16-bit stereo PCM on stdout; this class applies the software volume and
/// streams the blocks to the default waveOut device. Any failure (no audio stream,
/// no output device) only disables audio — video playback is never interrupted.
/// </summary>
internal sealed class AudioPlayer : IDisposable
{
    private const uint WaveMapper = 0xFFFFFFFF;
    private const uint CallbackEvent = 0x00050000;
    private const int BufferCount = 5;
    private const int BufferMilliseconds = 60;
    private const int BufferBytes = AudioArguments.BytesPerSecond * BufferMilliseconds / 1000;

    private const uint WhdrDone = 0x00000001;

    private static readonly int HeaderLengthOffset =
        (int)Marshal.OffsetOf<WaveHeader>(nameof(WaveHeader.BufferLength));

    private static readonly int HeaderFlagsOffset =
        (int)Marshal.OffsetOf<WaveHeader>(nameof(WaveHeader.Flags));

    private readonly object _gate = new();
    private int _volume = 100;
    private volatile bool _muted;
    private volatile bool _running;
    private Process? _process;
    private Thread? _reader;
    private IntPtr _waveOut;
    private IntPtr _event;
    private IntPtr _data;
    private IntPtr[] _headers = Array.Empty<IntPtr>();
    private bool[] _submitted = Array.Empty<bool>();
    private int _nextHeader;
    private string _lastError = "";

    public bool IsActive => _running;

    public void SetVolume(int volume) => _volume = Math.Clamp(volume, 0, 100);

    public void SetMuted(bool muted) => _muted = muted;

    public void Pause()
    {
        var waveOut = _waveOut;
        if (waveOut != IntPtr.Zero)
        {
            _ = waveOutPause(waveOut);
        }
    }

    public void Resume()
    {
        var waveOut = _waveOut;
        if (waveOut != IntPtr.Zero)
        {
            _ = waveOutRestart(waveOut);
        }
    }

    /// <summary>Starts (or restarts) the audio session at <paramref name="start"/>.</summary>
    public void Start(
        string ffmpegPath,
        string inputPath,
        bool loop,
        TimeSpan start,
        int volume,
        bool muted,
        bool paused,
        bool debug)
    {
        Stop();
        _volume = Math.Clamp(volume, 0, 100);
        _muted = muted;
        _lastError = "";

        if (!OpenDevice())
        {
            DebugLog.Write("audio", "audio disabled: " + (string.IsNullOrEmpty(_lastError) ? "no output device" : _lastError));
            return;
        }

        Process? process = null;
        try
        {
            var startInfo = new ProcessStartInfo(ffmpegPath)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            var arguments = AudioArguments.Build(new AudioRequest
            {
                InputPath = inputPath,
                Loop = loop,
                Start = start,
                Debug = debug,
            });
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            process = new Process { StartInfo = startInfo };
            process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data))
                {
                    _lastError = e.Data;
                }
            };
            if (!process.Start())
            {
                process.Dispose();
                CloseDevice();
                return;
            }

            process.BeginErrorReadLine();
            _process = process;
            _running = true;
            if (paused)
            {
                _ = waveOutPause(_waveOut);
            }

            var stream = process.StandardOutput.BaseStream;
            var reader = new Thread(() => ReadLoop(stream))
            {
                IsBackground = true,
                Name = "TaskmgrVideo.audio.reader",
            };
            _reader = reader;
            reader.Start();
            DebugLog.Write("audio", $"audio started at {start:hh\\:mm\\:ss\\.fff} (volume {_volume}%{(_muted ? ", muted" : "")})");
        }
        catch (Exception ex)
        {
            DebugLog.Write("audio", "audio failed to start: " + ex.Message);
            try
            {
                process?.Kill(entireProcessTree: true);
                process?.Dispose();
            }
            catch (Exception)
            {
                // ignored
            }

            CloseDevice();
        }
    }

    public void Stop()
    {
        _running = false;
        var process = _process;
        _process = null;
        try
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception)
        {
            // raced with natural exit
        }

        var waveOut = _waveOut;
        if (waveOut != IntPtr.Zero)
        {
            _ = waveOutReset(waveOut);
        }

        var reader = _reader;
        _reader = null;
        if (reader is not null && Thread.CurrentThread.ManagedThreadId != reader.ManagedThreadId)
        {
            reader.Join(600);
        }

        CloseDevice();

        try
        {
            process?.Dispose();
        }
        catch (Exception)
        {
            // ignored
        }
    }

    private void ReadLoop(Stream stream)
    {
        var chunk = new byte[BufferBytes];
        try
        {
            while (_running)
            {
                var filled = ReadChunk(stream, chunk, BufferBytes);
                if (filled <= 0)
                {
                    break;
                }

                PcmGain.Apply(chunk, 0, filled, PcmGain.Factor(_volume, _muted));
                var index = AcquireHeader();
                if (index < 0)
                {
                    break;
                }

                var header = _headers[index];
                Marshal.Copy(chunk, 0, IntPtr.Add(_data, index * BufferBytes), filled);
                Marshal.WriteInt32(header, HeaderLengthOffset, filled);
                var flags = Marshal.ReadInt32(header, HeaderFlagsOffset);
                Marshal.WriteInt32(header, HeaderFlagsOffset, flags & ~(int)WhdrDone);
                var result = waveOutWrite(_waveOut, header, (uint)Marshal.SizeOf<WaveHeader>());
                _submitted[index] = true;
                if (result != 0)
                {
                    DebugLog.Write("audio", $"waveOutWrite failed: {result}");
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Pipe closed during teardown or FFmpeg exited early.
        }
        catch (Exception ex)
        {
            DebugLog.Write("audio", "audio reader failed: " + ex.Message);
        }

        if (!_running)
        {
            // Stop() owns the teardown.
            return;
        }

        // Natural end of stream: let the queued blocks finish (at most ~0.4 s).
        DrainQueued(TimeSpan.FromMilliseconds(700));
        _running = false;
        var detail = string.IsNullOrEmpty(_lastError) ? "no audio stream" : _lastError;
        DebugLog.Write("audio", "audio stream ended (" + detail + ")");
    }

    private void DrainQueued(TimeSpan timeout)
    {
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            var busy = false;
            for (var i = 0; i < BufferCount; i++)
            {
                if (_submitted[i] && (Marshal.ReadInt32(_headers[i], HeaderFlagsOffset) & (int)WhdrDone) == 0)
                {
                    busy = true;
                    break;
                }
            }

            if (!busy)
            {
                return;
            }

            Thread.Sleep(10);
        }
    }

    private int AcquireHeader()
    {
        while (_running)
        {
            for (var k = 0; k < BufferCount; k++)
            {
                var i = (_nextHeader + k) % BufferCount;
                if (!_submitted[i])
                {
                    _nextHeader = (i + 1) % BufferCount;
                    return i;
                }

                var flags = Marshal.ReadInt32(_headers[i], HeaderFlagsOffset);
                if ((flags & (int)WhdrDone) != 0)
                {
                    _nextHeader = (i + 1) % BufferCount;
                    return i;
                }
            }

            _ = WaitForSingleObject(_event, 50);
        }

        return -1;
    }

    private bool OpenDevice()
    {
        lock (_gate)
        {
            _event = CreateEvent(IntPtr.Zero, false, false, null);
            if (_event == IntPtr.Zero)
            {
                return false;
            }

            var format = new WaveFormatEx
            {
                FormatTag = 1, // WAVE_FORMAT_PCM
                Channels = (ushort)AudioArguments.Channels,
                SamplesPerSec = AudioArguments.SampleRate,
                AvgBytesPerSec = AudioArguments.BytesPerSecond,
                BlockAlign = (ushort)(AudioArguments.Channels * AudioArguments.BytesPerSample),
                BitsPerSample = (ushort)(AudioArguments.BytesPerSample * 8),
                Size = 0,
            };

            var result = waveOutOpen(out _waveOut, WaveMapper, ref format, _event, IntPtr.Zero, CallbackEvent);
            if (result != 0)
            {
                _waveOut = IntPtr.Zero;
                _lastError = $"waveOutOpen error {result}";
                return false;
            }

            _data = Marshal.AllocHGlobal(BufferBytes * BufferCount);
            var headerSize = Marshal.SizeOf<WaveHeader>();
            _headers = new IntPtr[BufferCount];
            _submitted = new bool[BufferCount];
            for (var i = 0; i < BufferCount; i++)
            {
                var header = Marshal.AllocHGlobal(headerSize);
                var native = new WaveHeader
                {
                    Data = IntPtr.Add(_data, i * BufferBytes),
                    BufferLength = BufferBytes,
                };
                Marshal.StructureToPtr(native, header, false);
                var prepared = waveOutPrepareHeader(_waveOut, header, (uint)headerSize);
                if (prepared != 0)
                {
                    Marshal.FreeHGlobal(header);
                    for (var j = 0; j < i; j++)
                    {
                        _ = waveOutUnprepareHeader(_waveOut, _headers[j], (uint)headerSize);
                        Marshal.FreeHGlobal(_headers[j]);
                    }

                    _headers = Array.Empty<IntPtr>();
                    CloseDevice();
                    _lastError = $"waveOutPrepareHeader error {prepared}";
                    return false;
                }

                _headers[i] = header;
            }

            _nextHeader = 0;
            return true;
        }
    }

    private void CloseDevice()
    {
        if (_waveOut == IntPtr.Zero && _event == IntPtr.Zero)
        {
            return;
        }

        var waveOut = _waveOut;
        _waveOut = IntPtr.Zero;
        if (waveOut != IntPtr.Zero)
        {
            var headerSize = Marshal.SizeOf<WaveHeader>();
            foreach (var header in _headers)
            {
                if (header != IntPtr.Zero)
                {
                    _ = waveOutUnprepareHeader(waveOut, header, (uint)headerSize);
                    Marshal.FreeHGlobal(header);
                }
            }

            _ = waveOutClose(waveOut);
        }

        _headers = Array.Empty<IntPtr>();
        _submitted = Array.Empty<bool>();
        if (_data != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_data);
            _data = IntPtr.Zero;
        }

        if (_event != IntPtr.Zero)
        {
            CloseHandle(_event);
            _event = IntPtr.Zero;
        }
    }

    private static int ReadChunk(Stream stream, byte[] buffer, int want)
    {
        var filled = 0;
        while (filled < want)
        {
            var read = stream.Read(buffer, filled, want - filled);
            if (read <= 0)
            {
                break;
            }

            filled += read;
        }

        return filled;
    }

    public void Dispose() => Stop();

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public IntPtr Data;
        public int BufferLength;
        public int BytesRecorded;
        public IntPtr User;
        public int Flags;
        public int Loops;
        public IntPtr Next;
        public IntPtr Reserved;
    }

    [DllImport("winmm.dll", SetLastError = true)]
    private static extern int waveOutOpen(
        out IntPtr waveOut, uint deviceId, ref WaveFormatEx format, IntPtr callback, IntPtr instance, uint flags);

    [DllImport("winmm.dll")]
    private static extern int waveOutPrepareHeader(IntPtr waveOut, IntPtr header, uint size);

    [DllImport("winmm.dll")]
    private static extern int waveOutWrite(IntPtr waveOut, IntPtr header, uint size);

    [DllImport("winmm.dll")]
    private static extern int waveOutUnprepareHeader(IntPtr waveOut, IntPtr header, uint size);

    [DllImport("winmm.dll")]
    private static extern int waveOutReset(IntPtr waveOut);

    [DllImport("winmm.dll")]
    private static extern int waveOutPause(IntPtr waveOut);

    [DllImport("winmm.dll")]
    private static extern int waveOutRestart(IntPtr waveOut);

    [DllImport("winmm.dll")]
    private static extern int waveOutClose(IntPtr waveOut);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateEvent(IntPtr attributes, bool manualReset, bool initialState, string? name);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
