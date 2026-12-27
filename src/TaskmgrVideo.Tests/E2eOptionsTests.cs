using TaskmgrVideo.Logic;
using Xunit;

namespace TaskmgrVideo.Tests;

public class E2eOptionsTests
{
    [Fact]
    public void PlainRunHasNoE2EOptions()
    {
        Assert.Null(E2eOptions.TryParse(new[] { "TaskmgrVideo.exe" }));
        Assert.Null(E2eOptions.TryParse(new[] { "TaskmgrVideo.exe", "--debug", "--video", "clip.mp4" }));
    }

    [Fact]
    public void SwitchWithoutValueUsesTheDefaultDuration()
    {
        var options = E2eOptions.TryParse(new[] { "TaskmgrVideo.exe", "--e2e" });

        Assert.NotNull(options);
        Assert.Equal(8, options!.Seconds);
        Assert.Null(options.VideoPath);
        Assert.Null(options.FfmpegPath);
        Assert.Null(options.LogPath);
    }

    [Fact]
    public void DurationAndPathsAreParsed()
    {
        var options = E2eOptions.TryParse(new[]
        {
            "TaskmgrVideo.exe", "--e2e", "12.5",
            "--video", @"C:\clips\demo.mp4",
            "--ffmpeg", @"C:\tools\ffmpeg.exe",
            "--log", @"C:\out\run.log",
        });

        Assert.NotNull(options);
        Assert.Equal(12.5, options!.Seconds);
        Assert.Equal(@"C:\clips\demo.mp4", options.VideoPath);
        Assert.Equal(@"C:\tools\ffmpeg.exe", options.FfmpegPath);
        Assert.Equal(@"C:\out\run.log", options.LogPath);
    }

    [Fact]
    public void InvalidDurationFallsBackAndTrailingArgumentsDoNotThrow()
    {
        var options = E2eOptions.TryParse(new[] { "TaskmgrVideo.exe", "--e2e", "abc", "--video" });

        Assert.NotNull(options);
        Assert.Equal(8, options!.Seconds);
        Assert.Null(options.VideoPath);
    }
}