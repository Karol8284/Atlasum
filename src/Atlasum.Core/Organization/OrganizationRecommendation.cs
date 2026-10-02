using Atlasum.Core.Analysis;

namespace Atlasum.Core.Organization;

/// <summary>
/// Explains a non-destructive suggestion derived from observable file metadata.
/// </summary>
public sealed record OrganizationRecommendation : AnalysisRecommendation
{
    public OrganizationRecommendation(
        string kind,
        string relativePath,
        string suggestedCategoryPath,
        decimal confidence,
        string reason)
        : base(
            kind,
            "OrganizationRulesEngine",
            "CompletedScan",
            relativePath,
            null,
            reason,
            confidence,
            "organization-rules-v1",
            AnalysisRecommendationStatus.New,
            suggestedCategoryPath)
    {
        Reason = reason;
    }

    public string Reason { get; }
}