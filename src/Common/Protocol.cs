using System.Text.Json;

namespace LopHoc.Common;

/// <summary>Loại thông điệp trao đổi giữa máy giáo viên và agent học sinh.</summary>
public enum MsgType : byte
{
    // Agent -> Giáo viên
    Status = 1,
    Thumbnail = 2,
    FullFrame = 3,
    Alert = 4,
    Pong = 5,
    /// <summary>Ảnh màn hình đầy đủ (JPEG) trả lời <see cref="SnapshotRequest"/>.</summary>
    SnapshotImage = 6,
    /// <summary>Kết quả nhận một file giáo viên gửi (<see cref="FileResultDto"/>).</summary>
    FileResult = 7,

    // Giáo viên -> Agent
    Lock = 20,
    Unlock = 21,
    Message = 22,
    BroadcastStart = 23,
    BroadcastFrame = 24,
    BroadcastStop = 25,
    FocusStart = 26,
    FocusStop = 27,
    SetBlockedApps = 28,
    Power = 29,
    FullView = 30,
    Ping = 31,
    /// <summary>Vị trí con trỏ chuột của giáo viên khi trình chiếu (gói nhỏ, xem <see cref="CursorPacket"/>).</summary>
    BroadcastCursor = 32,
    /// <summary>Yêu cầu chụp một ảnh màn hình đầy đủ gửi về (chụp ảnh cả lớp).</summary>
    SnapshotRequest = 33,
    /// <summary>Bắt đầu gửi một file tới học sinh (<see cref="FileStartDto"/>), tiếp theo là các FileChunk rồi FileEnd.</summary>
    FileStart = 34,
    /// <summary>Một đoạn dữ liệu file, xem <see cref="FileChunkPacket"/>.</summary>
    FileChunk = 35,
    /// <summary>Hết file (<see cref="FileEndDto"/>): học sinh kiểm tra SHA-256 rồi báo kết quả.</summary>
    FileEnd = 36,
}

public sealed class FileStartDto
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public long Size { get; set; }
    /// <summary>SHA-256 của toàn bộ file, chữ hex.</summary>
    public string Sha256 { get; set; } = "";
    /// <summary>Rỗng: file thường lưu ra màn hình nền. "agent-update": bản cập nhật agent, đi kèm <see cref="Update"/>.</summary>
    public string Kind { get; set; } = "";
    public UpdateManifest? Update { get; set; }
}

public static class FileKinds
{
    /// <summary>Bản cập nhật cho chính agent (có chữ ký), không lưu ra màn hình nền.</summary>
    public const string AgentUpdate = "agent-update";
}

public sealed class FileEndDto { public int Id { get; set; } }

public sealed class FileResultDto
{
    public int Id { get; set; }
    public bool Ok { get; set; }
    /// <summary>Ok: tên file đã lưu. Lỗi: lý do ngắn gọn.</summary>
    public string Message { get; set; } = "";
}

/// <summary>Khuôn dạng một đoạn file: [id int32 LE][offset int64 LE][dữ liệu...].</summary>
public static class FileChunkPacket
{
    public const int HeaderSize = 12;
    public const int ChunkSize = 128 * 1024;

    public static void WriteHeader(Span<byte> dest, int id, long offset)
    {
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(dest, id);
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(dest[4..], offset);
    }

    public static bool TryRead(byte[] payload, out int id, out long offset, out ReadOnlyMemory<byte> data)
    {
        id = 0; offset = 0; data = default;
        if (payload.Length < HeaderSize) return false;
        id = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(payload);
        offset = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(payload.AsSpan(4));
        data = payload.AsMemory(HeaderSize);
        return offset >= 0;
    }
}

/// <summary>
/// Vị trí con trỏ của giáo viên, chuẩn hóa 0..1 theo màn hình đang chiếu.
/// Gửi riêng khỏi khung hình: trước đây con trỏ được vẽ vào ảnh nên mỗi lần giáo viên rê chuột là cả khung ~100 KB
/// bị gửi lại tới từng máy; giờ chỉ gửi gói 9 byte này và học sinh tự vẽ con trỏ.
/// Khuôn dạng: [cờ(1): bit0 = đang hiện][x float32 LE][y float32 LE].
/// </summary>
public static class CursorPacket
{
    public const int Size = 9;

    public static byte[] Encode(bool visible, float x, float y)
    {
        var b = new byte[Size];
        b[0] = (byte)(visible ? 1 : 0);
        System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(1), x);
        System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(5), y);
        return b;
    }

    public static bool TryDecode(byte[] data, out bool visible, out float x, out float y)
    {
        visible = false; x = y = 0;
        if (data.Length < Size) return false;
        visible = (data[0] & 1) != 0;
        x = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(1));
        y = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(5));
        // Gói hỏng / từ bản lạ: bỏ qua thay vì vẽ con trỏ ở vị trí vô lý.
        return float.IsFinite(x) && float.IsFinite(y);
    }
}

public static class ProtocolInfo
{
    public const string Magic = "LOPHOC1";
    public const int DefaultTeacherPort = 47800;
    public const int DefaultDiscoveryPort = 47801;
    public const string AgentVersion = "0.1.0";
}

public sealed class AgentInfo
{
    public string Machine { get; set; } = "";
    public string User { get; set; } = "";
    public string Os { get; set; } = "";
    /// <summary>Tên phòng trong cấu hình của máy học sinh (rỗng với bản cũ chưa báo).</summary>
    public string Room { get; set; } = "";
    public string Version { get; set; } = BuildInfo.Version;
    /// <summary>Số build (xem <see cref="BuildInfo"/>); 0 với bản cũ chưa có.</summary>
    public long Number { get; set; } = BuildInfo.Number;
    /// <summary>
    /// Khả năng đặc biệt của agent, ví dụ <see cref="AgentCaps.SignedUpdate"/>. Mặc định RỖNG: agent cũ không gửi trường này
    /// nên không được coi là nhận được cập nhật.
    /// </summary>
    public List<string> Caps { get; set; } = new();
}

public sealed class StatusDto
{
    public bool Locked { get; set; }
    public bool Broadcasting { get; set; }
    public bool FocusActive { get; set; }
    public string ForegroundApp { get; set; } = "";
    public string ForegroundTitle { get; set; } = "";
    public DateTime IdleSince { get; set; }
}

public enum AlertLevel { Info = 0, Warning = 1, Danger = 2 }

public sealed class AlertDto
{
    public AlertLevel Level { get; set; } = AlertLevel.Warning;
    /// <summary>Mã ngắn để lọc, ví dụ "focus-violation", "blocked-app", "usb".</summary>
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime Time { get; set; } = DateTime.Now;
}

public sealed class LockDto { public string Text { get; set; } = "Màn hình đã bị giáo viên khóa. Hãy chú ý lên bảng."; }

public sealed class MessageDto
{
    public string From { get; set; } = "Giáo viên";
    public string Text { get; set; } = "";
}

public sealed class BroadcastStartDto
{
    /// <summary>true: toàn màn hình, học sinh không thoát được. false: hiển thị trong cửa sổ.</summary>
    public bool Fullscreen { get; set; } = true;
    public string Title { get; set; } = "Giáo viên đang trình chiếu";
}

public sealed class FocusDto
{
    /// <summary>Tên tiến trình được phép (không cần ".exe"), ví dụ "WINWORD", "POWERPNT", "chrome".</summary>
    public List<string> AllowedApps { get; set; } = new();
    /// <summary>true: đóng hẳn ứng dụng vi phạm. false: chỉ thu nhỏ và đưa ứng dụng bài học lên trước.</summary>
    public bool CloseViolators { get; set; }
    public string Note { get; set; } = "Đang trong giờ làm bài. Chỉ được dùng ứng dụng giáo viên cho phép.";
}

public sealed class BlockAppsDto { public List<string> Apps { get; set; } = new(); }

public enum PowerAction { Shutdown, Restart, Logoff }

public sealed class PowerDto { public PowerAction Action { get; set; } }

public sealed class FullViewDto { public bool On { get; set; } }

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    public static byte[] Bytes<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);

    public static T Parse<T>(byte[] data) where T : new()
        => data.Length == 0 ? new T() : (JsonSerializer.Deserialize<T>(data, Options) ?? new T());

    public static string NormalizeApp(string name)
    {
        name = name.Trim().Trim('"');
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return Path.GetFileName(name).ToLowerInvariant();
    }

    public static List<string> ParseAppList(string text) =>
        text.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeApp).Where(s => s.Length > 0).Distinct().ToList();
}
