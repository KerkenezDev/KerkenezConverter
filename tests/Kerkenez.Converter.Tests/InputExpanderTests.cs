using System.IO;
using Kerkenez.Converter.Core.Batch;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class InputExpanderTests : IDisposable
{
    private readonly string _root;

    public InputExpanderTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "kconv-expand-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(Path.Combine(_root, "sub"));

        File.WriteAllText(Path.Combine(_root, "page10.txt"), "10");
        File.WriteAllText(Path.Combine(_root, "page2.txt"), "2");
        File.WriteAllText(Path.Combine(_root, "image.png"), "png");
        File.WriteAllText(Path.Combine(_root, "sub", "page3.txt"), "3");
        File.WriteAllText(Path.Combine(_root, "sub", "page12.txt"), "12");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void ExpandsDirectory_RespectsRecursiveAndExtensionFilter()
    {
        var nonRecursive = InputExpander.Expand([_root], recursive: false, allowedExtensions: [".txt"]);
        Assert.Equal(2, nonRecursive.Files.Count);
        Assert.Equal("page2.txt", Path.GetFileName(nonRecursive.Files[0]));
        Assert.Equal("page10.txt", Path.GetFileName(nonRecursive.Files[1]));
        Assert.Empty(nonRecursive.MissingInputs);

        var recursive = InputExpander.Expand([_root], recursive: true, allowedExtensions: ["txt"]);
        Assert.Equal(4, recursive.Files.Count);
        // Full-path natural sort keeps each folder grouped and sorts naturally within each folder.
        Assert.Equal("page2.txt", Path.GetFileName(recursive.Files[0]));
        Assert.Equal("page10.txt", Path.GetFileName(recursive.Files[1]));
        Assert.Equal(Path.Combine("sub", "page3.txt"), Path.GetRelativePath(_root, recursive.Files[2]));
        Assert.Equal(Path.Combine("sub", "page12.txt"), Path.GetRelativePath(_root, recursive.Files[3]));
    }

    [Fact]
    public void SupportsWildcards_DeduplicatesAndReportsMissing()
    {
        var duplicateFile = Path.Combine(_root, "page2.txt");
        var missingPath = Path.Combine(_root, "does-not-exist.txt");

        var result = InputExpander.Expand(
            [Path.Combine(_root, "*.txt"), duplicateFile, missingPath],
            recursive: false);

        Assert.Equal(2, result.Files.Count);
        Assert.Single(result.MissingInputs);
        Assert.Equal(missingPath, result.MissingInputs[0]);
    }
}
