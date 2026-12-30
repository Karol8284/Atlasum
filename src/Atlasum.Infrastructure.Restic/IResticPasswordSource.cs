namespace Atlasum.Infrastructure.Restic;

public interface IResticPasswordSource
{
    ValueTask<string> GetPasswordAsync(
        string repositoryId,
        CancellationToken cancellationToken);
}
