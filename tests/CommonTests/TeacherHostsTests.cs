using LopHoc.Common;
using Xunit;

public class TeacherHostsTests
{
    [Theory]
    [InlineData("192.168.1.103", "192.168.1.103")]
    [InlineData("192.168.1.103, 100.101.102.103", "192.168.1.103|100.101.102.103")]
    [InlineData("192.168.1.103;100.101.102.103  gv-phong2", "192.168.1.103|100.101.102.103|gv-phong2")]
    [InlineData("  a.b  ,  A.B ,c ", "a.b|c")]                  // trùng (không phân biệt hoa thường) chỉ giữ một
    [InlineData("bad host!, 10.0.0.1", "bad|10.0.0.1")]          // địa chỉ chứa ký tự lạ bị loại, địa chỉ hợp lệ giữ nguyên
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Parses_one_or_many_addresses(string? text, string expected)
        => Assert.Equal(expected, string.Join("|", TeacherHosts.Parse(text)));
}

[Collection("AgentLogFile")]
public class AgentLogTests : IDisposable
{
    readonly string _file = Path.Combine(Path.GetTempPath(), "lophoc-log-" + Guid.NewGuid().ToString("N"), "agent.log");

    public AgentLogTests() => AgentLog.FileOverride = _file;
    public void Dispose()
    {
        AgentLog.FileOverride = null;
        try { Directory.Delete(Path.GetDirectoryName(_file)!, true); } catch { }
    }

    static int Count(string text, string needle) => text.Split(needle).Length - 1;

    [Fact]
    public void Repeated_message_is_written_once_but_a_changed_message_is_written_again()
    {
        AgentLog.Throttled("t", "khong ket noi duoc A");
        AgentLog.Throttled("t", "khong ket noi duoc A");   // trùng trong 60 giây: bỏ
        AgentLog.Throttled("t", "khong ket noi duoc B");   // nội dung đổi: ghi
        var text = File.ReadAllText(_file);
        Assert.Equal(1, Count(text, "khong ket noi duoc A"));
        Assert.Equal(1, Count(text, "khong ket noi duoc B"));
    }

    [Fact]
    public void Plain_writes_always_append_with_a_timestamp()
    {
        AgentLog.Write("DA KET NOI");
        AgentLog.Write("DA KET NOI");
        var text = File.ReadAllText(_file);
        Assert.Equal(2, Count(text, "DA KET NOI"));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} DA KET NOI", text);
    }

    [Fact]
    public void The_file_is_trimmed_to_its_tail_when_it_grows_too_large()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, string.Join("\n", Enumerable.Range(0, 5000).Select(i => "dong cu so " + i + new string('x', 60))));
        Assert.True(new FileInfo(_file).Length > 200 * 1024);
        AgentLog.Write("MOI");
        var lines = File.ReadAllLines(_file);
        Assert.True(lines.Length <= 201);
        Assert.Contains("MOI", lines.Last());
        Assert.Contains("dong cu so 4999", string.Join("\n", lines)); // giữ phần cuối, bỏ phần đầu
    }

    [Fact]
    public void An_unwritable_location_never_throws()
    {
        AgentLog.FileOverride = Path.Combine(_file, "khong", "ghi", "duoc", new string('?', 3)); // đường dẫn không hợp lệ
        var ex = Record.Exception(() => AgentLog.Write("x"));
        Assert.Null(ex);
    }
}

[CollectionDefinition("AgentLogFile", DisableParallelization = true)]
public class AgentLogFileCollection { }
