using LopHoc.Common;

namespace LopHoc.Teacher;

static class Dialogs
{
    static Form MakeForm(string title, int width)
    {
        return new Form
        {
            Text = title,
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            Font = new Font("Segoe UI", 10),
            ClientSize = new Size(width, 100),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(12),
        };
    }

    static FlowLayoutPanel Buttons(Form f, string okText = "OK")
    {
        var ok = new Button { Text = okText, DialogResult = DialogResult.OK, AutoSize = true, MinimumSize = new Size(100, 32) };
        var cancel = new Button { Text = "Hủy", DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(100, 32) };
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        var p = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
        p.Controls.Add(cancel);
        p.Controls.Add(ok);
        return p;
    }

    /// <summary>Hộp nhập văn bản. Trả về null nếu bấm Hủy.</summary>
    public static string? Prompt(IWin32Window owner, string title, string label, string initial, bool multiline, string okText = "OK")
    {
        using var f = MakeForm(title, 480);
        var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };
        var box = new TextBox
        {
            Text = initial, Multiline = multiline, Width = 460, Height = multiline ? 120 : 28,
            ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None, AcceptsReturn = false,
        };
        layout.Controls.Add(new Label { Text = label, AutoSize = true, MaximumSize = new Size(460, 0), Padding = new Padding(0, 0, 0, 6) });
        layout.Controls.Add(box);
        layout.Controls.Add(Buttons(f, okText));
        f.Controls.Add(layout);
        f.Shown += (_, _) => { box.Focus(); box.SelectAll(); };
        return f.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
    }

    static readonly (string Label, string Process)[] CommonApps =
    {
        ("Microsoft Word", "winword"), ("Microsoft PowerPoint", "powerpnt"), ("Microsoft Excel", "excel"),
        ("Google Chrome", "chrome"), ("Microsoft Edge", "msedge"), ("Firefox", "firefox"),
        ("Scratch 3", "scratch 3"), ("Notepad", "notepad"), ("Paint", "mspaint"),
        ("Python IDLE", "pythonw"), ("Visual Studio Code", "code"), ("Free Pascal", "fp"),
        ("Dev-C++", "devcpp"), ("Code::Blocks", "codeblocks"),
    };

    /// <summary>Hộp thoại bật chế độ tập trung.</summary>
    public static FocusDto? Focus(IWin32Window owner, TeacherConfig cfg)
    {
        using var f = MakeForm("Chế độ tập trung", 520);
        var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };
        var current = Json.ParseAppList(cfg.LastFocusApps).ToHashSet();
        var list = new CheckedListBox { Width = 500, Height = 230, CheckOnClick = true, MultiColumn = true, ColumnWidth = 240 };
        foreach (var (label, proc) in CommonApps)
            list.Items.Add(new AppItem(label, proc), current.Remove(proc));
        var extra = new TextBox { Width = 500, Text = string.Join(", ", current) };
        var close = new CheckBox { Text = "Đóng hẳn ứng dụng vi phạm (mặc định chỉ thu nhỏ và đưa ứng dụng bài học lên lại)", AutoSize = true, MaximumSize = new Size(500, 0), Checked = cfg.LastFocusCloseViolators };

        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(500, 0), Padding = new Padding(0, 0, 0, 6),
            Text = "Học sinh chỉ được dùng các ứng dụng dưới đây. Mở ứng dụng khác sẽ bị chặn và giáo viên nhận cảnh báo. " +
                   "Bộ gõ tiếng Việt (Unikey, EVKey) luôn được phép.",
        });
        layout.Controls.Add(list);
        layout.Controls.Add(new Label { Text = "Ứng dụng khác (tên tiến trình, cách nhau dấu phẩy, xem trong Task Manager → Chi tiết):", AutoSize = true, MaximumSize = new Size(500, 0), Padding = new Padding(0, 8, 0, 4) });
        layout.Controls.Add(extra);
        layout.Controls.Add(close);
        layout.Controls.Add(Buttons(f, "Bật chế độ tập trung"));
        f.Controls.Add(layout);

        while (f.ShowDialog(owner) == DialogResult.OK)
        {
            var apps = list.CheckedItems.Cast<AppItem>().Select(a => a.Process)
                .Concat(Json.ParseAppList(extra.Text)).Distinct().ToList();
            if (apps.Count == 0)
            {
                MessageBox.Show(f, "Hãy chọn ít nhất một ứng dụng.", "Chế độ tập trung", MessageBoxButtons.OK, MessageBoxIcon.Information);
                continue;
            }
            cfg.LastFocusApps = string.Join(", ", apps);
            cfg.LastFocusCloseViolators = close.Checked;
            ConfigFile.TrySave(TeacherConfig.FileName, cfg);
            return new FocusDto { AllowedApps = apps, CloseViolators = close.Checked };
        }
        return null;
    }

    sealed record AppItem(string Label, string Process)
    {
        public override string ToString() => Label;
    }

    public static bool Settings(IWin32Window owner, TeacherConfig cfg)
    {
        using var f = MakeForm("Cài đặt", 460);
        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        var key = new TextBox { Width = 260, Text = cfg.ClassKey };
        var room = new TextBox { Width = 260, Text = cfg.Room };
        var fps = new NumericUpDown { Minimum = 1, Maximum = 15, Value = Math.Clamp(cfg.BroadcastFps, 1, 15), Width = 80 };
        var width = new NumericUpDown { Minimum = 640, Maximum = 3840, Increment = 160, Value = Math.Clamp(cfg.BroadcastWidth, 640, 3840), Width = 80 };
        void Row(string label, Control c)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 6, 8, 0) });
            grid.Controls.Add(c);
        }
        Row("Mã lớp (giống trên máy học sinh):", key);
        Row("Tên phòng (tùy chọn):", room);
        Row("Trình chiếu: khung hình / giây", fps);
        Row("Trình chiếu: độ rộng ảnh (px)", width);
        var outer = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };
        outer.Controls.Add(grid);
        outer.Controls.Add(new Label { Text = "Đổi mã lớp hoặc tên phòng cần khởi động lại ứng dụng giáo viên.", AutoSize = true, ForeColor = Color.DimGray, Padding = new Padding(0, 8, 0, 8) });
        outer.Controls.Add(Buttons(f, "Lưu"));
        f.Controls.Add(outer);
        if (f.ShowDialog(owner) != DialogResult.OK) return false;
        if (key.Text.Trim().Length < 6)
        {
            MessageBox.Show(owner, "Mã lớp cần ít nhất 6 ký tự.", "Cài đặt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        cfg.ClassKey = key.Text.Trim();
        cfg.Room = room.Text.Trim();
        cfg.BroadcastFps = (int)fps.Value;
        cfg.BroadcastWidth = (int)width.Value;
        ConfigFile.TrySave(TeacherConfig.FileName, cfg);
        return true;
    }
}
