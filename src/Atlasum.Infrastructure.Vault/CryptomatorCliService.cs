using System.Diagnostics;
namespace Atlasum.Infrastructure.Vault;

/// <summary>
/// Manages Cryptomator CLI sessions only inside the host process.
/// </summary>
public sealed class CryptomatorCliService : IDisposable
{
    private readonly object _sync = new();
    private readonly string? _configuredExecutablePath;
    private readonly Dictionary<string, CryptomatorCliSession> _activeSessions =
        new(StringComparer.OrdinalIgnoreCase);

    public CryptomatorCliService(string? configuredExecutablePath)
    {
        _configuredExecutablePath = configuredExecutablePath;
    }

    public CryptomatorCliStatus GetStatus()
    {
        lock (_sync)
        {
            if (_activeSessions.Count == 0)
            {
                return new CryptomatorCliStatus(false, null, null, null);
            }

            var session = _activeSessions.Values.FirstOrDefault();
            if (session is null)
            {
                return new CryptomatorCliStatus(false, null, null, null);
            }

            if (session.Process.HasExited)
            {
                RemoveSession(session.MountPoint);
                session.Dispose();
                return GetStatus();
            }

            var mounted = Directory.Exists(session.MountPoint);
            return new CryptomatorCliStatus(
                mounted,
                session.VaultPath,
                session.MountPoint,
                mounted ? "mounted" : "unlocking");
        }
    }

    public IReadOnlyList<CryptomatorCliStatus> GetStatuses()
    {
        lock (_sync)
        {
            var statuses = new List<CryptomatorCliStatus>();
            foreach (var session in _activeSessions.Values.ToArray())
            {
                if (session.Process.HasExited)
                {
                    RemoveSession(session.MountPoint);
                    session.Dispose();
                    continue;
                }

                var mounted = Directory.Exists(session.MountPoint);
                statuses.Add(new CryptomatorCliStatus(
                    mounted,
                    session.VaultPath,
                    session.MountPoint,
                    mounted ? "mounted" : "unlocking"));
            }

            return statuses;
        }
    }

    public async Task<CryptomatorCliResult> UnlockAsync(
        string vaultPath,
        string mountPoint,
        string password,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vaultPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(mountPoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        if (!Directory.Exists(Path.GetFullPath(vaultPath)))
        {
            return new CryptomatorCliResult(false, "Vault directory was not found.");
        }

        var executable = ResolveExecutable();
        if (executable is null)
        {
            return new CryptomatorCliResult(false, "Cryptomator CLI was not found. Configure Atlasum:Cryptomator:ExecutablePath.");
        }

        var mounter = await FindWindowsWinFspMounterAsync(executable, cancellationToken);
        if (mounter is null)
        {
            return new CryptomatorCliResult(false, "The host does not expose a WinFsp mounter in Cryptomator CLI.");
        }

        lock (_sync)
        {
            if (_activeSessions.ContainsKey(Path.GetFullPath(mountPoint)))
            {
                return new CryptomatorCliResult(false, "This mount point is already used by this host.");
            }
        }

        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            },
            EnableRaisingEvents = true
        };
        process.StartInfo.ArgumentList.Add("unlock");
        process.StartInfo.ArgumentList.Add("--password:stdin");
        process.StartInfo.ArgumentList.Add($"--mounter={mounter}");
        process.StartInfo.ArgumentList.Add($"--mountPoint={mountPoint}");
        process.StartInfo.ArgumentList.Add(Path.GetFullPath(vaultPath));

        try
        {
            if (!process.Start())
            {
                process.Dispose();
                return new CryptomatorCliResult(false, "Cryptomator CLI could not start.");
            }

            await process.StandardInput.WriteLineAsync(password);
            await process.StandardInput.FlushAsync(cancellationToken);
            process.StandardInput.Close();

            for (var attempt = 0; attempt < 30; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (process.HasExited)
                {
                    var error = await process.StandardError.ReadToEndAsync(cancellationToken);
                    var output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
                    process.Dispose();
                    var message = string.IsNullOrWhiteSpace(error) ? output : error;
                    return new CryptomatorCliResult(false,
                        string.IsNullOrWhiteSpace(message)
                            ? "Cryptomator CLI exited without mounting the vault."
                            : message.Trim());
                }

                if (Directory.Exists(mountPoint))
                {
                    lock (_sync)
                    {
                        _activeSessions[Path.GetFullPath(mountPoint)] = new CryptomatorCliSession(
                            process,
                            Path.GetFullPath(vaultPath),
                            mountPoint);
                    }
                    return new CryptomatorCliResult(true,
                        $"Vault mounted at {mountPoint}.",
                        mountPoint);
                }

                await Task.Delay(100, cancellationToken);
            }

            process.Kill(entireProcessTree: true);
            process.Dispose();
            return new CryptomatorCliResult(false,
                "Cryptomator CLI started but the mount point was not available.");
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
            process.Dispose();
            return new CryptomatorCliResult(false, exception.Message);
        }
    }

    public CryptomatorCliResult Lock()
    {
        lock (_sync)
        {
            if (_activeSessions.Count == 0)
            {
                return new CryptomatorCliResult(false, "No active Cryptomator session.");
            }

            var remainingMountPoints = new List<string>();
            foreach (var session in _activeSessions.Values.ToArray())
            {
                var mountPoint = session.MountPoint;
                LockOneSession(session);
                if (Directory.Exists(mountPoint))
                {
                    remainingMountPoints.Add(mountPoint);
                }
                RemoveSession(mountPoint);
            }

            return remainingMountPoints.Count == 0
                ? new CryptomatorCliResult(true, "Vault was locked.")
                : new CryptomatorCliResult(false,
                    $"The CLI processes stopped, but mount points remain accessible: {string.Join(", ", remainingMountPoints)}.");
        }
    }

    public CryptomatorCliResult LockMountPoint(string mountPoint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mountPoint);
        var fullMountPoint = Path.GetFullPath(mountPoint);

        lock (_sync)
        {
            if (!_activeSessions.TryGetValue(fullMountPoint, out var session))
            {
                return new CryptomatorCliResult(false, "No active session for this mount point.");
            }

            LockOneSession(session);
            RemoveSession(fullMountPoint);
            return Directory.Exists(fullMountPoint)
                ? new CryptomatorCliResult(false,
                    "The CLI process stopped, but the mount point is still accessible.")
                : new CryptomatorCliResult(true, "Vault was locked.");
        }
    }

    private async Task<string?> FindWindowsWinFspMounterAsync(
        string executable,
        CancellationToken cancellationToken)
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = executable,
                ArgumentList = { "list-mounters" },
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };

        try
        {
            if (!process.Start())
            {
                return null;
            }

            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            var output = await outputTask;
            var error = await errorTask;
            var text = string.Join(Environment.NewLine, output, error);

            var winFspMounter = text.Split(
                    [Environment.NewLine, "\r", "\n"],
                    StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim())
                .FirstOrDefault(line =>
                    line.Contains("WinFsp", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("winfsp", StringComparison.OrdinalIgnoreCase));

            if (winFspMounter is null)
            {
                return null;
            }

            var firstColumn = winFspMounter.Split(
                    [' ', '\t'],
                    StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault();
            return firstColumn?.Contains('.', StringComparison.Ordinal) == true
                ? firstColumn
                : null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            process.Dispose();
        }
    }

    private string? ResolveExecutable()
    {
        if (!string.IsNullOrWhiteSpace(_configuredExecutablePath))
        {
            var configured = Path.GetFullPath(_configuredExecutablePath);
            return File.Exists(configured) ? configured : null;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new[]
        {
            Path.Combine(localAppData, "Programs", "Cryptomator", "cryptomator-cli.exe"),
            Path.Combine(localAppData, "Cryptomator", "cryptomator-cli.exe"),
            Path.Combine(localAppData, "Atlasum", "Tools", "cryptomator-cli-0.7.1",
                "cryptomator-cli", "cryptomator-cli.exe")
        };
        return candidates.FirstOrDefault(File.Exists)
            ?? FindOnPath("cryptomator-cli.exe");
    }

    private static string? FindOnPath(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        return path.Split(Path.PathSeparator)
            .Select(directory => Path.Combine(directory, fileName))
            .FirstOrDefault(File.Exists);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            foreach (var session in _activeSessions.Values.ToArray())
            {
                LockOneSession(session);
                RemoveSession(session.MountPoint);
            }
        }
    }

    private void RemoveSession(string mountPoint)
    {
        _activeSessions.Remove(Path.GetFullPath(mountPoint));
    }

    private static void LockOneSession(CryptomatorCliSession session)
    {
        try
        {
            if (!session.Process.HasExited)
            {
                session.Process.Kill(entireProcessTree: true);
                session.Process.WaitForExit(5_000);
            }
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            session.Dispose();
        }
    }
}

public sealed record CryptomatorCliStatus(
    bool IsMounted,
    string? VaultPath,
    string? MountPoint,
    string? State);

public sealed record CryptomatorCliResult(
    bool IsSuccess,
    string Message,
    string? MountPoint = null);

internal sealed class CryptomatorCliSession : IDisposable
{
    public CryptomatorCliSession(Process process, string vaultPath, string mountPoint)
    {
        Process = process;
        VaultPath = vaultPath;
        MountPoint = mountPoint;
    }

    public Process Process { get; }
    public string VaultPath { get; }
    public string MountPoint { get; }

    public void Dispose()
    {
        if (!Process.HasExited)
        {
            try
            {
                Process.Kill(entireProcessTree: true);
                Process.WaitForExit(5_000);
            }
            catch (InvalidOperationException)
            {
            }
        }
        Process.Dispose();
    }
}
