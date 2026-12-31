param(
    [Parameter(Mandatory)][string]$RepositoryId,
    [switch]$Remove
)

$ErrorActionPreference = "Stop"
if ($RepositoryId -notmatch '^[A-Za-z0-9_.-]+$' -or $RepositoryId.Length -gt 230) {
    throw "RepositoryId may contain only ASCII letters, digits, '.', '_' and '-'."
}

if (-not ("Atlasum.WindowsCredential" -as [type])) {
    Add-Type @"
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;

public static class AtlasumWindowsCredential
{
    private const uint GenericCredential = 1;
    private const uint LocalMachinePersistence = 2;
    private const int NotFound = 1168;

    public static void Write(string targetName, string userName, SecureString password)
    {
        IntPtr blob = Marshal.SecureStringToCoTaskMemUnicode(password);
        int byteLength = checked(password.Length * 2);
        if (byteLength <= 0 || byteLength > 5 * 512)
            throw new ArgumentException("The password is outside the Windows credential size limit.");

        try
        {
            var credential = new CREDENTIAL
            {
                Type = GenericCredential,
                TargetName = targetName,
                CredentialBlobSize = (uint)byteLength,
                CredentialBlob = blob,
                Persist = LocalMachinePersistence,
                UserName = userName,
                Comment = "Atlasum restic repository password"
            };
            if (!CredWrite(ref credential, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            for (var index = 0; index < byteLength; index++)
                Marshal.WriteByte(blob, index, 0);
            Marshal.ZeroFreeCoTaskMemUnicode(blob);
        }
    }

    public static void Delete(string targetName)
    {
        if (CredDelete(targetName, GenericCredential, 0))
            return;

        var error = Marshal.GetLastWin32Error();
        if (error != NotFound)
            throw new Win32Exception(error);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref CREDENTIAL credential, uint flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string targetName, uint type, uint flags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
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
"@
}

$targetName = "Atlasum/Restic/$RepositoryId"
if ($Remove) {
    [AtlasumWindowsCredential]::Delete($targetName)
    Write-Host "Removed restic credential for '$RepositoryId'."
    exit 0
}

$password = Read-Host "Password for restic repository '$RepositoryId'" -AsSecureString
try {
    [AtlasumWindowsCredential]::Write(
        $targetName,
        [Security.Principal.WindowsIdentity]::GetCurrent().Name,
        $password)
}
finally {
    $password.Dispose()
}

Write-Host "Stored restic credential for '$RepositoryId' in Windows Credential Manager."
$global:LASTEXITCODE = 0
