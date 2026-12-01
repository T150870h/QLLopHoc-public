using System.Security.Cryptography;
using LopHoc.Common;
using Xunit;

public class FileReceiverTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "lophoc-files-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    static byte[] Chunk(int id, long offset, byte[] data)
    {
        var buf = new byte[FileChunkPacket.HeaderSize + data.Length];
        FileChunkPacket.WriteHeader(buf, id, offset);
        data.CopyTo(buf, FileChunkPacket.HeaderSize);
        return buf;
    }

    /// <summary>Gửi trọn một file qua receiver theo từng đoạn nhỏ; trả về kết quả cuối.</summary>
    static FileResultDto Transfer(FileReceiver r, int id, string name, byte[] data, int chunk = 1000, string? sha = null)
    {
        var start = r.Start(new FileStartDto { Id = id, Name = name, Size = data.Length, Sha256 = sha ?? Sha(data) });
        if (start != null) return start;
        for (int off = 0; off < data.Length; off += chunk)
        {
            var f = r.Chunk(Chunk(id, off, data[off..Math.Min(data.Length, off + chunk)]));
            if (f != null) return f;
        }
        return r.End(id);
    }

    static byte[] Random(int n) { var b = new byte[n]; System.Random.Shared.NextBytes(b); return b; }

    [Fact]
    public void Whole_file_arrives_intact_and_no_temp_file_is_left()
    {
        using var r = new FileReceiver(_dir);
        var data = Random(250_123);
        var res = Transfer(r, 1, "bai-tap.docx", data);
        Assert.True(res.Ok, res.Message);
        Assert.Equal("bai-tap.docx", res.Message);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(_dir, "bai-tap.docx")));
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));
    }

    [Fact]
    public void Empty_file_is_accepted()
    {
        using var r = new FileReceiver(_dir);
        Assert.True(Transfer(r, 1, "rong.txt", Array.Empty<byte>()).Ok);
        Assert.Empty(File.ReadAllBytes(Path.Combine(_dir, "rong.txt")));
    }

    [Fact]
    public void Corrupted_data_is_rejected_and_nothing_visible_is_saved()
    {
        using var r = new FileReceiver(_dir);
        var data = Random(5000);
        var res = Transfer(r, 1, "hong.bin", data, sha: Sha(Random(5000))); // sai mã kiểm tra
        Assert.False(res.Ok);
        Assert.Empty(Directory.GetFiles(_dir)); // không có cả file thật lẫn file .part
    }

    [Fact]
    public void Path_traversal_in_the_name_cannot_escape_the_folder()
    {
        using var r = new FileReceiver(Path.Combine(_dir, "nhan"));
        var res = Transfer(r, 1, @"..\..\evil.txt", Random(10));
        Assert.True(res.Ok, res.Message);
        Assert.Equal("evil.txt", res.Message);
        Assert.True(File.Exists(Path.Combine(_dir, "nhan", "evil.txt")));
        Assert.False(File.Exists(Path.Combine(_dir, "evil.txt")));

        var res2 = Transfer(r, 2, "C:/Windows/System32/x.dll", Random(10));
        Assert.True(res2.Ok, res2.Message);
        Assert.Equal("x.dll", res2.Message);
    }

    [Fact]
    public void Same_name_gets_a_number_instead_of_overwriting()
    {
        using var r = new FileReceiver(_dir);
        var a = Random(100); var b = Random(100);
        Assert.Equal("de.pdf", Transfer(r, 1, "de.pdf", a).Message);
        Assert.Equal("de (2).pdf", Transfer(r, 2, "de.pdf", b).Message);
        Assert.Equal(a, File.ReadAllBytes(Path.Combine(_dir, "de.pdf")));
        Assert.Equal(b, File.ReadAllBytes(Path.Combine(_dir, "de (2).pdf")));
    }

    [Fact]
    public void Oversized_file_is_refused_before_anything_is_written()
    {
        using var r = new FileReceiver(_dir);
        var res = r.Start(new FileStartDto { Id = 1, Name = "to.iso", Size = FileReceiver.MaxBytes + 1, Sha256 = new string('a', 64) });
        Assert.NotNull(res);
        Assert.False(res!.Ok);
        Assert.Empty(Directory.Exists(_dir) ? Directory.GetFiles(_dir) : Array.Empty<string>());
    }

    [Fact]
    public void Missing_checksum_is_refused()
    {
        using var r = new FileReceiver(_dir);
        Assert.False(r.Start(new FileStartDto { Id = 1, Name = "a.txt", Size = 1, Sha256 = "" })!.Ok);
    }

    [Fact]
    public void Out_of_order_chunk_aborts_the_transfer()
    {
        using var r = new FileReceiver(_dir);
        var data = Random(3000);
        Assert.Null(r.Start(new FileStartDto { Id = 1, Name = "a.bin", Size = data.Length, Sha256 = Sha(data) }));
        Assert.Null(r.Chunk(Chunk(1, 0, data[..1000])));
        var fail = r.Chunk(Chunk(1, 2000, data[2000..])); // bỏ sót đoạn giữa
        Assert.NotNull(fail);
        Assert.False(fail!.Ok);
        Assert.False(r.End(1).Ok);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Truncated_file_is_reported_as_missing_data()
    {
        using var r = new FileReceiver(_dir);
        var data = Random(3000);
        Assert.Null(r.Start(new FileStartDto { Id = 1, Name = "a.bin", Size = data.Length, Sha256 = Sha(data) }));
        Assert.Null(r.Chunk(Chunk(1, 0, data[..1000])));
        var res = r.End(1);
        Assert.False(res.Ok);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void More_data_than_announced_is_refused()
    {
        using var r = new FileReceiver(_dir);
        var data = Random(1000);
        Assert.Null(r.Start(new FileStartDto { Id = 1, Name = "a.bin", Size = 500, Sha256 = Sha(data) }));
        Assert.NotNull(r.Chunk(Chunk(1, 0, data)));
    }

    [Fact]
    public void AbortAll_removes_partial_files_when_the_connection_drops()
    {
        using var r = new FileReceiver(_dir);
        var data = Random(3000);
        r.Start(new FileStartDto { Id = 1, Name = "a.bin", Size = data.Length, Sha256 = Sha(data) });
        r.Chunk(Chunk(1, 0, data[..1000]));
        Assert.Single(Directory.GetFiles(_dir, "*.part"));
        r.AbortAll();
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Stale_part_files_from_a_previous_run_are_cleaned()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "x.pdf.7.part"), "dở dang");
        File.WriteAllText(Path.Combine(_dir, "giu-lai.pdf"), "file thật");
        new FileReceiver(_dir).CleanStaleParts();
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));
        Assert.True(File.Exists(Path.Combine(_dir, "giu-lai.pdf")));
    }

    [Fact]
    public void Garbage_chunk_and_unknown_transfer_are_ignored()
    {
        using var r = new FileReceiver(_dir);
        Assert.Null(r.Chunk(new byte[3]));
        Assert.Null(r.Chunk(Chunk(99, 0, new byte[10])));
        Assert.False(r.End(99).Ok);
    }
}

public class FileTransferTrackerTests
{
    [Fact]
    public async Task Completes_when_every_machine_has_reported()
    {
        var t = new FileTransferTracker(1, "a.pdf", 2_000_000, new[] { "A", "B", "C" });
        t.Report("A", true, "a.pdf"); t.Report("B", false, "ổ đĩa đầy");
        Assert.False(t.WhenComplete.IsCompleted);
        t.Report("C", true, "a.pdf");
        await t.WhenComplete.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(2, t.Succeeded);
        var s = t.Summary(k => "PC-" + k);
        Assert.Contains("2/3", s);
        Assert.Contains("PC-B (ổ đĩa đầy)", s);
    }

    [Fact]
    public void Silent_machines_are_listed_and_duplicate_or_unknown_reports_are_ignored()
    {
        var t = new FileTransferTracker(1, "a.pdf", 10, new[] { "A", "B" });
        t.Report("A", true, "ok");
        t.Report("A", false, "lần hai bị bỏ qua");
        t.Report("Z", true, "máy lạ");
        Assert.Equal(1, t.Succeeded);
        Assert.Contains("chưa trả lời: PC-B", t.Summary(k => "PC-" + k));
    }

    [Fact]
    public void Chunk_header_roundtrips()
    {
        var buf = new byte[FileChunkPacket.HeaderSize + 4];
        FileChunkPacket.WriteHeader(buf, 42, 1L << 33);
        new byte[] { 9, 8, 7, 6 }.CopyTo(buf, FileChunkPacket.HeaderSize);
        Assert.True(FileChunkPacket.TryRead(buf, out var id, out var offset, out var data));
        Assert.Equal(42, id);
        Assert.Equal(1L << 33, offset);
        Assert.Equal(new byte[] { 9, 8, 7, 6 }, data.ToArray());
    }

    [Theory]
    [InlineData(500, "500 B")]
    [InlineData(2048, "2 KB")]
    [InlineData(5 * 1024 * 1024, "5 MB")]
    public void Sizes_are_human_readable(long bytes, string expected) => Assert.Equal(expected, FileTransferTracker.FormatSize(bytes));
}
