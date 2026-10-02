namespace Atlasum.Core.Analysis;

/// <summary>
/// Provides the auditable metadata shared by findings and future user decisions.
/// </summary>
public abstract record AnalysisRecommendation
{
    protected AnalysisRecommendation(
        string kind,
        string ruleOwner,
        string source,
        string relativePath,
        string? objectId,
        string explanation,
        decimal confidence,
        string analyzerVersion,
        AnalysisRecommendationStatus status,
        string? suggestedCategoryPath)
    {
        Kind = kind;
        RuleOwner = ruleOwner;
        Source = source;
        RelativePath = relativePath;
        ObjectId = objectId;
        Explanation = explanation;
        Confidence = confidence;
        AnalyzerVersion = analyzerVersion;
        Status = status;
        SuggestedCategoryPath = suggestedCategoryPath;
    }

    public string Kind { get; }

    public string RuleOwner { get; }

    public string Source { get; }

    public string RelativePath { get; }

    public string? ObjectId { get; }

    public string Explanation { get; }

    public decimal Confidence { get; }

    public string AnalyzerVersion { get; }

    public AnalysisRecommendationStatus Status { get; init; }

    public string? SuggestedCategoryPath { get; }
}

/// <summary>
/// Describes the lifecycle state reserved for a user decision over an analysis result.
/// </summary>
public enum AnalysisRecommendationStatus
{
    New,
    Accepted,
    Rejected,
    Deferred
}