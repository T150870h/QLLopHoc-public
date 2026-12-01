using System.Drawing.Drawing2D;

namespace LopHoc.Teacher;

/// <summary>Xem lớn màn hình một học sinh.</summary>
sealed class ViewerForm : Form
{
    readonly PictureCanvas _canvas = new() { Dock = DockStyle.Fill };
    public string Key { get; }

    public ViewerForm(string key, string machine, IEnumerable<ToolStripItem> actions)
    {
        Key = key;
        Text = $"Màn hình {machine}";
        Size = new Size(1100, 700);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f);
        var bar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 2, 6, 2) };
        bar.Items.AddRange(actions.ToArray());
        Controls.Add(_canvas);
        Controls.Add(bar);
    }

    public void SetFrame(Bitmap bmp) => _canvas.SetImage(bmp);

    sealed class PictureCanvas : Control
    {
        Bitmap? _img;

        public PictureCanvas()
        {
            DoubleBuffered = true;
            BackColor = Color.Black;
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        public void SetImage(Bitmap bmp)
        {
            var old = _img;
            _img = bmp;
            old?.Dispose();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_img == null)
            {
                TextRenderer.DrawText(e.Graphics, "Đang chờ hình ảnh...", Font, ClientRectangle, Color.Gray,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
            e.Graphics.DrawImage(_img, ScreenCapture.FitRect(_img.Size, ClientRectangle));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _img?.Dispose();
            base.Dispose(disposing);
        }
    }
}
