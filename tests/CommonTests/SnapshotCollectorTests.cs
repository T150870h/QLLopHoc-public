using LopHoc.Common;
using Xunit;

public class SnapshotCollectorTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "lophoc-snap-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Theory]
    [InlineData("DESKTOP-ABC", "DESKTOP-ABC")]
    [InlineData("PC/01:phong*2?", "PC_01_phong_2_")]
    [InlineData("", "may")]
    [InlineData("   ", "may")]
    [InlineData("may.", "may")]
    [InlineData("CON", "_CON")]
    public void Machine_names_become_safe_file_names(string machine, string expected)
        => Assert.Equal(expected, SnapshotCollector.SafeFileName(machine));

    [Fact]
    public void Very_long_names_are_trimmed()
        => Assert.True(SnapshotCollector.SafeFileName(new string('a', 300)).Length <= 80);

    [Fact]
    public void Accept_writes_one_file_per_machine_and_tracks_missing()
    {
        var c = new SnapshotCollector(_dir, new[] { ("A", "PC-01"), ("B", "PC-02"), ("C", "PC-03") });
        Assert.True(c.Accept("A", new byte[] { 1, 2, 3 }));
        Assert.True(c.Accept("B", new byte[] { 4, 5 }));

        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(_dir, "PC-01.jpg")));
        Assert.Equal(2, c.Received);
        Assert.Equal(3, c.Expected);
        var missing = Assert.Single(c.Missing());
        Assert.Equal("C", missing.Key);
        Assert.StartsWith(_dir, missing.FallbackPath);
    }

    [Fact]
    public void Duplicate_unknown_and_empty_images_are_ignored()
    {
        var c = new SnapshotCollector(_dir, new[] { ("A", "PC-01") });
        Assert.False(c.Accept("X", new byte[] { 1 }));          // máy không thuộc đợt chụp
        Assert.False(c.Accept("A", Array.Empty<byte>()));       // ảnh rỗng
        Assert.True(c.Accept("A", new byte[] { 1 }));
        Assert.False(c.Accept("A", new byte[] { 9 }));          // đã có ảnh: không ghi đè
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Path.Combine(_dir, "PC-01.jpg")));
        Assert.Equal(1, c.Received);
    }

    [Fact]
    public void Machines_with_the_same_name_do_not_overwrite_each_other()
    {
        var c = new SnapshotCollector(_dir, new[] { ("A", "DESKTOP-X"), ("B", "desktop-x") });
        Assert.True(c.Accept("A", new byte[] { 1 }));
        Assert.True(c.Accept("B", new byte[] { 2 }));
        Assert.Equal(2, Directory.GetFiles(_dir, "*.jpg").Length);
    }

    [Fact]
    public async Task Accepting_from_many_threads_at_once_is_safe()
    {
        var machines = Enumerable.Range(1, 40).Select(i => ($"K{i}", $"PC-{i:00}")).ToList();
        var c = new SnapshotCollector(_dir, machines);
        await Task.WhenAll(machines.Select(m => Task.Run(() => c.Accept(m.Item1, new byte[] { 7 }))));
        Assert.Equal(40, c.Received);
        Assert.Empty(c.Missing());
    }
}
