using System.Text;

namespace Atlasum.SecureSync;

internal static class SyncPackageEncoding
{
    internal static byte[] ManifestAad(SyncManifest manifest)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write("ASYN-MAN1"u8);
            writer.Write(manifest.PackageId.ToByteArray());
            writer.Write(manifest.CommitId.ToByteArray());
            WriteString(writer, manifest.ObjectId);
            writer.Write(manifest.OriginDeviceId.ToByteArray());
            writer.Write(manifest.Version);
            writer.Write(manifest.BaseVersion);
            writer.Write(manifest.PlaintextLength);
            SecureSyncEncoding.WriteFixed(writer, manifest.PlaintextHash);

            writer.Write(manifest.Recipients.Count);
            foreach (var recipient in manifest.Recipients.OrderBy(item => item.RecipientDeviceId))
            {
                writer.Write(recipient.RecipientDeviceId.ToByteArray());
                SecureSyncEncoding.WriteFixed(writer, recipient.EphemeralPublicKey);
                SecureSyncEncoding.WriteFixed(writer, recipient.Salt);
                SecureSyncEncoding.WriteFixed(writer, recipient.Nonce);
                writer.Write(recipient.WrappedKey.Length);
                SecureSyncEncoding.WriteFixed(writer, recipient.WrappedKey);
            }

            writer.Write(manifest.Chunks.Count);
            foreach (var chunk in manifest.Chunks.OrderBy(item => item.Index))
            {
                writer.Write(chunk.Index);
                writer.Write(chunk.CiphertextLength);
                SecureSyncEncoding.WriteFixed(writer, chunk.Nonce);
                SecureSyncEncoding.WriteFixed(writer, chunk.CiphertextHash);
            }
        }

        return stream.ToArray();
    }

    internal static byte[] RecipientAad(
        Guid packageId,
        string objectId,
        long version,
        Guid originDeviceId,
        Guid recipientDeviceId,
        byte[] ephemeralPublicKey,
        byte[] salt)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write("ASYN-WRAP1"u8);
        writer.Write(packageId.ToByteArray());
        WriteString(writer, objectId);
        writer.Write(version);
        writer.Write(originDeviceId.ToByteArray());
        writer.Write(recipientDeviceId.ToByteArray());
        SecureSyncEncoding.WriteFixed(writer, ephemeralPublicKey);
        SecureSyncEncoding.WriteFixed(writer, salt);
        return stream.ToArray();
    }

    internal static byte[] ChunkAad(
        Guid packageId,
        string objectId,
        long version,
        int chunkIndex,
        int chunkCount,
        Guid originDeviceId)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write("ASYN-CHUNK1"u8);
        writer.Write(packageId.ToByteArray());
        WriteString(writer, objectId);
        writer.Write(version);
        writer.Write(originDeviceId.ToByteArray());
        writer.Write(chunkIndex);
        writer.Write(chunkCount);
        return stream.ToArray();
    }

    internal static byte[] KeyInfo(
        Guid packageId,
        string objectId,
        long version,
        Guid originDeviceId,
        Guid recipientDeviceId)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write("ASYN-HKDF1"u8);
        writer.Write(packageId.ToByteArray());
        WriteString(writer, objectId);
        writer.Write(version);
        writer.Write(originDeviceId.ToByteArray());
        writer.Write(recipientDeviceId.ToByteArray());
        return stream.ToArray();
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("An opaque SecureSync identifier cannot be blank.", nameof(value));
        }

        var bytes = Encoding.UTF8.GetBytes(value);
        if (bytes.Length > 1024)
        {
            throw new ArgumentException("The SecureSync identifier exceeds 1024 UTF-8 bytes.", nameof(value));
        }

        writer.Write(bytes.Length);
        writer.Write(bytes);
    }
}
