namespace Atlasum.Core.Operations;

/// <summary>
/// Coordinates safe operation planning, approval, execution and reversible undo actions.
/// </summary>
public sealed class WorkspaceOperationService
{
    private readonly IOperationPlanRepository _repository;
    private readonly IWorkspaceFileSystem _fileSystem;
    private readonly WorkspaceOperationPlanner _planner;
    private readonly OperationPlanValidator _validator;

    /// <summary>
    /// Creates the service over one operation journal and one constrained file system adapter.
    /// </summary>
    public WorkspaceOperationService(
        IOperationPlanRepository repository,
        IWorkspaceFileSystem fileSystem)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _planner = new WorkspaceOperationPlanner(fileSystem);
        _validator = new OperationPlanValidator(fileSystem);
    }

    /// <summary>
    /// Creates and persists a draft directory plan.
    /// </summary>
    public WorkspaceOperationPlan CreateDirectoryPlan(string scopeRootPath, string destinationPath, string? reason = null)
    {
        return SaveDraft(_planner.CreateDirectory(scopeRootPath, destinationPath, reason));
    }

    /// <summary>
    /// Creates and persists a draft move plan.
    /// </summary>
    public WorkspaceOperationPlan CreateMovePlan(string scopeRootPath, string sourcePath, string destinationPath, string? reason = null)
    {
        return SaveDraft(_planner.CreateMove(scopeRootPath, sourcePath, destinationPath, reason));
    }

    /// <summary>
    /// Creates and persists a draft copy plan.
    /// </summary>
    public WorkspaceOperationPlan CreateCopyPlan(string scopeRootPath, string sourcePath, string destinationPath, string? reason = null)
    {
        return SaveDraft(_planner.CreateCopy(scopeRootPath, sourcePath, destinationPath, reason));
    }

    /// <summary>
    /// Creates and persists a draft rename plan.
    /// </summary>
    public WorkspaceOperationPlan CreateRenamePlan(string scopeRootPath, string sourcePath, string newName, string? reason = null)
    {
        return SaveDraft(_planner.CreateRename(scopeRootPath, sourcePath, newName, reason));
    }

    /// <summary>
    /// Creates and persists a draft recycle-bin plan.
    /// </summary>
    public WorkspaceOperationPlan CreateDeleteToRecycleBinPlan(string scopeRootPath, string sourcePath, string? reason = null)
    {
        return SaveDraft(_planner.CreateDeleteToRecycleBin(scopeRootPath, sourcePath, reason));
    }

    /// <summary>
    /// Returns one persisted plan without modifying its lifecycle.
    /// </summary>
    public WorkspaceOperationPlan? GetPlan(Guid planId)
    {
        return _repository.Get(planId);
    }

    /// <summary>
    /// Lists recent persisted plans without modifying their lifecycle.
    /// </summary>
    public IReadOnlyList<WorkspaceOperationPlan> ListRecentPlans(int take)
    {
        return _repository.ListRecent(take);
    }

    /// <summary>
    /// Returns the audit journal for one persisted plan.
    /// </summary>
    public IReadOnlyList<OperationJournalEntry> GetJournal(Guid planId)
    {
        return _repository.GetJournal(planId);
    }

    /// <summary>
    /// Revalidates a draft and records whether it is ready for approval.
    /// </summary>
    public OperationPlanValidationResult Validate(Guid planId)
    {
        var plan = GetRequiredPlan(planId);
        EnsureCanValidate(plan);

        var validation = _validator.Validate(plan);
        var updatedPlan = plan with
        {
            Status = validation.IsValid ? OperationPlanStatus.Validated : OperationPlanStatus.Draft
        };
        _repository.Save(updatedPlan);
        AddJournal(
            planId,
            validation.IsValid ? "Validated" : "ValidationFailed",
            validation.IsValid ? "The plan passed safety validation." : string.Join(" ", validation.Errors));

        return validation;
    }

    /// <summary>
    /// Approves a currently valid plan for one later explicit execution.
    /// </summary>
    public WorkspaceOperationPlan Approve(Guid planId)
    {
        var plan = GetRequiredPlan(planId);
        EnsureCanValidate(plan);

        var validation = _validator.Validate(plan);
        if (!validation.IsValid)
        {
            _repository.Save(plan with { Status = OperationPlanStatus.Draft });
            AddJournal(planId, "ApprovalRejected", string.Join(" ", validation.Errors));
            throw new InvalidOperationException("The plan cannot be approved because safety validation failed.");
        }

        var approvedPlan = plan with { Status = OperationPlanStatus.Approved };
        _repository.Save(approvedPlan);
        AddJournal(planId, "Approved", "The plan was explicitly approved for execution.");
        return approvedPlan;
    }

    /// <summary>
    /// Executes one previously approved plan after a final safety validation.
    /// </summary>
    public WorkspaceOperationPlan Execute(Guid planId)
    {
        var plan = GetRequiredPlan(planId);

        if (plan.Status != OperationPlanStatus.Approved)
        {
            throw new InvalidOperationException("Only an approved plan can be executed.");
        }

        var validation = _validator.Validate(plan);
        if (!validation.IsValid)
        {
            var invalidatedPlan = plan with { Status = OperationPlanStatus.Draft };
            _repository.Save(invalidatedPlan);
            AddJournal(planId, "ExecutionBlocked", string.Join(" ", validation.Errors));
            throw new InvalidOperationException("The plan changed or is no longer safe to execute.");
        }

        var runningPlan = plan with { Status = OperationPlanStatus.Running };
        _repository.Save(runningPlan);
        AddJournal(planId, "Started", "Physical execution started.");

        try
        {
            ExecutePlan(runningPlan);
            var completedPlan = runningPlan with { Status = OperationPlanStatus.Completed };
            _repository.Save(completedPlan);
            AddJournal(planId, "Completed", "Physical execution completed successfully.");
            return completedPlan;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var failedPlan = runningPlan with { Status = OperationPlanStatus.Failed };
            _repository.Save(failedPlan);
            AddJournal(planId, "Failed", exception.Message);
            throw new InvalidOperationException("The physical operation failed. See the operation journal for details.", exception);
        }
    }

    /// <summary>
    /// Reverses a completed operation only when its result has not subsequently changed.
    /// </summary>
    public WorkspaceOperationPlan Undo(Guid planId)
    {
        var plan = GetRequiredPlan(planId);

        if (plan.Status != OperationPlanStatus.Completed)
        {
            throw new InvalidOperationException("Only a completed plan can be undone.");
        }

        try
        {
            UndoPlan(plan);
            var rolledBackPlan = plan with { Status = OperationPlanStatus.RolledBack };
            _repository.Save(rolledBackPlan);
            AddJournal(planId, "RolledBack", "The completed operation was safely reversed.");
            return rolledBackPlan;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AddJournal(planId, "UndoBlocked", exception.Message);
            throw new InvalidOperationException("The operation cannot be safely undone. See the operation journal for details.", exception);
        }
    }

    private WorkspaceOperationPlan SaveDraft(WorkspaceOperationPlan plan)
    {
        _repository.Save(plan);
        AddJournal(plan.Id, "DraftCreated", "The plan was created and awaits validation.");
        return plan;
    }

    private void ExecutePlan(WorkspaceOperationPlan plan)
    {
        switch (plan.Type)
        {
            case WorkspaceOperationType.CreateDirectory:
                _fileSystem.CreateDirectory(plan.DestinationPath!);
                break;
            case WorkspaceOperationType.Move:
            case WorkspaceOperationType.Rename:
                _fileSystem.Move(plan.SourcePath!, plan.DestinationPath!);
                break;
            case WorkspaceOperationType.Copy:
                _fileSystem.Copy(plan.SourcePath!, plan.DestinationPath!);
                break;
            case WorkspaceOperationType.DeleteToRecycleBin:
                _fileSystem.MoveToRecycleBin(plan.SourcePath!);
                break;
            default:
                throw new InvalidOperationException($"Unsupported operation type: {plan.Type}.");
        }
    }

    private void UndoPlan(WorkspaceOperationPlan plan)
    {
        switch (plan.Type)
        {
            case WorkspaceOperationType.Move:
            case WorkspaceOperationType.Rename:
                EnsureMovedItemCanBeUndone(plan);
                _fileSystem.Move(plan.DestinationPath!, plan.SourcePath!);
                break;
            case WorkspaceOperationType.Copy:
                EnsureCopiedItemCanBeUndone(plan);
                _fileSystem.MoveToRecycleBin(plan.DestinationPath!);
                break;
            case WorkspaceOperationType.CreateDirectory:
                EnsureCreatedDirectoryCanBeUndone(plan);
                _fileSystem.DeleteEmptyDirectory(plan.DestinationPath!);
                break;
            case WorkspaceOperationType.DeleteToRecycleBin:
                throw new InvalidOperationException("Recycle-bin operations must be restored manually from the operating system recycle bin.");
            default:
                throw new InvalidOperationException($"Unsupported operation type: {plan.Type}.");
        }
    }

    private void EnsureMovedItemCanBeUndone(WorkspaceOperationPlan plan)
    {
        EnsureResultMatchesExpectedSource(plan);

        if (_fileSystem.GetPathState(plan.SourcePath!).Exists)
        {
            throw new InvalidOperationException("The original source path is occupied, so the move cannot be undone safely.");
        }
    }

    private void EnsureCopiedItemCanBeUndone(WorkspaceOperationPlan plan)
    {
        EnsureResultMatchesExpectedSource(plan);
    }

    private void EnsureCreatedDirectoryCanBeUndone(WorkspaceOperationPlan plan)
    {
        var destinationState = _fileSystem.GetPathState(plan.DestinationPath!);
        if (!destinationState.Exists || !destinationState.IsDirectory)
        {
            throw new InvalidOperationException("The created directory no longer exists.");
        }
    }

    private void EnsureResultMatchesExpectedSource(WorkspaceOperationPlan plan)
    {
        if (plan.ExpectedSourceState is null)
        {
            throw new InvalidOperationException("The plan has no expected source state.");
        }

        var destinationState = _fileSystem.GetPathState(plan.DestinationPath!);
        if (!plan.ExpectedSourceState.Matches(destinationState))
        {
            throw new InvalidOperationException("The operation result changed after execution.");
        }
    }

    private WorkspaceOperationPlan GetRequiredPlan(Guid planId)
    {
        return _repository.Get(planId)
            ?? throw new KeyNotFoundException($"Operation plan was not found: {planId:D}");
    }

    private static void EnsureCanValidate(WorkspaceOperationPlan plan)
    {
        if (plan.Status is not (OperationPlanStatus.Draft or OperationPlanStatus.Validated or OperationPlanStatus.Approved))
        {
            throw new InvalidOperationException($"A plan with status {plan.Status} cannot be validated or approved.");
        }
    }

    private void AddJournal(Guid planId, string eventType, string message)
    {
        _repository.AddJournalEntry(new OperationJournalEntry(planId, DateTime.UtcNow, eventType, message));
    }
}