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
            // 30 fps: 500 ms prebuffer -> 15 frames, 1000 ms queue -> 30 frames.
            var initial = decoder.BufferState;
            Assert.True(initial.Buffering);
            Assert.Equal(15, initial.PrebufferTarget);
            Assert.Equal(30, initial.Capacity);

            byte[]? buffer = null;
            var clock = Stopwatch.StartNew();
            var deadline = DateTime.UtcNow.AddSeconds(20);
            var frames = 0;
            var lastSequence = -1L;
            while (DateTime.UtcNow < deadline && frames < 10)
            {
                if (decoder.TryTakeFrame(clock.Elapsed.TotalMilliseconds, ref buffer, out var width, out var height, out var sequence))
                {
                    Assert.Equal(160, width);
                    Assert.Equal(90, height);
                    Assert.True(sequence > lastSequence);
                    lastSequence = sequence;
                    Assert.NotNull(buffer);
                    Assert.Equal(160 * 90 * 4, buffer!.Length);
                    frames++;
                }

                Thread.Sleep(15);
            }

            Assert.True(frames >= 10, $"only {frames} frames were produced");
            var state = decoder.BufferState;
            Assert.False(state.Buffering);
            Assert.Equal(frames, state.Presented);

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
    public void NonLoopingClipPlaysOutItsBufferBeforeReportingTheEnd()
    {
        var ffmpeg = Ffmpeg;
        if (ffmpeg is null)
        {
            return;
        }

        var clip = Path.Combine(Path.GetTempPath(), $"tmv-drain-{Guid.NewGuid():N}.mp4");
        try
        {
            GenerateClip(ffmpeg, clip); // 2 s at 30 fps = 60 frames

            using var decoder = new FfmpegDecoder(ffmpeg);
            var ended = new TaskCompletionSource<DecoderExitKind>(TaskCreationOptions.RunContinuationsAsynchronously);
            var endKind = (int)DecoderExitKind.Stopped;
            decoder.Ended += (kind, _) =>
            {
                if (kind != DecoderExitKind.Stopped)
                {
                    Interlocked.Exchange(ref endKind, (int)kind);
                    ended.TrySetResult(kind);
                }
            };

            var clock = Stopwatch.StartNew();
            decoder.Start(new DecodeRequest
            {
                InputPath = clip,
                Width = 160,
                Height = 90,
                Fps = 30,
                Loop = false,
                Style = EdgeStyle.Plain,
            });

            byte[]? buffer = null;
            var shown = 0;
            while (!ended.Task.IsCompleted && clock.ElapsedMilliseconds < 15000)
            {
                if (decoder.TryTakeFrame(clock.Elapsed.TotalMilliseconds, ref buffer, out _, out _, out _))
                {
                    shown++;
                }

                Thread.Sleep(5);
            }

            Assert.True(ended.Task.IsCompleted, "decoder never reported the end of the clip");
            Assert.Equal(DecoderExitKind.EndOfStream, (DecoderExitKind)Volatile.Read(ref endKind));
            // The tail of the clip must be shown before the end is reported: if the
            // decoder ended as soon as FFmpeg hit EOF the last 0.5 s would never show.
            Assert.True(shown >= 50, $"only {shown} of 60 frames were shown");
            Assert.True(clock.ElapsedMilliseconds >= 1500, $"ended after {clock.ElapsedMilliseconds} ms");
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