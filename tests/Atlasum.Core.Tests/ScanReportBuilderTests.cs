using Atlasum.Core.Inventory;
using Atlasum.Core.Reporting;

namespace Atlasum.Core.Tests;

public sealed class ScanReportBuilderTests
{
    [Fact]
    public void Build_AggregatesFilesExtensionsAndFolders()
    {
        var builder = new ScanReportBuilder(@"C:\Data");

        builder.Add(new FileDiscovered(CreateFile(Path.Combine("photos", "friends.jpg"), ".jpg", 100)));
        builder.Add(new FileDiscovered(CreateFile(Path.Combine("photos", "family.jpg"), ".jpg", 300)));
        builder.Add(new FileDiscovered(CreateFile("notes.txt", ".txt", 50)));

        var report = builder.Build();

        Assert.Equal(3, report.FileCount);
        Assert.Equal(450, report.TotalSizeBytes);
        Assert.Equal(2, report.Extensions.Single(summary => summary.Extension == ".jpg").FileCount);
        Assert.Equal(400, report.Extensions.Single(summary => summary.Extension == ".jpg").TotalSizeBytes);
        Assert.Equal(3, report.LargestFolders.Single(summary => summary.RelativePath == ".").FileCount);
        Assert.Equal(400, report.LargestFolders.Single(summary => summary.RelativePath == "photos").TotalSizeBytes);
        Assert.Equal(Path.Combine("photos", "family.jpg"), report.LargestFiles[0].RelativePath);
    }

    [Fact]
    public void Build_PreservesScanErrors()
    {
        var builder = new ScanReportBuilder(@"C:\Data");

        builder.Add(new ScanFailed(new ScanError(@"C:\Data\private", "UnauthorizedAccessException", "Access denied.")));

        var report = builder.Build();

        var error = Assert.Single(report.Errors);
        Assert.Equal(@"C:\Data\private", error.Path);
        Assert.Equal("UnauthorizedAccessException", error.ErrorType);
    }

    private static FileRecord CreateFile(string relativePath, string extension, long sizeBytes)
    {
        return new FileRecord(
            relativePath,
            Path.GetFileName(relativePath),
            extension,
            sizeBytes,
            DateTime.UnixEpoch,
            DateTime.UnixEpoch,
            DateTime.UnixEpoch,
            FileAttributes.Normal);
    }
}