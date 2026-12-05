using System.Diagnostics;
using TaskmgrVideo.Logic;
using Xunit;

namespace TaskmgrVideo.Tests;

/// <summary>
/// End-to-end decode through a real FFmpeg binary. Skipped when FFmpeg is not
/// installed, so plain unit runs stay green on any machine.
/// </summary>
public class DecoderIntegrationTests
{
    private static string? Ffmpeg => FfmpegLocator.FindFfmpeg(null, AppContext.BaseDirectory);

    private static string GenerateClip(string ffmpeg, string path)
    {
        var startInfo = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in new[]
                 {
                     "-y", "-hide_banner", "-loglevel", "error",
                     "-f", "lavfi", "-i", "testsrc=size=320x180:rate=30",
                     "-t", "2", "-pix_fmt", "yuv420p", path,
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        _ = process.StandardError.ReadToEnd();
        process.WaitForExit(30_000);
        Assert.True(File.Exists(path));
        return path;
    }

    [Fact]
    public void DebugSessionMirrorsFfmpegDiagnosticsIntoTheLog()
    {
        var ffmpeg = Ffmpeg;
        if (ffmpeg is null)
        {
            return;
        }

        var clip = Path.Combine(Path.GetTempPath(), $"tmv-log-{Guid.NewGuid():N}.mp4");
        try
        {
            GenerateClip(ffmpeg, clip);

            DebugLog.Enabled = true;
            DebugLog.Clear();

            using var decoder = new FfmpegDecoder(ffmpeg);
            decoder.Start(new DecodeRequest
            {
                InputPath = clip,
                Width = 160,
                Height = 90,
                Fps = 15,
                Loop = false,
                Debug = true,
            });

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline
                   && !DebugLog.Snapshot().Exists(e => e.Category == "decode" && e.Message.Contains("first frame")))
            {
                Thread.Sleep(50);
            }

            decoder.Stop();

            var entries = DebugLog.Snapshot();
            Assert.Contains(entries, e => e.Category == "ffmpeg" && e.Message.Contains("-loglevel"));
            Assert.Contains(entries, e => e.Category == "decode" && e.Message.Contains("first frame"));
            // -loglevel info makes FFmpeg describe the input on stderr by itself.
            Assert.Contains(entries, e => e.Category == "ffmpeg" && e.Message.Contains("Input #0"));
        }
        finally
        {
            DebugLog.Enabled = false;
            DebugLog.Clear();
            File.Delete(clip);
        }
    }

    [Fact]
    public void DecoderStreamsPremultipliedFramesFromFfmpeg()
    {
        var ffmpeg = Ffmpeg;
        if (ffmpeg is null)
        {
            return;
        }

        var clip = Path.Combine(Path.GetTempPath(), $"tmv-clip-{Guid.NewGuid():N}.mp4");
        try
        {
            GenerateClip(ffmpeg, clip);

            using var decoder = new FfmpegDecoder(ffmpeg);
            var reported = new List<(DecoderExitKind Kind, string Message)>();
            decoder.Ended += (kind, message) =>
            {
                lock (reported)
                {
                    reported.Add((kind, message));
                }
            };

            decoder.Start(new DecodeRequest
            {
                InputPath = clip,
                Width = 160,
                Height = 90,
                Fps = 30,
                Loop = false,
                Style = EdgeStyle.Neon,
            });

            Assert.True(decoder.IsRunning);

            byte[]? buffer = null;
            var version = 0L;
            var deadline = DateTime.UtcNow.AddSeconds(20);
            var frames = 0;
            while (DateTime.UtcNow < deadline && frames < 10)
            {
                if (decoder.TryCopyLatest(version, ref buffer, out var width, out var height, out version))
                {
                    Assert.Equal(160, width);
                    Assert.Equal(90, height);
                    Assert.NotNull(buffer);
                    Assert.Equal(160 * 90 * 4, buffer!.Length);
                    frames++;
                }

                Thread.Sleep(35);
            }

            Assert.True(frames >= 10, $"only {frames} frames were produced");

            decoder.Stop();

            lock (reported)
            {
                Assert.Contains(reported, item => item.Kind == DecoderExitKind.Stopped);
            }
        }
        finally
        {
            File.Delete(clip);
        }
    }

    [Fact]
    public void MissingFileIsReportedBeforeSpawning()
    {
        var ffmpeg = Ffmpeg;
        if (ffmpeg is null)
        {
            return;
        }

        using var decoder = new FfmpegDecoder(ffmpeg);
        Assert.Throws<FileNotFoundException>(() => decoder.Start(new DecodeRequest
        {
            InputPath = Path.Combine(Path.GetTempPath(), "tmv-missing-file.mp4"),
        }));
    }
}