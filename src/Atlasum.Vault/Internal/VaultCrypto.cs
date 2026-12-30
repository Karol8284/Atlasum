using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;

namespace Atlasum.Vault.Internal;

internal static class VaultCrypto
{
    internal const int KeyLength = 32;
    internal const int NonceLength = 12;
    internal const int TagLength = 16;
    internal const int SaltLength = 16;
    internal const int MemoryKiB = 64 * 1024;
    internal const int Iterations = 3;
    internal const int Parallelism = 1;

    internal static byte[] NormalizePassword(ReadOnlyMemory<char> password)
    {
        var value = password.Span.ToString();
        var normalized = value.Normalize(NormalizationForm.FormC);
        var distinct = normalized.Distinct().Count();
        if (normalized.Length < 20 || distinct < 12 || Encoding.UTF8.GetByteCount(normalized) > 1024)
        {
            throw new ArgumentException(
                "The password must contain at least 20 characters, 12 distinct characters, and no more than 1024 UTF-8 bytes.",
                nameof(password));
        }

        return Encoding.UTF8.GetBytes(normalized);
    }

    internal static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
        RandomNumberGenerator.Fill(bytes);
        return bytes;
    }

    internal static byte[] DeriveKey(byte[] secret, VaultWrapper wrapper)
    {
        var parameters = new Argon2Parameters.Builder(Argon2Parameters.Argon2id)
            .WithVersion(Argon2Parameters.Version13)
            .WithSalt(wrapper.Salt)
            .WithMemoryAsKB(wrapper.MemoryKiB)
            .WithIterations(wrapper.Iterations)
            .WithParallelism(wrapper.Parallelism)
            .Build();

        var generator = new Argon2BytesGenerator();
        generator.Init(parameters);
        var key = new byte[KeyLength];
        generator.GenerateBytes(secret, key);
        return key;
    }

    internal static byte[] Encrypt(byte[] key, byte[] nonce, byte[] plaintext, byte[] associatedData)
    {
        var output = new byte[plaintext.Length + TagLength];
        using var cipher = new AesGcm(key, TagLength);
        cipher.Encrypt(
            nonce,
            plaintext,
            output.AsSpan(0, plaintext.Length),
            output.AsSpan(plaintext.Length, TagLength),
            associatedData);
        return output;
    }

    internal static byte[] Decrypt(byte[] key, byte[] nonce, byte[] ciphertext, byte[] associatedData)
    {
        if (ciphertext.Length < TagLength)
        {
            throw new InvalidCipherTextException("The ciphertext is shorter than its authentication tag.");
        }

        var plaintextLength = ciphertext.Length - TagLength;
        var plaintext = new byte[plaintextLength];
        try
        {
            using var cipher = new AesGcm(key, TagLength);
            cipher.Decrypt(
                nonce,
                ciphertext.AsSpan(0, plaintextLength),
                ciphertext.AsSpan(plaintextLength, TagLength),
                plaintext,
                associatedData);
            return plaintext;
        }
        catch (AuthenticationTagMismatchException)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new InvalidCipherTextException("The ciphertext authentication tag is invalid.");
        }
    }

    internal static byte[] Sha256(byte[] data) => SHA256.HashData(data);

    internal static byte[] HexToBytes(string hex)
    {
        if (hex.Length != 64)
        {
            throw new ArgumentException("The recovery token must contain exactly 64 hexadecimal characters.", nameof(hex));
        }

        try
        {
            return Convert.FromHexString(hex);
        }
        catch (FormatException exception)
        {
            throw new ArgumentException("The recovery token is not valid hexadecimal data.", nameof(hex), exception);
        }
    }
}
