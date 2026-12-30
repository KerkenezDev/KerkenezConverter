using System.IO;
using Kerkenez.Converter.Core.Batch;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class OutputPathResolverTests : IDisposable
{
    private readonly string _root;

    public OutputPathResolverTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "kconv-out-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void AppendsCollisionCounters_AndPreservesDoubleExtensions()
    {
        var existing = Path.Combine(_root, "report.txt");
        File.WriteAllText(existing, "x");
        var resolver = new OutputPathResolver();

        var first = resolver.ReservePath(existing, overwrite: false);
        var second = resolver.ReservePath(existing, overwrite: false);
        Assert.Equal(Path.Combine(_root, "report (1).txt"), first);
        Assert.Equal(Path.Combine(_root, "report (2).txt"), second);

        var b64 = Path.Combine(_root, "data.bin.b64.txt");
        File.WriteAllText(b64, "x");
        Assert.Equal(Path.Combine(_root, "data.bin (1).b64.txt"), resolver.ReservePath(b64, overwrite: false));
    }

    [Fact]
    public void OverwriteAllowsExistingDiskFile_ButNotDuplicateInSameBatch()
    {
        var existing = Path.Combine(_root, "out.zip");
        File.WriteAllText(existing, "old");
        var resolver = new OutputPathResolver();

        var first = resolver.ReservePath(existing, overwrite: true);
        var second = resolver.ReservePath(existing, overwrite: true);

        Assert.Equal(existing, first);
        Assert.Equal(Path.Combine(_root, "out (1).zip"), second);
    }

    [Fact]
    public void ConcurrentReservations_AreThreadSafeAndUnique()
    {
        var desired = Path.Combine(_root, "item.txt");
        var resolver = new OutputPathResolver();
        var results = new string[50];

        Parallel.For(0, 50, i =>
        {
            results[i] = resolver.ReservePath(desired, overwrite: false);
        });

        Assert.Equal(50, results.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }
}
