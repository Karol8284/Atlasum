namespace Atlasum.Core.Operations;

/// <summary>
/// Records one immutable lifecycle event for an operation plan.
/// </summary>
public sealed record OperationJournalEntry(
    Guid PlanId,
    DateTime OccurredAtUtc,
    string EventType,
    string Message);