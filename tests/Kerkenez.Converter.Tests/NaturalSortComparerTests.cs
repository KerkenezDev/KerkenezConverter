using Kerkenez.Converter.Core.Batch;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class NaturalSortComparerTests
{
    [Fact]
    public void SortsNumericRunsNumerically()
    {
        string[] input = ["page10.png", "page2.png", "page1.png", "page20.png", "page3.png"];
        var sorted = input.OrderBy(x => x, NaturalSortComparer.OrdinalIgnoreCase).ToArray();

        Assert.Equal(["page1.png", "page2.png", "page3.png", "page10.png", "page20.png"], sorted);
    }

    [Fact]
    public void HandlesVeryLargeDigitRunsWithoutOverflow()
    {
        var smaller = "img_99999999999999999999999999999999999999999999999998.png";
        var larger = "img_99999999999999999999999999999999999999999999999999.png";
        var evenLarger = "img_100000000000000000000000000000000000000000000000000.png";

        Assert.True(NaturalSortComparer.OrdinalIgnoreCase.Compare(smaller, larger) < 0);
        Assert.True(NaturalSortComparer.OrdinalIgnoreCase.Compare(larger, evenLarger) < 0);
        Assert.True(NaturalSortComparer.OrdinalIgnoreCase.Compare(smaller, evenLarger) < 0);
    }

    [Fact]
    public void LeadingZerosAndCaseInsensitiveOrdering_AreTotalAndConsistent()
    {
        string[] input = ["Item01.txt", "item1.txt", "ITEM001.txt", "item2.txt"];
        var sorted = input.OrderBy(x => x, NaturalSortComparer.OrdinalIgnoreCase).ToArray();

        Assert.Equal("item1.txt", sorted[0]);
        Assert.Equal("Item01.txt", sorted[1]);
        Assert.Equal("ITEM001.txt", sorted[2]);
        Assert.Equal("item2.txt", sorted[3]);

        Assert.Equal(0, NaturalSortComparer.OrdinalIgnoreCase.Compare("abc", "abc"));
        Assert.True(NaturalSortComparer.OrdinalIgnoreCase.Compare(null, "a") < 0);
        Assert.True(NaturalSortComparer.OrdinalIgnoreCase.Compare("a", null) > 0);
    }
}
