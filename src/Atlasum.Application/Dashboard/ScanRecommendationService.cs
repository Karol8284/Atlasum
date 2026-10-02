using Atlasum.Core.Analysis;
using Atlasum.Core.Organization;
using Atlasum.Core.Persistence;

namespace Atlasum.Application.Dashboard;

/// <summary>
/// Combines existing read-only analyzers into one bounded, auditable recommendation report.
/// </summary>
public sealed class ScanRecommendationService
{
    private const int DefaultRecommendationLimit = 50;

    private readonly IScanSessionRepository _scanSessionRepository;

    /// <summary>
    /// Creates the recommendation report use case over completed scan sessions.
    /// </summary>
    public ScanRecommendationService(IScanSessionRepository scanSessionRepository)
    {
        _scanSessionRepository = scanSessionRepository ?? throw new ArgumentNullException(nameof(scanSessionRepository));
    }

    /// <summary>
    /// Returns bounded recommendations with rule provenance and no executable operation.
    /// </summary>
    public ScanRecommendationReport GetReport(Guid scanId, int recommendationLimit = DefaultRecommendationLimit)
    {
        if (recommendationLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(recommendationLimit), "The number of recommendations must be greater than zero.");
        }

        var session = _scanSessionRepository.Get(scanId)
            ?? throw new InvalidOperationException($"Completed scan was not found: {scanId:D}");

        var organizationRecommendations = new OrganizationRulesEngine()
            .Analyze(session.Files)
            .Cast<AnalysisRecommendation>()
            .ToArray();
        var folderHealthFindings = new FolderHealthAnalyzer().Analyze(session.Files);
        var recommendations = organizationRecommendations
            .Concat(folderHealthFindings)
            .ToArray();

        var orderedRecommendations = recommendations
            .OrderByDescending(recommendation => recommendation.Confidence)
            .ThenBy(recommendation => recommendation.RuleOwner, StringComparer.OrdinalIgnoreCase)
            .ThenBy(recommendation => recommendation.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(recommendation => recommendation.Kind, StringComparer.OrdinalIgnoreCase)
            .Take(recommendationLimit)
            .ToArray();

        return new ScanRecommendationReport(
            session.Id,
            orderedRecommendations,
            recommendations.Length > recommendationLimit);
    }
}

/// <summary>
/// Contains bounded recommendations for one completed scan session.
/// </summary>
public sealed record ScanRecommendationReport(
    Guid ScanId,
    IReadOnlyList<AnalysisRecommendation> Recommendations,
    bool HasMoreRecommendations);