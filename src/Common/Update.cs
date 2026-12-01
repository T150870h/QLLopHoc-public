using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LopHoc.Common;

/// <summary>Phiên bản của chương trình đang chạy. build.ps1 đóng dấu 0.1.<số phút kể từ 2026-01-01>; bản dev / test là 0.1.0 (Number = 0).</summary>
public static class BuildInfo
{
    public static string Version { get; }
    /// <summary>Số build tăng dần theo thời gian (số phút kể từ 2026-01-01; phải nhỏ hơn 2^31 vì là thành phần của số phiên bản). Bản mới hơn có số lớn hơn.</summary>
    public static long Number { get; }

    static BuildInfo()
    {
        var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.1.0";
        var plus = info.IndexOf('+');
        if (plus >= 0) info = info[..plus];
        Version = info;
        Number = ParseNumber(info);
    }

    /// <summary>"0.1.2611201530" -> 2611201530. Không đúng dạng -> 0.</summary>
    public static long ParseNumber(string version)
    {
        var last = version.Split('.').LastOrDefault() ?? "";
        return long.TryParse(last, out var n) && n > 0 ? n : 0;
    }
}

/// <summary>Khả năng agent báo cho giáo viên biết trong lúc bắt tay.</summary>
public static class AgentCaps
{
    /// <summary>Nhận được bản cập nhật có chữ ký do giáo viên đẩy xuống.</summary>
    public const string SignedUpdate = "update1";
}

/// <summary>Mô tả một bản cập nhật (file update\agent.json / update\teacher.json), có chữ ký của người build.</summary>
public sealed class UpdateManifest
{
    /// <summary>"agent" hoặc "teacher": bản của máy này không dùng được cho máy kia.</summary>
    public string Role { get; set; } = "";
    public string Version { get; set; } = "";
    public long Number { get; set; }
    public long Size { get; set; }
    /// <summary>SHA-256 của file, chữ hex.</summary>
    public string Sha256 { get; set; } = "";
    /// <summary>Chữ ký ECDSA P-256 (base64) của (SHA-256 + số build + vai trò).</summary>
    public string Signature { get; set; } = "";
}

/// <summary>
/// Ký và kiểm tra bản cập nhật bằng ECDSA P-256. Khóa riêng chỉ nằm ở máy build (keys\update-private.key, không đưa lên Git);
/// khóa công khai được nhúng vào chương trình (UpdatePublicKey.Spki). Học sinh có đọc được mã lớp cũng không làm giả được bản cập nhật.
/// </summary>
public static class UpdateSigner
{
    public const string RoleAgent = "agent";
    public const string RoleTeacher = "teacher";

    static byte[] Payload(byte[] sha256, long number, string role) =>
        sha256.Concat(Encoding.UTF8.GetBytes($"|{number}|{role}")).ToArray();

    public static byte[] HashFile(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return SHA256.HashData(fs);
    }

    public static string Sign(ECDsa privateKey, byte[] sha256, long number, string role) =>
        Convert.ToBase64String(privateKey.SignData(Payload(sha256, number, role), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

    public static bool Verify(string publicKeySpkiBase64, byte[] sha256, long number, string role, string signatureBase64)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeySpkiBase64), out _);
            return key.VerifyData(Payload(sha256, number, role), Convert.FromBase64String(signatureBase64),
                HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception) { return false; } // khóa / chữ ký hỏng hoặc sai khuôn dạng
    }

    public static UpdateManifest CreateManifest(ECDsa privateKey, string filePath, string role, string version)
    {
        var hash = HashFile(filePath);
        var number = BuildInfo.ParseNumber(version);
        return new UpdateManifest
        {
            Role = role, Version = version, Number = number, Size = new FileInfo(filePath).Length,
            Sha256 = Convert.ToHexString(hash), Signature = Sign(privateKey, hash, number, role),
        };
    }
}

public static class UpdatePackage
{
    static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static string ToJson(UpdateManifest m) => JsonSerializer.Serialize(m, JsonOpts);

    public static UpdateManifest? ReadManifest(string jsonPath)
    {
        try { return JsonSerializer.Deserialize<UpdateManifest>(File.ReadAllText(jsonPath), JsonOpts); }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// Kiểm tra một cặp (file, manifest): đúng vai trò, kích thước, SHA-256, chữ ký, và số build phải LỚN HƠN số hiện tại
    /// (không cho "cập nhật" về bản cũ hơn) và không nằm trong danh sách bản bị gỡ ra vì lỗi.
    /// </summary>
    public static (bool Ok, string Reason) Verify(string filePath, UpdateManifest? manifest, string expectedRole,
        long currentNumber, string publicKeySpki, IReadOnlyCollection<long>? badNumbers = null)
    {
        if (manifest is null) return (false, "manifest hỏng");
        if (manifest.Role != expectedRole) return (false, "sai vai trò");
        if (manifest.Number <= currentNumber) return (false, "không mới hơn bản hiện tại");
        if (badNumbers != null && badNumbers.Contains(manifest.Number)) return (false, "bản này từng lỗi");
        if (!File.Exists(filePath)) return (false, "thiếu file");
        if (new FileInfo(filePath).Length != manifest.Size) return (false, "sai kích thước");
        byte[] actual;
        try { actual = UpdateSigner.HashFile(filePath); } catch (Exception) { return (false, "không đọc được file"); }
        if (!Convert.ToHexString(actual).Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase)) return (false, "sai mã SHA-256");
        if (!UpdateSigner.Verify(publicKeySpki, actual, manifest.Number, manifest.Role, manifest.Signature)) return (false, "chữ ký không hợp lệ");
        return (true, "");
    }

    /// <summary>Máy học sinh có cần nhận bản này không: có khả năng nhận cập nhật và đang chạy bản cũ hơn.</summary>
    public static bool AgentNeedsUpdate(AgentInfo info, long availableNumber) =>
        info.Caps.Contains(AgentCaps.SignedUpdate) && info.Number < availableNumber;
}

/// <summary>Đường dẫn và trạng thái dùng chung giữa agent (chạy bằng quyền học sinh) và tác vụ cập nhật (chạy bằng quyền hệ thống).</summary>
public static class UpdatePaths
{
    public static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LopHoc");
    /// <summary>Nơi agent đặt bản cập nhật đã nhận (agent.new + agent.json). Học sinh ghi được, nhưng bản giả sẽ bị loại vì sai chữ ký.</summary>
    public static string StageDir => Path.Combine(DataDir, "Update");
    /// <summary>Agent ghi healthy.json sau khi chạy ổn định; tác vụ cập nhật dựa vào đó để quyết định có quay về bản cũ không.</summary>
    public static string StateDir => Path.Combine(DataDir, "State");
}

public static class UpdateState
{
    /// <summary>Danh sách số build bị gỡ ra vì lỗi (file bad.json: { "Numbers": [ ... ] }). File thiếu / hỏng -> rỗng.</summary>
    public static List<long> ReadBadNumbers(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var numbers = doc.RootElement.GetProperty("Numbers");
            // Windows PowerShell 5.1 ghi mảng một phần tử thành số đơn ({"Numbers":123}); chấp nhận cả hai dạng.
            if (numbers.ValueKind == JsonValueKind.Number) return new List<long> { numbers.GetInt64() };
            return numbers.EnumerateArray().Select(e => e.GetInt64()).ToList();
        }
        catch (Exception) { return new List<long>(); }
    }

    public static void WriteHealthy(string stateDir)
    {
        try
        {
            Directory.CreateDirectory(stateDir);
            File.WriteAllText(Path.Combine(stateDir, "healthy.json"),
                JsonSerializer.Serialize(new { Number = BuildInfo.Number, Time = DateTime.UtcNow.ToString("o") }));
        }
        catch (Exception) { /* thư mục không ghi được: bộ cài cũ, không có tác vụ cập nhật nên không cần */ }
    }
}

/// <summary>Thay file chương trình bằng bản mới mà không cần chương trình dừng hẳn: Windows cho đổi tên file đang chạy.</summary>
public static class SelfUpdater
{
    /// <summary>
    /// Đổi <paramref name="exePath"/> thành "&lt;exe&gt;.old" rồi chép <paramref name="newExe"/> vào chỗ cũ.
    /// Nếu chép lỗi thì trả bản cũ về đúng chỗ. Trả về true nếu đã thay thành công.
    /// </summary>
    public static bool ReplaceExe(string exePath, string newExe)
    {
        var old = exePath + ".old";
        try
        {
            if (File.Exists(old)) File.Delete(old);
            File.Move(exePath, old);
        }
        catch (Exception) { return false; }

        try
        {
            File.Copy(newExe, exePath, overwrite: false);
            return true;
        }
        catch (Exception)
        {
            try { if (File.Exists(exePath)) File.Delete(exePath); File.Move(old, exePath); } catch { /* hết cách; bản .old vẫn còn để khôi phục tay */ }
            return false;
        }
    }
}

/// <summary>Đối chiếu phòng và phiên bản của máy học sinh với máy giáo viên, để giáo viên thấy ngay máy nào sai phòng / chạy bản cũ.</summary>
public static class RoomPolicy
{
    /// <summary>Sai phòng: cả hai bên đều có tên phòng và khác nhau (không phân biệt hoa thường). Chưa biết tên phòng thì chưa kết luận.</summary>
    public static bool IsMismatch(string teacherRoom, string agentRoom) =>
        teacherRoom.Length > 0 && agentRoom.Length > 0 && !string.Equals(teacherRoom, agentRoom, StringComparison.OrdinalIgnoreCase);

    /// <summary>Nhãn ngắn hiện trên ô máy, ví dụ "P1 · v465633"; bản cũ chưa báo phòng / phiên bản thì "? · bản cũ".</summary>
    public static string Badge(AgentInfo info) =>
        $"{(info.Room.Length > 0 ? info.Room : "?")} · {(info.Number > 0 ? "v" + info.Number : "bản cũ")}";

    /// <summary>Cần chú ý (tô đỏ): sai phòng. Bản cũ chỉ hiện nhãn, không tô đỏ.</summary>
    public static bool NeedsAttention(string teacherRoom, AgentInfo info) => IsMismatch(teacherRoom, info.Room);

    public static string Details(AgentInfo info) =>
        $"Phòng: {(info.Room.Length > 0 ? info.Room : "(chưa báo – bản cũ)")}\nPhiên bản: {info.Version}{(info.Number > 0 ? "" : " (bản cũ)")}\nMáy: {info.Machine} – {info.User}\nHệ điều hành: {info.Os}";
}
