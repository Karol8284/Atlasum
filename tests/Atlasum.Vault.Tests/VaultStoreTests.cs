using Atlasum.Vault;
using Atlasum.Vault.Internal;

namespace Atlasum.Vault.Tests;

public sealed class VaultStoreTests
{
    private const string Password = "correct-horse-battery-9 staple!";
    private const string WrongPassword = "wrong-horse-battery-8 staple!";
    private const string NewPassword = "new-correct-horse-battery-7 staple!";

    [Fact]
    public void Vault_id_reader_stops_before_payload_and_retains_structural_validation()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("atlasum.vault");
        using var creation = VaultStore.Create(path, Password.AsMemory());
        var bytes = File.ReadAllBytes(path);
        var file = VaultBinaryCodec.Parse(bytes);
        using var stream = new MemoryStream(bytes, writable: false);

        Assert.Equal(file.VaultId, VaultBinaryCodec.ReadVaultId(stream));
        Assert.Equal(bytes.Length - file.Payload.Length, stream.Position);
        Assert.Equal(file.VaultId, VaultStore.GetVaultId(path));

        File.WriteAllBytes(path, bytes[..^1]);
        Assert.Throws<VaultCorruptedException>(() => VaultStore.GetVaultId(path));
        File.WriteAllBytes(path, [.. bytes, 0]);
        Assert.Throws<VaultCorruptedException>(() => VaultStore.GetVaultId(path));
        var emptyId = bytes.ToArray();
        emptyId.AsSpan(13, 16).Clear();
        File.WriteAllBytes(path, emptyId);
        Assert.Throws<VaultCorruptedException>(() => VaultStore.GetVaultId(path));
        bytes[8] = 2;
        File.WriteAllBytes(path, bytes);
        Assert.Throws<VaultUnavailableException>(() => VaultStore.GetVaultId(path));
        File.WriteAllBytes(path, "invalid"u8.ToArray());
        Assert.Throws<VaultCorruptedException>(() => VaultStore.GetVaultId(path));
    }

    [Fact]
    public void Create_open_write_read_and_reopen_preserves_synthetic_entry()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("atlasum.vault");
        var syntheticContent = "synthetic private archive"u8.ToArray();

        using (var creation = VaultStore.Create(path, Password.AsMemory()))
        {
            Assert.Equal(path, creation.VaultPath);
            Assert.Matches("^[0-9a-f]{64}$", creation.GetRecoveryToken());
        }

        Assert.Equal(VaultStatus.Locked, VaultStore.GetStatus(path));

        using (var session = VaultStore.Open(path, Password.AsMemory()))
        {
            Assert.Equal(VaultStatus.Open, session.Status);
            session.Write("document-001", syntheticContent);
            Assert.Equal(syntheticContent, session.Read("document-001"));
            Assert.True(session.VerifyIntegrity().IsValid);
            session.Lock();
            Assert.Equal(VaultStatus.Locked, session.Status);
        }

        using var reopened = VaultStore.Open(path, Password.AsMemory());
        Assert.Equal(syntheticContent, reopened.Read("document-001"));
    }

    [Fact]
    public void Read_batch_detects_active_file_change_after_callback()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("batch.vault");
        using (VaultStore.Create(path, Password.AsMemory())) { }
        using var session = VaultStore.Open(path, Password.AsMemory());
        session.Write("first", "first-content"u8.ToArray());
        session.Write("second", "second-content"u8.ToArray());
        var callbackCount = 0;

        Assert.Throws<VaultCorruptedException>(
            () => session.ReadBatch(
                ["first", "second"],
                (_, content) =>
                {
                    callbackCount++;
                    Assert.NotEmpty(content);
                    var bytes = File.ReadAllBytes(path);
                    bytes[^1] ^= 0x20;
                    File.WriteAllBytes(path, bytes);
                }));

        Assert.InRange(callbackCount, 1, 2);
    }

    [Fact]
    public void Wrong_password_is_rejected_without_changing_vault()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("atlasum.vault");
        using var creation = VaultStore.Create(path, Password.AsMemory());
        var original = File.ReadAllBytes(path);

        Assert.Throws<VaultCredentialException>(() => VaultStore.Open(path, WrongPassword.AsMemory()));
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Equal(VaultStatus.Locked, VaultStore.GetStatus(path));
    }

    [Fact]
    public void Missing_vault_does_not_create_lock_file()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("missing.vault");

        Assert.Throws<VaultUnavailableException>(() => VaultStore.Open(path, Password.AsMemory()));
        Assert.False(File.Exists(path + ".lock"));
    }

    [Fact]
    public void Payload_tampering_is_reported_as_corruption()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("atlasum.vault");
        using (var creation = VaultStore.Create(path, Password.AsMemory()))
        {
        }

        var bytes = File.ReadAllBytes(path);
        bytes[^1] ^= 0x80;
        File.WriteAllBytes(path, bytes);

        Assert.True(VaultStore.Verify(path).IsValid);
        Assert.Throws<VaultCorruptedException>(() => VaultStore.Open(path, Password.AsMemory()));
    }

    [Fact]
    public void Structural_damage_is_reported_without_opening()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("atlasum.vault");
        using var creation = VaultStore.Create(path, Password.AsMemory());
        var bytes = File.ReadAllBytes(path);
        bytes[0] ^= 0x01;
        File.WriteAllBytes(path, bytes);

        Assert.Equal(VaultStatus.Corrupted, VaultStore.GetStatus(path));
        var verification = VaultStore.Verify(path);
        Assert.False(verification.IsValid);
        Assert.Equal(VaultVerificationLevel.Structural, verification.Level);
    }

    [Fact]
    public void Open_vault_rejects_second_session()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("atlasum.vault");
        using var creation = VaultStore.Create(path, Password.AsMemory());
        using var first = VaultStore.Open(path, Password.AsMemory());

        Assert.Throws<VaultUnavailableException>(() => VaultStore.Open(path, Password.AsMemory()));
    }

    [Fact]
    public void Active_file_substitution_is_detected_before_write()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("atlasum.vault");
        using var creation = VaultStore.Create(path, Password.AsMemory());
        using var session = VaultStore.Open(path, Password.AsMemory());
        var substituted = File.ReadAllBytes(path);
        substituted[^1] ^= 0x20;
        File.WriteAllBytes(path, substituted);

        Assert.False(session.VerifyIntegrity().IsValid);
        Assert.Throws<VaultCorruptedException>(
            () => session.Write("document-001", "synthetic bytes"u8.ToArray()));
        Assert.Equal(substituted, File.ReadAllBytes(path));
    }

    [Fact]
    public void Older_payload_cannot_be_spliced_into_newer_authenticated_envelope()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("atlasum.vault");
        using var creation = VaultStore.Create(path, Password.AsMemory());
        var generationOne = VaultBinaryCodec.Parse(File.ReadAllBytes(path));
        using (var session = VaultStore.Open(path, Password.AsMemory()))
        {
            session.Write("document-001", "second generation"u8.ToArray());
        }

        var generationTwo = VaultBinaryCodec.Parse(File.ReadAllBytes(path));
        var hybrid = VaultBinaryCodec.Serialize(
            generationTwo.VaultId,
            generationTwo.Generation,
            generationTwo.DataEpoch,
            generationTwo.PasswordWrapper,
            generationTwo.RecoveryWrapper,
            generationTwo.CatalogNonce,
            generationTwo.CatalogTag,
            generationOne.PayloadNonce,
            generationOne.Payload);
        File.WriteAllBytes(path, hybrid);

        Assert.Throws<VaultCorruptedException>(() => VaultStore.Open(path, Password.AsMemory()));
    }

    [Fact]
    public void Backup_is_encrypted_complete_and_not_overwritten()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("atlasum.vault");
        var backupPath = workspace.Path("backup.vault");
        using var creation = VaultStore.Create(path, Password.AsMemory());
        using var session = VaultStore.Open(path, Password.AsMemory());
        session.Write("image-001", "synthetic bytes"u8.ToArray());

        Assert.Equal(backupPath, session.Backup(backupPath));
        Assert.True(VaultStore.Verify(backupPath).IsValid);
        Assert.NotEqual(File.ReadAllBytes(backupPath), "synthetic bytes"u8.ToArray());
        Assert.Throws<VaultUnavailableException>(() => session.Backup(backupPath));
    }

    [Fact]
    public void Interrupted_write_keeps_previous_active_vault()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("atlasum.vault");
        using var creation = VaultStore.Create(path, Password.AsMemory());
        using var session = VaultStore.Open(path, Password.AsMemory());
        session.Write("document-001", "first synthetic value"u8.ToArray());
        session.CommitFault = new ThrowBeforeReplaceFault();

        Assert.Throws<VaultUnavailableException>(
            () => session.Write("document-001", "second synthetic value"u8.ToArray()));
        session.CommitFault = null;
        Assert.Equal("first synthetic value"u8.ToArray(), session.Read("document-001"));

        session.Lock();
        using var reopened = VaultStore.Open(path, Password.AsMemory());
        Assert.Equal("first synthetic value"u8.ToArray(), reopened.Read("document-001"));
        Assert.Empty(Directory.GetFiles(workspace.Root, "*.tmp"));
    }

    [Fact]
    public void Recovery_rotates_both_wrappers_and_preserves_synthetic_data()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("atlasum.vault");
        string recoveryToken;
        using (var creation = VaultStore.Create(path, Password.AsMemory()))
        {
            recoveryToken = creation.GetRecoveryToken();
        }

        using (var session = VaultStore.Open(path, Password.AsMemory()))
        {
            session.Write("document-001", "synthetic recovery data"u8.ToArray());
        }

        using (var recovery = VaultStore.Recover(path, recoveryToken, NewPassword.AsMemory()))
        {
            Assert.NotEqual(recoveryToken, recovery.GetRecoveryToken());
        }

        Assert.Throws<VaultCredentialException>(() => VaultStore.Open(path, Password.AsMemory()));
        using var reopened = VaultStore.Open(path, NewPassword.AsMemory());
        Assert.Equal("synthetic recovery data"u8.ToArray(), reopened.Read("document-001"));
    }

    [Fact]
    public void Wrong_recovery_token_does_not_change_active_vault()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("atlasum.vault");
        using var creation = VaultStore.Create(path, Password.AsMemory());
        var original = File.ReadAllBytes(path);

        Assert.Throws<VaultCredentialException>(
            () => VaultStore.Recover(path, new string('0', 64), NewPassword.AsMemory()));
        Assert.Equal(original, File.ReadAllBytes(path));
        using var session = VaultStore.Open(path, Password.AsMemory());
        Assert.Equal(VaultStatus.Open, session.Status);
    }

    [Fact]
    public void Interrupted_recovery_keeps_previous_password_and_token_usable()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("atlasum.vault");
        string recoveryToken;
        using (var creation = VaultStore.Create(path, Password.AsMemory()))
        {
            recoveryToken = creation.GetRecoveryToken();
        }

        Assert.Throws<VaultUnavailableException>(
            () => VaultStore.Recover(
                path,
                recoveryToken,
                NewPassword.AsMemory(),
                new ThrowBeforeReplaceFault()));
        using var oldPasswordSession = VaultStore.Open(path, Password.AsMemory());
        Assert.Equal(VaultStatus.Open, oldPasswordSession.Status);
        oldPasswordSession.Lock();

        using var recovery = VaultStore.Recover(path, recoveryToken, NewPassword.AsMemory());
        Assert.Matches("^[0-9a-f]{64}$", recovery.GetRecoveryToken());
    }

    [Fact]
    public void Symbolic_link_vault_path_is_rejected()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var workspace = new TestWorkspace();
        var target = workspace.Path("target.vault");
        var link = workspace.Path("link.vault");
        File.WriteAllBytes(target, [1, 2, 3]);
        File.CreateSymbolicLink(link, target);

        Assert.Throws<VaultUnavailableException>(
            () => VaultStore.Open(link, Password.AsMemory()));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(target));
    }

    private sealed class ThrowBeforeReplaceFault : IVaultCommitFault
    {
        public void BeforeReplace() => throw new IOException("Synthetic interruption before atomic replace.");
    }

    private sealed class TestWorkspace : IDisposable
    {
        public TestWorkspace()
        {
            Root = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "AtlasumVaultTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public string Path(string name) => System.IO.Path.Combine(Root, name);

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}
