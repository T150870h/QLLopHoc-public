using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace LopHoc.Common;

/// <summary>
/// Máy giáo viên phát "đèn hiệu" UDP broadcast mỗi 2 giây: "LOPHOC1|cổng TCP|tên phòng".
/// Agent nghe đèn hiệu để biết IP máy giáo viên rồi tự kết nối TCP tới đó.
/// </summary>
public static class Discovery
{
    public static byte[] MakeBeacon(int tcpPort, string room) =>
        Encoding.UTF8.GetBytes($"{ProtocolInfo.Magic}|{tcpPort}|{room}");

    public static bool TryParseBeacon(byte[] data, out int tcpPort, out string room)
    {
        tcpPort = 0; room = "";
        string text;
        try { text = Encoding.UTF8.GetString(data); } catch { return false; }
        var parts = text.Split('|');
        if (parts.Length < 3 || parts[0] != ProtocolInfo.Magic) return false;
        if (!int.TryParse(parts[1], out tcpPort) || tcpPort is <= 0 or > 65535) return false;
        room = parts[2];
        return true;
    }

    /// <summary>
    /// Nghe đèn hiệu của máy giáo viên trên mạng nội bộ tối đa <paramref name="timeout"/>.
    /// Trả về địa chỉ TCP của máy giáo viên (IP người gửi + cổng trong đèn hiệu), hoặc null nếu không nghe thấy gì
    /// (khác mạng, mạng chặn broadcast, hoặc cổng đang bị chiếm). <paramref name="reject"/> bỏ qua địa chỉ không muốn dùng.
    /// </summary>
    public static async Task<IPEndPoint?> ListenForBeaconAsync(
        int discoveryPort, string room, TimeSpan timeout, Func<IPEndPoint, bool>? reject, CancellationToken ct)
    {
        UdpClient udp;
        try
        {
            udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, discoveryPort));
        }
        catch (SocketException) { return null; }

        using (udp)
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            cts.CancelAfter(timeout);
            try
            {
                while (true)
                {
                    var r = await udp.ReceiveAsync(cts.Token);
                    if (!TryParseBeacon(r.Buffer, out var port, out var beaconRoom)) continue;
                    if (room.Length > 0 && !string.Equals(room, beaconRoom, StringComparison.OrdinalIgnoreCase)) continue;
                    var ep = new IPEndPoint(r.RemoteEndPoint.Address, port);
                    if (reject != null && reject(ep)) continue;
                    return ep;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; } // hết thời gian chờ
            catch (SocketException) { return null; }
        }
    }

    /// <summary>Địa chỉ broadcast của từng card mạng IPv4 đang hoạt động, cộng 255.255.255.255.</summary>
    public static List<IPAddress> BroadcastAddresses()
    {
        var list = new List<IPAddress> { IPAddress.Broadcast };
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                    var ip = ua.Address.GetAddressBytes();
                    var mask = ua.IPv4Mask.GetAddressBytes();
                    var b = new byte[4];
                    for (int i = 0; i < 4; i++) b[i] = (byte)(ip[i] | ~mask[i]);
                    var addr = new IPAddress(b);
                    if (!list.Contains(addr)) list.Add(addr);
                }
            }
        }
        catch { /* bỏ qua */ }
        return list;
    }
}
