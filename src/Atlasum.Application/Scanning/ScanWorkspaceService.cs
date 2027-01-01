using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;
using Atlasum.Core.Reporting;

namespace Atlasum.Application.Scanning;

/// <summary>
/// Coordinates read-only scanning, bounded persistence and diagnostic progress reporting.
/// </summary>
public sealed class ScanWorkspaceService
{
    private const int PersistenceBatchSize = 1_000;
    private const int ProgressReportInterval = 250;

    private readonly IFileScanner _fileScanner;
    private readonly IScanSessionRepository _scanSessionRepository;
    private readonly StorageVolumeRegistrationService? _storageVolumeRegistration;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Creates the scan use case over filesystem and session persistence ports.
    /// </summary>
    public ScanWorkspaceService(
        IFileScanner fileScanner,
        IScanSessionRepository scanSessionRepository,
        TimeProvider? timeProvider = null,
        StorageVolumeRegistrationService? storageVolumeRegistration = null)
    {
        _fileScanner = fileScanner ?? throw new ArgumentNullException(nameof(fileScanner));
        _scanSessionRepository = scanSessionRepository ?? throw new ArgumentNullException(nameof(scanSessionRepository));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _storageVolumeRegistration = storageVolumeRegistration;
    }

    /// <summary>
    /// Scans a workspace, persists its facts and returns a structured report without changing user files.
    /// </summary>
    public ScanWorkspaceResult Execute(
        ScanWorkspaceRequest request,
        IProgress<ScanWorkspaceProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.RootPath);

        var rootPath = Path.GetFullPath(request.RootPath);
        var scanOptions = request.Options ?? new ScanOptions();
        var startedAtUtc = UtcNow();
        var reportBuilder = new ScanReportBuilder(rootPath);
        var metrics = new ScanMetrics(startedAtUtc);
        var storageVolumeId = _storageVolumeRegistration?.RegisterRoot(rootPath);
        ReportProgress(metrics, progress);

        var scanId = _scanSessionRepository is IIncrementalScanSessionRepository incrementalRepository
            ? PersistIncrementally(incrementalRepository, rootPath, scanOptions, reportBuilder, metrics, storageVolumeId, progress, cancellationToken)
            : PersistInMemory(rootPath, scanOptions, reportBuilder, metrics, storageVolumeId, progress, cancellationToken);

        var completedAtUtc = UtcNow();
        ReportProgress(metrics, progress);

        return new ScanWorkspaceResult(
            scanId,
            startedAtUtc,
            completedAtUtc,
            reportBuilder.Build(),
            _scanSessionRepository is IIncrementalScanSessionRepository);
    }

    private Guid PersistIncrementally(
        IIncrementalScanSessionRepository repository,
        string rootPath,
        ScanOptions scanOptions,
        ScanReportBuilder reportBuilder,
        ScanMetrics metrics,
        long? storageVolumeId,
        IProgress<ScanWorkspaceProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var writer = repository.Begin(
            rootPath,
            metrics.StartedAtUtc,
            storageVolumeId,
            PreserveMissingFiles(scanOptions));
        var files = new List<FileRecord>(PersistenceBatchSize);
        var errors = new List<ScanError>(PersistenceBatchSize);

        foreach (var scanEvent in _fileScanner.Scan(rootPath, scanOptions, cancellationToken))
        {
            RegisterScanEvent(scanEvent, reportBuilder, metrics, progress);

            switch (scanEvent)
            {
                case FileDiscovered fileDiscovered:
                    files.Add(fileDiscovered.File);
                    break;
                case ScanFailed scanFailed:
                    errors.Add(scanFailed.Error);
                    break;
            }

            if (files.Count + errors.Count >= PersistenceBatchSize)
            {
                writer.Append(files, errors);
                files.Clear();
                errors.Clear();
            }
        }

        writer.Append(files, errors);
        writer.Complete(UtcNow());
        return writer.ScanId;
    }

    private Guid PersistInMemory(
        string rootPath,
        ScanOptions scanOptions,
        ScanReportBuilder reportBuilder,
        ScanMetrics metrics,
        long? storageVolumeId,
        IProgress<ScanWorkspaceProgress>? progress,
        CancellationToken cancellationToken)
    {
        var files = new List<FileRecord>();
        var errors = new List<ScanError>();

        foreach (var scanEvent in _fileScanner.Scan(rootPath, scanOptions, cancellationToken))
        {
            RegisterScanEvent(scanEvent, reportBuilder, metrics, progress);

            switch (scanEvent)
            {
                case FileDiscovered fileDiscovered:
                    files.Add(fileDiscovered.File);
                    break;
                case ScanFailed scanFailed:
                    errors.Add(scanFailed.Error);
                    break;
            }
        }

        var completedAtUtc = UtcNow();
        var session = ScanSession.Create(
            rootPath,
            metrics.StartedAtUtc,
            completedAtUtc,
            files,
            errors,
            storageVolumeId,
            PreserveMissingFiles(scanOptions));
        _scanSessionRepository.Save(session);
        return session.Id;
    }

    private static bool PreserveMissingFiles(ScanOptions options) =>
        !options.IncludeHiddenAndSystemFiles ||
        !options.FollowReparsePoints ||
        options.MaximumDepth is not null ||
        options.ExcludedDirectoryPaths.Any(path => !string.IsNullOrWhiteSpace(path));

    private void RegisterScanEvent(
        ScanEvent scanEvent,
        ScanReportBuilder reportBuilder,
        ScanMetrics metrics,
        IProgress<ScanWorkspaceProgress>? progress)
    {
        reportBuilder.Add(scanEvent);

        switch (scanEvent)
        {
            case FileDiscovered fileDiscovered:
                metrics.DiscoveredFileCount++;
                metrics.DiscoveredSizeBytes += fileDiscovered.File.SizeBytes;
                break;
            case ScanFailed:
                metrics.ErrorCount++;
                break;
        }

        metrics.ProcessedEventCount++;
        if (metrics.ProcessedEventCount % ProgressReportInterval == 0 || scanEvent is ScanFailed)
        {
            ReportProgress(metrics, progress);
        }
    }

    private void ReportProgress(ScanMetrics metrics, IProgress<ScanWorkspaceProgress>? progress)
    {
        progress?.Report(new ScanWorkspaceProgress(
            metrics.DiscoveredFileCount,
            metrics.ErrorCount,
            metrics.DiscoveredSizeBytes,
            UtcNow() - metrics.StartedAtUtc));
    }

    private DateTime UtcNow()
    {
        return _timeProvider.GetUtcNow().UtcDateTime;
    }

    private sealed class ScanMetrics(DateTime startedAtUtc)
    {
        public DateTime StartedAtUtc { get; } = startedAtUtc;

        public long ProcessedEventCount { get; set; }

        public long DiscoveredFileCount { get; set; }

        public long ErrorCount { get; set; }

        public long DiscoveredSizeBytes { get; set; }
    }
}