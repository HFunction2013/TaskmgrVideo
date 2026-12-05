namespace TaskmgrVideo.Logic;

/// <summary>Where a decoded frame lands inside the overlay window.</summary>
public readonly record struct LayoutBox(int DecodeWidth, int DecodeHeight, float X, float Y, float Width, float Height);

/// <summary>
/// Maps the chart rectangle onto the video aspect ratio. The decode resolution is
/// capped so a large chart does not push a 4K frame through the pipe every tick;
/// Direct2D scales the bitmap up to the destination rectangle.
/// </summary>
public static class LayoutMath
{
    public const int DefaultPixelBudget = 1280 * 720;

    public static LayoutBox Compute(
        int roiWidth,
        int roiHeight,
        double videoAspect,
        FitMode fit,
        int pixelBudget = DefaultPixelBudget)
    {
        if (roiWidth < 2 || roiHeight < 2 || double.IsNaN(videoAspect) || videoAspect <= 0)
        {
            return new LayoutBox(2, 2, 0, 0, 0, 0);
        }

        double width;
        double height;
        switch (fit)
        {
            case FitMode.Stretch:
                width = roiWidth;
                height = roiHeight;
                break;
            case FitMode.Cover:
                height = roiHeight;
                width = roiHeight * videoAspect;
                if (width < roiWidth)
                {
                    width = roiWidth;
                    height = roiWidth / videoAspect;
                }

                break;
            default:
                width = roiWidth;
                height = roiWidth / videoAspect;
                if (height > roiHeight)
                {
                    height = roiHeight;
                    width = roiHeight * videoAspect;
                }

                break;
        }

        var x = (roiWidth - width) / 2.0;
        var y = (roiHeight - height) / 2.0;

        var decodeScale = 1.0;
        var pixels = width * height;
        if (pixels > pixelBudget && pixelBudget > 0)
        {
            decodeScale = Math.Sqrt(pixelBudget / pixels);
        }

        // Floor keeps the decode inside the budget after rounding.
        var decodeWidth = Math.Max(2, (int)Math.Floor(width * decodeScale));
        var decodeHeight = Math.Max(2, (int)Math.Floor(height * decodeScale));

        return new LayoutBox(
            decodeWidth,
            decodeHeight,
            (float)x,
            (float)y,
            (float)width,
            (float)height);
    }

    /// <summary>
    /// True when an existing decode session can be reused. Small jitter (a dragged
    /// window) must not restart FFmpeg; a real resize must.
    /// </summary>
    public static bool SizeChanged(LayoutBox previous, LayoutBox current, int tolerance = 8)
    {
        return Math.Abs(previous.DecodeWidth - current.DecodeWidth) > tolerance
            || Math.Abs(previous.DecodeHeight - current.DecodeHeight) > tolerance;
    }
}