using TaskmgrVideo.Logic;
using Xunit;

namespace TaskmgrVideo.Tests;

public class FilterAndArgumentTests
{
    private static DecodeRequest Neon(int width = 640, int height = 360) => new()
    {
        InputPath = "/videos/clip.mp4",
        Width = width,
        Height = height,
        Style = EdgeStyle.Neon,
        EdgeLow = 0.06,
        EdgeHigh = 0.22,
        EdgeContrast = 1.8,
    };

    [Fact]
    public void NeonGraphRunsEdgeDetectionOnGray()
    {
        var graph = FilterGraph.Build(Neon());

        Assert.StartsWith("scale=640:360:flags=bilinear", graph);
        Assert.Contains(",format=gray", graph);
        Assert.Contains("edgedetect=low=0.06:high=0.22", graph);
        // Hairlines disappear once scaled; the chain must thicken and lift them.
        Assert.Contains("dilation", graph);
        Assert.Contains("lut=y='min(255,clip((val-128)*1.8+138.2,0,255)*3)'", graph);
        // The eq filter is GPL-only: the chain must stick to filters the LGPL build ships.
        Assert.DoesNotContain(",eq=", graph);
        Assert.DoesNotContain("format=rgba", graph);
    }

    [Fact]
    public void FrameRateFilterComesLastSoDuplicatedFramesSkipEdgeDetection()
    {
        // fps is the filter that duplicates frames to reach the target rate: running it
        // at the end keeps those duplicates out of scale/edgedetect/dilation.
        var neon = FilterGraph.Build(Neon());
        Assert.EndsWith(",fps=30", neon);
        Assert.True(neon.IndexOf("fps=", StringComparison.Ordinal) > neon.IndexOf("lut=", StringComparison.Ordinal));

        var plain = FilterGraph.Build(Neon() with { Style = EdgeStyle.Plain, Fps = 24 });
        Assert.EndsWith(",format=rgba,fps=24", plain);
    }

    [Fact]
    public void PlainGraphSkipsEdgeDetection()
    {
        var graph = FilterGraph.Build(Neon() with { Style = EdgeStyle.Plain });

        Assert.Contains(",format=rgba", graph);
        Assert.DoesNotContain("edgedetect", graph);
    }

    [Fact]
    public void PixelFormatAndByteCountFollowStyle()
    {
        Assert.Equal("gray", FilterGraph.PixelFormat(EdgeStyle.Neon));
        Assert.Equal("rgba", FilterGraph.PixelFormat(EdgeStyle.Plain));
        Assert.Equal(640 * 360, FfmpegArguments.FrameBytes(Neon()));
        Assert.Equal(640 * 360 * 4, FfmpegArguments.FrameBytes(Neon() with { Style = EdgeStyle.Plain }));
    }

    [Fact]
    public void LoopAndSeekComeBeforeTheInput()
    {
        var args = FfmpegArguments.Build(Neon() with
        {
            Loop = true,
            Start = TimeSpan.FromSeconds(12.5),
        });

        var inputIndex = args.IndexOf("-i");
        Assert.True(inputIndex > 0);
        Assert.True(args.IndexOf("-stream_loop") < inputIndex);
        Assert.True(args.IndexOf("-1") < inputIndex);
        Assert.True(args.IndexOf("-ss") < inputIndex);
        Assert.Equal("12.5", args[args.IndexOf("-ss") + 1]);
        // No real-time pacing: FFmpeg decodes ahead into the read-ahead buffer.
        Assert.DoesNotContain("-re", args);
        Assert.Equal("12.5", args[inputIndex - 1]);
        Assert.Equal("/videos/clip.mp4", args[inputIndex + 1]);
        Assert.Equal("pipe:1", args[^1]);
        Assert.Contains("-an", args);
    }

    [Fact]
    public void NoLoopAndNoSeekKeepsTheCommandMinimal()
    {
        var args = FfmpegArguments.Build(Neon() with { Loop = false });

        Assert.DoesNotContain("-stream_loop", args);
        Assert.DoesNotContain("-ss", args);
        Assert.Equal("gray", args[args.IndexOf("-pix_fmt") + 1]);
    }

    [Fact]
    public void EmptyInputPathIsRejected()
    {
        Assert.Throws<ArgumentException>(() => FfmpegArguments.Build(Neon() with { InputPath = " " }));
    }

    [Fact]
    public void LutExpressionMatchesEqMath()
    {
        // eq contrast=1.8 brightness=0.04 on 0..255 then min(255, val*3).
        Assert.Equal("min(255,clip((val-128)*1.8+138.2,0,255)*3)", FilterGraph.LutExpression(1.8));
        Assert.Contains("1.25+138.2", FilterGraph.LutExpression(1.25));
    }

    [Fact]
    public void GraphNumbersUseInvariantCulture()
    {
        var graph = FilterGraph.Build(Neon() with { EdgeLow = 0.125, EdgeContrast = 1.25 });

        Assert.Contains("low=0.125", graph);
        Assert.Contains("*1.25+", graph);
        Assert.DoesNotContain("0,125", graph);
    }
}