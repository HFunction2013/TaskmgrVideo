namespace TaskmgrVideo.Logic;

/// <summary>How the decoded frames are drawn.</summary>
public enum EdgeStyle
{
    /// <summary>FFmpeg edge detector: only outlines survive, tinted with the accent color.</summary>
    Neon,

    /// <summary>Plain video frames (no edge pass).</summary>
    Plain,
}

/// <summary>Accent used for edge pixels (matches the Taskmgr chart blue by default).</summary>
public enum EdgeColor
{
    Blue,
    White,
    Amber,
}

/// <summary>How a frame is mapped onto the chart rectangle.</summary>
public enum FitMode
{
    /// <summary>Whole frame visible, centered, transparent bars.</summary>
    Contain,

    /// <summary>Fills the chart, crops the overflow (keeps aspect).</summary>
    Cover,

    /// <summary>Stretches to the chart, no aspect correction.</summary>
    Stretch,
}

/// <summary>How the overlay window is painted.</summary>
public enum OverlayBackend
{
    /// <summary>
    /// Legacy value from 1.4.x. Windows refuses to create a child window across
    /// processes, so this now maps to <see cref="Direct2D"/>; kept so old settings
    /// files still parse.
    /// </summary>
    Child,

    /// <summary>UpdateLayeredWindow with a 32-bit DIB; works on every Windows version.</summary>
    Gdi,

    /// <summary>Direct2D hwnd render target; cheaper per frame, but layout dependent.</summary>
    Direct2D,
}

/// <summary>One decode request handed to <see cref="FfmpegDecoder"/>.</summary>
public sealed record DecodeRequest
{
    public string InputPath { get; init; } = "";

    public int Width { get; init; } = 640;

    public int Height { get; init; } = 360;

    public int Fps { get; init; } = 30;

    public bool Loop { get; init; } = true;

    public TimeSpan Start { get; init; } = TimeSpan.Zero;

    /// <summary>Optional source duration; used to wrap the reported play head.</summary>
    public TimeSpan? Duration { get; init; }

    public EdgeStyle Style { get; init; } = EdgeStyle.Neon;

    public EdgeColor EdgeColor { get; init; } = EdgeColor.Blue;

    /// <summary>Alpha gain applied to the edge mask (FFmpeg only emits the mask).</summary>
    public double EdgeGain { get; init; } = 1.5;

    public double EdgeLow { get; init; } = 0.06;

    public double EdgeHigh { get; init; } = 0.22;

    public double EdgeContrast { get; init; } = 1.8;

    /// <summary>Verbose FFmpeg logging (feeds the debug window).</summary>
    public bool Debug { get; init; }
}

/// <summary>Edge-detector tuning presets exposed in the tray menu.</summary>
public enum EdgeStrength
{
    Low,
    Medium,
    High,
}

public static class EdgeTuning
{
    public static (double Low, double High, double Contrast, double Gain) For(EdgeStrength strength) =>
        strength switch
        {
            EdgeStrength.Low => (0.08, 0.30, 1.5, 1.25),
            EdgeStrength.High => (0.03, 0.15, 2.4, 1.80),
            _ => (0.06, 0.22, 1.8, 1.50),
        };

    public static (byte R, byte G, byte B) Rgb(EdgeColor color) =>
        color switch
        {
            EdgeColor.White => ((byte)245, (byte)248, (byte)252),
            EdgeColor.Amber => ((byte)255, (byte)176, (byte)32),
            // Taskmgr chart stroke: 12,125,187 (see TaskmgrPlayer ColorEdge).
            _ => ((byte)12, (byte)125, (byte)187),
        };
}