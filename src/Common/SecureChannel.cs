using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace LopHoc.Common;

/// <summary>
/// Kênh TCP được xác thực và mã hóa.
/// - Hai bên chứng minh cùng biết "mã lớp" (ClassKey) bằng HMAC trên nonce ngẫu nhiên của cả hai (không gửi mật khẩu qua mạng).
/// - Sau đó mỗi chiều dùng một khóa AES-256-GCM riêng; nonce là bộ đếm tăng dần nên chống phát lại / sửa gói tin.
/// Agent chỉ nghe lệnh từ máy giáo viên chứng minh được mã lớp, nên máy lạ trong mạng không điều khiển được học sinh.
/// </summary>
public sealed class SecureChannel : IDisposable
{
    public const int MaxFrameBytes = 32 * 1024 * 1024;
    const int TagSize = 16;
    const int NonceSize = 12;
    static readonly byte[] KdfSalt = Encoding.UTF8.GetBytes("LopHoc-LAN-v1-salt");

    readonly Stream _stream;
    readonly AesGcm _tx;
    readonly AesGcm _rx;
    readonly SemaphoreSlim _writeLock = new(1, 1);
    ulong _txCounter;
    ulong _rxCounter;

    SecureChannel(Stream stream, byte[] txKey, byte[] rxKey)
    {
        _stream = stream;
        _tx = new AesGcm(txKey, TagSize);
        _rx = new AesGcm(rxKey, TagSize);
    }

    /// <summary>Tạo khóa gốc từ mã lớp. Chậm có chủ đích (PBKDF2) để khó dò mật khẩu.</summary>
    public static byte[] DeriveMasterKey(string classKey) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(classKey), KdfSalt, 150_000, HashAlgorithmName.SHA256, 32);

    // ---------------- Bắt tay ----------------
    // GV -> HS : "LOPHOC1" | nonceT(16)
    // HS -> GV : nonceS(16) | len(info) | info(json) | HMAC(K, "A"|nonceT|nonceS|info)
    // GV -> HS : HMAC(K, "T"|nonceT|nonceS)
    // Khóa phiên: K_t2s = HMAC(K, "t2s"|nT|nS), K_s2t = HMAC(K, "s2t"|nT|nS)

    public static async Task<(SecureChannel Channel, AgentInfo Info)> AcceptAsTeacherAsync(
        Stream s, byte[] masterKey, CancellationToken ct)
    {
        var nT = RandomNumberGenerator.GetBytes(16);
        var hello = new byte[ProtocolInfo.Magic.Length + 16];
        Encoding.ASCII.GetBytes(ProtocolInfo.Magic).CopyTo(hello, 0);
        nT.CopyTo(hello, ProtocolInfo.Magic.Length);
        await s.WriteAsync(hello, ct);
        await s.FlushAsync(ct);

        var nS = await ReadExactAsync(s, 16, ct);
        var infoLen = BinaryPrimitives.ReadInt32LittleEndian(await ReadExactAsync(s, 4, ct));
        if (infoLen is < 0 or > 64 * 1024) throw new InvalidDataException("Thông tin agent không hợp lệ");
        var info = await ReadExactAsync(s, infoLen, ct);
        var mac = await ReadExactAsync(s, 32, ct);

        var expected = Mac(masterKey, "A", nT, nS, info);
        if (!CryptographicOperations.FixedTimeEquals(mac, expected))
            throw new AuthenticationFailedException("Agent dùng sai mã lớp");

        await s.WriteAsync(Mac(masterKey, "T", nT, nS), ct);
        await s.FlushAsync(ct);

        var ch = new SecureChannel(s, Mac(masterKey, "t2s", nT, nS), Mac(masterKey, "s2t", nT, nS));
        return (ch, Json.Parse<AgentInfo>(info));
    }

    public static async Task<SecureChannel> ConnectAsAgentAsync(
        Stream s, byte[] masterKey, AgentInfo agentInfo, CancellationToken ct)
    {
        var hello = await ReadExactAsync(s, ProtocolInfo.Magic.Length + 16, ct);
        if (Encoding.ASCII.GetString(hello, 0, ProtocolInfo.Magic.Length) != ProtocolInfo.Magic)
            throw new InvalidDataException("Không phải máy giáo viên LopHoc");
        var nT = hello[ProtocolInfo.Magic.Length..];
        var nS = RandomNumberGenerator.GetBytes(16);
        var info = Json.Bytes(agentInfo);

        var buf = new byte[16 + 4 + info.Length + 32];
        nS.CopyTo(buf, 0);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(16), info.Length);
        info.CopyTo(buf, 20);
        Mac(masterKey, "A", nT, nS, info).CopyTo(buf, 20 + info.Length);
        await s.WriteAsync(buf, ct);
        await s.FlushAsync(ct);

        var teacherMac = await ReadExactAsync(s, 32, ct);
        if (!CryptographicOperations.FixedTimeEquals(teacherMac, Mac(masterKey, "T", nT, nS)))
            throw new AuthenticationFailedException("Máy giáo viên dùng sai mã lớp");

        return new SecureChannel(s, Mac(masterKey, "s2t", nT, nS), Mac(masterKey, "t2s", nT, nS));
    }

    static byte[] Mac(byte[] key, string label, params byte[][] parts)
    {
        using var h = new HMACSHA256(key);
        var l = Encoding.ASCII.GetBytes(label);
        h.TransformBlock(l, 0, l.Length, null, 0);
        foreach (var p in parts) h.TransformBlock(p, 0, p.Length, null, 0);
        h.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return h.Hash!;
    }

    // ---------------- Khung dữ liệu ----------------
    // [u32 độ dài (tag+ciphertext)] [tag 16] [ciphertext( type(1) | payload )]

    public async Task SendAsync(MsgType type, ReadOnlyMemory<byte> payload, CancellationToken ct = default)
    {
        var plainLen = 1 + payload.Length;
        if (plainLen + TagSize > MaxFrameBytes) throw new ArgumentException("Gói tin quá lớn");
        var frameLen = 4 + TagSize + plainLen;

        // Một bộ đệm mượn từ pool, mã hóa tại chỗ: tránh cấp phát 2 mảng lớn cho mỗi khung trình chiếu
        // (40 máy x vài khung/giây sẽ tạo hàng chục MB rác/giây trên Large Object Heap).
        var frame = ArrayPool<byte>.Shared.Rent(frameLen);
        try
        {
            frame[4 + TagSize] = (byte)type;
            payload.Span.CopyTo(frame.AsSpan(4 + TagSize + 1, payload.Length));

            await _writeLock.WaitAsync(ct);
            try
            {
                EncryptFrame(frame, plainLen, _txCounter++);
                await _stream.WriteAsync(frame.AsMemory(0, frameLen), ct);
                await _stream.FlushAsync(ct);
            }
            finally { _writeLock.Release(); }
        }
        finally { ArrayPool<byte>.Shared.Return(frame); }
    }

    /// <summary>Điền độ dài + tag và mã hóa tại chỗ phần [type|payload] đã đặt sẵn ở offset 4+TagSize.</summary>
    void EncryptFrame(byte[] frame, int plainLen, ulong counter)
    {
        Span<byte> nonce = stackalloc byte[NonceSize];
        nonce.Clear();
        BinaryPrimitives.WriteUInt64BigEndian(nonce[4..], counter);
        BinaryPrimitives.WriteUInt32LittleEndian(frame, (uint)(TagSize + plainLen));
        var body = frame.AsSpan(4 + TagSize, plainLen);
        _tx.Encrypt(nonce, body, body, frame.AsSpan(4, TagSize)); // plaintext và ciphertext trùng nhau hoàn toàn: được phép
    }

    public Task SendAsync(MsgType type, CancellationToken ct = default) => SendAsync(type, ReadOnlyMemory<byte>.Empty, ct);

    public Task SendJsonAsync<T>(MsgType type, T value, CancellationToken ct = default) => SendAsync(type, Json.Bytes(value), ct);

    /// <summary>Chỉ được gọi từ một luồng đọc duy nhất.</summary>
    public async Task<(MsgType Type, byte[] Payload)> ReceiveAsync(CancellationToken ct = default)
    {
        var len = BinaryPrimitives.ReadUInt32LittleEndian(await ReadExactAsync(_stream, 4, ct));
        if (len < TagSize + 1 || len > MaxFrameBytes) throw new InvalidDataException("Độ dài gói tin không hợp lệ");
        var data = await ReadExactAsync(_stream, (int)len, ct);
        var plain = new byte[len - TagSize];
        _rx.Decrypt(Nonce(_rxCounter++), data.AsSpan(TagSize), data.AsSpan(0, TagSize), plain); // ném lỗi nếu bị sửa
        return ((MsgType)plain[0], plain[1..]);
    }

    static byte[] Nonce(ulong counter)
    {
        var n = new byte[NonceSize];
        BinaryPrimitives.WriteUInt64BigEndian(n.AsSpan(4), counter);
        return n;
    }

    static async Task<byte[]> ReadExactAsync(Stream s, int count, CancellationToken ct)
    {
        var buf = new byte[count];
        await s.ReadExactlyAsync(buf, ct);
        return buf;
    }

    public void Dispose()
    {
        _tx.Dispose();
        _rx.Dispose();
        _stream.Dispose();
    }
}

public sealed class AuthenticationFailedException(string message) : Exception(message);
