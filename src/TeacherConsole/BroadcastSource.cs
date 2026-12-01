using LopHoc.Common;

namespace LopHoc.Teacher;

/// <summary>Chụp màn hình giáo viên liên tục và đẩy tới học sinh.</summary>
sealed class BroadcastSource
{
    readonly TeacherConfig _cfg;
    readonly Action<byte[]> _push;
    readonly Action<byte[]> _pushCursor;
    CancellationTokenSource? _cts;

    public bool Running => _cts != null;
    /// <summary>Màn hình đang chiếu (mặc định màn hình chính).</summary>
    public Screen Screen { get; set; } = Screen.PrimaryScreen!;

    public BroadcastSource(TeacherConfig cfg, Action<byte[]> push, Action<byte[]> pushCursor)
    {
        _cfg = cfg;
        _push = push;
        _pushCursor = pushCursor;
    }

    public void Start()
    {
        if (_cts != null) return;
        var cts = _cts = new CancellationTokenSource();
        _ = Task.Run(() => LoopAsync(cts.Token));
        _ = Task.Run(() => CursorLoopAsync(cts.Token));
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts = null;
    }

    async Task LoopAsync(CancellationToken ct)
    {
        var interval = TimeSpan.FromMilliseconds(1000.0 / Math.Clamp(_cfg.BroadcastFps, 1, 15));
        // Máy mới vào giữa chừng được MainForm gửi khung gần nhất ngay khi kết nối (xem OnConnected),
        // nên không cần gửi lại cho cả lớp mỗi 2 giây; chỉ làm mới thưa (10 giây) như lưới an toàn.
        var gate = new FrameGate(TimeSpan.FromSeconds(10));
        while (!ct.IsCancellationRequested)
        {
            var started = DateTime.UtcNow;
            // Không vẽ con trỏ vào ảnh: con trỏ gửi riêng (CursorLoopAsync). Nếu vẽ vào ảnh thì mỗi lần giáo viên
            // rê chuột, khung hình đổi và cả khung ~100 KB bị gửi lại tới từng máy học sinh.
            var jpg = ScreenCapture.CaptureJpeg(Screen.Bounds, _cfg.BroadcastWidth, _cfg.BroadcastJpegQuality, drawCursor: false);
            if (jpg != null && gate.ShouldSend(jpg, started))
                _push(jpg);
            var wait = interval - (DateTime.UtcNow - started);
            if (wait > TimeSpan.Zero)
            {
                try { await Task.Delay(wait, ct); } catch (OperationCanceledException) { break; }
            }
        }
    }

    /// <summary>Gửi vị trí con trỏ khi nó đổi (tối đa ~25 lần/giây), và nhắc lại mỗi 2 giây cho máy mới vào.</summary>
    async Task CursorLoopAsync(CancellationToken ct)
    {
        var lastSent = DateTime.MinValue;
        bool lastVisible = false;
        float lastX = -1, lastY = -1;
        while (!ct.IsCancellationRequested)
        {
            var (visible, x, y) = ReadCursor(Screen.Bounds);
            var now = DateTime.UtcNow;
            var changed = visible != lastVisible || (visible && (Math.Abs(x - lastX) > 0.0005f || Math.Abs(y - lastY) > 0.0005f));
            if (changed || now - lastSent > TimeSpan.FromSeconds(2))
            {
                _pushCursor(CursorPacket.Encode(visible, x, y));
                lastVisible = visible; lastX = x; lastY = y; lastSent = now;
            }
            try { await Task.Delay(40, ct); } catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Vị trí con trỏ chuẩn hóa 0..1 trong vùng đang chiếu; không hiện nếu con trỏ ẩn hoặc nằm ngoài vùng.</summary>
    static (bool Visible, float X, float Y) ReadCursor(Rectangle area)
    {
        var ci = new Native.CURSORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.CURSORINFO>() };
        if (!Native.GetCursorInfo(ref ci) || (ci.flags & Native.CURSOR_SHOWING) == 0) return (false, 0, 0);
        var p = ci.ptScreenPos;
        if (p.X < area.Left || p.X >= area.Right || p.Y < area.Top || p.Y >= area.Bottom) return (false, 0, 0);
        return (true, (p.X - area.Left) / (float)area.Width, (p.Y - area.Top) / (float)area.Height);
    }
}
