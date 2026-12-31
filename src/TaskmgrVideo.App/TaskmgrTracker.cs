namespace TaskmgrVideo.App;

/// <summary>Where the video should be drawn, in physical screen pixels.</summary>
internal readonly record struct ChartRoi(
    IntPtr ChartHwnd,
    IntPtr MainHwnd,
    int X,
    int Y,
    int Width,
    int Height,
    bool Foreground);

/// <summary>
/// Follows the Taskmgr performance chart. Discovery is expensive (window
/// enumeration), so the handles are cached and the per-tick cost is a handful of
/// cheap queries; a broken/cached handle triggers a fresh discovery.
/// </summary>
internal sealed class TaskmgrTracker
{
    private const string MainWindowClass = "TaskManagerWindow";
    private const string ChartWindowClass = "CvChartWindow";

    private IntPtr _main;
    private IntPtr _chart;

    public int MinWidth { get; init; } = 160;

    public int MinHeight { get; init; } = 120;

    public bool HasChart => _chart != IntPtr.Zero;

    /// <summary>True while the tracked Task Manager window owns the foreground.</summary>
    public bool IsForegroundActive() => _main != IntPtr.Zero && IsForegroundRelated();

    /// <summary>The Taskmgr top-level window we are following, for diagnostics.</summary>
    public IntPtr MainHandle => _main;

    /// <summary>The chart window itself, used by the child overlay backend.</summary>
    public IntPtr ChartHandle => _chart;

    public ChartRoi? Poll()
    {
        if (_chart != IntPtr.Zero && !StillUsable())
        {
            Logic.DebugLog.Write("track", "cached chart handle went stale, rediscovering");
            Reset();
        }

        if (_chart == IntPtr.Zero)
        {
            Discover();
        }

        if (_chart == IntPtr.Zero || Win32.IsIconic(_main))
        {
            return null;
        }

        if (!Win32.GetWindowRect(_chart, out var chartRect)
            || !Win32.GetWindowRect(_main, out var mainRect))
        {
            Reset();
            return null;
        }

        // A XAML island sometimes reports the whole client area; never paint outside
        // the Taskmgr window itself.
        var left = Math.Max(chartRect.Left, mainRect.Left);
        var top = Math.Max(chartRect.Top, mainRect.Top);
        var right = Math.Min(chartRect.Right, mainRect.Right);
        var bottom = Math.Min(chartRect.Bottom, mainRect.Bottom);
        var width = right - left;
        var height = bottom - top;
        if (width < MinWidth || height < MinHeight)
        {
            Logic.DebugLog.WriteEvery(
                "chart-small",
                "track",
                $"chart window too small ({width}x{height}), skipping",
                TimeSpan.FromSeconds(2));
            return null;
        }

        return new ChartRoi(_chart, _main, left, top, width, height, IsForegroundRelated());
    }

    public void Reset()
    {
        _main = IntPtr.Zero;
        _chart = IntPtr.Zero;
    }

    private bool StillUsable()
    {
        return Win32.IsWindow(_main)
            && Win32.IsWindow(_chart)
            && Win32.IsWindowVisible(_main)
            && Win32.IsWindowVisible(_chart);
    }

    private void Discover()
    {
        Reset();

        var bestArea = 0L;
        Win32.EnumWindows(
            (hwnd, _) =>
            {
                if (!Win32.IsWindowVisible(hwnd)
                    || !string.Equals(Win32.GetClassName(hwnd), MainWindowClass, StringComparison.Ordinal))
                {
                    return true;
                }

                var (chart, area) = FindLargestChart(hwnd);
                if (chart != IntPtr.Zero && area > bestArea)
                {
                    bestArea = area;
                    _main = hwnd;
                    _chart = chart;
                }

                return true;
            },
            IntPtr.Zero);

        if (_chart != IntPtr.Zero)
        {
            Logic.DebugLog.Write("track", $"found chart 0x{_chart.ToInt64():X} under Taskmgr 0x{_main.ToInt64():X}");
        }
        else
        {
            // This runs once per tick while Taskmgr is closed; do not flood the log.
            Logic.DebugLog.WriteEvery(
                "track-none",
                "track",
                "no visible Taskmgr chart window found",
                TimeSpan.FromSeconds(5));
        }
    }

    private static (IntPtr Handle, long Area) FindLargestChart(IntPtr parent)
    {
        var best = IntPtr.Zero;
        var bestArea = 0L;
        Collect(parent);

        return (best, bestArea);

        void Collect(IntPtr window)
        {
            Win32.EnumChildWindows(
                window,
                (hwnd, _) =>
                {
                    if (Win32.IsWindowVisible(hwnd)
                        && string.Equals(Win32.GetClassName(hwnd), ChartWindowClass, StringComparison.Ordinal)
                        && Win32.GetWindowRect(hwnd, out var rect))
                    {
                        var area = (long)rect.Width * rect.Height;
                        if (area > bestArea)
                        {
                            bestArea = area;
                            best = hwnd;
                        }
                    }

                    Collect(hwnd);
                    return true;
                },
                IntPtr.Zero);
        }
    }

    private bool IsForegroundRelated()
    {
        var foreground = Win32.GetForegroundWindow();
        for (var current = foreground; current != IntPtr.Zero; current = Win32.GetParent(current))
        {
            if (current == _main || current == _chart)
            {
                return true;
            }
        }

        // Win11's XAML Taskmgr can hand the foreground to a sibling top-level window
        // in the same process, so fall back to comparing process ids.
        if (foreground == IntPtr.Zero || _main == IntPtr.Zero)
        {
            return false;
        }

        _ = Win32.GetWindowThreadProcessId(foreground, out var foregroundPid);
        _ = Win32.GetWindowThreadProcessId(_main, out var mainPid);
        return foregroundPid != 0 && foregroundPid == mainPid;
    }
}