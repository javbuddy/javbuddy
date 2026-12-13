using Javbuddy.Services.Actors;

namespace Javbuddy.Tests.Services.Actors;

public class PhotoFileNameOrderTests
{
    private static IReadOnlyList<string> Sort(params string[] names) => PhotoFileNameOrder.Sort(names, name => name);

    [Fact]
    public void Numbers_CompareAsNumbers() =>
        Assert.Equal(["1.jpg", "2.jpg", "10.jpg"], Sort("10.jpg", "2.jpg", "1.jpg"));

    [Fact]
    public void NumbersInsideAName_CompareAsNumbers() =>
        Assert.Equal(["page (2).jpg", "page (10).jpg", "set-2_9.jpg", "set-2_10.jpg"],
            Sort("set-2_10.jpg", "page (10).jpg", "set-2_9.jpg", "page (2).jpg"));

    [Fact]
    public void CaseAndExtension_AreIgnored() =>
        Assert.Equal(["a.webm", "B.gif", "c.jpg"], Sort("c.jpg", "a.webm", "B.gif"));

    [Fact]
    public void Extension_DoesNotPutASuffixedNameFirst() =>
        Assert.Equal(["img.png", "img-2.jpg"], Sort("img-2.jpg", "img.png"));

    [Theory]
    [InlineData("img001.jpg", "img1.jpg")]
    [InlineData("img1.jpg", "img001.jpg")]
    public void NamesThatCompareEqual_GetTheSameOrderEveryTime(string first, string second) =>
        Assert.Equal(["img001.jpg", "img1.jpg"], Sort(first, second));

    [Fact]
    public void ItemsWithoutAName_KeepTheirOrder() =>
        Assert.Equal([3, 1, 2], PhotoFileNameOrder.Sort([3, 1, 2], _ => ""));
}
