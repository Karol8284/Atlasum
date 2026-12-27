using System.Net;
using System.Security.Cryptography;
using System.Text;
using Atlasum.Infrastructure.OneDrive;
using Atlasum.Vault;

namespace Atlasum.IntegrationTests;

public sealed class OneDriveEncryptedBlobStoreTests
{
    [Fact]
    public async Task Put_commit_verify_range_and_delete_pending_use_graph_contract()
    {
        using var workspace = new OneDriveTestWorkspace();
        var ciphertext = "onedrive-ciphertext-synthetic"u8.ToArray();
        var package = CreatePackage(ciphertext);
        var handler = new FakeGraphHandler(ciphertext);
        using var http = new HttpClient(handler);
        http.DefaultRequestHeaders.Authorization =
            new("Bearer", "synthetic-not-a-real-token");
        var store = new OneDriveEncryptedBlobStore(http, workspace.Root);

        var pending = await store.PutAsync(
            package,
            new MemoryStream(ciphertext, writable: false));
        Assert.Equal(EncryptedBlobState.Pending, pending.State);

        var verification = await store.VerifyAsync(package);
        Assert.True(verification.IsValid);

        var committed = await store.CommitAsync(package);
        Assert.Equal(EncryptedBlobState.Committed, committed.State);

        await using var range = await store.GetRangeAsync(
            package.ObjectId,
            package.Generation,
            5,
            7);
        using var memory = new MemoryStream();
        await range.CopyToAsync(memory);
        Assert.Equal(ciphertext.AsSpan(5, 7).ToArray(), memory.ToArray());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.DeletePendingAsync(package.ObjectId, package.Generation));
    }

    [Fact]
    public async Task Delete_pending_removes_pending_graph_object_and_manifest()
    {
        using var workspace = new OneDriveTestWorkspace();
        var ciphertext = "delete-onedrive-ciphertext"u8.ToArray();
        var package = CreatePackage(ciphertext);
        var handler = new FakeGraphHandler(ciphertext);
        using var http = new HttpClient(handler);
        var store = new OneDriveEncryptedBlobStore(http, workspace.Root);

        await store.PutAsync(
            package,
            new MemoryStream(ciphertext, writable: false));
        await store.DeletePendingAsync(package.ObjectId, package.Generation);

        Assert.Equal(1, handler.DeleteCalls);
        Assert.False((await store.VerifyAsync(package)).IsValid);
    }

    [Fact]
    public async Task Put_rejects_conflicting_package_for_same_generation()
    {
        using var workspace = new OneDriveTestWorkspace();
        var first = "first-onedrive-ciphertext"u8.ToArray();
        var second = "second-onedrive-ciphertext"u8.ToArray();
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
        var handler = new FakeGraphHandler(first);
        using var http = new HttpClient(handler);
        var store = new OneDriveEncryptedBlobStore(http, workspace.Root);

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

    private sealed class FakeGraphHandler(byte[] ciphertext) : HttpMessageHandler
    {
        public int DeleteCalls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            HttpResponseMessage response;
            if (request.Method == HttpMethod.Post &&
                request.RequestUri!.AbsoluteUri.Contains("createUploadSession"))
            {
                response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"uploadUrl":"https://upload.synthetic.invalid/session"}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }
            else if (request.Method == HttpMethod.Put &&
                     request.RequestUri!.Host == "upload.synthetic.invalid")
            {
                response = new HttpResponseMessage(
                    request.Content!.Headers.ContentRange!.To == ciphertext.Length - 1
                        ? HttpStatusCode.Created
                        : HttpStatusCode.Accepted);
            }
            else if (request.Method == HttpMethod.Get &&
                     request.RequestUri!.AbsoluteUri.Contains("/special/approot:"))
            {
                var json =
                    $$"""
                    {"id":"synthetic-remote-id","eTag":"\"synthetic-etag\"","cTag":"\"synthetic-ctag\"","size":{{ciphertext.Length}}}
                    """;
                response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }
            else if (request.Method == HttpMethod.Get &&
                     request.RequestUri!.AbsoluteUri.EndsWith("/content"))
            {
                response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(ciphertext)
                };
            }
            else if (request.Method == HttpMethod.Delete)
            {
                DeleteCalls++;
                response = new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            else
            {
                response = new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            return Task.FromResult(response);
        }
    }

    private sealed class OneDriveTestWorkspace : IDisposable
    {
        public OneDriveTestWorkspace()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "AtlasumOneDriveTests",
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
