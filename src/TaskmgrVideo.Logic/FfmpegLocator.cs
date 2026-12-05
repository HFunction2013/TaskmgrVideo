namespace TaskmgrVideo.Logic;

/// <summary>Finds ffmpeg/ffprobe without requiring them on PATH.</summary>
public static class FfmpegLocator
{
    public static string ExeName(string tool) => OperatingSystem.IsWindows() ? tool + ".exe" : tool;

    /// <summary>
    /// Search order: explicit setting → next to the player → usual bundle folders →
    /// PATH. Returns null when nothing usable is found.
    /// </summary>
    public static string? FindFfmpeg(string? configured, string baseDirectory, string? pathVariable = null) =>
        Find("ffmpeg", configured, baseDirectory, pathVariable);

    public static string? FindFfprobe(string? configured, string baseDirectory, string? pathVariable = null) =>
        Find("ffprobe", configured, baseDirectory, pathVariable);

    private static string? Find(string tool, string? configured, string baseDirectory, string? pathVariable)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            return Path.GetFullPath(configured);
        }

        var name = ExeName(tool);
        var candidates = new[]
        {
            Path.Combine(baseDirectory, name),
            Path.Combine(baseDirectory, "ffmpeg", name),
            Path.Combine(baseDirectory, "ffmpeg", "bin", name),
            Path.Combine(baseDirectory, "tools", name),
            Path.Combine(baseDirectory, "tools", "ffmpeg", name),
        };

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        var path = pathVariable ?? Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory.Trim('"'), name);
                if (File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }
            catch (ArgumentException)
            {
                // Malformed PATH entry: ignore.
            }
        }

        return null;
    }
}