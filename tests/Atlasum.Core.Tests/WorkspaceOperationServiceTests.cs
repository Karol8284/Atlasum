using Atlasum.Core.Operations;

namespace Atlasum.Core.Tests;

public sealed class WorkspaceOperationServiceTests
{
    [Fact]
    public void MovePlan_ValidateApproveExecuteAndUndo_ChangesOnlyAfterApproval()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", "workspace");
        var incomingDirectoryPath = Path.Combine(rootPath, "incoming");
        var familyDirectoryPath = Path.Combine(rootPath, "family");
        var sourcePath = Path.Combine(incomingDirectoryPath, "photo.jpg");
        var destinationPath = Path.Combine(familyDirectoryPath, "photo.jpg");
        var fileSystem = new FakeWorkspaceFileSystem
        {
            [rootPath] = DirectoryState(),
            [incomingDirectoryPath] = DirectoryState(),
            [familyDirectoryPath] = DirectoryState(),
            [sourcePath] = FileState(42)
        };
        var repository = new InMemoryOperationPlanRepository();
        var service = new WorkspaceOperationService(repository, fileSystem);

        var draft = service.CreateMovePlan(rootPath, sourcePath, destinationPath, "Organize family photo.");

        Assert.True(fileSystem.GetPathState(sourcePath).Exists);
        Assert.False(fileSystem.GetPathState(destinationPath).Exists);

        var validation = service.Validate(draft.Id);
        var approved = service.Approve(draft.Id);
        var completed = service.Execute(draft.Id);

        Assert.True(validation.IsValid);
        Assert.Equal(OperationPlanStatus.Approved, approved.Status);
        Assert.Equal(OperationPlanStatus.Completed, completed.Status);
        Assert.False(fileSystem.GetPathState(sourcePath).Exists);
        Assert.True(fileSystem.GetPathState(destinationPath).Exists);

        var rolledBack = service.Undo(draft.Id);

        Assert.Equal(OperationPlanStatus.RolledBack, rolledBack.Status);
        Assert.True(fileSystem.GetPathState(sourcePath).Exists);
        Assert.False(fileSystem.GetPathState(destinationPath).Exists);
        Assert.Contains(repository.GetJournal(draft.Id), entry => entry.EventType == "Approved");
        Assert.Contains(repository.GetJournal(draft.Id), entry => entry.EventType == "RolledBack");
    }

    [Fact]
    public void Execute_RejectsDraftThatWasNotApproved()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", "workspace");
        var sourcePath = Path.Combine(rootPath, "source.txt");
        var destinationPath = Path.Combine(rootPath, "destination.txt");
        var fileSystem = new FakeWorkspaceFileSystem
        {
            [rootPath] = DirectoryState(),
            [sourcePath] = FileState(1)
        };
        var service = new WorkspaceOperationService(new InMemoryOperationPlanRepository(), fileSystem);
        var draft = service.CreateMovePlan(rootPath, sourcePath, destinationPath);

        Assert.Throws<InvalidOperationException>(() => service.Execute(draft.Id));
        Assert.True(fileSystem.GetPathState(sourcePath).Exists);
    }

    [Fact]
    public void Execute_BlocksWhenSourceStateChangesAfterApproval()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        var sourcePath = Path.Combine(rootPath, "source.txt");
        var destinationPath = Path.Combine(rootPath, "destination.txt");
        var fileSystem = new FakeWorkspaceFileSystem
        {
            [rootPath] = DirectoryState(),
            [sourcePath] = FileState(1)
        };
        var repository = new InMemoryOperationPlanRepository();
        var service = new WorkspaceOperationService(repository, fileSystem);
        var draft = service.CreateMovePlan(rootPath, sourcePath, destinationPath);

        service.Validate(draft.Id);
        service.Approve(draft.Id);
        fileSystem[sourcePath] = FileState(2);

        Assert.Throws<InvalidOperationException>(() => service.Execute(draft.Id));
        Assert.Equal(OperationPlanStatus.Draft, service.GetPlan(draft.Id)!.Status);
        Assert.True(fileSystem.GetPathState(sourcePath).Exists);
        Assert.False(fileSystem.GetPathState(destinationPath).Exists);
        Assert.Contains(repository.GetJournal(draft.Id), entry => entry.EventType == "ExecutionBlocked");
    }

    [Fact]
    public void Undo_BlocksWhenExecutedDestinationChanges()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        var sourcePath = Path.Combine(rootPath, "source.txt");
        var destinationPath = Path.Combine(rootPath, "destination.txt");
        var fileSystem = new FakeWorkspaceFileSystem
        {
            [rootPath] = DirectoryState(),
            [sourcePath] = FileState(42)
        };
        var repository = new InMemoryOperationPlanRepository();
        var service = new WorkspaceOperationService(repository, fileSystem);
        var draft = service.CreateMovePlan(rootPath, sourcePath, destinationPath);

        service.Validate(draft.Id);
        service.Approve(draft.Id);
        service.Execute(draft.Id);
        fileSystem[destinationPath] = FileState(99);

        Assert.Throws<InvalidOperationException>(() => service.Undo(draft.Id));
        Assert.Equal(OperationPlanStatus.Completed, service.GetPlan(draft.Id)!.Status);
        Assert.False(fileSystem.GetPathState(sourcePath).Exists);
        Assert.True(fileSystem.GetPathState(destinationPath).Exists);
        Assert.Contains(repository.GetJournal(draft.Id), entry => entry.EventType == "UndoBlocked");
    }

    private static PathState DirectoryState()
    {
        return new PathState(true, true, null, DateTime.UnixEpoch, FileAttributes.Directory);
    }

    private static PathState FileState(long sizeBytes)
    {
        return new PathState(true, false, sizeBytes, DateTime.UnixEpoch, FileAttributes.Normal);
    }

    private sealed class FakeWorkspaceFileSystem : Dictionary<string, PathState>, IWorkspaceFileSystem
    {
        public FakeWorkspaceFileSystem()
            : base(StringComparer.OrdinalIgnoreCase)
        {
        }

        public PathState GetPathState(string path)
        {
            return TryGetValue(path, out var state) ? state : PathState.Missing;
        }

        public void CreateDirectory(string path)
        {
            Add(path, DirectoryState());
        }

        public void Move(string sourcePath, string destinationPath)
        {
            var sourceState = GetPathState(sourcePath);
            Remove(sourcePath);
            Add(destinationPath, sourceState);
        }

        public void Copy(string sourcePath, string destinationPath)
        {
            Add(destinationPath, GetPathState(sourcePath));
        }

        public void MoveToRecycleBin(string path)
        {
            Remove(path);
        }

        public void DeleteEmptyDirectory(string path)
        {
            Remove(path);
        }
    }

    private sealed class InMemoryOperationPlanRepository : IOperationPlanRepository
    {
        private readonly Dictionary<Guid, WorkspaceOperationPlan> _plans = [];
        private readonly List<OperationJournalEntry> _journal = [];

        public void Save(WorkspaceOperationPlan plan)
        {
            _plans[plan.Id] = plan;
        }

        public WorkspaceOperationPlan? Get(Guid planId)
        {
            return _plans.GetValueOrDefault(planId);
        }

        public IReadOnlyList<WorkspaceOperationPlan> ListRecent(int take)
        {
            return _plans.Values.OrderByDescending(plan => plan.CreatedAtUtc).Take(take).ToArray();
        }

        public void AddJournalEntry(OperationJournalEntry entry)
        {
            _journal.Add(entry);
        }

        public IReadOnlyList<OperationJournalEntry> GetJournal(Guid planId)
        {
            return _journal.Where(entry => entry.PlanId == planId).ToArray();
        }
    }
}