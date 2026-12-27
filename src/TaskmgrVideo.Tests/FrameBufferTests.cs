using TaskmgrVideo.Logic;
using Xunit;

namespace TaskmgrVideo.Tests;

public class FrameBufferTests
{
    private const int FrameBytes = 4;

    private static byte[] Frame(int value) => BitConverter.GetBytes(value);

    private static int Value(byte[]? frame) => BitConverter.ToInt32(frame!, 0);

    /// <summary>Fills a buffer with frames 0..count-1 at 30 fps.</summary>
    private static FrameBuffer Filled(int count, int fps = 30)
    {
        var buffer = new FrameBuffer(fps, FrameBytes);
        for (var i = 0; i < count; i++)
        {
            Assert.True(buffer.Push(Frame(i)));
        }

        return buffer;
    }

    [Fact]
    public void DefaultsMatchHalfASecondPrebufferAndAOneSecondQueue()
    {
        var buffer = new FrameBuffer(30, FrameBytes);

        Assert.Equal(15, buffer.PrebufferFrames);
        Assert.Equal(30, buffer.CapacityFrames);
        var state = buffer.State;
        Assert.True(state.Buffering);
        Assert.Equal(15, state.PrebufferTarget);
        Assert.Equal(30, state.Capacity);
    }

    [Fact]
    public void QueueDepthIsCappedByTheByteBudget()
    {
        // 3.7 MB frames cannot fit 30 of them in the 64 MB budget (64 MB / 3.7 MB = 18).
        var buffer = new FrameBuffer(30, frameBytes: 3_700_000);

        Assert.Equal(18, buffer.CapacityFrames);
        // Prebuffer never exceeds half the queue so the producer can keep filling
        // while the consumer starts draining.
        Assert.Equal(9, buffer.PrebufferFrames);
    }

    [Fact]
    public void PlaybackWaitsForThePrebufferBeforeTheFirstFrame()
    {
        var buffer = new FrameBuffer(30, FrameBytes);
        byte[]? destination = null;

        for (var i = 0; i < 14; i++)
        {
            Assert.True(buffer.Push(Frame(i)));
        }

        Assert.False(buffer.TryTake(0, ref destination, out _));
        Assert.False(buffer.TryTake(1000, ref destination, out _));
        Assert.True(buffer.State.Buffering);
        Assert.Equal(0, buffer.State.Presented);

        Assert.True(buffer.Push(Frame(14)));

        Assert.True(buffer.TryTake(0, ref destination, out var sequence));
        Assert.Equal(0, sequence);
        Assert.Equal(0, Value(destination));
        Assert.False(buffer.State.Buffering);
    }

    [Fact]
    public void FramesArePresentedAtTheTargetFrameRateOnTheWallClock()
    {
        var buffer = Filled(30);
        byte[]? destination = null;

        Assert.True(buffer.TryTake(0, ref destination, out var sequence));
        Assert.Equal(0, sequence);

        // Same due frame as before: nothing new to show yet.
        Assert.False(buffer.TryTake(10, ref destination, out _));
        Assert.False(buffer.TryTake(33.3, ref destination, out _));

        Assert.True(buffer.TryTake(33.4, ref destination, out sequence));
        Assert.Equal(1, sequence);
        Assert.Equal(1, Value(destination));

        Assert.True(buffer.TryTake(66.8, ref destination, out sequence));
        Assert.Equal(2, sequence);
        Assert.Equal(2, Value(destination));

        Assert.Equal(3, buffer.State.Presented);
        Assert.Equal(0, buffer.State.Skipped);
        Assert.Equal(0, buffer.State.Underruns);
    }

    [Fact]
    public void StaleFramesAreSkippedWhenTheConsumerFallsBehind()
    {
        var buffer = Filled(30);
        byte[]? destination = null;

        Assert.True(buffer.TryTake(0, ref destination, out _)); // frame 0

        // The UI timer stalled for 200 ms: six frames are due, show the newest.
        Assert.True(buffer.TryTake(200, ref destination, out var sequence));
        Assert.Equal(6, sequence);
        Assert.Equal(6, Value(destination));

        var state = buffer.State;
        Assert.Equal(5, state.Skipped); // frames 1..5 were dropped
        Assert.Equal(2, state.Presented);
        Assert.Equal(23, state.Buffered); // 30 - 6 presented/dropped - 1 shown
    }

    [Fact]
    public void StarvationHoldsTheClockInsteadOfSkippingFrames()
    {
        var buffer = Filled(15); // exactly the prebuffer
        byte[]? destination = null;

        Assert.True(buffer.TryTake(0, ref destination, out var sequence));
        Assert.Equal(0, sequence);

        // Nothing else arrives for three seconds. A timer ticking every 15 ms must
        // keep showing whatever is left and then stop at the newest frame - never
        // jump past it.
        long? last = null;
        for (var t = 15; t <= 3000; t += 15)
        {
            if (buffer.TryTake(t, ref destination, out sequence))
            {
                last = sequence;
            }
        }

        Assert.Equal(14, last);
        Assert.Equal(14, Value(destination));
        var state = buffer.State;
        Assert.Equal(0, state.Skipped);
        Assert.True(state.Underruns >= 1);
        Assert.True(state.Starved);
        Assert.Equal(15, state.Presented);
    }

    [Fact]
    public void ReturningAfterTheOverlayWasHiddenJumpsToTheNewestFrameWithoutAnUnderrun()
    {
        var buffer = Filled(30);
        byte[]? destination = null;

        Assert.True(buffer.TryTake(0, ref destination, out _)); // frame 0

        // Nobody called TryTake for 10 s (the overlay was hidden): jump to the
        // newest frame instead of crawling through the buffered backlog, and do
        // not blame it on the decoder.
        Assert.True(buffer.TryTake(10_000, ref destination, out var sequence));
        Assert.Equal(29, sequence);
        Assert.Equal(29, Value(destination));

        var state = buffer.State;
        Assert.Equal(28, state.Skipped);
        Assert.Equal(0, state.Underruns);
        Assert.False(state.Starved);
    }

    [Fact]
    public void ProducerCatchesUpAgainAfterAnUnderrun()
    {
        var buffer = Filled(15);
        byte[]? destination = null;

        for (var t = 0; t <= 1000; t += 15)
        {
            buffer.TryTake(t, ref destination, out _);
        }

        // Frame 15 finally arrives 1 s late: it must be shown within the next frame
        // interval and nothing may be skipped in the process.
        Assert.True(buffer.Push(Frame(15)));
        long? shown = null;
        for (var t = 1005; t <= 1300 && shown is null; t += 15)
        {
            if (buffer.TryTake(t, ref destination, out var sequence))
            {
                shown = sequence;
            }
        }

        Assert.Equal(15, shown);
        Assert.Equal(15, Value(destination));
        Assert.Equal(0, buffer.State.Skipped);
        Assert.False(buffer.State.Starved);
    }

    [Fact]
    public void ProducerBlocksWhenTheQueueIsFullAndResumesWhenAFrameIsTaken()
    {
        // 30 fps, 100 ms prebuffer -> 3 frames, 200 ms queue -> 6 frames.
        var buffer = new FrameBuffer(30, FrameBytes, prebufferMilliseconds: 100, capacityMilliseconds: 200);
        Assert.Equal(6, buffer.CapacityFrames);
        Assert.Equal(3, buffer.PrebufferFrames);

        for (var i = 0; i < 6; i++)
        {
            Assert.True(buffer.Push(Frame(i)));
        }

        var started = new ManualResetEventSlim();
        var finished = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            started.Set();
            buffer.Push(Frame(6));
            finished.Set();
        }) { IsBackground = true };
        thread.Start();

        Assert.True(started.Wait(1000));
        Assert.False(finished.Wait(200)); // backpressure: the queue is full

        byte[]? destination = null;
        Assert.True(buffer.TryTake(0, ref destination, out _));

        Assert.True(finished.Wait(1000));
        Assert.Equal(6, buffer.State.Buffered);
    }

    [Fact]
    public void AbortWakesABlockedProducer()
    {
        var buffer = new FrameBuffer(30, FrameBytes, prebufferMilliseconds: 100, capacityMilliseconds: 200);
        for (var i = 0; i < 6; i++)
        {
            Assert.True(buffer.Push(Frame(i)));
        }

        var pushed = true;
        var finished = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            pushed = buffer.Push(Frame(6));
            finished.Set();
        }) { IsBackground = true };
        thread.Start();

        Thread.Sleep(100);
        Assert.False(finished.IsSet);

        buffer.Abort();

        Assert.True(finished.Wait(1000));
        Assert.False(pushed);
        byte[]? destination = null;
        Assert.False(buffer.TryTake(0, ref destination, out _));
    }

    [Fact]
    public void ShortClipStartsOnceTheProducerCompletes()
    {
        var buffer = new FrameBuffer(30, FrameBytes);
        buffer.Push(Frame(0));
        buffer.Push(Frame(1));
        buffer.Complete();

        byte[]? destination = null;
        Assert.True(buffer.TryTake(0, ref destination, out var sequence));
        Assert.Equal(0, sequence);
        Assert.True(buffer.TryTake(34, ref destination, out sequence));
        Assert.Equal(1, sequence);
        Assert.False(buffer.TryTake(68, ref destination, out _));
        Assert.Equal(0, buffer.State.Skipped);
    }

    [Fact]
    public void WaitDrainedWaitsUntilEveryFrameHasBeenTaken()
    {
        var buffer = Filled(3);
        buffer.Complete();
        byte[]? destination = null;

        Assert.True(buffer.TryTake(0, ref destination, out _));
        Assert.False(buffer.WaitDrained(TimeSpan.FromMilliseconds(100)));

        Assert.True(buffer.TryTake(34, ref destination, out _));
        Assert.False(buffer.WaitDrained(TimeSpan.FromMilliseconds(50)));

        Assert.True(buffer.TryTake(67, ref destination, out _));
        Assert.True(buffer.WaitDrained(TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public void WaitDrainedReturnsWhenAnotherThreadTakesTheLastFrame()
    {
        var buffer = Filled(2);
        buffer.Complete();
        byte[]? destination = null;
        Assert.True(buffer.TryTake(0, ref destination, out _));

        var waiter = new Thread(() => Assert.True(buffer.WaitDrained(TimeSpan.FromSeconds(5))));
        waiter.Start();
        Thread.Sleep(100);
        Assert.True(waiter.IsAlive);

        Assert.True(buffer.TryTake(34, ref destination, out _));

        Assert.True(waiter.Join(2000));
    }

    [Fact]
    public void LeasedBuffersAreRecycledAfterTheConsumerCopiesAFrame()
    {
        var buffer = new FrameBuffer(30, FrameBytes);
        var leased = new List<byte[]>();
        for (var i = 0; i < 15; i++)
        {
            var frame = buffer.Lease(FrameBytes);
            leased.Add(frame);
            BitConverter.TryWriteBytes(frame, i);
            buffer.Push(frame);
        }

        byte[]? destination = null;
        Assert.True(buffer.TryTake(0, ref destination, out _));

        var again = buffer.Lease(FrameBytes);
        Assert.Contains(leased, candidate => ReferenceEquals(candidate, again));
    }

    [Fact]
    public void AbortedBufferNeverStarts()
    {
        var buffer = Filled(20);
        buffer.Abort();

        byte[]? destination = null;
        Assert.False(buffer.TryTake(1000, ref destination, out _));
        Assert.False(buffer.WaitDrained(TimeSpan.FromMilliseconds(50)));
    }
}