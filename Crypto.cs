using System.Security.Cryptography;

namespace FileCommander;

/// <summary>
/// File encryption with a password: AES-256-CBC, HMAC-SHA256 over everything before it (encrypt-then-MAC),
/// key derived from the password with PBKDF2-SHA256.
/// Format: "FCENC" 0x01 | salt (16) | iv (16) | ciphertext | HMAC-SHA256 (32).
/// The MAC is checked before any plaintext is written, so a wrong password or a damaged file
/// never produces output.
/// </summary>
public static class FileCrypto
{
    public const string Extension = ".enc";
    public const int HeaderLength = 6 + 16 + 16;
    public const int MacLength = 32;

    static readonly byte[] Magic = { (byte)'F', (byte)'C', (byte)'E', (byte)'N', (byte)'C', 1 };
    const int Iterations = 200_000;

    /// <summary>Encrypts <paramref name="input"/> into <paramref name="output"/>. <paramref name="progress"/> gets each chunk size (it may throw to cancel).</summary>
    public static void Encrypt(Stream input, Stream output, string password, Action<int> progress = null)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] iv = RandomNumberGenerator.GetBytes(16);
        var (encKey, macKey) = DeriveKeys(password, salt);

        byte[] header = new byte[HeaderLength];
        Magic.CopyTo(header, 0);
        salt.CopyTo(header, 6);
        iv.CopyTo(header, 22);
        output.Write(header);

        using var mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, macKey);
        mac.AppendData(header);
        using var aes = CreateAes(encKey, iv);
        var tee = new HashingWriteStream(output, mac);     // does not own output
        using (var cs = new CryptoStream(tee, aes.CreateEncryptor(), CryptoStreamMode.Write, leaveOpen: true))
            Copy(input, cs, progress);                       // disposing cs writes the final padding block
        output.Write(mac.GetHashAndReset());
    }

    /// <summary>Decrypts <paramref name="input"/> into <paramref name="output"/>. Throws InvalidDataException on a wrong password or damaged data.</summary>
    public static void Decrypt(Stream input, Stream output, string password, Action<int> progress = null)
    {
        long len = input.Length;
        if (len < HeaderLength + MacLength) throw new InvalidDataException(Tr("Not an encrypted file."));

        byte[] header = new byte[HeaderLength];
        input.Position = 0;
        input.ReadExactly(header);
        if (!header.AsSpan(0, Magic.Length).SequenceEqual(Magic)) throw new InvalidDataException(Tr("Not an encrypted file."));
        byte[] salt = header[6..22];
        byte[] iv = header[22..38];
        var (encKey, macKey) = DeriveKeys(password, salt);
        long macPos = len - MacLength;

        // 1) verify the MAC over header and ciphertext before producing any output
        using (var mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, macKey))
        {
            input.Position = 0;
            var buf = new byte[1 << 20];
            long left = macPos;
            while (left > 0)
            {
                int n = input.Read(buf, 0, (int)Math.Min(buf.Length, left));
                if (n <= 0) throw new InvalidDataException(Tr("Wrong password or damaged file."));
                mac.AppendData(buf, 0, n);
                left -= n;
            }
            byte[] stored = new byte[MacLength];
            input.ReadExactly(stored);
            if (!CryptographicOperations.FixedTimeEquals(mac.GetHashAndReset(), stored))
                throw new InvalidDataException(Tr("Wrong password or damaged file."));
        }

        // 2) decrypt the ciphertext
        input.Position = HeaderLength;
        using var segment = new SegmentStream(input, macPos - HeaderLength);
        using var aes = CreateAes(encKey, iv);
        using var dec = new CryptoStream(segment, aes.CreateDecryptor(), CryptoStreamMode.Read, leaveOpen: true);
        try { Copy(dec, output, progress); }
        catch (CryptographicException) { throw new InvalidDataException(Tr("Wrong password or damaged file.")); }
    }

    static (byte[] EncKey, byte[] MacKey) DeriveKeys(string password, byte[] salt)
    {
        byte[] k = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 64);
        return (k[..32], k[32..]);
    }

    static Aes CreateAes(byte[] key, byte[] iv)
    {
        var aes = Aes.Create();
        aes.KeySize = 256;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.Key = key;
        aes.IV = iv;
        return aes;
    }

    static void Copy(Stream src, Stream dst, Action<int> progress)
    {
        var buf = new byte[1 << 20];
        int n;
        while ((n = src.Read(buf, 0, buf.Length)) > 0)
        {
            dst.Write(buf, 0, n);
            progress?.Invoke(n);
        }
    }

    /// <summary>Write-only stream that feeds every written byte into an HMAC. Does not close the inner stream.</summary>
    sealed class HashingWriteStream : Stream
    {
        readonly Stream inner;
        readonly IncrementalHash mac;

        public HashingWriteStream(Stream inner, IncrementalHash mac) { this.inner = inner; this.mac = mac; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
            mac.AppendData(buffer, offset, count);
        }
    }

    /// <summary>Read-only view of the next <c>length</c> bytes of a stream (the ciphertext, without the trailing MAC).</summary>
    sealed class SegmentStream : Stream
    {
        readonly Stream inner;
        long left;

        public SegmentStream(Stream inner, long length) { this.inner = inner; left = length; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (left <= 0) return 0;
            int n = inner.Read(buffer, offset, (int)Math.Min(count, left));
            left -= n;
            return n;
        }
    }
}
