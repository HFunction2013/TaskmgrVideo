using System.Globalization;

namespace TaskmgrVideo.Logic;

/// <summary>
/// Command line for the unattended end-to-end run used by CI: the player starts
/// playback on its own, writes the debug log to a file and exits after a fixed
/// number of seconds. Parsed from <c>--e2e &lt;seconds&gt;</c> plus optional
/// <c>--video</c>, <c>--ffmpeg</c> and <c>--log</c>.
/// </summary>
public sealed class E2eOptions
{
    public const string Switch = "--e2e";
    private const double DefaultSeconds = 8;

    public double Seconds { get; init; } = DefaultSeconds;

    public string? VideoPath { get; init; }

    public string? FfmpegPath { get; init; }

    public string? LogPath { get; init; }

    public static E2eOptions? TryParse(string[] args)
    {
        var index = Array.IndexOf(args, Switch);
        if (index < 0)
        {
            return null;
        }

        var seconds = DefaultSeconds;
        if (index + 1 < args.Length
            && double.TryParse(args[index + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0)
        {
            seconds = parsed;
        }

        return new E2eOptions
        {
            Seconds = seconds,
            VideoPath = ValueAfter(args, "--video"),
            FfmpegPath = ValueAfter(args, "--ffmpeg"),
            LogPath = ValueAfter(args, "--log"),
        };
    }

    private static string? ValueAfter(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length && args[index + 1].Length > 0
            ? args[index + 1]
            : null;
    }
}