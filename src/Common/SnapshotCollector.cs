namespace LopHoc.Common;

/// <summary>
/// Gom ảnh chụp màn hình cả lớp vào một thư mục: mỗi máy một file JPEG, tên theo tên máy.
/// Chạy được từ luồng nền (mỗi máy gửi ảnh về trên luồng riêng của nó).
/// Máy nào không gửi ảnh về (ví dụ chưa cập nhật phần mềm) sẽ được thay bằng ảnh thu nhỏ gần nhất ở lưới.
/// </summary>
public sealed class SnapshotCollector
{
    static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    readonly object _lock = new();
    readonly Dictionary<string, string> _baseNames = new(); // key máy -> tên file (không đuôi)
    readonly HashSet<string> _pending = new();

    public string Folder { get; }
    /// <summary>Số ảnh đầy đủ đã lưu.</summary>
    public int Received { get; private set; }
    public int Expected => _baseNames.Count;

    public SnapshotCollector(string folder, IEnumerable<(string Key, string Machine)> expected)
    {
        Folder = folder;
        Directory.CreateDirectory(folder);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, machine) in expected)
        {
            var name = SafeFileName(machine);
            var unique = name;
            for (int i = 2; !used.Add(unique); i++) unique = $"{name} ({i})"; // hai máy trùng tên không ghi đè nhau
            _baseNames[key] = unique;
            _pending.Add(key);
        }
    }

    /// <summary>Tên file an toàn trên Windows từ tên máy.</summary>
    public static string SafeFileName(string machine)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = (machine ?? "").Trim().Select(c => Array.IndexOf(invalid, c) >= 0 || char.IsControl(c) ? '_' : c).ToArray();
        var s = new string(chars).Trim().TrimEnd('.', ' ');
        if (s.Length == 0) s = "may";
        if (s.Length > 80) s = s[..80].TrimEnd('.', ' ');
        if (ReservedNames.Contains(s)) s = "_" + s;
        return s;
    }

    /// <summary>Lưu ảnh của một máy. Trả về false nếu máy này không nằm trong đợt chụp, đã có ảnh, hoặc không ghi được file.</summary>
    public bool Accept(string key, byte[] jpeg)
    {
        lock (_lock)
        {
            if (!_pending.Contains(key) || jpeg.Length == 0) return false;
            try
            {
                File.WriteAllBytes(Path.Combine(Folder, _baseNames[key] + ".jpg"), jpeg);
            }
            catch (Exception) { return false; } // ổ đĩa đầy / bị khóa: máy này sẽ dùng ảnh thu nhỏ thay thế
            _pending.Remove(key);
            Received++;
            return true;
        }
    }

    /// <summary>Các máy chưa gửi ảnh về, kèm đường dẫn file để lưu ảnh thu nhỏ thay thế.</summary>
    public List<(string Key, string FallbackPath)> Missing()
    {
        lock (_lock)
            return _pending.Select(k => (k, Path.Combine(Folder, _baseNames[k] + " (anh nho).jpg"))).ToList();
    }
}
