using System.Net;
using System.Security.Cryptography;
using System.Text;
using Atlasum.Infrastructure.S3;
using Atlasum.Vault;

namespace Atlasum.IntegrationTests;

public sealed class S3EncryptedBlobStoreTests
{
    [Fact]
    public async Task Put_verify_commit_range_and_replay_are_synthetic()
    {
        using var workspace = new S3TestWorkspace();
        var ciphertext = "s3-ciphertext-synthetic"u8.ToArray();
        var package = CreatePackage(ciphertext);
        var handler = new FakeS3Handler(ciphertext);
        using var http = new HttpClient(handler);
        var store = new S3EncryptedBlobStore(
            http,
            new Uri("https://synthetic.s3.invalid/atlasum-bucket"),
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
            3,
            5);
        using var memory = new MemoryStream();
        await range.CopyToAsync(memory);
        Assert.Equal(ciphertext.AsSpan(3, 5).ToArray(), memory.ToArray());
    }

    [Fact]
    public async Task Delete_pending_removes_pending_object_and_manifest()
    {
        using var workspace = new S3TestWorkspace();
        var ciphertext = "delete-s3-ciphertext"u8.ToArray();
        var package = CreatePackage(ciphertext);
        var handler = new FakeS3Handler(ciphertext);
        using var http = new HttpClient(handler);
        var store = new S3EncryptedBlobStore(
            http,
            new Uri("https://synthetic.s3.invalid/atlasum-bucket"),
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
        using var workspace = new S3TestWorkspace();
        var first = "s3-first"u8.ToArray();
        var second = "s3-second"u8.ToArray();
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
        var handler = new FakeS3Handler(first);
        using var http = new HttpClient(handler);
        var store = new S3EncryptedBlobStore(
            http,
            new Uri("https://synthetic.s3.invalid/atlasum-bucket"),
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

    private sealed class FakeS3Handler(byte[] ciphertext) : HttpMessageHandler
    {
        public int DeleteCalls { get; private set; }
        private bool _deleted;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            HttpResponseMessage response;
            if (request.Method == HttpMethod.Post &&
                request.RequestUri!.Query.Contains("uploads"))
            {
                response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """<InitiateMultipartUploadResult><UploadId>synthetic-upload-id</UploadId></InitiateMultipartUploadResult>""",
                        Encoding.UTF8,
                        "application/xml")
                };
            }
            else if (request.Method == HttpMethod.Post &&
                     request.RequestUri!.Query.Contains("uploadId"))
            {
                response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "<CompleteMultipartUploadResult><ETag>\"synthetic-etag\"</ETag></CompleteMultipartUploadResult>",
                        Encoding.UTF8,
                        "application/xml")
                };
            }
            else if (request.Method == HttpMethod.Put &&
                     request.RequestUri!.Query.Contains("uploadId"))
            {
                response = new HttpResponseMessage(HttpStatusCode.OK);
            }
            else if (request.Method == HttpMethod.Put &&
                     request.RequestUri!.Query.Contains("partNumber"))
            {
                response = new HttpResponseMessage(HttpStatusCode.OK);
                response.Headers.ETag =
                    new System.Net.Http.Headers.EntityTagHeaderValue("\"synthetic-etag\"");
            }
            else if (request.Method == HttpMethod.Put &&
                     request.Headers.Contains("x-amz-copy-source"))
            {
                response = new HttpResponseMessage(HttpStatusCode.OK);
            }
            else if (request.Method == HttpMethod.Head)
            {
                if (_deleted)
                {
                    response = new HttpResponseMessage(HttpStatusCode.NotFound);
                }
                else
                {
                    response = new HttpResponseMessage(HttpStatusCode.OK);
                    response.Content = new ByteArrayContent([]);
                    response.Content.Headers.ContentLength = ciphertext.Length;
                    response.Headers.Add(
                        "x-amz-meta-sha256",
                        Convert.ToHexStringLower(SHA256.HashData(ciphertext)));
                }
            }
            else if (request.Method == HttpMethod.Delete)
            {
                DeleteCalls++;
                _deleted = true;
                response = new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            else if (request.Method == HttpMethod.Get)
            {
                response = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent(ciphertext.AsSpan(3, 5).ToArray())
                };
            }
            else
            {
                response = new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            return Task.FromResult(response);
        }
    }

    private sealed class S3TestWorkspace : IDisposable
    {
        public S3TestWorkspace()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "AtlasumS3Tests",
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
