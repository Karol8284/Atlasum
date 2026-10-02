namespace Atlasum.Core.Operations;

/// <summary>
/// Contains all detected reasons why a plan cannot be safely approved or executed.
/// </summary>
public sealed record OperationPlanValidationResult(IReadOnlyList<string> Errors)
{
    /// <summary>
    /// Gets whether every operation safety invariant holds.
    /// </summary>
    public bool IsValid => Errors.Count == 0;
}