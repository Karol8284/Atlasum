using System.Collections.ObjectModel;
using System.Text;

namespace Atlasum.Vault;

/// <summary>
/// Identifies one media format supported by the Vault contract.
/// </summary>
public enum MediaFormat
{
    /// <summary>
    /// JPEG image.
    /// </summary>
    Jpeg,

    /// <summary>
    /// PNG image.
    /// </summary>
    Png,

    /// <summary>
    /// WebP image.
    /// </summary>
    WebP,

    /// <summary>
    /// PDF document.
    /// </summary>
    Pdf,

    /// <summary>
    /// ISO base media file containing MP4-compatible content.
    /// </summary>
    Mp4,

    /// <summary>
    /// WebM media file.
    /// </summary>
    WebM
}

/// <summary>
/// Describes the local or remote availability of a media object.
/// </summary>
public enum MediaAvailability
{
    /// <summary>Full plaintext is available through the local, unlocked Vault.</summary>
    AvailableLocal,
    /// <summary>The Vault exists but access is locked.</summary>
    Locked,
    /// <summary>Only an encrypted remote copy is currently available.</summary>
    CloudOnlyEncrypted,
    /// <summary>Encrypted fragments are being downloaded.</summary>
    Downloading,
    /// <summary>The encrypted package is being verified.</summary>
    Verifying,
    /// <summary>Authenticated integrity verification failed.</summary>
    Corrupted,
    /// <summary>The provider or storage medium is unavailable.</summary>
    Unavailable,
    /// <summary>Local and remote generations require explicit resolution.</summary>
    Conflict
}

/// <summary>
/// Identifies a safe failure state exposed by media validation or streaming.
/// </summary>
public enum MediaFailureState
{
    /// <summary>
    /// The operation completed successfully.
    /// </summary>
    None,

    /// <summary>The Vault session is locked.</summary>
    Locked,
    /// <summary>The signature or declared MIME is not in the allow-list.</summary>
    UnsupportedMediaType,
    /// <summary>The binary signature and claimed MIME do not agree.</summary>
    SignatureMismatch,
    /// <summary>The object exceeds the configured size limit.</summary>
    ObjectSizeLimitExceeded,
    /// <summary>One read requests more than the configured chunk limit.</summary>
    ChunkSizeLimitExceeded,
    /// <summary>The stream consumed more than the configured chunk count.</summary>
    ChunkCountLimitExceeded,
    /// <summary>The short-lived stream lease expired.</summary>
    StreamExpired,
    /// <summary>The caller cancelled validation or streaming.</summary>
    Cancelled,
    /// <summary>The authenticated or structural contract is inconsistent.</summary>
    Corrupted,
    /// <summary>The source could not be read.</summary>
    Unavailable
}

/// <summary>
/// Describes one MIME type permitted by the M0 media contract.
/// </summary>
public sealed record MediaTypeDescriptor(
    MediaFormat Format,
    string MimeType,
    string Extension);

/// <summary>
/// Defines the fixed M0 allow-list. File extensions are descriptive metadata only.
/// </summary>
public static class MediaTypeAllowList
{
    private static readonly MediaTypeDescriptor[] Types =
    [
        new(MediaFormat.Jpeg, "image/jpeg", ".jpg"),
        new(MediaFormat.Png, "image/png", ".png"),
        new(MediaFormat.WebP, "image/webp", ".webp"),
        new(MediaFormat.Pdf, "application/pdf", ".pdf"),
        new(MediaFormat.Mp4, "video/mp4", ".mp4"),
        new(MediaFormat.WebM, "video/webm", ".webm")
    ];

    /// <summary>
    /// Gets the supported MIME types as an immutable list.
    /// </summary>
    public static IReadOnlyList<MediaTypeDescriptor> Items { get; } =
        new ReadOnlyCollection<MediaTypeDescriptor>(Types);

    /// <summary>
    /// Resolves an allow-listed MIME type without trusting a file extension.
    /// </summary>
    public static bool TryResolve(string? mimeType, out MediaTypeDescriptor descriptor)
    {
        descriptor = null!;
        if (string.IsNullOrWhiteSpace(mimeType))
        {
            return false;
        }

        foreach (var type in Types)
        {
            if (string.Equals(type.MimeType, mimeType, StringComparison.OrdinalIgnoreCase))
            {
                descriptor = type;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Gets the descriptor for an allow-listed format.
    /// </summary>
    public static MediaTypeDescriptor Get(MediaFormat format) =>
        Types.Single(type => type.Format == format);
}

/// <summary>
/// Defines bounded M0 memory, object, chunk, and lease constraints.
/// </summary>
public sealed class MediaLimits
{
    /// <summary>
    /// The default limits compatible with the current Vault V1 payload boundary.
    /// </summary>
    public static MediaLimits Default { get; } = new(
        maximumObjectBytes: 64L * 1024 * 1024,
        maximumChunkBytes: 1024 * 1024,
        maximumChunkCount: 64,
        maximumSignatureBytes: 4096,
        maximumStreamDuration: TimeSpan.FromMinutes(5));

    /// <summary>
    /// Gets the conservative intake limit for the current monolithic Vault V1 commit.
    /// </summary>
    public static MediaLimits Intake { get; } = new(
        maximumObjectBytes: 16L * 1024 * 1024,
        maximumChunkBytes: 1024 * 1024,
        maximumChunkCount: 16,
        maximumSignatureBytes: 4096,
        maximumStreamDuration: TimeSpan.FromMinutes(5));

    /// <summary>
    /// Creates an immutable set of media limits.
    /// </summary>
    public MediaLimits(
        long maximumObjectBytes,
        int maximumChunkBytes,
        int maximumChunkCount,
        int maximumSignatureBytes,
        TimeSpan maximumStreamDuration)
    {
        if (maximumObjectBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumObjectBytes),
                "The maximum object size must be greater than zero.");
        }

        if (maximumChunkBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumChunkBytes),
                "The maximum chunk size must be greater than zero.");
        }

        if (maximumChunkCount <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumChunkCount),
                "The maximum chunk count must be greater than zero.");
        }

        if (maximumSignatureBytes is < 16 or > 64 * 1024)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumSignatureBytes),
                "The signature probe must be between 16 bytes and 64 KiB.");
        }

        if (maximumStreamDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumStreamDuration),
                "The maximum stream duration must be greater than zero.");
        }

        MaximumObjectBytes = maximumObjectBytes;
        MaximumChunkBytes = maximumChunkBytes;
        MaximumChunkCount = maximumChunkCount;
        MaximumSignatureBytes = maximumSignatureBytes;
        MaximumStreamDuration = maximumStreamDuration;
    }

    /// <summary>Gets the maximum complete object length.</summary>
    public long MaximumObjectBytes { get; }

    /// <summary>Gets the maximum accepted bytes per read request.</summary>
    public int MaximumChunkBytes { get; }

    /// <summary>Gets the maximum chunk-equivalent count consumed by a lease.</summary>
    public int MaximumChunkCount { get; }

    /// <summary>Gets the maximum memory used for signature inspection.</summary>
    public int MaximumSignatureBytes { get; }

    /// <summary>Gets the maximum lease duration.</summary>
    public TimeSpan MaximumStreamDuration { get; }
}

/// <summary>
/// Describes one encrypted media object without exposing its physical storage location.
/// </summary>
public sealed record MediaObject
{
    /// <summary>
    /// Creates validated media manifest metadata.
    /// </summary>
    public MediaObject(
        Guid id,
        string opaquePath,
        string mimeType,
        long length,
        DateTimeOffset createdAtUtc,
        DateTimeOffset modifiedAtUtc,
        string contentHash,
        ulong encryptionEpoch,
        MediaAvailability availability = MediaAvailability.AvailableLocal)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("A media object ID is required.", nameof(id));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(opaquePath);
        if (Encoding.UTF8.GetByteCount(opaquePath) > 1024 ||
            opaquePath.Contains('\0') ||
            opaquePath.IndexOfAny(['/', '\\', ':']) >= 0 ||
            Path.IsPathFullyQualified(opaquePath))
        {
            throw new ArgumentException(
                "A media opaque path must not contain a physical-path marker.",
                nameof(opaquePath));
        }

        if (!MediaTypeAllowList.TryResolve(mimeType, out var descriptor))
        {
            throw new ArgumentException("The media MIME type is not allow-listed.", nameof(mimeType));
        }

        if (length <= 0 || length > MediaLimits.Default.MaximumObjectBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(length),
                "The media object length is outside the supported M0 range.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(contentHash);
        if (contentHash.Length != 64 ||
            !contentHash.All(character => char.IsAsciiHexDigit(character)))
        {
            throw new ArgumentException(
                "The content hash must be a 32-byte SHA-256 hex digest.",
                nameof(contentHash));
        }

        if (modifiedAtUtc < createdAtUtc)
        {
            throw new ArgumentException(
                "The modified timestamp cannot precede the creation timestamp.",
                nameof(modifiedAtUtc));
        }

        if (encryptionEpoch == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(encryptionEpoch),
                "The encryption epoch must be greater than zero.");
        }

        if (!Enum.IsDefined(availability))
        {
            throw new ArgumentOutOfRangeException(
                nameof(availability),
                "The media availability state is invalid.");
        }

        Id = id;
        OpaquePath = opaquePath;
        MimeType = descriptor.MimeType;
        Length = length;
        CreatedAtUtc = createdAtUtc.ToUniversalTime();
        ModifiedAtUtc = modifiedAtUtc.ToUniversalTime();
        ContentHash = contentHash.ToLowerInvariant();
        EncryptionEpoch = encryptionEpoch;
        Availability = availability;
    }

    /// <summary>Gets the globally unique, non-secret object ID.</summary>
    public Guid Id { get; }

    /// <summary>Gets an opaque Vault entry identifier, never a physical path.</summary>
    public string OpaquePath { get; }

    /// <summary>Gets the allow-listed canonical MIME type.</summary>
    public string MimeType { get; }

    /// <summary>Gets the plaintext content length.</summary>
    public long Length { get; }

    /// <summary>Gets the normalized UTC creation timestamp.</summary>
    public DateTimeOffset CreatedAtUtc { get; }

    /// <summary>Gets the normalized UTC modification timestamp.</summary>
    public DateTimeOffset ModifiedAtUtc { get; }

    /// <summary>Gets the lowercase SHA-256 plaintext content digest.</summary>
    public string ContentHash { get; }

    /// <summary>Gets the Vault data-key encryption epoch.</summary>
    public ulong EncryptionEpoch { get; }

    /// <summary>Gets the current local or remote availability state.</summary>
    public MediaAvailability Availability { get; }
}

/// <summary>
/// Represents the authenticated, in-Vault media catalog.
/// </summary>
public sealed class MediaManifest
{
    /// <summary>
    /// Current media manifest version.
    /// </summary>
    public const int CurrentVersion = 1;

    /// <summary>
    /// Creates and validates a media manifest.
    /// </summary>
    public MediaManifest(IEnumerable<MediaObject> objects, int version = CurrentVersion)
    {
        ArgumentNullException.ThrowIfNull(objects);
        if (version != CurrentVersion)
        {
            throw new ArgumentOutOfRangeException(
                nameof(version),
                "The media manifest version is unsupported.");
        }

        var copy = objects.ToArray();
        if (copy.Length > 10_000)
        {
            throw new ArgumentException(
                "The media manifest exceeds the supported object-count limit.",
                nameof(objects));
        }

        if (copy.Any(item => item is null))
        {
            throw new ArgumentException("The media manifest cannot contain null objects.", nameof(objects));
        }

        if (copy.Select(item => item.Id).Distinct().Count() != copy.Length)
        {
            throw new ArgumentException("The media manifest contains duplicate IDs.", nameof(objects));
        }

        if (copy.Select(item => item.OpaquePath).Distinct(StringComparer.Ordinal).Count() != copy.Length)
        {
            throw new ArgumentException(
                "The media manifest contains duplicate opaque paths.",
                nameof(objects));
        }

        Version = version;
        Objects = new ReadOnlyCollection<MediaObject>(copy);
    }

    /// <summary>
    /// Gets the format version.
    /// </summary>
    public int Version { get; }

    /// <summary>
    /// Gets the immutable media object list.
    /// </summary>
    public IReadOnlyList<MediaObject> Objects { get; }
}

/// <summary>
/// Reports bounded media signature validation without exposing content.
/// </summary>
public sealed record MediaValidationResult(
    bool IsValid,
    MediaFailureState FailureState,
    MediaTypeDescriptor? DetectedType = null)
{
    internal static MediaValidationResult Success(MediaTypeDescriptor type) =>
        new(true, MediaFailureState.None, type);

    internal static MediaValidationResult Failure(MediaFailureState failure) =>
        new(false, failure);
}
