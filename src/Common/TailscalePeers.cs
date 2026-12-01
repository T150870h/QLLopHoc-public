using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace LopHoc.Common;

/// <summary>
/// Tìm IP một máy trong mạng Tailscale theo TÊN MÁY (ví dụ "lophoc-gv-p2") bằng lệnh "tailscale status --json".
/// Không phụ thuộc MagicDNS có bật hay không, và không phải biết trước IP máy giáo viên khi build bộ cài.
/// </summary>
public static class TailscalePeers
{
    /// <summary>Phân tích kết quả "tailscale status --json": tìm máy có HostName hoặc tên DNS trùng <paramref name="name"/> (không phân biệt hoa thường).</summary>
    public static IPAddress? FindByName(string statusJson, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(statusJson);
            if (!doc.RootElement.TryGetProperty("Peer", out var peers) || peers.ValueKind != JsonValueKind.Object) return null;

            IPAddress? offlineMatch = null;
            foreach (var p in peers.EnumerateObject())
            {
                var v = p.Value;
                var host = v.TryGetProperty("HostName", out var h) ? h.GetString() ?? "" : "";
                var dns = v.TryGetProperty("DNSName", out var d) ? d.GetString() ?? "" : "";
                var matches = host.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                              dns.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase);
                if (!matches || !v.TryGetProperty("TailscaleIPs", out var ips) || ips.ValueKind != JsonValueKind.Array) continue;

                var v4 = ips.EnumerateArray()
                    .Select(i => IPAddress.TryParse(i.GetString(), out var a) ? a : null)
                    .FirstOrDefault(a => a is { AddressFamily: AddressFamily.InterNetwork });
                if (v4 == null) continue;
                var online = v.TryGetProperty("Online", out var o) && o.ValueKind == JsonValueKind.True;
                if (online) return v4;        // máy đang online được ưu tiên
                offlineMatch ??= v4;
            }
            return offlineMatch;
        }
        catch (Exception) { return null; }
    }

    static string? ExePath()
    {
        foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            if (string.IsNullOrEmpty(dir)) continue;
            var p = Path.Combine(dir, "Tailscale", "tailscale.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>Hỏi Tailscale trên máy này. Trả về null nếu chưa cài Tailscale, lệnh lỗi / quá 6 giây, hoặc không có máy tên đó.</summary>
    public static IPAddress? Lookup(string name)
    {
        try
        {
            var exe = ExePath();
            if (exe == null) return null;
            var psi = new ProcessStartInfo(exe, "status --json")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            if (proc == null) return null;
            var output = proc.StandardOutput.ReadToEndAsync();
            if (!proc.WaitForExit(6000)) { try { proc.Kill(); } catch { } return null; }
            return FindByName(output.GetAwaiter().GetResult(), name);
        }
        catch (Exception) { return null; }
    }
}
