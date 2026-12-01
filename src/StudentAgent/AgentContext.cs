using System.Diagnostics;
using LopHoc.Common;
using Microsoft.Win32;

namespace LopHoc.Agent;

/// <summary>
/// Ứng dụng agent chạy ở khay hệ thống (có biểu tượng, học sinh biết phần mềm đang chạy).
/// Nhận lệnh từ <see cref="AgentConnection"/> (luồng nền) và thực hiện trên luồng giao diện.
/// </summary>
sealed class AgentContext : ApplicationContext
{
    const string AboutText =
        "Máy tính này được nhà trường quản lý bằng phần mềm LopHoc.\n\n" +
        "Trong giờ học, giáo viên có thể:\n" +
        " • xem màn hình của bạn\n" +
        " • khóa màn hình và trình chiếu bài giảng\n" +
        " • giới hạn ứng dụng được dùng (chế độ tập trung)\n" +
        " • nhận cảnh báo khi có thao tác bất thường (mở Task Manager, cắm USB, đóng ứng dụng bài học...)\n" +
        " • tắt hoặc khởi động lại máy.\n\n" +
        "Phần mềm không ghi lại bàn phím, mật khẩu hay nội dung cá nhân.";

    readonly AgentConfig _cfg;
    /// <summary>" [P2]" khi có tên phòng: học sinh / người cài rê chuột vào biểu tượng khay là thấy máy thuộc phòng nào.</summary>
    string RoomTag => _cfg.Room.Length > 0 ? $" [{_cfg.Room}]" : "";
    readonly Control _ui = new();
    readonly NotifyIcon _tray;
    readonly KeyboardBlocker _keyboard = new();
    readonly Watchdog _watchdog;
    readonly AgentConnection _connection;
    readonly List<LockForm> _lockForms = new();
    readonly List<BroadcastForm> _broadcastForms = new();
    // File giáo viên gửi được lưu vào thư mục trên màn hình nền của học sinh.
    readonly FileReceiver _files = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Bài giáo viên gửi"));
    Bitmap? _broadcastFrame;
    bool _broadcastFullscreen;
    System.Windows.Forms.Timer? _disconnectTimer;

    // Đọc từ luồng nền khi gửi trạng thái
    volatile bool _locked, _broadcasting;

    public AgentContext(AgentConfig cfg)
    {
        _cfg = cfg;
        _files.CleanStaleParts();
        _updates.CleanStaleParts();
        _ = _ui.Handle; // tạo handle trên luồng giao diện để BeginInvoke

        // Báo "chạy ổn" sau 60 giây (rồi nhắc lại mỗi 5 phút): nếu bản vừa cập nhật chết ngay khi khởi động thì
        // không có dấu này và tác vụ cập nhật sẽ quay về bản cũ.
        var healthy = new System.Windows.Forms.Timer { Interval = 60_000 };
        healthy.Tick += (_, _) => { healthy.Interval = 300_000; UpdateState.WriteHealthy(UpdatePaths.StateDir); };
        healthy.Start();

        var menu = new ContextMenuStrip();
        menu.Items.Add("✋ Giơ tay hỏi giáo viên", null, (_, _) => RaiseHand());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Về phần mềm quản lý phòng máy", null, (_, _) => ShowAbout());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Thoát (cần mật khẩu giáo viên)", null, (_, _) => TryExit());
        _tray = new NotifyIcon
        {
            Icon = SystemIcons.Shield,
            Text = $"LopHoc{RoomTag}: đang tìm máy giáo viên...",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.DoubleClick += (_, _) => ShowAbout();

        _watchdog = new Watchdog(cfg, a => _connection!.SendAlert(a), msg => Balloon(msg, ToolTipIcon.Warning));
        _connection = new AgentConnection(cfg, OnCommand, BuildStatus, connected => Ui(() => OnConnectionChanged(connected)));
        _connection.Start();

        SystemEvents.SessionEnding += (_, e) =>
            _connection.SendAlert(new AlertDto
            {
                Level = AlertLevel.Info, Kind = "session-ending",
                Text = e.Reason == SessionEndReasons.Logoff ? "Đang đăng xuất Windows" : "Đang tắt / khởi động lại máy",
            });
    }

    // ---------- Cập nhật phần mềm do giáo viên đẩy xuống ----------
    // Agent chạy bằng quyền học sinh nên không tự ghi đè được chính nó. Nó chỉ đặt bản mới (đã kiểm tra chữ ký) vào thư mục tạm;
    // tác vụ "LopHoc Updater" chạy bằng quyền hệ thống kiểm tra lại chữ ký rồi thay file và khởi động lại agent.
    readonly FileReceiver _updates = new(UpdatePaths.StageDir, fixedName: "agent.new", maxBytes: 150L * 1024 * 1024);
    int _updateId = -1;
    FileStartDto? _updateMeta;

    FileResultDto? StartUpdate(FileStartDto dto)
    {
        FileResultDto Fail(string why) => new() { Id = dto.Id, Ok = false, Message = why };
        var m = dto.Update;
        if (m is null) return Fail("thiếu thông tin cập nhật");
        if (m.Role != UpdateSigner.RoleAgent) return Fail("sai loại bản cập nhật");
        if (m.Number <= BuildInfo.Number) return Fail("đang dùng bản này hoặc mới hơn");
        if (!string.Equals(m.Sha256, dto.Sha256, StringComparison.OrdinalIgnoreCase) || m.Size != dto.Size) return Fail("thông tin cập nhật không khớp");
        if (!UpdateSigner.Verify(UpdatePublicKey.Spki, Convert.FromHexString(m.Sha256), m.Number, m.Role, m.Signature)) return Fail("chữ ký không hợp lệ");

        try
        {
            Directory.CreateDirectory(UpdatePaths.StageDir);
            File.Delete(Path.Combine(UpdatePaths.StageDir, "agent.json")); // chưa có manifest thì tác vụ cập nhật chưa làm gì
        }
        catch (Exception ex) { return Fail("không ghi được thư mục cập nhật: " + ex.Message); }

        var failure = _updates.Start(dto);
        if (failure != null) return failure;
        _updateId = dto.Id;
        _updateMeta = dto;
        return null;
    }

    FileResultDto FinishUpdate(int id)
    {
        var meta = _updateMeta;
        _updateId = -1;
        _updateMeta = null;
        var result = _updates.End(id);
        if (!result.Ok || meta?.Update is null) return result;

        var exe = Path.Combine(UpdatePaths.StageDir, "agent.new");
        var json = Path.Combine(UpdatePaths.StageDir, "agent.json");
        try
        {
            File.WriteAllText(json, UpdatePackage.ToJson(meta.Update)); // ghi SAU file chương trình: có manifest nghĩa là đã nhận đủ
            var (ok, reason) = UpdatePackage.Verify(exe, UpdatePackage.ReadManifest(json), UpdateSigner.RoleAgent, BuildInfo.Number, UpdatePublicKey.Spki);
            if (!ok)
            {
                File.Delete(json); File.Delete(exe);
                return new FileResultDto { Id = id, Ok = false, Message = "bản cập nhật không hợp lệ: " + reason };
            }
        }
        catch (Exception ex) { return new FileResultDto { Id = id, Ok = false, Message = "không lưu được bản cập nhật: " + ex.Message }; }
        return new FileResultDto { Id = id, Ok = true, Message = "đã chuẩn bị cập nhật lên " + meta.Update.Version };
    }

    DateTime _lastHand = DateTime.MinValue;

    /// <summary>Học sinh "giơ tay" từ biểu tượng ở khay: giáo viên thấy ô máy nhấp nháy, có âm báo và dòng trong bảng cảnh báo.</summary>
    void RaiseHand()
    {
        if (DateTime.UtcNow - _lastHand < TimeSpan.FromSeconds(15))
        {
            Balloon("Bạn vừa giơ tay rồi. Giáo viên đã nhận được, hãy chờ một chút.", ToolTipIcon.Info);
            return;
        }
        _lastHand = DateTime.UtcNow;
        _connection.SendAlert(new AlertDto
        {
            Level = AlertLevel.Warning,
            Kind = "raise-hand",
            Text = "✋ Giơ tay: học sinh cần giáo viên hỗ trợ",
        });
        Balloon("Đã báo cho giáo viên.", ToolTipIcon.Info);
    }

    void Ui(Action a)
    {
        if (_ui.IsHandleCreated && !_ui.IsDisposed) _ui.BeginInvoke(a);
    }

    StatusDto BuildStatus() => new()
    {
        Locked = _locked,
        Broadcasting = _broadcasting,
        FocusActive = _watchdog.FocusActive,
        ForegroundApp = _watchdog.ForegroundApp,
        ForegroundTitle = _watchdog.ForegroundTitle,
    };

    // Chạy trên luồng nền của kết nối.
    void OnCommand(MsgType type, byte[] payload)
    {
        switch (type)
        {
            case MsgType.Lock:
                var lockDto = Json.Parse<LockDto>(payload);
                Ui(() => Lock(lockDto.Text));
                break;
            case MsgType.Unlock:
                Ui(Unlock);
                break;
            case MsgType.Message:
                var msg = Json.Parse<MessageDto>(payload);
                Ui(() => new MessageForm(msg.From, msg.Text).Show());
                break;
            case MsgType.BroadcastStart:
                var bs = Json.Parse<BroadcastStartDto>(payload);
                Ui(() => StartBroadcast(bs));
                break;
            case MsgType.BroadcastFrame:
                var bmp = ScreenCapture.Decode(payload); // giải mã ở luồng nền
                if (bmp != null) Ui(() => SetBroadcastFrame(bmp));
                break;
            case MsgType.SnapshotRequest:
                _connection.SendSnapshot();
                break;
            case MsgType.FileStart:
            {
                var dto = Json.Parse<FileStartDto>(payload);
                var failure = dto.Kind == FileKinds.AgentUpdate ? StartUpdate(dto) : _files.Start(dto);
                if (failure != null) _connection.SendFileResult(failure);
                break;
            }
            case MsgType.FileChunk:
            {
                var isUpdate = FileChunkPacket.TryRead(payload, out var chunkId, out _, out _) && chunkId == _updateId;
                var failure = isUpdate ? _updates.Chunk(payload) : _files.Chunk(payload);
                if (failure != null) _connection.SendFileResult(failure);
                break;
            }
            case MsgType.FileEnd:
            {
                var id = Json.Parse<FileEndDto>(payload).Id;
                if (id == _updateId)
                {
                    _connection.SendFileResult(FinishUpdate(id));
                    break;
                }
                var result = _files.End(id);
                _connection.SendFileResult(result);
                if (result.Ok) Ui(() => Balloon($"Giáo viên vừa gửi file \"{result.Message}\". Xem trong thư mục \"{Path.GetFileName(_files.Folder)}\" trên màn hình nền.", ToolTipIcon.Info));
                break;
            }
            case MsgType.BroadcastCursor:
                if (CursorPacket.TryDecode(payload, out var curVisible, out var curX, out var curY))
                    Ui(() => { foreach (var f in _broadcastForms) f.SetCursor(curVisible, curX, curY); });
                break;
            case MsgType.BroadcastStop:
                Ui(StopBroadcast);
                break;
            case MsgType.FocusStart:
                var focus = Json.Parse<FocusDto>(payload);
                Ui(() => { _watchdog.StartFocus(focus); _connection.SendStatusNow(); });
                break;
            case MsgType.FocusStop:
                Ui(() => { _watchdog.StopFocus(); _connection.SendStatusNow(); });
                break;
            case MsgType.SetBlockedApps:
                var blocked = Json.Parse<BlockAppsDto>(payload);
                Ui(() => _watchdog.SetBlocked(blocked.Apps));
                break;
            case MsgType.FullView:
                var on = Json.Parse<FullViewDto>(payload).On;
                _connection.FullView = on;
                if (on) Ui(() => Balloon("Giáo viên đang xem màn hình của bạn.", ToolTipIcon.Info));
                break;
            case MsgType.Power:
                DoPower(Json.Parse<PowerDto>(payload).Action);
                break;
        }
    }

    void OnConnectionChanged(bool connected)
    {
        _tray.Text = connected ? $"LopHoc{RoomTag}: đã kết nối máy giáo viên" : $"LopHoc{RoomTag}: đang tìm máy giáo viên...";
        _disconnectTimer?.Dispose();
        _disconnectTimer = null;
        if (connected) return;
        _files.AbortAll(); // mất kết nối giữa chừng: bỏ file dở dang, xóa file tạm
        _updates.AbortAll();
        _updateId = -1;
        _updateMeta = null;

        // Nếu máy giáo viên tắt khi đang khóa / trình chiếu, tự mở lại sau 60 giây để học sinh không bị kẹt.
        _disconnectTimer = new System.Windows.Forms.Timer { Interval = 60_000 };
        _disconnectTimer.Tick += (_, _) =>
        {
            _disconnectTimer?.Dispose();
            _disconnectTimer = null;
            if (_connection.Connected) return;
            Unlock();
            StopBroadcast();
        };
        _disconnectTimer.Start();
    }

    // ---------- Khóa màn hình ----------

    void Lock(string text)
    {
        if (_lockForms.Count > 0)
        {
            foreach (var f in _lockForms) f.SetText(text);
            return;
        }
        foreach (var screen in Screen.AllScreens)
        {
            var f = new LockForm(screen, text);
            _lockForms.Add(f);
            f.Show();
        }
        _locked = true;
        UpdateRestrictions();
        _connection.SendStatusNow();
    }

    void Unlock()
    {
        foreach (var f in _lockForms) { f.ForceClose(); f.Dispose(); }
        _lockForms.Clear();
        _locked = false;
        UpdateRestrictions();
        _connection.SendStatusNow();
    }

    // ---------- Trình chiếu ----------

    void StartBroadcast(BroadcastStartDto dto)
    {
        StopBroadcast();
        // Khi giáo viên đang trình bày, học sinh không được điều khiển máy: luôn phủ toàn bộ mọi màn hình,
        // bất kể cờ dto.Fullscreen (giữ lại trong giao thức để tương thích với bản giáo viên cũ).
        _broadcastFullscreen = true;
        foreach (var s in Screen.AllScreens)
        {
            var f = new BroadcastForm(s, true, dto.Title, () => _broadcastFrame);
            _broadcastForms.Add(f);
            f.Show();
        }
        _broadcasting = true;
        UpdateRestrictions();
        foreach (var lf in _lockForms) lf.BringToFront(); // khóa vẫn ưu tiên hơn
        _connection.SendStatusNow();
    }

    void SetBroadcastFrame(Bitmap bmp)
    {
        if (!_broadcasting) { bmp.Dispose(); return; }
        var old = _broadcastFrame;
        _broadcastFrame = bmp;
        foreach (var f in _broadcastForms) f.Invalidate();
        old?.Dispose();
    }

    void StopBroadcast()
    {
        foreach (var f in _broadcastForms) { f.ForceClose(); f.Dispose(); }
        _broadcastForms.Clear();
        _broadcastFrame?.Dispose();
        _broadcastFrame = null;
        _broadcasting = false;
        UpdateRestrictions();
        _connection.SendStatusNow();
    }

    void UpdateRestrictions()
    {
        _keyboard.BlockAll = _locked || (_broadcasting && _broadcastFullscreen); // trình chiếu: chặn cả bàn phím
        _keyboard.BlockSystemKeys = _broadcasting && _broadcastFullscreen;
        _watchdog.Strict = _locked || (_broadcasting && _broadcastFullscreen);
        _watchdog.PauseFocusEnforcement = _locked || _broadcasting;
    }

    // ---------- Khác ----------

    static void DoPower(PowerAction action)
    {
        var args = action switch
        {
            PowerAction.Shutdown => "/s /f /t 15 /c \"Giao vien tat may sau 15 giay\"",
            PowerAction.Restart => "/r /f /t 15 /c \"Giao vien khoi dong lai may sau 15 giay\"",
            _ => "/l /f",
        };
        try
        {
            Process.Start(new ProcessStartInfo("shutdown.exe", args) { CreateNoWindow = true, UseShellExecute = false });
        }
        catch (Exception) { /* bỏ qua */ }
    }

    void Balloon(string text, ToolTipIcon icon)
    {
        _tray.ShowBalloonTip(5000, "Phòng máy", text, icon);
    }

    void ShowAbout() => MessageBox.Show(AboutText, "LopHoc – Quản lý phòng máy", MessageBoxButtons.OK, MessageBoxIcon.Information);

    void TryExit()
    {
        using var dlg = new PasswordForm("Nhập mã lớp của giáo viên để tắt phần mềm quản lý:");
        if (dlg.ShowDialog() != DialogResult.OK) return;
        if (dlg.Password == _cfg.ClassKey)
        {
            _connection.SendAlert(new AlertDto { Level = AlertLevel.Info, Kind = "agent-exit", Text = "Agent được tắt bằng mật khẩu" });
            Thread.Sleep(300);
            ExitThread();
        }
        else
        {
            _connection.SendAlert(new AlertDto { Level = AlertLevel.Danger, Kind = "agent-exit-attempt", Text = "Cố tắt phần mềm quản lý (sai mật khẩu)" });
            MessageBox.Show("Sai mật khẩu. Giáo viên đã được thông báo.", "LopHoc", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void ExitThreadCore()
    {
        _tray.Visible = false;
        _tray.Dispose();
        _keyboard.Dispose();
        _watchdog.Dispose();
        base.ExitThreadCore();
    }
}
