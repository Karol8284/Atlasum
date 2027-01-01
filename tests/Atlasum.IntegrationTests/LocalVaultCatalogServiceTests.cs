using Atlasum.Infrastructure.Vault;
using Atlasum.Vault;

namespace Atlasum.IntegrationTests;

public sealed class LocalVaultCatalogServiceTests
{
    private const string SessionId = "0123456789abcdef0123456789abcdef";
    private const string Password = "local-vault-password-1234567890!";
    private const string NewPassword = "new-local-vault-password-9876543210!";

    [Fact]
    public void Create_list_verify_open_and_lock_are_browser_session_scoped()
    {
        using var workspace = new VaultTestWorkspace();
        using var catalog = new LocalVaultCatalogService(workspace.Path);
        string recoveryToken;

        using (var creation = catalog.Create("Documents", Password.AsMemory()))
        {
            recoveryToken = creation.GetRecoveryToken();
        }

        var summary = Assert.Single(catalog.List());
        Assert.Equal("Documents", summary.Name);
        Assert.True(summary.Verification.IsValid);
        Assert.Equal(VaultStatus.Locked, summary.Status);
        var opened = catalog.Open(SessionId, "Documents", Password.AsMemory());
        Assert.Equal("Documents", opened.Name);
        Assert.Empty(opened.Entries);
        Assert.NotNull(catalog.GetOpenSession(SessionId));
        Assert.Null(catalog.GetOpenSession(
            "fedcba9876543210fedcba9876543210"));

        catalog.Lock(SessionId);
        Assert.Null(catalog.GetOpenSession(SessionId));
        Assert.Matches("^[0-9a-f]{64}$", recoveryToken);
    }

    [Fact]
    public void Hide_removes_vault_from_list_and_preserves_file()
    {
        using var workspace = new VaultTestWorkspace();
        using (var catalog = new LocalVaultCatalogService(workspace.Path))
        {
            using (catalog.Create("Documents", Password.AsMemory())) { }
            Assert.Single(catalog.List());

            catalog.Hide("Documents");

            Assert.Empty(catalog.List());
            Assert.True(File.Exists(
                Path.Combine(workspace.Path, "Documents.vault")));
        }

        using var restarted = new LocalVaultCatalogService(workspace.Path);
        Assert.Empty(restarted.List());
        Assert.True(File.Exists(
            Path.Combine(workspace.Path, "Documents.vault")));
    }

    [Fact]
    public void Register_existing_vault_and_hide_preserves_external_file()
    {
        using var workspace = new VaultTestWorkspace();
        var externalPath = Path.Combine(workspace.Path, "External.vault");
        using (VaultStore.Create(externalPath, Password.AsMemory())) { }

        using var catalog = new LocalVaultCatalogService(
            Path.Combine(workspace.Path, "catalog"));
        catalog.Register("External Documents", externalPath);
        Assert.Throws<ArgumentException>(
            () => catalog.Register("External Alias", externalPath));

        var summary = Assert.Single(catalog.List());
        Assert.Equal("External Documents", summary.Name);
        Assert.True(summary.Verification.IsValid);

        var opened = catalog.Open(
            SessionId,
            "External Documents",
            Password.AsMemory());
        Assert.Equal("External Documents", opened.Name);

        catalog.Hide("External Documents");
        Assert.Empty(catalog.List());
        Assert.True(File.Exists(externalPath));
    }

    [Fact]
    public async Task AutoBackup_ShouldReportIncompleteAndNameFile_WhenFileIsLocked()
    {
        using var workspace = new VaultTestWorkspace();
        using var catalog = new LocalVaultCatalogService(workspace.Path);
        using (catalog.Create("Documents", Password.AsMemory())) { }
        catalog.Open(SessionId, "Documents", Password.AsMemory());

        var sourceDir = Path.Combine(workspace.Path, "source");
        Directory.CreateDirectory(sourceDir);
        var lockedFilePath = Path.Combine(sourceDir, "important.txt");
        var triggerFilePath = Path.Combine(sourceDir, "trigger.txt");
        File.WriteAllText(lockedFilePath, "v1");
        File.WriteAllText(triggerFilePath, "initial");

        var mapping = new ProjectBackupMapping(
            Guid.NewGuid(),
            "Locked folder",
            sourceDir,
            "projects/locked-folder",
            ProjectBackupMapping.DefaultExclusions,
            AutoBackupEnabled: true,
            DebounceSeconds: 1);
        catalog.SaveProjectMapping(SessionId, mapping);

        using var lockedFile = new FileStream(
            lockedFilePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.None);
        File.WriteAllText(triggerFilePath, "changed");

        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        AutoBackupStatus? status = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            status = catalog.GetAutoBackupStatuses(SessionId).GetValueOrDefault(mapping.MappingId);
            if (status?.State.ToString() == "Incomplete" || status?.LastSuccessUtc is not null)
            {
                break;
            }

            await Task.Delay(100);
        }

        Assert.NotNull(status);
        Assert.Equal(AutoBackupState.Incomplete, status.State);
        Assert.Null(status.LastSuccessUtc);
        Assert.Contains(status.Problems, problem => problem.Contains("important.txt", StringComparison.Ordinal));
    }

    [Fact]
    public void Open_multiple_vaults_keeps_all_unlocked_until_individual_or_lock_all()
    {
        using var workspace = new VaultTestWorkspace();
        using var catalog = new LocalVaultCatalogService(workspace.Path);
        using (catalog.Create("VaultA", Password.AsMemory())) { }
        using (catalog.Create("VaultB", Password.AsMemory())) { }

        catalog.Open(SessionId, "VaultA", Password.AsMemory());
        catalog.Open(SessionId, "VaultB", Password.AsMemory());

        var openSessions = catalog.GetOpenSessions(SessionId);
        Assert.Equal(2, openSessions.Count);
        Assert.Equal("VaultB", catalog.GetOpenSession(SessionId)?.Name);

        catalog.SelectActiveVault(SessionId, "VaultA");
        Assert.Equal("VaultA", catalog.GetOpenSession(SessionId)?.Name);
        Assert.Equal(2, catalog.GetOpenSessions(SessionId).Count);

        catalog.LockVault(SessionId, "VaultA");
        var remaining = Assert.Single(catalog.GetOpenSessions(SessionId));
        Assert.Equal("VaultB", remaining.Name);
        Assert.Equal("VaultB", catalog.GetOpenSession(SessionId)?.Name);

        catalog.Lock(SessionId);
        Assert.Empty(catalog.GetOpenSessions(SessionId));
        Assert.Null(catalog.GetOpenSession(SessionId));
    }

    [Fact]
    public void Backup_is_created_under_local_backup_directory()
    {
        using var workspace = new VaultTestWorkspace();
        using var catalog = new LocalVaultCatalogService(workspace.Path);
        using var creation = catalog.Create("Documents", Password.AsMemory());
        catalog.Open(SessionId, "Documents", Password.AsMemory());

        var backupPath = catalog.Backup(SessionId);

        Assert.StartsWith(Path.Combine(workspace.Path, "Backups"), backupPath);
        Assert.True(File.Exists(backupPath));
        Assert.True(VaultStore.Verify(backupPath).IsValid);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(workspace.Path));
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(Path.Combine(workspace.Path, "Documents.vault")));
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(backupPath));
        }
    }

    [Fact]
    public void Expired_session_is_locked_automatically()
    {
        using var workspace = new VaultTestWorkspace();
        var clock = new ManualTimeProvider();
        using var catalog = new LocalVaultCatalogService(
            workspace.Path,
            clock,
            TimeSpan.FromMinutes(5));
        using var creation = catalog.Create("Documents", Password.AsMemory());
        catalog.Open(SessionId, "Documents", Password.AsMemory());
        clock.Advance(TimeSpan.FromMinutes(6));

        Assert.Null(catalog.GetOpenSession(SessionId));
        using var reopened = VaultStore.Open(
            Path.Combine(workspace.Path, "Documents.vault"),
            Password.AsMemory());
        Assert.Equal(VaultStatus.Open, reopened.Status);
    }

    [Fact]
    public void Recover_rotates_password_and_returns_new_token()
    {
        using var workspace = new VaultTestWorkspace();
        using var catalog = new LocalVaultCatalogService(workspace.Path);
        string recoveryToken;
        using (var creation = catalog.Create("Documents", Password.AsMemory()))
        {
            recoveryToken = creation.GetRecoveryToken();
        }

        string replacementToken;
        using (var recovery = catalog.Recover(
                   "Documents",
                   recoveryToken,
                   NewPassword.AsMemory()))
        {
            replacementToken = recovery.GetRecoveryToken();
        }

        Assert.NotEqual(recoveryToken, replacementToken);
        Assert.Throws<VaultCredentialException>(
            () => catalog.Open(SessionId, "Documents", Password.AsMemory()));
        catalog.Open(SessionId, "Documents", NewPassword.AsMemory());
        Assert.NotNull(catalog.GetOpenSession(SessionId));
    }

    [Fact]
    public void Vault_name_cannot_escape_catalog_directory()
    {
        using var workspace = new VaultTestWorkspace();
        using var catalog = new LocalVaultCatalogService(workspace.Path);

        Assert.Throws<ArgumentException>(
            () => catalog.Create("../escape", Password.AsMemory()));
        Assert.Throws<ArgumentException>(
            () => catalog.Create("nested/escape", Password.AsMemory()));
        Assert.Throws<ArgumentException>(
            () => catalog.Create("..", Password.AsMemory()));
        Assert.DoesNotContain(
            Directory.EnumerateFiles(Path.GetDirectoryName(workspace.Path)!),
            path => path.EndsWith("escape.vault", StringComparison.Ordinal));
    }

    [Fact]
    public void Malformed_registry_fails_closed()
    {
        using var workspace = new VaultTestWorkspace();
        File.WriteAllText(
            Path.Combine(workspace.Path, ".vault-registry.json"),
            "{}");

        Assert.Throws<VaultUnavailableException>(
            () => new LocalVaultCatalogService(workspace.Path));
    }

    [Fact]
    public void Catalog_directory_has_one_exclusive_host_owner()
    {
        using var workspace = new VaultTestWorkspace();
        using (var owner = new LocalVaultCatalogService(workspace.Path))
        {
            Assert.Throws<VaultUnavailableException>(
                () => new LocalVaultCatalogService(workspace.Path));
            using (owner.Create("Documents", Password.AsMemory())) { }
        }

        using var restarted = new LocalVaultCatalogService(workspace.Path);
        Assert.Equal("Documents", Assert.Single(restarted.List()).Name);
    }

    [Fact]
    public void Migration_skips_bad_and_unsupported_files_once_and_keeps_valid_vaults()
    {
        using var workspace = new VaultTestWorkspace();
        var goodPath = Path.Combine(workspace.Path, "Good.vault");
        var corruptPath = Path.Combine(workspace.Path, "Corrupt.vault");
        var unsupportedPath = Path.Combine(workspace.Path, "Unsupported.vault");
        using (VaultStore.Create(goodPath, Password.AsMemory())) { }
        File.WriteAllBytes(corruptPath, [1, 2, 3]);
        File.WriteAllBytes(unsupportedPath, "ATLSVLT1\x02\x00\x00\x00\x01"u8.ToArray());
        var emptyId = File.ReadAllBytes(goodPath);
        emptyId.AsSpan(13, 16).Clear();
        File.WriteAllBytes(Path.Combine(workspace.Path, "EmptyId.vault"), emptyId);

        using (var catalog = new LocalVaultCatalogService(workspace.Path))
        {
            Assert.Equal("Good", Assert.Single(catalog.List()).Name);
        }

        File.Copy(goodPath, corruptPath, overwrite: true);
        using var restarted = new LocalVaultCatalogService(workspace.Path);
        Assert.Equal("Good", Assert.Single(restarted.List()).Name);
    }

    [Fact]
    public void Registry_load_retains_expected_id_when_file_is_missing_corrupt_or_replaced()
    {
        using var workspace = new VaultTestWorkspace();
        var path = Path.Combine(workspace.Path, "Documents.vault");
        var replacementPath = Path.Combine(workspace.Path, "Replacement.vault");
        var catalogPath = Path.Combine(workspace.Path, "catalog");
        using (VaultStore.Create(path, Password.AsMemory())) { }
        using (VaultStore.Create(replacementPath, Password.AsMemory())) { }
        var original = File.ReadAllBytes(path);
        using (var catalog = new LocalVaultCatalogService(catalogPath))
        {
            catalog.Register("Documents", path);
        }

        foreach (var state in new[] { "missing", "corrupt", "replaced" })
        {
            if (state == "missing")
            {
                File.Delete(path);
            }
            else if (state == "corrupt")
            {
                File.WriteAllBytes(path, [1, 2, 3]);
            }
            else
            {
                File.Copy(replacementPath, path, overwrite: true);
            }

            using var restarted = new LocalVaultCatalogService(catalogPath);
            var summary = Assert.Single(restarted.List());
            Assert.Equal(VaultStatus.Unavailable, summary.Status);
            Assert.False(summary.Verification.IsValid);
            Assert.ThrowsAny<VaultException>(
                () => restarted.Open(SessionId, "Documents", Password.AsMemory()));
        }

        File.WriteAllBytes(path, original);
        using var restored = new LocalVaultCatalogService(catalogPath);
        Assert.True(Assert.Single(restored.List()).Verification.IsValid);
        Assert.Equal("Documents", restored.Open(SessionId, "Documents", Password.AsMemory()).Name);
    }

    [Fact]
    public void Repeated_extensions_and_spaces_normalize_consistently_across_restart()
    {
        using var workspace = new VaultTestWorkspace();
        using (var catalog = new LocalVaultCatalogService(workspace.Path))
        {
            using (catalog.Create(" Documents.vault .VAULT ", Password.AsMemory())) { }
            Assert.Equal("Documents", Assert.Single(catalog.List()).Name);
            Assert.Equal("Documents", catalog.Open(SessionId, "Documents.vault", Password.AsMemory()).Name);
        }

        using var restarted = new LocalVaultCatalogService(workspace.Path);
        Assert.Equal("Documents", Assert.Single(restarted.List()).Name);
        restarted.Hide("Documents.vault .vault ");
        Assert.Empty(restarted.List());
        Assert.True(File.Exists(Path.Combine(workspace.Path, "Documents.vault")));
    }

    [Fact]
    public void Legacy_case_colliding_names_fail_closed()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var workspace = new VaultTestWorkspace();
        using (VaultStore.Create(
                   Path.Combine(workspace.Path, "Documents.vault"),
                   Password.AsMemory())) { }
        using (VaultStore.Create(
                   Path.Combine(workspace.Path, "documents.vault"),
                   Password.AsMemory())) { }

        Assert.Throws<VaultUnavailableException>(
            () => new LocalVaultCatalogService(workspace.Path));
    }

    [Fact]
    public void Hiding_one_vault_keeps_other_vault_open()
    {
        using var workspace = new VaultTestWorkspace();
        var firstPath = Path.Combine(workspace.Path, "First.vault");
        var secondPath = Path.Combine(workspace.Path, "Second.vault");
        using (VaultStore.Create(firstPath, Password.AsMemory())) { }
        using (VaultStore.Create(secondPath, Password.AsMemory())) { }

        using var catalog = new LocalVaultCatalogService(
            Path.Combine(workspace.Path, "catalog"));
        catalog.Register("First", firstPath);
        catalog.Register("Second", secondPath);

        catalog.Open(SessionId, "First", Password.AsMemory());
        catalog.Open(SessionId, "Second", Password.AsMemory());
        catalog.Hide("First");

        var remaining = Assert.Single(catalog.GetOpenSessions(SessionId));
        Assert.Equal("Second", remaining.Name);
        Assert.Contains(catalog.List(), vault => vault.Name == "Second");
        Assert.DoesNotContain(catalog.List(), vault => vault.Name == "First");
        Assert.True(File.Exists(firstPath));
        Assert.True(File.Exists(secondPath));
    }

    [Fact]
    public void Register_rejects_copy_of_same_vault()
    {
        using var workspace = new VaultTestWorkspace();
        var originalPath = Path.Combine(workspace.Path, "Original.vault");
        var copyPath = Path.Combine(workspace.Path, "Copy.vault");
        using (VaultStore.Create(originalPath, Password.AsMemory())) { }
        File.Copy(originalPath, copyPath);

        using var catalog = new LocalVaultCatalogService(
            Path.Combine(workspace.Path, "catalog"));
        catalog.Register("Original", originalPath);

        Assert.Throws<ArgumentException>(
            () => catalog.Register("Copy", copyPath));
    }

    [Fact]
    public void Registered_vault_path_replaced_by_different_vault_is_unavailable()
    {
        using var workspace = new VaultTestWorkspace();
        var registeredPath = Path.Combine(workspace.Path, "Registered.vault");
        var replacementPath = Path.Combine(workspace.Path, "Replacement.vault");
        using (VaultStore.Create(registeredPath, Password.AsMemory())) { }
        using (VaultStore.Create(replacementPath, NewPassword.AsMemory())) { }

        using var catalog = new LocalVaultCatalogService(
            Path.Combine(workspace.Path, "catalog"));
        catalog.Register("Registered", registeredPath);
        File.Copy(replacementPath, registeredPath, overwrite: true);

        var summary = Assert.Single(catalog.List());
        Assert.Equal(VaultStatus.Unavailable, summary.Status);
        Assert.False(summary.Verification.IsValid);
        Assert.Throws<VaultUnavailableException>(
            () => catalog.Open(
                SessionId,
                "Registered",
                NewPassword.AsMemory()));
    }

    [Fact]
    public void Rebinding_registered_name_locks_existing_session()
    {
        using var workspace = new VaultTestWorkspace();
        var registeredPath = Path.Combine(workspace.Path, "Registered.vault");
        var replacementPath = Path.Combine(workspace.Path, "Replacement.vault");
        using (VaultStore.Create(registeredPath, Password.AsMemory())) { }
        using (VaultStore.Create(replacementPath, NewPassword.AsMemory())) { }

        using var catalog = new LocalVaultCatalogService(
            Path.Combine(workspace.Path, "catalog"));
        catalog.Register("Registered", registeredPath);
        catalog.Open(SessionId, "Registered", Password.AsMemory());

        File.Copy(replacementPath, registeredPath, overwrite: true);
        catalog.Register("Registered", registeredPath);

        Assert.Empty(catalog.GetOpenSessions(SessionId));
    }

    [Fact]
    public void Recovery_rejects_replaced_registered_vault()
    {
        using var workspace = new VaultTestWorkspace();
        var registeredPath = Path.Combine(workspace.Path, "Registered.vault");
        var replacementPath = Path.Combine(workspace.Path, "Replacement.vault");
        string originalRecoveryToken;
        using (var created = VaultStore.Create(
                   registeredPath,
                   Password.AsMemory()))
        {
            originalRecoveryToken = created.GetRecoveryToken();
        }
        using (VaultStore.Create(
                   replacementPath,
                   NewPassword.AsMemory())) { }

        using var catalog = new LocalVaultCatalogService(
            Path.Combine(workspace.Path, "catalog"));
        catalog.Register("Registered", registeredPath);
        File.Copy(replacementPath, registeredPath, overwrite: true);

        Assert.Throws<VaultUnavailableException>(
            () => catalog.Recover(
                "Registered",
                originalRecoveryToken,
                "RecoveredPassword-2027!#".AsMemory()));
    }

    [Fact]
    public void Replaced_registered_vault_locks_existing_session()
    {
        using var workspace = new VaultTestWorkspace();
        var registeredPath = Path.Combine(workspace.Path, "Registered.vault");
        var replacementPath = Path.Combine(workspace.Path, "Replacement.vault");
        using (VaultStore.Create(registeredPath, Password.AsMemory())) { }
        using (VaultStore.Create(replacementPath, NewPassword.AsMemory())) { }

        using var catalog = new LocalVaultCatalogService(
            Path.Combine(workspace.Path, "catalog"));
        catalog.Register("Registered", registeredPath);
        catalog.Open(SessionId, "Registered", Password.AsMemory());

        File.Copy(replacementPath, registeredPath, overwrite: true);

        Assert.Null(catalog.GetOpenSession(SessionId));
        Assert.Empty(catalog.GetOpenSessions(SessionId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replacing_with_older_generation_of_same_vault_locks_session_and_stream(bool listAll)
    {
        using var workspace = new VaultTestWorkspace();
        using var catalog = new LocalVaultCatalogService(workspace.Path);
        using (catalog.Create("Documents", Password.AsMemory())) { }
        var path = Path.Combine(workspace.Path, "Documents.vault");
        var original = File.ReadAllBytes(path);
        catalog.Open(SessionId, "Documents", Password.AsMemory());
        byte[] content = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];
        var media = await catalog.ImportMediaAsync(
            SessionId, new MemoryStream(content, writable: false), content.Length);
        using var stream = catalog.OpenMediaRead(SessionId, media.Id, 0, content.Length);

        File.WriteAllBytes(path, original);

        if (listAll)
        {
            Assert.Empty(catalog.GetOpenSessions(SessionId));
        }
        else
        {
            Assert.Null(catalog.GetOpenSession(SessionId));
        }
        Assert.Empty(catalog.GetOpenSessions(SessionId));
        Assert.Throws<ObjectDisposedException>(() => stream.ReadByte());
        Assert.True(Assert.Single(catalog.List()).Verification.IsValid);
        Assert.Equal("Documents", catalog.Open(SessionId, "Documents", Password.AsMemory()).Name);
    }

    [Fact]
    public async Task Reading_active_session_after_replacement_returns_valid_open_fallback()
    {
        using var workspace = new VaultTestWorkspace();
        using var catalog = new LocalVaultCatalogService(workspace.Path);
        using (catalog.Create("Documents", Password.AsMemory())) { }
        using (catalog.Create("Other", Password.AsMemory())) { }
        var path = Path.Combine(workspace.Path, "Documents.vault");
        var original = File.ReadAllBytes(path);
        catalog.Open(SessionId, "Documents", Password.AsMemory());
        byte[] content = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];
        var media = await catalog.ImportMediaAsync(
            SessionId, new MemoryStream(content, writable: false), content.Length);
        using var stream = catalog.OpenMediaRead(SessionId, media.Id, 0, content.Length);
        catalog.Open(SessionId, "Other", Password.AsMemory());
        catalog.SelectActiveVault(SessionId, "Documents");

        File.WriteAllBytes(path, original);

        Assert.Equal("Other", catalog.GetOpenSession(SessionId)?.Name);
        Assert.Throws<ObjectDisposedException>(() => stream.ReadByte());
        Assert.Single(catalog.GetOpenSessions(SessionId));
    }

    [Fact]
    public async Task Media_range_routes_to_inactive_vault_and_rejects_substitution()
    {
        using var workspace = new VaultTestWorkspace();
        using var catalog = new LocalVaultCatalogService(workspace.Path);
        using (catalog.Create("Documents", Password.AsMemory())) { }
        using (catalog.Create("Other", Password.AsMemory())) { }
        catalog.Open(SessionId, "Documents", Password.AsMemory());
        byte[] content = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];
        var media = await catalog.ImportMediaAsync(SessionId, new MemoryStream(content), content.Length);
        catalog.Open(SessionId, "Other", Password.AsMemory());

        using var stream = catalog.OpenMediaRead(SessionId, media.Id, 2, 3);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        Assert.Equal(content[2..5], buffer.ToArray());
        Assert.Throws<KeyNotFoundException>(
            () => catalog.OpenMediaRead(SessionId, Guid.NewGuid(), 0, 1));

        var path = Path.Combine(workspace.Path, "Documents.vault");
        var replaced = File.ReadAllBytes(path);
        replaced[^1] ^= 0x20;
        File.WriteAllBytes(path, replaced);
        Assert.Throws<VaultCorruptedException>(
            () => catalog.OpenMediaRead(SessionId, media.Id, 0, 1));
    }

    [Fact]
    public async Task Catalog_refresh_defers_busy_validation_and_closes_stale_stream_after_import()
    {
        using var workspace = new VaultTestWorkspace();
        using var catalog = new LocalVaultCatalogService(workspace.Path);
        using (catalog.Create("Documents", Password.AsMemory())) { }
        catalog.Open(SessionId, "Documents", Password.AsMemory());
        byte[] content = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];
        var media = await catalog.ImportMediaAsync(SessionId, new MemoryStream(content), content.Length);
        using var preview = catalog.OpenMediaRead(SessionId, media.Id, 0, 1);
        var path = Path.Combine(workspace.Path, "Documents.vault");
        IReadOnlyList<LocalVaultOpenResult>? observedSessions = null;
        using var source = new CatalogRefreshStream(content, () =>
        {
            var bytes = File.ReadAllBytes(path);
            bytes[^1] ^= 0x20;
            File.WriteAllBytes(path, bytes);
            observedSessions = catalog.GetOpenSessionSnapshot(SessionId).Sessions;
        });

        await Assert.ThrowsAsync<VaultCorruptedException>(
            () => catalog.ImportMediaAsync(SessionId, source, content.Length));
        Assert.NotNull(observedSessions);
        var observed = Assert.Single(observedSessions);
        Assert.Equal("Documents", observed.Name);
        Assert.False(observed.IsPreviewAvailable);
        Assert.Empty(observed.Entries);
        Assert.Empty(observed.Media);
        Assert.Throws<ObjectDisposedException>(() => preview.ReadByte());
        Assert.Empty(catalog.GetOpenSessions(SessionId));
    }

    [Fact]
    public async Task Busy_session_remains_open_without_unvalidated_preview_and_recovers_after_import()
    {
        using var workspace = new VaultTestWorkspace();
        using var catalog = new LocalVaultCatalogService(workspace.Path);
        using (catalog.Create("Documents", Password.AsMemory())) { }
        using (catalog.Create("Other", Password.AsMemory())) { }
        catalog.Open(SessionId, "Other", Password.AsMemory());
        catalog.Open(SessionId, "Documents", Password.AsMemory());
        byte[] content = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];
        using var source = new PausedReadStream(content);
        var import = catalog.ImportMediaAsync(SessionId, source, content.Length);
        try
        {
            await source.Started.WaitAsync(TimeSpan.FromSeconds(10));
            var snapshot = catalog.GetOpenSessionSnapshot(SessionId);
            Assert.Equal(2, snapshot.Sessions.Count);
            var busy = Assert.Single(snapshot.Sessions, item => item.Name == "Documents");
            Assert.Same(busy, snapshot.Active);
            Assert.False(busy.IsPreviewAvailable);
            Assert.Empty(busy.Entries);
            Assert.Empty(busy.Media);
            Assert.True(Assert.Single(snapshot.Sessions, item => item.Name == "Other").IsPreviewAvailable);
        }
        finally
        {
            source.Resume();
        }

        var imported = await import.WaitAsync(TimeSpan.FromSeconds(10));
        var ready = catalog.GetOpenSessionSnapshot(SessionId);
        Assert.NotNull(ready.Active);
        Assert.Equal("Documents", ready.Active.Name);
        Assert.True(ready.Active.IsPreviewAvailable);
        Assert.Equal(imported, Assert.Single(ready.Active.Media));
    }

    [Fact]
    public void Moving_same_vault_rebind_locks_existing_session()
    {
        using var workspace = new VaultTestWorkspace();
        var originalPath = Path.Combine(workspace.Path, "Original.vault");
        var movedPath = Path.Combine(workspace.Path, "Moved.vault");
        using (VaultStore.Create(originalPath, Password.AsMemory())) { }
        File.Copy(originalPath, movedPath);

        using var catalog = new LocalVaultCatalogService(
            Path.Combine(workspace.Path, "catalog"));
        catalog.Register("Documents", originalPath);
        catalog.Open(SessionId, "Documents", Password.AsMemory());

        catalog.Register("Documents", movedPath);

        Assert.Empty(catalog.GetOpenSessions(SessionId));
        var summary = Assert.Single(catalog.List());
        Assert.Equal("Documents", summary.Name);
        Assert.True(summary.Verification.IsValid);
    }

    [Fact]
    public async Task Import_persists_media_after_lock_and_service_restart()
    {
        using var workspace = new VaultTestWorkspace();
        byte[] content = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];

        {
            using var catalog = new LocalVaultCatalogService(workspace.Path);
            using var creation = catalog.Create("Documents", Password.AsMemory());
            catalog.Open(SessionId, "Documents", Password.AsMemory());
            var imported = await catalog.ImportMediaAsync(
                SessionId,
                new MemoryStream(content, writable: false),
                content.LongLength);
            var active = catalog.GetOpenSession(SessionId);

            Assert.NotNull(active);
            Assert.Equal(imported, Assert.Single(active.Media));
            Assert.Contains(imported.OpaquePath, active.Entries.Select(entry => entry.Name));
            catalog.Lock(SessionId);
        }

        using var restarted = new LocalVaultCatalogService(workspace.Path);
        var reopened = restarted.Open(
            SessionId,
            "Documents",
            Password.AsMemory());
        var media = Assert.Single(reopened.Media);
        Assert.Equal("image/jpeg", media.MimeType);
        Assert.Equal(content.LongLength, media.Length);
        Assert.True(restarted.Verify("Documents").IsValid);
    }

    [Fact]
    public async Task Cancelled_import_keeps_open_vault_and_previous_manifest()
    {
        using var workspace = new VaultTestWorkspace();
        using var catalog = new LocalVaultCatalogService(workspace.Path);
        using var creation = catalog.Create("Documents", Password.AsMemory());
        catalog.Open(SessionId, "Documents", Password.AsMemory());
        using var cancellation = new CancellationTokenSource();
        var stream = new CancellingStream(
            cancellation,
            [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4]);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => catalog.ImportMediaAsync(
                SessionId,
                stream,
                stream.Length,
                cancellation.Token));

        var active = catalog.GetOpenSession(SessionId);
        Assert.NotNull(active);
        Assert.Empty(active.Media);
        Assert.Empty(active.Entries);
    }

    [Fact]
    public async Task Media_range_opens_verified_partial_stream_and_lock_invalidates_it()
    {
        using var workspace = new VaultTestWorkspace();
        using var catalog = new LocalVaultCatalogService(workspace.Path);
        using var creation = catalog.Create("Documents", Password.AsMemory());
        catalog.Open(SessionId, "Documents", Password.AsMemory());
        byte[] content = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6];
        var media = await catalog.ImportMediaAsync(
            SessionId,
            new MemoryStream(content, writable: false),
            content.LongLength);

        using var stream = catalog.OpenMediaRead(
            SessionId,
            media.Id,
            offset: 3,
            length: 4);
        var output = new byte[4];
        Assert.Equal(4, stream.Read(output));

        Assert.Equal([0xE0, 1, 2, 3], output);
        catalog.Lock(SessionId);
        Assert.Throws<ObjectDisposedException>(() => stream.ReadByte());
    }

    [Fact]
    public void Media_range_parser_supports_random_suffix_open_and_invalid_ranges()
    {
        var random = MediaRangeParser.Parse("bytes=3-6", 10);
        Assert.True(random.IsValid);
        Assert.True(random.IsRangeRequest);
        Assert.Equal(new MediaRange(3, 6), random.Range);

        var suffix = MediaRangeParser.Parse("bytes=-3", 10);
        Assert.Equal(new MediaRange(7, 9), suffix.Range);

        var open = MediaRangeParser.Parse("bytes=8-", 10);
        Assert.Equal(new MediaRange(8, 9), open.Range);

        Assert.False(MediaRangeParser.Parse("bytes=10-", 10).IsValid);
        Assert.False(MediaRangeParser.Parse("items=0-2", 10).IsValid);
        Assert.False(MediaRangeParser.Parse("bytes=6-3", 10).IsValid);
        Assert.False(MediaRangeParser.Parse("bytes=+3-6", 10).IsValid);
        Assert.False(MediaRangeParser.Parse("bytes= 3-6", 10).IsValid);

        var clamped = MediaRangeParser.Parse("bytes=8-99999999999999999999", 10);
        Assert.True(clamped.IsValid);
        Assert.Equal(new MediaRange(8, 9), clamped.Range);

        var suffixOverflow = MediaRangeParser.Parse(
            "bytes=-999999999999999999999999999999",
            10);
        Assert.True(suffixOverflow.IsValid);
        Assert.Equal(new MediaRange(0, 9), suffixOverflow.Range);
    }

    [Fact]
    public void Application_preview_interface_remains_read_only()
    {
        var methods = typeof(Atlasum.Application.Vault.IVaultPreviewProvider)
            .GetMethods()
            .Select(method => method.Name)
            .ToArray();

        Assert.DoesNotContain("ImportMediaAsync", methods);
        Assert.DoesNotContain("Write", methods);
    }

    private sealed class VaultTestWorkspace : IDisposable
    {
        public VaultTestWorkspace()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "AtlasumVaultCatalogTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan duration) => _now += duration;
    }

    private sealed class PausedReadStream(byte[] content) : MemoryStream(content, writable: false)
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _paused;

        public Task Started => _started.Task;

        public void Resume() => _resume.TrySetResult();

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (!_paused)
            {
                _paused = true;
                _started.TrySetResult();
                await _resume.Task.WaitAsync(cancellationToken);
            }

            return await base.ReadAsync(buffer, cancellationToken);
        }
    }

    private sealed class CatalogRefreshStream(byte[] content, Action refresh)
        : MemoryStream(content, writable: false)
    {
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            refresh();
            throw new OperationCanceledException("Synthetic interruption after catalog refresh.");
        }
    }

    private sealed class CancellingStream(
        CancellationTokenSource cancellation,
        byte[] content) : MemoryStream(content, writable: false)
    {
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellation.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return base.ReadAsync(buffer, cancellationToken);
        }
    }
}
