using System.Security.Cryptography;
using LopHoc.Common;

// Công cụ cho máy build: tạo khóa ký và ký bản cập nhật.
//   keygen <private-key-file> <UpdatePublicKey.cs>        tạo khóa nếu chưa có, rồi ghi khóa công khai ra file .cs
//   sign   <agent|teacher> <file> <version> <private-key-file> <manifest.json>
static int Run(string[] a)
{
    try
    {
        switch (a.Length > 0 ? a[0] : "")
        {
            case "keygen" when a.Length == 3:
            {
                ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                if (File.Exists(a[1])) key.ImportFromPem(File.ReadAllText(a[1]));
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(a[1]))!);
                    File.WriteAllText(a[1], key.ExportPkcs8PrivateKeyPem());
                    Console.WriteLine("Da tao khoa ky MOI: " + a[1] + "  (HAY SAO LUU file nay, mat file = khong cap nhat tu dong duoc nua)");
                }
                var spki = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
                File.WriteAllText(a[2],
                    "namespace LopHoc.Common;\n\n" +
                    "/// <summary>Khóa công khai dùng kiểm tra chữ ký bản cập nhật. Sinh bởi tools/UpdateTool (lệnh keygen); khóa riêng ở keys/update-private.key.</summary>\n" +
                    "public static class UpdatePublicKey\n{\n" +
                    $"    public const string Spki = \"{spki}\";\n}}\n");
                Console.WriteLine("Khoa cong khai da ghi vao " + a[2]);
                return 0;
            }
            case "sign" when a.Length == 6:
            {
                using var key = ECDsa.Create();
                key.ImportFromPem(File.ReadAllText(a[4]));
                var m = UpdateSigner.CreateManifest(key, a[2], a[1], a[3]);
                if (m.Number == 0) throw new InvalidOperationException("Phien ban phai co dang 0.1.<so-build>: " + a[3]);
                // Tự kiểm tra lại bằng khóa công khai đã nhúng: phát hiện ngay nếu khóa riêng và khóa công khai không khớp.
                if (!UpdateSigner.Verify(UpdatePublicKey.Spki, Convert.FromHexString(m.Sha256), m.Number, m.Role, m.Signature))
                    throw new InvalidOperationException("Chu ky khong khop khoa cong khai da nhung trong chuong trinh. Chay lai keygen va build lai.");
                File.WriteAllText(a[5], UpdatePackage.ToJson(m));
                Console.WriteLine($"Da ky {a[1]} {m.Version} -> {a[5]}");
                return 0;
            }
            default:
                Console.Error.WriteLine("Cach dung: keygen <khoa-rieng> <UpdatePublicKey.cs> | sign <agent|teacher> <file> <version> <khoa-rieng> <manifest.json>");
                return 2;
        }
    }
    catch (Exception ex) { Console.Error.WriteLine("LOI: " + ex.Message); return 1; }
}
return Run(args);
