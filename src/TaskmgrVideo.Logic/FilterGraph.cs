using System.Globalization;
using System.Text;

namespace TaskmgrVideo.Logic;

/// <summary>
/// Builds the FFmpeg filter graph and the raw-frame contract for one decode request.
/// Kept free of Win32 so it can be unit tested off-Windows.
/// </summary>
public static class FilterGraph
{
    /// <summary>Bytes per pixel produced by FFmpeg for the given style.</summary>
    public static int BytesPerPixel(EdgeStyle style) => style == EdgeStyle.Neon ? 1 : 4;

    /// <summary>FFmpeg pixel format name for the raw video pipe.</summary>
    public static string PixelFormat(EdgeStyle style) => style == EdgeStyle.Neon ? "gray" : "rgba";

    /// <summary>
    /// <c>scale</c> → optional <c>edgedetect</c> → <c>fps</c>. Order matters: scale
    /// first keeps the detector cheap, and <c>fps</c> goes last so duplicated frames
    /// (the <c>fps</c> filter is the one that duplicates/drops) skip the expensive
    /// edge detection instead of running through it again. The pipe still arrives
    /// at a fixed cadence and the decoder runs ahead into the read-ahead buffer.
    /// </summary>
    public static string Build(DecodeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var sb = new StringBuilder(160);
        sb.Append("scale=").Append(request.Width.ToString(CultureInfo.InvariantCulture))
            .Append(':').Append(request.Height.ToString(CultureInfo.InvariantCulture))
            .Append(":flags=bilinear");

        if (request.Style == EdgeStyle.Neon)
        {
            sb.Append(",format=gray");
            sb.Append(",edgedetect=low=").Append(Num(request.EdgeLow))
                .Append(":high=").Append(Num(request.EdgeHigh));
            // edgedetect emits 1 px hairlines that all but vanish once the frame is scaled;
            // dilate them to 2-3 px and then push the values up so the outlines read as a
            // drawing instead of a faint smudge.
            sb.Append(",dilation");
            // Contrast/brightness and the x3 lift live in one lut expression: the eq
            // filter is GPL-only and is missing from the LGPL builds we bundle and test
            // against. Math matches eq=contrast=C:brightness=0.04 followed by val*3.
            sb.Append(",lut=y='").Append(LutExpression(request.EdgeContrast)).Append("'");
        }
        else
        {
            sb.Append(",format=rgba");
        }

        sb.Append(",fps=").Append(request.Fps.ToString(CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    /// <summary>
    /// lut expression equivalent to eq(contrast, brightness=0.04) then min(255, val*3).
    /// </summary>
    public static string LutExpression(double contrast) =>
        "min(255,clip((val-128)*" + Num(contrast) + "+138.2,0,255)*3)";

    private static string Num(double value) =>
        Math.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture);
}