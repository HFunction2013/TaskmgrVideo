using System.Collections.Concurrent;
using System.Globalization;

namespace TaskmgrVideo.Logic;

/// <summary>One line in the debug log.</summary>
public readonly record struct LogEntry(long Sequence, DateTimeOffset Time, string Category, string Message)
{
    public string Format() =>
        $"{Time.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} [{Category}] {Message}";
}

/// <summary>
/// Process-wide ring buffer feeding the debug window. Writes are cheap when
/// <see cref="Enabled"/> is false, so hot paths (per-frame, per-tick) can log freely.
/// </summary>
public static class DebugLog
{
    /// <summary>Newest entries kept in memory; older ones are dropped.</summary>
    public const int Capacity = 2000;

    private static readonly object Gate = new();
    private static readonly LinkedList<LogEntry> Entries = new();
    private static readonly ConcurrentDictionary<string, DateTimeOffset> Throttle = new();

    private static volatile bool _enabled;

    /// <summary>Raised for every entry while logging is enabled.</summary>
    public static event Action<LogEntry>? Written;

    /// <summary>Raised after the buffer is emptied.</summary>
    public static event Action? Cleared;

    public static bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    /// <summary>Entries written since the process started (including dropped ones).</summary>
    public static long TotalWritten { get; private set; }

    public static int Count
    {
        get
        {
            lock (Gate)
            {
                return Entries.Count;
            }
        }
    }

    public static void Write(string category, string message)
    {
        if (!_enabled)
        {
            return;
        }

        long sequence;
        lock (Gate)
        {
            sequence = TotalWritten + 1;
        }

        var entry = new LogEntry(sequence, DateTimeOffset.Now, category, message);
        lock (Gate)
        {
            Entries.AddLast(entry);
            while (Entries.Count > Capacity)
            {
                Entries.RemoveFirst();
            }

            TotalWritten++;
        }

        Written?.Invoke(entry);
    }

    /// <summary>
    /// Logs at most once per <paramref name="interval"/> per <paramref name="key"/>.
    /// For conditions that are true on every tick (no chart yet, frame dropped, ...).
    /// </summary>
    public static void WriteEvery(string key, string category, string message, TimeSpan interval)
    {
        if (!_enabled)
        {
            return;
        }

        var now = DateTimeOffset.Now;
        if (Throttle.TryGetValue(key, out var last) && now - last < interval)
        {
            return;
        }

        Throttle[key] = now;
        Write(category, message);
    }

    public static List<LogEntry> Snapshot()
    {
        lock (Gate)
        {
            return new List<LogEntry>(Entries);
        }
    }

    /// <summary>Formatted snapshot, one line per entry.</summary>
    public static string Text()
    {
        var lines = Snapshot().ConvertAll(e => e.Format());
        return string.Join(Environment.NewLine, lines);
    }

    public static void Clear()
    {
        lock (Gate)
        {
            Entries.Clear();
        }

        Throttle.Clear();
        Cleared?.Invoke();
    }
}