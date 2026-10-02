using Atlasum.Application.Dashboard;
using Atlasum.Core.Inventory;
using Atlasum.Core.Operations;
using Atlasum.Core.Persistence;
using Atlasum.Infrastructure.FileSystem;

namespace Atlasum.IntegrationTests;

public sealed class ScanOrganizationOperationServiceTests
{
    [Fact]
    public void CreateDraft_UsesSelectedScanAndDoesNotModifyWorkspace()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        var sourcePath = Path.Combine(rootPath, "inbox", "photo.jpg");
        var destinationDirectoryPath = Path.Combine(rootPath, "Media", "Images");
        Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
        Directory.CreateDirectory(destinationDirectoryPath);
        File.WriteAllText(sourcePath, "photo");

        try
        {
            var scanId = Guid.NewGuid();
            var session = new ScanSession(
                scanId,
                rootPath,
                DateTime.UnixEpoch,
                DateTime.UnixEpoch.AddMinutes(1),
                [new FileRecord("inbox/photo.jpg", "photo.jpg", ".jpg", 5, DateTime.UnixEpoch, DateTime.UnixEpoch, DateTime.UnixEpoch, FileAttributes.Normal)],
                []);
            var repository = new InMemoryOperationPlanRepository();
            var workspaceOperationService = new WorkspaceOperationService(repository, new LocalWorkspaceFileSystem());
            var service = new ScanOrganizationOperationService(
                new StubScanSessionRepository(session),
                workspaceOperationService);

            var draft = service.CreateDraft(
                scanId,
                Path.Combine("inbox", "photo.jpg"),
                Path.Combine("Media", "Images", "photo.jpg"));
            var validation = service.ValidateDraft(draft.Id);

            Assert.Equal(OperationPlanStatus.Draft, draft.Status);
            Assert.True(validation.IsValid);
            Assert.Equal(OperationPlanStatus.Validated, service.GetPlan(draft.Id)!.Status);
            Assert.True(File.Exists(sourcePath));
            Assert.False(File.Exists(Path.Combine(destinationDirectoryPath, "photo.jpg")));
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public void Lifecycle_ApprovesExecutesAndUndoesSelectedProposal()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        var sourcePath = Path.Combine(rootPath, "inbox", "photo.jpg");
        var destinationDirectoryPath = Path.Combine(rootPath, "Media", "Images");
        var destinationPath = Path.Combine(destinationDirectoryPath, "photo.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
        Directory.CreateDirectory(destinationDirectoryPath);
        File.WriteAllText(sourcePath, "photo");

        try
        {
            var scanId = Guid.NewGuid();
            var session = new ScanSession(
                scanId,
                rootPath,
                DateTime.UnixEpoch,
                DateTime.UnixEpoch.AddMinutes(1),
                [new FileRecord("inbox/photo.jpg", "photo.jpg", ".jpg", 5, DateTime.UnixEpoch, DateTime.UnixEpoch, DateTime.UnixEpoch, FileAttributes.Normal)],
                []);
            var repository = new InMemoryOperationPlanRepository();
            var service = new ScanOrganizationOperationService(
                new StubScanSessionRepository(session),
                new WorkspaceOperationService(repository, new LocalWorkspaceFileSystem()));

            var draft = service.CreateDraft(scanId, Path.Combine("inbox", "photo.jpg"), Path.Combine("Media", "Images", "photo.jpg"));
            var validation = service.ValidateDraft(draft.Id);
            var approved = service.ApproveDraft(draft.Id);
            var completed = service.ExecuteDraft(draft.Id);

            Assert.True(validation.IsValid);
            Assert.Equal(OperationPlanStatus.Approved, approved.Status);
            Assert.Equal(OperationPlanStatus.Completed, completed.Status);
            Assert.False(File.Exists(sourcePath));
            Assert.True(File.Exists(destinationPath));

            var rolledBack = service.UndoCompletedOperation(draft.Id);

            Assert.Equal(OperationPlanStatus.RolledBack, rolledBack.Status);
            Assert.True(File.Exists(sourcePath));
            Assert.False(File.Exists(destinationPath));
            Assert.Contains(service.GetJournal(draft.Id), entry => entry.EventType == "Approved");
            Assert.Contains(service.GetJournal(draft.Id), entry => entry.EventType == "Completed");
            Assert.Contains(service.GetJournal(draft.Id), entry => entry.EventType == "RolledBack");
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public void ExecuteDraft_BlocksWhenSourceChangesAfterApproval()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        var sourcePath = Path.Combine(rootPath, "inbox", "photo.jpg");
        var destinationDirectoryPath = Path.Combine(rootPath, "Media", "Images");
        var destinationPath = Path.Combine(destinationDirectoryPath, "photo.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
        Directory.CreateDirectory(destinationDirectoryPath);
        File.WriteAllText(sourcePath, "photo");

        try
        {
            var scanId = Guid.NewGuid();
            var session = new ScanSession(
                scanId,
                rootPath,
                DateTime.UnixEpoch,
                DateTime.UnixEpoch.AddMinutes(1),
                [new FileRecord("inbox/photo.jpg", "photo.jpg", ".jpg", 5, DateTime.UnixEpoch, DateTime.UnixEpoch, DateTime.UnixEpoch, FileAttributes.Normal)],
                []);
            var repository = new InMemoryOperationPlanRepository();
            var service = new ScanOrganizationOperationService(
                new StubScanSessionRepository(session),
                new WorkspaceOperationService(repository, new LocalWorkspaceFileSystem()));

            var draft = service.CreateDraft(scanId, Path.Combine("inbox", "photo.jpg"), Path.Combine("Media", "Images", "photo.jpg"));
            service.ValidateDraft(draft.Id);
            service.ApproveDraft(draft.Id);
            File.WriteAllText(sourcePath, "changed-photo");

            Assert.Throws<InvalidOperationException>(() => service.ExecuteDraft(draft.Id));
            Assert.Equal(OperationPlanStatus.Draft, service.GetPlan(draft.Id)!.Status);
            Assert.True(File.Exists(sourcePath));
            Assert.False(File.Exists(destinationPath));
            Assert.Contains(service.GetJournal(draft.Id), entry => entry.EventType == "ExecutionBlocked");
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    private sealed class StubScanSessionRepository(ScanSession session) : IScanSessionRepository
    {
        public void Save(ScanSession scanSession) => throw new NotSupportedException();
        public ScanSession? Get(Guid scanId) => session.Id == scanId ? session : null;
        public ScanSession? GetLatest() => throw new NotSupportedException();
        public IReadOnlyList<ScanSessionSummary> ListRecent(int take) => throw new NotSupportedException();
    }

    private sealed class InMemoryOperationPlanRepository : IOperationPlanRepository
    {
        private readonly Dictionary<Guid, WorkspaceOperationPlan> _plans = [];
        private readonly List<OperationJournalEntry> _journal = [];

        public void Save(WorkspaceOperationPlan plan) => _plans[plan.Id] = plan;

        public WorkspaceOperationPlan? Get(Guid planId) => _plans.GetValueOrDefault(planId);

        public IReadOnlyList<WorkspaceOperationPlan> ListRecent(int take) =>
            _plans.Values.OrderByDescending(plan => plan.CreatedAtUtc).Take(take).ToArray();

        public void AddJournalEntry(OperationJournalEntry entry) => _journal.Add(entry);

        public IReadOnlyList<OperationJournalEntry> GetJournal(Guid planId) =>
            _journal.Where(entry => entry.PlanId == planId).ToArray();
    }
}