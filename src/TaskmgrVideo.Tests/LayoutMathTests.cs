using TaskmgrVideo.Logic;
using Xunit;

namespace TaskmgrVideo.Tests;

public class LayoutMathTests
{
    [Fact]
    public void StretchFillsTheWholeChart()
    {
        var box = LayoutMath.Compute(1000, 400, 16.0 / 9.0, FitMode.Stretch, int.MaxValue);

        Assert.Equal(0f, box.X);
        Assert.Equal(0f, box.Y);
        Assert.Equal(1000f, box.Width);
        Assert.Equal(400f, box.Height);
        Assert.Equal(1000, box.DecodeWidth);
        Assert.Equal(400, box.DecodeHeight);
    }

    [Fact]
    public void ContainKeepsAspectAndCenters()
    {
        var box = LayoutMath.Compute(1000, 400, 2.0, FitMode.Contain, int.MaxValue);

        Assert.Equal(800f, box.Width);
        Assert.Equal(400f, box.Height);
        Assert.Equal(100f, box.X);
        Assert.Equal(0f, box.Y);
    }

    [Fact]
    public void CoverCropsInsteadOfLetterboxing()
    {
        var box = LayoutMath.Compute(1000, 400, 16.0 / 9.0, FitMode.Cover, int.MaxValue);

        // 16:9 inside a 2.5:1 window: width is the limiting side, height overflows.
        Assert.Equal(1000f, box.Width);
        Assert.Equal(1000 / (16.0 / 9.0), box.Height, 3);
        Assert.True(box.Y < 0);
    }

    [Fact]
    public void DecodeResolutionIsCappedByThePixelBudget()
    {
        var box = LayoutMath.Compute(3840, 1600, 16.0 / 9.0, FitMode.Stretch, 1280 * 720);

        Assert.True(box.DecodeWidth * box.DecodeHeight <= 1280 * 720);
        Assert.Equal(3840.0 / 1600.0, box.DecodeWidth / (double)box.DecodeHeight, 1);
        // The destination still covers the full chart; D2D upscales.
        Assert.Equal(3840f, box.Width);
    }

    [Fact]
    public void DegenerateInputsProduceTheMinimumBox()
    {
        var box = LayoutMath.Compute(0, 0, 16.0 / 9.0, FitMode.Cover);

        Assert.Equal(2, box.DecodeWidth);
        Assert.Equal(2, box.DecodeHeight);
        Assert.Equal(0f, box.Width);
    }

    [Fact]
    public void SizeChangeIgnoresSmallJitter()
    {
        var a = new LayoutBox(640, 360, 0, 0, 640, 360);
        var b = new LayoutBox(644, 362, 0, 0, 644, 362);
        var c = new LayoutBox(720, 405, 0, 0, 720, 405);

        Assert.False(LayoutMath.SizeChanged(a, b));
        Assert.True(LayoutMath.SizeChanged(a, c));
    }
}