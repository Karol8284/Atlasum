using System.Text;

namespace Atlasum.Vault.Internal;

internal static class VaultBinaryCodec
{
    private static readonly byte[] Magic = "ATLSVLT1"u8.ToArray();
    private const ushort MajorVersion = 1;
    private const ushort MinorVersion = 0;
    private const byte SuiteVersion = 1;
    private const int MaximumWrapperLength = 1024;
    private const int MaximumPayloadLength = 256 * 1024 * 1024;
    internal const int MaximumFileLength = MaximumPayloadLength + (2 * MaximumWrapperLength) + 512;

    internal static byte[] Serialize(
        Guid vaultId,
        ulong generation,
        ulong dataEpoch,
        VaultWrapper passwordWrapper,
        VaultWrapper recoveryWrapper,
        byte[] catalogNonce,
        byte[] catalogTag,
        byte[] payloadNonce,
        byte[] payload)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            WriteHeaderPrefix(writer, vaultId, generation, dataEpoch);
            WriteFixed(writer, catalogNonce, VaultCrypto.NonceLength, "catalog nonce");
            WriteBlob(writer, Serialize(passwordWrapper), MaximumWrapperLength, "password wrapper");
            WriteBlob(writer, Serialize(recoveryWrapper), MaximumWrapperLength, "recovery wrapper");
            WriteFixed(writer, catalogTag, VaultCrypto.TagLength, "catalog tag");
            WriteFixed(writer, payloadNonce, VaultCrypto.NonceLength, "payload nonce");
            WriteBlob(writer, payload, MaximumPayloadLength, "payload");
        }

        return stream.ToArray();
    }

    internal static Guid ReadVaultId(Stream stream)
    {
        if (stream.Length > MaximumFileLength)
        {
            throw new VaultCorruptedException("The vault exceeds the supported V1 size limit.");
        }

        try
        {
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            if (!ReadExact(reader, Magic.Length, "magic").SequenceEqual(Magic))
            {
                throw new VaultCorruptedException("The selected file is not an Atlasum Vault V1 file.");
            }

            var major = reader.ReadUInt16();
            var minor = reader.ReadUInt16();
            var suite = reader.ReadByte();
            if (major != MajorVersion || minor != MinorVersion || suite != SuiteVersion)
            {
                throw new VaultUnavailableException("The vault format or cryptographic suite is unsupported.");
            }

            var vaultId = new Guid(ReadExact(reader, 16, "Vault ID"));
            if (vaultId == Guid.Empty)
            {
                throw new VaultCorruptedException("The vault header does not contain a stable Vault ID.");
            }

            reader.ReadUInt64();
            reader.ReadUInt64();
            ReadExact(reader, VaultCrypto.NonceLength, "catalog nonce");
            var passwordWrapper = ParseWrapper(ReadBlob(reader, MaximumWrapperLength, "password wrapper"));
            var recoveryWrapper = ParseWrapper(ReadBlob(reader, MaximumWrapperLength, "recovery wrapper"));
            if (passwordWrapper.Type != VaultWrapperType.Password ||
                recoveryWrapper.Type != VaultWrapperType.Recovery ||
                passwordWrapper.Id == recoveryWrapper.Id)
            {
                throw new VaultCorruptedException("The wrapper catalog contains invalid or duplicate entries.");
            }

            ReadExact(reader, VaultCrypto.TagLength, "catalog tag");
            ReadExact(reader, VaultCrypto.NonceLength, "payload nonce");
            var payloadLength = reader.ReadInt32();
            if (payloadLength < 0 || payloadLength > MaximumPayloadLength ||
                stream.Length - stream.Position != payloadLength)
            {
                throw new VaultCorruptedException("The payload length is invalid or the vault contains trailing data.");
            }

            return vaultId;
        }
        catch (VaultException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is EndOfStreamException or IOException or ArgumentException or OverflowException)
        {
            throw new VaultCorruptedException("The vault header could not be parsed safely.", exception);
        }
    }

    internal static VaultFile Parse(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length > MaximumFileLength)
        {
            throw new VaultCorruptedException("The vault exceeds the supported V1 size limit.");
        }

        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = new BinaryReader(stream, Encoding.UTF8);
            var magic = reader.ReadBytes(Magic.Length);
            if (!magic.SequenceEqual(Magic))
            {
                throw new VaultCorruptedException("The selected file is not an Atlasum Vault V1 file.");
            }

            var major = reader.ReadUInt16();
            var minor = reader.ReadUInt16();
            var suite = reader.ReadByte();
            if (major > MajorVersion)
            {
                throw new VaultUnavailableException("The vault format requires a newer Atlasum Vault reader.");
            }

            if (major != MajorVersion || minor != MinorVersion || suite != SuiteVersion)
            {
                throw new VaultUnavailableException("The vault format or cryptographic suite is unsupported.");
            }

            var vaultId = new Guid(reader.ReadBytes(16));
            var generation = reader.ReadUInt64();
            var dataEpoch = reader.ReadUInt64();
            var catalogNonce = ReadExact(reader, VaultCrypto.NonceLength, "catalog nonce");
            var passwordWrapperBytes = ReadBlob(reader, MaximumWrapperLength, "password wrapper");
            var recoveryWrapperBytes = ReadBlob(reader, MaximumWrapperLength, "recovery wrapper");
            var passwordWrapper = ParseWrapper(passwordWrapperBytes);
            var recoveryWrapper = ParseWrapper(recoveryWrapperBytes);

            if (passwordWrapper.Type != VaultWrapperType.Password ||
                recoveryWrapper.Type != VaultWrapperType.Recovery ||
                passwordWrapper.Id == recoveryWrapper.Id)
            {
                throw new VaultCorruptedException("The wrapper catalog contains invalid or duplicate entries.");
            }

            var catalogTag = ReadExact(reader, VaultCrypto.TagLength, "catalog tag");
            var payloadNonce = ReadExact(reader, VaultCrypto.NonceLength, "payload nonce");
            var payload = ReadBlob(reader, MaximumPayloadLength, "payload");
            if (stream.Position != stream.Length)
            {
                throw new VaultCorruptedException("The vault contains trailing or unrecognized data.");
            }

            return new VaultFile
            {
                VaultId = vaultId,
                Generation = generation,
                DataEpoch = dataEpoch,
                CatalogNonce = catalogNonce,
                PasswordWrapperBytes = passwordWrapperBytes,
                PasswordWrapper = passwordWrapper,
                RecoveryWrapperBytes = recoveryWrapperBytes,
                RecoveryWrapper = recoveryWrapper,
                CatalogTag = catalogTag,
                PayloadNonce = payloadNonce,
                Payload = payload
            };
        }
        catch (VaultException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is EndOfStreamException
            or IOException
            or ArgumentException
            or OverflowException)
        {
            throw new VaultCorruptedException("The vault format could not be parsed safely.", exception);
        }
    }

    internal static byte[] Serialize(VaultWrapper wrapper)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(wrapper.Id.ToByteArray());
            writer.Write((byte)wrapper.Type);
            writer.Write(wrapper.Epoch);
            writer.Write(wrapper.MemoryKiB);
            writer.Write(wrapper.Iterations);
            writer.Write(wrapper.Parallelism);
            WriteFixed(writer, wrapper.Salt, VaultCrypto.SaltLength, "wrapper salt");
            WriteFixed(writer, wrapper.Nonce, VaultCrypto.NonceLength, "wrapper nonce");
            WriteBlob(writer, wrapper.EncryptedKey, VaultCrypto.KeyLength + VaultCrypto.TagLength, "wrapped key");
        }

        return stream.ToArray();
    }

    internal static byte[] BuildHeaderData(VaultFile file) =>
        BuildHeaderData(file.VaultId, file.Generation, file.DataEpoch);

    internal static byte[] BuildHeaderData(Guid vaultId, ulong generation, ulong dataEpoch)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            WriteHeaderPrefix(writer, vaultId, generation, dataEpoch);
        }

        return stream.ToArray();
    }

    internal static byte[] BuildWrapperAssociatedData(VaultFile file, VaultWrapper wrapper) =>
        BuildWrapperAssociatedData(file.VaultId, file.DataEpoch, wrapper);

    internal static byte[] BuildWrapperAssociatedData(Guid vaultId, ulong dataEpoch, VaultWrapper wrapper)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write("VLT-WRAP1"u8);
            writer.Write(vaultId.ToByteArray());
            writer.Write(dataEpoch);
            writer.Write(SuiteVersion);
            writer.Write((byte)wrapper.Type);
            writer.Write(wrapper.Id.ToByteArray());
            writer.Write(wrapper.Epoch);
            writer.Write(wrapper.MemoryKiB);
            writer.Write(wrapper.Iterations);
            writer.Write(wrapper.Parallelism);
            WriteFixed(writer, wrapper.Salt, VaultCrypto.SaltLength, "wrapper salt");
            WriteFixed(writer, wrapper.Nonce, VaultCrypto.NonceLength, "wrapper nonce");
        }

        return stream.ToArray();
    }

    internal static byte[] BuildCatalogAssociatedData(VaultFile file)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write("VLT-CAT1"u8);
            WriteFixed(writer, BuildHeaderData(file), BuildHeaderData(file).Length, "header");
            writer.Write(file.PasswordWrapper.Id.ToByteArray());
            writer.Write(file.PasswordWrapper.Epoch);
            WriteFixed(writer, VaultCrypto.Sha256(file.PasswordWrapperBytes), 32, "password wrapper digest");
            writer.Write(file.RecoveryWrapper.Id.ToByteArray());
            writer.Write(file.RecoveryWrapper.Epoch);
            WriteFixed(writer, VaultCrypto.Sha256(file.RecoveryWrapperBytes), 32, "recovery wrapper digest");
            WriteFixed(writer, file.PayloadNonce, VaultCrypto.NonceLength, "payload nonce");
            writer.Write(file.Payload.Length);
            WriteFixed(writer, VaultCrypto.Sha256(file.Payload), 32, "payload digest");
        }

        return stream.ToArray();
    }

    internal static byte[] BuildCatalogAssociatedData(
        Guid vaultId,
        ulong generation,
        ulong dataEpoch,
        VaultWrapper passwordWrapper,
        VaultWrapper recoveryWrapper,
        byte[] passwordWrapperBytes,
        byte[] recoveryWrapperBytes,
        byte[] payloadNonce,
        byte[] payload)
    {
        var file = new VaultFile
        {
            VaultId = vaultId,
            Generation = generation,
            DataEpoch = dataEpoch,
            CatalogNonce = [],
            PasswordWrapperBytes = passwordWrapperBytes,
            PasswordWrapper = passwordWrapper,
            RecoveryWrapperBytes = recoveryWrapperBytes,
            RecoveryWrapper = recoveryWrapper,
            CatalogTag = [],
            PayloadNonce = payloadNonce,
            Payload = payload
        };
        return BuildCatalogAssociatedData(file);
    }

    internal static byte[] BuildPayloadAssociatedData(Guid vaultId, ulong dataEpoch)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write("VLT-DATA1"u8);
            writer.Write(vaultId.ToByteArray());
            writer.Write(dataEpoch);
            writer.Write(SuiteVersion);
        }

        return stream.ToArray();
    }

    private static VaultWrapper ParseWrapper(byte[] bytes)
    {
        try
        {
            using var reader = new BinaryReader(new MemoryStream(bytes, writable: false), Encoding.UTF8);
            var id = new Guid(reader.ReadBytes(16));
            var type = (VaultWrapperType)reader.ReadByte();
            var epoch = reader.ReadUInt64();
            var memoryKiB = reader.ReadInt32();
            var iterations = reader.ReadInt32();
            var parallelism = reader.ReadInt32();
            if (memoryKiB is < (32 * 1024) or > (1024 * 1024) ||
                iterations is < 2 or > 10 ||
                parallelism is < 1 or > 4)
            {
                throw new VaultCorruptedException("The vault KDF profile is outside the supported V1 limits.");
            }

            var salt = ReadExact(reader, VaultCrypto.SaltLength, "wrapper salt");
            var nonce = ReadExact(reader, VaultCrypto.NonceLength, "wrapper nonce");
            var encryptedKey = ReadBlob(reader, VaultCrypto.KeyLength + VaultCrypto.TagLength, "wrapped key");
            if (encryptedKey.Length != VaultCrypto.KeyLength + VaultCrypto.TagLength)
            {
                throw new VaultCorruptedException("The wrapped key has an invalid length.");
            }

            if (reader.BaseStream.Position != reader.BaseStream.Length)
            {
                throw new VaultCorruptedException("The wrapper contains trailing data.");
            }

            return new VaultWrapper
            {
                Id = id,
                Type = type,
                Epoch = epoch,
                Salt = salt,
                MemoryKiB = memoryKiB,
                Iterations = iterations,
                Parallelism = parallelism,
                Nonce = nonce,
                EncryptedKey = encryptedKey
            };
        }
        catch (VaultException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is EndOfStreamException
            or IOException
            or ArgumentException)
        {
            throw new VaultCorruptedException("A wrapper could not be parsed safely.", exception);
        }
    }

    private static void WriteHeaderPrefix(BinaryWriter writer, Guid vaultId, ulong generation, ulong dataEpoch)
    {
        writer.Write(Magic);
        writer.Write(MajorVersion);
        writer.Write(MinorVersion);
        writer.Write(SuiteVersion);
        writer.Write(vaultId.ToByteArray());
        writer.Write(generation);
        writer.Write(dataEpoch);
    }

    private static void WriteBlob(BinaryWriter writer, byte[] bytes, int maximumLength, string name)
    {
        if (bytes.Length > maximumLength)
        {
            throw new ArgumentException($"The {name} exceeds the supported V1 size limit.", name);
        }

        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static void WriteFixed(BinaryWriter writer, byte[] bytes, int expectedLength, string name)
    {
        if (bytes.Length != expectedLength)
        {
            throw new ArgumentException($"The {name} must contain exactly {expectedLength} bytes.", name);
        }

        writer.Write(bytes);
    }

    private static byte[] ReadBlob(BinaryReader reader, int maximumLength, string name)
    {
        var length = reader.ReadInt32();
        if (length < 0 || length > maximumLength)
        {
            throw new VaultCorruptedException($"The {name} length is invalid.");
        }

        return ReadExact(reader, length, name);
    }

    private static byte[] ReadExact(BinaryReader reader, int length, string name)
    {
        var bytes = reader.ReadBytes(length);
        if (bytes.Length != length)
        {
            throw new VaultCorruptedException($"The {name} is truncated.");
        }

        return bytes;
    }
}
