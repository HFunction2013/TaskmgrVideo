namespace TaskmgrVideo.Logic;

/// <summary>Snapshot of <see cref="FrameBuffer"/> for logs and the debug window.</summary>
public readonly record struct FrameBufferState(
    int Buffered,
    int PrebufferTarget,
    int Capacity,
    bool Buffering,
    bool Starved,
    long Produced,
    long Presented,
    long Skipped,
    long Underruns);

/// <summary>
/// Read-ahead buffer between FFmpeg (producer) and the UI timer (consumer).
///
/// FFmpeg is no longer paced to real time: it decodes and filters as fast as it
/// can and pushes frames here until the queue is full, then blocks in
/// <see cref="Push"/> (which in turn blocks FFmpeg on the pipe write). The
/// consumer asks for the frame that is due on a wall clock at the target frame
/// rate, after a prebuffer has been collected, so short decode hiccups are
/// absorbed instead of showing up as stutter.
///
/// When the producer falls behind, the clock holds at the newest available frame
/// (playback slows down a little) instead of skipping frames. When the consumer
/// falls behind, stale frames are skipped to stay on schedule.
/// </summary>
public sealed class FrameBuffer
{
    /// <summary>Decoded before the first frame is shown.</summary>
    public const int DefaultPrebufferMilliseconds = 500;

    /// <summary>Queue depth; beyond this the producer blocks on the pipe.</summary>
    public const int DefaultCapacityMilliseconds = 1000;

    /// <summary>Upper bound on queued pixel data regardless of the time budget.</summary>
    public const int DefaultMaxBytes = 64 * 1024 * 1024;

    private readonly object _gate = new();
    private readonly Queue<byte[]> _queue = new();
    private readonly Stack<byte[]> _free = new();

    private readonly int _fps;
    private readonly int _prebufferFrames;
    private readonly int _capacityFrames;

    private long _produced;
    private long _headIndex;
    private long _presented;
    private long _skipped;
    private long _underruns;
    private double _epochMs;
    private bool _started;
    private bool _starved;
    private bool _completed;
    private bool _aborted;

    public FrameBuffer(
        int fps,
        int frameBytes,
        int prebufferMilliseconds = DefaultPrebufferMilliseconds,
        int capacityMilliseconds = DefaultCapacityMilliseconds,
        int maxBytes = DefaultMaxBytes)
    {
        _fps = Math.Max(1, fps);
        ArgumentOutOfRangeException.ThrowIfNegative(frameBytes);

        var capacity = Math.Max(4, (int)Math.Ceiling(_fps * Math.Max(1, capacityMilliseconds) / 1000.0));
        if (frameBytes > 0 && maxBytes > 0)
        {
            capacity = Math.Min(capacity, Math.Max(4, maxBytes / frameBytes));
        }

        _capacityFrames = capacity;

        var prebuffer = Math.Max(2, (int)Math.Ceiling(_fps * Math.Max(0, prebufferMilliseconds) / 1000.0));
        _prebufferFrames = Math.Min(prebuffer, Math.Max(2, _capacityFrames / 2));
    }

    public int Fps => _fps;

    public int PrebufferFrames => _prebufferFrames;

    public int CapacityFrames => _capacityFrames;

    public FrameBufferState State
    {
        get
        {
            lock (_gate)
            {
                return Snapshot();
            }
        }
    }

    /// <summary>
    /// Producer side: a buffer of at least <paramref name="size"/> bytes, recycled
    /// from frames the consumer already copied out when possible.
    /// </summary>
    public byte[] Lease(int size)
    {
        lock (_gate)
        {
            while (_free.Count > 0)
            {
                var cached = _free.Pop();
                if (cached.Length >= size)
                {
                    return cached;
                }
            }
        }

        return new byte[size];
    }

    /// <summary>
    /// Producer side: enqueues a filled frame. Blocks while the queue is full so a
    /// fast decoder cannot run away with memory or CPU. Returns false once aborted.
    /// </summary>
    public bool Push(byte[] frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        lock (_gate)
        {
            while (_queue.Count >= _capacityFrames && !_aborted)
            {
                Monitor.Wait(_gate);
            }

            if (_aborted)
            {
                return false;
            }

            _queue.Enqueue(frame);
            _produced++;
            Monitor.PulseAll(_gate);
            return true;
        }
    }

    /// <summary>
    /// Consumer side: copies the frame that is due at <paramref name="nowMs"/> (a
    /// monotonic millisecond clock) into <paramref name="destination"/>. Returns
    /// false while the prebuffer is still filling or when no frame is due yet.
    /// </summary>
    public bool TryTake(double nowMs, ref byte[]? destination, out long sequence)
    {
        sequence = -1;
        lock (_gate)
        {
            if (_aborted)
            {
                return false;
            }

            if (!_started)
            {
                // Starting on a half-empty queue is exactly the stutter this buffer
                // exists to remove; wait for the prebuffer (or for the end of a
                // short clip, which may never reach it).
                if (_produced < _prebufferFrames && !_completed)
                {
                    return false;
                }

                if (_produced == 0)
                {
                    return false;
                }

                _started = true;
                _epochMs = nowMs;
            }

            var newest = _produced - 1;
            if (newest < 0)
            {
                return false;
            }

            var due = (long)Math.Floor((nowMs - _epochMs) * _fps / 1000.0);
            if (due > newest)
            {
                // The producer has not caught up with the clock. Hold the clock at
                // the newest frame instead of running past it: playback slows down
                // a little rather than skipping ahead and stuttering. A large gap
                // means the consumer was not called at all (the overlay was hidden),
                // which is not a decode underrun.
                if (!_starved && due - newest <= 2)
                {
                    _underruns++;
                }

                _starved = true;
                _epochMs = nowMs - (newest * 1000.0 / _fps);
                due = newest;
            }

            if (due < 0)
            {
                return false;
            }

            var released = false;
            while (_queue.Count > 0 && _headIndex < due)
            {
                _free.Push(_queue.Dequeue());
                _headIndex++;
                _skipped++;
                released = true;
            }

            if (released)
            {
                Monitor.PulseAll(_gate);
            }

            if (_headIndex != due || _queue.Count == 0)
            {
                return false;
            }

            var frame = _queue.Dequeue();
            _headIndex++;
            if (destination is null || destination.Length < frame.Length)
            {
                destination = new byte[frame.Length];
            }

            Buffer.BlockCopy(frame, 0, destination, 0, frame.Length);
            _free.Push(frame);
            _presented++;
            _starved = false;
            sequence = _headIndex - 1;
            Monitor.PulseAll(_gate);
            return true;
        }
    }

    /// <summary>Producer side: no more frames will be pushed (end of a non-looping clip).</summary>
    public void Complete()
    {
        lock (_gate)
        {
            _completed = true;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Stops everything: wakes a blocked producer and any waiter.</summary>
    public void Abort()
    {
        lock (_gate)
        {
            _aborted = true;
            _queue.Clear();
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>
    /// Waits until every produced frame has been taken (or the buffer is aborted),
    /// so the tail of a non-looping clip is still shown before playback ends.
    /// </summary>
    public bool WaitDrained(TimeSpan timeout)
    {
        var deadline = Environment.TickCount64 + (long)Math.Max(0, timeout.TotalMilliseconds);
        lock (_gate)
        {
            while (!_aborted && _headIndex < _produced)
            {
                var remaining = deadline - Environment.TickCount64;
                if (remaining <= 0)
                {
                    return false;
                }

                Monitor.Wait(_gate, (int)Math.Min(remaining, 100));
            }

            return !_aborted && _headIndex >= _produced;
        }
    }

    private FrameBufferState Snapshot() => new(
        _queue.Count,
        _prebufferFrames,
        _capacityFrames,
        !_started && !_aborted,
        _starved,
        _produced,
        _presented,
        _skipped,
        _underruns);
}