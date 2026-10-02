namespace Atlasum.Core.Operations;

/// <summary>
/// Persists plans separately from the file system changes they may eventually cause.
/// </summary>
public interface IOperationPlanRepository
{
    /// <summary>
    /// Creates or updates one operation plan.
    /// </summary>
    void Save(WorkspaceOperationPlan plan);

    /// <summary>
    /// Returns a plan by its identifier, or <see langword="null"/> when it does not exist.
    /// </summary>
    WorkspaceOperationPlan? Get(Guid planId);

    /// <summary>
    /// Lists recent plans without loading their journal entries.
    /// </summary>
    IReadOnlyList<WorkspaceOperationPlan> ListRecent(int take);

    /// <summary>
    /// Appends an immutable event to a plan's audit journal.
    /// </summary>
    void AddJournalEntry(OperationJournalEntry entry);

    /// <summary>
    /// Reads the audit journal in chronological order.
    /// </summary>
    IReadOnlyList<OperationJournalEntry> GetJournal(Guid planId);
}