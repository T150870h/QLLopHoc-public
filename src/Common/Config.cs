using System.Text.Json;

namespace LopHoc.Common;

/// <summary>Đọc / ghi file cấu hình JSON nằm cạnh file .exe.</summary>
public static class ConfigFile
{
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static string PathFor(string fileName) => System.IO.Path.Combine(AppContext.BaseDirectory, fileName);

    public static T LoadOrCreate<T>(string fileName) where T : new()
    {
        var path = PathFor(fileName);
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Opts) ?? new T();
        }
        catch (Exception) { /* file hỏng: dùng mặc định */ }
        var cfg = new T();
        TrySave(fileName, cfg);
        return cfg;
    }

    public static void TrySave<T>(string fileName, T cfg)
    {
        try { File.WriteAllText(PathFor(fileName), JsonSerializer.Serialize(cfg, Opts)); }
        catch (Exception) { /* thư mục chỉ đọc (Program Files): bỏ qua */ }
    }
}

public sealed class AgentConfig
{
    public const string FileName = "lophoc-agent.json";

    /// <summary>Mã lớp, phải giống hệt trên máy giáo viên.</summary>
    public string ClassKey { get; set; } = "doi-ma-lop-nay";
    /// <summary>Tên phòng. Nếu đặt, agent chỉ kết nối với máy giáo viên có cùng tên phòng.</summary>
    public string Room { get; set; } = "";
    /// <summary>Địa chỉ IP máy giáo viên. Để trống để tự tìm qua mạng LAN.</summary>
    public string TeacherHost { get; set; } = "";
    public int TeacherPort { get; set; } = ProtocolInfo.DefaultTeacherPort;
    public int DiscoveryPort { get; set; } = ProtocolInfo.DefaultDiscoveryPort;
    public int ThumbnailWidth { get; set; } = 360;
    /// <summary>Chu kỳ gửi ảnh thu nhỏ. Màn hình không đổi thì không gửi lại (xem FrameGate), nên 1 giây không tốn thêm băng thông khi lớp đứng yên.</summary>
    public int ThumbnailIntervalMs { get; set; } = 1000;
    /// <summary>Ứng dụng "nhạy cảm": mở lên sẽ báo cho giáo viên (và bị đóng khi đang khóa / tập trung).</summary>
    public List<string> SuspiciousApps { get; set; } = new()
    {
        "taskmgr", "cmd", "powershell", "pwsh", "regedit", "mmc", "procexp", "procexp64", "processhacker", "systeminformer",
    };
    /// <summary>Báo khi học sinh không thao tác quá số giây này (0 = tắt).</summary>
    public int IdleAlertSeconds { get; set; } = 300;
}

public sealed class TeacherConfig
{
    public const string FileName = "lophoc-teacher.json";

    public string ClassKey { get; set; } = "doi-ma-lop-nay";
    public string Room { get; set; } = "";
    public int TeacherPort { get; set; } = ProtocolInfo.DefaultTeacherPort;
    public int DiscoveryPort { get; set; } = ProtocolInfo.DefaultDiscoveryPort;
    public int BroadcastFps { get; set; } = 4;
    public int BroadcastWidth { get; set; } = 1600;
    public int BroadcastJpegQuality { get; set; } = 60;
    public string LastFocusApps { get; set; } = "WINWORD, POWERPNT, EXCEL";
    public bool LastFocusCloseViolators { get; set; }
    public string LastBlockedApps { get; set; } = "";
    public string LastLockText { get; set; } = "Màn hình đã bị giáo viên khóa. Hãy chú ý lên bảng.";
}
