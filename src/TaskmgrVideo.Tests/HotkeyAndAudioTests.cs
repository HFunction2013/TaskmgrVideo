using TaskmgrVideo.Logic;
using Xunit;

namespace TaskmgrVideo.Tests;

public class HotkeyTests
{
    [Theory]
    [InlineData(PlayerHotkeys.VkSpace, PlayerCommand.TogglePause)]
    [InlineData(PlayerHotkeys.VkLeft, PlayerCommand.SeekBackward)]
    [InlineData(PlayerHotkeys.VkRight, PlayerCommand.SeekForward)]
    [InlineData(PlayerHotkeys.VkUp, PlayerCommand.VolumeUp)]
    [InlineData(PlayerHotkeys.VkDown, PlayerCommand.VolumeDown)]
    [InlineData(PlayerHotkeys.VkM, PlayerCommand.ToggleMute)]
    public void PlaybackKeysMapToCommands(int virtualKey, PlayerCommand expected)
    {
        Assert.Equal(expected, PlayerHotkeys.Map(virtualKey));
    }

    [Theory]
    [InlineData(0x41)] // A
    [InlineData(0x0D)] // Enter
    [InlineData(0x09)] // Tab
    [InlineData(0x1B)] // Esc
    public void OtherKeysAreNotSwallowed(int virtualKey)
    {
        Assert.Null(PlayerHotkeys.Map(virtualKey));
    }

    [Theory]
    [InlineData(50, PlayerCommand.VolumeUp, 55)]
    [InlineData(99, PlayerCommand.VolumeUp, 100)]
    [InlineData(2, PlayerCommand.VolumeDown, 0)]
    [InlineData(100, PlayerCommand.VolumeDown, 95)]
    public void VolumeStepsByFiveAndClampsTo100(int volume, PlayerCommand command, int expected)
    {
        Assert.Equal(expected, PlayerHotkeys.AdjustVolume(volume, command));
    }
}

public class SeekMathTests
{
    [Fact]
    public void SeekForwardAndBackwardMoveByTheDelta()
    {
        var duration = TimeSpan.FromSeconds(60);
        Assert.Equal(
            TimeSpan.FromSeconds(15),
            SeekMath.Resolve(TimeSpan.FromSeconds(10), 5, duration, loop: false));
        Assert.Equal(
            TimeSpan.FromSeconds(5),
            SeekMath.Resolve(TimeSpan.FromSeconds(10), -5, duration, loop: false));
    }

    [Fact]
    public void ClampsAtTheEndsWhenNotLooping()
    {
        var duration = TimeSpan.FromSeconds(12);
        Assert.Equal(duration, SeekMath.Resolve(TimeSpan.FromSeconds(10), 5, duration, loop: false));
        Assert.Equal(TimeSpan.Zero, SeekMath.Resolve(TimeSpan.FromSeconds(2), -5, duration, loop: false));
    }

    [Fact]
    public void LoopingWrapsAroundBothEnds()
    {
        var duration = TimeSpan.FromSeconds(12);
        Assert.Equal(TimeSpan.FromSeconds(3), SeekMath.Resolve(TimeSpan.FromSeconds(10), 5, duration, loop: true));
        Assert.Equal(TimeSpan.FromSeconds(9), SeekMath.Resolve(TimeSpan.FromSeconds(2), -5, duration, loop: true));
    }

    [Fact]
    public void UnknownDurationNeverGoesBelowZero()
    {
        Assert.Equal(TimeSpan.Zero, SeekMath.Resolve(TimeSpan.FromSeconds(1), -5, null, loop: true));
        Assert.Equal(TimeSpan.FromSeconds(7), SeekMath.Resolve(TimeSpan.FromSeconds(2), 5, null, loop: true));
    }
}

public class AudioArgumentsTests
{
    private static AudioRequest Request() => new()
    {
        InputPath = "/videos/clip.mp4",
        Loop = true,
        Start = TimeSpan.FromSeconds(12.5),
    };

    [Fact]
    public void EmitsStereo16BitPcmAt44kOnStdout()
    {
        var args = AudioArguments.Build(Request());

        Assert.Contains("-vn", args);
        Assert.Equal("2", args[args.IndexOf("-ac") + 1]);
        Assert.Equal("44100", args[args.IndexOf("-ar") + 1]);
        Assert.Equal("s16le", args[args.IndexOf("-f") + 1]);
        Assert.Equal("pipe:1", args[^1]);
        Assert.DoesNotContain("-af", args);
        Assert.DoesNotContain("-re", args);
    }

    [Fact]
    public void LoopAndSeekComeBeforeTheInput()
    {
        var args = AudioArguments.Build(Request());
        var inputIndex = args.IndexOf("-i");

        Assert.True(args.IndexOf("-stream_loop") < inputIndex);
        Assert.Equal("12.5", args[args.IndexOf("-ss") + 1]);
        Assert.True(args.IndexOf("-ss") < inputIndex);
        Assert.Equal("/videos/clip.mp4", args[inputIndex + 1]);
    }

    [Fact]
    public void NoLoopAndNoSeekKeepTheCommandMinimal()
    {
        var args = AudioArguments.Build(new AudioRequest { InputPath = "/videos/clip.mp4", Loop = false });

        Assert.DoesNotContain("-stream_loop", args);
        Assert.DoesNotContain("-ss", args);
    }

    [Fact]
    public void EmptyInputPathIsRejected()
    {
        Assert.Throws<ArgumentException>(() => AudioArguments.Build(new AudioRequest { InputPath = " " }));
    }

    [Fact]
    public void ByteRateMatchesThePcmContract()
    {
        Assert.Equal(44100 * 2 * 2, AudioArguments.BytesPerSecond);
    }
}

public class PcmGainTests
{
    private static byte[] Samples(params short[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            bytes[i * 2] = (byte)(samples[i] & 0xFF);
            bytes[i * 2 + 1] = (byte)((samples[i] >> 8) & 0xFF);
        }

        return bytes;
    }

    private static short Read(byte[] bytes, int index) =>
        (short)(bytes[index * 2] | (bytes[index * 2 + 1] << 8));

    [Fact]
    public void HalfVolumeHalvesTheSamples()
    {
        var pcm = Samples(1000, -1000, 32767, -32768);
        PcmGain.Apply(pcm, 0, pcm.Length, 0.5);

        Assert.Equal(500, Read(pcm, 0));
        Assert.Equal(-500, Read(pcm, 1));
        Assert.Equal(16384, Read(pcm, 2));
        Assert.Equal(-16384, Read(pcm, 3));
    }

    [Fact]
    public void MuteSilencesEverySample()
    {
        var pcm = Samples(12345, -23456, 32767, -32768);
        PcmGain.Apply(pcm, 0, pcm.Length, 0);

        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(0, Read(pcm, i));
        }
    }

    [Fact]
    public void UnityGainLeavesSamplesBitExact()
    {
        var pcm = Samples(12345, -23456, 32767, -32768);
        var copy = (byte[])pcm.Clone();
        PcmGain.Apply(pcm, 0, pcm.Length, 1.0);

        Assert.Equal(copy, pcm);
    }

    [Fact]
    public void TrailingTornByteIsIgnored()
    {
        var pcm = new byte[] { 0x10, 0x00, 0x7F };
        PcmGain.Apply(pcm, 0, pcm.Length, 0.5);

        Assert.Equal(8, (short)(pcm[0] | (pcm[1] << 8)));
        Assert.Equal(0x7F, pcm[2]);
    }

    [Fact]
    public void FactorCombinesVolumeAndMute()
    {
        Assert.Equal(1.0, PcmGain.Factor(100, false));
        Assert.Equal(0.35, PcmGain.Factor(35, false), 6);
        Assert.Equal(0.0, PcmGain.Factor(80, true));
        Assert.Equal(1.0, PcmGain.Factor(150, false));
    }
}
