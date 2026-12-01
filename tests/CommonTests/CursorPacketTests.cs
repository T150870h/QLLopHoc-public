using LopHoc.Common;
using Xunit;

public class CursorPacketTests
{
    [Fact]
    public void Roundtrip_keeps_visibility_and_position()
    {
        var bytes = CursorPacket.Encode(true, 0.25f, 0.75f);
        Assert.Equal(CursorPacket.Size, bytes.Length);
        Assert.True(CursorPacket.TryDecode(bytes, out var visible, out var x, out var y));
        Assert.True(visible);
        Assert.Equal(0.25f, x);
        Assert.Equal(0.75f, y);
    }

    [Fact]
    public void Hidden_cursor_roundtrips_as_hidden()
    {
        Assert.True(CursorPacket.TryDecode(CursorPacket.Encode(false, 0, 0), out var visible, out _, out _));
        Assert.False(visible);
    }

    [Fact]
    public void Short_or_non_finite_packets_are_rejected()
    {
        Assert.False(CursorPacket.TryDecode(new byte[3], out _, out _, out _));
        Assert.False(CursorPacket.TryDecode(CursorPacket.Encode(true, float.NaN, 0.5f), out _, out _, out _));
        Assert.False(CursorPacket.TryDecode(CursorPacket.Encode(true, 0.5f, float.PositiveInfinity), out _, out _, out _));
    }

    [Fact]
    public void Cursor_packet_is_tiny_compared_to_a_frame()
    {
        // Lý do tồn tại của gói này: thay vì gửi lại cả khung ~100 KB mỗi lần rê chuột.
        Assert.True(CursorPacket.Size < 16);
    }
}
