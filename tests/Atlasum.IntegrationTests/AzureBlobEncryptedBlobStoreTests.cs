using System.Net;
using System.Security.Cryptography;
using Atlasum.Infrastructure.AzureBlob;
using Atlasum.Vault;

namespace Atlasum.IntegrationTests;

public sealed class AzureBlobEncryptedBlobStoreTests
{
    [Fact]
    public async Task Put_verify_commit_range_and_replay_are_synthetic()
    {
        using var workspace = new AzureTestWorkspace();
        var ciphertext = "azure-ciphertext-synthetic"u8.ToArray();
        var package = CreatePackage(ciphertext);
        var handler = new FakeAzureHandler(ciphertext);
        using var http = new HttpClient(handler);
        var store = new AzureBlobEncryptedBlobStore(
            http,
            new Uri("https://synthetic.blob.core.windows.net/atlasum"),
            workspace.Root);

        var pending = await store.PutAsync(
            package,
            new MemoryStream(ciphertext, writable: false));
        Assert.Equal(EncryptedBlobState.Pending, pending.State);

        var verification = await store.VerifyAsync(package);
        Assert.True(verification.IsValid);

        var committed = await store.CommitAsync(package);
        Assert.Equal(EncryptedBlobState.Committed, committed.State);
        Assert.Equal(committed, await store.CommitAsync(package));

        await using var range = await store.GetRangeAsync(
            package.ObjectId,
            package.Generation,
            4,
            6);
        using var memory = new MemoryStream();
        await range.CopyToAsync(memory);
        Assert.Equal(ciphertext.AsSpan(4, 6).ToArray(), memory.ToArray());
    }

    [Fact]
    public async Task Delete_pending_removes_pending_blob_and_manifest()
    {
        using var workspace = new AzureTestWorkspace();
        var ciphertext = "delete-azure-ciphertext"u8.ToArray();
        var package = CreatePackage(ciphertext);
        var handler = new FakeAzureHandler(ciphertext);
        using var http = new HttpClient(handler);
        var store = new AzureBlobEncryptedBlobStore(
            http,
            new Uri("https://synthetic.blob.core.windows.net/atlasum"),
            workspace.Root);

        await store.PutAsync(
            package,
            new MemoryStream(ciphertext, writable: false));
        await store.DeletePendingAsync(package.ObjectId, package.Generation);

        Assert.Equal(1, handler.DeleteCalls);
        Assert.False((await store.VerifyAsync(package)).IsValid);
    }

    [Fact]
    public async Task Conflicting_generation_is_not_overwritten()
    {
        using var workspace = new AzureTestWorkspace();
        var first = "azure-first"u8.ToArray();
        var second = "azure-second"u8.ToArray();
        var objectId = Guid.NewGuid();
        var firstPackage = new EncryptedObjectPackage(
            objectId,
            1,
            first.Length,
            Convert.ToHexStringLower(SHA256.HashData(first)),
            1);
        var secondPackage = new EncryptedObjectPackage(
            objectId,
            1,
            second.Length,
            Convert.ToHexStringLower(SHA256.HashData(second)),
            1);
        var handler = new FakeAzureHandler(first);
        using var http = new HttpClient(handler);
        var store = new AzureBlobEncryptedBlobStore(
            http,
            new Uri("https://synthetic.blob.core.windows.net/atlasum"),
            workspace.Root);

        await store.PutAsync(
            firstPackage,
            new MemoryStream(first, writable: false));
        await Assert.ThrowsAsync<VaultMediaException>(
            () => store.PutAsync(
                secondPackage,
                new MemoryStream(second, writable: false)));
    }

    private static EncryptedObjectPackage CreatePackage(byte[] ciphertext) =>
        new(
            Guid.NewGuid(),
            1,
            ciphertext.LongLength,
            Convert.ToHexStringLower(SHA256.HashData(ciphertext)),
            1);

    private sealed class FakeAzureHandler(byte[] ciphertext) : HttpMessageHandler
    {
        public int DeleteCalls { get; private set; }
        private bool _deleted;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            HttpResponseMessage response;
            if (request.Method == HttpMethod.Head)
            {
                if (_deleted)
                {
                    response = new HttpResponseMessage(HttpStatusCode.NotFound);
                    return Task.FromResult(response);
                }

                response = new HttpResponseMessage(HttpStatusCode.OK);
                response.Content = new ByteArrayContent([]);
                response.Content.Headers.ContentLength = ciphertext.Length;
                var sha = Convert.ToHexStringLower(SHA256.HashData(ciphertext));
                response.Headers.Add("x-ms-meta-sha256", sha);
            }
            else if (request.Method == HttpMethod.Delete)
            {
                DeleteCalls++;
                _deleted = true;
                response = new HttpResponseMessage(HttpStatusCode.Accepted);
            }
            else if (request.Method == HttpMethod.Put &&
                     request.RequestUri!.Query.Contains("comp=blocklist"))
            {
                response = new HttpResponseMessage(HttpStatusCode.Created);
                response.Headers.ETag =
                    new System.Net.Http.Headers.EntityTagHeaderValue("\"synthetic-etag\"");
            }
            else if (request.Method == HttpMethod.Put &&
                     request.Headers.Contains("x-ms-copy-source"))
            {
                response = new HttpResponseMessage(HttpStatusCode.Accepted);
            }
            else if (request.Method == HttpMethod.Put)
            {
                response = new HttpResponseMessage(HttpStatusCode.Created);
            }
            else if (request.Method == HttpMethod.Get)
            {
                var range = request.Headers.Range?.ToString();
                if (range is not null)
                {
                    response = new HttpResponseMessage(HttpStatusCode.PartialContent)
                    {
                        Content = new ByteArrayContent(ciphertext.AsSpan(4, 6).ToArray())
                    };
                }
                else
                {
                    response = new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(ciphertext)
                    };
                }
            }
            else
            {
                response = new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            return Task.FromResult(response);
        }
    }

    private sealed class AzureTestWorkspace : IDisposable
    {
        public AzureTestWorkspace()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "AtlasumAzureBlobTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}
