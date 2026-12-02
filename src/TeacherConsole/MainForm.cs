using System.Media;
using System.Text;
using LopHoc.Common;

namespace LopHoc.Teacher;

sealed class MainForm : Form
{
    readonly TeacherConfig _cfg;
    readonly TeacherServer _server;
    readonly ToolTip _tips = new() { InitialDelay = 400, AutoPopDelay = 12000 };
    readonly BroadcastSource _broadcast;
    readonly Dictionary<string, StudentTile> _tiles = new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, ViewerForm> _viewers = new(); // đọc cả từ luồng nền
    readonly Dictionary<string, int> _fullViewRefs = new();
    readonly Dictionary<string, DateTime> _expectOffline = new();

    readonly FlowLayoutPanel _grid = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.FromArgb(241, 245, 249), Padding = new Padding(6) };
    readonly ListView _alerts = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false };
    readonly ToolStripStatusLabel _statusLabel = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly ToolStripStatusLabel _selectionLabel = new();
    readonly ToolStripStatusLabel _qualityLabel = new() { Visible = false };
    readonly ToolStripDropDownButton _broadcastButton = new("Trình chiếu");
    readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 300 };
    readonly string _logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LopHoc", "logs");
    Size _tileSize = new(260, 200);
    DateTime _lastSound;

    // Trạng thái áp dụng cho cả lớp: máy vào sau (hoặc khởi động lại) cũng nhận.
    LockDto? _classLock;
    FocusDto? _classFocus;
    BlockAppsDto _classBlocked = new();
    BroadcastStartDto? _classBroadcast;
    volatile byte[]? _lastFrame; // khung trình chiếu gần nhất, gửi cho máy vào lớp giữa chừng
    volatile string? _relaySource; // đang chiếu màn hình của một học sinh

    public MainForm(TeacherConfig cfg)
    {
        _cfg = cfg;
        Text = "LopHoc – Quản lý phòng máy" + (cfg.Room.Length > 0 ? $" – Phòng {cfg.Room}" : "") + (BuildInfo.Number > 0 ? $" – v{BuildInfo.Number}" : "");
        Font = new Font("Segoe UI", 9.5f);
        Size = new Size(1360, 860);
        StartPosition = FormStartPosition.CenterScreen;
        WindowState = FormWindowState.Maximized;
        Icon = SystemIcons.Application;

        _server = new TeacherServer(cfg);
        _broadcast = new BroadcastSource(cfg, PushFrame, PushCursor, CountBacklog);
        _classBlocked = new BlockAppsDto { Apps = Json.ParseAppList(cfg.LastBlockedApps) };

        BuildUi();

        _server.Connected += s => Ui(() => OnConnected(s));
        _server.Disconnected += (s, reason) => Ui(() => OnDisconnected(s, reason));
        _server.MessageReceived += OnMessage;
        _server.Log += text => Ui(() => AddAlert("(hệ thống)", new AlertDto { Level = AlertLevel.Warning, Kind = "system", Text = text }));

        _uiTimer.Tick += (_, _) => OnUiTimer();
        _uiTimer.Start();

        Shown += (_, _) => StartServer();
        FormClosing += OnClosingMain;
    }

    // ===================== Giao diện =====================

    void BuildUi()
    {
        var tools = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, ImageScalingSize = new Size(20, 20), Padding = new Padding(8, 4, 8, 4), Font = new Font("Segoe UI", 10f) };

        tools.Items.Add(Btn("Chọn tất cả", (_, _) => SelectAll(true)));
        tools.Items.Add(Btn("Bỏ chọn", (_, _) => SelectAll(false)));
        tools.Items.Add(new ToolStripSeparator());
        tools.Items.Add(Btn("🔒 Khóa màn hình", (_, _) => LockTargets()));
        tools.Items.Add(Btn("🔓 Mở khóa", (_, _) => UnlockTargets()));
        tools.Items.Add(new ToolStripSeparator());

        // Khi giáo viên đang trình bày, học sinh không được điều khiển máy: luôn toàn màn hình, khóa bàn phím và chuột.
        _broadcastButton.DropDownItems.Add("Chiếu màn hình của tôi (học sinh không điều khiển được máy)", null, (_, _) => StartBroadcast(true));
        _broadcastButton.DropDownItems.Add(new ToolStripSeparator());
        _broadcastButton.DropDownItems.Add("Dừng trình chiếu", null, (_, _) => StopBroadcast());
        _broadcastButton.Text = "📽 Trình chiếu";
        tools.Items.Add(_broadcastButton);

        tools.Items.Add(Btn("💬 Gửi tin nhắn", (_, _) => SendMessageToTargets()));

        var snap = new ToolStripDropDownButton("📷 Chụp ảnh lớp");
        snap.DropDownItems.Add("Chụp ảnh màn hình (máy đang chọn, hoặc cả lớp)", null, (_, _) => TakeSnapshot());
        snap.DropDownItems.Add("Mở thư mục ảnh chụp", null, (_, _) => OpenSnapshotFolder());
        tools.Items.Add(snap);
        tools.Items.Add(Btn("📎 Gửi file", (_, _) => SendFilesToTargets()));
        _updateButton = Btn("🔄 Cập nhật máy học sinh", (_, _) => PushAgentUpdate());
        _updateButton.Visible = false; // chỉ hiện khi có máy học sinh cần cập nhật
        _updateButton.BackColor = Color.FromArgb(254, 240, 138);
        tools.Items.Add(_updateButton);
        tools.Items.Add(new ToolStripSeparator());

        var focus = new ToolStripDropDownButton("🎯 Chế độ tập trung");
        focus.DropDownItems.Add("Bật chế độ tập trung...", null, (_, _) => StartFocus());
        focus.DropDownItems.Add("Tắt chế độ tập trung", null, (_, _) => StopFocus());
        tools.Items.Add(focus);
        tools.Items.Add(Btn("⛔ Chặn ứng dụng", (_, _) => EditBlockedApps()));
        tools.Items.Add(new ToolStripSeparator());

        var power = new ToolStripDropDownButton("⏻ Nguồn");
        power.DropDownItems.Add("Tắt máy", null, (_, _) => Power(PowerAction.Shutdown));
        power.DropDownItems.Add("Khởi động lại", null, (_, _) => Power(PowerAction.Restart));
        power.DropDownItems.Add("Đăng xuất Windows", null, (_, _) => Power(PowerAction.Logoff));
        tools.Items.Add(power);

        var settings = Btn("⚙ Cài đặt", (_, _) => { if (Dialogs.Settings(this, _cfg)) MessageBox.Show(this, "Đã lưu. Khởi động lại ứng dụng để áp dụng mã lớp / tên phòng mới.", "Cài đặt"); });
        settings.Alignment = ToolStripItemAlignment.Right;
        tools.Items.Add(settings);

        var size = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Alignment = ToolStripItemAlignment.Right, Width = 90 };
        size.Items.AddRange(new object[] { "Nhỏ", "Vừa", "Lớn" });
        size.SelectedIndex = 1;
        size.SelectedIndexChanged += (_, _) =>
        {
            _tileSize = size.SelectedIndex switch { 0 => new Size(200, 155), 2 => new Size(360, 270), _ => new Size(260, 200) };
            foreach (var t in _tiles.Values) t.Size = _tileSize;
        };
        tools.Items.Add(size);
        tools.Items.Add(new ToolStripLabel("Cỡ ô:") { Alignment = ToolStripItemAlignment.Right });

        _alerts.Columns.Add("Thời gian", 90);
        _alerts.Columns.Add("Máy", 140);
        _alerts.Columns.Add("Mức", 80);
        _alerts.Columns.Add("Nội dung", 900);
        var alertMenu = new ContextMenuStrip();
        alertMenu.Items.Add("Xóa danh sách cảnh báo", null, (_, _) => { _alerts.Items.Clear(); foreach (var t in _tiles.Values) { t.AlertCount = 0; t.Invalidate(); } });
        alertMenu.Items.Add("Mở thư mục nhật ký", null, (_, _) => { Directory.CreateDirectory(_logDir); System.Diagnostics.Process.Start("explorer.exe", _logDir); });
        _alerts.ContextMenuStrip = alertMenu;
        _alerts.DoubleClick += (_, _) =>
        {
            if (_alerts.SelectedItems.Count == 1 && _alerts.SelectedItems[0].Tag is string key) OpenViewer(key);
        };

        var alertHeader = new Label
        {
            Text = "  Cảnh báo thao tác bất thường (nhấp đúp để xem màn hình máy đó)", Dock = DockStyle.Top, Height = 26,
            TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.FromArgb(30, 41, 59), ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 9.5f),
        };
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2 };
        split.Panel1.Controls.Add(_grid);
        split.Panel2.Controls.Add(_alerts);
        split.Panel2.Controls.Add(alertHeader);

        var status = new StatusStrip();
        status.Items.Add(_statusLabel);
        status.Items.Add(_qualityLabel);
        status.Items.Add(_selectionLabel);

        Controls.Add(split);
        Controls.Add(tools);
        Controls.Add(status);
        Load += (_, _) => split.SplitterDistance = Math.Max(200, split.Height - 200);
    }

    static ToolStripButton Btn(string text, EventHandler onClick)
    {
        var b = new ToolStripButton(text);
        b.Click += onClick;
        return b;
    }

    void Ui(Action a)
    {
        if (IsHandleCreated && !IsDisposed) BeginInvoke(a);
    }

    void StartServer()
    {
        if (_cfg.ClassKey == new TeacherConfig().ClassKey)
        {
            MessageBox.Show(this,
                "Bạn đang dùng mã lớp mặc định. Hãy đổi mã lớp trong Cài đặt (và trong file lophoc-agent.json trên máy học sinh) để máy lạ không điều khiển được phòng máy.",
                "Cảnh báo bảo mật", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        try
        {
            _server.Start();
            // Lỗi hay gặp nhất khiến "máy giáo viên không nhận được máy học sinh nào": hộp thoại tường lửa của Windows bị bỏ qua / bấm Cancel,
            // khi đó Windows chặn mọi kết nối tới chương trình này. Nhắc ngay trong bảng cảnh báo, không cần đợi người dùng gặp sự cố.
            AddAlert("(hệ thống)", new AlertDto
            {
                Level = AlertLevel.Info, Kind = "firewall-hint",
                Text = $"Đang chờ máy học sinh ở {LocalAddressText()} (cổng {_cfg.TeacherPort}). Nếu Windows hiện hộp thoại \"Windows Security – Allow access\", hãy bấm ALLOW (Cho phép), nếu không máy học sinh sẽ không kết nối được. Lỡ bấm Cancel: chạy lại CaiDat-GiaoVien.bat bằng quyền Administrator.",
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Không mở được cổng {_cfg.TeacherPort}: {ex.Message}\nCó thể ứng dụng giáo viên đang chạy ở cửa sổ khác.", "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ===================== Sự kiện mạng =====================

    void OnConnected(StudentSession s)
    {
        var tile = EnsureTile(s.Key, s.Info.Machine);
        var wasKnownOffline = tile.Tag is "seen" && !tile.Online;
        tile.Tag = "seen";
        tile.Online = true;
        tile.User = s.Info.User;
        tile.Badge = RoomPolicy.Badge(s.Info);
        tile.BadgeWarn = RoomPolicy.NeedsAttention(_cfg.Room, s.Info);
        _tips.SetToolTip(tile, RoomPolicy.Details(s.Info));
        if (tile.BadgeWarn)
            AddAlert(s.Info.Machine, new AlertDto
            {
                Level = AlertLevel.Warning, Kind = "wrong-room",
                Text = $"Máy này thuộc phòng '{s.Info.Room}' nhưng đang kết nối vào phòng '{_cfg.Room}'. Kiểm tra bộ cài đã dùng cho máy này.",
            }, s.Key);
        tile.Invalidate();
        if (wasKnownOffline)
            AddAlert(s.Info.Machine, new AlertDto { Level = AlertLevel.Info, Kind = "reconnect", Text = "Đã kết nối lại" });

        // Áp dụng trạng thái cả lớp cho máy mới vào
        if (_classBlocked.Apps.Count > 0) s.SendJson(MsgType.SetBlockedApps, _classBlocked);
        if (_classFocus != null) s.SendJson(MsgType.FocusStart, _classFocus);
        if (_classLock != null) s.SendJson(MsgType.Lock, _classLock);
        if (_classBroadcast != null && s.Key != _relaySource)
        {
            s.SendJson(MsgType.BroadcastStart, _classBroadcast);
            // Màn hình đứng yên thì không có khung mới; gửi ngay khung gần nhất để máy mới vào không bị trống.
            if (_lastFrame is { } last) s.SetFrame(last);
        }
        else
        {
            // Giáo viên không có buổi trình chiếu nào cho máy này. Nếu giáo viên vừa tắt / mở lại trong vòng 60 giây,
            // máy học sinh vẫn kẹt ở màn hình trình chiếu cũ (và bị chặn bàn phím): lệnh dừng giải phóng máy đó.
            // Vô hại nếu máy không đang trình chiếu. Không đụng tới trạng thái khóa riêng của từng máy.
            s.Send(MsgType.BroadcastStop);
        }
        if (_fullViewRefs.GetValueOrDefault(s.Key) > 0) s.SendJson(MsgType.FullView, new FullViewDto { On = true });
        UpdateStatusBar();
    }

    void OnDisconnected(StudentSession s, string reason)
    {
        if (!_tiles.TryGetValue(s.Key, out var tile)) return;
        tile.Online = false;
        tile.Invalidate();
        var expected = _expectOffline.TryGetValue(s.Key, out var until) && DateTime.UtcNow < until;
        if (!expected && !IsDisposed)
            AddAlert(s.Info.Machine, new AlertDto { Level = AlertLevel.Warning, Kind = "disconnect", Text = $"{reason}. Có thể máy bị rút mạng hoặc phần mềm bị tắt." });
        if (s.Key == _relaySource) StopBroadcast();
        UpdateStatusBar();
    }

    // Luồng nền
    void OnMessage(StudentSession s, MsgType type, byte[] payload)
    {
        switch (type)
        {
            case MsgType.Thumbnail:
            {
                var bmp = ScreenCapture.Decode(payload);
                if (bmp != null) Ui(() => { if (_tiles.TryGetValue(s.Key, out var t)) t.SetThumbnail(bmp); else bmp.Dispose(); });
                break;
            }
            case MsgType.FullFrame:
            {
                if (s.Key == _relaySource) PushFrame(payload, exceptKey: s.Key);
                if (_viewers.ContainsKey(s.Key))
                {
                    var bmp = ScreenCapture.Decode(payload);
                    if (bmp != null) Ui(() => { if (_viewers.TryGetValue(s.Key, out var v)) v.SetFrame(bmp); else bmp.Dispose(); });
                }
                break;
            }
            case MsgType.SnapshotImage:
                _snapshot?.Accept(s.Key, payload);
                break;
            case MsgType.FileResult:
            {
                var r = Json.Parse<FileResultDto>(payload);
                if (_transfers.TryGetValue(r.Id, out var tracker)) tracker.Report(s.Key, r.Ok, r.Message);
                break;
            }
            case MsgType.Status:
            {
                var st = Json.Parse<StatusDto>(payload);
                Ui(() => { if (_tiles.TryGetValue(s.Key, out var t)) { t.Status = st; t.Invalidate(); } });
                break;
            }
            case MsgType.Alert:
            {
                var a = Json.Parse<AlertDto>(payload);
                // Máy học sinh bản cũ vẫn báo khi mở cmd / PowerShell; giáo viên bỏ qua cho nhẹ.
                if (a.Kind == "suspicious-app" && System.Text.RegularExpressions.Regex.IsMatch(a.Text, @"\b(cmd|powershell|pwsh)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) break;
                Ui(() => AddAlert(s.Info.Machine, a, s.Key));
                break;
            }
        }
    }

    StudentTile EnsureTile(string key, string machine)
    {
        if (_tiles.TryGetValue(key, out var t)) return t;
        t = new StudentTile(key, machine) { Size = _tileSize };
        t.SelectionChanged += (_, _) => UpdateStatusBar();
        t.OpenRequested += (_, _) => OpenViewer(key);
        t.ContextMenuStrip = TileMenu(key);
        _tiles[key] = t;

        // Sắp xếp theo tên máy
        _grid.SuspendLayout();
        _grid.Controls.Add(t);
        var ordered = _tiles.Values.OrderBy(x => x.Machine, StringComparer.OrdinalIgnoreCase).ToList();
        for (int i = 0; i < ordered.Count; i++) _grid.Controls.SetChildIndex(ordered[i], i);
        _grid.ResumeLayout();
        return t;
    }

    ContextMenuStrip TileMenu(string key)
    {
        var m = new ContextMenuStrip();
        m.Items.Add("Xem lớn", null, (_, _) => OpenViewer(key));
        m.Items.Add("Chiếu màn hình máy này cho cả lớp", null, (_, _) => StartRelay(key));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Khóa", null, (_, _) => Send(new[] { key }, MsgType.Lock, new LockDto { Text = _cfg.LastLockText }));
        m.Items.Add("Mở khóa", null, (_, _) => Send(new[] { key }, MsgType.Unlock));
        m.Items.Add("Gửi tin nhắn...", null, (_, _) =>
        {
            var text = Dialogs.Prompt(this, "Gửi tin nhắn", $"Nội dung gửi tới {_tiles[key].Machine}:", "", true, "Gửi");
            if (!string.IsNullOrWhiteSpace(text)) Send(new[] { key }, MsgType.Message, new MessageDto { Text = text });
        });
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Khởi động lại máy này", null, (_, _) => Power(PowerAction.Restart, new[] { key }));
        m.Items.Add("Tắt máy này", null, (_, _) => Power(PowerAction.Shutdown, new[] { key }));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Xóa khỏi danh sách (khi máy không còn dùng)", null, (_, _) =>
        {
            if (_tiles.Remove(key, out var t)) { _grid.Controls.Remove(t); t.Dispose(); UpdateStatusBar(); }
        });
        return m;
    }

    // ===================== Chọn máy =====================

    void SelectAll(bool on)
    {
        foreach (var t in _tiles.Values) t.Selected = on;
        UpdateStatusBar();
    }

    /// <summary>Máy được chọn; nếu không chọn máy nào thì là cả lớp.</summary>
    (List<string> Keys, bool WholeClass) Targets()
    {
        var selected = _tiles.Values.Where(t => t.Selected).Select(t => t.Key).ToList();
        return selected.Count > 0 ? (selected, false) : (_tiles.Keys.ToList(), true);
    }

    string TargetDescription()
    {
        var (keys, whole) = Targets();
        return whole ? $"cả lớp ({_server.Sessions.Count} máy đang kết nối)" : $"{keys.Count} máy đang chọn";
    }

    void Send(IEnumerable<string> keys, MsgType type, object? dto = null)
    {
        var payload = dto == null ? Array.Empty<byte>() : Json.Bytes(dto);
        foreach (var k in keys) _server.Get(k)?.Send(type, payload);
    }

    // ===================== Chụp ảnh lớp =====================

    static readonly string SnapshotRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "LopHoc", "AnhChup");
    volatile SnapshotCollector? _snapshot;

    /// <summary>
    /// Chụp ảnh màn hình đầy đủ của các máy đang chọn (hoặc cả lớp) và lưu vào Tài liệu\LopHoc\AnhChup\ngày_giờ,
    /// mỗi máy một file. Đợi tối đa 6 giây; máy nào chưa gửi (đang chậm, hoặc chưa cập nhật phần mềm)
    /// được thay bằng ảnh thu nhỏ trong lưới để không thiếu máy nào.
    /// </summary>
    void TakeSnapshot()
    {
        if (_snapshot != null)
        {
            AddAlert("(hệ thống)", new AlertDto { Level = AlertLevel.Info, Kind = "snapshot", Text = "Đang chụp ảnh, vui lòng đợi vài giây." });
            return;
        }
        var targets = Targets().Keys
            .Where(k => _server.Get(k) != null && _tiles.ContainsKey(k))
            .Select(k => (Key: k, Machine: _tiles[k].Machine))
            .ToList();
        if (targets.Count == 0)
        {
            AddAlert("(hệ thống)", new AlertDto { Level = AlertLevel.Warning, Kind = "snapshot", Text = "Không có máy nào đang kết nối để chụp ảnh." });
            return;
        }

        SnapshotCollector collector;
        try { collector = new SnapshotCollector(Path.Combine(SnapshotRoot, DateTime.Now.ToString("yyyy-MM-dd_HHmmss")), targets); }
        catch (Exception ex)
        {
            AddAlert("(hệ thống)", new AlertDto { Level = AlertLevel.Warning, Kind = "snapshot", Text = $"Không tạo được thư mục ảnh chụp: {ex.Message}" });
            return;
        }
        _snapshot = collector;
        Send(targets.Select(t => t.Key), MsgType.SnapshotRequest);

        var timer = new System.Windows.Forms.Timer { Interval = 6000 };
        timer.Tick += (_, _) => { timer.Dispose(); FinishSnapshot(collector); };
        timer.Start();
    }

    void FinishSnapshot(SnapshotCollector collector)
    {
        var small = 0;
        foreach (var (key, path) in collector.Missing())
            if (_tiles.TryGetValue(key, out var tile) && tile.SaveThumbnail(path)) small++;
        _snapshot = null;

        var missing = collector.Expected - collector.Received - small;
        var text = $"Đã lưu {collector.Received}/{collector.Expected} ảnh đầy đủ vào {collector.Folder}";
        if (small > 0) text += $"; {small} máy dùng ảnh thu nhỏ (máy chưa trả lời kịp hoặc chưa cập nhật phần mềm)";
        if (missing > 0) text += $"; {missing} máy không có ảnh";
        AddAlert("(hệ thống)", new AlertDto { Level = missing > 0 ? AlertLevel.Warning : AlertLevel.Info, Kind = "snapshot", Text = text });
    }

    void OpenSnapshotFolder()
    {
        try
        {
            Directory.CreateDirectory(SnapshotRoot);
            System.Diagnostics.Process.Start("explorer.exe", SnapshotRoot);
        }
        catch (Exception ex)
        {
            AddAlert("(hệ thống)", new AlertDto { Level = AlertLevel.Warning, Kind = "snapshot", Text = $"Không mở được thư mục ảnh chụp: {ex.Message}" });
        }
    }

    // ===================== Cập nhật máy học sinh =====================

    readonly UpdateHub _hub = new();
    ToolStripButton _updateButton = null!;
    volatile bool _updating;
    long _announcedUpdate;

    void RefreshUpdateButton()
    {
        _hub.Refresh();
        var outdated = _hub.Outdated(_server.Sessions).Count;
        _updateButton.Visible = outdated > 0 && !_updating;
        _updateButton.Text = $"🔄 Cập nhật {outdated} máy học sinh";
        // Thông báo một lần cho mỗi bản mới (không lặp mỗi 2 giây).
        if (outdated > 0 && _hub.Agent != null && _announcedUpdate != _hub.Agent.Number)
        {
            _announcedUpdate = _hub.Agent.Number;
            AddAlert("(hệ thống)", new AlertDto
            {
                Level = AlertLevel.Info, Kind = "update",
                Text = $"🔄 Có bản phần mềm mới ({_hub.Agent.Version}) cho {outdated} máy học sinh. Bấm \"Cập nhật máy học sinh\" lúc rảnh (không đang trình chiếu hay làm bài).",
            });
        }
    }

    /// <summary>
    /// Đẩy bản agent mới (có chữ ký) cho các máy cần cập nhật và đang rảnh. Máy nhận xong tự thay file và khởi động lại phần mềm
    /// trong khoảng một phút; nếu bản mới không chạy ổn thì tự quay về bản cũ.
    /// </summary>
    void PushAgentUpdate()
    {
        var manifest = _hub.Agent;
        if (manifest == null || _updating) return;
        var outdated = _hub.Outdated(_server.Sessions);
        var idle = outdated.Where(s => !UpdateHub.IsBusy(s)).ToList();
        var busy = outdated.Count - idle.Count;
        if (idle.Count == 0)
        {
            AddAlert("(hệ thống)", new AlertDto { Level = AlertLevel.Warning, Kind = "update", Text = "Các máy cần cập nhật đều đang khóa / trình chiếu / tập trung. Thử lại khi rảnh." });
            return;
        }

        var traffic = FileTransferTracker.FormatSize(manifest.Size * idle.Count);
        var msg = $"Cập nhật {idle.Count} máy học sinh lên bản {manifest.Version}?\n\n" +
                  $"• Phần mềm trên các máy này sẽ khởi động lại trong khoảng 1 phút.\n" +
                  $"• Cần gửi khoảng {traffic} qua mạng.\n" +
                  (busy > 0 ? $"• {busy} máy đang khóa / trình chiếu / tập trung sẽ bỏ qua lần này.\n" : "") +
                  "• Nếu bản mới không chạy ổn, máy tự quay về bản cũ.";
        if (MessageBox.Show(this, msg, "Cập nhật máy học sinh", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        _updating = true;
        _updateButton.Visible = false;
        var names = idle.ToDictionary(s => s.Key, s => s.Info.Machine);
        _ = Task.Run(() => PushAgentUpdateAsync(manifest, idle, names));
    }

    async Task PushAgentUpdateAsync(UpdateManifest manifest, List<StudentSession> targets, Dictionary<string, string> names)
    {
        try
        {
            var id = Interlocked.Increment(ref _nextFileId);
            var tracker = new FileTransferTracker(id, $"cập nhật phần mềm {manifest.Version}", manifest.Size, targets.Select(s => s.Key));
            _transfers[id] = tracker;
            Ui(() => AddAlert("(hệ thống)", new AlertDto { Level = AlertLevel.Info, Kind = "update", Text = $"🔄 Đang gửi bản {manifest.Version} tới {targets.Count} máy..." }));

            // Tối đa 6 máy cùng lúc: bản cập nhật ~70 MB, gửi cả lớp một lượt sẽ nghẽn mạng của máy giáo viên.
            using var gate = new SemaphoreSlim(6);
            await Task.WhenAll(targets.Select(async s =>
            {
                await gate.WaitAsync();
                try
                {
                    await s.SendFileAsync(id, _hub.AgentPath, "agent.new", manifest.Size, manifest.Sha256, CancellationToken.None, dto =>
                    {
                        dto.Kind = FileKinds.AgentUpdate;
                        dto.Update = manifest;
                    });
                }
                catch (Exception ex) { tracker.Report(s.Key, false, "gửi lỗi: " + (ex.Message.Length > 60 ? ex.Message[..60] : ex.Message)); }
                finally { gate.Release(); }
            }));

            await Task.WhenAny(tracker.WhenComplete, Task.Delay(TimeSpan.FromSeconds(90)));
            _transfers.TryRemove(id, out _);
            Ui(() => AddAlert("(hệ thống)", new AlertDto
            {
                Level = tracker.Succeeded == tracker.Expected ? AlertLevel.Info : AlertLevel.Warning, Kind = "update",
                Text = tracker.Summary(k => names.GetValueOrDefault(k, k)).Replace("📎", "🔄") + ". Các máy sẽ tự khởi động lại phần mềm trong khoảng 1 phút.",
            }));
        }
        finally { _updating = false; }
    }

    // ===================== Gửi file =====================

    readonly System.Collections.Concurrent.ConcurrentDictionary<int, FileTransferTracker> _transfers = new();
    int _nextFileId;

    /// <summary>
    /// Gửi một hay nhiều file cho các máy đang chọn (hoặc cả lớp). File lưu vào thư mục "Bài giáo viên gửi" trên màn hình nền
    /// của học sinh, được kiểm tra SHA-256 trước khi hiện ra. Kết quả từng máy hiện trong bảng cảnh báo.
    /// </summary>
    void SendFilesToTargets()
    {
        var keys = Targets().Keys.Where(k => _server.Get(k) != null && _tiles.ContainsKey(k)).ToList();
        if (keys.Count == 0)
        {
            AddAlert("(hệ thống)", new AlertDto { Level = AlertLevel.Warning, Kind = "file", Text = "Không có máy nào đang kết nối để gửi file." });
            return;
        }
        using var dlg = new OpenFileDialog { Title = $"Chọn file gửi cho {TargetDescription()}", Multiselect = true, CheckFileExists = true };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        var files = new List<(string Path, string Name, long Size)>();
        foreach (var p in dlg.FileNames)
        {
            var fi = new FileInfo(p);
            if (fi.Length > FileReceiver.MaxBytes)
            {
                AddAlert("(hệ thống)", new AlertDto { Level = AlertLevel.Warning, Kind = "file", Text = $"Bỏ qua '{fi.Name}': lớn hơn {FileReceiver.MaxBytes / 1048576} MB." });
                continue;
            }
            files.Add((p, fi.Name, fi.Length));
        }
        if (files.Count == 0) return;

        var totalTraffic = files.Sum(f => f.Size) * keys.Count;
        if (totalTraffic > 1L << 30 &&
            MessageBox.Show(this, $"Sẽ gửi {files.Count} file ({FileTransferTracker.FormatSize(files.Sum(f => f.Size))}) tới {keys.Count} máy, tổng khoảng {FileTransferTracker.FormatSize(totalTraffic)} lưu lượng mạng. Tiếp tục?",
                "Gửi file", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        var names = keys.ToDictionary(k => k, k => _tiles[k].Machine); // chụp trước: _tiles chỉ dùng được ở luồng giao diện
        _ = Task.Run(() => SendFilesAsync(files, keys, names));
    }

    async Task SendFilesAsync(List<(string Path, string Name, long Size)> files, List<string> keys, Dictionary<string, string> names)
    {
        foreach (var (path, name, size) in files)
        {
            string sha;
            try
            {
                await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan | FileOptions.Asynchronous);
                sha = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(fs));
            }
            catch (Exception ex)
            {
                Ui(() => AddAlert("(hệ thống)", new AlertDto { Level = AlertLevel.Warning, Kind = "file", Text = $"Không đọc được '{name}': {ex.Message}" }));
                continue;
            }

            var id = Interlocked.Increment(ref _nextFileId);
            var tracker = new FileTransferTracker(id, name, size, keys);
            _transfers[id] = tracker;
            Ui(() => AddAlert("(hệ thống)", new AlertDto { Level = AlertLevel.Info, Kind = "file", Text = $"📎 Đang gửi '{name}' ({FileTransferTracker.FormatSize(size)}) tới {keys.Count} máy..." }));

            await Task.WhenAll(keys.Select(async k =>
            {
                var session = _server.Get(k);
                if (session == null) { tracker.Report(k, false, "mất kết nối"); return; }
                try { await session.SendFileAsync(id, path, name, size, sha, CancellationToken.None); }
                catch (Exception ex) { tracker.Report(k, false, "gửi lỗi: " + (ex.Message.Length > 60 ? ex.Message[..60] : ex.Message)); }
            }));

            // Máy nhận xong còn phải kiểm tra SHA-256 rồi báo lại; đợi tối đa 60 giây.
            await Task.WhenAny(tracker.WhenComplete, Task.Delay(TimeSpan.FromSeconds(60)));
            _transfers.TryRemove(id, out _);
            var ok = tracker.Succeeded == tracker.Expected;
            Ui(() => AddAlert("(hệ thống)", new AlertDto
            {
                Level = ok ? AlertLevel.Info : AlertLevel.Warning, Kind = "file",
                Text = tracker.Summary(k => names.GetValueOrDefault(k, k)),
            }));
        }
    }

    // ===================== Lệnh =====================

    void LockTargets()
    {
        var text = Dialogs.Prompt(this, "Khóa màn hình", $"Khóa màn hình {TargetDescription()}. Dòng chữ hiện trên màn hình học sinh:", _cfg.LastLockText, false, "Khóa");
        if (text == null) return;
        _cfg.LastLockText = text;
        ConfigFile.TrySave(TeacherConfig.FileName, _cfg);
        var (keys, whole) = Targets();
        var dto = new LockDto { Text = text };
        if (whole) _classLock = dto;
        Send(keys, MsgType.Lock, dto);
    }

    void UnlockTargets()
    {
        var (keys, whole) = Targets();
        if (whole) _classLock = null;
        Send(keys, MsgType.Unlock);
    }

    void SendMessageToTargets()
    {
        var text = Dialogs.Prompt(this, "Gửi tin nhắn", $"Gửi tới {TargetDescription()}:", "", true, "Gửi");
        if (string.IsNullOrWhiteSpace(text)) return;
        Send(Targets().Keys, MsgType.Message, new MessageDto { Text = text });
    }

    void StartBroadcast(bool fullscreen)
    {
        StopRelayOnly();
        _lastFrame = null;
        _classBroadcast = new BroadcastStartDto { Fullscreen = fullscreen, Title = "Màn hình giáo viên" };
        Send(_tiles.Keys, MsgType.BroadcastStart, _classBroadcast);
        _broadcast.Start();
        _broadcastButton.Text = "📽 ĐANG TRÌNH CHIẾU";
        _broadcastButton.BackColor = Color.FromArgb(254, 202, 202);
    }

    void StartRelay(string key)
    {
        if (_server.Get(key) == null) return;
        _broadcast.Stop();
        StopRelayOnly();
        _relaySource = key;
        AddFullViewRef(key);
        _lastFrame = null;
        _classBroadcast = new BroadcastStartDto { Fullscreen = true, Title = $"Màn hình của {_tiles[key].Machine}" };
        Send(_tiles.Keys.Where(k => k != key), MsgType.BroadcastStart, _classBroadcast);
        _broadcastButton.Text = $"📽 ĐANG CHIẾU {_tiles[key].Machine}";
        _broadcastButton.BackColor = Color.FromArgb(254, 202, 202);
    }

    void StopRelayOnly()
    {
        if (_relaySource == null) return;
        ReleaseFullViewRef(_relaySource);
        _relaySource = null;
    }

    void StopBroadcast()
    {
        _broadcast.Stop();
        StopRelayOnly();
        _classBroadcast = null;
        _lastFrame = null;
        Send(_tiles.Keys, MsgType.BroadcastStop);
        _broadcastButton.Text = "📽 Trình chiếu";
        _broadcastButton.BackColor = SystemColors.Control;
    }

    // Luồng nền: đẩy khung hình tới mọi máy (trừ máy nguồn khi chiếu màn hình học sinh)
    void PushFrame(byte[] jpeg) => PushFrame(jpeg, null);

    // Luồng nền: số máy chưa gửi xong khung trình chiếu trước / tổng số máy (để tự hạ chất lượng khi nghẽn).
    (int Backlogged, int Total) CountBacklog()
    {
        var sessions = _server.Sessions;
        return (sessions.Count(s => s.HasPendingFrame), sessions.Count);
    }

    // Luồng nền: vị trí con trỏ giáo viên (gói 9 byte) tới mọi máy.
    void PushCursor(byte[] packet)
    {
        foreach (var s in _server.Sessions) s.SetCursor(packet);
    }

    void PushFrame(byte[] jpeg, string? exceptKey)
    {
        _lastFrame = jpeg;
        foreach (var s in _server.Sessions)
            if (s.Key != exceptKey) s.SetFrame(jpeg);
    }

    void StartFocus()
    {
        var dto = Dialogs.Focus(this, _cfg);
        if (dto == null) return;
        var (keys, whole) = Targets();
        if (whole) _classFocus = dto;
        Send(keys, MsgType.FocusStart, dto);
    }

    void StopFocus()
    {
        var (keys, whole) = Targets();
        if (whole) _classFocus = null;
        Send(keys, MsgType.FocusStop);
    }

    void EditBlockedApps()
    {
        var text = Dialogs.Prompt(this, "Chặn ứng dụng",
            "Các ứng dụng bị chặn trên cả lớp, luôn có hiệu lực (tên tiến trình, cách nhau dấu phẩy). Ví dụ: Roblox, steam, RiotClientServices, Zalo, Telegram. Để trống để bỏ chặn tất cả.",
            string.Join(", ", _classBlocked.Apps), true, "Áp dụng");
        if (text == null) return;
        _classBlocked = new BlockAppsDto { Apps = Json.ParseAppList(text) };
        _cfg.LastBlockedApps = string.Join(", ", _classBlocked.Apps);
        ConfigFile.TrySave(TeacherConfig.FileName, _cfg);
        Send(_tiles.Keys, MsgType.SetBlockedApps, _classBlocked);
    }

    void Power(PowerAction action, IEnumerable<string>? keys = null)
    {
        var list = keys?.ToList() ?? Targets().Keys;
        var what = action switch { PowerAction.Shutdown => "TẮT", PowerAction.Restart => "KHỞI ĐỘNG LẠI", _ => "ĐĂNG XUẤT" };
        var desc = keys == null ? TargetDescription() : string.Join(", ", list.Select(k => _tiles[k].Machine));
        if (MessageBox.Show(this, $"{what} {desc}?\nBài làm chưa lưu trên máy học sinh sẽ bị mất.", "Xác nhận",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        foreach (var k in list) _expectOffline[k] = DateTime.UtcNow.AddMinutes(3);
        Send(list, MsgType.Power, new PowerDto { Action = action });
    }

    // ===================== Xem lớn =====================

    void OpenViewer(string key)
    {
        if (!_tiles.TryGetValue(key, out var tile)) return;
        if (_viewers.TryGetValue(key, out var existing)) { existing.Activate(); return; }

        var actions = new ToolStripItem[]
        {
            new ToolStripButton("🔒 Khóa", null, (_, _) => Send(new[] { key }, MsgType.Lock, new LockDto { Text = _cfg.LastLockText })),
            new ToolStripButton("🔓 Mở khóa", null, (_, _) => Send(new[] { key }, MsgType.Unlock)),
            new ToolStripButton("💬 Tin nhắn", null, (_, _) =>
            {
                var t = Dialogs.Prompt(this, "Gửi tin nhắn", $"Gửi tới {tile.Machine}:", "", true, "Gửi");
                if (!string.IsNullOrWhiteSpace(t)) Send(new[] { key }, MsgType.Message, new MessageDto { Text = t });
            }),
            new ToolStripButton("📽 Chiếu màn hình này cho cả lớp", null, (_, _) => StartRelay(key)),
        };
        var v = new ViewerForm(key, tile.Machine, actions);
        _viewers[key] = v;
        v.FormClosed += (_, _) => { _viewers.TryRemove(key, out _); ReleaseFullViewRef(key); };
        AddFullViewRef(key);
        v.Show(this);
    }

    void AddFullViewRef(string key)
    {
        var n = _fullViewRefs.GetValueOrDefault(key) + 1;
        _fullViewRefs[key] = n;
        if (n == 1) Send(new[] { key }, MsgType.FullView, new FullViewDto { On = true });
    }

    void ReleaseFullViewRef(string key)
    {
        var n = Math.Max(0, _fullViewRefs.GetValueOrDefault(key) - 1);
        _fullViewRefs[key] = n;
        if (n == 0) Send(new[] { key }, MsgType.FullView, new FullViewDto { On = false });
    }

    // ===================== Cảnh báo =====================

    void AddAlert(string machine, AlertDto a, string? key = null)
    {
        var levelText = a.Level switch { AlertLevel.Danger => "Nghiêm trọng", AlertLevel.Warning => "Cảnh báo", _ => "Thông tin" };
        var item = new ListViewItem(new[] { a.Time.ToString("HH:mm:ss"), machine, levelText, a.Text }) { Tag = key };
        item.BackColor = a.Level switch
        {
            AlertLevel.Danger => Color.FromArgb(254, 226, 226),
            AlertLevel.Warning => Color.FromArgb(254, 243, 199),
            _ => Color.White,
        };
        _alerts.Items.Insert(0, item);
        while (_alerts.Items.Count > 500) _alerts.Items.RemoveAt(_alerts.Items.Count - 1);

        if (key != null && _tiles.TryGetValue(key, out var tile) && a.Level >= AlertLevel.Warning)
        {
            tile.AlertCount++;
            tile.AlertLevel = a.Level;
            tile.AlertUntil = DateTime.Now.AddSeconds(8);
        }
        if (a.Level >= AlertLevel.Warning && DateTime.Now - _lastSound > TimeSpan.FromSeconds(3))
        {
            _lastSound = DateTime.Now;
            (a.Level == AlertLevel.Danger ? SystemSounds.Hand : SystemSounds.Exclamation).Play();
        }
        WriteLog(machine, levelText, a);
    }

    void WriteLog(string machine, string level, AlertDto a)
    {
        try
        {
            Directory.CreateDirectory(_logDir);
            var file = Path.Combine(_logDir, $"canh-bao-{DateTime.Now:yyyy-MM-dd}.csv");
            var isNew = !File.Exists(file);
            using var w = new StreamWriter(file, append: true, new UTF8Encoding(true));
            if (isNew) w.WriteLine("Thoi gian,May,Muc,Loai,Noi dung");
            w.WriteLine($"{a.Time:yyyy-MM-dd HH:mm:ss},{Csv(machine)},{Csv(level)},{Csv(a.Kind)},{Csv(a.Text)}");
        }
        catch { /* không ghi được nhật ký thì bỏ qua */ }
    }

    static string Csv(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";

    // ===================== Khác =====================

    void OnUiTimer()
    {
        // Nhấp nháy ô có cảnh báo
        foreach (var t in _tiles.Values)
            if (DateTime.Now < t.AlertUntil.AddSeconds(1)) t.Invalidate();
    }

    /// <summary>
    /// Các địa chỉ IPv4 của máy giáo viên (không kể 127.x / 169.254.x). Hiện trên thanh trạng thái để người cài biết cần điền địa chỉ nào
    /// vào máy học sinh khi máy học sinh không cùng dải mạng (không nghe được tín hiệu tự tìm).
    /// </summary>
    static string LocalAddressText()
    {
        try
        {
            var list = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up &&
                            n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses
                    .Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254"))
                    .Select(a => a.Address.ToString() + (n.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase) ? " (Tailscale)" : "")))
                .Distinct().ToList();
            return list.Count > 0 ? string.Join(" / ", list) : "chưa có mạng";
        }
        catch { return "?"; }
    }

    void UpdateStatusBar()
    {
        var online = _tiles.Values.Count(t => t.Online);
        _statusLabel.Text = $"Địa chỉ máy giáo viên: {LocalAddressText()} (cổng {_cfg.TeacherPort}) · {online}/{_tiles.Count} máy đang kết nối" +
                            (_cfg.Room.Length > 0 ? $" · Phòng {_cfg.Room}" : "") +
                            (_classFocus != null ? " · Đang bật chế độ tập trung" : "") +
                            (_classLock != null ? " · Đang khóa cả lớp" : "");
        UpdateQualityLabel();
        var sel = _tiles.Values.Count(t => t.Selected);
        _selectionLabel.Text = sel == 0 ? "Không chọn máy nào → lệnh áp dụng cho cả lớp" : $"Đang chọn {sel} máy";
    }

    /// <summary>Hiện bậc chất lượng trình chiếu trên thanh trạng thái (chỉ khi đang chiếu từ màn hình giáo viên).</summary>
    void UpdateQualityLabel()
    {
        if (!_broadcast.Running) { _qualityLabel.Visible = false; return; }
        var level = _broadcast.QualityLevel;
        var (w, q) = _broadcast.CurrentEncoding;
        var detail = w > 0 ? $" ({w} px, q{q})" : "";
        if (!_cfg.BroadcastAdaptive) _qualityLabel.Text = $"Chiếu: cố định{detail}";
        else if (level == 0) _qualityLabel.Text = $"Chiếu: chất lượng đầy đủ{detail}";
        else _qualityLabel.Text = $"Chiếu: đã hạ bậc {level}/{BroadcastGovernor.MaxLevel} do đường truyền nghẽn{detail}";
        _qualityLabel.ForeColor = level == 0 ? SystemColors.ControlText : Color.FromArgb(180, 83, 9);
        _qualityLabel.Visible = true;
    }

    void OnClosingMain(object? sender, FormClosingEventArgs e)

    {
        var anyActive = _classLock != null || _classFocus != null || _classBroadcast != null;
        if (anyActive)
        {
            var r = MessageBox.Show(this, "Mở khóa, tắt trình chiếu và chế độ tập trung trên các máy học sinh trước khi thoát?",
                "Thoát", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) { e.Cancel = true; return; }
            if (r == DialogResult.Yes)
            {
                Send(_tiles.Keys, MsgType.Unlock);
                Send(_tiles.Keys, MsgType.BroadcastStop);
                Send(_tiles.Keys, MsgType.FocusStop);
                Thread.Sleep(500); // cho lệnh kịp gửi đi
            }
        }
        _broadcast.Stop();
        _server.Stop();
        Native.SetThreadExecutionState(Native.ES_CONTINUOUS); // trả lại chế độ ngủ bình thường của Windows
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        UpdateStatusBar();
        KeepAwake();
        System.Windows.Forms.Timer t = new() { Interval = 2000 };
        t.Tick += (_, _) => { UpdateStatusBar(); KeepAwake(); RefreshUpdateButton(); };
        t.Start();
    }

    /// <summary>
    /// Máy giáo viên không được ngủ khi chương trình đang mở: ngủ là cả lớp mất kết nối (giáo viên đứng giảng
    /// thường không đụng chuột / bàn phím nên Windows coi là rảnh). Khi đang trình chiếu thì giữ cả màn hình sáng
    /// để ảnh chụp không bị đen. Gọi lặp lại mỗi 2 giây để cập nhật theo trạng thái trình chiếu.
    /// </summary>
    void KeepAwake()
    {
        var flags = Native.ES_CONTINUOUS | Native.ES_SYSTEM_REQUIRED;
        if (_classBroadcast != null) flags |= Native.ES_DISPLAY_REQUIRED;
        Native.SetThreadExecutionState(flags);
    }
}
