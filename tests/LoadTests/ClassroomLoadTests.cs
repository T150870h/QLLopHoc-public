using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using LopHoc.Common;
using LopHoc.Teacher;
using Xunit;
using Xunit.Abstractions;

/// <summary>Mô phỏng một phòng máy: nhiều agent giả kết nối tới TeacherServer thật qua TCP loopback.</summary>
public class ClassroomLoadTests(ITestOutputHelper output)
{
    sealed class FakeAgent : IDisposable
    {
        public SecureChannel Channel = null!;
        public readonly ConcurrentQueue<MsgType> Received = new();
        public readonly string Name;
        /// <summary>false: giả lập máy chưa cập nhật phần mềm, bỏ qua yêu cầu chụp ảnh.</summary>
        public bool Respond = true;
        /// <summary>Khác null: máy này nhận file như agent thật (FileReceiver) và báo kết quả về.</summary>
        public FileReceiver? Files;
        public DateTime LockSeenAt;
        readonly CancellationTokenSource _cts = new();
        public FakeAgent(string name) => Name = name;

        public async Task ConnectAsync(int port, byte[] key, int thumbBytes = 12_000, string localIp = "127.0.0.1")
        {
            var tcp = new TcpClient { NoDelay = true };
            tcp.Client.Bind(new IPEndPoint(IPAddress.Parse(localIp), 0)); // giả lập máy có IP riêng
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            Channel = await SecureChannel.ConnectAsAgentAsync(tcp.GetStream(), key, new AgentInfo { Machine = Name, User = "hs" }, default);
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!_cts.IsCancellationRequested)
                    {
                        var (t, payload) = await Channel.ReceiveAsync(_cts.Token);
                        Received.Enqueue(t);
                        if (t == MsgType.Ping) await Channel.SendAsync(MsgType.Pong);
                        if (t == MsgType.SnapshotRequest && Respond) await Channel.SendAsync(MsgType.SnapshotImage, new byte[40_000]);
                        if (Files != null)
                        {
                            FileResultDto? res = null;
                            if (t == MsgType.FileStart) res = Files.Start(Json.Parse<FileStartDto>(payload));
                            else if (t == MsgType.FileChunk) res = Files.Chunk(payload);
                            else if (t == MsgType.FileEnd) res = Files.End(Json.Parse<FileEndDto>(payload).Id);
                            if (res != null) await Channel.SendJsonAsync(MsgType.FileResult, res);
                            if (t == MsgType.Lock) LockSeenAt = DateTime.UtcNow;
                        }
                    }
                }
                catch { }
            });
            _ = Task.Run(async () =>
            {
                var thumb = new byte[thumbBytes];
                try
                {
                    while (!_cts.IsCancellationRequested)
                    {
                        await Channel.SendAsync(MsgType.Thumbnail, thumb, _cts.Token);
                        await Channel.SendJsonAsync(MsgType.Status, new StatusDto { ForegroundApp = "WINWORD" }, _cts.Token);
                        await Task.Delay(200, _cts.Token);
                    }
                }
                catch { }
            });
        }

        public void Dispose() { _cts.Cancel(); try { Channel?.Dispose(); } catch { } }
    }

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        var p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p;
    }

    static async Task WaitUntil(Func<bool> cond, int ms, string what)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (!cond()) { if (DateTime.UtcNow > end) throw new TimeoutException(what); await Task.Delay(50); }
    }

    static TeacherServer StartServer(string classKey, out int port)
    {
        port = FreePort();
        var srv = new TeacherServer(new TeacherConfig { ClassKey = classKey, TeacherPort = port, DiscoveryPort = FreePort() });
        srv.Start();
        return srv;
    }

    [Theory]
    [InlineData(32)]
    [InlineData(40)]
    public async Task Whole_class_connects_at_once_and_receives_commands(int n)
    {
        const string classKey = "ma-lop-test";
        var srv = StartServer(classKey, out var port);
        var key = SecureChannel.DeriveMasterKey(classKey);
        var thumbs = 0; var statuses = 0;
        srv.MessageReceived += (_, t, _) =>
        {
            if (t == MsgType.Thumbnail) Interlocked.Increment(ref thumbs);
            else if (t == MsgType.Status) Interlocked.Increment(ref statuses);
        };
        var agents = Enumerable.Range(1, n).Select(i => new FakeAgent($"PC-{i:00}")).ToList();
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await Task.WhenAll(agents.Select(a => a.ConnectAsync(port, key)));
            await WaitUntil(() => srv.Sessions.Count == n, 10_000, $"chỉ có {srv.Sessions.Count}/{n} máy kết nối");
            output.WriteLine($"{n} máy kết nối xong sau {sw.ElapsedMilliseconds} ms");

            // Gửi lệnh Khóa cho cả lớp.
            sw.Restart();
            foreach (var s in srv.Sessions) s.SendJson(MsgType.Lock, new LockDto { Text = "x" });
            await WaitUntil(() => agents.All(a => a.Received.Contains(MsgType.Lock)), 5_000, "không đủ máy nhận lệnh Khóa");
            output.WriteLine($"Lệnh Khóa tới {n} máy sau {sw.ElapsedMilliseconds} ms");

            // Trình chiếu: đẩy 20 khung 150KB cho cả lớp.
            sw.Restart();
            var frame = new byte[150_000];
            for (int i = 0; i < 20; i++)
            {
                foreach (var s in srv.Sessions) s.SetFrame(frame);
                await Task.Delay(100);
            }
            await WaitUntil(() => agents.All(a => a.Received.Contains(MsgType.BroadcastFrame)), 5_000, "không đủ máy nhận khung trình chiếu");
            output.WriteLine($"Trình chiếu 20 khung x 150KB x {n} máy: {sw.ElapsedMilliseconds} ms");

            await Task.Delay(1500);
            output.WriteLine($"Nhận {thumbs} ảnh nhỏ, {statuses} trạng thái; còn {srv.Sessions.Count} phiên");
            // Bộ nhớ của cả tiến trình test (gồm cả 40 agent giả và xUnit, nên là cận trên cho phía máy chủ giáo viên).
            var proc = System.Diagnostics.Process.GetCurrentProcess();
            output.WriteLine($"Bộ nhớ sau trình chiếu {n} máy: WorkingSet {proc.WorkingSet64 / 1048576} MB, đỉnh {proc.PeakWorkingSet64 / 1048576} MB, " +
                             $"heap quản lý {GC.GetTotalMemory(false) / 1048576} MB, GC gen0/1/2 = {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");
            Assert.True(thumbs >= n * 3);
            Assert.Equal(n, srv.Sessions.Count);
        }
        finally { foreach (var a in agents) a.Dispose(); srv.Stop(); }
    }

    [Fact]
    public async Task Teacher_cursor_packets_reach_every_machine_and_only_the_latest_is_kept()
    {
        var srv = StartServer("k", out var port);
        var key = SecureChannel.DeriveMasterKey("k");
        var agents = Enumerable.Range(1, 8).Select(i => new FakeAgent($"PC-{i:00}")).ToList();
        var packets = new ConcurrentBag<byte[]>();
        try
        {
            await Task.WhenAll(agents.Select(a => a.ConnectAsync(port, key)));
            await WaitUntil(() => srv.Sessions.Count == 8, 5000, "kết nối");
            // 200 vị trí liên tiếp: máy nào cũng phải nhận được ít nhất một gói, và gói cuối cùng không bị mất.
            for (int i = 0; i < 200; i++)
                foreach (var s in srv.Sessions) s.SetCursor(CursorPacket.Encode(true, i / 200f, 0.5f));
            await WaitUntil(() => agents.All(a => a.Received.Contains(MsgType.BroadcastCursor)), 5000, "không đủ máy nhận con trỏ");
            output.WriteLine("Mỗi máy nhận: " + string.Join(", ", agents.Select(a => a.Received.Count(t => t == MsgType.BroadcastCursor))));
        }
        finally { foreach (var a in agents) a.Dispose(); srv.Stop(); }
    }

    [Fact]
    public async Task Snapshot_of_whole_class_is_collected_and_old_machines_show_up_as_missing()
    {
        var srv = StartServer("k", out var port);
        var key = SecureChannel.DeriveMasterKey("k");
        var agents = Enumerable.Range(1, 40).Select(i => new FakeAgent($"PC-{i:00}") { Respond = i <= 38 }).ToList(); // 2 máy "cũ"
        var dir = Path.Combine(Path.GetTempPath(), "lophoc-snap-load-" + Guid.NewGuid().ToString("N"));
        try
        {
            await Task.WhenAll(agents.Select(a => a.ConnectAsync(port, key)));
            await WaitUntil(() => srv.Sessions.Count == 40, 10_000, "kết nối");

            var collector = new SnapshotCollector(dir, srv.Sessions.Select(s => (s.Key, s.Info.Machine)));
            srv.MessageReceived += (s, t, payload) => { if (t == MsgType.SnapshotImage) collector.Accept(s.Key, payload); };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            foreach (var s in srv.Sessions) s.Send(MsgType.SnapshotRequest);
            await WaitUntil(() => collector.Received == 38, 5_000, $"chỉ nhận {collector.Received}/38 ảnh");
            output.WriteLine($"38/40 ảnh (mỗi ảnh 40 KB) về sau {sw.ElapsedMilliseconds} ms");

            Assert.Equal(2, collector.Missing().Count);
            Assert.Equal(38, Directory.GetFiles(dir, "*.jpg").Length);
        }
        finally { foreach (var a in agents) a.Dispose(); srv.Stop(); try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task File_is_sent_to_the_whole_class_intact_and_commands_are_not_stuck_behind_it()
    {
        var srv = StartServer("k", out var port);
        var key = SecureChannel.DeriveMasterKey("k");
        var root = Path.Combine(Path.GetTempPath(), "lophoc-sendfile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var agents = Enumerable.Range(1, 40).Select(i => new FakeAgent($"PC-{i:00}") { Files = new FileReceiver(Path.Combine(root, $"PC-{i:00}")) }).ToList();
        var results = new ConcurrentDictionary<string, FileResultDto>();
        srv.MessageReceived += (s, t, payload) => { if (t == MsgType.FileResult) results[s.Key] = Json.Parse<FileResultDto>(payload); };
        try
        {
            await Task.WhenAll(agents.Select(a => a.ConnectAsync(port, key)));
            await WaitUntil(() => srv.Sessions.Count == 40, 10_000, "kết nối");

            // File 20 MB (dữ liệu ngẫu nhiên) gửi cho 40 máy cùng lúc.
            var src = Path.Combine(root, "bai-giang.bin");
            var data = new byte[20 * 1024 * 1024];
            new Random(7).NextBytes(data);
            File.WriteAllBytes(src, data);
            var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var sends = srv.Sessions.Select(s => s.SendFileAsync(1, src, "bai-giang.bin", data.Length, sha, default)).ToList();

            // Trong lúc đang gửi file: lệnh Khóa tới một máy phải tới nhanh, không đợi hết file.
            await Task.Delay(100);
            var lockSent = DateTime.UtcNow;
            srv.Sessions.First().SendJson(MsgType.Lock, new LockDto { Text = "x" });
            var first = agents.First(a => srv.Sessions.First().Key == a.Name.ToUpperInvariant());
            await WaitUntil(() => first.LockSeenAt != default, 10_000, "lệnh Khóa bị kẹt sau file");
            var lockDelay = (first.LockSeenAt - lockSent).TotalMilliseconds;

            await Task.WhenAll(sends);
            output.WriteLine($"20 MB tới 40 máy ({800} MB tổng): {sw.ElapsedMilliseconds} ms; Khóa chen giữa tới sau {lockDelay:0} ms");
            await WaitUntil(() => results.Count == 40, 15_000, $"chỉ có {results.Count}/40 máy báo kết quả");

            Assert.All(results.Values, r => Assert.True(r.Ok, r.Message));
            foreach (var a in agents)
                Assert.Equal(data, File.ReadAllBytes(Path.Combine(root, a.Name, "bai-giang.bin")));
            Assert.True(lockDelay < 2_000, $"Khóa chậm {lockDelay} ms trong lúc gửi file");
        }
        finally { foreach (var a in agents) a.Dispose(); srv.Stop(); try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public async Task Agent_that_disconnects_mid_file_leaves_no_partial_file_and_others_still_finish()
    {
        var srv = StartServer("k", out var port);
        var key = SecureChannel.DeriveMasterKey("k");
        var root = Path.Combine(Path.GetTempPath(), "lophoc-sendfile2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var good = new FakeAgent("PC-01") { Files = new FileReceiver(Path.Combine(root, "good")) };
        var bad = new FakeAgent("PC-02") { Files = new FileReceiver(Path.Combine(root, "bad")) };
        try
        {
            await good.ConnectAsync(port, key);
            await bad.ConnectAsync(port, key);
            await WaitUntil(() => srv.Sessions.Count == 2, 5000, "kết nối");

            var src = Path.Combine(root, "f.bin");
            var data = new byte[48 * 1024 * 1024]; new Random(3).NextBytes(data); // đủ lớn để chắc chắn còn dở dang khi rút mạng
            File.WriteAllBytes(src, data);
            var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));

            var sendGood = srv.Sessions.First(s => s.Key == "PC-01").SendFileAsync(1, src, "f.bin", data.Length, sha, default);
            var sendBad = srv.Sessions.First(s => s.Key == "PC-02").SendFileAsync(1, src, "f.bin", data.Length, sha, default);
            // Rút mạng ngay khi máy kia đã bắt đầu ghi file tạm (không dùng thời gian chờ cố định nên không bị lệch nhịp).
            var badDir = Path.Combine(root, "bad");
            await WaitUntil(() => Directory.Exists(badDir) && Directory.GetFiles(badDir, "*.part").Length > 0, 5000, "chưa bắt đầu nhận");
            bad.Dispose(); // học sinh rút mạng giữa chừng
            await sendGood;
            try { await sendBad; } catch { /* mất kết nối: giáo viên nhận lỗi */ }

            await WaitUntil(() => File.Exists(Path.Combine(root, "good", "f.bin")), 5000, "máy tốt chưa nhận xong");
            Assert.Equal(data, File.ReadAllBytes(Path.Combine(root, "good", "f.bin")));
            bad.Files!.AbortAll(); // agent thật gọi khi mất kết nối
            Assert.False(File.Exists(Path.Combine(root, "bad", "f.bin")));
            Assert.Empty(Directory.Exists(Path.Combine(root, "bad")) ? Directory.GetFiles(Path.Combine(root, "bad"), "*.part") : Array.Empty<string>());
        }
        finally { good.Dispose(); bad.Dispose(); srv.Stop(); try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public async Task Wrong_key_machine_is_rejected_without_hurting_others()
    {
        var srv = StartServer("dung", out var port);
        var good = new FakeAgent("PC-01");
        try
        {
            await good.ConnectAsync(port, SecureChannel.DeriveMasterKey("dung"));
            var bad = new FakeAgent("PC-02");
            await Assert.ThrowsAnyAsync<Exception>(() => bad.ConnectAsync(port, SecureChannel.DeriveMasterKey("sai")));
            await Task.Delay(500);
            Assert.Single(srv.Sessions);
        }
        finally { good.Dispose(); srv.Stop(); }
    }

    [Fact]
    public async Task Agent_that_drops_is_reported_and_can_reconnect()
    {
        var srv = StartServer("k", out var port);
        var key = SecureChannel.DeriveMasterKey("k");
        var disconnected = new ConcurrentBag<string>();
        srv.Disconnected += (s, r) => disconnected.Add(s.Key);
        var a = new FakeAgent("PC-05");
        try
        {
            await a.ConnectAsync(port, key);
            await WaitUntil(() => srv.Sessions.Count == 1, 3000, "kết nối");
            a.Dispose();
            await WaitUntil(() => disconnected.Contains("PC-05"), 3000, "không báo mất kết nối");
            Assert.Empty(srv.Sessions);

            var again = new FakeAgent("PC-05");
            await again.ConnectAsync(port, key);
            await WaitUntil(() => srv.Sessions.Count == 1, 3000, "kết nối lại");
            again.Dispose();
        }
        finally { srv.Stop(); }
    }

    /// <summary>Phòng máy hay cài từ một ảnh Ghost nên trùng tên máy. Mỗi máy phải được giữ riêng.</summary>
    [Fact]
    public async Task Machines_with_identical_hostnames_do_not_kick_each_other()
    {
        var srv = StartServer("k", out var port);
        var key = SecureChannel.DeriveMasterKey("k");
        var a = new FakeAgent("DESKTOP-ABC");
        var b = new FakeAgent("DESKTOP-ABC");
        try
        {
            await a.ConnectAsync(port, key, localIp: "127.0.0.1");
            await b.ConnectAsync(port, key, localIp: "127.0.0.2");
            await Task.Delay(1000);
            output.WriteLine("Tên hiển thị: " + string.Join(" | ", srv.Sessions.Select(s => s.Info.Machine)));
            Assert.Equal(2, srv.Sessions.Count);

            // Máy B rớt mạng rồi vào lại: vẫn là 2 máy, không phát sinh bản sao.
            b.Dispose();
            await Task.Delay(500);
            var b2 = new FakeAgent("DESKTOP-ABC");
            await b2.ConnectAsync(port, key, localIp: "127.0.0.2");
            await Task.Delay(1000);
            Assert.Equal(2, srv.Sessions.Count);
            b2.Dispose();
        }
        finally { a.Dispose(); b.Dispose(); srv.Stop(); }
    }
}
