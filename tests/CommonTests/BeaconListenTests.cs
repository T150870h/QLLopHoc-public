using System.Net;
using System.Net.Sockets;
using LopHoc.Common;
using Xunit;

public class BeaconListenTests
{
    static int FreeUdpPort()
    {
        using var u = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)u.Client.LocalEndPoint!).Port;
    }

    /// <summary>Phát đèn hiệu liên tục tới cổng cho tới khi bị hủy (giống máy giáo viên thật).</summary>
    static async Task SendBeaconsAsync(int port, byte[] beacon, CancellationToken ct)
    {
        using var u = new UdpClient();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await u.SendAsync(beacon, new IPEndPoint(IPAddress.Loopback, port), ct);
                await Task.Delay(50, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task Hears_the_teacher_on_the_lan_and_returns_its_tcp_endpoint()
    {
        var port = FreeUdpPort();
        using var stop = new CancellationTokenSource();
        var sender = SendBeaconsAsync(port, Discovery.MakeBeacon(47800, "P201"), stop.Token);

        var ep = await Discovery.ListenForBeaconAsync(port, "P201", TimeSpan.FromSeconds(3), null, default);
        stop.Cancel(); await sender;

        Assert.NotNull(ep);
        Assert.Equal(IPAddress.Loopback, ep!.Address);
        Assert.Equal(47800, ep.Port);
    }

    [Fact]
    public async Task Returns_null_when_nothing_is_heard_before_the_timeout()
    {
        var port = FreeUdpPort();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ep = await Discovery.ListenForBeaconAsync(port, "", TimeSpan.FromMilliseconds(300), null, default);
        Assert.Null(ep); // học sinh ở xa: quay về địa chỉ TeacherHost
        Assert.InRange(sw.ElapsedMilliseconds, 250, 2000);
    }

    [Fact]
    public async Task Ignores_beacons_for_another_room()
    {
        var port = FreeUdpPort();
        using var stop = new CancellationTokenSource();
        var sender = SendBeaconsAsync(port, Discovery.MakeBeacon(47800, "P305"), stop.Token);

        var ep = await Discovery.ListenForBeaconAsync(port, "P201", TimeSpan.FromMilliseconds(500), null, default);
        stop.Cancel(); await sender;
        Assert.Null(ep);
    }

    [Fact]
    public async Task Skips_endpoints_the_caller_rejects_so_it_can_fall_back()
    {
        var port = FreeUdpPort();
        using var stop = new CancellationTokenSource();
        var sender = SendBeaconsAsync(port, Discovery.MakeBeacon(47800, ""), stop.Token);

        var ep = await Discovery.ListenForBeaconAsync(port, "", TimeSpan.FromMilliseconds(500), _ => true, default);
        stop.Cancel(); await sender;
        Assert.Null(ep);
    }

    [Fact]
    public async Task Garbage_packets_are_ignored()
    {
        var port = FreeUdpPort();
        using var stop = new CancellationTokenSource();
        var sender = SendBeaconsAsync(port, new byte[] { 1, 2, 3, 4 }, stop.Token);

        var ep = await Discovery.ListenForBeaconAsync(port, "", TimeSpan.FromMilliseconds(400), null, default);
        stop.Cancel(); await sender;
        Assert.Null(ep);
    }

    [Fact]
    public async Task Port_already_taken_exclusively_returns_null_instead_of_throwing()
    {
        using var hog = new UdpClient(new IPEndPoint(IPAddress.Any, 0)); // không bật ReuseAddress
        var port = ((IPEndPoint)hog.Client.LocalEndPoint!).Port;
        var ep = await Discovery.ListenForBeaconAsync(port, "", TimeSpan.FromMilliseconds(200), null, default);
        Assert.Null(ep);
    }
}
