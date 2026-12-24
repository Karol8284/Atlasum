using System.Security.Cryptography;
using System.Text;

namespace Atlasum.Vault.Internal;

internal static class VaultPayloadCodec
{
    private const int MaximumEntryCount = 10_000;
    private const int MaximumNameLength = 1024;
    private const int MaximumContentLength = 64 * 1024 * 1024;
    private const int MaximumManifestLength = 256 * 1024 * 1024;

    internal static byte[] Serialize(IReadOnlyDictionary<string, byte[]> entries)
    {
        if (entries.Count > MaximumEntryCount)
        {
            throw new ArgumentException("The vault entry count exceeds the supported V1 limit.", nameof(entries));
        }

        using var stream = new MemoryStream();
        try
        {
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(entries.Count);
                foreach (var (name, content) in entries.OrderBy(item => item.Key, StringComparer.Ordinal))
                {
                    ValidateName(name);
                    if (content.Length > MaximumContentLength)
                    {
                        throw new ArgumentException($"The entry '{name}' exceeds the supported V1 size limit.", nameof(entries));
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
                            nameof(entries));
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
                    throw new VaultCorruptedException("The encrypted manifest contains an invalid entry name length.");
                }

                var nameBytes = reader.ReadBytes(nameLength);
                var name = new UTF8Encoding(false, true).GetString(nameBytes);
                ValidateName(name);
                if (!document.Entries.TryAdd(name, []))
                {
                    throw new VaultCorruptedException("The encrypted manifest contains duplicate entry names.");
                }

                var contentLength = reader.ReadInt32();
                if (contentLength is < 0 or > MaximumContentLength)
                {
                    throw new VaultCorruptedException("The encrypted manifest contains an invalid content length.");
                }

                var content = reader.ReadBytes(contentLength);
                if (content.Length != contentLength)
                {
                    throw new VaultCorruptedException("The encrypted entry content is truncated.");
                }

                document.Entries[name] = content;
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
    }
}
