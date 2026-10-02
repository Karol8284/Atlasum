using Atlasum.Core.Operations;

namespace Atlasum.Core.Tests;

public sealed class OperationPlanValidatorTests
{
    [Fact]
    public void Validate_ReturnsValid_WhenSourceAndDestinationMeetSafetyInvariants()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", "workspace");
        var sourcePath = Path.Combine(rootPath, "incoming", "photo.jpg");
        var destinationDirectoryPath = Path.Combine(rootPath, "family");
        var destinationPath = Path.Combine(destinationDirectoryPath, "photo.jpg");
        var stateReader = new FakeWorkspaceStateReader
        {
            [rootPath] = DirectoryState(),
            [Path.Combine(rootPath, "incoming")] = DirectoryState(),
            [destinationDirectoryPath] = DirectoryState(),
            [sourcePath] = FileState(128)
        };
        var planner = new WorkspaceOperationPlanner(stateReader);
        var validator = new OperationPlanValidator(stateReader);

        var plan = planner.CreateMove(rootPath, sourcePath, destinationPath, "Organize family photos.");
        var validation = validator.Validate(plan);

        Assert.True(validation.IsValid);
        Assert.Empty(validation.Errors);
    }

    [Fact]
    public void Validate_ReturnsError_WhenSourceChangesAfterDraftCreation()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", "workspace");
        var sourcePath = Path.Combine(rootPath, "incoming", "photo.jpg");
        var destinationDirectoryPath = Path.Combine(rootPath, "family");
        var destinationPath = Path.Combine(destinationDirectoryPath, "photo.jpg");
        var stateReader = new FakeWorkspaceStateReader
        {
            [rootPath] = DirectoryState(),
            [Path.Combine(rootPath, "incoming")] = DirectoryState(),
            [destinationDirectoryPath] = DirectoryState(),
            [sourcePath] = FileState(128)
        };
        var planner = new WorkspaceOperationPlanner(stateReader);
        var validator = new OperationPlanValidator(stateReader);
        var plan = planner.CreateMove(rootPath, sourcePath, destinationPath);
        stateReader[sourcePath] = FileState(256);

        var validation = validator.Validate(plan);

        Assert.False(validation.IsValid);
        Assert.Contains(validation.Errors, error => error.Contains("changed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CreateMove_Throws_WhenDestinationEscapesWorkspaceRoot()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", "workspace");
        var sourcePath = Path.Combine(rootPath, "photo.jpg");
        var externalPath = Path.Combine(Path.GetTempPath(), "outside", "photo.jpg");
        var stateReader = new FakeWorkspaceStateReader
        {
            [rootPath] = DirectoryState(),
            [sourcePath] = FileState(128)
        };
        var planner = new WorkspaceOperationPlanner(stateReader);

        Assert.Throws<ArgumentException>(() => planner.CreateMove(rootPath, sourcePath, externalPath));
    }

    private static PathState DirectoryState()
    {
        return new PathState(true, true, null, DateTime.UnixEpoch, FileAttributes.Directory);
    }

    private static PathState FileState(long sizeBytes)
    {
        return new PathState(true, false, sizeBytes, DateTime.UnixEpoch, FileAttributes.Normal);
    }

    private sealed class FakeWorkspaceStateReader : Dictionary<string, PathState>, IWorkspaceStateReader
    {
        public FakeWorkspaceStateReader()
            : base(StringComparer.OrdinalIgnoreCase)
        {
        }

        public PathState GetPathState(string path)
        {
            return TryGetValue(path, out var state) ? state : PathState.Missing;
        }
    }
}