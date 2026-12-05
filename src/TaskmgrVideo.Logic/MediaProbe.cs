using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace TaskmgrVideo.Logic;

public readonly record struct MediaInfo(double Aspect, TimeSpan? Duration);

/// <summary>
/// Reads video geometry through ffprobe. Optional: without ffprobe the player still
/// runs, it just assumes 16:9 and cannot seek across a resize.
/// </summary>
public static class MediaProbe
{
    public static MediaInfo? Probe(string ffprobePath, string inputPath, TimeSpan timeout)
    {
        if (string.IsNullOrWhiteSpace(ffprobePath) || !File.Exists(ffprobePath) || !File.Exists(inputPath))
        {
            return null;
        }

        var startInfo = new ProcessStartInfo(ffprobePath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in new[]
                 {
                     "-v", "error", "-select_streams", "v:0",
                     "-show_entries", "stream=width,height:format=duration",
                     "-of", "json", inputPath,
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            var json = process.StandardOutput.ReadToEnd();
            _ = process.StandardError.ReadToEnd();
            if (!process.WaitForExit((int)timeout.TotalMilliseconds))
            {
                TryKill(process);
                return null;
            }

            return process.ExitCode == 0 ? Parse(json) : null;
        }
        catch (Exception)
        {
            // Missing/unreadable ffprobe: caller falls back to defaults.
            return null;
        }
    }

    /// <summary>Parses the ffprobe JSON document; exposed for tests.</summary>
    public static MediaInfo? Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            double? width = null;
            double? height = null;
            if (root.TryGetProperty("streams", out var streams)
                && streams.ValueKind == JsonValueKind.Array
                && streams.GetArrayLength() > 0)
            {
                var stream = streams[0];
                width = ReadNumber(stream, "width");
                height = ReadNumber(stream, "height");
            }

            TimeSpan? duration = null;
            if (root.TryGetProperty("format", out var format))
            {
                var seconds = ReadNumber(format, "duration");
                if (seconds is > 0)
                {
                    duration = TimeSpan.FromSeconds(seconds.Value);
                }
            }

            var aspect = width is > 0 && height is > 0 ? width.Value / height.Value : 0;
            if (aspect <= 0 && duration is null)
            {
                return null;
            }

            return new MediaInfo(aspect > 0 ? aspect : 16.0 / 9.0, duration);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static double? ReadNumber(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.Number when value.TryGetDouble(out var number):
                return number;
            case JsonValueKind.String when double.TryParse(
                value.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var parsed):
                return parsed;
            default:
                return null;
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // already gone
        }
    }
}