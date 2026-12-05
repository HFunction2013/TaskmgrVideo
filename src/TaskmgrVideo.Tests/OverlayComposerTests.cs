using TaskmgrVideo.Logic;
using Xunit;

namespace TaskmgrVideo.Tests;

public class OverlayComposerTests
{
    /// <summary>Fully opaque red frame, premultiplied.</summary>
    private static byte[] RedFrame(int width, int height)
    {
        var frame = new byte[width * height * 4];
        for (var i = 0; i < frame.Length; i += 4)
        {
            frame[i] = 0;   // B
            frame[i + 1] = 0; // G
            frame[i + 2] = 255; // R
            frame[i + 3] = 255; // A
        }

        return frame;
    }

    private static byte AlphaAt(byte[] canvas, int width, int x, int y) => canvas[(((y * width) + x) * 4) + 3];

    [Fact]
    public void CopiesFrameIntoTheDestinationBox()
    {
        const int canvasWidth = 8;
        const int canvasHeight = 4;
        var canvas = new byte[canvasWidth * canvasHeight * 4];
        var frame = RedFrame(4, 4);
        var box = new LayoutBox(4, 4, 2, 0, 4, 4);

        OverlayComposer.Compose(canvas, canvasWidth, canvasHeight, frame, 4, 4, box, 0f, false);

        Assert.Equal(255, AlphaAt(canvas, canvasWidth, 2, 0));
        Assert.Equal(255, AlphaAt(canvas, canvasWidth, 5, 3));
        Assert.Equal(0, AlphaAt(canvas, canvasWidth, 1, 0));
        Assert.Equal(0, AlphaAt(canvas, canvasWidth, 6, 0));
    }

    [Fact]
    public void ClipsBoxToCanvasAndUpscales()
    {
        const int canvasWidth = 4;
        const int canvasHeight = 4;
        var canvas = new byte[canvasWidth * canvasHeight * 4];
        var frame = RedFrame(2, 2);
        // Box is twice the canvas and shifted: it must be clipped, not crash.
        var box = new LayoutBox(2, 2, -2, -2, 8, 8);

        OverlayComposer.Compose(canvas, canvasWidth, canvasHeight, frame, 2, 2, box, 0f, false);

        Assert.Equal(255, AlphaAt(canvas, canvasWidth, 0, 0));
        Assert.Equal(255, AlphaAt(canvas, canvasWidth, 3, 3));
    }

    [Fact]
    public void BackdropFillsTheCanvasButNotTheFrame()
    {
        const int canvasWidth = 4;
        const int canvasHeight = 2;
        var canvas = new byte[canvasWidth * canvasHeight * 4];
        var frame = RedFrame(2, 2);
        var box = new LayoutBox(2, 2, 0, 0, 2, 2);

        OverlayComposer.Compose(canvas, canvasWidth, canvasHeight, frame, 2, 2, box, 0.5f, false);

        Assert.Equal(127, AlphaAt(canvas, canvasWidth, 3, 0));
        Assert.Equal(255, AlphaAt(canvas, canvasWidth, 0, 0));
    }

    [Fact]
    public void DebugBorderPaintsTheEdges()
    {
        const int canvasWidth = 8;
        const int canvasHeight = 8;
        var canvas = new byte[canvasWidth * canvasHeight * 4];
        var frame = RedFrame(2, 2);

        OverlayComposer.Compose(canvas, canvasWidth, canvasHeight, frame, 2, 2, default, 0f, true);

        Assert.Equal(229, AlphaAt(canvas, canvasWidth, 0, 0));
        Assert.Equal(229, AlphaAt(canvas, canvasWidth, canvasWidth - 1, canvasHeight - 1));
        // Two-pixel border: the middle stays untouched.
        Assert.Equal(0, AlphaAt(canvas, canvasWidth, 4, 4));
    }

    [Fact]
    public void TransparentFramePixelsLeaveTheCanvasAlone()
    {
        const int canvasWidth = 2;
        const int canvasHeight = 1;
        var canvas = new byte[canvasWidth * canvasHeight * 4];
        var frame = new byte[2 * 1 * 4]; // all zero: fully transparent

        OverlayComposer.Compose(canvas, canvasWidth, canvasHeight, frame, 2, 1, new LayoutBox(2, 1, 0, 0, 2, 1), 0f, false);

        Assert.All(canvas, value => Assert.Equal(0, value));
    }
}

public class FrameStatsTests
{
    private static byte[] Frame(byte alpha, int width, int height)
    {
        var frame = new byte[width * height * 4];
        for (var i = 3; i < frame.Length; i += 4)
        {
            frame[i] = alpha;
        }

        return frame;
    }

    [Fact]
    public void ReportsAnEntirelyEmptyMask()
    {
        var stats = FrameStats.Compute(Frame(0, 64, 64), 64, 64);

        Assert.Equal(0, stats.MaxAlpha);
        Assert.Equal(0, stats.NonZeroRatio);
    }

    [Fact]
    public void ReportsAFullyOpaqueMask()
    {
        var stats = FrameStats.Compute(Frame(255, 64, 64), 64, 64);

        Assert.Equal(255, stats.MaxAlpha);
        Assert.Equal(1.0, stats.NonZeroRatio);
        Assert.Equal(255, stats.MeanAlpha, 3);
    }

    [Fact]
    public void SamplesLargeFramesWithoutWalkingEveryPixel()
    {
        var stats = FrameStats.Compute(Frame(200, 1920, 1080), 1920, 1080);

        Assert.Equal(200, stats.MaxAlpha);
        Assert.Equal(1.0, stats.NonZeroRatio);
    }

    [Fact]
    public void RejectsBuffersThatAreTooSmall()
    {
        var stats = FrameStats.Compute(new byte[16], 100, 100);

        Assert.Equal(default, stats);
    }
}