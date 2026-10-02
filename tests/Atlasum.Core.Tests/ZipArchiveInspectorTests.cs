using System.IO.Compression;
using Atlasum.Core.Archives;

namespace Atlasum.Core.Tests;

public sealed class ZipArchiveInspectorTests
{
    [Fact]
    public void Inspect_ReportsNestedArchivesAndSuspiciousPathsWithoutExtraction()
    {
        using var stream = CreateArchive(
            ("documents/readme.txt", "hello"),
            ("../outside.txt", "unsafe"),
            ("backup/photos.zip", "nested"));

        var result = new ZipArchiveInspector().Inspect(stream);

        Assert.Equal(ArchiveInspectionStatus.Completed, result.Status);
        Assert.Equal(3, result.EntryCount);
        Assert.Contains(result.Entries, entry => entry.HasSuspiciousPath);
        Assert.Contains(result.Entries, entry => entry.IsNestedArchive);
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public void Inspect_StopsWhenEntryLimitIsExceeded()
    {
        using var stream = CreateArchive(("one.txt", "1"), ("two.txt", "2"));

        var result = new ZipArchiveInspector().Inspect(stream, maximumEntries: 1);

        Assert.Equal(ArchiveInspectionStatus.EntryLimitExceeded, result.Status);
    }

    private static MemoryStream CreateArchive(params (string Path, string Content)[] files)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                var entry = archive.CreateEntry(path);
                using var writer = new StreamWriter(entry.Open());
                writer.Write(content);
            }
        }

        stream.Position = 0;
        return stream;
    }
}