using System.Text.Json;
using System.Text.Json.Serialization;

namespace TaskmgrVideo.Logic;

public enum Backdrop
{
    Off,
    Light,
    Strong,
}

public enum Language
{
    Auto,
    English,
    Chinese,
}

/// <summary>User-facing configuration persisted as JSON.</summary>
public sealed class PlaybackSettings
{
    public string? VideoPath { get; set; }

    public string? FfmpegPath { get; set; }

    public bool Loop { get; set; } = true;

    public FitMode Fit { get; set; } = FitMode.Cover;

    public EdgeStyle Style { get; set; } = EdgeStyle.Neon;

    public EdgeColor EdgeColor { get; set; } = EdgeColor.Blue;

    public EdgeStrength EdgeStrength { get; set; } = EdgeStrength.Medium;

    public Backdrop Backdrop { get; set; } = Backdrop.Off;

    public Language Language { get; set; } = Language.Auto;

    public OverlayBackend Backend { get; set; } = OverlayBackend.Direct2D;

    /// <summary>
    /// Schema version of the persisted file. Files written before the child
    /// backend became the default have no version; for those we migrate a stored
    /// "Gdi" back to Child so the topmost-window workaround is retired. Nullable
    /// so that "absent in the JSON" is distinguishable from "explicitly 2".
    /// </summary>
    public int? SettingsVersion { get; set; }

    public bool ShowDebugStatus { get; set; }

    /// <summary>Debug log window open, and FFmpeg diagnostics captured.</summary>
    public bool DebugMode { get; set; }

    public float BackdropAlpha => Backdrop switch
    {
        Backdrop.Light => 0.35f,
        Backdrop.Strong => 0.7f,
        _ => 0f,
    };

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static PlaybackSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<PlaybackSettings>(json, Options);
                if (loaded is not null)
                {
                    loaded.Migrate();
                    return loaded;
                }
            }
        }
        catch (Exception)
        {
            // Corrupt settings must never block startup.
        }

        return new PlaybackSettings();
    }

    private void Migrate()
    {
        if (SettingsVersion is null or < 3)
        {
            // Everything before 2.0.0 either fell back to GDI or asked for a child
            // window that Windows refuses to create across processes. The external
            // Direct2D overlay (CPURacer's recipe) is the only one left to try.
            Backend = OverlayBackend.Direct2D;
            SettingsVersion = 3;
        }
    }

    public void Save(string path)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, JsonSerializer.Serialize(this, Options));
        }
        catch (Exception)
        {
            // Best effort: the player keeps working with in-memory settings.
        }
    }

    /// <summary>Snapshot used by the decoder for one session.</summary>
    public DecodeRequest ToRequest(string videoPath, int width, int height, TimeSpan start, TimeSpan? duration)
    {
        var (low, high, contrast, gain) = EdgeTuning.For(EdgeStrength);
        return new DecodeRequest
        {
            InputPath = videoPath,
            Width = width,
            Height = height,
            Loop = Loop,
            Start = start,
            Duration = duration,
            Style = Style,
            EdgeColor = EdgeColor,
            EdgeLow = low,
            EdgeHigh = high,
            EdgeContrast = contrast,
            EdgeGain = gain,
            Debug = DebugMode,
        };
    }
}