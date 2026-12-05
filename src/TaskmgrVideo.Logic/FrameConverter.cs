namespace TaskmgrVideo.Logic;

/// <summary>
/// Converts one raw FFmpeg frame into the premultiplied BGRA buffer that Direct2D
/// expects. Edge (gray) input becomes an alpha mask tinted with the accent color;
/// RGBA input is channel-swapped and kept opaque.
/// </summary>
public sealed class FrameConverter
{
    private readonly EdgeStyle _style;
    private readonly byte[] _lookup = new byte[256 * 4];

    public FrameConverter(EdgeStyle style, EdgeColor color, double gain)
    {
        _style = style;
        if (style != EdgeStyle.Neon)
        {
            return;
        }

        var (r, g, b) = EdgeTuning.Rgb(color);
        var clamped = Math.Clamp(gain, 0.1, 4.0);
        for (var value = 0; value < 256; value++)
        {
            var alpha = (byte)Math.Clamp((int)Math.Round(value * clamped), 0, 255);
            var offset = value * 4;
            // Premultiplied: color channels are scaled by alpha.
            _lookup[offset] = (byte)(b * alpha / 255);
            _lookup[offset + 1] = (byte)(g * alpha / 255);
            _lookup[offset + 2] = (byte)(r * alpha / 255);
            _lookup[offset + 3] = alpha;
        }
    }

    public int BytesPerPixel => FilterGraph.BytesPerPixel(_style);

    /// <summary>Writes <paramref name="destination"/> (BGRA, premultiplied) from one raw frame.</summary>
    public void Convert(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        if (_style == EdgeStyle.Neon)
        {
            if (destination.Length < source.Length * 4)
            {
                throw new ArgumentException("Destination buffer is too small.", nameof(destination));
            }

            for (var i = 0; i < source.Length; i++)
            {
                var lookup = source[i] * 4;
                var o = i * 4;
                destination[o] = _lookup[lookup];
                destination[o + 1] = _lookup[lookup + 1];
                destination[o + 2] = _lookup[lookup + 2];
                destination[o + 3] = _lookup[lookup + 3];
            }

            return;
        }

        var pixels = source.Length / 4;
        if (destination.Length < pixels * 4)
        {
            throw new ArgumentException("Destination buffer is too small.", nameof(destination));
        }

        for (var i = 0; i < pixels; i++)
        {
            var s = i * 4;
            var d = i * 4;
            destination[d] = source[s + 2];     // B
            destination[d + 1] = source[s + 1]; // G
            destination[d + 2] = source[s];     // R
            destination[d + 3] = 255;
        }
    }
}