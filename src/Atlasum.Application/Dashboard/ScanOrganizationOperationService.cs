using Atlasum.Core.Operations;
using Atlasum.Core.Organization;
using Atlasum.Core.Persistence;

namespace Atlasum.Application.Dashboard;

/// <summary>
/// Converts one verified organization proposal into an explicit operation draft.
/// </summary>
public sealed class ScanOrganizationOperationService
{
    private readonly IScanSessionRepository _scanSessionRepository;
    private readonly WorkspaceOperationService _workspaceOperationService;

    /// <summary>
    /// Creates the organization operation use case over completed scans and the operation journal.
    /// </summary>
    public ScanOrganizationOperationService(
        IScanSessionRepository scanSessionRepository,
        WorkspaceOperationService workspaceOperationService)
    {
        _scanSessionRepository = scanSessionRepository ?? throw new ArgumentNullException(nameof(scanSessionRepository));
        _workspaceOperationService = workspaceOperationService ?? throw new ArgumentNullException(nameof(workspaceOperationService));
    }

    /// <summary>
    /// Creates a draft only when the selected proposal still belongs to the selected scan.
    /// </summary>
    public WorkspaceOperationPlan CreateDraft(
        Guid scanId,
        string sourceRelativePath,
        string destinationRelativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceRelativePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationRelativePath);

        var session = _scanSessionRepository.Get(scanId)
            ?? throw new InvalidOperationException($"Completed scan was not found: {scanId:D}");
        var recommendations = new OrganizationRulesEngine().Analyze(session.Files);
        var preview = new OrganizationPlanPreviewGenerator().Generate(session.Files, recommendations);
        var proposal = preview.Items.FirstOrDefault(item =>
            string.Equals(item.SourceRelativePath, sourceRelativePath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(item.DestinationRelativePath, destinationRelativePath, StringComparison.OrdinalIgnoreCase));

        if (proposal is null)
        {
            throw new InvalidOperationException("The selected organization proposal is no longer part of the scan preview.");
        }

        return _workspaceOperationService.CreateMovePlan(
            session.RootPath,
            proposal.SourceRelativePath,
            proposal.DestinationRelativePath,
            $"Organization recommendation: {proposal.Reason}");
    }

    /// <summary>
    /// Revalidates a draft without modifying the workspace.
    /// </summary>
    public OperationPlanValidationResult ValidateDraft(Guid planId)
    {
        return _workspaceOperationService.Validate(planId);
    }

    /// <summary>
    /// Approves one validated organization operation for explicit execution.
    /// </summary>
    public WorkspaceOperationPlan ApproveDraft(Guid planId)
    {
        return _workspaceOperationService.Approve(planId);
    }

    /// <summary>
    /// Executes one approved organization operation.
    /// </summary>
    public WorkspaceOperationPlan ExecuteDraft(Guid planId)
    {
        return _workspaceOperationService.Execute(planId);
    }

    /// <summary>
    /// Reverses one completed organization operation when its result is unchanged.
    /// </summary>
    public WorkspaceOperationPlan UndoCompletedOperation(Guid planId)
    {
        return _workspaceOperationService.Undo(planId);
    }

    /// <summary>
    /// Returns the immutable lifecycle journal for one organization operation.
    /// </summary>
    public IReadOnlyList<OperationJournalEntry> GetJournal(Guid planId)
    {
        return _workspaceOperationService.GetJournal(planId);
    }

    /// <summary>
    /// Returns the current persisted state of a draft.
    /// </summary>
    public WorkspaceOperationPlan? GetPlan(Guid planId)
    {
        return _workspaceOperationService.GetPlan(planId);
    }
}