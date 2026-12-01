using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using LopHoc.Common;
using Xunit;

public class ChannelTests
{
    static async Task<(NetworkStream Teacher, NetworkStream Agent, TcpListener L)> PairAsync()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var c = new TcpClient();
        var connect = c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)l.LocalEndpoint).Port);
        var s = await l.AcceptTcpClientAsync();
        await connect;
        return (s.GetStream(), c.GetStream(), l);
    }

    [Fact]
    public async Task Handshake_and_messages_roundtrip_both_ways()
    {
        var (t, a, l) = await PairAsync();
        var key = SecureChannel.DeriveMasterKey("ma-lop-10A1");
        var info = new AgentInfo { Machine = "PC-07", User = "hocsinh" };

        var teacherTask = SecureChannel.AcceptAsTeacherAsync(t, key, default);
        var agentCh = await SecureChannel.ConnectAsAgentAsync(a, key, info, default);
        var (teacherCh, got) = await teacherTask;
        Assert.Equal("PC-07", got.Machine);

        await teacherCh.SendJsonAsync(MsgType.Lock, new LockDto { Text = "Chú ý" });
        var (type, payload) = await agentCh.ReceiveAsync();
        Assert.Equal(MsgType.Lock, type);
        Assert.Equal("Chú ý", Json.Parse<LockDto>(payload).Text);

        var img = RandomNumberGenerator.GetBytes(200_000);
        await agentCh.SendAsync(MsgType.Thumbnail, img);
        await agentCh.SendAsync(MsgType.Pong);
        var r1 = await teacherCh.ReceiveAsync();
        var r2 = await teacherCh.ReceiveAsync();
        Assert.Equal(MsgType.Thumbnail, r1.Type);
        Assert.Equal(img, r1.Payload);
        Assert.Equal(MsgType.Pong, r2.Type);
        Assert.Empty(r2.Payload);
        l.Stop();
    }

    [Fact]
    public async Task Wrong_class_key_is_rejected()
    {
        var (t, a, l) = await PairAsync();
        var teacherTask = SecureChannel.AcceptAsTeacherAsync(t, SecureChannel.DeriveMasterKey("dung"), default);
        var agentTask = SecureChannel.ConnectAsAgentAsync(a, SecureChannel.DeriveMasterKey("sai"), new AgentInfo(), default);
        await Assert.ThrowsAsync<AuthenticationFailedException>(() => teacherTask);
        t.Dispose();
        await Assert.ThrowsAnyAsync<Exception>(() => agentTask);
        l.Stop();
    }

    [Fact]
    public async Task Tampered_frame_is_rejected()
    {
        var key = SecureChannel.DeriveMasterKey("k");
        var (t, a, l) = await PairAsync();
        var teacherTask = SecureChannel.AcceptAsTeacherAsync(t, key, default);
        var agentCh = await SecureChannel.ConnectAsAgentAsync(a, key, new AgentInfo(), default);
        var (teacherCh, _) = await teacherTask;

        // Gửi "gói tin" giả mạo trực tiếp lên socket: phải bị từ chối khi giải mã.
        var fake = new byte[4 + 16 + 5];
        BitConverter.GetBytes(21u).CopyTo(fake, 0);
        await t.WriteAsync(fake);
        await Assert.ThrowsAnyAsync<CryptographicException>(() => agentCh.ReceiveAsync());
        l.Stop();
    }

    [Fact]
    public void Beacon_and_app_list_parse()
    {
        Assert.True(Discovery.TryParseBeacon(Discovery.MakeBeacon(47800, "P.201"), out var port, out var room));
        Assert.Equal(47800, port);
        Assert.Equal("P.201", room);
        Assert.False(Discovery.TryParseBeacon("hello"u8.ToArray(), out _, out _));
        Assert.Equal(new[] { "winword", "chrome", "powerpnt" }, Json.ParseAppList("WINWORD.exe, chrome; \"POWERPNT\"\nchrome"));
    }
}
