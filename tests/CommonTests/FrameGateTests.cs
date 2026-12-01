using LopHoc.Common;
using Xunit;

public class FrameGateTests
{
    static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void First_frame_is_sent_then_identical_frames_are_skipped()
    {
        var gate = new FrameGate(TimeSpan.FromSeconds(10));
        var frame = new byte[] { 1, 2, 3, 4 };
        Assert.True(gate.ShouldSend(frame, T0));
        Assert.False(gate.ShouldSend(frame, T0.AddMilliseconds(250)));
        Assert.False(gate.ShouldSend(frame, T0.AddSeconds(5)));
    }

    [Fact]
    public void Changed_frame_is_sent_immediately()
    {
        var gate = new FrameGate(TimeSpan.FromSeconds(10));
        Assert.True(gate.ShouldSend(new byte[] { 1 }, T0));
        Assert.True(gate.ShouldSend(new byte[] { 2 }, T0.AddMilliseconds(100)));
        Assert.False(gate.ShouldSend(new byte[] { 2 }, T0.AddMilliseconds(200)));
    }

    [Fact]
    public void Identical_frame_is_resent_after_refresh_interval()
    {
        var gate = new FrameGate(TimeSpan.FromSeconds(10));
        var frame = new byte[] { 9, 9 };
        Assert.True(gate.ShouldSend(frame, T0));
        Assert.False(gate.ShouldSend(frame, T0.AddSeconds(9.9)));
        Assert.True(gate.ShouldSend(frame, T0.AddSeconds(10.1)));
        Assert.False(gate.ShouldSend(frame, T0.AddSeconds(11)));
    }

    [Fact]
    public void Reset_forces_next_frame_to_be_sent()
    {
        var gate = new FrameGate(TimeSpan.FromSeconds(10));
        var frame = new byte[] { 5 };
        Assert.True(gate.ShouldSend(frame, T0));
        Assert.False(gate.ShouldSend(frame, T0.AddSeconds(1)));
        gate.Reset();
        Assert.True(gate.ShouldSend(frame, T0.AddSeconds(2)));
    }
}
