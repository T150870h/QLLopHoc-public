using System.Text.RegularExpressions;

namespace LopHoc.Common;

/// <summary>
/// Danh sách địa chỉ máy giáo viên trong cấu hình máy học sinh: "TeacherHost" nhận một hoặc nhiều địa chỉ (IP hoặc tên máy),
/// ngăn cách bằng dấu phẩy / chấm phẩy / khoảng trắng, ví dụ "192.168.1.103, 100.101.102.103". Agent thử lần lượt.
/// </summary>
public static class TeacherHosts
{
    static readonly Regex Valid = new(@"^[A-Za-z0-9.\-]+$", RegexOptions.Compiled);

    public static List<string> Parse(string? text) =>
        (text ?? "").Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(h => Valid.IsMatch(h))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}

/// <summary>
/// Nhật ký kết nối của máy học sinh (%ProgramData%\LopHoc\State\agent.log): nghe được tín hiệu của phòng nào, thử kết nối tới đâu,
/// thành công hay lỗi vì sao. Không ghi mã lớp. Nhờ đó khi "giáo viên không thấy máy học sinh" biết ngay lý do thay vì đoán.
/// Mỗi nội dung lặp lại chỉ ghi lại sau 60 giây để file không phình lên khi máy giáo viên đang tắt.
/// </summary>
public static class AgentLog
{
    static readonly object Lock = new();
    static readonly Dictionary<string, (string Msg, DateTime At)> Last = new();

    /// <summary>Chỉ dùng cho kiểm thử: ghi ra file khác thay vì ProgramData.</summary>
    public static string? FileOverride { get; set; }

    public static string FilePath => FileOverride ?? Path.Combine(UpdatePaths.StateDir, "agent.log");

    public static void Write(string message) => Append(message);

    /// <summary>Ghi nếu nội dung của <paramref name="topic"/> đổi so với lần trước, hoặc đã quá 60 giây.</summary>
    public static void Throttled(string topic, string message)
    {
        lock (Lock)
        {
            if (Last.TryGetValue(topic, out var prev) && prev.Msg == message && DateTime.UtcNow - prev.At < TimeSpan.FromSeconds(60)) return;
            Last[topic] = (message, DateTime.UtcNow);
        }
        Append(message);
    }

    static void Append(string message)
    {
        try
        {
            lock (Lock)
            {
                var f = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(f)!);
                if (File.Exists(f) && new FileInfo(f).Length > 200 * 1024)
                {
                    var keep = File.ReadAllLines(f).TakeLast(200).ToArray(); // giữ phần cuối thay vì xóa sạch
                    File.WriteAllLines(f, keep);
                }
                File.AppendAllText(f, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
        }
        catch { /* thư mục không ghi được: bỏ qua, không làm hỏng kết nối */ }
    }
}
