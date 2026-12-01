using LopHoc.Common;
using Xunit;

public class RoomPolicyTests
{
    [Theory]
    [InlineData("P1", "P2", true)]
    [InlineData("P1", "p1", false)]   // không phân biệt hoa thường
    [InlineData("P1", "P1", false)]
    [InlineData("P1", "", false)]     // bản cũ chưa báo phòng: chưa kết luận sai phòng
    [InlineData("", "P2", false)]     // giáo viên chưa đặt tên phòng
    [InlineData("", "", false)]
    public void Mismatch_only_when_both_rooms_are_known_and_different(string teacher, string agent, bool expected)
        => Assert.Equal(expected, RoomPolicy.IsMismatch(teacher, agent));

    [Fact]
    public void Badge_shows_room_and_build_number()
        => Assert.Equal("P2 · v465633", RoomPolicy.Badge(new AgentInfo { Room = "P2", Number = 465633 }));

    [Fact]
    public void Old_agents_show_unknown_room_and_old_build()
        => Assert.Equal("? · bản cũ", RoomPolicy.Badge(new AgentInfo { Number = 0 })); // Number mặc định lấy từ BuildInfo của tiến trình test, nên đặt rõ

    [Fact]
    public void Only_a_wrong_room_needs_attention()
    {
        Assert.True(RoomPolicy.NeedsAttention("P1", new AgentInfo { Room = "P2", Number = 465633 }));
        Assert.False(RoomPolicy.NeedsAttention("P1", new AgentInfo { Room = "P1", Number = 465633 }));
        Assert.False(RoomPolicy.NeedsAttention("P1", new AgentInfo())); // bản cũ: chỉ hiện nhãn "bản cũ"
    }

    [Fact]
    public void Room_survives_the_handshake_json_and_old_agents_default_to_empty()
    {
        var sent = Json.Parse<AgentInfo>(Json.Bytes(new AgentInfo { Machine = "PC", Room = "P2" }));
        Assert.Equal("P2", sent.Room);
        var old = Json.Parse<AgentInfo>(System.Text.Encoding.UTF8.GetBytes("{\"machine\":\"PC\",\"user\":\"hs\"}"));
        Assert.Equal("", old.Room);
    }

    [Fact]
    public void Details_text_mentions_room_and_version()
    {
        var d = RoomPolicy.Details(new AgentInfo { Machine = "PC-01", User = "hs", Room = "P1", Version = "0.1.465633", Number = 465633 });
        Assert.Contains("Phòng: P1", d);
        Assert.Contains("0.1.465633", d);
        Assert.Contains("bản cũ", RoomPolicy.Details(new AgentInfo { Machine = "PC", Number = 0 }));
    }
}
