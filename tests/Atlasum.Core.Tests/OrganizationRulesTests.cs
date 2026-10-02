using Atlasum.Core.Inventory;
using Atlasum.Core.Organization;

namespace Atlasum.Core.Tests;

public sealed class OrganizationRulesTests
{
    [Fact]
    public void Analyze_SuggestsTechnicalCategoriesAndTemporaryFileReview()
    {
        FileRecord[] files =
        [
            CreateFile("family/photo.jpg", ".jpg"),
            CreateFile("project/source.cs", ".cs"),
            CreateFile("~$working.docx", ".docx")
        ];

        var recommendations = new OrganizationRulesEngine().Analyze(files);

        Assert.Contains(recommendations, recommendation => recommendation.SuggestedCategoryPath == "Media/Images");
        Assert.Contains(recommendations, recommendation => recommendation.SuggestedCategoryPath == "Projects/Source");
        Assert.Contains(recommendations, recommendation => recommendation.Kind == "ReviewTemporaryFile");
    }

    [Fact]
    public void CreateDatePrefixedPreview_DoesNotClaimModificationTimeIsAnEventDate()
    {
        var file = CreateFile("photo.jpg", ".jpg") with { LastWriteTimeUtc = new DateTime(2026, 9, 30, 10, 0, 0, DateTimeKind.Utc) };

        var preview = new NamingPolicy().CreateDatePrefixedPreview(file);

        Assert.Equal("2026-09-30_photo.jpg", preview.SuggestedFileName);
        Assert.True(preview.IsValid);
        Assert.Contains("not a confirmed event date", preview.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Generate_ExcludesDestinationCollisionsFromOrganizationPlanPreview()
    {
        FileRecord[] files =
        [
            CreateFile("inbox/one/photo.jpg", ".jpg"),
            CreateFile("inbox/two/photo.jpg", ".jpg"),
            CreateFile("inbox/readme.txt", ".txt")
        ];
        var recommendations = new OrganizationRulesEngine().Analyze(files);

        var preview = new OrganizationPlanPreviewGenerator().Generate(files, recommendations);

        var move = Assert.Single(preview.Items);
        Assert.Equal(Path.Combine("Documents", "readme.txt"), move.DestinationRelativePath);
        Assert.Equal(2, preview.SkippedItems.Count);
        Assert.All(preview.SkippedItems, item => Assert.Contains("also targets", item.Reason, StringComparison.OrdinalIgnoreCase));
    }

    private static FileRecord CreateFile(string relativePath, string extension)
    {
        return new FileRecord(
            relativePath,
            Path.GetFileName(relativePath),
            extension,
            1,
            DateTime.UnixEpoch,
            DateTime.UnixEpoch,
            DateTime.UnixEpoch,
            FileAttributes.Normal);
    }
}