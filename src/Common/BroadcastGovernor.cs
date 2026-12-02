namespace LopHoc.Common;

/// <summary>
/// Tự hạ chất lượng trình chiếu khi băng thông gửi của máy giáo viên không đủ cho cả lớp, và nâng lại khi đường truyền rảnh.
/// "Nghẽn" = phần lớn máy học sinh vẫn chưa gửi xong khung trước khi có khung mới (khung đang chờ bị bỏ để nhường khung mới).
/// Một vài máy mạng yếu không làm cả lớp bị hạ chất lượng (cần từ <see cref="CongestedRatio"/> số máy trở lên).
/// Không an toàn đa luồng: chỉ gọi từ luồng chụp màn hình.
/// </summary>
public sealed class BroadcastGovernor
{
    /// <summary>Tỉ lệ máy còn tồn khung từ mức này trở lên thì coi là nghẽn.</summary>
    public const double CongestedRatio = 0.5;
    /// <summary>Tỉ lệ máy còn tồn khung từ mức này trở xuống thì coi là rảnh.</summary>
    public const double ClearRatio = 0.1;
    public const int MaxLevel = 3;
    public static readonly TimeSpan DownAfter = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan UpAfter = TimeSpan.FromSeconds(20);

    // Hệ số chiều rộng và mức trừ chất lượng JPEG cho từng bậc (bậc 0 = đúng cấu hình).
    static readonly double[] WidthScale = { 1.0, 0.85, 0.7, 0.55 };
    static readonly int[] QualityDrop = { 0, 6, 12, 18 };

    public const int MinWidth = 640;
    public const int MinQuality = 25;

    DateTime? _congestedSince;
    DateTime? _clearSince;

    public int Level { get; private set; }

    /// <summary>
    /// Cập nhật theo tình trạng hiện tại. <paramref name="backlogged"/> = số máy chưa gửi xong khung trước,
    /// <paramref name="total"/> = tổng số máy đang kết nối. Trả về bậc hiện tại.
    /// </summary>
    public int Update(int backlogged, int total, DateTime nowUtc)
    {
        if (total <= 0) { _congestedSince = _clearSince = null; return Level; }
        var ratio = (double)backlogged / total;

        if (ratio >= CongestedRatio)
        {
            _clearSince = null;
            _congestedSince ??= nowUtc;
            if (Level < MaxLevel && nowUtc - _congestedSince >= DownAfter)
            {
                Level++;
                _congestedSince = nowUtc; // bậc kế tiếp phải nghẽn thêm 2 giây nữa mới hạ tiếp
            }
        }
        else if (ratio <= ClearRatio)
        {
            _congestedSince = null;
            _clearSince ??= nowUtc;
            if (Level > 0 && nowUtc - _clearSince >= UpAfter)
            {
                Level--;
                _clearSince = nowUtc;
            }
        }
        else
        {
            // Vùng giữa: giữ nguyên bậc, không tính giờ.
            _congestedSince = null;
            _clearSince = null;
        }
        return Level;
    }

    public void Reset()
    {
        Level = 0;
        _congestedSince = _clearSince = null;
    }

    public (int Width, int Quality) Apply(int baseWidth, int baseQuality)
    {
        var width = Math.Max(Math.Min(baseWidth, MinWidth), (int)(baseWidth * WidthScale[Level]));
        var quality = Math.Max(Math.Min(baseQuality, MinQuality), baseQuality - QualityDrop[Level]);
        return (width, quality);
    }
}
