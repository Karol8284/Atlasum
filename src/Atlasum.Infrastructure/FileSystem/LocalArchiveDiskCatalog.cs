using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;
using Atlasum.Core.Inventory;

namespace Atlasum.Infrastructure.FileSystem;

/// <summary>
/// Stores and validates archive disk identities on the local host.
/// </summary>
public sealed class LocalArchiveDiskCatalog : IArchiveDiskCatalog
{
    private readonly object _sync = new();
    private readonly string _catalogDirectory;
    private readonly string _catalogPath;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public LocalArchiveDiskCatalog(string? catalogDirectory = null)
    {
        _catalogDirectory = string.IsNullOrWhiteSpace(catalogDirectory)
            ? GetDefaultCatalogDirectory()
            : Path.GetFullPath(catalogDirectory);
        _catalogPath = Path.Combine(_catalogDirectory, "archive-disks.json");
        Directory.CreateDirectory(_catalogDirectory);
    }

    public ArchiveDisk Register(
        string label,
        string rootPath,
        string? volumeSerial,
        long sizeBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        if (sizeBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sizeBytes));
        }

        var fullRootPath = Path.GetFullPath(rootPath);
        if (!Directory.Exists(fullRootPath))
        {
            throw new DirectoryNotFoundException(
                $"Archive disk root was not found: {fullRootPath}");
        }

        var identity = BuildStableIdentity(fullRootPath, volumeSerial, sizeBytes);
        lock (_sync)
        {
            var disks = ReadDisks();
            var existing = disks.FirstOrDefault(disk =>
                string.Equals(disk.StableIdentity, identity, StringComparison.Ordinal));
            if (existing is not null)
            {
                var updated = existing with
                {
                    Label = label.Trim(),
                    SizeBytes = sizeBytes,
                    VolumeSerial = volumeSerial,
                    UpdatedAtUtc = DateTime.UtcNow,
                    KnownRootPath = fullRootPath
                };
                Replace(disks, updated);
                WriteDisks(disks);
                return updated;
            }

            var disk = new ArchiveDisk(
                Guid.NewGuid(),
                identity,
                label.Trim(),
                sizeBytes,
                volumeSerial,
                DateTime.UtcNow,
                fullRootPath);
            disks.Add(disk);
            WriteDisks(disks);
            return disk;
        }
    }

    public ArchiveDisk Register(string label, string rootPath)
    {
        var fullRootPath = Path.GetFullPath(rootPath);
        var root = Path.GetPathRoot(fullRootPath);
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new InvalidOperationException(
                "The location is not rooted at a physical archive disk.");
        }

        foreach (var drive in DriveInfo.GetDrives())
        {
            if (!drive.IsReady)
            {
                continue;
            }

            if (string.Equals(
                Path.GetFullPath(drive.RootDirectory.FullName),
                root,
                OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal))
            {
                return Register(
                    label,
                    fullRootPath,
                    TryGetVolumeSerial(drive),
                    drive.TotalSize);
            }
        }

        return Register(label, fullRootPath, null, 0);
    }

    public IReadOnlyList<ArchiveDisk> List()
    {
        lock (_sync)
        {
            return ReadDisks()
                .OrderBy(disk => disk.Label, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }

    public ArchiveDiskStatus GetStatus(
        ArchiveDisk disk,
        IReadOnlyDictionary<string, string>? currentRootsByIdentity = null)
    {
        ArgumentNullException.ThrowIfNull(disk);

        if (currentRootsByIdentity is not null
            && currentRootsByIdentity.TryGetValue(disk.StableIdentity, out var mappedRoot)
            && !string.IsNullOrWhiteSpace(mappedRoot))
        {
            return new ArchiveDiskStatus(
                disk,
                mappedRoot,
                Directory.Exists(mappedRoot)
                    ? ArchiveDiskAvailability.Online
                    : ArchiveDiskAvailability.Offline);
        }

        if (TryFindMountedRoot(disk, out var rootPath))
        {
            return new ArchiveDiskStatus(disk, rootPath, ArchiveDiskAvailability.Online);
        }

        return new ArchiveDiskStatus(
            disk,
            disk.KnownRootPath,
            ArchiveDiskAvailability.Offline);
    }

    public ArchiveDiskStatus GetStatus(ArchiveDisk disk)
    {
        return GetStatus(disk, null);
    }

    public ArchiveDiskAvailability CheckAvailability(ArchiveDisk disk)
    {
        return GetStatus(disk).Availability;
    }

    private bool TryFindMountedRoot(
        ArchiveDisk disk,
        out string? rootPath)
    {
        rootPath = null;
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (!drive.IsReady)
            {
                continue;
            }

            try
            {
                var root = Path.GetFullPath(drive.RootDirectory.FullName);
                var identity = BuildStableIdentity(
                    root,
                    TryGetVolumeSerial(drive),
                    drive.TotalSize);
                if (string.Equals(identity, disk.StableIdentity, StringComparison.Ordinal))
                {
                    rootPath = root;
                    return true;
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return false;
    }

    private static string? TryGetVolumeSerial(DriveInfo drive)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            var root = drive.RootDirectory.FullName.TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            if (root.Length < 2)
            {
                return null;
            }

            return GetVolumeInformationNative.GetSerial(root);
        }
        catch
        {
            return null;
        }
    }

    private static string BuildStableIdentity(
        string rootPath,
        string? volumeSerial,
        long sizeBytes)
    {
        var serial = string.IsNullOrWhiteSpace(volumeSerial)
            ? "NOSERIAL"
            : volumeSerial.Trim().ToUpperInvariant();
        var size = sizeBytes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var raw = $"{serial}|{size}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))
            .ToLowerInvariant();
    }

    private List<ArchiveDisk> ReadDisks()
    {
        if (!File.Exists(_catalogPath))
        {
            return [];
        }

        try
        {
            using var stream = File.OpenRead(_catalogPath);
            return JsonSerializer.Deserialize<List<ArchiveDisk>>(stream, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            throw new InvalidOperationException(
                "The archive disk catalog is malformed.");
        }
    }

    private void Replace(List<ArchiveDisk> disks, ArchiveDisk replacement)
    {
        var index = disks.FindIndex(disk => disk.Id == replacement.Id);
        if (index >= 0)
        {
            disks[index] = replacement;
        }
    }

    private void WriteDisks(IReadOnlyList<ArchiveDisk> disks)
    {
        var temporaryPath = _catalogPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var document = JsonSerializer.SerializeToUtf8Bytes(disks, JsonOptions);
            using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None))
            {
                stream.Write(document);
                stream.Flush();
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    temporaryPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(temporaryPath, _catalogPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private static string GetDefaultCatalogDirectory()
    {
        var localApplicationData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);
        var basePath = string.IsNullOrWhiteSpace(localApplicationData)
            ? Path.GetTempPath()
            : localApplicationData;
        return Path.Combine(basePath, "Atlasum");
    }
}

internal static class GetVolumeInformationNative
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformation(
        string rootPath,
        [Out] char[]? volumeNameBuffer,
        int volumeNameSize,
        out uint volumeSerialNumber,
        out uint maximumComponentLength,
        out uint fileSystemFlags,
        [Out] char[]? fileSystemNameBuffer,
        int fileSystemNameSize);

    public static string? GetSerial(string rootPath)
    {
        if (!GetVolumeInformation(
            rootPath,
            null,
            0,
            out var serial,
            out _,
            out _,
            null,
            0))
        {
            return null;
        }

        return serial.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
    }
}
