using Atlasum.Vault;
using Atlasum.Vault.Internal;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace Atlasum.Vault.Tests;

public sealed class VaultCryptoCompatibilityTests
{
    [Fact]
    public void Open_ShouldReadVaultWrittenByPreviousImplementation()
    {
        const string password = "correct-horse-battery-9 staple!";
        var root = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "previous.vault");
            File.WriteAllBytes(path, Convert.FromBase64String(
                "QVRMU1ZMVDEBAAAAAVp2CFKnDZdMrnRdfzsqvrsCAAAAAAAAAAEAAAAAAAAA7yxISR6+r0NdmgYwdQAAACl04n5fr9ZLpZ1moWxG79UBAQAAAAAAAAAAAAEAAwAAAAEAAABHsBQfjAGqcEyUqXoaDe2QCfQ+ZWRu64GMeQAYMAAAAH0/TkJ37SPkCdYP5bOTiRzx7ouxRm9pljM3oEZ3lokt2MzgXe2kNXmQ2aMa9NcD/XUAAAAUjSBYXg2oTIz5l5YrtUu/AgEAAAAAAAAAAAABAAMAAAABAAAAqO7RuqOCtvQc1NOaKSBnc3L/kuIUlnlW6p/rNzAAAAD1HhliC7EXmVW1qNRUQvOyfrc9+XV1fIJ6eFYUDPj7GbGssOi86pMxA0jf001aghdhIjUpg+DaYs7vbmqHPckh2REZd6c4FR3qsdenQAAAAK8T7dbdX1t/6E+Fsjhh+u6luRg3qSU0evTkpinIXOpgZlUePWnzyXmJVRHaP+esD8QHmrSWKgOKaDpSAvQfEIM="));

            using var session = VaultStore.Open(path, password.AsMemory());
            Assert.Equal("synthetic legacy payload"u8.ToArray(), session.Read("legacy-entry"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(1024)]
    public void Encrypt_ShouldMatchBouncyCastleByteForByte(int plaintextLength)
    {
        var key = Enumerable.Range(0, VaultCrypto.KeyLength).Select(value => (byte)value).ToArray();
        var nonce = Enumerable.Range(0, VaultCrypto.NonceLength).Select(value => (byte)(value + 32)).ToArray();
        var plaintext = Enumerable.Range(0, plaintextLength).Select(value => (byte)value).ToArray();
        byte[] associatedData = [4, 8, 15, 16, 23, 42];

        var expected = EncryptWithBouncyCastle(key, nonce, plaintext, associatedData);
        var actual = VaultCrypto.Encrypt(key, nonce, plaintext, associatedData);

        Assert.Equal(expected, actual);
        Assert.Equal(plaintext, VaultCrypto.Decrypt(key, nonce, actual, associatedData));
    }

    [Fact]
    public void Decrypt_ShouldThrowInvalidCipherText_WhenAnyByteChanges()
    {
        var key = Enumerable.Range(0, VaultCrypto.KeyLength).Select(value => (byte)value).ToArray();
        var nonce = Enumerable.Range(0, VaultCrypto.NonceLength).Select(value => (byte)(value + 32)).ToArray();
        byte[] associatedData = [4, 8, 15, 16, 23, 42];
        var ciphertext = VaultCrypto.Encrypt(key, nonce, "authenticated payload"u8.ToArray(), associatedData);

        for (var index = 0; index < ciphertext.Length; index++)
        {
            var modified = ciphertext.ToArray();
            modified[index] ^= 0x01;
            Assert.Throws<InvalidCipherTextException>(
                () => VaultCrypto.Decrypt(key, nonce, modified, associatedData));
        }

        foreach (var length in new[] { 0, 1, VaultCrypto.TagLength - 1 })
        {
            Assert.Throws<InvalidCipherTextException>(
                () => VaultCrypto.Decrypt(key, nonce, new byte[length], associatedData));
        }
    }

    private static byte[] EncryptWithBouncyCastle(byte[] key, byte[] nonce, byte[] plaintext, byte[] associatedData)
    {
        var cipher = new GcmBlockCipher(new AesEngine());
        cipher.Init(true, new AeadParameters(new KeyParameter(key), VaultCrypto.TagLength * 8, nonce, associatedData));
        var output = new byte[cipher.GetOutputSize(plaintext.Length)];
        var length = cipher.ProcessBytes(plaintext, 0, plaintext.Length, output, 0);
        length += cipher.DoFinal(output, length);
        return length == output.Length ? output : output[..length];
    }
}
