using TaskmgrVideo.Logic;
using Xunit;

namespace TaskmgrVideo.Tests;

public sealed class DebugLogTests : IDisposable
{
    public DebugLogTests()
    {
        DebugLog.Enabled = true;
        DebugLog.Clear();
    }

    public void Dispose()
    {
        DebugLog.Enabled = false;
        DebugLog.Clear();
    }

    [Fact]
    public void WritesNothingWhileDisabled()
    {
        DebugLog.Enabled = false;

        DebugLog.Write("test", "dropped");

        Assert.Empty(DebugLog.Snapshot());
        Assert.Equal(0, DebugLog.Count);
    }

    [Fact]
    public void FormatsEntriesWithCategoryAndMilliseconds()
    {
        DebugLog.Write("ffmpeg", "hello");

        var line = Assert.Single(DebugLog.Snapshot()).Format();

        Assert.Matches(@"^\d{2}:\d{2}:\d{2}\.\d{3} \[ffmpeg\] hello$", line);
    }

    [Fact]
    public void KeepsOnlyTheNewestEntries()
    {
        for (var i = 0; i < DebugLog.Capacity + 50; i++)
        {
            DebugLog.Write("test", $"line {i}");
        }

        var entries = DebugLog.Snapshot();

        Assert.Equal(DebugLog.Capacity, entries.Count);
        Assert.Equal($"line {50}", entries[0].Message);
        Assert.Equal($"line {DebugLog.Capacity + 49}", entries[^1].Message);
        // TotalWritten is a lifetime counter shared across tests; only require progress.
        Assert.True(DebugLog.TotalWritten >= DebugLog.Capacity + 50);
    }

    [Fact]
    public void RaisesWrittenAndCleared()
    {
        LogEntry seen = default;
        var cleared = 0;
        void OnEntry(LogEntry e) => seen = e;
        void OnCleared() => cleared++;

        DebugLog.Written += OnEntry;
        DebugLog.Cleared += OnCleared;
        try
        {
            DebugLog.Write("decode", "frame");
            DebugLog.Clear();
        }
        finally
        {
            DebugLog.Written -= OnEntry;
            DebugLog.Cleared -= OnCleared;
        }

        Assert.Equal("decode", seen.Category);
        Assert.Equal("frame", seen.Message);
        Assert.Equal(1, cleared);
        Assert.Equal(0, DebugLog.Count);
    }

    [Fact]
    public void TextJoinsSnapshotLines()
    {
        DebugLog.Write("a", "1");
        DebugLog.Write("b", "2");

        var lines = DebugLog.Text().Split(Environment.NewLine);

        Assert.Equal(2, lines.Length);
        Assert.Contains("[a] 1", lines[0]);
        Assert.Contains("[b] 2", lines[1]);
    }

    [Fact]
    public void DebugRequestAsksFfmpegForVerboseLogging()
    {
        var quiet = FfmpegArguments.Build(new DecodeRequest { InputPath = "in.mp4" });
        var loud = FfmpegArguments.Build(new DecodeRequest { InputPath = "in.mp4", Debug = true });

        Assert.Equal("error", quiet[quiet.IndexOf("-loglevel") + 1]);
        Assert.Equal("info", loud[loud.IndexOf("-loglevel") + 1]);
        Assert.Contains("-nostats", loud);
    }

    [Fact]
    public void DebugModeSurvivesSettingsRoundTripAndReachesTheRequest()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tmv-settings-{Guid.NewGuid():N}.json");
        try
        {
            new PlaybackSettings { DebugMode = true, VideoPath = "clip.mp4" }.Save(path);

            var loaded = PlaybackSettings.Load(path);

            Assert.True(loaded.DebugMode);
            Assert.True(loaded.ToRequest("clip.mp4", 320, 180, TimeSpan.Zero, null).Debug);
        }
        finally
        {
            File.Delete(path);
        }
    }
}