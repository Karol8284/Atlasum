using System.Security.Cryptography;
using System.Text;
using Atlasum.Vault;

namespace Atlasum.Infrastructure.Vault;

/// <summary>
/// Manages encrypted project folder mappings, incremental batch snapshots,
/// retention history, verified restores, and conflict-aware cloud sync.
/// </summary>
public static class ProjectBackupService
{
    /// <summary>
    /// Reads the encrypted project backup manifest from an open Vault session.
    /// </summary>
    public static ProjectBackupManifest ReadManifest(VaultSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!session.ContainsEntry(ProjectBackupManifest.EntryName))
        {
            return new ProjectBackupManifest();
        }

        var bytes = session.Read(ProjectBackupManifest.EntryName);
        try
        {
            return ProjectBackupManifestCodec.Deserialize(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>
    /// Creates or updates a folder mapping inside the encrypted project manifest.
    /// </summary>
    public static ulong SaveMapping(VaultSession session, ProjectBackupMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(mapping);
        mapping.Validate();

        var normalized = mapping with
        {
            SourceFolderPath = Path.GetFullPath(mapping.SourceFolderPath),
            TargetVaultPrefix = LogicalPathValidator.NormalizePrefix(mapping.TargetVaultPrefix),
            ExclusionPatterns = mapping.ExclusionPatterns.Count == 0
                ? ProjectBackupMapping.DefaultExclusions
                : mapping.ExclusionPatterns
        };

        var manifest = ReadManifest(session);
        var existingIndex = manifest.Mappings.FindIndex(item => item.MappingId == normalized.MappingId);
        if (existingIndex >= 0)
        {
            manifest.Mappings[existingIndex] = normalized;
        }
        else
        {
            manifest.Mappings.Add(normalized);
        }

        var manifestBytes = SerializeManifest(manifest);
        return session.CommitBatch(new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [ProjectBackupManifest.EntryName] = manifestBytes
        });
    }

    /// <summary>
    /// Removes a mapping configuration without deleting retained snapshot history.
    /// </summary>
    public static ulong RemoveMapping(VaultSession session, Guid mappingId)
    {
        ArgumentNullException.ThrowIfNull(session);
        var manifest = ReadManifest(session);
        manifest.Mappings.RemoveAll(item => item.MappingId == mappingId);
        var manifestBytes = SerializeManifest(manifest);
        return session.CommitBatch(new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [ProjectBackupManifest.EntryName] = manifestBytes
        });
    }

    /// <summary>
    /// Clears a retention hold after explicit user confirmation and immediately applies cleanup.
    /// </summary>
    public static ulong ResumeRetention(
        VaultSession session,
        Guid mappingId,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        var manifest = ReadManifest(session);
        var mapping = manifest.Mappings.FirstOrDefault(item => item.MappingId == mappingId)
            ?? throw new KeyNotFoundException("The selected folder mapping does not exist.");

        if (!manifest.RetentionCleanupHeldMappingIds.Remove(mappingId))
        {
            return session.CurrentGeneration;
        }

        ApplyRetentionPolicy(
            manifest,
            mapping,
            (timeProvider ?? TimeProvider.System).GetUtcNow());
        return session.CommitBatch(
            new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                [ProjectBackupManifest.EntryName] = SerializeManifest(manifest)
            },
            FindUnreferencedProjectEntries(session, manifest));
    }

    /// <summary>
    /// Performs a read-only incremental snapshot of a mapped local folder in one atomic Vault batch commit.
    /// </summary>
    public static ProjectSnapshotReport SnapshotFolder(
        VaultSession session,
        ProjectBackupMapping mapping,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(mapping);
        mapping.Validate();
        var utcNow = (timeProvider ?? TimeProvider.System).GetUtcNow();

        var sourceRoot = Path.GetFullPath(mapping.SourceFolderPath);
        if (!Directory.Exists(sourceRoot))
        {
            throw new DirectoryNotFoundException($"Source folder does not exist: {sourceRoot}");
        }

        var prefix = LogicalPathValidator.NormalizePrefix(mapping.TargetVaultPrefix);
        var manifest = ReadManifest(session);
        var existingForPrefix = manifest.Files
            .Where(file => IsUnderPrefix(file.LogicalPath, prefix))
            .ToDictionary(file => file.LogicalPath, StringComparer.OrdinalIgnoreCase);
        var existingDirectoriesForPrefix = manifest.Directories
            .Where(directory => IsUnderPrefix(directory, prefix))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var upserts = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var nextFilesForPrefix = new List<ProjectFileRecord>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var recordedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        var added = 0;
        var updated = 0;
        var unchanged = 0;
        var excluded = 0;
        var retained = 0;
        var nextGeneration = checked(session.CurrentGeneration + 1);

        var rootWithSep = sourceRoot.EndsWith(Path.DirectorySeparatorChar)
            ? sourceRoot
            : sourceRoot + Path.DirectorySeparatorChar;

        var filePaths = EnumerateFilesSafely(
            sourceRoot,
            mapping.ExclusionPatterns,
            ref excluded,
            errors,
            out var readableDirectories,
            out var unreadableDirectories,
            out var skippedLinks);
        foreach (var filePath in filePaths)
        {
            if (!filePath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relativePath = Path.GetRelativePath(sourceRoot, filePath);
            string logicalPath;
            try
            {
                logicalPath = LogicalPathValidator.Combine(prefix, relativePath);
            }
            catch (ArgumentException exception)
            {
                errors.Add($"{relativePath}: {exception.Message}");
                continue;
            }

            FileInfo info;
            try
            {
                info = new FileInfo(filePath);
                var isGitFile = IsInsideGitDirectory(relativePath);
                var maximumFileSizeBytes = isGitFile
                    ? 64L * 1024 * 1024
                    : mapping.MaxFileSizeBytes;
                if (info.Length > maximumFileSizeBytes)
                {
                    errors.Add(isGitFile
                        ? $"{relativePath}: repozytorium git nie będzie kompletne w tej kopii."
                        : $"{relativePath}: exceeds {mapping.MaxFileSizeBytes} bytes limit.");
                    RetainPrevious(logicalPath, existingForPrefix, nextFilesForPrefix, seenPaths, recordedPaths, ref retained);
                    continue;
                }
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                continue;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{relativePath}: {exception.Message}");
                RetainPrevious(logicalPath, existingForPrefix, nextFilesForPrefix, seenPaths, recordedPaths, ref retained);
                continue;
            }

            byte[] content;
            string hash;
            try
            {
                content = File.ReadAllBytes(filePath);
                hash = Convert.ToHexStringLower(SHA256.HashData(content));
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                continue;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{relativePath}: {exception.Message}");
                RetainPrevious(logicalPath, existingForPrefix, nextFilesForPrefix, seenPaths, recordedPaths, ref retained);
                continue;
            }

            seenPaths.Add(logicalPath);
            if (existingForPrefix.TryGetValue(logicalPath, out var previous) &&
                string.Equals(previous.ContentHash, hash, StringComparison.OrdinalIgnoreCase) &&
                previous.Length == content.LongLength &&
                session.ContainsEntry(previous.OpaquePath))
            {
                CryptographicOperations.ZeroMemory(content);
                nextFilesForPrefix.Add(previous);
                recordedPaths.Add(logicalPath);
                unchanged++;
                continue;
            }

            var id = Guid.NewGuid();
            var opaquePath = $"proj-{id:N}";
            var record = new ProjectFileRecord(
                id,
                opaquePath,
                logicalPath,
                content.LongLength,
                hash,
                info.LastWriteTimeUtc,
                nextGeneration);
            upserts[opaquePath] = content;
            nextFilesForPrefix.Add(record);
            recordedPaths.Add(logicalPath);
            if (previous is null)
            {
                added++;
            }
            else
            {
                updated++;
            }
        }

        foreach (var unreadableDirectory in unreadableDirectories)
        {
            var unreadablePrefix = unreadableDirectory + "/";
            foreach (var previous in existingForPrefix.Values)
            {
                var relativePath = StripPrefix(previous.LogicalPath, prefix);
                if (relativePath.StartsWith(unreadablePrefix, StringComparison.OrdinalIgnoreCase) &&
                    recordedPaths.Add(previous.LogicalPath))
                {
                    nextFilesForPrefix.Add(previous);
                    seenPaths.Add(previous.LogicalPath);
                    retained++;
                }
            }
        }

        var directoriesWithFiles = nextFilesForPrefix
            .Select(file => GetParentLogicalPath(file.LogicalPath))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nextDirectoriesForPrefix = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var relativeDirectory in readableDirectories)
        {
            try
            {
                var logicalDirectory = LogicalPathValidator.Combine(prefix, relativeDirectory);
                if (!directoriesWithFiles.Contains(logicalDirectory))
                {
                    nextDirectoriesForPrefix.Add(logicalDirectory);
                }
            }
            catch (ArgumentException exception)
            {
                errors.Add($"{relativeDirectory}: {exception.Message}");
            }
        }

        foreach (var unreadableDirectory in unreadableDirectories)
        {
            var unreadableLogicalPath = LogicalPathValidator.Combine(prefix, unreadableDirectory);
            var unreadablePrefix = unreadableLogicalPath + "/";
            foreach (var previousDirectory in existingDirectoriesForPrefix)
            {
                if ((string.Equals(previousDirectory, unreadableLogicalPath, StringComparison.OrdinalIgnoreCase) ||
                     previousDirectory.StartsWith(unreadablePrefix, StringComparison.OrdinalIgnoreCase)) &&
                    !directoriesWithFiles.Contains(previousDirectory))
                {
                    nextDirectoriesForPrefix.Add(previousDirectory);
                }
            }
        }

        var directoriesChanged = !existingDirectoriesForPrefix.SetEquals(nextDirectoriesForPrefix);
        var removed = existingForPrefix.Keys.Count(path => !seenPaths.Contains(path));

        var hasPreviousSnapshot = manifest.History.Any(item => item.MappingId == mapping.MappingId);
        if (hasPreviousSnapshot &&
            added == 0 &&
            updated == 0 &&
            removed == 0 &&
            !directoriesChanged)
        {
            if (manifest.Version < 2)
            {
                var migratedGeneration = session.CommitBatch(
                    new Dictionary<string, byte[]>(StringComparer.Ordinal)
                    {
                        [ProjectBackupManifest.EntryName] = SerializeManifest(manifest)
                    });
                return new ProjectSnapshotReport(
                    mapping.MappingId,
                    prefix,
                    migratedGeneration,
                    0,
                    0,
                    unchanged,
                    0,
                    excluded,
                    errors,
                    retained)
                {
                    SkippedLinks = skippedLinks
                };
            }

            return new ProjectSnapshotReport(
                mapping.MappingId,
                prefix,
                session.CurrentGeneration,
                0,
                0,
                unchanged,
                0,
                excluded,
                errors,
                retained)
            {
                SkippedLinks = skippedLinks
            };
        }

        // Update current manifest file index (keep all files outside this prefix untouched).
        manifest.Files.RemoveAll(file => IsUnderPrefix(file.LogicalPath, prefix));
        manifest.Files.AddRange(nextFilesForPrefix.OrderBy(file => file.LogicalPath, StringComparer.OrdinalIgnoreCase));
        manifest.Directories.RemoveAll(directory => IsUnderPrefix(directory, prefix));
        manifest.Directories.AddRange(nextDirectoriesForPrefix.OrderBy(directory => directory, StringComparer.OrdinalIgnoreCase));

        // Append retained snapshot generation (keeps older opaque entries for rollback/ransomware protection).
        manifest.History.Add(new ProjectSnapshotGeneration(
            nextGeneration,
            mapping.MappingId,
            prefix,
            utcNow,
            nextFilesForPrefix.OrderBy(file => file.LogicalPath, StringComparer.OrdinalIgnoreCase).ToArray())
        {
            Directories = nextDirectoriesForPrefix
                .OrderBy(directory => directory, StringComparer.OrdinalIgnoreCase)
                .ToArray()
        });

        var changedOrRemoved = checked(updated + removed);
        var shouldHoldCleanup = existingForPrefix.Count >= 20 &&
            ((long)changedOrRemoved * 100) > ((long)existingForPrefix.Count * 30);
        if (shouldHoldCleanup &&
            !manifest.RetentionCleanupHeldMappingIds.Contains(mapping.MappingId))
        {
            manifest.RetentionCleanupHeldMappingIds.Add(mapping.MappingId);
        }

        if (!manifest.RetentionCleanupHeldMappingIds.Contains(mapping.MappingId))
        {
            ApplyRetentionPolicy(manifest, mapping, utcNow);
        }

        var removals = FindUnreferencedProjectEntries(session, manifest);
        upserts[ProjectBackupManifest.EntryName] = SerializeManifest(manifest);
        var committedGeneration = session.CommitBatch(upserts, removals);

        return new ProjectSnapshotReport(
            mapping.MappingId,
            prefix,
            committedGeneration,
            added,
            updated,
            unchanged,
            removed,
            excluded,
            errors,
            retained)
        {
            SkippedLinks = skippedLinks
        };
    }

    private static void RetainPrevious(
        string logicalPath,
        IReadOnlyDictionary<string, ProjectFileRecord> existingForPrefix,
        List<ProjectFileRecord> nextFilesForPrefix,
        HashSet<string> seenPaths,
        HashSet<string> recordedPaths,
        ref int retained)
    {
        if (existingForPrefix.TryGetValue(logicalPath, out var previous) && recordedPaths.Add(logicalPath))
        {
            nextFilesForPrefix.Add(previous);
            seenPaths.Add(logicalPath);
            retained++;
        }
    }

    /// <summary>
    /// Restores files under a Vault logical prefix (optionally from a retained snapshot generation)
    /// into a destination folder and verifies SHA-256 of every restored file.
    /// </summary>
    public static ProjectRestoreReport RestoreFolder(
        VaultSession session,
        string targetVaultPrefix,
        string destinationDirectory,
        bool overwrite = false,
        ulong? snapshotGeneration = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        var prefix = LogicalPathValidator.NormalizePrefix(targetVaultPrefix);
        var manifest = ReadManifest(session);

        IReadOnlyList<ProjectFileRecord> filesToRestore;
        IReadOnlyList<string> directoriesToRestore;
        if (snapshotGeneration is ulong requestedGeneration)
        {
            var generation = manifest.History.FirstOrDefault(
                item => item.Generation == requestedGeneration &&
                        string.Equals(item.TargetVaultPrefix, prefix, StringComparison.OrdinalIgnoreCase));
            if (generation is null)
            {
                throw new KeyNotFoundException(
                    $"Snapshot generation {requestedGeneration} for prefix '{prefix}' was not found.");
            }

            filesToRestore = generation.Files;
            directoriesToRestore = generation.Directories;
        }
        else
        {
            filesToRestore = manifest.Files
                .Where(file => IsUnderPrefix(file.LogicalPath, prefix))
                .ToArray();
            directoriesToRestore = manifest.Directories
                .Where(directory => IsUnderPrefix(directory, prefix))
                .ToArray();
        }

        var rootFull = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(rootFull);

        var restored = 0;
        var skipped = 0;
        var errors = new List<string>();

        foreach (var logicalDirectory in directoriesToRestore)
        {
            try
            {
                var relativePath = StripPrefix(logicalDirectory, prefix);
                var destinationPath = LogicalPathValidator.ResolveSafeDestination(rootFull, relativePath);
                Directory.CreateDirectory(destinationPath);
            }
            catch (Exception exception) when (
                exception is ArgumentException
                or IOException
                or UnauthorizedAccessException)
            {
                errors.Add($"{logicalDirectory}: {exception.Message}");
            }
        }

        var plannedFiles = new List<(ProjectFileRecord Record, string DestinationPath)>();
        foreach (var file in filesToRestore)
        {
            try
            {
                var relativePath = StripPrefix(file.LogicalPath, prefix);
                var destinationPath = LogicalPathValidator.ResolveSafeDestination(
                    rootFull,
                    relativePath);
                if (File.Exists(destinationPath) && !overwrite)
                {
                    skipped++;
                    continue;
                }

                plannedFiles.Add((file, destinationPath));
            }
            catch (Exception exception) when (
                exception is ArgumentException
                or IOException
                or UnauthorizedAccessException)
            {
                errors.Add($"{file.LogicalPath}: {exception.Message}");
            }
        }

        var plannedIndex = 0;
        try
        {
            if (plannedFiles.Count > 0)
            {
                session.ReadBatch(
                    plannedFiles.Select(item => item.Record.OpaquePath).ToArray(),
                    (_, content) =>
                    {
                        var (file, destinationPath) = plannedFiles[plannedIndex++];
                        try
                        {
                            var actualHash = Convert.ToHexStringLower(SHA256.HashData(content));
                            if (!string.Equals(actualHash, file.ContentHash, StringComparison.OrdinalIgnoreCase) ||
                                content.LongLength != file.Length)
                            {
                                throw new VaultCorruptedException(
                                    $"SHA-256 or length verification failed for '{file.LogicalPath}'.");
                            }

                            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
                            File.WriteAllBytes(destinationPath, content);
                            File.SetLastWriteTimeUtc(
                                destinationPath,
                                file.LastWriteTimeUtc.UtcDateTime);
                            restored++;
                        }
                        catch (Exception exception) when (
                            exception is ArgumentException
                            or KeyNotFoundException
                            or VaultException
                            or IOException
                            or UnauthorizedAccessException)
                        {
                            errors.Add($"{file.LogicalPath}: {exception.Message}");
                        }
                    });
            }
        }
        catch (Exception exception) when (
            exception is VaultException
            or IOException
            or UnauthorizedAccessException)
        {
            errors.Add($"Vault: {exception.Message}");
        }

        return new ProjectRestoreReport(prefix, rootFull, restored, skipped, errors);
    }

    /// <summary>
    /// Reads and cryptographically verifies one project file from the active Vault index.
    /// Caller owns the returned byte array and should zero it after use.
    /// </summary>
    public static (ProjectFileRecord Record, byte[] Content) ReadProjectFile(
        VaultSession session,
        Guid fileId)
    {
        ArgumentNullException.ThrowIfNull(session);
        var manifest = ReadManifest(session);
        var record = manifest.Files.FirstOrDefault(item => item.Id == fileId)
            ?? throw new KeyNotFoundException($"Project file '{fileId}' was not found in the active Vault.");

        var content = session.Read(record.OpaquePath);
        try
        {
            var actualHash = Convert.ToHexStringLower(SHA256.HashData(content));
            if (!string.Equals(actualHash, record.ContentHash, StringComparison.OrdinalIgnoreCase) ||
                content.LongLength != record.Length)
            {
                throw new VaultCorruptedException(
                    $"SHA-256 or length verification failed for '{record.LogicalPath}'.");
            }

            return (record, content);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(content);
            throw;
        }
    }

    /// <summary>
    /// Exports one verified project file outside the Vault into a destination directory.
    /// </summary>
    public static string ExportProjectFile(
        VaultSession session,
        Guid fileId,
        string destinationDirectory,
        bool overwrite = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        var (record, content) = ReadProjectFile(session, fileId);
        try
        {
            var fileName = record.LogicalPath.Split('/').Last();
            var destinationPath = LogicalPathValidator.ResolveSafeDestination(destinationDirectory, fileName);
            if (File.Exists(destinationPath) && !overwrite)
            {
                throw new IOException($"Destination file already exists: '{destinationPath}'.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            File.WriteAllBytes(destinationPath, content);
            File.SetLastWriteTimeUtc(destinationPath, record.LastWriteTimeUtc.UtcDateTime);
            return destinationPath;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(content);
        }
    }

    /// <summary>
    /// Removes one file from the current Vault index while preserving retained snapshot history.
    /// </summary>
    public static ulong DeleteProjectFile(VaultSession session, Guid fileId)
    {
        ArgumentNullException.ThrowIfNull(session);
        var manifest = ReadManifest(session);
        var removedCount = manifest.Files.RemoveAll(item => item.Id == fileId);
        if (removedCount == 0)
        {
            throw new KeyNotFoundException($"Project file '{fileId}' was not found in the active Vault.");
        }

        var referencedOpaquePaths = manifest.Files
            .Select(file => file.OpaquePath)
            .Concat(manifest.History.SelectMany(generation => generation.Files.Select(file => file.OpaquePath)))
            .ToHashSet(StringComparer.Ordinal);

        var removals = session.ListEntries()
            .Select(entry => entry.Name)
            .Where(name => name.StartsWith("proj-", StringComparison.Ordinal) && !referencedOpaquePaths.Contains(name))
            .ToArray();

        return session.CommitBatch(
            new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                [ProjectBackupManifest.EntryName] = SerializeManifest(manifest)
            },
            removals);
    }

    /// <summary>
    /// Uploads an encrypted Vault file package to a cloud blob store with conflict detection.
    /// </summary>
    public static async Task<ProjectSyncResult> PushVaultToCloudAsync(
        IEncryptedBlobStore store,
        Guid vaultObjectId,
        ulong generation,
        ulong? expectedBaseGeneration,
        ulong? remoteHeadGeneration,
        string encryptedVaultFilePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(encryptedVaultFilePath);

        if (remoteHeadGeneration.HasValue &&
            expectedBaseGeneration.HasValue &&
            remoteHeadGeneration.Value != expectedBaseGeneration.Value)
        {
            return new ProjectSyncResult(
                ProjectSyncStatus.Conflict,
                generation,
                remoteHeadGeneration,
                "Remote snapshot generation changed since the last local sync. Resolve the conflict before pushing.");
        }

        var ciphertext = await File.ReadAllBytesAsync(encryptedVaultFilePath, cancellationToken);
        var hash = Convert.ToHexStringLower(SHA256.HashData(ciphertext));
        var package = new EncryptedObjectPackage(
            vaultObjectId,
            generation,
            ciphertext.LongLength,
            hash,
            encryptionEpoch: 1);

        try
        {
            await using var putStream = new MemoryStream(ciphertext, writable: false);
            _ = await store.PutAsync(package, putStream, cancellationToken);
            var verification = await store.VerifyAsync(package, cancellationToken);
            if (!verification.IsValid)
            {
                await store.DeletePendingAsync(vaultObjectId, generation, cancellationToken);
                return new ProjectSyncResult(
                    ProjectSyncStatus.Failed,
                    generation,
                    remoteHeadGeneration,
                    verification.Failure ?? "Encrypted package verification failed.");
            }

            _ = await store.CommitAsync(package, cancellationToken);
            return new ProjectSyncResult(
                ProjectSyncStatus.Synced,
                generation,
                generation,
                "Encrypted Vault snapshot committed to cloud store.");
        }
        catch (Exception exception) when (
            exception is IOException
            or HttpRequestException
            or TimeoutException)
        {
            return new ProjectSyncResult(
                ProjectSyncStatus.OfflineQueued,
                generation,
                remoteHeadGeneration,
                exception.Message);
        }
    }

    /// <summary>
    /// Downloads and cryptographically verifies a committed encrypted Vault snapshot from a cloud blob store.
    /// </summary>
    public static async Task<ProjectSyncResult> PullVaultFromCloudAsync(
        IEncryptedBlobStore store,
        EncryptedObjectPackage expectedPackage,
        string destinationVaultPath,
        ulong? localGeneration,
        ulong? expectedBaseGeneration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(expectedPackage);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationVaultPath);

        if (localGeneration.HasValue &&
            expectedBaseGeneration.HasValue &&
            localGeneration.Value != expectedBaseGeneration.Value)
        {
            return new ProjectSyncResult(
                ProjectSyncStatus.Conflict,
                localGeneration.Value,
                expectedPackage.Generation,
                "Local Vault generation diverged from the base generation. Pull aborted to avoid silent overwrite.");
        }

        await using var stream = await store.GetRangeAsync(
            expectedPackage.ObjectId,
            expectedPackage.Generation,
            0,
            expectedPackage.Length,
            cancellationToken);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        var bytes = buffer.ToArray();

        var actualHash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (bytes.LongLength != expectedPackage.Length ||
            !CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(actualHash),
                Encoding.ASCII.GetBytes(expectedPackage.ContentHash)))
        {
            return new ProjectSyncResult(
                ProjectSyncStatus.Failed,
                localGeneration ?? 0,
                expectedPackage.Generation,
                "Downloaded encrypted package failed SHA-256 or length verification.");
        }

        var fullPath = Path.GetFullPath(destinationVaultPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var tempPath = fullPath + ".tmp";
        await File.WriteAllBytesAsync(tempPath, bytes, cancellationToken);
        File.Move(tempPath, fullPath, overwrite: true);

        return new ProjectSyncResult(
            ProjectSyncStatus.Synced,
            expectedPackage.Generation,
            expectedPackage.Generation,
            "Encrypted Vault snapshot verified and pulled locally.");
    }

    internal static bool IsExcluded(string relativePath, IReadOnlyList<string> patterns)
    {
        var normalized = relativePath.Replace('\\', '/');
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var fileName = segments.Length > 0 ? segments[^1] : normalized;
        var gitDirectoryIndex = Array.FindIndex(
            segments,
            segment => string.Equals(segment, ".git", StringComparison.OrdinalIgnoreCase));
        if (gitDirectoryIndex >= 0)
        {
            var pathBeforeGit = string.Join('/', segments.Take(gitDirectoryIndex));
            if (pathBeforeGit.Length > 0 && IsExcluded(pathBeforeGit, patterns))
            {
                return true;
            }

            return fileName.EndsWith(".lock", StringComparison.OrdinalIgnoreCase);
        }

        foreach (var rawPattern in patterns)
        {
            if (string.IsNullOrWhiteSpace(rawPattern))
            {
                continue;
            }

            var pattern = rawPattern.Replace('\\', '/').Trim();
            if (pattern.Contains('/'))
            {
                if (normalized.Equals(pattern, StringComparison.OrdinalIgnoreCase) ||
                    normalized.StartsWith(pattern + "/", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                continue;
            }

            if (pattern.Contains('*'))
            {
                var regex = "^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", ".*") + "$";
                if (System.Text.RegularExpressions.Regex.IsMatch(
                        fileName,
                        regex,
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                {
                    return true;
                }

                continue;
            }

            if (segments.Any(segment => string.Equals(segment, pattern, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInsideGitDirectory(string relativePath) =>
        relativePath.Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => string.Equals(segment, ".git", StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> EnumerateFilesSafely(
        string root,
        IReadOnlyList<string> exclusions,
        ref int excludedCount,
        List<string> errors,
        out IReadOnlyList<string> readableDirectories,
        out IReadOnlyList<string> unreadableDirectories,
        out IReadOnlyList<string> skippedLinks)
    {
        var results = new List<string>();
        var readable = new List<string>();
        var unreadable = new List<string>();
        var skipped = new List<string>();
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            string[] directories;
            try
            {
                directories = Directory.GetDirectories(current);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException($"Unable to list source folder: {root}", exception);
                }

                errors.Add($"{current}: {exception.Message}");
                unreadable.Add(Path.GetRelativePath(root, current).Replace('\\', '/'));
                continue;
            }

            foreach (var directory in directories)
            {
                var relativeDir = Path.GetRelativePath(root, directory);
                try
                {
                    if (new DirectoryInfo(directory).LinkTarget is not null)
                    {
                        skipped.Add(relativeDir.Replace('\\', '/'));
                        continue;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    errors.Add($"{relativeDir}: {exception.Message}");
                    unreadable.Add(relativeDir.Replace('\\', '/'));
                    continue;
                }

                if (IsExcluded(relativeDir, exclusions))
                {
                    excludedCount++;
                    continue;
                }

                stack.Push(directory);
                readable.Add(relativeDir.Replace('\\', '/'));
            }

            string[] files;
            try
            {
                files = Directory.GetFiles(current);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException($"Unable to list source folder: {root}", exception);
                }

                errors.Add($"{current}: {exception.Message}");
                unreadable.Add(Path.GetRelativePath(root, current).Replace('\\', '/'));
                continue;
            }

            foreach (var file in files)
            {
                var relativeFile = Path.GetRelativePath(root, file);
                if (IsExcluded(relativeFile, exclusions))
                {
                    excludedCount++;
                    continue;
                }

                results.Add(file);
            }
        }

        readableDirectories = readable;
        unreadableDirectories = unreadable;
        skippedLinks = skipped;
        return results;
    }

    private static bool IsUnderPrefix(string logicalPath, string prefix) =>
        logicalPath.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);

    private static string GetParentLogicalPath(string logicalPath)
    {
        var separatorIndex = logicalPath.LastIndexOf('/');
        return logicalPath[..separatorIndex];
    }

    private static string StripPrefix(string logicalPath, string prefix)
    {
        var prefixWithSlash = prefix + "/";
        if (!logicalPath.StartsWith(prefixWithSlash, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Path '{logicalPath}' is not under prefix '{prefix}'.");
        }

        return logicalPath[prefixWithSlash.Length..];
    }

    private static void ApplyRetentionPolicy(
        ProjectBackupManifest manifest,
        ProjectBackupMapping mapping,
        DateTimeOffset utcNow)
    {
        var mappingHistory = manifest.History
            .Where(item => item.MappingId == mapping.MappingId)
            .ToArray();
        var retainedGenerations = SnapshotRetentionPolicy.SelectRetained(
            mappingHistory,
            utcNow,
            mapping.RetentionCount);
        manifest.History.RemoveAll(item =>
            item.MappingId == mapping.MappingId &&
            !retainedGenerations.Contains(item.Generation));
    }

    private static string[] FindUnreferencedProjectEntries(
        VaultSession session,
        ProjectBackupManifest manifest)
    {
        var referencedOpaquePaths = manifest.Files
            .Select(file => file.OpaquePath)
            .Concat(manifest.History.SelectMany(generation => generation.Files.Select(file => file.OpaquePath)))
            .ToHashSet(StringComparer.Ordinal);
        return session.ListEntries()
            .Select(entry => entry.Name)
            .Where(name => name.StartsWith("proj-", StringComparison.Ordinal) &&
                           !referencedOpaquePaths.Contains(name))
            .ToArray();
    }

    private static byte[] SerializeManifest(ProjectBackupManifest manifest) =>
        ProjectBackupManifestCodec.Serialize(manifest);
}

/// <summary>
/// Outcome status of an explicit or queued cloud snapshot sync operation.
/// </summary>
public enum ProjectSyncStatus
{
    Synced,
    Conflict,
    OfflineQueued,
    Failed
}

/// <summary>
/// Result of pushing or pulling an encrypted Vault snapshot package.
/// </summary>
public sealed record ProjectSyncResult(
    ProjectSyncStatus Status,
    ulong LocalGeneration,
    ulong? RemoteGeneration,
    string Message);
