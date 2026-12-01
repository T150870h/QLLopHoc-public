namespace LopHoc.Common;

/// <summary>
/// Ghi lỗi không bắt được vào %LOCALAPPDATA%\LopHoc\logs\crash-&lt;app&gt;.log để biết vì sao chương trình đóng đột ngột
/// (trên máy học sinh khó thấy hộp thoại lỗi). Không bao giờ ném lỗi.
/// </summary>
public static class CrashLog
{
    public static void Write(string app, Exception? ex, string source)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LopHoc", "logs");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"crash-{app}.log");
            if (File.Exists(file) && new FileInfo(file).Length > 256 * 1024) File.Delete(file);
            File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{source}] v{BuildInfo.Version}\n{ex}\n\n");
        }
        catch { /* không làm gì thêm */ }
    }
}
