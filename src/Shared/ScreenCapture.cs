using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace LopHoc;

internal static class ScreenCapture
{
    static readonly ImageCodecInfo JpegCodec =
        ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    /// <summary>
    /// Chụp vùng màn hình, thu nhỏ về tối đa maxWidth và nén JPEG.
    /// Trả về null nếu không chụp được (ví dụ đang ở màn hình UAC / màn hình khóa Windows).
    /// </summary>
    public static byte[]? CaptureJpeg(Rectangle area, int maxWidth, long quality, bool drawCursor)
    {
        if (area.Width <= 0 || area.Height <= 0) return null;
        try
        {
            using var full = new Bitmap(area.Width, area.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(full))
            {
                g.CopyFromScreen(area.Location, Point.Empty, area.Size, CopyPixelOperation.SourceCopy);
                if (drawCursor) DrawCursor(g, area.Location);
            }

            if (full.Width <= maxWidth) return Encode(full, quality);

            var h = Math.Max(1, (int)((long)full.Height * maxWidth / full.Width));
            using var small = new Bitmap(maxWidth, h, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(full, 0, 0, maxWidth, h);
            }
            return Encode(small, quality);
        }
        catch (Exception)
        {
            return null;
        }
    }

    static byte[] Encode(Bitmap bmp, long quality)
    {
        using var ms = new MemoryStream();
        using var ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(Encoder.Quality, quality);
        bmp.Save(ms, JpegCodec, ep);
        return ms.ToArray();
    }

    static void DrawCursor(Graphics g, Point origin)
    {
        var ci = new Native.CURSORINFO { cbSize = Marshal.SizeOf<Native.CURSORINFO>() };
        if (!Native.GetCursorInfo(ref ci) || (ci.flags & Native.CURSOR_SHOWING) == 0) return;
        int hx = 0, hy = 0;
        if (Native.GetIconInfo(ci.hCursor, out var ii))
        {
            hx = ii.xHotspot; hy = ii.yHotspot;
            if (ii.hbmMask != IntPtr.Zero) Native.DeleteObject(ii.hbmMask);
            if (ii.hbmColor != IntPtr.Zero) Native.DeleteObject(ii.hbmColor);
        }
        var hdc = g.GetHdc();
        try
        {
            Native.DrawIconEx(hdc, ci.ptScreenPos.X - origin.X - hx, ci.ptScreenPos.Y - origin.Y - hy,
                ci.hCursor, 0, 0, 0, IntPtr.Zero, Native.DI_NORMAL);
        }
        finally { g.ReleaseHdc(hdc); }
    }

    /// <summary>Giải mã JPEG thành Bitmap độc lập (không giữ stream).</summary>
    public static Bitmap? Decode(byte[] jpeg)
    {
        try
        {
            using var ms = new MemoryStream(jpeg);
            using var img = Image.FromStream(ms);
            return new Bitmap(img);
        }
        catch (Exception) { return null; }
    }

    /// <summary>Vẽ ảnh vừa khung, giữ tỉ lệ.</summary>
    public static Rectangle FitRect(Size image, Rectangle box)
    {
        if (image.Width <= 0 || image.Height <= 0) return box;
        var scale = Math.Min((double)box.Width / image.Width, (double)box.Height / image.Height);
        var w = (int)(image.Width * scale);
        var h = (int)(image.Height * scale);
        return new Rectangle(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
    }
}
