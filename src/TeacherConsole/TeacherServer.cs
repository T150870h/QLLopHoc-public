using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using LopHoc.Common;

namespace LopHoc.Teacher;

/// <summary>Một máy học sinh đang kết nối.</summary>
sealed class StudentSession
{
    readonly SecureChannel _channel;
    readonly Channel<(MsgType, byte[])> _commands = Channel.CreateUnbounded<(MsgType, byte[])>();
    readonly SemaphoreSlim _signal = new(0);
    byte[]? _latestFrame;
    byte[]? _latestCursor;

    public AgentInfo Info { get; }
    public IPEndPoint Remote { get; }
    public string Key => Info.Machine.ToUpperInvariant();
    public StatusDto Status { get; set; } = new();
    public DateTime LastSeen { get; set; } = DateTime.UtcNow;
    public CancellationTokenSource Cts { get; } = new();

    public StudentSession(SecureChannel channel, AgentInfo info, IPEndPoint remote)
    {
        _channel = channel;
        Info = info;
        Remote = remote;
    }

    public void Send(MsgType type, byte[]? payload = null)
    {
        _commands.Writer.TryWrite((type, payload ?? Array.Empty<byte>()));
        _signal.Release();
    }

    public void SendJson<T>(MsgType type, T value) => Send(type, Json.Bytes(value));

    /// <summary>Khung hình trình chiếu: chỉ giữ khung mới nhất, máy chậm sẽ bỏ qua khung cũ thay vì bị dồn.</summary>
    public void SetFrame(byte[] jpeg)
    {
        Interlocked.Exchange(ref _latestFrame, jpeg);
        _signal.Release();
    }

    /// <summary>Có khung trình chiếu chưa gửi đi (máy này chưa theo kịp khung trước).</summary>
    public bool HasPendingFrame => Volatile.Read(ref _latestFrame) != null;

    /// <summary>
    /// Gửi một file cho máy này theo từng đoạn 128 KB. Mỗi đoạn là một khung riêng chen với lệnh khác trên cùng kênh,
    /// nên lệnh Khóa / Mở khóa không phải chờ cả file gửi xong. Ném lỗi nếu mất kết nối giữa chừng.
    /// </summary>
    public async Task SendFileAsync(int id, string path, string name, long size, string sha256, CancellationToken ct, Action<FileStartDto>? customize = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, Cts.Token);
        var token = linked.Token;
        var start = new FileStartDto { Id = id, Name = name, Size = size, Sha256 = sha256 };
        customize?.Invoke(start);
        await _channel.SendJsonAsync(MsgType.FileStart, start, token);

        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(FileChunkPacket.HeaderSize + FileChunkPacket.ChunkSize);
        try
        {
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan | FileOptions.Asynchronous);
            long offset = 0;
            while (true)
            {
                var read = await fs.ReadAsync(buffer.AsMemory(FileChunkPacket.HeaderSize, FileChunkPacket.ChunkSize), token);
                if (read == 0) break;
                FileChunkPacket.WriteHeader(buffer, id, offset);
                await _channel.SendAsync(MsgType.FileChunk, buffer.AsMemory(0, FileChunkPacket.HeaderSize + read), token);
                offset += read;
            }
            if (offset != size) throw new IOException("File thay đổi trong lúc gửi");
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }

        await _channel.SendJsonAsync(MsgType.FileEnd, new FileEndDto { Id = id }, token);
    }

    /// <summary>Vị trí con trỏ giáo viên: chỉ giữ gói mới nhất (máy chậm bỏ qua các vị trí cũ).</summary>
    public void SetCursor(byte[] packet)
    {
        Interlocked.Exchange(ref _latestCursor, packet);
        _signal.Release();
    }

    public async Task WriterLoopAsync()
    {
        var ct = Cts.Token;
        while (!ct.IsCancellationRequested)
        {
            await _signal.WaitAsync(ct);
            while (_commands.Reader.TryRead(out var cmd))
                await _channel.SendAsync(cmd.Item1, cmd.Item2, ct);
            // Con trỏ trước khung hình: gói 9 byte không bị kẹt sau một khung ~100 KB.
            var cursor = Interlocked.Exchange(ref _latestCursor, null);
            if (cursor != null) await _channel.SendAsync(MsgType.BroadcastCursor, cursor, ct);
            var frame = Interlocked.Exchange(ref _latestFrame, null);
            if (frame != null) await _channel.SendAsync(MsgType.BroadcastFrame, frame, ct);
        }
    }

    public Task<(MsgType Type, byte[] Payload)> ReceiveAsync(CancellationToken ct) => _channel.ReceiveAsync(ct);

    public void Close()
    {
        try { Cts.Cancel(); } catch { /* đã hủy */ }
        _channel.Dispose();
    }
}

/// <summary>
/// Máy chủ trên máy giáo viên: phát đèn hiệu UDP để học sinh tự tìm, nhận kết nối TCP, quản lý các phiên.
/// Các sự kiện được gọi từ luồng nền.
/// </summary>
sealed class TeacherServer
{
    readonly TeacherConfig _cfg;
    readonly byte[] _key;
    readonly ConcurrentDictionary<string, StudentSession> _sessions = new();
    readonly CancellationTokenSource _cts = new();
    TcpListener? _listener;

    public event Action<StudentSession>? Connected;
    public event Action<StudentSession, string>? Disconnected;
    public event Action<StudentSession, MsgType, byte[]>? MessageReceived;
    public event Action<string>? Log;

    public IReadOnlyCollection<StudentSession> Sessions => _sessions.Values.ToList();

    public TeacherServer(TeacherConfig cfg)
    {
        _cfg = cfg;
        _key = SecureChannel.DeriveMasterKey(cfg.ClassKey);
    }

    public void Start()
    {
        _listener = new TcpListener(IPAddress.Any, _cfg.TeacherPort);
        _listener.Start();
        _ = Task.Run(AcceptLoopAsync);
        _ = Task.Run(BeaconLoopAsync);
        _ = Task.Run(PingLoopAsync);
    }

    public void Stop()
    {
        _cts.Cancel();
        _listener?.Stop();
        foreach (var s in _sessions.Values) s.Close();
    }

    public StudentSession? Get(string key) => _sessions.TryGetValue(key, out var s) ? s : null;

    async Task BeaconLoopAsync()
    {
        using var udp = new UdpClient { EnableBroadcast = true };
        var beacon = Discovery.MakeBeacon(_cfg.TeacherPort, _cfg.Room);
        var targets = Discovery.BroadcastAddresses();
        var refresh = DateTime.UtcNow.AddMinutes(1);
        while (!_cts.IsCancellationRequested)
        {
            if (DateTime.UtcNow > refresh) { targets = Discovery.BroadcastAddresses(); refresh = DateTime.UtcNow.AddMinutes(1); }
            foreach (var addr in targets)
            {
                try { await udp.SendAsync(beacon, new IPEndPoint(addr, _cfg.DiscoveryPort)); }
                catch { /* card mạng không gửi được */ }
            }
            // 1 giây/lần: máy học sinh chỉ nghe đèn hiệu ~1,3 giây khi tìm đường LAN, nên cần đủ dày để chắc chắn nghe được.
            await Task.Delay(1000);
        }
    }

    async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(_cts.Token); }
            catch { break; }
            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    async Task HandleClientAsync(TcpClient client)
    {
        client.NoDelay = true;
        var remote = (IPEndPoint)client.Client.RemoteEndPoint!;
        StudentSession session;
        try
        {
            using var hs = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var (ch, info) = await SecureChannel.AcceptAsTeacherAsync(client.GetStream(), _key, hs.Token);
            if (string.IsNullOrWhiteSpace(info.Machine)) info.Machine = remote.Address.ToString();
            // Phòng máy cài từ cùng một ảnh đĩa thường trùng tên máy. Nếu tên này đang được một máy KHÁC (IP khác)
            // dùng thì gắn thêm IP, nếu không hai máy sẽ liên tục đá nhau khỏi danh sách.
            if (_sessions.TryGetValue(info.Machine.ToUpperInvariant(), out var sameName) && !sameName.Remote.Address.Equals(remote.Address))
                info.Machine = $"{info.Machine} ({remote.Address})";
            session = new StudentSession(ch, info, remote);
        }
        catch (AuthenticationFailedException)
        {
            Log?.Invoke($"Máy {remote.Address} kết nối với mã lớp sai – đã từ chối.");
            client.Dispose();
            return;
        }
        catch
        {
            client.Dispose();
            return;
        }

        // Máy kết nối lại: đóng phiên cũ.
        if (_sessions.TryRemove(session.Key, out var old)) old.Close();
        _sessions[session.Key] = session;
        Connected?.Invoke(session);

        var reason = "Mất kết nối";
        var writer = session.WriterLoopAsync();
        try
        {
            while (!session.Cts.IsCancellationRequested)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session.Cts.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var (type, payload) = await session.ReceiveAsync(timeout.Token);
                session.LastSeen = DateTime.UtcNow;
                if (type == MsgType.Pong) continue;
                if (type == MsgType.Status) session.Status = Json.Parse<StatusDto>(payload);
                MessageReceived?.Invoke(session, type, payload);
            }
            reason = "Đã kết nối lại";
        }
        catch (OperationCanceledException) when (session.Cts.IsCancellationRequested)
        {
            reason = "Đã kết nối lại";
        }
        catch (OperationCanceledException)
        {
            reason = "Không phản hồi (quá 25 giây)";
        }
        catch (Exception)
        {
            reason = "Mất kết nối";
        }
        finally
        {
            session.Close();
            try { await writer; } catch { /* bỏ qua */ }
            client.Dispose();
            // Chỉ báo ngắt kết nối nếu không có phiên mới thay thế.
            if (_sessions.TryGetValue(session.Key, out var current) && ReferenceEquals(current, session))
            {
                _sessions.TryRemove(session.Key, out _);
                Disconnected?.Invoke(session, reason);
            }
        }
    }

    async Task PingLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            await Task.Delay(5000);
            foreach (var s in _sessions.Values) s.Send(MsgType.Ping);
        }
    }
}
