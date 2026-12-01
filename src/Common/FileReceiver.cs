using System.Security.Cryptography;

namespace LopHoc.Common;

/// <summary>
/// Nhận file giáo viên gửi, ở máy học sinh. Ghi tạm vào file .part, kiểm tra kích thước và SHA-256 rồi mới đổi tên thành file thật,
/// nên học sinh không bao giờ thấy file hỏng / dở dang. Tên file được làm sạch (không thoát khỏi thư mục nhận được),
/// file trùng tên được đánh số "(2)", và có giới hạn dung lượng. Toàn bộ phương thức an toàn đa luồng.
/// </summary>
public sealed class FileReceiver : IDisposable
{
    public const long MaxBytes = 200L * 1024 * 1024;
    const long KeepFreeBytes = 200L * 1024 * 1024; // luôn chừa ổ đĩa trống tối thiểu

    sealed class Transfer
    {
        public required string FinalPath, PartPath, DisplayName;
        public required long Size;
        public required string ExpectedSha;
        public required FileStream Stream;
        public required IncrementalHash Hash;
        public long Written;
    }

    readonly object _lock = new();
    readonly string _folder;
    readonly string? _fixedName;
    readonly long _maxBytes;
    readonly Dictionary<int, Transfer> _active = new();

    /// <param name="fixedName">Khác null: luôn lưu thành đúng tên này, ghi đè file cũ (dùng cho bản cập nhật). Null: tên do giáo viên gửi, trùng thì đánh số.</param>
    public FileReceiver(string folder, string? fixedName = null, long maxBytes = MaxBytes)
    {
        _folder = folder;
        _fixedName = fixedName;
        _maxBytes = maxBytes;
    }

    public string Folder => _folder;

    /// <summary>Xóa file tạm còn sót lại từ lần chạy trước (agent bị tắt giữa lúc đang nhận file).</summary>
    public void CleanStaleParts()
    {
        try
        {
            if (!Directory.Exists(_folder)) return;
            foreach (var f in Directory.GetFiles(_folder, "*.part")) Delete(f);
        }
        catch { /* không quan trọng */ }
    }

    /// <summary>Bắt đầu nhận. Trả về null nếu ổn; nếu có lỗi trả về kết quả thất bại để báo lại cho giáo viên.</summary>
    public FileResultDto? Start(FileStartDto dto)
    {
        lock (_lock)
        {
            AbortLocked(dto.Id); // cùng mã gửi lại: bỏ bản dở dang cũ
            var name = _fixedName ?? SnapshotCollector.SafeFileName(Path.GetFileName((dto.Name ?? "").Replace('/', '\\')));
            if (dto.Size < 0 || dto.Size > _maxBytes)
                return Fail(dto.Id, $"file quá lớn (tối đa {_maxBytes / 1048576} MB)");
            if (dto.Sha256 is null || dto.Sha256.Length != 64)
                return Fail(dto.Id, "thiếu mã kiểm tra");

            try
            {
                Directory.CreateDirectory(_folder);
                var root = Path.GetPathRoot(Path.GetFullPath(_folder));
                if (!string.IsNullOrEmpty(root) && new DriveInfo(root).AvailableFreeSpace < dto.Size + KeepFreeBytes)
                    return Fail(dto.Id, "ổ đĩa không đủ dung lượng");

                var final = _fixedName != null ? Path.Combine(_folder, _fixedName) : UniquePath(name);
                var part = final + $".{dto.Id}.part";
                var stream = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.SequentialScan);
                _active[dto.Id] = new Transfer
                {
                    FinalPath = final, PartPath = part, DisplayName = Path.GetFileName(final), Size = dto.Size,
                    ExpectedSha = dto.Sha256, Stream = stream, Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256),
                };
                return null;
            }
            catch (Exception ex) { return Fail(dto.Id, "không tạo được file: " + Short(ex)); }
        }
    }

    /// <summary>Ghi một đoạn. Đoạn phải đúng thứ tự; sai thì hủy cả file. Trả về null nếu ổn.</summary>
    public FileResultDto? Chunk(byte[] payload)
    {
        if (!FileChunkPacket.TryRead(payload, out var id, out var offset, out var data))
            return null; // gói hỏng: bỏ qua (kết quả cuối sẽ báo thiếu dữ liệu)
        lock (_lock)
        {
            if (!_active.TryGetValue(id, out var t)) return null; // đã hủy / lỗi từ trước: bỏ qua phần còn lại
            if (offset != t.Written || t.Written + data.Length > t.Size)
            {
                AbortLocked(id);
                return Fail(id, "dữ liệu gửi sai thứ tự");
            }
            try
            {
                t.Stream.Write(data.Span);
                t.Hash.AppendData(data.Span);
                t.Written += data.Length;
                return null;
            }
            catch (Exception ex)
            {
                AbortLocked(id);
                return Fail(id, "không ghi được file: " + Short(ex));
            }
        }
    }

    /// <summary>Kết thúc: kiểm tra đủ dung lượng và đúng SHA-256 rồi đổi tên thành file thật.</summary>
    public FileResultDto End(int id)
    {
        lock (_lock)
        {
            if (!_active.Remove(id, out var t)) return Fail(id, "không nhận được file");
            try
            {
                t.Stream.Dispose();
                if (t.Written != t.Size) { Delete(t.PartPath); t.Hash.Dispose(); return Fail(id, "file bị thiếu dữ liệu"); }
                var sha = Convert.ToHexString(t.Hash.GetHashAndReset());
                t.Hash.Dispose();
                if (!sha.Equals(t.ExpectedSha, StringComparison.OrdinalIgnoreCase)) { Delete(t.PartPath); return Fail(id, "file bị hỏng khi truyền"); }
                File.Move(t.PartPath, t.FinalPath, overwrite: _fixedName != null);
                return new FileResultDto { Id = id, Ok = true, Message = t.DisplayName };
            }
            catch (Exception ex) { Delete(t.PartPath); return Fail(id, "không lưu được file: " + Short(ex)); }
        }
    }

    /// <summary>Hủy mọi file đang nhận dở (mất kết nối với giáo viên) và xóa file tạm.</summary>
    public void AbortAll()
    {
        lock (_lock)
            foreach (var id in _active.Keys.ToList()) AbortLocked(id);
    }

    public void Dispose() => AbortAll();

    void AbortLocked(int id)
    {
        if (!_active.Remove(id, out var t)) return;
        try { t.Stream.Dispose(); } catch { }
        try { t.Hash.Dispose(); } catch { }
        Delete(t.PartPath);
    }

    string UniquePath(string name)
    {
        var path = Path.Combine(_folder, name);
        if (!File.Exists(path)) return path;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (int i = 2; ; i++)
        {
            path = Path.Combine(_folder, $"{stem} ({i}){ext}");
            if (!File.Exists(path)) return path;
        }
    }

    static FileResultDto Fail(int id, string why) => new() { Id = id, Ok = false, Message = why };
    static void Delete(string path) { try { File.Delete(path); } catch { } }
    static string Short(Exception ex) => ex.Message.Length > 80 ? ex.Message[..80] : ex.Message;
}

/// <summary>
/// Theo dõi một lần gửi file tới nhiều máy: máy nào đã nhận, máy nào lỗi, máy nào chưa trả lời.
/// An toàn đa luồng (kết quả về từ luồng của từng máy).
/// </summary>
public sealed class FileTransferTracker
{
    readonly object _lock = new();
    readonly Dictionary<string, (bool Ok, string Message)> _results = new();
    readonly HashSet<string> _expected;
    readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Id { get; }
    public string Name { get; }
    public long Size { get; }
    public int Expected => _expected.Count;
    /// <summary>Hoàn tất khi mọi máy đã báo kết quả (thành công hoặc lỗi).</summary>
    public Task WhenComplete => _done.Task;

    public FileTransferTracker(int id, string name, long size, IEnumerable<string> expectedKeys)
    {
        Id = id; Name = name; Size = size;
        _expected = new HashSet<string>(expectedKeys);
        if (_expected.Count == 0) _done.TrySetResult();
    }

    public void Report(string key, bool ok, string message)
    {
        lock (_lock)
        {
            if (!_expected.Contains(key) || _results.ContainsKey(key)) return;
            _results[key] = (ok, message);
            if (_results.Count == _expected.Count) _done.TrySetResult();
        }
    }

    public int Succeeded { get { lock (_lock) return _results.Values.Count(r => r.Ok); } }

    /// <summary>Tóm tắt một dòng: bao nhiêu máy nhận được, máy nào lỗi, máy nào chưa trả lời.</summary>
    public string Summary(Func<string, string> machineName)
    {
        lock (_lock)
        {
            var failed = _results.Where(r => !r.Value.Ok).Select(r => $"{machineName(r.Key)} ({r.Value.Message})").ToList();
            var silent = _expected.Where(k => !_results.ContainsKey(k)).Select(machineName).ToList();
            var text = $"📎 '{Name}' ({FormatSize(Size)}): đã nhận {_results.Values.Count(r => r.Ok)}/{_expected.Count} máy";
            if (failed.Count > 0) text += "; lỗi: " + string.Join(", ", failed);
            if (silent.Count > 0) text += "; chưa trả lời: " + string.Join(", ", silent);
            return text;
        }
    }

    public static string FormatSize(long bytes) =>
        bytes >= 1L << 20 ? $"{bytes / 1048576.0:0.#} MB" : bytes >= 1L << 10 ? $"{bytes / 1024.0:0.#} KB" : $"{bytes} B";
}
