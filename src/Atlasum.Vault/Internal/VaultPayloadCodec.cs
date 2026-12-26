using System.Security.Cryptography;
using System.Text;

namespace Atlasum.Vault.Internal;

internal static class VaultPayloadCodec
{
    private const int MaximumEntryCount = 10_000;
    private const int MaximumMediaCount = 10_000;
    private const int MaximumNameLength = 1024;
    private const int MaximumContentLength = 64 * 1024 * 1024;
    private const int MaximumManifestLength = 256 * 1024 * 1024;
    private const ushort MediaManifestVersion = 1;
    private static readonly byte[] MediaManifestMagic = "ATLSMED1"u8.ToArray();

    internal static byte[] Serialize(IReadOnlyDictionary<string, byte[]> entries)
    {
        var document = new VaultDocument();
        foreach (var entry in entries)
        {
            document.Entries.Add(entry.Key, entry.Value);
        }

        return Serialize(document);
    }

    internal static byte[] Serialize(VaultDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Entries.Count > MaximumEntryCount)
        {
            throw new ArgumentException(
                "The vault entry count exceeds the supported V1 limit.",
                nameof(document));
        }

        using var stream = new MemoryStream();
        try
        {
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            {
                if (document.MediaObjects.Count > 0)
                {
                    if (document.MediaObjects.Count > MaximumMediaCount)
                    {
                        throw new ArgumentException(
                            "The vault media count exceeds the supported manifest limit.",
                            nameof(document));
                    }

                    writer.Write(MediaManifestMagic);
                    writer.Write(MediaManifestVersion);
                }

                writer.Write(document.Entries.Count);
                foreach (var (name, content) in document.Entries.OrderBy(item => item.Key, StringComparer.Ordinal))
                {
                    ValidateName(name);
                    if (content.Length > MaximumContentLength)
                    {
                        throw new ArgumentException(
                            $"The entry '{name}' exceeds the supported V1 size limit.",
                            nameof(document));
                    }

                    var nameBytes = Encoding.UTF8.GetBytes(name);
                    writer.Write(nameBytes.Length);
                    writer.Write(nameBytes);
                    writer.Write(content.Length);
                    writer.Write(content);
                    if (stream.Length > MaximumManifestLength)
                    {
                        throw new ArgumentException(
                            "The aggregate vault content exceeds the supported V1 size limit.",
                            nameof(document));
                    }
                }

                if (document.MediaObjects.Count > 0)
                {
                    var manifest = new MediaManifest(document.MediaObjects);
                    writer.Write(manifest.Objects.Count);
                    foreach (var media in manifest.Objects)
                    {
                        writer.Write(media.Id.ToByteArray());
                        WriteString(writer, media.OpaquePath, "opaque path");
                        WriteString(writer, media.MimeType, "MIME type");
                        writer.Write(media.Length);
                        writer.Write(media.CreatedAtUtc.UtcDateTime.Ticks);
                        writer.Write(media.ModifiedAtUtc.UtcDateTime.Ticks);
                        WriteString(writer, media.ContentHash, "content hash");
                        writer.Write(media.EncryptionEpoch);
                        writer.Write((byte)media.Availability);
                    }

                    if (stream.Length > MaximumManifestLength)
                    {
                        throw new ArgumentException(
                            "The aggregate vault content exceeds the supported V1 size limit.",
                            nameof(document));
                    }
                }
            }

            return stream.ToArray();
        }
        finally
        {
            if (stream.TryGetBuffer(out var buffer))
            {
                CryptographicOperations.ZeroMemory(buffer);
            }
        }
    }

    internal static VaultDocument Parse(byte[] payload)
    {
        var document = new VaultDocument();
        try
        {
            using var stream = new MemoryStream(payload, writable: false);
            using var reader = new BinaryReader(stream, Encoding.UTF8);
            var hasMediaManifest = payload.AsSpan().StartsWith(MediaManifestMagic);
            if (hasMediaManifest)
            {
                reader.ReadBytes(MediaManifestMagic.Length);
                if (reader.ReadUInt16() != MediaManifestVersion)
                {
                    throw new VaultCorruptedException(
                        "The encrypted media manifest version is unsupported.");
                }
            }

            ReadEntries(reader, document);

            if (hasMediaManifest)
            {
                ReadMediaObjects(reader, document);
            }

            if (stream.Position != stream.Length)
            {
                throw new VaultCorruptedException("The encrypted manifest contains trailing data.");
            }

            return document;
        }
        catch (VaultException)
        {
            Clear(document);
            throw;
        }
        catch (Exception exception) when (
            exception is EndOfStreamException
            or IOException
            or DecoderFallbackException
            or ArgumentException)
        {
            Clear(document);
            throw new VaultCorruptedException("The encrypted manifest could not be parsed safely.", exception);
        }
    }

    internal static void ValidateName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (Encoding.UTF8.GetByteCount(name) > MaximumNameLength ||
            name.Contains('\0') ||
            name.IndexOfAny(['/', '\\']) >= 0)
        {
            throw new ArgumentException(
                "Vault entry names must be opaque identifiers without path separators or null characters.",
                nameof(name));
        }
    }

    internal static void Clear(VaultDocument document)
    {
        foreach (var entry in document.Entries)
        {
            CryptographicOperations.ZeroMemory(entry.Value);
        }

        document.Entries.Clear();
        document.MediaObjects.Clear();
    }

    private static void ReadEntries(BinaryReader reader, VaultDocument document)
    {
        var entryCount = reader.ReadInt32();
        if (entryCount is < 0 or > MaximumEntryCount)
        {
            throw new VaultCorruptedException("The encrypted manifest has an invalid entry count.");
        }

        for (var index = 0; index < entryCount; index++)
        {
            var nameLength = reader.ReadInt32();
            if (nameLength is <= 0 or > MaximumNameLength)
            {
                throw new VaultCorruptedException(
                    "The encrypted manifest contains an invalid entry name length.");
            }

            var nameBytes = reader.ReadBytes(nameLength);
            var name = new UTF8Encoding(false, true).GetString(nameBytes);
            ValidateName(name);
            if (!document.Entries.TryAdd(name, []))
            {
                throw new VaultCorruptedException(
                    "The encrypted manifest contains duplicate entry names.");
            }

            var contentLength = reader.ReadInt32();
            if (contentLength is < 0 or > MaximumContentLength)
            {
                throw new VaultCorruptedException(
                    "The encrypted manifest contains an invalid content length.");
            }

            var content = reader.ReadBytes(contentLength);
            if (content.Length != contentLength)
            {
                throw new VaultCorruptedException("The encrypted entry content is truncated.");
            }

            document.Entries[name] = content;
        }
    }

    private static void ReadMediaObjects(BinaryReader reader, VaultDocument document)
    {
        var mediaCount = reader.ReadInt32();
        if (mediaCount is <= 0 or > MaximumMediaCount)
        {
            throw new VaultCorruptedException(
                "The encrypted media manifest contains an invalid object count.");
        }

        for (var index = 0; index < mediaCount; index++)
        {
            var id = new Guid(ReadExact(reader, 16, "media object ID"));
            var opaquePath = ReadString(reader, MaximumNameLength, "media opaque path");
            var mimeType = ReadString(reader, 128, "media MIME type");
            var length = reader.ReadInt64();
            var createdTicks = reader.ReadInt64();
            var modifiedTicks = reader.ReadInt64();
            var contentHash = ReadString(reader, 64, "media content hash");
            var encryptionEpoch = reader.ReadUInt64();
            var availability = (MediaAvailability)reader.ReadByte();

            if (createdTicks < DateTimeOffset.MinValue.UtcDateTime.Ticks ||
                createdTicks > DateTimeOffset.MaxValue.UtcDateTime.Ticks ||
                modifiedTicks < DateTimeOffset.MinValue.UtcDateTime.Ticks ||
                modifiedTicks > DateTimeOffset.MaxValue.UtcDateTime.Ticks)
            {
                throw new VaultCorruptedException(
                    "The encrypted media manifest contains an invalid timestamp.");
            }

            try
            {
                document.MediaObjects.Add(new MediaObject(
                    id,
                    opaquePath,
                    mimeType,
                    length,
                    new DateTimeOffset(createdTicks, TimeSpan.Zero),
                    new DateTimeOffset(modifiedTicks, TimeSpan.Zero),
                    contentHash,
                    encryptionEpoch,
                    availability));
            }
            catch (ArgumentException exception)
            {
                throw new VaultCorruptedException(
                    "The encrypted media manifest contains invalid metadata.",
                    exception);
            }
        }

        try
        {
            _ = new MediaManifest(document.MediaObjects);
        }
        catch (ArgumentException exception)
        {
            throw new VaultCorruptedException(
                "The encrypted media manifest contains duplicate metadata.",
                exception);
        }
    }

    private static void WriteString(BinaryWriter writer, string value, string field)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        if (bytes.Length is <= 0 or > MaximumNameLength)
        {
            throw new ArgumentException(
                $"The media {field} is outside the supported length.",
                nameof(value));
        }

        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static string ReadString(BinaryReader reader, int maximumLength, string field)
    {
        var length = reader.ReadInt32();
        if (length <= 0 || length > maximumLength)
        {
            throw new VaultCorruptedException(
                $"The encrypted media manifest contains an invalid {field} length.");
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(
                ReadExact(reader, length, field));
        }
        catch (DecoderFallbackException exception)
        {
            throw new VaultCorruptedException(
                $"The encrypted media manifest contains invalid {field} text.",
                exception);
        }
    }

    private static byte[] ReadExact(BinaryReader reader, int length, string field)
    {
        var bytes = reader.ReadBytes(length);
        if (bytes.Length != length)
        {
            throw new VaultCorruptedException(
                $"The encrypted media manifest contains a truncated {field}.");
        }

        return bytes;
    }
}
