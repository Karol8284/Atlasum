using System.Runtime.InteropServices;
using Atlasum.Core.Storage;

namespace Atlasum.Infrastructure.Scanning;

public sealed class LocalStorageVolumeIdentityProvider
    : IStorageVolumeIdentityProvider
{
    public bool TryResolve(
        string path,
        out StorageVolumeIdentity? identity)
    {
        identity = null;
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var fullPath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(root))
        {
            return false;
        }

        try
        {
            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                return false;
            }

            var volumeName = new char[256];
            var fileSystemName = new char[64];
            if (!GetVolumeInformation(
                    root,
                    volumeName,
                    volumeName.Length,
                    out var serialNumber,
                    out _,
                    out _,
                    fileSystemName,
                    fileSystemName.Length) ||
                serialNumber == 0)
            {
                return false;
            }

            var serial = serialNumber.ToString("X8");
            var totalBytes = drive.TotalSize;
            var label = drive.VolumeLabel;
            identity = new StorageVolumeIdentity(
                $"windows-volume:{serial}",
                serial,
                totalBytes,
                string.IsNullOrWhiteSpace(label)
                    ? root.TrimEnd(Path.DirectorySeparatorChar)
                    : label);
            return true;
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or IOException
            or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformation(
        string rootPathName,
        [Out] char[] volumeNameBuffer,
        int volumeNameSize,
        out uint volumeSerialNumber,
        out uint maximumComponentLength,
        out uint fileSystemFlags,
        [Out] char[] fileSystemNameBuffer,
        int fileSystemNameSize);
}
