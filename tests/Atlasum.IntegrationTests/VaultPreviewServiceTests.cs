using System.Reflection;
using Atlasum.Application.Vault;
using Atlasum.ConsoleApp;
using Atlasum.Infrastructure.Vault;
using Atlasum.Vault;

namespace Atlasum.IntegrationTests;

public sealed class VaultPreviewServiceTests
{
    private const string Password = "integration-password-1234567890!";

    [Fact]
    public void Unlocked_provider_exposes_only_controlled_preview_entries()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("synthetic.vault");
        CreateSyntheticVault(path, "entry-001", "synthetic private bytes"u8.ToArray());
        using var provider = LocalVaultPreviewProvider.Open(path, Password.AsMemory());
        var service = new VaultPreviewService(provider);

        var items = service.List();
        var item = Assert.Single(items);
        Assert.Equal("entry-001", item.Name);
        Assert.Equal("synthetic private bytes"u8.Length, item.Length);

        using var stream = service.OpenRead("entry-001");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        Assert.Equal("synthetic private bytes"u8.ToArray(), memory.ToArray());
    }

    [Fact]
    public void Lock_invalidates_open_stream_and_allows_reopen()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("synthetic.vault");
        CreateSyntheticVault(path, "entry-001", "synthetic private bytes"u8.ToArray());
        var provider = LocalVaultPreviewProvider.Open(path, Password.AsMemory());
        var service = new VaultPreviewService(provider);
        var stream = service.OpenRead("entry-001");

        service.Lock();

        Assert.False(provider.IsOpen);
        Assert.Throws<InvalidOperationException>(() => service.List());
        Assert.Throws<ObjectDisposedException>(() => stream.ReadByte());
        using var reopened = VaultStore.Open(path, Password.AsMemory());
        Assert.Equal(VaultStatus.Open, reopened.Status);
    }

    [Fact]
    public void Console_preview_locks_before_return_and_does_not_echo_password()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("synthetic.vault");
        CreateSyntheticVault(path, "entry-001", "synthetic private bytes"u8.ToArray());
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = ConsoleVaultPreview.Run(
            ["vault", "preview", path],
            output,
            error,
            () => Password.ToCharArray());

        Assert.Equal(0, exitCode);
        Assert.Contains("entry-001", output.ToString());
        Assert.DoesNotContain(Password, output.ToString());
        Assert.DoesNotContain(Password, error.ToString());
        using var reopened = VaultStore.Open(path, Password.AsMemory());
        Assert.Equal(VaultStatus.Open, reopened.Status);
    }

    [Fact]
    public void Console_preview_returns_controlled_error_when_password_reader_fails()
    {
        using var workspace = new TestWorkspace();
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = ConsoleVaultPreview.Run(
            ["vault", "preview", workspace.Path("synthetic.vault")],
            output,
            error,
            () => throw new InvalidOperationException("No interactive console is available."));

        Assert.Equal(1, exitCode);
        Assert.Contains("Vault preview failed", error.ToString());
        Assert.DoesNotContain("StackTrace", error.ToString());
    }

    [Fact]
    public async Task Lock_does_not_zero_an_in_flight_read()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Path("synthetic.vault");
        var expected = Enumerable.Range(0, 4 * 1024 * 1024)
            .Select(index => (byte)(index % 251))
            .ToArray();
        CreateSyntheticVault(path, "entry-large", expected);
        var provider = LocalVaultPreviewProvider.Open(path, Password.AsMemory());
        var service = new VaultPreviewService(provider);
        using var stream = service.OpenRead("entry-large");

        var readTask = Task.Run(() =>
        {
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        });
        provider.Lock();

        try
        {
            var actual = await readTask;
            Assert.Equal(expected, actual);
        }
        catch (AggregateException exception) when (
            exception.InnerExceptions.All(inner => inner is ObjectDisposedException))
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    [Fact]
    public void Vault_failure_does_not_initialize_or_mutate_normal_catalog()
    {
        using var workspace = new TestWorkspace();
        var missingPath = workspace.Path("missing.vault");
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = ConsoleVaultPreview.Run(
            ["vault", "preview", missingPath],
            output,
            error,
            () => Password.ToCharArray());

        Assert.Equal(1, exitCode);
        Assert.DoesNotContain(Password, error.ToString());
        Assert.Empty(Directory.GetFiles(workspace.Root, "*", SearchOption.TopDirectoryOnly));
    }

    [Fact]
    public void Application_vault_contract_does_not_accept_secrets_or_physical_paths()
    {
        var forbiddenTerms = new[] { "password", "key", "secret", "recoverytoken", "vaultpath", "physicalpath", "path" };
        var vaultContractTypes = typeof(IVaultPreviewProvider).Assembly
            .GetTypes()
            .Where(type => type.IsPublic &&
                           type.Namespace?.StartsWith(
                               "Atlasum.Application.Vault",
                               StringComparison.Ordinal) == true)
            .ToArray();

        var signatures = vaultContractTypes
            .Select(type => type.ToString())
            .Concat(vaultContractTypes.SelectMany(type =>
                type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                    .Select(member => member.ToString() ?? string.Empty)))
            .Concat(vaultContractTypes.SelectMany(type =>
                type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                    .SelectMany(method => method.GetParameters())
                    .Select(parameter => parameter.Name ?? string.Empty)));

        Assert.All(
            signatures,
            signature => Assert.DoesNotContain(
                forbiddenTerms,
                term => signature.Contains(term, StringComparison.OrdinalIgnoreCase)));
    }

    private static void CreateSyntheticVault(string path, string entryName, byte[] content)
    {
        using var creation = VaultStore.Create(path, Password.AsMemory());
        using var session = VaultStore.Open(path, Password.AsMemory());
        session.Write(entryName, content);
    }

    private sealed class TestWorkspace : IDisposable
    {
        public TestWorkspace()
        {
            Root = global::System.IO.Path.Combine(
                global::System.IO.Path.GetTempPath(),
                "AtlasumVaultPreviewTests",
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
