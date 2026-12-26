namespace Atlasum.Vault.Internal;

internal sealed class VaultWrapper
{
    internal required Guid Id { get; init; }
    internal required VaultWrapperType Type { get; init; }
    internal required ulong Epoch { get; init; }
    internal required byte[] Salt { get; init; }
    internal required int MemoryKiB { get; init; }
    internal required int Iterations { get; init; }
    internal required int Parallelism { get; init; }
    internal required byte[] Nonce { get; init; }
    internal required byte[] EncryptedKey { get; init; }
}

internal enum VaultWrapperType : byte
{
    Password = 1,
    Recovery = 2
}

internal sealed class VaultFile
{
    internal required Guid VaultId { get; init; }
    internal required ulong Generation { get; init; }
    internal required ulong DataEpoch { get; init; }
    internal required byte[] CatalogNonce { get; init; }
    internal required byte[] PasswordWrapperBytes { get; init; }
    internal required VaultWrapper PasswordWrapper { get; init; }
    internal required byte[] RecoveryWrapperBytes { get; init; }
    internal required VaultWrapper RecoveryWrapper { get; init; }
    internal required byte[] CatalogTag { get; init; }
    internal required byte[] PayloadNonce { get; init; }
    internal required byte[] Payload { get; init; }
}

internal sealed class VaultDocument
{
    internal Dictionary<string, byte[]> Entries { get; } = new(StringComparer.Ordinal);
    internal List<MediaObject> MediaObjects { get; } = [];
}

internal sealed record VaultFileSnapshot(VaultFile File, byte[] Digest);
