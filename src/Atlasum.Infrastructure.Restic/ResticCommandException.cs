using Atlasum.Application.Backup;

namespace Atlasum.Infrastructure.Restic;

public sealed class ResticCommandException : IOException
{
    public ResticCommandException(BackupFailureReason reason, int exitCode)
        : base($"restic exited with code {exitCode}: {reason}.")
    {
        Reason = reason;
        ExitCode = exitCode;
    }

    public BackupFailureReason Reason { get; }
    public int ExitCode { get; }
}
