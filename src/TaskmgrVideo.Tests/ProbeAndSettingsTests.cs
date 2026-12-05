using TaskmgrVideo.Logic;
using Xunit;

namespace TaskmgrVideo.Tests;

public class ProbeAndSettingsTests
{
    [Fact]
    public void LegacySettingsMigrateToTheExternalOverlay()
    {
        // Every pre-2.0.0 backend either fell back to GDI or asked for a child window
        // Windows refuses to create across processes; both must land on Direct2D.
        foreach (var stored in new[] { """{ "Backend": "Gdi" }""", """{ "Backend": "Child" }""", "{ }" })
        {
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                File.WriteAllText(path, stored);

                var settings = PlaybackSettings.Load(path);

                Assert.Equal(OverlayBackend.Direct2D, settings.Backend);
                Assert.Equal(3, settings.SettingsVersion);
            }
            finally
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void VersionedSettingsKeepAnExplicitGdiChoice()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            File.WriteAllText(path, """{ "Backend": "Gdi", "SettingsVersion": 3 }""");

            var settings = PlaybackSettings.Load(path);

            Assert.Equal(OverlayBackend.Gdi, settings.Backend);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ProbeJsonYieldsAspectAndDuration()
    {
        const string json = """
        {
          "streams": [ { "width": 1920, "height": 800 } ],
          "format": { "duration": "12.345000" }
        }
        """;

        var info = MediaProbe.Parse(json);

        Assert.NotNull(info);
        Assert.Equal(2.4, info!.Value.Aspect, 3);
        Assert.Equal(TimeSpan.FromSeconds(12.345), info.Value.Duration);
    }

    [Fact]
    public void ProbeJsonWithoutVideoStreamFallsBackToSixteenByNine()
    {
        var info = MediaProbe.Parse("""{ "format": { "duration": "3.0" } }""");

        Assert.NotNull(info);
        Assert.Equal(16.0 / 9.0, info!.Value.Aspect, 6);
    }

    [Fact]
    public void GarbageProbeJsonIsIgnored()
    {
        Assert.Null(MediaProbe.Parse("not json"));
        Assert.Null(MediaProbe.Parse(""));
    }

    [Fact]
    public void SettingsRoundTripThroughJson()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tmv-{Guid.NewGuid():N}.json");
        var settings = new PlaybackSettings
        {
            VideoPath = @"C:\clips\demo.mp4",
            Loop = false,
            Fit = FitMode.Stretch,
            Style = EdgeStyle.Plain,
            EdgeColor = EdgeColor.Amber,
            EdgeStrength = EdgeStrength.High,
            Backdrop = Backdrop.Strong,
            Language = Language.Chinese,
        };

        try
        {
            settings.Save(path);
            var loaded = PlaybackSettings.Load(path);

            Assert.Equal(settings.VideoPath, loaded.VideoPath);
            Assert.False(loaded.Loop);
            Assert.Equal(FitMode.Stretch, loaded.Fit);
            Assert.Equal(EdgeStyle.Plain, loaded.Style);
            Assert.Equal(EdgeColor.Amber, loaded.EdgeColor);
            Assert.Equal(EdgeStrength.High, loaded.EdgeStrength);
            Assert.Equal(Backdrop.Strong, loaded.Backdrop);
            Assert.Equal(Language.Chinese, loaded.Language);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MissingSettingsFileUsesDefaults()
    {
        var loaded = PlaybackSettings.Load(Path.Combine(Path.GetTempPath(), $"tmv-{Guid.NewGuid():N}.json"));

        Assert.True(loaded.Loop);
        Assert.Equal(FitMode.Cover, loaded.Fit);
        Assert.Equal(EdgeStyle.Neon, loaded.Style);
    }

    [Fact]
    public void RequestCarriesStrengthPresetIntoTheGraph()
    {
        var settings = new PlaybackSettings { Style = EdgeStyle.Neon, EdgeStrength = EdgeStrength.High };
        var request = settings.ToRequest("clip.mp4", 320, 180, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(30));

        Assert.Equal(320, request.Width);
        Assert.Equal(EdgeStyle.Neon, request.Style);
        Assert.Equal(0.03, request.EdgeLow, 3);
        Assert.Equal(2.4, request.EdgeContrast, 3);
        Assert.Contains("edgedetect=low=0.03", FilterGraph.Build(request));
    }
}
/// <summary>Guards the "bundled ffmpeg\ folder just works" promise of the with-ffmpeg packages.</summary>
public sealed class FfmpegLocatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tmv-locator-" + Guid.NewGuid().ToString("N"));

    public FfmpegLocatorTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private string Touch(string relative)
    {
        var full = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, Array.Empty<byte>());
        return full;
    }

    [Fact]
    public void FindsBinaryInBundledFfmpegFolder()
    {
        var bundled = Touch(Path.Combine("ffmpeg", FfmpegLocator.ExeName("ffmpeg")));

        Assert.Equal(bundled, FfmpegLocator.FindFfmpeg(null, _root));
    }

    [Fact]
    public void PrefersBundledFolderOverPath()
    {
        var bundled = Touch(Path.Combine("ffmpeg", FfmpegLocator.ExeName("ffmpeg")));
        var onPath = Path.GetDirectoryName(Touch(Path.Combine("path", FfmpegLocator.ExeName("ffmpeg"))))!;

        Assert.Equal(bundled, FfmpegLocator.FindFfmpeg(null, _root, onPath));
    }

    [Fact]
    public void ConfiguredPathWinsOverEverything()
    {
        Touch(Path.Combine("ffmpeg", FfmpegLocator.ExeName("ffmpeg")));
        var configured = Touch(Path.Combine("custom", FfmpegLocator.ExeName("ffmpeg")));

        Assert.Equal(configured, FfmpegLocator.FindFfmpeg(configured, _root));
    }

    [Fact]
    public void FallsBackToNullWhenNothingIsAvailable()
    {
        Assert.Null(FfmpegLocator.FindFfmpeg(null, _root, _root));
    }
}
