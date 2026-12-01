using System.Drawing.Drawing2D;
using LopHoc.Common;

namespace LopHoc.Teacher;

/// <summary>Ô hiển thị một máy học sinh trong lưới.</summary>
sealed class StudentTile : Control
{
    const int BarHeight = 38;
    Bitmap? _thumb;
    bool _selected;

    public string Key { get; }
    public string Machine { get; set; }
    public string User { get; set; } = "";
    public bool Online { get; set; }
    public StatusDto Status { get; set; } = new();
    public DateTime AlertUntil { get; set; }
    public AlertLevel AlertLevel { get; set; }
    public int AlertCount { get; set; }
    /// <summary>Nhãn phòng / phiên bản của máy (ví dụ "P1 · v465633"); tô đỏ khi sai phòng.</summary>
    public string Badge { get; set; } = "";
    public bool BadgeWarn { get; set; }

    public bool Selected
    {
        get => _selected;
        set { _selected = value; Invalidate(); }
    }

    public event EventHandler? SelectionChanged;
    public event EventHandler? OpenRequested;

    public StudentTile(string key, string machine)
    {
        Key = key;
        Machine = machine;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Margin = new Padding(6);
        Cursor = Cursors.Hand;
    }

    public void SetThumbnail(Bitmap bmp)
    {
        var old = _thumb;
        _thumb = bmp;
        old?.Dispose();
        Invalidate();
    }

    /// <summary>Lưu ảnh thu nhỏ hiện có ra file JPEG (dùng khi máy chưa gửi được ảnh đầy đủ). Gọi từ luồng giao diện.</summary>
    public bool SaveThumbnail(string path)
    {
        var t = _thumb;
        if (t == null) return false;
        try { t.Save(path, System.Drawing.Imaging.ImageFormat.Jpeg); return true; }
        catch (Exception) { return false; }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        Selected = !Selected;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left) OpenRequested?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        var r = ClientRectangle;
        var imgArea = new Rectangle(4, 4, r.Width - 8, r.Height - BarHeight - 8);

        using (var bg = new SolidBrush(Color.FromArgb(30, 41, 59))) g.FillRectangle(bg, r);

        if (_thumb != null)
        {
            g.DrawImage(_thumb, ScreenCapture.FitRect(_thumb.Size, imgArea));
            if (!Online)
            {
                using var veil = new SolidBrush(Color.FromArgb(170, 15, 23, 42));
                g.FillRectangle(veil, imgArea);
            }
        }
        if (!Online)
        {
            TextRenderer.DrawText(g, "Mất kết nối", Font, imgArea, Color.FromArgb(203, 213, 225),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        // Huy hiệu trạng thái
        var badges = new List<(string Text, Color Color)>();
        if (Online && Status.Locked) badges.Add(("KHÓA", Color.FromArgb(220, 38, 38)));
        if (Online && Status.FocusActive) badges.Add(("TẬP TRUNG", Color.FromArgb(37, 99, 235)));
        if (Online && Status.Broadcasting) badges.Add(("TRÌNH CHIẾU", Color.FromArgb(124, 58, 237)));
        if (AlertCount > 0) badges.Add(($"⚠ {AlertCount}", Color.FromArgb(217, 119, 6)));
        var x = 8;
        using (var bf = new Font(Font.FontFamily, 7.5f, FontStyle.Bold))
        {
            foreach (var (text, color) in badges)
            {
                var size = TextRenderer.MeasureText(text, bf);
                var br = new Rectangle(x, 8, size.Width + 4, size.Height + 2);
                using (var b = new SolidBrush(color)) g.FillRectangle(b, br);
                TextRenderer.DrawText(g, text, bf, br, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                x += br.Width + 4;
            }
        }

        // Nhãn phòng · phiên bản ở góc trên phải (đỏ nếu máy thuộc phòng khác)
        if (Badge.Length > 0)
        {
            using var rf = new Font(Font.FontFamily, 7.5f, FontStyle.Bold);
            var rs = TextRenderer.MeasureText(Badge, rf);
            var rr = new Rectangle(imgArea.Right - rs.Width - 8, imgArea.Top + 4, rs.Width + 4, rs.Height + 2);
            using (var rb = new SolidBrush(BadgeWarn ? Color.FromArgb(220, 38, 38) : Color.FromArgb(71, 85, 105))) g.FillRectangle(rb, rr);
            TextRenderer.DrawText(g, Badge, rf, rr, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        // Thanh tên máy
        var bar = new Rectangle(0, r.Height - BarHeight, r.Width, BarHeight);
        using (var bb = new SolidBrush(Online ? Color.FromArgb(15, 23, 42) : Color.FromArgb(51, 65, 85))) g.FillRectangle(bb, bar);
        using (var nf = new Font(Font, FontStyle.Bold))
            TextRenderer.DrawText(g, Machine, nf, new Rectangle(bar.X + 6, bar.Y + 2, bar.Width - 12, 18), Color.White,
                TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        var sub = Online ? $"{User} · {Status.ForegroundApp}" : User;
        using (var sf = new Font(Font.FontFamily, 8f))
            TextRenderer.DrawText(g, sub, sf, new Rectangle(bar.X + 6, bar.Y + 19, bar.Width - 12, 16), Color.FromArgb(148, 163, 184),
                TextFormatFlags.Left | TextFormatFlags.EndEllipsis);

        // Viền: cảnh báo (nhấp nháy) > được chọn
        var alerting = DateTime.Now < AlertUntil && DateTime.Now.Millisecond < 600;
        if (alerting)
        {
            var c = AlertLevel == AlertLevel.Danger ? Color.FromArgb(239, 68, 68) : Color.FromArgb(245, 158, 11);
            using var p = new Pen(c, 5);
            g.DrawRectangle(p, 2, 2, r.Width - 5, r.Height - 5);
        }
        else if (Selected)
        {
            using var p = new Pen(Color.FromArgb(56, 189, 248), 4);
            g.DrawRectangle(p, 2, 2, r.Width - 5, r.Height - 5);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _thumb?.Dispose();
        base.Dispose(disposing);
    }
}
