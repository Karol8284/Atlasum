namespace Atlasum.Core.Organization;

/// <summary>
/// Contains non-executable move proposals and explicitly skipped recommendations.
/// </summary>
public sealed record OrganizationPlanPreview(
    IReadOnlyList<OrganizationPlanPreviewItem> Items,
    IReadOnlyList<OrganizationPlanPreviewSkip> SkippedItems);

/// <summary>
/// Describes one proposed move using paths relative to the scanned workspace.
/// </summary>
public sealed record OrganizationPlanPreviewItem(
    string SourceRelativePath,
    string DestinationRelativePath,
    decimal Confidence,
    string Reason);

/// <summary>
/// Explains why a recommendation was deliberately omitted from the generated preview.
/// </summary>
public sealed record OrganizationPlanPreviewSkip(string RelativePath, string Reason);