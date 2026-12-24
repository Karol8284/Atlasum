using System.Security.Cryptography;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace Atlasum.SecureSync;

internal static class SecureSyncCrypto
{
    internal const int KeyLength = 32;
    internal const int NonceLength = 12;
    internal const int TagLength = 16;

    internal static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
        RandomNumberGenerator.Fill(bytes);
        return bytes;
    }

    internal static byte[] Derive(byte[] sharedSecret, byte[] salt, byte[] info)
    {
        var hkdf = new HkdfBytesGenerator(new Sha256Digest());
        hkdf.Init(new HkdfParameters(sharedSecret, salt, info));
        var key = new byte[KeyLength];
        hkdf.GenerateBytes(key, 0, key.Length);
        return key;
    }

    internal static byte[] Encrypt(byte[] key, byte[] nonce, byte[] plaintext, byte[] aad)
    {
        var cipher = new GcmBlockCipher(new AesEngine());
        cipher.Init(true, new AeadParameters(new KeyParameter(key), TagLength * 8, nonce, aad));
        var result = new byte[cipher.GetOutputSize(plaintext.Length)];
        var length = cipher.ProcessBytes(plaintext, 0, plaintext.Length, result, 0);
        length += cipher.DoFinal(result, length);
        return length == result.Length ? result : result[..length];
    }

    internal static byte[] Decrypt(byte[] key, byte[] nonce, byte[] ciphertext, byte[] aad)
    {
        var cipher = new GcmBlockCipher(new AesEngine());
        cipher.Init(false, new AeadParameters(new KeyParameter(key), TagLength * 8, nonce, aad));
        var result = new byte[cipher.GetOutputSize(ciphertext.Length)];
        var length = cipher.ProcessBytes(ciphertext, 0, ciphertext.Length, result, 0);
        length += cipher.DoFinal(result, length);
        return length == result.Length ? result : result[..length];
    }

    internal static byte[] Sha256(byte[] bytes) => SHA256.HashData(bytes);
}
