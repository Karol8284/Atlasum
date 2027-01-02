using Atlasum.Infrastructure.Vault;

namespace Atlasum.IntegrationTests;

public sealed class CryptomatorCliServiceTests
{
    [Fact]
    public void GetStatus_WhenNoSession_IsClosed()
    {
        using var service = new CryptomatorCliService(null);

        var status = service.GetStatus();

        Assert.False(status.IsMounted);
        Assert.Null(status.VaultPath);
        Assert.Null(status.MountPoint);
        Assert.Null(status.State);
    }

    [Fact]
    public async Task Unlock_WhenVaultDirectoryDoesNotExist_FailsBeforeStartingCli()
    {
        using var service = new CryptomatorCliService(@"C:\definitely-missing\cryptomator-cli.exe");

        var result = await service.UnlockAsync(
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
            @"X:",
            "test-password");

        Assert.False(result.IsSuccess);
        Assert.Equal("Vault directory was not found.", result.Message);
    }
}
