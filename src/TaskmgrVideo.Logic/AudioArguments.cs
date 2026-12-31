using System.Globalization;

namespace TaskmgrVideo.Logic;

/// <summary>One audio decode request (PCM on stdout), separate from the video pipe.</summary>
public sealed record AudioRequest
{
    public string InputPath { get; init; } = "";

    public bool Loop { get; init; } = true;

    public TimeSpan Start { get; init; } = TimeSpan.Zero;

    public bool Debug { get; init; }
}

/// <summary>Command line for the audio FFmpeg session: signed 16-bit stereo PCM.</summary>
public static class AudioArguments
{
    public const int SampleRate = 44100;

    public const int Channels = 2;

    public const int BytesPerSample = 2;

    public const int BytesPerSecond = SampleRate * Channels * BytesPerSample;

    public static List<string> Build(AudioRequest request)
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
            request.Debug ? "info" : "error",
            "-nostdin",
        };

        if (request.Loop)
        {
            args.Add("-stream_loop");
            args.Add("-1");
        }

        if (request.Start > TimeSpan.FromMilliseconds(50))
        {
            args.Add("-ss");
            args.Add(request.Start.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
        }

        args.Add("-i");
        args.Add(request.InputPath);
        args.Add("-vn");
        args.Add("-sn");
        args.Add("-dn");
        args.Add("-ac");
        args.Add(Channels.ToString(CultureInfo.InvariantCulture));
        args.Add("-ar");
        args.Add(SampleRate.ToString(CultureInfo.InvariantCulture));
        args.Add("-f");
        args.Add("s16le");
        args.Add("pipe:1");
        return args;
    }
}

/// <summary>Software gain for the PCM stream (mute = 0, full volume = 1).</summary>
public static class PcmGain
{
    /// <summary>
    /// Scales signed 16-bit little-endian samples in <paramref name="buffer"/> in
    /// place. A trailing odd byte (torn sample) is left untouched.
    /// </summary>
    public static void Apply(byte[] buffer, int offset, int count, double gain)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (gain >= 0.9999)
        {
            // Unity gain: leave the samples bit-exact.
            return;
        }

        if (gain < 0)
        {
            gain = 0;
        }

        var end = Math.Min(buffer.Length, offset + count) - 1;
        for (var i = offset; i < end; i += 2)
        {
            short sample = (short)(buffer[i] | (buffer[i + 1] << 8));
            var scaled = (int)Math.Round(sample * gain);
            scaled = Math.Clamp(scaled, short.MinValue, short.MaxValue);
            buffer[i] = (byte)(scaled & 0xFF);
            buffer[i + 1] = (byte)((scaled >> 8) & 0xFF);
        }
    }

    /// <summary>Gain factor for a 0..100 volume and the mute flag.</summary>
    public static double Factor(int volume, bool muted) =>
        muted ? 0 : Math.Clamp(volume, 0, 100) / 100.0;
}
