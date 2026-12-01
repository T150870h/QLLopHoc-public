using LopHoc.Common;

namespace LopHoc.Teacher;

/// <summary>
/// Giữ thông tin bản cập nhật có sẵn trên máy giáo viên (thư mục update\ cạnh chương trình: agent.exe + agent.json)
/// và quyết định máy học sinh nào cần nhận. Chỉ coi là "có sẵn" khi file đúng chữ ký, đúng SHA-256.
/// </summary>
sealed class UpdateHub
{
    public static string Folder => Path.Combine(AppContext.BaseDirectory, "update");

    DateTime _stamp;
    public UpdateManifest? Agent { get; private set; }
    public string AgentPath => Path.Combine(Folder, "agent.exe");

    /// <summary>Đọc lại thư mục update (chỉ khi file đổi). Trả về true nếu bản có sẵn vừa thay đổi.</summary>
    public bool Refresh()
    {
        var json = Path.Combine(Folder, "agent.json");
        DateTime stamp;
        try { stamp = File.Exists(json) ? File.GetLastWriteTimeUtc(json) : DateTime.MinValue; } catch { stamp = DateTime.MinValue; }
        if (stamp == _stamp) return false;
        _stamp = stamp;

        UpdateManifest? found = null;
        if (stamp != DateTime.MinValue)
        {
            var m = UpdatePackage.ReadManifest(json);
            // currentNumber = -1: ở đây chỉ kiểm tra tính xác thực; so sánh với từng máy học sinh làm riêng.
            if (UpdatePackage.Verify(AgentPath, m, UpdateSigner.RoleAgent, -1, UpdatePublicKey.Spki).Ok) found = m;
        }
        var changed = found?.Number != Agent?.Number;
        Agent = found;
        return changed;
    }

    /// <summary>Các máy cần cập nhật: có khả năng nhận cập nhật và đang chạy bản cũ hơn.</summary>
    public List<StudentSession> Outdated(IEnumerable<StudentSession> sessions) =>
        Agent == null ? new() : sessions.Where(s => UpdatePackage.AgentNeedsUpdate(s.Info, Agent.Number)).ToList();

    /// <summary>Máy đang khóa / trình chiếu / tập trung: không cập nhật lúc này vì agent sẽ khởi động lại.</summary>
    public static bool IsBusy(StudentSession s) => s.Status.Locked || s.Status.Broadcasting || s.Status.FocusActive;
}
