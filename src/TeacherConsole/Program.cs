using System.Diagnostics;
using LopHoc.Common;

namespace LopHoc.Teacher;

static class Program
{
    [STAThread]
    static void Main()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write("teacher", e.ExceptionObject as Exception, "unhandled");
        // Có bản giáo viên mới (đúng chữ ký, số build lớn hơn) trong thư mục update\ thì tự thay rồi mở lại.
        // Làm TRƯỚC khi giữ khóa "chỉ một bản chạy", để bản mới không bị chặn bởi chính bản cũ.
        if (TryApplyUpdateAndRestart()) return;

        using var mutex = new Mutex(true, @"Local\LopHocTeacher", out var isFirst);
        if (!isFirst)
        {
            MessageBox.Show("Ứng dụng giáo viên đang chạy.", "LopHoc");
            return;
        }
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => CrashLog.Write("teacher", e.Exception, "ui-thread");
        ApplicationConfiguration.Initialize();
        var cfg = ConfigFile.LoadOrCreate<TeacherConfig>(TeacherConfig.FileName);
        Application.Run(new MainForm(cfg));
    }

    static bool TryApplyUpdateAndRestart()
    {
        try
        {
            var self = Environment.ProcessPath;
            if (string.IsNullOrEmpty(self)) return false;
            var newExe = Path.Combine(UpdateHub.Folder, "teacher.exe");
            var json = Path.Combine(UpdateHub.Folder, "teacher.json");
            if (!File.Exists(newExe) || !File.Exists(json)) return false;

            var (ok, _) = UpdatePackage.Verify(newExe, UpdatePackage.ReadManifest(json), UpdateSigner.RoleTeacher, BuildInfo.Number, UpdatePublicKey.Spki);
            if (!ok || !SelfUpdater.ReplaceExe(self, newExe)) return false;

            Process.Start(new ProcessStartInfo(self) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(self)! });
            return true;
        }
        catch (Exception) { return false; } // lỗi cập nhật không được làm chương trình không mở được
    }
}
