using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Atlasum.Infrastructure.Restic;

public sealed class WindowsCredentialManagerResticPasswordSource : IResticPasswordSource
{
    private const uint CredentialTypeGeneric = 1;
    private const uint CredentialPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;
    private const int MaximumCredentialBlobBytes = 5 * 512;
    private const string TargetPrefix = "Atlasum/Restic/";
    private readonly string _userName = Environment.UserName;

    public ValueTask<string> GetPasswordAsync(
        string repositoryId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureWindows();
        var targetName = GetTargetName(repositoryId);
        if (!CredRead(targetName, CredentialTypeGeneric, 0, out var credentialPointer))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == ErrorNotFound)
            {
                throw new KeyNotFoundException(
                    $"No restic password is configured for repository '{repositoryId}'.");
            }

            throw new Win32Exception(error);
        }

        byte[] credentialBytes = [];
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(credentialPointer);
            if (credential.Type != CredentialTypeGeneric ||
                credential.CredentialBlobSize is 0 or > MaximumCredentialBlobBytes ||
                credential.CredentialBlobSize % 2 != 0)
            {
                throw new InvalidOperationException(
                    $"The stored credential for repository '{repositoryId}' is invalid.");
            }

            credentialBytes = new byte[credential.CredentialBlobSize];
            Marshal.Copy(
                credential.CredentialBlob,
                credentialBytes,
                0,
                credentialBytes.Length);
            return ValueTask.FromResult(Encoding.Unicode.GetString(credentialBytes));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(credentialBytes);
            CredFree(credentialPointer);
        }
    }

    public void SetPassword(string repositoryId, string password)
    {
        EnsureWindows();
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        var targetName = GetTargetName(repositoryId);
        var passwordBytes = Encoding.Unicode.GetBytes(password);
        if (passwordBytes.Length > MaximumCredentialBlobBytes)
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            throw new ArgumentException(
                $"The encoded restic password exceeds the {MaximumCredentialBlobBytes}-byte Windows credential limit.",
                nameof(password));
        }

        var blob = IntPtr.Zero;
        try
        {
            blob = Marshal.AllocCoTaskMem(passwordBytes.Length);
            Marshal.Copy(passwordBytes, 0, blob, passwordBytes.Length);
            var credential = new Credential
            {
                Type = CredentialTypeGeneric,
                TargetName = targetName,
                Comment = "Atlasum restic repository password",
                CredentialBlobSize = (uint)passwordBytes.Length,
                CredentialBlob = blob,
                Persist = CredentialPersistLocalMachine,
                UserName = _userName
            };
            if (!CredWrite(ref credential, 0))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            if (blob != IntPtr.Zero)
            {
                var allocatedLength = passwordBytes.Length;
                if (allocatedLength > 0)
                {
                    var zeroes = new byte[allocatedLength];
                    Marshal.Copy(zeroes, 0, blob, zeroes.Length);
                }

                Marshal.FreeCoTaskMem(blob);
            }
        }
    }

    public static void DeletePassword(string repositoryId)
    {
        EnsureWindows();
        var targetName = GetTargetName(repositoryId);
        if (CredDelete(targetName, CredentialTypeGeneric, 0))
        {
            return;
        }

        var error = Marshal.GetLastWin32Error();
        if (error != ErrorNotFound)
        {
            throw new Win32Exception(error);
        }
    }

    private static string GetTargetName(string repositoryId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryId);
        if (repositoryId.Any(character =>
                !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.')))
        {
            throw new ArgumentException(
                "Repository identifiers for Windows Credential Manager can contain only ASCII letters, digits, '-', '_' and '.'.",
                nameof(repositoryId));
        }

        var targetName = TargetPrefix + repositoryId;
        if (targetName.Length > 256)
        {
            throw new ArgumentException(
                "The repository identifier produces a credential target name longer than 256 characters.",
                nameof(repositoryId));
        }

        return targetName;
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Windows Credential Manager is available only on Windows.");
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(
        string target,
        uint type,
        uint flags,
        out IntPtr credential);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWrite(
        ref Credential credential,
        uint flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(
        string target,
        uint type,
        uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string TargetAlias;
        public string UserName;
    }
}
