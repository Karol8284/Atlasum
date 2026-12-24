using Atlasum.Application.Scanning;
using Atlasum.Core.Inventory;
using Atlasum.Core.Catalog;
using Atlasum.Core.Analysis;
using Atlasum.Core.Archives;
using Atlasum.Core.Backup;
using Atlasum.Core.Content;
using Atlasum.Core.Export;
using Atlasum.Core.Operations;
using Atlasum.Core.Organization;
using Atlasum.Core.Persistence;
using Atlasum.Core.Reporting;
using Atlasum.Core.ScanProfiles;

namespace Atlasum.ConsoleApp;

public sealed class ConsoleApplication
{
    private readonly ScanWorkspaceService _scanWorkspaceService;
    private readonly ScanSessionRecoveryService _scanSessionRecoveryService;
    private readonly IScanSessionRepository _scanSessionRepository;
    private readonly PersonalCatalogService _personalCatalogService;
    private readonly WorkspaceOperationService _workspaceOperationService;
    private readonly ScanProfileService _scanProfileService;

    public ConsoleApplication(
        ScanWorkspaceService scanWorkspaceService,
        ScanSessionRecoveryService scanSessionRecoveryService,
        IScanSessionRepository scanSessionRepository,
        PersonalCatalogService personalCatalogService,
        WorkspaceOperationService workspaceOperationService,
        ScanProfileService scanProfileService)
    {
        _scanWorkspaceService = scanWorkspaceService ?? throw new ArgumentNullException(nameof(scanWorkspaceService));
        _scanSessionRecoveryService = scanSessionRecoveryService ?? throw new ArgumentNullException(nameof(scanSessionRecoveryService));
        _scanSessionRepository = scanSessionRepository ?? throw new ArgumentNullException(nameof(scanSessionRepository));
        _personalCatalogService = personalCatalogService ?? throw new ArgumentNullException(nameof(personalCatalogService));
        _workspaceOperationService = workspaceOperationService ?? throw new ArgumentNullException(nameof(workspaceOperationService));
        _scanProfileService = scanProfileService ?? throw new ArgumentNullException(nameof(scanProfileService));
    }

    public int Run(
        IReadOnlyList<string> args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (args.Count == 0 || IsHelpCommand(args[0]))
        {
            WriteHelp(output);
            return 0;
        }

        if (string.Equals(args[0], "history", StringComparison.OrdinalIgnoreCase))
        {
            return RunHistory(args, output, error);
        }

        if (string.Equals(args[0], "report", StringComparison.OrdinalIgnoreCase))
        {
            return RunReport(args, output, error);
        }

        if (string.Equals(args[0], "catalog", StringComparison.OrdinalIgnoreCase))
        {
            return RunCatalog(args, output, error);
        }

        if (string.Equals(args[0], "plan", StringComparison.OrdinalIgnoreCase))
        {
            return RunPlan(args, output, error);
        }

        if (string.Equals(args[0], "analyze", StringComparison.OrdinalIgnoreCase))
        {
            return RunAnalysis(args, output, error);
        }

        if (string.Equals(args[0], "export", StringComparison.OrdinalIgnoreCase))
        {
            return RunExport(args, output, error);
        }

        if (string.Equals(args[0], "archive", StringComparison.OrdinalIgnoreCase))
        {
            return RunArchive(args, output, error);
        }

        if (string.Equals(args[0], "backup", StringComparison.OrdinalIgnoreCase))
        {
            return RunBackup(args, output, error);
        }

        if (string.Equals(args[0], "recommend", StringComparison.OrdinalIgnoreCase))
        {
            return RunRecommendations(args, output, error);
        }

        if (string.Equals(args[0], "profile", StringComparison.OrdinalIgnoreCase))
        {
            return RunProfile(args, output, error);
        }

        if (!string.Equals(args[0], "scan", StringComparison.OrdinalIgnoreCase))
        {
            error.WriteLine($"Unknown command: {args[0]}");
            WriteHelp(error);
            return 2;
        }

        if (args.Count < 2 || string.IsNullOrWhiteSpace(args[1]))
        {
            error.WriteLine("Usage: atlasum scan <folder> [--include-hidden] [--follow-reparse] [--max-depth <depth>] [--exclude <folder>]");
            return 2;
        }

        try
        {
            var (rootPath, scanOptions) = ResolveScanTarget(args);
            var scanResult = _scanWorkspaceService.Execute(
                new ScanWorkspaceRequest(rootPath, scanOptions),
                cancellationToken: cancellationToken);
            var report = scanResult.Report;
            WriteReport(report, output);
            output.WriteLine();
            output.WriteLine($"Scan ID: {scanResult.ScanId:D}");

            return report.Errors.Count == 0 ? 0 : 1;
        }
        catch (OperationCanceledException)
        {
            error.WriteLine("Scan cancelled.");
            return 130;
        }
        catch (DirectoryNotFoundException exception)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
        catch (UnauthorizedAccessException exception)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
        catch (IOException exception)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
    }

    private static ScanOptions ParseScanOptions(IEnumerable<string> optionArguments)
    {
        var includeHiddenAndSystemFiles = false;
        var followReparsePoints = false;
        int? maximumDepth = null;
        var excludedDirectories = new List<string>();
        var options = optionArguments.ToArray();

        for (var index = 0; index < options.Length; index++)
        {
            switch (options[index].ToLowerInvariant())
            {
                case "--include-hidden":
                    includeHiddenAndSystemFiles = true;
                    break;
                case "--follow-reparse":
                    followReparsePoints = true;
                    break;
                case "--max-depth" when index + 1 < options.Length
                    && int.TryParse(options[++index], out var parsedMaximumDepth)
                    && parsedMaximumDepth >= 0:
                    maximumDepth = parsedMaximumDepth;
                    break;
                case "--exclude" when index + 1 < options.Length
                    && !string.IsNullOrWhiteSpace(options[++index]):
                    excludedDirectories.Add(options[index]);
                    break;
                default:
                    throw new ArgumentException($"Unknown or invalid scan option: {options[index]}");
            }
        }

        return new ScanOptions
        {
            IncludeHiddenAndSystemFiles = includeHiddenAndSystemFiles,
            FollowReparsePoints = followReparsePoints,
            MaximumDepth = maximumDepth,
            ExcludedDirectoryPaths = excludedDirectories
        };
    }

    private (string RootPath, ScanOptions Options) ResolveScanTarget(IReadOnlyList<string> args)
    {
        if (!string.Equals(args[1], "--profile", StringComparison.OrdinalIgnoreCase))
        {
            return (Path.GetFullPath(args[1]), ParseScanOptions(args.Skip(2)));
        }

        if (args.Count != 3 || string.IsNullOrWhiteSpace(args[2]))
        {
            throw new ArgumentException("Usage: atlasum scan --profile <name>");
        }

        var profile = _scanProfileService.Get(args[2]);
        if (profile is null)
        {
            throw new ArgumentException($"Scan profile was not found: {args[2]}");
        }

        return (profile.RootPath, profile.ToScanOptions());
    }

    private int RunHistory(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        if (args.Count >= 2 && string.Equals(args[1], "incomplete", StringComparison.OrdinalIgnoreCase))
        {
            return RunIncompleteHistory(args, output, error);
        }

        if (args.Count == 4
            && string.Equals(args[1], "discard-incomplete", StringComparison.OrdinalIgnoreCase)
            && string.Equals(args[3], "--confirm", StringComparison.Ordinal))
        {
            return DiscardIncompleteHistory(args[2], output, error);
        }

        if (args.Count > 2 || (args.Count == 2 && (!int.TryParse(args[1], out var take) || take <= 0)))
        {
            WriteHistoryHelp(error);
            return 2;
        }

        var count = args.Count == 2 ? int.Parse(args[1]) : 20;
        var sessions = _scanSessionRepository.ListRecent(count);

        if (sessions.Count == 0)
        {
            output.WriteLine("No stored scans.");
            return 0;
        }

        foreach (var session in sessions)
        {
            output.WriteLine(
                $"{session.Id:D}  {session.CompletedAtUtc:O}  {session.FileCount} files  " +
                $"{FormatBytes(session.TotalSizeBytes)}  {session.ErrorCount} errors  {session.RootPath}");
        }

        return 0;
    }

    private int RunIncompleteHistory(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        if (args.Count > 3 || (args.Count == 3 && (!int.TryParse(args[2], out var take) || take <= 0)))
        {
            WriteHistoryHelp(error);
            return 2;
        }

        try
        {
            var count = args.Count == 3 ? int.Parse(args[2]) : 20;
            var sessions = _scanSessionRecoveryService.ListIncomplete(count);
            if (sessions.Count == 0)
            {
                output.WriteLine("No incomplete scans.");
                return 0;
            }

            foreach (var session in sessions)
            {
                output.WriteLine(
                    $"{session.Id:D}  started {session.StartedAtUtc:O}  {session.FileCount} files  " +
                    $"{FormatBytes(session.TotalSizeBytes)}  {session.ErrorCount} errors  {session.RootPath}");
            }

            return 0;
        }
        catch (NotSupportedException exception)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
    }

    private int DiscardIncompleteHistory(string scanIdValue, TextWriter output, TextWriter error)
    {
        if (!Guid.TryParse(scanIdValue, out var scanId))
        {
            error.WriteLine($"Invalid scan ID: {scanIdValue}");
            return 2;
        }

        try
        {
            output.WriteLine(_scanSessionRecoveryService.DiscardIncomplete(scanId)
                ? "Incomplete scan data discarded. No files were changed."
                : "No incomplete scan was found with that ID.");
            return 0;
        }
        catch (NotSupportedException exception)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
    }

    private int RunReport(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        if (args.Count is < 2 or > 3)
        {
            error.WriteLine("Usage: atlasum report <summary|extensions|largest-files|folders|errors> [scan-id]");
            return 2;
        }

        var session = args.Count == 3
            ? TryGetSession(args[2], error)
            : _scanSessionRepository.GetLatest();

        if (session is null)
        {
            if (args.Count == 2)
            {
                error.WriteLine("No stored scan is available.");
            }

            return 1;
        }

        var reportBuilder = new ScanReportBuilder(session.RootPath);
        foreach (var file in session.Files)
        {
            reportBuilder.Add(new FileDiscovered(file));
        }

        foreach (var scanError in session.Errors)
        {
            reportBuilder.Add(new ScanFailed(scanError));
        }

        var report = reportBuilder.Build();
        var reportName = args[1].ToLowerInvariant();

        switch (reportName)
        {
            case "summary":
                WriteSummary(report, output);
                break;
            case "extensions":
                WriteExtensions(report, output);
                break;
            case "largest-files":
                WriteLargestFiles(report, output);
                break;
            case "folders":
                WriteLargestFolders(report, output);
                break;
            case "errors":
                WriteErrors(report, output);
                break;
            default:
                error.WriteLine($"Unknown report: {args[1]}");
                return 2;
        }

        return 0;
    }

    private ScanSession? TryGetSession(string value, TextWriter error)
    {
        if (!Guid.TryParse(value, out var scanId))
        {
            error.WriteLine($"Invalid scan ID: {value}");
            return null;
        }

        var session = _scanSessionRepository.Get(scanId);
        if (session is null)
        {
            error.WriteLine($"Scan was not found: {scanId:D}");
        }

        return session;
    }

    private int RunCatalog(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        if (args.Count < 2)
        {
            WriteCatalogHelp(error);
            return 2;
        }

        try
        {
            switch (args[1].ToLowerInvariant())
            {
                case "set-category" when args.Count == 4:
                    WriteCatalogEntry(_personalCatalogService.SetCategory(args[2], args[3]), output);
                    return 0;
                case "clear-category" when args.Count == 3:
                    WriteCatalogMutation(_personalCatalogService.ClearCategory(args[2]), output);
                    return 0;
                case "add-tag" when args.Count == 4:
                    WriteCatalogEntry(_personalCatalogService.AddTag(args[2], args[3]), output);
                    return 0;
                case "remove-tag" when args.Count == 4:
                    WriteCatalogMutation(_personalCatalogService.RemoveTag(args[2], args[3]), output);
                    return 0;
                case "set-note" when args.Count >= 4:
                    WriteCatalogEntry(_personalCatalogService.SetNote(args[2], string.Join(' ', args.Skip(3))), output);
                    return 0;
                case "relate" when args.Count == 5:
                    WriteCatalogEntry(_personalCatalogService.AddRelation(args[2], args[3], args[4]), output);
                    return 0;
                case "remove-relation" when args.Count == 5:
                    WriteCatalogMutation(_personalCatalogService.RemoveRelation(args[2], args[3], args[4]), output);
                    return 0;
                case "delete" when args.Count == 3:
                    output.WriteLine(_personalCatalogService.Delete(args[2])
                        ? "Catalog annotation deleted."
                        : "This path has no catalog annotation.");
                    return 0;
                case "show" when args.Count == 3:
                    var entry = _personalCatalogService.Get(args[2]);
                    if (entry is null)
                    {
                        output.WriteLine("This path has no catalog annotation.");
                        return 0;
                    }

                    WriteCatalogEntry(entry, output);
                    return 0;
                case "search" when args.Count >= 3:
                    foreach (var result in _personalCatalogService.Search(string.Join(' ', args.Skip(2))))
                    {
                        WriteCatalogEntry(result, output);
                        output.WriteLine();
                    }

                    return 0;
                default:
                    WriteCatalogHelp(error);
                    return 2;
            }
        }
        catch (ArgumentException exception)
        {
            error.WriteLine(exception.Message);
            return 2;
        }
    }

    private int RunPlan(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        if (args.Count < 2)
        {
            WritePlanHelp(error);
            return 2;
        }

        try
        {
            switch (args[1].ToLowerInvariant())
            {
                case "create-directory" when args.Count >= 4:
                    WritePlan(_workspaceOperationService.CreateDirectoryPlan(args[2], args[3], JoinReason(args, 4)), output);
                    return 0;
                case "move" when args.Count >= 5:
                    WritePlan(_workspaceOperationService.CreateMovePlan(args[2], args[3], args[4], JoinReason(args, 5)), output);
                    return 0;
                case "copy" when args.Count >= 5:
                    WritePlan(_workspaceOperationService.CreateCopyPlan(args[2], args[3], args[4], JoinReason(args, 5)), output);
                    return 0;
                case "rename" when args.Count >= 5:
                    WritePlan(_workspaceOperationService.CreateRenamePlan(args[2], args[3], args[4], JoinReason(args, 5)), output);
                    return 0;
                case "delete" when args.Count >= 4:
                    WritePlan(_workspaceOperationService.CreateDeleteToRecycleBinPlan(args[2], args[3], JoinReason(args, 4)), output);
                    return 0;
                case "validate" when args.Count == 3:
                    return WriteValidation(ParsePlanId(args[2]), output);
                case "approve" when args.Count == 3:
                    WritePlan(_workspaceOperationService.Approve(ParsePlanId(args[2])), output);
                    return 0;
                case "execute" when args.Count == 4 && string.Equals(args[3], "--confirm", StringComparison.Ordinal):
                    WritePlan(_workspaceOperationService.Execute(ParsePlanId(args[2])), output);
                    return 0;
                case "undo" when args.Count == 4 && string.Equals(args[3], "--confirm", StringComparison.Ordinal):
                    WritePlan(_workspaceOperationService.Undo(ParsePlanId(args[2])), output);
                    return 0;
                case "show" when args.Count == 3:
                    return WritePlanDetails(ParsePlanId(args[2]), output, error);
                case "list" when args.Count is 2 or 3:
                    return WritePlanList(args, output, error);
                default:
                    WritePlanHelp(error);
                    return 2;
            }
        }
        catch (ArgumentException exception)
        {
            error.WriteLine(exception.Message);
            return 2;
        }
        catch (InvalidOperationException exception)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
        catch (KeyNotFoundException exception)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
    }

    private int RunAnalysis(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        if (args.Count < 2)
        {
            WriteAnalysisHelp(error);
            return 2;
        }

        if (string.Equals(args[1], "compare", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Count != 4)
            {
                error.WriteLine("Usage: atlasum analyze compare <older-scan-id> <newer-scan-id>");
                return 2;
            }

            var older = TryGetSession(args[2], error);
            var newer = TryGetSession(args[3], error);
            if (older is null || newer is null)
            {
                return 1;
            }

            WriteSnapshotDifference(new SnapshotDifferenceAnalyzer().Compare(older.Files, newer.Files), output);
            return 0;
        }

        if (args.Count > 3)
        {
            WriteAnalysisHelp(error);
            return 2;
        }

        var session = args.Count == 3
            ? TryGetSession(args[2], error)
            : _scanSessionRepository.GetLatest();
        if (session is null)
        {
            if (args.Count == 2)
            {
                error.WriteLine("No stored scan is available.");
            }

            return 1;
        }

        switch (args[1].ToLowerInvariant())
        {
            case "duplicates":
                WriteDuplicateCandidates(new DuplicateCandidateAnalyzer().Analyze(session.Files), output);
                return 0;
            case "verify-duplicates":
                WriteVerifiedDuplicates(new DuplicateHashVerifier().Verify(session.RootPath, session.Files), output);
                return 0;
            case "folder-health":
                WriteFolderHealth(new FolderHealthAnalyzer().Analyze(session.Files), output);
                return 0;
            case "timeline":
                WriteTimeline(new ContentTimelineAnalyzer().Analyze(session.Files), output);
                return 0;
            case "file-types":
                WriteFileTypes(new FileSignatureAnalyzer().Analyze(session.RootPath, session.Files), output);
                return 0;
            default:
                WriteAnalysisHelp(error);
                return 2;
        }
    }

    private int RunExport(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        if (args.Count is < 3 or > 4)
        {
            error.WriteLine("Usage: atlasum export <json|csv> <output-path> [scan-id]");
            return 2;
        }

        var session = args.Count == 4
            ? TryGetSession(args[3], error)
            : _scanSessionRepository.GetLatest();
        if (session is null)
        {
            if (args.Count == 3)
            {
                error.WriteLine("No stored scan is available.");
            }

            return 1;
        }

        try
        {
            var outputPath = Path.GetFullPath(args[2]);
            var parentDirectoryPath = Path.GetDirectoryName(outputPath);
            if (string.IsNullOrWhiteSpace(parentDirectoryPath) || !Directory.Exists(parentDirectoryPath))
            {
                error.WriteLine("The export parent directory must already exist.");
                return 1;
            }

            if (File.Exists(outputPath))
            {
                error.WriteLine("The export file already exists; refusing to overwrite it.");
                return 1;
            }

            var serializer = new ScanExportSerializer();
            var content = args[1].ToLowerInvariant() switch
            {
                "json" => serializer.ToJson(session),
                "csv" => serializer.ToCsv(session),
                _ => null
            };

            if (content is null)
            {
                error.WriteLine($"Unknown export format: {args[1]}");
                return 2;
            }

            File.WriteAllText(outputPath, content, System.Text.Encoding.UTF8);
            output.WriteLine($"Export created: {outputPath}");
            return 0;
        }
        catch (IOException exception)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
        catch (UnauthorizedAccessException exception)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
    }

    private static int RunArchive(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        if (args.Count != 3 || !string.Equals(args[1], "inspect", StringComparison.OrdinalIgnoreCase))
        {
            error.WriteLine("Usage: atlasum archive inspect <zip-path>");
            return 2;
        }

        try
        {
            using var archiveStream = File.OpenRead(args[2]);
            var result = new ZipArchiveInspector().Inspect(archiveStream);
            output.WriteLine($"Status: {result.Status}");
            output.WriteLine($"Entries: {result.EntryCount}");
            output.WriteLine($"Compressed size: {FormatBytes(result.TotalCompressedSizeBytes)}");
            output.WriteLine($"Declared uncompressed size: {FormatBytes(result.TotalUncompressedSizeBytes)}");

            foreach (var warning in result.Warnings)
            {
                output.WriteLine($"Warning: {warning}");
            }

            foreach (var entry in result.Entries)
            {
                output.WriteLine($"  {entry.Path}  {FormatBytes(entry.UncompressedSizeBytes)}");
            }

            return result.Status == ArchiveInspectionStatus.Completed ? 0 : 1;
        }
        catch (InvalidDataException exception)
        {
            error.WriteLine($"The archive is invalid: {exception.Message}");
            return 1;
        }
        catch (IOException exception)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
        catch (UnauthorizedAccessException exception)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
    }

    private static int RunBackup(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        if (args.Count is < 4 or > 5 || !string.Equals(args[1], "verify", StringComparison.OrdinalIgnoreCase)
            || (args.Count == 5 && !string.Equals(args[4], "--hash", StringComparison.OrdinalIgnoreCase)))
        {
            error.WriteLine("Usage: atlasum backup verify <source-root> <backup-root> [--hash]");
            return 2;
        }

        try
        {
            var result = new BackupVerifier().Verify(args[2], args[3], verifyHashes: args.Count == 5);
            output.WriteLine($"Source files: {result.SourceFileCount}");
            output.WriteLine($"Verified files: {result.VerifiedFileCount}");
            WritePathList("Missing", result.MissingPaths, output);
            WritePathList("Mismatched", result.MismatchedPaths, output);
            WritePathList("Errors", result.Errors, output);
            return result.IsHealthy ? 0 : 1;
        }
        catch (DirectoryNotFoundException exception)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
        catch (IOException exception)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
        catch (UnauthorizedAccessException exception)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
    }

    private int RunRecommendations(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        if (args.Count is < 2 or > 3)
        {
            WriteRecommendationHelp(error);
            return 2;
        }

        var session = args.Count == 3
            ? TryGetSession(args[2], error)
            : _scanSessionRepository.GetLatest();
        if (session is null)
        {
            if (args.Count == 2)
            {
                error.WriteLine("No stored scan is available.");
            }

            return 1;
        }

        switch (args[1].ToLowerInvariant())
        {
            case "organization":
                foreach (var recommendation in new OrganizationRulesEngine().Analyze(session.Files))
                {
                    output.WriteLine(
                        $"{recommendation.RelativePath} -> {recommendation.SuggestedCategoryPath} " +
                        $"({recommendation.Confidence:P0}) - {recommendation.Reason}");
                }

                return 0;
            case "plan-preview":
                WriteOrganizationPlanPreview(
                    new OrganizationPlanPreviewGenerator().Generate(
                        session.Files,
                        new OrganizationRulesEngine().Analyze(session.Files)),
                    output);
                return 0;
            case "naming":
                foreach (var file in session.Files)
                {
                    var preview = new NamingPolicy().CreateDatePrefixedPreview(file);
                    output.WriteLine($"{preview.SourceFileName} -> {preview.SuggestedFileName} ({(preview.IsValid ? "valid" : preview.ValidationError)})");
                }

                return 0;
            default:
                WriteRecommendationHelp(error);
                return 2;
        }
    }

    private int RunProfile(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        if (args.Count < 2)
        {
            WriteProfileHelp(error);
            return 2;
        }

        try
        {
            switch (args[1].ToLowerInvariant())
            {
                case "save" when args.Count >= 4:
                    var profile = _scanProfileService.Save(args[2], args[3], ParseScanOptions(args.Skip(4)));
                    WriteProfile(profile, output);
                    return 0;
                case "show" when args.Count == 3:
                    var existingProfile = _scanProfileService.Get(args[2]);
                    if (existingProfile is null)
                    {
                        error.WriteLine($"Scan profile was not found: {args[2]}");
                        return 1;
                    }

                    WriteProfile(existingProfile, output);
                    return 0;
                case "list" when args.Count == 2:
                    var profiles = _scanProfileService.List();
                    if (profiles.Count == 0)
                    {
                        output.WriteLine("No saved scan profiles.");
                        return 0;
                    }

                    foreach (var listedProfile in profiles)
                    {
                        output.WriteLine($"{listedProfile.Name}: {listedProfile.RootPath}");
                    }

                    return 0;
                default:
                    WriteProfileHelp(error);
                    return 2;
            }
        }
        catch (ArgumentException exception)
        {
            error.WriteLine(exception.Message);
            return 2;
        }
    }

    private int WriteValidation(Guid planId, TextWriter output)
    {
        var validation = _workspaceOperationService.Validate(planId);
        if (validation.IsValid)
        {
            output.WriteLine("Plan validation passed. Run 'atlasum plan approve <plan-id>' to approve it.");
            return 0;
        }

        output.WriteLine("Plan validation failed:");
        foreach (var validationError in validation.Errors)
        {
            output.WriteLine($"  - {validationError}");
        }

        return 1;
    }

    private int WritePlanDetails(Guid planId, TextWriter output, TextWriter error)
    {
        var plan = _workspaceOperationService.GetPlan(planId);
        if (plan is null)
        {
            error.WriteLine($"Operation plan was not found: {planId:D}");
            return 1;
        }

        WritePlan(plan, output);
        var journal = _workspaceOperationService.GetJournal(planId);
        if (journal.Count > 0)
        {
            output.WriteLine("Journal:");
            foreach (var entry in journal)
            {
                output.WriteLine($"  {entry.OccurredAtUtc:O}  {entry.EventType}: {entry.Message}");
            }
        }

        return 0;
    }

    private int WritePlanList(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        var count = 20;
        if (args.Count == 3 && (!int.TryParse(args[2], out count) || count <= 0))
        {
            error.WriteLine("Usage: atlasum plan list [count]");
            return 2;
        }

        var plans = _workspaceOperationService.ListRecentPlans(count);
        if (plans.Count == 0)
        {
            output.WriteLine("No stored operation plans.");
            return 0;
        }

        foreach (var plan in plans)
        {
            output.WriteLine($"{plan.Id:D}  {plan.Status,-10}  {plan.Type,-18}  {plan.SourcePath ?? plan.DestinationPath}");
        }

        return 0;
    }

    private static bool IsHelpCommand(string command)
    {
        return string.Equals(command, "help", StringComparison.OrdinalIgnoreCase)
            || command is "-h" or "--help";
    }

    private static void WriteHelp(TextWriter output)
    {
        output.WriteLine("Atlasum - local file inventory");
        output.WriteLine();
        output.WriteLine("Commands:");
        output.WriteLine("  atlasum help");
        output.WriteLine("  atlasum [--database <path>] scan <folder> [--include-hidden] [--follow-reparse] [--max-depth <depth>] [--exclude <folder>]");
        WriteHistoryHelp(output);
        output.WriteLine("  atlasum report <summary|extensions|largest-files|folders|errors> [scan-id]");
        WriteAnalysisHelp(output);
        output.WriteLine("  atlasum export <json|csv> <output-path> [scan-id]");
        output.WriteLine("  atlasum archive inspect <zip-path>");
        output.WriteLine("  atlasum backup verify <source-root> <backup-root> [--hash]");
        ConsoleDatabaseMaintenance.WriteHelp(output);
        ConsoleVaultPreview.WriteHelp(output);
        WriteRecommendationHelp(output);
        WriteProfileHelp(output);
        WriteCatalogHelp(output);
    }

    private static void WriteReport(ScanReport report, TextWriter output)
    {
        WriteSummary(report, output);

        output.WriteLine();
        WriteLargestFiles(report, output);

        output.WriteLine();
        WriteExtensions(report, output);

        output.WriteLine();
        WriteLargestFolders(report, output);

        if (report.Errors.Count > 0)
        {
            output.WriteLine();
            WriteErrors(report, output);
        }
    }

    private static void WriteHistoryHelp(TextWriter output)
    {
        output.WriteLine("  atlasum history [count]");
        output.WriteLine("  atlasum history incomplete [count]");
        output.WriteLine("  atlasum history discard-incomplete <scan-id> --confirm");
    }

    private static void WriteSummary(ScanReport report, TextWriter output)
    {
        output.WriteLine($"Scan root: {report.RootPath}");
        output.WriteLine($"Files: {report.FileCount}");
        output.WriteLine($"Total size: {FormatBytes(report.TotalSizeBytes)} ({report.TotalSizeBytes:N0} bytes)");
        output.WriteLine($"Errors: {report.Errors.Count}");
    }

    private static void WriteLargestFiles(ScanReport report, TextWriter output)
    {
        output.WriteLine("Largest files:");
        foreach (var file in report.LargestFiles)
        {
            output.WriteLine($"  {FormatBytes(file.SizeBytes),10}  {file.RelativePath}");
        }

    }

    private static void WriteExtensions(ScanReport report, TextWriter output)
    {
        output.WriteLine("Extensions:");
        foreach (var extension in report.Extensions)
        {
            output.WriteLine($"  {extension.Extension,-10} {extension.FileCount,8} files  {FormatBytes(extension.TotalSizeBytes),10}");
        }

    }

    private static void WriteLargestFolders(ScanReport report, TextWriter output)
    {
        output.WriteLine("Largest folders:");
        foreach (var folder in report.LargestFolders)
        {
            output.WriteLine($"  {FormatBytes(folder.TotalSizeBytes),10}  {folder.RelativePath} ({folder.FileCount} files)");
        }

    }

    private static void WriteErrors(ScanReport report, TextWriter output)
    {
        output.WriteLine("Scan errors:");
        foreach (var scanError in report.Errors)
        {
            output.WriteLine($"  {scanError.ErrorType}: {scanError.Path} - {scanError.Message}");
        }
    }

    private static void WriteCatalogHelp(TextWriter output)
    {
        output.WriteLine("  atlasum catalog set-category <path> <category>");
        output.WriteLine("  atlasum catalog clear-category <path>");
        output.WriteLine("  atlasum catalog add-tag <path> <tag>");
        output.WriteLine("  atlasum catalog remove-tag <path> <tag>");
        output.WriteLine("  atlasum catalog set-note <path> <note>");
        output.WriteLine("  atlasum catalog relate <source-path> <target-path> <relation-type>");
        output.WriteLine("  atlasum catalog remove-relation <source-path> <target-path> <relation-type>");
        output.WriteLine("  atlasum catalog delete <path>");
        output.WriteLine("  atlasum catalog show <path>");
        output.WriteLine("  atlasum catalog search <text>");
        WritePlanHelp(output);
    }

    private static void WriteCatalogEntry(CatalogEntry entry, TextWriter output)
    {
        output.WriteLine($"Path: {entry.ItemPath}");
        output.WriteLine($"Category: {entry.CategoryPath ?? "[none]"}");
        output.WriteLine($"Tags: {(entry.Tags.Count == 0 ? "[none]" : string.Join(", ", entry.Tags))}");
        output.WriteLine($"Note: {entry.Note ?? "[none]"}");

        if (entry.Relations.Count > 0)
        {
            output.WriteLine("Relations:");
            foreach (var relation in entry.Relations)
            {
                output.WriteLine($"  {relation.RelationType}: {relation.TargetPath}");
            }
        }
    }

    private static void WriteCatalogMutation(CatalogEntry? entry, TextWriter output)
    {
        if (entry is null)
        {
            output.WriteLine("The catalog annotation was removed or did not exist.");
            return;
        }

        WriteCatalogEntry(entry, output);
    }

    private static void WritePlanHelp(TextWriter output)
    {
        output.WriteLine("  atlasum plan create-directory <scope-root> <destination> [reason]");
        output.WriteLine("  atlasum plan move <scope-root> <source> <destination> [reason]");
        output.WriteLine("  atlasum plan copy <scope-root> <source> <destination> [reason]");
        output.WriteLine("  atlasum plan rename <scope-root> <source> <new-name> [reason]");
        output.WriteLine("  atlasum plan delete <scope-root> <source> [reason]");
        output.WriteLine("  atlasum plan validate <plan-id>");
        output.WriteLine("  atlasum plan approve <plan-id>");
        output.WriteLine("  atlasum plan execute <plan-id> --confirm");
        output.WriteLine("  atlasum plan undo <plan-id> --confirm");
        output.WriteLine("  atlasum plan show <plan-id>");
        output.WriteLine("  atlasum plan list [count]");
    }

    private static void WriteAnalysisHelp(TextWriter output)
    {
        output.WriteLine("  atlasum analyze duplicates [scan-id]");
        output.WriteLine("  atlasum analyze verify-duplicates [scan-id]");
        output.WriteLine("  atlasum analyze folder-health [scan-id]");
        output.WriteLine("  atlasum analyze timeline [scan-id]");
        output.WriteLine("  atlasum analyze file-types [scan-id]");
        output.WriteLine("  atlasum analyze compare <older-scan-id> <newer-scan-id>");
    }

    private static void WritePlan(WorkspaceOperationPlan plan, TextWriter output)
    {
        output.WriteLine($"Plan ID: {plan.Id:D}");
        output.WriteLine($"Status: {plan.Status}");
        output.WriteLine($"Operation: {plan.Type}");
        output.WriteLine($"Scope: {plan.ScopeRootPath}");
        if (plan.SourcePath is not null)
        {
            output.WriteLine($"Source: {plan.SourcePath}");
        }

        if (plan.DestinationPath is not null)
        {
            output.WriteLine($"Destination: {plan.DestinationPath}");
        }

        if (plan.Reason is not null)
        {
            output.WriteLine($"Reason: {plan.Reason}");
        }
    }

    private static void WriteDuplicateCandidates(IReadOnlyList<DuplicateCandidateGroup> groups, TextWriter output)
    {
        if (groups.Count == 0)
        {
            output.WriteLine("No duplicate candidates were found.");
            return;
        }

        output.WriteLine("Duplicate candidates require hash verification before any cleanup decision:");
        foreach (var group in groups)
        {
            output.WriteLine($"{group.Extension}  {FormatBytes(group.SizeBytes)} each  {group.Files.Count} files  potential {FormatBytes(group.ReclaimableBytesIfOneCopyIsKept)}");
            foreach (var file in group.Files)
            {
                output.WriteLine($"  {file.RelativePath}");
            }
        }
    }

    private static void WriteVerifiedDuplicates(DuplicateVerificationResult result, TextWriter output)
    {
        if (result.Groups.Count == 0)
        {
            output.WriteLine("No confirmed duplicates were found within the default 512 MB-per-file verification limit.");
        }

        foreach (var group in result.Groups)
        {
            output.WriteLine($"SHA-256 {group.Sha256}  {FormatBytes(group.SizeBytes)} each  {group.Files.Count} files  potential {FormatBytes(group.ReclaimableBytesIfOneCopyIsKept)}");
            foreach (var file in group.Files)
            {
                output.WriteLine($"  {file.RelativePath}");
            }
        }

        if (result.SkippedPaths.Count > 0)
        {
            output.WriteLine($"Skipped above size limit: {result.SkippedPaths.Count}");
        }

        if (result.Errors.Count > 0)
        {
            output.WriteLine($"Hash read errors: {result.Errors.Count}");
            foreach (var error in result.Errors)
            {
                output.WriteLine($"  {error}");
            }
        }
    }

    private static void WriteFolderHealth(IReadOnlyList<FolderHealthFinding> findings, TextWriter output)
    {
        if (findings.Count == 0)
        {
            output.WriteLine("No folder-health findings were detected.");
            return;
        }

        foreach (var finding in findings)
        {
            output.WriteLine($"{finding.Kind}: {finding.RelativePath} - {finding.Message}");
        }
    }

    private static void WriteTimeline(IReadOnlyList<TimelineEntry> entries, TextWriter output)
    {
        foreach (var entry in entries)
        {
            output.WriteLine($"{entry.Month:yyyy-MM}  {entry.FileCount} files  {FormatBytes(entry.TotalSizeBytes)}");
        }
    }

    private static void WriteFileTypes(IReadOnlyList<ContentTypeFinding> findings, TextWriter output)
    {
        var mismatches = findings.Where(finding => finding.HasExtensionMismatch).ToArray();
        var errors = findings.Where(finding => finding.Error is not null).ToArray();
        output.WriteLine($"Known types: {findings.Count(finding => finding.DetectedContentType is not null)}");
        output.WriteLine($"Extension mismatches: {mismatches.Length}");

        foreach (var mismatch in mismatches)
        {
            output.WriteLine($"  {mismatch.RelativePath}: {mismatch.DeclaredExtension} -> {mismatch.SuggestedExtension} ({mismatch.DetectedContentType})");
        }

        if (errors.Length > 0)
        {
            output.WriteLine($"Read errors: {errors.Length}");
            foreach (var finding in errors)
            {
                output.WriteLine($"  {finding.RelativePath}: {finding.Error}");
            }
        }
    }

    private static void WriteSnapshotDifference(SnapshotDifference difference, TextWriter output)
    {
        WriteDifferenceSection("Added", difference.AddedPaths, output);
        WriteDifferenceSection("Removed", difference.RemovedPaths, output);
        WriteDifferenceSection("Changed", difference.ChangedPaths, output);
    }

    private static void WriteDifferenceSection(string name, IReadOnlyList<string> paths, TextWriter output)
    {
        output.WriteLine($"{name}: {paths.Count}");
        foreach (var path in paths)
        {
            output.WriteLine($"  {path}");
        }
    }

    private static void WritePathList(string name, IReadOnlyList<string> paths, TextWriter output)
    {
        output.WriteLine($"{name}: {paths.Count}");
        foreach (var path in paths)
        {
            output.WriteLine($"  {path}");
        }
    }

    private static void WriteRecommendationHelp(TextWriter output)
    {
        output.WriteLine("  atlasum recommend organization [scan-id]");
        output.WriteLine("  atlasum recommend plan-preview [scan-id]");
        output.WriteLine("  atlasum recommend naming [scan-id]");
    }

    private static void WriteOrganizationPlanPreview(OrganizationPlanPreview preview, TextWriter output)
    {
        output.WriteLine($"Proposed moves: {preview.Items.Count}");
        foreach (var item in preview.Items)
        {
            output.WriteLine(
                $"  {item.SourceRelativePath} -> {item.DestinationRelativePath} " +
                $"({item.Confidence:P0}) - {item.Reason}");
        }

        if (preview.SkippedItems.Count == 0)
        {
            return;
        }

        output.WriteLine($"Skipped: {preview.SkippedItems.Count}");
        foreach (var skippedItem in preview.SkippedItems)
        {
            output.WriteLine($"  {skippedItem.RelativePath}: {skippedItem.Reason}");
        }
    }

    private static void WriteProfileHelp(TextWriter output)
    {
        output.WriteLine("  atlasum profile save <name> <root> [--include-hidden] [--follow-reparse] [--max-depth <depth>] [--exclude <folder>]");
        output.WriteLine("  atlasum profile show <name>");
        output.WriteLine("  atlasum profile list");
        output.WriteLine("  atlasum scan --profile <name>");
    }

    private static void WriteProfile(ScanProfile profile, TextWriter output)
    {
        output.WriteLine($"Name: {profile.Name}");
        output.WriteLine($"Root: {profile.RootPath}");
        output.WriteLine($"Include hidden and system: {profile.IncludeHiddenAndSystemFiles}");
        output.WriteLine($"Follow reparse points: {profile.FollowReparsePoints}");
        output.WriteLine($"Maximum depth: {profile.MaximumDepth?.ToString() ?? "[unlimited]"}");
        output.WriteLine($"Excluded directories: {(profile.ExcludedDirectoryPaths.Count == 0 ? "[none]" : string.Join(", ", profile.ExcludedDirectoryPaths))}");
    }

    private static Guid ParsePlanId(string value)
    {
        if (!Guid.TryParse(value, out var planId))
        {
            throw new ArgumentException($"Invalid plan ID: {value}", nameof(value));
        }

        return planId;
    }

    private static string? JoinReason(IReadOnlyList<string> args, int startIndex)
    {
        return args.Count > startIndex ? string.Join(' ', args.Skip(startIndex)) : null;
    }

    private static string FormatBytes(long bytes)
    {
        var value = (double)bytes;
        var unitIndex = 0;
        var units = new[] { "B", "KB", "MB", "GB", "TB", "PB" };

        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return $"{value:0.##} {units[unitIndex]}";
    }
}