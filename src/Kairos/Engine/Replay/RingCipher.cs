using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Kairos.Engine.Replay;

/// <summary>
/// AES-256 in counter mode over a ring's logical positions: the byte at position P is XORed with the key stream of the
/// counter block nonce || P / 16 (each 8 bytes, big-endian), so any range is encrypted or decrypted on its own, in place.
/// A ring's positions only grow, so no key stream is used twice under one key; every ring has a key of its own, in RAM.
/// Safe from several threads at once (the writer and a save).
/// </summary>
internal sealed class RingCipher
{
    /// <summary>The key (32 bytes) and the nonce (8).</summary>
    public const int SecretBytes = 40;
    /// <summary>Key stream made this many bytes at a time.</summary>
    const int Chunk = 64 * 1024;

    readonly byte[] _key;
    readonly ulong _nonce;

    public RingCipher() : this(RandomNumberGenerator.GetBytes(SecretBytes)) { }

    /// <param name="secret">The key and the nonce, as <see cref="Secret"/> gives them.</param>
    public RingCipher(ReadOnlySpan<byte> secret)
    {
        if (secret.Length != SecretBytes)
            throw new ArgumentException($"a ring's key is {SecretBytes} bytes", nameof(secret));
        _key = secret[..32].ToArray();
        _nonce = BinaryPrimitives.ReadUInt64BigEndian(secret[32..]);
    }

    /// <summary>The ring's own number (its nonce, random, not secret in counter mode): what ties its key, meta and journal together.</summary>
    public long Id => (long)_nonce;

    /// <summary>The key and the nonce (what a recovery after a crash needs).</summary>
    public byte[] Secret()
    {
        var secret = new byte[SecretBytes];
        _key.CopyTo(secret, 0);
        BinaryPrimitives.WriteUInt64BigEndian(secret.AsSpan(32), _nonce);
        return secret;
    }

    /// <summary>Encrypts or decrypts <paramref name="data"/>, the bytes at logical <paramref name="pos"/> on.</summary>
    public void Apply(long pos, Span<byte> data)
    {
        if (data.IsEmpty)
            return;
        using var aes = Aes.Create(); // one each call: an Aes is not for two threads
        aes.Key = _key;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(2 * Chunk);
        try
        {
            var counters = buffer.AsSpan(0, Chunk);
            var stream = buffer.AsSpan(Chunk, Chunk);
            // Counter blocks as two 8-byte words, big-endian: the nonce once (the key stream goes elsewhere), then each count.
            var words = MemoryMarshal.Cast<byte, ulong>(counters);
            ulong nonce = BigEndian(_nonce);
            for (int i = 0; i < words.Length; i += 2)
                words[i] = nonce;
            ulong block = (ulong)(pos / 16);
            int skip = (int)(pos % 16);
            while (!data.IsEmpty)
            {
                int bytes = (int)Math.Min(Chunk, (skip + (long)data.Length + 15) / 16 * 16);
                for (int i = 1; i < bytes / 8; i += 2)
                    words[i] = BigEndian(block++);
                aes.EncryptEcb(counters[..bytes], stream, PaddingMode.None);
                int n = Math.Min(data.Length, bytes - skip);
                Xor(data[..n], stream.Slice(skip, n));
                data = data[n..];
                skip = 0;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>A word that, stored as it is, holds <paramref name="value"/>'s big-endian bytes.</summary>
    static ulong BigEndian(ulong value) => BitConverter.IsLittleEndian ? BinaryPrimitives.ReverseEndianness(value) : value;

    static void Xor(Span<byte> data, ReadOnlySpan<byte> stream)
    {
        var wide = MemoryMarshal.Cast<byte, Vector<byte>>(data);
        var keys = MemoryMarshal.Cast<byte, Vector<byte>>(stream);
        for (int i = 0; i < wide.Length; i++)
            wide[i] ^= keys[i];
        for (int i = wide.Length * Vector<byte>.Count; i < data.Length; i++)
            data[i] ^= stream[i];
    }
}
