using System.Drawing.Drawing2D;
using System.Media;

namespace LopHoc.Agent;

/// <summary>Cửa sổ toàn màn hình, luôn nằm trên cùng, học sinh không đóng được.</summary>
abstract class FullscreenForm : Form
{
    bool _allowClose;
    readonly System.Windows.Forms.Timer _keepOnTop = new() { Interval = 400 };

    protected FullscreenForm(Screen screen)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = screen.Bounds;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Color.FromArgb(17, 24, 39);
        DoubleBuffered = true;
        KeyPreview = true;
        _keepOnTop.Tick += (_, _) =>
        {
            if (_allowClose) return;
            TopMost = true;
            if (ActiveForm is not FullscreenForm) Activate();
        };
        _keepOnTop.Start();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_TOOLWINDOW; // không hiện trong Alt+Tab
            return cp;
        }
    }

    public void ForceClose()
    {
        _allowClose = true;
        _keepOnTop.Stop();
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowClose) e.Cancel = true;
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _keepOnTop.Dispose();
        base.Dispose(disposing);
    }
}

sealed class LockForm : FullscreenForm
{
    string _text;

    public LockForm(Screen screen, string text) : base(screen)
    {
        _text = text;
        Cursor = Cursors.No;
    }

    public void SetText(string text) { _text = text; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        var r = ClientRectangle;
        using var big = new Font("Segoe UI", 64, FontStyle.Regular);
        using var title = new Font("Segoe UI Semibold", 30);
        using var body = new Font("Segoe UI", 18);
        using var dim = new SolidBrush(Color.FromArgb(148, 163, 184));
        var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        var cy = r.Height / 2;
        g.DrawString("🔒", big, Brushes.White, new Rectangle(0, cy - 220, r.Width, 140), center);
        g.DrawString("Màn hình đang bị khóa", title, Brushes.White, new Rectangle(0, cy - 70, r.Width, 70), center);
        g.DrawString(_text, body, dim, new Rectangle(r.Width / 6, cy + 10, r.Width * 2 / 3, 160), center);
    }
}

/// <summary>Màn hình nhận hình trình chiếu từ giáo viên.</summary>
sealed class BroadcastForm : Form
{
    readonly Func<Bitmap?> _frame;
    readonly bool _fullscreen;
    bool _allowClose;
    readonly System.Windows.Forms.Timer? _keepOnTop;

    public BroadcastForm(Screen screen, bool fullscreen, string title, Func<Bitmap?> frame)
    {
        _frame = frame;
        _fullscreen = fullscreen;
        DoubleBuffered = true;
        BackColor = Color.Black;
        Text = title;
        if (fullscreen)
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = screen.Bounds;
            TopMost = true;
            ShowInTaskbar = false;
            _keepOnTop = new System.Windows.Forms.Timer { Interval = 400 };
            _keepOnTop.Tick += (_, _) => { if (!_allowClose) { TopMost = true; if (ActiveForm == null) Activate(); } };
            _keepOnTop.Start();
        }
        else
        {
            StartPosition = FormStartPosition.CenterScreen;
            var wa = screen.WorkingArea;
            Size = new Size(wa.Width * 3 / 4, wa.Height * 3 / 4);
            ShowInTaskbar = true;
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            if (_fullscreen) cp.ExStyle |= Native.WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    public void ForceClose()
    {
        _allowClose = true;
        _keepOnTop?.Stop();
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            if (!_fullscreen) WindowState = FormWindowState.Minimized;
        }
        base.OnFormClosing(e);
    }

    // Con trỏ của giáo viên (chuẩn hóa 0..1 theo ảnh), được gửi riêng khỏi khung hình.
    bool _cursorVisible;
    float _cursorX, _cursorY;
    Rectangle _cursorDirty = Rectangle.Empty;

    Point CursorPoint()
    {
        var bmp = _frame();
        var area = bmp == null ? ClientRectangle : ScreenCapture.FitRect(bmp.Size, ClientRectangle);
        return new Point(area.X + (int)(_cursorX * area.Width), area.Y + (int)(_cursorY * area.Height));
    }

    /// <summary>Cập nhật vị trí con trỏ giáo viên; chỉ vẽ lại vùng quanh con trỏ cũ và mới.</summary>
    public void SetCursor(bool visible, float x, float y)
    {
        var old = _cursorDirty;
        _cursorVisible = visible;
        _cursorX = Math.Clamp(x, 0f, 1f);
        _cursorY = Math.Clamp(y, 0f, 1f);
        var p = CursorPoint();
        _cursorDirty = new Rectangle(p.X - 2, p.Y - 2, 48, 48);
        if (!old.IsEmpty) Invalidate(old);
        Invalidate(_cursorDirty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var bmp = _frame();
        if (bmp == null)
        {
            using var f = new Font("Segoe UI", 20);
            TextRenderer.DrawText(e.Graphics, "Đang chờ hình ảnh từ giáo viên...", f, ClientRectangle, Color.Gray,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        e.Graphics.InterpolationMode = InterpolationMode.Bilinear;
        e.Graphics.DrawImage(bmp, ScreenCapture.FitRect(bmp.Size, ClientRectangle));
        if (_cursorVisible)
        {
            var p = CursorPoint();
            Cursors.Arrow.Draw(e.Graphics, new Rectangle(p, Cursors.Arrow.Size));
        }
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _keepOnTop?.Dispose();
        base.Dispose(disposing);
    }
}

sealed class MessageForm : Form
{
    public MessageForm(string from, string text)
    {
        Text = "Tin nhắn từ " + from;
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ClientSize = new Size(520, 260);
        Font = new Font("Segoe UI", 11);
        var box = new TextBox
        {
            Multiline = true, ReadOnly = true, Text = text, BorderStyle = BorderStyle.None,
            BackColor = SystemColors.Control, ScrollBars = ScrollBars.Vertical,
            Location = new Point(20, 20), Size = new Size(480, 170), TabStop = false,
            Font = new Font("Segoe UI", 13),
        };
        var ok = new Button { Text = "Đã đọc", DialogResult = DialogResult.OK, Size = new Size(120, 36), Location = new Point(380, 205) };
        ok.Click += (_, _) => Close();
        Controls.Add(box);
        Controls.Add(ok);
        AcceptButton = ok;
        Shown += (_, _) => { SystemSounds.Asterisk.Play(); Activate(); ok.Focus(); };
    }
}

sealed class PasswordForm : Form
{
    readonly TextBox _pw = new() { UseSystemPasswordChar = true, Width = 300 };
    public string Password => _pw.Text;

    public PasswordForm(string prompt)
    {
        Text = "LopHoc";
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Hủy", DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.AddRange(new Control[] { ok, cancel });
        layout.Controls.Add(new Label { Text = prompt, AutoSize = true, MaximumSize = new Size(300, 0) });
        layout.Controls.Add(_pw);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;
    }
}
