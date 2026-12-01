using System.Net;
using LopHoc.Common;
using Xunit;

public class TailscalePeersTests
{
    const string Status = """
    {
      "Self": { "HostName": "desktop-ahvkpfm", "TailscaleIPs": ["100.123.182.11", "fd7a:115c:a1e0::7730:b60c"] },
      "Peer": {
        "nodekey:aaa": { "HostName": "lophoc-gv-p2", "DNSName": "lophoc-gv-p2.tail1234.ts.net.", "Online": true,  "TailscaleIPs": ["fd7a:115c:a1e0::1", "100.88.77.66"] },
        "nodekey:bbb": { "HostName": "desktop-qd2u8vv", "DNSName": "desktop-qd2u8vv.tail1234.ts.net.", "Online": false, "TailscaleIPs": ["100.116.241.81"] },
        "nodekey:ccc": { "HostName": "LOPHOC-GV-P1", "DNSName": "lophoc-gv-p1.tail1234.ts.net.", "Online": false, "TailscaleIPs": ["100.1.1.1"] },
        "nodekey:ddd": { "HostName": "pc", "DNSName": "lophoc-gv-p1.tail1234.ts.net.", "Online": true, "TailscaleIPs": ["100.2.2.2"] }
      }
    }
    """;

    [Theory]
    [InlineData("lophoc-gv-p2", "100.88.77.66")]       // lấy địa chỉ IPv4, bỏ IPv6
    [InlineData("LOPHOC-GV-P2", "100.88.77.66")]       // không phân biệt hoa thường
    [InlineData("desktop-qd2u8vv", "100.116.241.81")]  // máy đang offline vẫn trả về nếu không có máy nào khác trùng
    public void Finds_a_peer_by_host_name(string name, string expected)
        => Assert.Equal(IPAddress.Parse(expected), TailscalePeers.FindByName(Status, name));

    [Fact]
    public void Matches_the_dns_name_prefix_and_prefers_an_online_machine()
        => Assert.Equal(IPAddress.Parse("100.2.2.2"), TailscalePeers.FindByName(Status, "lophoc-gv-p1"));

    [Theory]
    [InlineData("khong-co-may-nay")]
    [InlineData("lophoc-gv")]            // chỉ khớp đúng tên hoặc "tên." của tên DNS, không khớp tiền tố tùy ý
    [InlineData("desktop-ahvkpfm")]      // máy hiện tại nằm ở "Self", không phải "Peer"
    public void Unknown_names_return_null(string name) => Assert.Null(TailscalePeers.FindByName(Status, name));

    [Theory]
    [InlineData("")]
    [InlineData("không phải json")]
    [InlineData("{}")]
    [InlineData("{\"Peer\": null}")]
    [InlineData("{\"Peer\": {\"k\": {\"HostName\": \"x\"}}}")]   // thiếu TailscaleIPs
    public void Garbage_never_throws(string json) => Assert.Null(TailscalePeers.FindByName(json, "x"));
}
