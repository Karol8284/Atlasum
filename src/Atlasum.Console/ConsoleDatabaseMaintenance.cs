using Atlasum.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace Atlasum.ConsoleApp;

/// <summary>
/// Runs database recovery commands without initializing the active application's repositories.
/// </summary>
public static class ConsoleDatabaseMaintenance
{
    /// <summary>
    /// Returns whether the command is reserved for local database maintenance.
    /// </summary>
    public static bool IsMaintenanceCommand(IReadOnlyList<string> args)
    {
        return args.Count > 0 && string.Equals(args[0], "database", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Executes a backup, verification, or explicitly confirmed restore command.
    /// </summary>
    public static int Run(
        IReadOnlyList<string> args,
        SqliteDatabaseMaintenanceService maintenance,
        TextWriter output,
        TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(maintenance);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (args.Count < 2)
        {
            return WriteHelp(error);
        }

        try
        {
            return args[1].ToLowerInvariant() switch
            {
                "backup" when args.Count == 3 =>
                    WriteBackup(maintenance.Backup(args[2]), output),
                "verify" when args.Count == 3 =>
                    WriteVerification(maintenance.Verify(args[2]), output),
                "restore" when args.Count == 4 && string.Equals(args[3], "--confirm", StringComparison.Ordinal) =>
                    WriteRestore(args[2], maintenance, output),
                "restore" when args.Count is 3 or 4 =>
                    WriteRestoreConfirmation(error),
                _ => WriteHelp(error)
            };
        }
        catch (Exception exception) when (
            exception is InvalidDataException or IOException or UnauthorizedAccessException or SqliteException)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
    }

    /// <summary>
    /// Writes the supported database maintenance syntax.
    /// </summary>
    public static int WriteHelp(TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(output);
        output.WriteLine("Usage: atlasum database backup <output-path>");
        output.WriteLine("Usage: atlasum database verify <database-path>");
        output.WriteLine("Usage: atlasum database restore <backup-path> --confirm");
        return 2;
    }

    private static int WriteRestore(
        string backupPath,
        SqliteDatabaseMaintenanceService maintenance,
        TextWriter output)
    {
        maintenance.Restore(backupPath);
        output.WriteLine("Atlasum database restored. Restart all Atlasum hosts before using the restored catalog.");
        return 0;
    }

    private static int WriteBackup(string backupPath, TextWriter output)
    {
        output.WriteLine($"Verified Atlasum database backup created: {backupPath}");
        return 0;
    }

    private static int WriteVerification(
        SqliteDatabaseVerificationResult result,
        TextWriter output)
    {
        if (result.IsValid)
        {
            output.WriteLine("Atlasum database verification passed.");
            return 0;
        }

        foreach (var verificationError in result.Errors)
        {
            output.WriteLine($"Verification error: {verificationError}");
        }

        return 1;
    }

    private static int WriteRestoreConfirmation(TextWriter error)
    {
        error.WriteLine("Restore replaces the active Atlasum catalog database. Re-run with --confirm after closing all Atlasum hosts.");
        return 2;
    }
}
