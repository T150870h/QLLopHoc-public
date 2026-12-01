using System.Security.Cryptography;

namespace LopHoc.Common;

/// <summary>
/// Quyết định có cần gửi một khung hình JPEG hay không: màn hình không đổi thì bỏ qua,
/// nhưng vẫn gửi lại sau mỗi khoảng "refresh" làm lưới an toàn.
/// Màn hình lớp học phần lớn là đứng yên (slide, văn bản), nên cách này cắt phần lớn băng thông.
/// Không an toàn đa luồng: mỗi luồng gửi dùng một cổng riêng.
/// </summary>
public sealed class FrameGate(TimeSpan refresh)
{
    byte[]? _hash;
    DateTime _lastSent = DateTime.MinValue;

    /// <summary>Trả về true nếu khung này cần gửi, và ghi nhận là đã gửi.</summary>
    public bool ShouldSend(ReadOnlySpan<byte> jpeg, DateTime nowUtc)
    {
        var hash = SHA1.HashData(jpeg);
        if (_hash != null && hash.AsSpan().SequenceEqual(_hash) && nowUtc - _lastSent < refresh)
            return false;
        _hash = hash;
        _lastSent = nowUtc;
        return true;
    }

    /// <summary>Lần gọi ShouldSend kế tiếp luôn trả về true (ví dụ khi có người mới bắt đầu xem).</summary>
    public void Reset() => _hash = null;
}
