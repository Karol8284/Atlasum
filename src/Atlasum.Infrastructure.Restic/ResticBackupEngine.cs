using System.ComponentModel;
using System.Diagnostics;
using Atlasum.Application.Backup;

namespace Atlasum.Infrastructure.Restic;

public sealed class ResticBackupEngine : IBackupEngine, IBackupProgressSource
{
    private readonly ResticOptions _options;
    private readonly IResticPasswordSource _passwordSource;

    public event Action<BackupProgress>? ProgressChanged;

    public ResticBackupEngine(
        ResticOptions options,
        IResticPasswordSource passwordSource)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _passwordSource = passwordSource ?? throw new ArgumentNullException(nameof(passwordSource));
        ArgumentException.ThrowIfNullOrWhiteSpace(_options.ExecutablePath);
    }

    public async Task<BackupOperationResult> InitializeRepositoryAsync(
        string repositoryId,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentifier(repositoryId);
        var processResult = await RunAsync(
            repositoryId,
            [
                "--repo",
                ResolveRepository(repositoryId),
                "--json",
                "init"
            ],
            cancellationToken);
        return ParseRepositoryOperation(processResult);
    }

    public async Task<BackupOperationResult> CheckRepositoryAsync(
        string repositoryId,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentifier(repositoryId);
        var processResult = await RunAsync(
            repositoryId,
            [
                "--repo",
                ResolveRepository(repositoryId),
                "check"
            ],
            cancellationToken);
        return ParseRepositoryOperation(processResult);
    }

    public async Task<BackupRetentionPlan> PreviewRetentionAsync(
        string repositoryId,
        BackupRetentionPolicy policy,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentifier(repositoryId);
        ArgumentNullException.ThrowIfNull(policy);
        var processResult = await RunAsync(
            repositoryId,
            CreateRetentionArguments(repositoryId, policy, dryRun: true),
            cancellationToken);
        if (processResult.FailureReason is { } failureReason)
        {
            throw new ResticCommandException(
                failureReason,
                processResult.ExitCode);
        }

        if (processResult.ExitCode == 130)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        if (processResult.ExitCode != 0)
        {
            throw new ResticCommandException(
                ResticJsonParser.GetFailureReason(
                    processResult.ExitCode,
                    processResult.StandardError),
                processResult.ExitCode);
        }

        return ResticJsonParser.ParseRetentionPlan(processResult.StandardOutput);
    }

    public async Task<BackupOperationResult> ApplyRetentionAsync(
        string repositoryId,
        BackupRetentionPolicy policy,
        IReadOnlyList<string> approvedSnapshotIdsToRemove,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(approvedSnapshotIdsToRemove);
        var currentPlan = await PreviewRetentionAsync(
            repositoryId,
            policy,
            cancellationToken);
        var currentRemovalIds = currentPlan.SnapshotsToRemove
            .ToHashSet(StringComparer.Ordinal);
        var approvedRemovalIds = approvedSnapshotIdsToRemove
            .ToHashSet(StringComparer.Ordinal);
        if (!currentRemovalIds.SetEquals(approvedRemovalIds))
        {
            throw new InvalidOperationException(
                "The reviewed retention plan no longer matches the repository.");
        }

        if (currentRemovalIds.Count == 0)
        {
            return new BackupOperationResult(BackupOperationState.Complete);
        }

        var arguments = CreateRetentionArguments(
            repositoryId,
            policy,
            dryRun: false);
        var processResult = await RunAsync(
            repositoryId,
            arguments,
            cancellationToken);
        return ParseRepositoryOperation(processResult);
    }

    public async Task<BackupOperationResult> BackupAsync(
        BackupRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateIdentifier(request.RepositoryId);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SourcePath);

        var operationId = Guid.NewGuid();
        PublishProgress(new BackupProgress(
            operationId,
            request.RepositoryId,
            BackupProgressState.Running,
            BackupProgressDirection.Upload));
        var repositoryPath = ResolveRepository(request.RepositoryId);
        var arguments = new List<string>
        {
            "--repo",
            repositoryPath,
            "--json",
            "backup"
        };
        foreach (var pattern in request.ExcludePatterns ?? [])
        {
            if (string.IsNullOrWhiteSpace(pattern))
            {
                continue;
            }

            arguments.Add("--exclude");
            arguments.Add(pattern);
        }

        if (request.UseFileSystemSnapshot)
        {
            arguments.Add("--use-fs-snapshot");
        }

        arguments.Add(Path.GetFullPath(request.SourcePath));
        var processResult = await RunAsync(
            request.RepositoryId,
            arguments,
            cancellationToken,
            line => PublishRunningProgress(operationId, request.RepositoryId, line));
        if (processResult.FailureReason is { } failureReason)
        {
            return new BackupOperationResult(
                BackupOperationState.Failed,
                FailureReason: failureReason);
        }

        var result = ResticJsonParser.ParseBackup(
            processResult.StandardOutput,
            processResult.StandardError,
            processResult.ExitCode);
        if (result.State == BackupOperationState.Complete &&
            !string.IsNullOrWhiteSpace(result.SnapshotId))
        {
            var safeguardProblem = await CheckMassChangeSafeguardAsync(
                request,
                result.SnapshotId,
                processResult.StandardOutput,
                cancellationToken);
            if (safeguardProblem is not null)
            {
                result = result with
                {
                    Problems =
                    [
                        .. result.Problems,
                        safeguardProblem
                    ]
                };
            }
        }

        PublishProgress(ResticJsonParser.ParseBackupSummary(
            operationId,
            request.RepositoryId,
            result,
            processResult.StandardOutput));
        return result;
    }

    public async Task<IReadOnlyList<BackupSnapshot>> ListSnapshotsAsync(
        string repositoryId,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentifier(repositoryId);
        var processResult = await RunAsync(
            repositoryId,
            [
                "--repo",
                ResolveRepository(repositoryId),
                "--json",
                "snapshots"
            ],
            cancellationToken);
        if (processResult.ExitCode != 0)
        {
            if (processResult.ExitCode == 130)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            throw new ResticCommandException(
                processResult.FailureReason ?? ResticJsonParser.GetFailureReason(
                    processResult.ExitCode,
                    processResult.StandardError),
                processResult.ExitCode);
        }

        return ResticJsonParser.ParseSnapshots(processResult.StandardOutput);
    }

    public async Task<BackupOperationResult> RestoreAsync(
        RestoreRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateIdentifier(request.RepositoryId);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SnapshotId);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SourceSubdirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DestinationPath);

        var operationId = Guid.NewGuid();
        PublishProgress(new BackupProgress(
            operationId,
            request.RepositoryId,
            BackupProgressState.Running,
            BackupProgressDirection.Download));
        var selector = $"{request.SnapshotId}:{request.SourceSubdirectory}";
        var processResult = await RunAsync(
            request.RepositoryId,
            [
                "--repo",
                ResolveRepository(request.RepositoryId),
                "--json",
                "restore",
                selector,
                "--target",
                Path.GetFullPath(request.DestinationPath)
            ],
            cancellationToken,
            line => PublishRestoreProgress(
                operationId,
                request.RepositoryId,
                line));
        if (processResult.FailureReason is { } failureReason)
        {
            return new BackupOperationResult(
                BackupOperationState.Failed,
                FailureReason: failureReason);
        }

        var result = ResticJsonParser.ParseRestore(
            processResult.StandardError,
            processResult.ExitCode);
        PublishProgress(ResticJsonParser.ParseRestoreSummary(
            operationId,
            request.RepositoryId,
            result,
            processResult.StandardOutput));
        return result;
    }

    private async Task<ResticProcessResult> RunAsync(
        string repositoryId,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken,
        Action<string>? standardOutputObserver = null)
    {
        var password = await _passwordSource.GetPasswordAsync(
            repositoryId,
            cancellationToken);
        if (string.IsNullOrWhiteSpace(password))
        {
            throw new InvalidOperationException(
                $"No restic password is available for repository '{repositoryId}'.");
        }

        var startInfo = new ProcessStartInfo(_options.ExecutablePath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["RESTIC_PASSWORD"] = password;
        if (!string.IsNullOrWhiteSpace(_options.CacheDirectory))
        {
            startInfo.Environment["RESTIC_CACHE_DIR"] = Path.GetFullPath(_options.CacheDirectory);
        }

        Process? process = null;
        Task<string[]>? standardOutput = null;
        Task<string[]>? standardError = null;
        try
        {
            process = Process.Start(startInfo);
            if (process is null)
            {
                return ResticProcessResult.Failed(BackupFailureReason.ExecutionUnavailable);
            }

            standardOutput = ReadAllLinesAsync(
                process.StandardOutput,
                standardOutputObserver);
            standardError = ReadAllLinesAsync(process.StandardError);
            await process.WaitForExitAsync(cancellationToken);
            return new ResticProcessResult(
                process.ExitCode,
                await standardOutput,
                await standardError);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }

            if (standardOutput is not null && standardError is not null)
            {
                await Task.WhenAll(standardOutput, standardError);
            }

            return new ResticProcessResult(130, [], []);
        }
        catch (Exception exception) when (
            exception is Win32Exception
            or FileNotFoundException
            or DirectoryNotFoundException)
        {
            return ResticProcessResult.Failed(BackupFailureReason.ExecutionUnavailable);
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static BackupOperationResult ParseRepositoryOperation(
        ResticProcessResult processResult)
    {
        if (processResult.FailureReason is { } failureReason)
        {
            return new BackupOperationResult(
                BackupOperationState.Failed,
                FailureReason: failureReason);
        }

        if (processResult.ExitCode == 130)
        {
            return new BackupOperationResult(BackupOperationState.Cancelled);
        }

        var problems = processResult.StandardError
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .ToArray();
        return processResult.ExitCode == 0
            ? new BackupOperationResult(BackupOperationState.Complete, Problems: problems)
            : new BackupOperationResult(
                BackupOperationState.Failed,
                Problems: problems,
                FailureReason: ResticJsonParser.GetFailureReason(
                    processResult.ExitCode,
                    problems));
    }

    private async Task<string?> CheckMassChangeSafeguardAsync(
        BackupRequest request,
        string snapshotId,
        IReadOnlyList<string> backupOutput,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<BackupSnapshot> snapshots;
        try
        {
            snapshots = await ListSnapshotsAsync(
                request.RepositoryId,
                cancellationToken);
        }
        catch (Exception exception) when (
            exception is ResticCommandException
            or InvalidDataException
            or IOException)
        {
            return "Mass-change check unavailable; retention held.";
        }

        var sourceFullPath = Path.GetFullPath(request.SourcePath);
        var previous = snapshots
            .Where(snapshot =>
                snapshot.Id != snapshotId &&
                snapshot.Paths.Any(path =>
                    string.Equals(
                        Path.GetFullPath(path),
                        sourceFullPath,
                        OperatingSystem.IsWindows()
                            ? StringComparison.OrdinalIgnoreCase
                            : StringComparison.Ordinal)))
            .OrderByDescending(snapshot => snapshot.CreatedAtUtc)
            .FirstOrDefault();
        if (previous is null)
        {
            return null;
        }

        var diffProcess = await RunAsync(
            request.RepositoryId,
            [
                "--repo",
                ResolveRepository(request.RepositoryId),
                "--json",
                "diff",
                previous.Id,
                snapshotId
            ],
            cancellationToken);
        if (diffProcess.ExitCode == 130)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        if (diffProcess.ExitCode != 0 ||
            diffProcess.FailureReason is not null)
        {
            return "Mass-change check failed; retention held.";
        }

        try
        {
            var summary = ResticJsonParser.ParseBackupChangeSummary(
                backupOutput);
            var diff = ResticJsonParser.ParseDiffStatistics(
                diffProcess.StandardOutput);
            var baselineFiles = checked(
                summary.TotalFilesProcessed + diff.RemovedFiles);
            if (baselineFiles <= 0)
            {
                return null;
            }

            var changedFiles = checked(
                diff.ChangedFiles + diff.AddedFiles + diff.RemovedFiles);
            if (changedFiles * 100 > baselineFiles * 30)
            {
                var percent = (changedFiles * 100.0) / baselineFiles;
                return $"Mass-change safeguard held retention: {percent:F1}% of files changed, added or removed.";
            }

            return null;
        }
        catch (Exception exception) when (
            exception is InvalidDataException
            or OverflowException)
        {
            return "Mass-change check failed; retention held.";
        }
    }

    private static void AddRetentionArgument(
        List<string> arguments,
        string option,
        int? count)
    {
        if (count is null)
        {
            return;
        }

        if (count <= 0)
        {
            throw new ArgumentOutOfRangeException(
                option,
                "Retention counts must be greater than zero.");
        }

        arguments.Add(option);
        arguments.Add(count.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private List<string> CreateRetentionArguments(
        string repositoryId,
        BackupRetentionPolicy policy,
        bool dryRun)
    {
        var arguments = new List<string>
        {
            "--repo",
            ResolveRepository(repositoryId),
            "--json",
            "forget"
        };
        if (dryRun)
        {
            arguments.Add("--dry-run");
        }

        AddRetentionArgument(arguments, "--keep-last", policy.KeepLast);
        AddRetentionArgument(arguments, "--keep-hourly", policy.KeepHourly);
        AddRetentionArgument(arguments, "--keep-daily", policy.KeepDaily);
        AddRetentionArgument(arguments, "--keep-weekly", policy.KeepWeekly);
        AddRetentionArgument(arguments, "--keep-monthly", policy.KeepMonthly);
        AddRetentionArgument(arguments, "--keep-yearly", policy.KeepYearly);
        if (arguments.Count == 4 ||
            (dryRun && arguments.Count == 5))
        {
            throw new ArgumentException(
                "At least one retention period must be configured.",
                nameof(policy));
        }

        return arguments;
    }

    private string ResolveRepository(string repositoryId)
    {
        if (!_options.Repositories.TryGetValue(repositoryId, out var repositoryPath) ||
            string.IsNullOrWhiteSpace(repositoryPath))
        {
            throw new KeyNotFoundException(
                $"No restic repository is configured for logical identifier '{repositoryId}'.");
        }

        return Path.GetFullPath(repositoryPath);
    }

    private static void ValidateIdentifier(string repositoryId) =>
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryId);

    private static async Task<string[]> ReadAllLinesAsync(
        StreamReader reader,
        Action<string>? observer = null)
    {
        var lines = new List<string>();
        while (await reader.ReadLineAsync() is { } line)
        {
            lines.Add(line);
            observer?.Invoke(line);
        }

        return lines.ToArray();
    }

    private void PublishRunningProgress(
        Guid operationId,
        string repositoryId,
        string line)
    {
        if (ResticJsonParser.TryParseBackupRunningProgress(
                operationId,
                repositoryId,
                line,
                out var progress))
        {
            PublishProgress(progress);
        }
    }

    private void PublishRestoreProgress(
        Guid operationId,
        string repositoryId,
        string line)
    {
        if (ResticJsonParser.TryParseRestoreRunningProgress(
                operationId,
                repositoryId,
                line,
                out var progress))
        {
            PublishProgress(progress);
        }
    }

    private void PublishProgress(BackupProgress progress) =>
        ProgressChanged?.Invoke(progress);

    private sealed record ResticProcessResult(
        int ExitCode,
        IReadOnlyList<string> StandardOutput,
        IReadOnlyList<string> StandardError,
        BackupFailureReason? FailureReason = null)
    {
        public static ResticProcessResult Failed(BackupFailureReason reason)
        {
            var code = reason == BackupFailureReason.ExecutionUnavailable ? 127 : 1;
            return new ResticProcessResult(code, [], [], reason);
        }
    }
}
