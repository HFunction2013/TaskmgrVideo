namespace TaskmgrVideo.Logic;

/// <summary>Cheap alpha statistics for a premultiplied BGRA frame.</summary>
public readonly record struct FrameStats(byte MaxAlpha, double MeanAlpha, double NonZeroRatio)
{
    /// <summary>
    /// Samples the alpha channel of a premultiplied BGRA buffer. Used to tell
    /// "the mask really has visible pixels" from "everything is transparent".
    /// </summary>
    public static FrameStats Compute(ReadOnlySpan<byte> bgra, int width, int height, int maxSamples = 40_000)
    {
        var pixels = Math.Max(0, width * height);
        if (bgra.Length < pixels * 4 || pixels == 0)
        {
            return new FrameStats(0, 0, 0);
        }

        // Walk a stride so a 4K frame costs the same as a small one.
        var stride = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(pixels / (double)Math.Max(1, maxSamples))));
        var sampled = 0;
        var sum = 0L;
        var nonZero = 0;
        byte max = 0;

        for (var y = 0; y < height; y += stride)
        {
            var row = y * width * 4;
            for (var x = 0; x < width; x += stride)
            {
                var alpha = bgra[row + (x * 4) + 3];
                sampled++;
                sum += alpha;
                if (alpha > 0)
                {
                    nonZero++;
                }

                if (alpha > max)
                {
                    max = alpha;
                }
            }
        }

        return sampled == 0
            ? new FrameStats(0, 0, 0)
            : new FrameStats(max, sum / (double)sampled, nonZero / (double)sampled);
    }
}