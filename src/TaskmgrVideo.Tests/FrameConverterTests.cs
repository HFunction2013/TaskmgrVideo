using TaskmgrVideo.Logic;
using Xunit;

namespace TaskmgrVideo.Tests;

public class FrameConverterTests
{
    [Fact]
    public void EdgeMaskBecomesPremultipliedAccentPixels()
    {
        var converter = new FrameConverter(EdgeStyle.Neon, EdgeColor.Blue, gain: 1.0);
        var source = new byte[] { 0, 128, 255 };
        var destination = new byte[source.Length * 4];

        converter.Convert(source, destination);

        // Pixel 0: black input stays transparent.
        Assert.Equal(0, destination[3]);
        // Pixel 1: accent blue tinted by the 0.5 alpha.
        Assert.Equal(6, destination[6]);
        Assert.Equal(62, destination[5]);
        Assert.Equal(93, destination[4]);
        Assert.Equal(128, destination[7]);
        // Pixel 2: full intensity.
        Assert.Equal(255, destination[11]);

        // Premultiplication invariant: no color channel exceeds its alpha.
        for (var i = 0; i < destination.Length; i += 4)
        {
            Assert.True(destination[i] <= destination[i + 3]);
            Assert.True(destination[i + 1] <= destination[i + 3]);
            Assert.True(destination[i + 2] <= destination[i + 3]);
        }
    }

    [Fact]
    public void GainRaisesAlphaAndSaturates()
    {
        var converter = new FrameConverter(EdgeStyle.Neon, EdgeColor.White, gain: 2.0);
        var source = new byte[] { 200, 255 };
        var destination = new byte[source.Length * 4];

        converter.Convert(source, destination);

        Assert.Equal(255, destination[3]);
        Assert.Equal(255, destination[7]);
    }

    [Fact]
    public void PlainFramesSwapRedAndBlueAndStayOpaque()
    {
        var converter = new FrameConverter(EdgeStyle.Plain, EdgeColor.Blue, gain: 1.0);
        var source = new byte[] { 10, 20, 30, 0 };
        var destination = new byte[4];

        converter.Convert(source, destination);

        Assert.Equal(new byte[] { 30, 20, 10, 255 }, destination);
    }

    [Fact]
    public void UndersizedDestinationIsRejected()
    {
        var converter = new FrameConverter(EdgeStyle.Neon, EdgeColor.Blue, 1.0);

        Assert.Throws<ArgumentException>(() => converter.Convert(new byte[4], new byte[4]));
    }
}