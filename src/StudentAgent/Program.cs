using LopHoc.Common;

namespace LopHoc.Agent;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // Chế độ không giao diện cho tác vụ cập nhật (chạy bằng quyền hệ thống): kiểm tra chữ ký bản mới rồi thoát.
        if (args.Length >= 3 && args[0] == "--verify-update") return VerifyUpdate(args);

        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write("agent", e.ExceptionObject as Exception, "unhandled");
        // Mỗi phiên đăng nhập Windows chỉ chạy một agent.
        using var mutex = new Mutex(true, @"Local\LopHocAgent", out var isFirst);
        if (!isFirst) return 0;

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException); // lỗi ở sự kiện giao diện được ghi lại, agent không chết
        Application.ThreadException += (_, e) => CrashLog.Write("agent", e.Exception, "ui-thread");
        ApplicationConfiguration.Initialize();
        var cfg = ConfigFile.LoadOrCreate<AgentConfig>(AgentConfig.FileName);
        Application.Run(new AgentContext(cfg));
        return 0;
    }

    /// <summary>
    /// --verify-update &lt;agent.new&gt; &lt;agent.json&gt; [bad.json]: mã thoát 0 nếu bản mới hợp lệ (đúng chữ ký, đúng SHA-256, MỚI HƠN bản đang chạy
    /// và không nằm trong danh sách bản lỗi), 3 nếu không. Lý do ghi vào "&lt;agent.json&gt;.result.txt" để tác vụ cập nhật ghi nhật ký.
    /// </summary>
    static int VerifyUpdate(string[] args)
    {
        string reason;
        bool ok;
        try
        {
            var bad = args.Length >= 4 ? UpdateState.ReadBadNumbers(args[3]) : new List<long>();
            (ok, reason) = UpdatePackage.Verify(args[1], UpdatePackage.ReadManifest(args[2]), UpdateSigner.RoleAgent,
                BuildInfo.Number, UpdatePublicKey.Spki, bad);
        }
        catch (Exception ex) { ok = false; reason = "lỗi: " + ex.Message; }
        try { File.WriteAllText(args[2] + ".result.txt", ok ? "OK" : reason); } catch { /* không quan trọng */ }
        return ok ? 0 : 3;
    }
}
