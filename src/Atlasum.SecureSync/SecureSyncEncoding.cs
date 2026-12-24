using System.Text;

namespace Atlasum.SecureSync;

internal static class SecureSyncEncoding
{
    internal static byte[] EncodeDevice(DevicePublicIdentity identity)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write("ASYN-DEV1"u8);
        writer.Write(identity.DeviceId.ToByteArray());
        WriteFixed(writer, identity.GetSigningPublicKey());
        WriteFixed(writer, identity.GetAgreementPublicKey());
        return stream.ToArray();
    }

    internal static byte[] PairingPayload(
        Guid invitationId,
        byte[] codeHash,
        DevicePublicIdentity identity)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write("ASYN-PAIR1"u8);
        writer.Write(invitationId.ToByteArray());
        WriteFixed(writer, codeHash);
        WriteFixed(writer, EncodeDevice(identity));
        return stream.ToArray();
    }

    internal static byte[] PairingInvitationPayload(
        Guid invitationId,
        byte[] codeHash,
        byte[] codeProof,
        DevicePublicIdentity identity)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write("ASYN-PAIR2"u8);
        writer.Write(invitationId.ToByteArray());
        WriteFixed(writer, codeHash);
        WriteFixed(writer, codeProof);
        WriteFixed(writer, EncodeDevice(identity));
        return stream.ToArray();
    }

    internal static byte[] PairingResponsePayload(
        Guid invitationId,
        byte[] invitationHash,
        byte[] codeHash,
        byte[] codeProof,
        DevicePublicIdentity identity)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write("ASYN-RESPONSE1"u8);
        writer.Write(invitationId.ToByteArray());
        WriteFixed(writer, invitationHash);
        WriteFixed(writer, codeHash);
        WriteFixed(writer, codeProof);
        WriteFixed(writer, EncodeDevice(identity));
        return stream.ToArray();
    }

    internal static byte[] PairingProofData(
        byte[] invitationHash,
        DevicePublicIdentity identity) =>
        Concat(invitationHash, EncodeDevice(identity));

    internal static void WriteFixed(BinaryWriter writer, byte[] bytes)
    {
        writer.Write(bytes);
    }

    internal static byte[] Concat(params byte[][] values)
    {
        var result = new byte[values.Sum(value => value.Length)];
        var offset = 0;
        foreach (var value in values)
        {
            value.CopyTo(result, offset);
            offset += value.Length;
        }

        return result;
    }
}
