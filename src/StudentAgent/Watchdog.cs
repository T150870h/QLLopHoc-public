using System.ComponentModel;
using System.Diagnostics;
using LopHoc.Common;

namespace LopHoc.Agent;

/// <summary>
/// Theo dõi máy học sinh (chạy trên luồng giao diện, mỗi 500 ms):
///  - Chế độ tập trung: chỉ cho dùng ứng dụng giáo viên cho phép; ứng dụng khác bị thu nhỏ hoặc đóng.
///  - Chặn ứng dụng theo danh sách.
///  - Phát hiện thao tác bất thường và báo giáo viên: mở Task Manager/PowerShell, đóng ứng dụng bài học,
///    chuyển sang ứng dụng khác khi đang tập trung, cắm USB, không thao tác quá lâu.
/// </summary>
sealed class Watchdog : IDisposable
{
    static readonly HashSet<string> ShellWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland", "MultitaskingViewFrame", "ForegroundStaging", "XamlExplorerHostIslandWindow",
    };

    /// <summary>Các tiến trình hệ thống: không bao giờ bị đóng, và khi ở phía trước thì chỉ lặng lẽ đưa ứng dụng bài học lên lại.</summary>
    static readonly HashSet<string> SystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "csrss", "winlogon", "dwm", "svchost", "lsass", "services", "system", "idle", "smss", "wininit",
        "fontdrvhost", "ctfmon", "sihost", "taskhostw", "runtimebroker", "searchhost", "searchapp", "startmenuexperiencehost",
        "shellexperiencehost", "textinputhost", "lockapp", "logonui", "consent", "securityhealthsystray", "shellhost",
        "unikeynt", "unikey", "evkey", "evkey64", // bộ gõ tiếng Việt luôn được phép
    };

    readonly AgentConfig _cfg;
    readonly Action<AlertDto> _alert;
    readonly Action<string> _notifyStudent;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 500 };
    readonly int _selfPid = Environment.ProcessId;
    readonly Dictionary<string, DateTime> _throttle = new();
    readonly Dictionary<int, string> _pidNames = new();
    readonly HashSet<int> _seenSuspicious = new();
    HashSet<string> _blocked = new();
    readonly HashSet<string> _suspicious;
    HashSet<string>? _allowed;
    FocusDto? _focus;
    bool _allowedRunning, _allowedWasRunning;
    IntPtr _lastAllowedHwnd;
    HashSet<string>? _usbDrives;
    int _usbScanRunning;
    bool _disposed;
    bool _idleAlerted;
    int _tick;

    public string ForegroundApp { get; private set; } = "";
    public string ForegroundTitle { get; private set; } = "";
    public bool FocusActive => _focus != null;
    /// <summary>Đang khóa hoặc trình chiếu: ứng dụng nhạy cảm bị đóng ngay.</summary>
    public bool Strict { get; set; }
    /// <summary>Tạm dừng ép ứng dụng bài học lên trước (khi đang khóa / trình chiếu).</summary>
    public bool PauseFocusEnforcement { get; set; }

    public Watchdog(AgentConfig cfg, Action<AlertDto> alert, Action<string> notifyStudent)
    {
        _cfg = cfg;
        _alert = alert;
        _notifyStudent = notifyStudent;
        _suspicious = cfg.SuspiciousApps.Select(Json.NormalizeApp).ToHashSet();
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    public void StartFocus(FocusDto dto)
    {
        _focus = dto;
        _allowed = dto.AllowedApps.Select(Json.NormalizeApp).ToHashSet();
        _allowedWasRunning = false;
        _lastAllowedHwnd = IntPtr.Zero;
        _notifyStudent($"Bắt đầu chế độ tập trung. Chỉ được dùng: {string.Join(", ", _allowed)}");
    }

    public void StopFocus()
    {
        if (_focus == null) return;
        _focus = null;
        _allowed = null;
        _notifyStudent("Đã kết thúc chế độ tập trung.");
    }

    public void SetBlocked(IEnumerable<string> apps) => _blocked = apps.Select(Json.NormalizeApp).ToHashSet();

    void Tick()
    {
        _tick++;
        try
        {
            if (_tick % 2 == 0) ScanProcesses();
            CheckForeground();
            if (_tick % 4 == 0) CheckUsb();
            if (_tick % 4 == 2) CheckIdle();
        }
        catch (Exception) { /* không để lỗi theo dõi làm dừng agent */ }
    }

    void ScanProcesses()
    {
        var procs = Process.GetProcesses();
        var running = new HashSet<int>();
        var allowedRunning = false;
        _pidNames.Clear();
        try
        {
            foreach (var p in procs)
            {
                string name;
                try { name = p.ProcessName.ToLowerInvariant(); } catch { continue; }
                running.Add(p.Id);
                _pidNames[p.Id] = name;
                if (p.Id == _selfPid || SystemProcesses.Contains(name)) continue;

                if (_blocked.Contains(name))
                {
                    var killed = TryKill(p);
                    if (Throttle("blocked:" + name, 15))
                    {
                        Alert(AlertLevel.Warning, "blocked-app", killed
                            ? $"Mở ứng dụng bị chặn: {name} (đã tự động đóng)"
                            : $"Mở ứng dụng bị chặn: {name} (không đóng được, có thể đang chạy quyền admin)");
                        _notifyStudent($"Ứng dụng \"{name}\" đã bị giáo viên chặn.");
                    }
                    continue;
                }

                if (_suspicious.Contains(name) && _seenSuspicious.Add(p.Id))
                {
                    var strict = Strict || FocusActive;
                    var killed = strict && TryKill(p);
                    Alert(strict ? AlertLevel.Danger : AlertLevel.Warning, "suspicious-app",
                        killed ? $"Mở {name} trong giờ kiểm soát (đã tự động đóng)" : $"Mở {name}");
                }

                if (_allowed != null && _allowed.Contains(name)) allowedRunning = true;
            }
        }
        finally
        {
            foreach (var p in procs) p.Dispose();
        }
        _seenSuspicious.IntersectWith(running);

        if (_focus != null)
        {
            if (_allowedWasRunning && !allowedRunning)
            {
                Alert(AlertLevel.Danger, "focus-app-closed", "Đã đóng ứng dụng bài học trong chế độ tập trung");
                _notifyStudent("Bạn vừa đóng ứng dụng bài học. Giáo viên đã được thông báo, hãy mở lại.");
            }
            _allowedWasRunning = allowedRunning;
        }
        _allowedRunning = allowedRunning;
    }

    void CheckForeground()
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return;
        Native.GetWindowThreadProcessId(hwnd, out var pidU);
        var pid = (int)pidU;
        var name = ProcessName(pid);
        ForegroundApp = name;
        ForegroundTitle = Native.WindowTitle(hwnd);

        if (_focus == null || _allowed == null || PauseFocusEnforcement) return;
        if (!_allowedRunning) return; // chưa mở ứng dụng bài học: chưa ép
        if (pid == _selfPid) return;
        if (_allowed.Contains(name)) { _lastAllowedHwnd = hwnd; return; }

        var isShell = SystemProcesses.Contains(name) &&
                      (name != "explorer" || ShellWindowClasses.Contains(Native.ClassName(hwnd)));
        if (!isShell)
        {
            if (_focus.CloseViolators && TryKillPid(pid)) { /* đã đóng */ }
            else Native.ShowWindow(hwnd, Native.SW_MINIMIZE);

            if (Throttle("focus:" + name, 20))
            {
                Alert(AlertLevel.Warning, "focus-violation",
                    $"Chuyển sang ứng dụng khác khi đang tập trung: {name} – \"{Trim(ForegroundTitle, 60)}\"");
                _notifyStudent(_focus.Note);
            }
        }
        BringAllowedToFront();
    }

    void BringAllowedToFront()
    {
        if (_allowed == null) return;
        var target = _lastAllowedHwnd;
        if (target == IntPtr.Zero || !Native.IsWindow(target) || !Native.IsWindowVisible(target))
        {
            target = IntPtr.Zero;
            foreach (var name in _allowed)
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    using (p)
                    {
                        try { if (target == IntPtr.Zero && p.MainWindowHandle != IntPtr.Zero) target = p.MainWindowHandle; }
                        catch { /* tiến trình vừa thoát */ }
                    }
                }
                if (target != IntPtr.Zero) break;
            }
        }
        if (target != IntPtr.Zero) Native.ForceForeground(target);
    }

    /// <summary>
    /// Hỏi ổ đĩa (DriveInfo.IsReady) có thể treo vài giây với đầu đọc thẻ rỗng hoặc USB hỏng,
    /// nên việc quét chạy ở luồng nền; kết quả được chuyển về luồng giao diện để so sánh và báo.
    /// </summary>
    void CheckUsb()
    {
        var ui = SynchronizationContext.Current; // CheckUsb chỉ được gọi từ Tick (luồng giao diện)
        if (ui == null) return;
        if (Interlocked.Exchange(ref _usbScanRunning, 1) == 1) return; // lần quét trước chưa xong
        _ = Task.Run(() =>
        {
            HashSet<string> now;
            try
            {
                now = DriveInfo.GetDrives()
                    .Where(d => d.DriveType == DriveType.Removable && SafeReady(d))
                    .Select(d => d.Name)
                    .ToHashSet();
            }
            catch { Volatile.Write(ref _usbScanRunning, 0); return; }

            ui.Post(_ =>
            {
                try
                {
                    if (_disposed) return;
                    if (_usbDrives != null)
                        foreach (var d in now.Except(_usbDrives))
                            Alert(AlertLevel.Info, "usb", $"Cắm thiết bị lưu trữ USB ({d})");
                    _usbDrives = now;
                }
                catch { /* không để lỗi theo dõi làm dừng agent */ }
                finally { Volatile.Write(ref _usbScanRunning, 0); }
            }, null);
        });
    }

    void CheckIdle()
    {
        if (_cfg.IdleAlertSeconds <= 0 || Strict) { _idleAlerted = false; return; }
        var idle = Native.IdleSeconds();
        if (idle >= _cfg.IdleAlertSeconds && !_idleAlerted)
        {
            _idleAlerted = true;
            Alert(AlertLevel.Info, "idle", $"Không thao tác trên máy hơn {(int)(idle / 60)} phút");
        }
        else if (idle < 5) _idleAlerted = false;
    }

    string ProcessName(int pid)
    {
        if (_pidNames.TryGetValue(pid, out var n)) return n;
        try
        {
            using var p = Process.GetProcessById(pid);
            n = p.ProcessName.ToLowerInvariant();
        }
        catch { n = "?"; }
        _pidNames[pid] = n;
        return n;
    }

    bool TryKillPid(int pid)
    {
        if (pid == _selfPid || SystemProcesses.Contains(ProcessName(pid))) return false;
        try
        {
            using var p = Process.GetProcessById(pid);
            return TryKill(p);
        }
        catch { return false; }
    }

    static bool TryKill(Process p)
    {
        try { p.Kill(); return true; }
        catch (Win32Exception) { return false; }
        catch (InvalidOperationException) { return true; } // đã thoát
    }

    static bool SafeReady(DriveInfo d)
    {
        try { return d.IsReady; } catch { return false; }
    }

    bool Throttle(string key, int seconds)
    {
        var now = DateTime.UtcNow;
        if (_throttle.TryGetValue(key, out var until) && now < until) return false;
        _throttle[key] = now.AddSeconds(seconds);
        return true;
    }

    void Alert(AlertLevel level, string kind, string text) =>
        _alert(new AlertDto { Level = level, Kind = kind, Text = text, Time = DateTime.Now });

    static string Trim(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
    }
}
