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
}
