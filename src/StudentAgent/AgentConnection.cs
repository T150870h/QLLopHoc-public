using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using LopHoc.Common;

namespace LopHoc.Agent;

/// <summary>
/// Tìm máy giáo viên, kết nối, nhận lệnh và gửi ảnh màn hình / trạng thái / cảnh báo.
/// Tự kết nối lại khi mất mạng hoặc máy giáo viên khởi động lại.
/// </summary>
sealed class AgentConnection
{
    readonly AgentConfig _cfg;
    readonly Action<MsgType, byte[]> _onCommand;
    readonly Func<StatusDto> _status;
    readonly Action<bool> _onConnectionChanged;
    readonly ConcurrentQueue<AlertDto> _pendingAlerts = new();
    readonly Dictionary<string, DateTime> _wrongKeyTeachers = new(); // máy GV khác mã lớp: bỏ qua một lúc
    byte[]? _key;
    volatile SecureChannel? _channel;
    IPEndPoint? _lastEndpoint;
    bool _lastViaLan;                                                  // địa chỉ vừa chọn đến từ đèn hiệu LAN (không phải TeacherHost)
    bool _lastViaHostList;                                             // địa chỉ vừa chọn lấy từ danh sách TeacherHost
    string _lastHow = "";
    readonly List<string> _hosts;                                      // các địa chỉ máy giáo viên trong cấu hình (có thể nhiều)
    int _hostIndex;
    readonly Dictionary<string, DateTime> _unreachableLan = new();     // địa chỉ LAN nghe được nhưng kết nối thất bại: tạm bỏ, quay về TeacherHost

    /// <summary>Giáo viên đang mở xem lớn màn hình máy này.</summary>
    public volatile bool FullView;
    /// <summary>Khoảng cách giữa hai khung khi giáo viên xem lớn (250 ms ≈ 4 khung/giây).</summary>
    const int FullViewIntervalMs = 250;
    public bool Connected => _channel != null;

    public AgentConnection(AgentConfig cfg, Action<MsgType, byte[]> onCommand, Func<StatusDto> status, Action<bool> onConnectionChanged)
    {
        _cfg = cfg;
        _hosts = TeacherHosts.Parse(cfg.TeacherHost);
        _onCommand = onCommand;
        _status = status;
        _onConnectionChanged = onConnectionChanged;
    }

    public void Start() => Task.Run(RunAsync);

    async Task RunAsync()
    {
        _key = SecureChannel.DeriveMasterKey(_cfg.ClassKey);
        var info = new AgentInfo
        {
            Machine = Environment.MachineName,
            User = Environment.UserName,
            Os = Environment.OSVersion.VersionString,
            Room = _cfg.Room, // giáo viên hiện tên phòng này trên ô máy và cảnh báo nếu khác phòng của mình
            // Chỉ nhận cập nhật khi máy này có tác vụ cập nhật chạy bằng quyền hệ thống (do bộ cài mới tạo); bộ cài cũ thì không.
            Caps = File.Exists(Path.Combine(AppContext.BaseDirectory, "LopHocUpdater.ps1")) ? new() { AgentCaps.SignedUpdate } : new(),
        };

        AgentLog.Write($"Agent {BuildInfo.Version} khoi dong. Phong='{_cfg.Room}', may giao vien='{string.Join(", ", _hosts)}', cong {_cfg.TeacherPort}, cong tin hieu {_cfg.DiscoveryPort}. Dia chi may nay: {LocalAddresses()}");

        while (true)
        {
            var established = false;
            try
            {
                var ep = _lastEndpoint = await ResolveTeacherAsync();
                AgentLog.Throttled("try", $"Thu ket noi toi {ep} ({_lastHow})");
                using var tcp = new TcpClient { NoDelay = true };
                using (var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                    await tcp.ConnectAsync(ep, connectCts.Token);

                SecureChannel ch;
                using (var hsCts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                    ch = await SecureChannel.ConnectAsAgentAsync(tcp.GetStream(), _key, info, hsCts.Token);

                using (ch)
                using (var stop = new CancellationTokenSource())
                {
                    _channel = ch;
                    established = true;
                    AgentLog.Write($"DA KET NOI may giao vien {ep} ({_lastHow}).");
                    _onConnectionChanged(true);
                    while (_pendingAlerts.TryDequeue(out var a))
                        await ch.SendJsonAsync(MsgType.Alert, a);

                    var sender = SendLoopAsync(ch, stop.Token);
                    try { await ReceiveLoopAsync(ch); }
                    finally
                    {
                        _channel = null;
                        FullView = false;
                        stop.Cancel();
                        try { await sender; } catch { /* bỏ qua */ }
                        _onConnectionChanged(false);
                    }
                }
            }
            catch (AuthenticationFailedException)
            {
                AgentLog.Throttled("auth", $"SAI MA LOP: {_lastEndpoint} la may giao vien dung giao thuc nhung khac ma lop (bo cai khac phong?). Thu lai sau 5 giay.");
                if (_lastEndpoint != null) _wrongKeyTeachers[_lastEndpoint.ToString()] = DateTime.UtcNow.AddMinutes(5);
                if (_lastViaHostList) _hostIndex++;
                await Task.Delay(TimeSpan.FromSeconds(5));
            }
            catch (Exception ex)
            {
                /* mất mạng, máy GV tắt...: thử lại */
                if (established) AgentLog.Write($"Mat ket noi voi may giao vien: {ex.GetType().Name} - {ex.Message}");
                else AgentLog.Throttled("fail:" + _lastEndpoint, $"KHONG ket noi duoc {_lastEndpoint} ({_lastHow}): {ex.GetType().Name} - {ex.Message}");
                // Nghe được đèn hiệu LAN nhưng không kết nối nổi (tường lửa, cách ly Wi-Fi...): 60 giây tới dùng TeacherHost.
                if (!established && _lastViaLan && _lastEndpoint != null)
                    _unreachableLan[_lastEndpoint.ToString()] = DateTime.UtcNow.AddSeconds(60);
                // Địa chỉ cấu hình không vào được thì lần sau thử địa chỉ kế tiếp trong danh sách.
                if (!established && _lastViaHostList) _hostIndex++;
            }
            // Thử lại nhanh để học sinh vào lại lớp ngay khi máy giáo viên mở; nhiễu ngẫu nhiên tránh 40 máy cùng gõ cửa một lúc.
            await Task.Delay(TimeSpan.FromMilliseconds(1000 + Random.Shared.Next(500)));
        }
    }

    bool IsBadEndpoint(IPEndPoint ep)
    {
        var key = ep.ToString();
        var now = DateTime.UtcNow;
        return (_wrongKeyTeachers.TryGetValue(key, out var u1) && now < u1) || (_unreachableLan.TryGetValue(key, out var u2) && now < u2);
    }

    /// <summary>Các địa chỉ IPv4 của máy này, để ghi nhật ký (xác định máy học sinh đang ở dải mạng nào so với máy giáo viên).</summary>
    static string LocalAddresses()
    {
        try
        {
            return string.Join(", ", System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254"))
                    .Select(a => $"{a.Address}/{a.PrefixLength}")));
        }
        catch { return "?"; }
    }

    async Task<IPEndPoint> ResolveTeacherAsync()
    {
        _lastViaLan = false;
        _lastViaHostList = false;
        if (_hosts.Count > 0)
        {
            // Cùng mạng nội bộ với máy giáo viên thì đi thẳng qua LAN (trễ vài ms, không phụ thuộc Tailscale / internet).
            // Không nghe thấy tín hiệu (khác dải mạng, mạng chặn broadcast...) thì thử lần lượt các địa chỉ trong TeacherHost.
            var lan = await Discovery.ListenForBeaconAsync(_cfg.DiscoveryPort, _cfg.Room, TimeSpan.FromMilliseconds(1300), IsBadEndpoint, CancellationToken.None);
            if (lan != null)
            {
                _lastViaLan = true;
                _lastHow = $"tin hieu LAN phong '{_cfg.Room}'";
                return lan;
            }
            AgentLog.Throttled("beacon", $"Khong nghe thay tin hieu may giao vien phong '{_cfg.Room}' trong mang LAN (khac dai mang / mang chan broadcast?). Dung dia chi cau hinh: {string.Join(", ", _hosts)}.");

            var host = _hosts[_hostIndex % _hosts.Count];
            IPAddress? ip;
            if (!IPAddress.TryParse(host, out ip))
            {
                // Tên máy: hỏi Tailscale trước (nhanh, không phụ thuộc MagicDNS), không có thì dùng DNS thường.
                ip = await Task.Run(() => TailscalePeers.Lookup(host));
                if (ip != null) AgentLog.Throttled("ts:" + host, $"Tailscale cho biet '{host}' la {ip}.");
                else
                {
                    try { ip = (await Dns.GetHostAddressesAsync(host)).First(a => a.AddressFamily == AddressFamily.InterNetwork); }
                    catch (Exception ex)
                    {
                        AgentLog.Throttled("dns:" + host, $"Khong tim thay may '{host}' (Tailscale chua thay may nay hoac chua cai / chua dang nhap Tailscale; DNS cung khong ra): {ex.Message}");
                        _hostIndex++;
                        throw;
                    }
                }
            }
            _lastViaHostList = true;
            _lastHow = $"dia chi cau hinh '{host}'";
            return new IPEndPoint(ip, _cfg.TeacherPort);
        }

        using var udp = new UdpClient();
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, _cfg.DiscoveryPort));
        AgentLog.Throttled("listen", $"Dang nghe tin hieu may giao vien phong '{_cfg.Room}' tren cong UDP {_cfg.DiscoveryPort}...");
        while (true)
        {
            var r = await udp.ReceiveAsync();
            if (!Discovery.TryParseBeacon(r.Buffer, out var port, out var room)) continue;
            if (_cfg.Room.Length > 0 && !string.Equals(_cfg.Room, room, StringComparison.OrdinalIgnoreCase))
            {
                AgentLog.Throttled("other:" + room, $"Bo qua tin hieu phong '{room}' tu {r.RemoteEndPoint.Address} (may nay thuoc phong '{_cfg.Room}').");
                continue;
            }
            var ep = new IPEndPoint(r.RemoteEndPoint.Address, port);
            if (_wrongKeyTeachers.TryGetValue(ep.ToString(), out var until) && DateTime.UtcNow < until) continue;
            _lastHow = $"tin hieu LAN phong '{room}'";
            return ep;
        }
    }

    async Task ReceiveLoopAsync(SecureChannel ch)
    {
        while (true)
        {
            // Máy giáo viên gửi Ping mỗi 5 giây; 30 giây không có gì nghĩa là đã mất kết nối.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var (type, payload) = await ch.ReceiveAsync(timeout.Token);
            if (type == MsgType.Ping)
            {
                _ = SafeSend(ch, MsgType.Pong, Array.Empty<byte>());
                continue;
            }
            try { _onCommand(type, payload); }
            catch (Exception) { /* lệnh lỗi không được làm sập kết nối */ }
        }
    }

    async Task SendLoopAsync(SecureChannel ch, CancellationToken ct)
    {
        var nextThumb = DateTime.MinValue;
        var nextFull = DateTime.MinValue;
        var nextStatus = DateTime.MinValue;
        // Màn hình không đổi thì không gửi lại (chỉ làm mới thưa). Lớp học phần lớn là màn hình đứng yên.
        var fullGate = new FrameGate(TimeSpan.FromSeconds(3)); // ngắn hơn: người xem mới mở cửa sổ không phải chờ lâu
        var thumbGate = new FrameGate(TimeSpan.FromSeconds(10));
        var wasFullView = false;
        while (!ct.IsCancellationRequested)
        {
            var now = DateTime.UtcNow;
            var screen = SystemInformation.VirtualScreen;

            var fullView = FullView;
            if (fullView && !wasFullView) fullGate.Reset(); // vừa mở xem: gửi ngay khung đầu tiên
            wasFullView = fullView;
            if (fullView && now >= nextFull)
            {
                nextFull = now.AddMilliseconds(FullViewIntervalMs);
                var jpg = ScreenCapture.CaptureJpeg(screen, 1600, 65, true);
                if (jpg != null && fullGate.ShouldSend(jpg, now)) await ch.SendAsync(MsgType.FullFrame, jpg, ct);
            }
            if (now >= nextThumb)
            {
                nextThumb = now.AddMilliseconds(Math.Max(500, _cfg.ThumbnailIntervalMs));
                var jpg = ScreenCapture.CaptureJpeg(screen, _cfg.ThumbnailWidth, 50, true);
                if (jpg != null && thumbGate.ShouldSend(jpg, now)) await ch.SendAsync(MsgType.Thumbnail, jpg, ct);
            }
            if (now >= nextStatus)
            {
                nextStatus = now.AddSeconds(2);
                await ch.SendJsonAsync(MsgType.Status, _status(), ct);
            }
            // Ngủ đúng tới lần việc kế tiếp thay vì nhịp cố định 100 ms (nhịp cố định cộng thêm tới 100 ms trễ vào mọi khung).
            var due = nextStatus;
            if (nextThumb < due) due = nextThumb;
            if (FullView && nextFull < due) due = nextFull;
            var wait = (due - DateTime.UtcNow).TotalMilliseconds;
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(wait, 5, 100)), ct);
        }
    }

    /// <summary>Gửi cảnh báo. Nếu đang mất kết nối thì giữ lại và gửi khi kết nối lại.</summary>
    public void SendAlert(AlertDto alert)
    {
        var ch = _channel;
        if (ch == null) { Enqueue(alert); return; }
        _ = Task.Run(async () =>
        {
            try { await ch.SendJsonAsync(MsgType.Alert, alert); }
            catch { Enqueue(alert); }
        });
    }

    /// <summary>Báo cho giáo viên biết file vừa nhận thành công hay lỗi.</summary>
    public void SendFileResult(FileResultDto result)
    {
        var ch = _channel;
        if (ch != null) _ = SafeSend(ch, MsgType.FileResult, Json.Bytes(result));
    }

    /// <summary>Chụp một ảnh màn hình đầy đủ gửi về cho giáo viên (chụp ảnh cả lớp). Chạy nền, không chặn vòng gửi.</summary>
    public void SendSnapshot()
    {
        var ch = _channel;
        if (ch == null) return;
        _ = Task.Run(async () =>
        {
            var jpg = ScreenCapture.CaptureJpeg(SystemInformation.VirtualScreen, 1600, 70, true);
            if (jpg != null) await SafeSend(ch, MsgType.SnapshotImage, jpg);
        });
    }

    public void SendStatusNow()
    {
        var ch = _channel;
        if (ch != null) _ = SafeSend(ch, MsgType.Status, Json.Bytes(_status()));
    }

    void Enqueue(AlertDto a)
    {
        _pendingAlerts.Enqueue(a);
        while (_pendingAlerts.Count > 100) _pendingAlerts.TryDequeue(out _);
    }

    static async Task SafeSend(SecureChannel ch, MsgType t, byte[] p)
    {
        try { await ch.SendAsync(t, p); } catch { /* bỏ qua */ }
    }
}
