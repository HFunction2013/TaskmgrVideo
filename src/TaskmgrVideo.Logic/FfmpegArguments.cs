using System.Globalization;

namespace TaskmgrVideo.Logic;

/// <summary>Command line for one FFmpeg decode session (frames on stdout).</summary>
public static class FfmpegArguments
{
    public static List<string> Build(DecodeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.InputPath))
        {
            throw new ArgumentException("Input path is required.", nameof(request));
        }

        var args = new List<string>
        {
            "-hide_banner",
            "-nostats",
            "-loglevel",
            // Debug mode keeps FFmpeg's own diagnostics: they are the most useful lines
            // in the debug window when a file refuses to decode.
            request.Debug ? "info" : "error",
            "-nostdin",
        };

        // Input options must precede -i.
        if (request.Loop)
        {
            args.Add("-stream_loop");
            args.Add("-1");
        }

        if (request.Start > TimeSpan.FromMilliseconds(50))
        {
            args.Add("-ss");
            args.Add(Seconds(request.Start));
        }

        // No -re: real-time pacing is replaced by the read-ahead buffer. FFmpeg decodes
        // and filters as fast as it can; FfmpegDecoder blocks the pipe once the buffer
        // is full, so decode bursts sit in the queue instead of causing stutter.
        args.Add("-i");
        args.Add(request.InputPath);

        args.Add("-an");
        args.Add("-sn");
        args.Add("-dn");
        args.Add("-vf");
        args.Add(FilterGraph.Build(request));
        args.Add("-f");
        args.Add("rawvideo");
        args.Add("-pix_fmt");
        args.Add(FilterGraph.PixelFormat(request.Style));
        args.Add("pipe:1");
        return args;
    }

    /// <summary>Frame size in bytes for the configured geometry.</summary>
    public static int FrameBytes(DecodeRequest request) =>
        request.Width * request.Height * FilterGraph.BytesPerPixel(request.Style);

    private static string Seconds(TimeSpan value) =>
        value.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
}