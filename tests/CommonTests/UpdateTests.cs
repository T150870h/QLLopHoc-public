using System.Security.Cryptography;
using LopHoc.Common;
using Xunit;

public class UpdateTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "lophoc-upd-" + Guid.NewGuid().ToString("N"));
    readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    string Spki => Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());

    public UpdateTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        _key.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }

    string MakeFile(string name, int size = 5000)
    {
        var p = Path.Combine(_dir, name);
        var b = new byte[size]; new Random(size).NextBytes(b);
        File.WriteAllBytes(p, b);
        return p;
    }

    (string File, UpdateManifest Manifest) Signed(string role = "agent", string version = "0.1.2611201530")
    {
        var f = MakeFile(role + ".exe");
        return (f, UpdateSigner.CreateManifest(_key, f, role, version));
    }

    [Fact]
    public void Valid_update_passes_verification()
    {
        var (f, m) = Signed();
        Assert.Equal((true, ""), UpdatePackage.Verify(f, m, "agent", 2611010000, Spki));
    }

    [Fact]
    public void Update_signed_by_someone_else_is_rejected()
    {
        var (f, m) = Signed();
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var forged = UpdateSigner.CreateManifest(other, f, "agent", "0.1.2611201530"); // học sinh tự ký bằng khóa của mình
        var (ok, reason) = UpdatePackage.Verify(f, forged, "agent", 0, Spki);
        Assert.False(ok);
        Assert.Contains("chữ ký", reason);
    }

    [Fact]
    public void Modified_file_is_rejected_even_with_a_genuine_manifest()
    {
        var (f, m) = Signed();
        var bytes = File.ReadAllBytes(f); bytes[100] ^= 0xFF; File.WriteAllBytes(f, bytes);
        var (ok, reason) = UpdatePackage.Verify(f, m, "agent", 0, Spki);
        Assert.False(ok);
        Assert.Contains("SHA-256", reason);
    }

    [Fact]
    public void Truncated_file_is_rejected()
    {
        var (f, m) = Signed();
        File.WriteAllBytes(f, File.ReadAllBytes(f)[..1000]);
        Assert.False(UpdatePackage.Verify(f, m, "agent", 0, Spki).Ok);
    }

    [Fact]
    public void Tampering_with_the_manifest_number_invalidates_the_signature()
    {
        var (f, m) = Signed();
        m.Number += 1000; // giả vờ là bản mới hơn
        Assert.False(UpdatePackage.Verify(f, m, "agent", 0, Spki).Ok);
    }

    [Fact]
    public void Teacher_build_cannot_be_installed_as_an_agent_and_vice_versa()
    {
        var (f, m) = Signed("teacher");
        var (ok, reason) = UpdatePackage.Verify(f, m, "agent", 0, Spki);
        Assert.False(ok);
        Assert.Contains("vai trò", reason);

        // Đổi nhãn vai trò trong manifest cũng không qua được vì chữ ký phủ cả vai trò.
        m.Role = "agent";
        Assert.False(UpdatePackage.Verify(f, m, "agent", 0, Spki).Ok);
    }

    [Theory]
    [InlineData(2611201530, false)]  // đúng bản đang chạy
    [InlineData(2701010000, false)]  // đang chạy bản mới hơn: không cho hạ cấp / phát lại bản cũ
    [InlineData(2611201529, true)]
    public void Only_strictly_newer_builds_are_accepted(long current, bool expected)
    {
        var (f, m) = Signed();
        Assert.Equal(expected, UpdatePackage.Verify(f, m, "agent", current, Spki).Ok);
    }

    [Fact]
    public void A_build_on_the_bad_list_is_rejected()
    {
        var (f, m) = Signed();
        Assert.False(UpdatePackage.Verify(f, m, "agent", 0, Spki, new long[] { m.Number }).Ok);
        Assert.True(UpdatePackage.Verify(f, m, "agent", 0, Spki, new long[] { 1 }).Ok);
    }

    [Fact]
    public void Garbage_manifest_or_missing_file_does_not_throw()
    {
        var (f, m) = Signed();
        Assert.False(UpdatePackage.Verify(f, null, "agent", 0, Spki).Ok);
        Assert.False(UpdatePackage.Verify(Path.Combine(_dir, "khong-co.exe"), m, "agent", 0, Spki).Ok);
        m.Signature = "không phải base64!";
        Assert.False(UpdatePackage.Verify(f, m, "agent", 0, Spki).Ok);
        Assert.False(UpdateSigner.Verify("khóa hỏng", new byte[32], 1, "agent", "AAAA"));
    }

    [Fact]
    public void Manifest_survives_a_json_roundtrip()
    {
        var (f, m) = Signed();
        var json = Path.Combine(_dir, "agent.json");
        File.WriteAllText(json, UpdatePackage.ToJson(m));
        Assert.True(UpdatePackage.Verify(f, UpdatePackage.ReadManifest(json), "agent", 0, Spki).Ok);
        Assert.Null(UpdatePackage.ReadManifest(Path.Combine(_dir, "khong-co.json")));
    }

    [Fact]
    public void The_embedded_public_key_is_a_valid_p256_key()
    {
        Assert.NotEmpty(UpdatePublicKey.Spki);
        using var k = ECDsa.Create();
        k.ImportSubjectPublicKeyInfo(Convert.FromBase64String(UpdatePublicKey.Spki), out _);
        Assert.Equal(256, k.KeySize);
    }

    [Theory]
    [InlineData("0.1.2611201530", 2611201530)]
    [InlineData("0.1.0", 0)]
    [InlineData("", 0)]
    [InlineData("0.1.abc", 0)]
    public void Build_numbers_are_parsed_from_versions(string version, long expected)
        => Assert.Equal(expected, BuildInfo.ParseNumber(version));

    [Fact]
    public void Only_agents_that_can_update_and_are_older_are_offered_the_update()
    {
        long available = 2611201530;
        Assert.True(UpdatePackage.AgentNeedsUpdate(new AgentInfo { Number = 2611010000, Caps = { AgentCaps.SignedUpdate } }, available));
        Assert.False(UpdatePackage.AgentNeedsUpdate(new AgentInfo { Number = 2611201530, Caps = { AgentCaps.SignedUpdate } }, available)); // đã mới nhất
        Assert.False(UpdatePackage.AgentNeedsUpdate(new AgentInfo { Number = 2611010000 }, available));                                    // không có tác vụ cập nhật
        Assert.False(UpdatePackage.AgentNeedsUpdate(new AgentInfo { Number = 0 }, available));                                              // agent cũ: không báo khả năng
    }

    [Fact]
    public void Agent_info_from_an_old_agent_without_caps_is_not_update_capable()
    {
        var old = Json.Parse<AgentInfo>(System.Text.Encoding.UTF8.GetBytes("{\"machine\":\"PC\",\"user\":\"hs\",\"os\":\"x\",\"version\":\"0.1.0\"}"));
        Assert.Empty(old.Caps);
        Assert.Equal(0, UpdatePackage.AgentNeedsUpdate(old, 2611201530) ? 1 : 0);
    }

    [Fact]
    public void ReplaceExe_swaps_the_file_and_keeps_the_old_one()
    {
        var exe = Path.Combine(_dir, "app.exe"); File.WriteAllText(exe, "cu");
        var neu = Path.Combine(_dir, "new.exe"); File.WriteAllText(neu, "moi");
        Assert.True(SelfUpdater.ReplaceExe(exe, neu));
        Assert.Equal("moi", File.ReadAllText(exe));
        Assert.Equal("cu", File.ReadAllText(exe + ".old"));
        // Lần cập nhật kế tiếp ghi đè .old cũ.
        File.WriteAllText(neu, "moi2");
        Assert.True(SelfUpdater.ReplaceExe(exe, neu));
        Assert.Equal("moi", File.ReadAllText(exe + ".old"));
    }

    [Fact]
    public void ReplaceExe_restores_the_old_file_when_the_new_one_cannot_be_copied()
    {
        var exe = Path.Combine(_dir, "app.exe"); File.WriteAllText(exe, "cu");
        Assert.False(SelfUpdater.ReplaceExe(exe, Path.Combine(_dir, "khong-co.exe")));
        Assert.Equal("cu", File.ReadAllText(exe)); // chương trình vẫn mở được
    }

    [Fact]
    public void Bad_list_is_read_and_missing_or_corrupt_files_mean_empty()
    {
        var p = Path.Combine(_dir, "bad.json");
        Assert.Empty(UpdateState.ReadBadNumbers(p));
        File.WriteAllText(p, "{\"Numbers\":[2611201530,2611300000]}");
        Assert.Equal(new long[] { 2611201530, 2611300000 }, UpdateState.ReadBadNumbers(p));
        File.WriteAllText(p, "{\"Numbers\":2611201530}"); // PowerShell 5.1 ghi mảng một phần tử thành số đơn
        Assert.Equal(new long[] { 2611201530 }, UpdateState.ReadBadNumbers(p));
        File.WriteAllText(p, "hỏng");
        Assert.Empty(UpdateState.ReadBadNumbers(p));
    }

    [Fact]
    public void Update_receiver_overwrites_the_previous_agent_new_with_a_fixed_name()
    {
        using var r = new FileReceiver(_dir, fixedName: "agent.new", maxBytes: 1_000_000);
        byte[] Send(int id, byte[] data)
        {
            var sha = Convert.ToHexString(SHA256.HashData(data));
            Assert.Null(r.Start(new FileStartDto { Id = id, Name = "bat-ky-ten-nao.exe", Size = data.Length, Sha256 = sha }));
            var buf = new byte[FileChunkPacket.HeaderSize + data.Length];
            FileChunkPacket.WriteHeader(buf, id, 0);
            data.CopyTo(buf, FileChunkPacket.HeaderSize);
            Assert.Null(r.Chunk(buf));
            Assert.True(r.End(id).Ok);
            return File.ReadAllBytes(Path.Combine(_dir, "agent.new"));
        }
        Assert.Equal(new byte[] { 1, 2, 3 }, Send(1, new byte[] { 1, 2, 3 }));
        Assert.Equal(new byte[] { 9, 9 }, Send(2, new byte[] { 9, 9 }));
        Assert.Single(Directory.GetFiles(_dir, "agent*")); // không sinh "agent (2).new"
    }

    [Fact]
    public void Update_receiver_enforces_its_own_size_limit()
    {
        using var r = new FileReceiver(_dir, fixedName: "agent.new", maxBytes: 1000);
        var res = r.Start(new FileStartDto { Id = 1, Name = "x", Size = 5000, Sha256 = new string('a', 64) });
        Assert.False(res!.Ok);
    }
}
