using Atlasum.Application.GoogleDrive;
using Atlasum.Core.GoogleDrive;

namespace Atlasum.IntegrationTests;

public sealed class GoogleDriveWorkspaceServiceTests
{
    [Fact]
    public async Task Scan_traverses_pages_and_enforces_depth_without_downloading_content()
    {
        var provider = new FakeGoogleDriveProvider();
        provider.AddPage("root", null, [
            Folder("child", "Documents"),
            File("root-file", "root.txt", 10)
        ]);
        provider.AddPage("child", "page-2", [
            Folder("grandchild", "Nested"),
            File("child-file", "child.txt", 20)
        ]);
        provider.AddPage("child", null, [
            File("paged-file", "paged.txt", 30)
        ], requestedPageToken: "page-2");
        provider.AddPage("grandchild", null, [
            File("deep-file", "deep.txt", 40)
        ]);
        var service = new GoogleDriveWorkspaceService(
            provider,
            new FixedTimeProvider(
                new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero)));

        var result = await service.ScanAsync(
            new GoogleDriveScanRequest("root", "My Drive", MaxDepth: 1));

        Assert.Equal(3, result.Files.Count);
        Assert.Equal(2, result.FolderCount);
        Assert.Equal(60, result.TotalSizeBytes);
        Assert.DoesNotContain(result.Files, file => file.Id == "deep-file");
        Assert.Equal(provider.ListCalls, provider.ExpectedListCalls);
    }

    [Fact]
    public async Task Scan_reports_branch_failure_and_continues_other_folders()
    {
        var provider = new FakeGoogleDriveProvider();
        provider.AddPage("root", null, [
            Folder("broken", "Broken"),
            Folder("healthy", "Healthy")
        ]);
        provider.FailFolder("broken", "Access denied");
        provider.AddPage("healthy", null, [
            File("healthy-file", "healthy.txt", 1)
        ]);
        var service = new GoogleDriveWorkspaceService(provider);

        var result = await service.ScanAsync(
            new GoogleDriveScanRequest("root", "My Drive", MaxDepth: 2));

        Assert.Single(result.Files);
        Assert.Single(result.Errors);
        Assert.Equal("broken", result.Errors[0].ItemId);
        Assert.Equal("Access denied", result.Errors[0].Message);
    }

    [Fact]
    public async Task Scan_limit_stops_before_unbounded_drive_traversal()
    {
        var provider = new FakeGoogleDriveProvider();
        provider.AddPage("root", null, [
            File("one", "one.txt", 1),
            File("two", "two.txt", 1),
            File("three", "three.txt", 1)
        ]);
        var service = new GoogleDriveWorkspaceService(provider);

        var result = await service.ScanAsync(
            new GoogleDriveScanRequest("root", "My Drive", MaxDepth: 0, MaxItems: 2));

        Assert.Equal(2, result.Files.Count);
        Assert.Single(result.Errors);
        Assert.Contains("limit", result.Errors[0].Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Scan_honors_cancellation_between_drive_calls()
    {
        var provider = new FakeGoogleDriveProvider();
        provider.AddPage("root", null, [Folder("child", "Child")]);
        provider.AddPage("child", null, [File("file", "file.txt", 1)]);
        var service = new GoogleDriveWorkspaceService(provider);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => service.ScanAsync(
                new GoogleDriveScanRequest("root", "My Drive"),
                cancellationToken: cancellation.Token));
    }

    [Fact]
    public async Task Preview_delegates_explicit_file_request()
    {
        var provider = new FakeGoogleDriveProvider();
        var service = new GoogleDriveWorkspaceService(provider);

        var preview = await service.PreviewAsync("photo-id");

        Assert.Equal("image/jpeg", preview.MimeType);
        Assert.Equal(3, preview.TotalSizeBytes);
        Assert.Equal([1, 2, 3], preview.Bytes);
    }

    private static GoogleDriveItem Folder(string id, string name) =>
        new(
            id,
            name,
            "application/vnd.google-apps.folder",
            IsFolder: true,
            ParentIds: ["root"],
            SizeBytes: null,
            CreatedAtUtc: null,
            ModifiedAtUtc: null,
            WebViewLink: null);

    private static GoogleDriveItem File(string id, string name, long size) =>
        new(
            id,
            name,
            "text/plain",
            IsFolder: false,
            ParentIds: ["root"],
            SizeBytes: size,
            CreatedAtUtc: null,
            ModifiedAtUtc: DateTime.UtcNow,
            WebViewLink: $"https://drive.example/{id}");

    private sealed class FakeGoogleDriveProvider : IGoogleDriveProvider
    {
        private readonly Dictionary<(string ParentId, string? Token), GoogleDriveDirectoryPage> _pages = [];
        private readonly Dictionary<string, string> _failures = [];
        private readonly List<(string ParentId, string? Token)> _listCalls = [];

        public IReadOnlyList<(string ParentId, string? Token)> ListCalls => _listCalls;
        public IReadOnlyList<(string ParentId, string? Token)> ExpectedListCalls =>
            [("root", null), ("child", null), ("child", "page-2")];

        public GoogleDriveConnectionState GetConnectionState() =>
            new(true, true, "drive.metadata.readonly", null);

        public GoogleDriveAuthorizationRequest BeginAuthorization() =>
            new(new Uri("https://accounts.example.test/auth"), "state");

        public Task CompleteAuthorizationAsync(
            string state,
            string code,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task DisconnectAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<GoogleDrivePreviewContent> PreviewAsync(
            string fileId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(
                new GoogleDrivePreviewContent(
                    [1, 2, 3],
                    "image/jpeg",
                    3));

        public Task<GoogleDriveDirectoryPage> ListDirectoryAsync(
            string parentId,
            string? pageToken = null,
            int pageSize = 100,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_failures.TryGetValue(parentId, out var message))
            {
                throw new GoogleDriveException(message);
            }

            _listCalls.Add((parentId, pageToken));
            return Task.FromResult(_pages[(parentId, pageToken)]);
        }

        public void AddPage(
            string parentId,
            string? nextPageToken,
            IReadOnlyList<GoogleDriveItem> items,
            string? requestedPageToken = null)
        {
            _pages[(parentId, requestedPageToken)] = new GoogleDriveDirectoryPage(
                parentId,
                items,
                nextPageToken);
        }

        public void FailFolder(string parentId, string message) =>
            _failures[parentId] = message;
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
