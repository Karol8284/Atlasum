using Atlasum.Core.Analysis;
using Atlasum.Core.Export;
using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;

namespace Atlasum.Core.Tests;

public sealed class AnalysisTests
{
    [Fact]
    public void DuplicateCandidateAnalyzer_GroupsOnlySameSizeAndExtension()
    {
        var analyzer = new DuplicateCandidateAnalyzer();

        var candidates = analyzer.Analyze(
        [
            CreateFile("family/a.jpg", ".jpg", 10),
            CreateFile("travel/b.jpg", ".jpg", 10),
            CreateFile("work/c.jpg", ".jpg", 20),
            CreateFile("work/d.png", ".png", 10)
        ]);

        var candidate = Assert.Single(candidates);
        Assert.Equal(10, candidate.SizeBytes);
        Assert.Equal(10, candidate.ReclaimableBytesIfOneCopyIsKept);
        Assert.Equal(2, candidate.Files.Count);
    }

    [Fact]
    public void SnapshotDifferenceAnalyzer_DetectsAddedRemovedAndChangedFiles()
    {
        var analyzer = new SnapshotDifferenceAnalyzer();
        FileRecord[] older =
        [
            CreateFile("kept.txt", ".txt", 1),
            CreateFile("changed.txt", ".txt", 1),
            CreateFile("removed.txt", ".txt", 1)
        ];
        FileRecord[] newer =
        [
            CreateFile("kept.txt", ".txt", 1),
            CreateFile("changed.txt", ".txt", 2),
            CreateFile("added.txt", ".txt", 1)
        ];

        var difference = analyzer.Compare(older, newer);

        Assert.Equal(["added.txt"], difference.AddedPaths);
        Assert.Equal(["removed.txt"], difference.RemovedPaths);
        Assert.Equal(["changed.txt"], difference.ChangedPaths);
    }

    [Fact]
    public void FolderHealthAnalyzer_FindsTemporaryFilesAndDeepPaths()
    {
        var analyzer = new FolderHealthAnalyzer();

        var findings = analyzer.Analyze(
        [
            CreateFile(Path.Combine("one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "deep.txt"), ".txt", 1),
            CreateFile("~$notes.docx", ".docx", 1)
        ],
        deepPathThreshold: 8);

        Assert.Contains(findings, finding => finding.Kind == "DeepPath");
        Assert.Contains(findings, finding => finding.Kind == "TemporaryFile");
    }

    [Fact]
    public void ScanExportSerializer_EscapesCsvFieldsAndIncludesErrorsInJson()
    {
        var session = ScanSession.Create(
            Path.GetTempPath(),
            DateTime.UnixEpoch,
            DateTime.UnixEpoch,
            [CreateFile("family,photo\".jpg", ".jpg", 1)],
            [new ScanError("private", "UnauthorizedAccessException", "Access denied.")]);
        var serializer = new ScanExportSerializer();

        var csv = serializer.ToCsv(session);
        var json = serializer.ToJson(session);

        Assert.Contains("\"family,photo\"\".jpg\"", csv);
        Assert.Contains("UnauthorizedAccessException", json);
    }

    [Fact]
    public void DuplicateHashVerifier_ConfirmsOnlyFilesWithEqualContent()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);

        try
        {
            File.WriteAllText(Path.Combine(rootPath, "one.txt"), "same");
            File.WriteAllText(Path.Combine(rootPath, "two.txt"), "same");
            File.WriteAllText(Path.Combine(rootPath, "different.txt"), "diff");
            FileRecord[] files =
            [
                CreateFile("one.txt", ".txt", 4),
                CreateFile("two.txt", ".txt", 4),
                CreateFile("different.txt", ".txt", 4)
            ];

            var result = new DuplicateHashVerifier().Verify(rootPath, files);

            var group = Assert.Single(result.Groups);
            Assert.Equal(2, group.Files.Count);
            Assert.Empty(result.Errors);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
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