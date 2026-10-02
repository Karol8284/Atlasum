using Atlasum.Core.Organization;
using Atlasum.Core.Persistence;

namespace Atlasum.Application.Dashboard;

/// <summary>
/// Builds a non-executable organization preview from one completed scan session.
/// </summary>
public sealed class ScanOrganizationPreviewService
{
    private readonly IScanSessionRepository _scanSessionRepository;

    /// <summary>
    /// Creates the organization preview use case over completed scan sessions.
    /// </summary>
    public ScanOrganizationPreviewService(IScanSessionRepository scanSessionRepository)
    {
        _scanSessionRepository = scanSessionRepository ?? throw new ArgumentNullException(nameof(scanSessionRepository));
    }

    /// <summary>
    /// Generates relative-path proposals without creating or approving an operation plan.
    /// </summary>
    public ScanOrganizationPreviewReport GetPreview(Guid scanId)
    {
        var session = _scanSessionRepository.Get(scanId)
            ?? throw new InvalidOperationException($"Completed scan was not found: {scanId:D}");
        var recommendations = new OrganizationRulesEngine().Analyze(session.Files);
        var preview = new OrganizationPlanPreviewGenerator().Generate(session.Files, recommendations);

        return new ScanOrganizationPreviewReport(session.Id, preview);
    }
}

/// <summary>
/// Associates a non-executable organization preview with its source scan.
/// </summary>
public sealed record ScanOrganizationPreviewReport(
    Guid ScanId,
    OrganizationPlanPreview Preview);