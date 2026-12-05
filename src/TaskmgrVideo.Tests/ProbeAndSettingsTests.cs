using TaskmgrVideo.Logic;
using Xunit;

namespace TaskmgrVideo.Tests;

public class ProbeAndSettingsTests
{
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