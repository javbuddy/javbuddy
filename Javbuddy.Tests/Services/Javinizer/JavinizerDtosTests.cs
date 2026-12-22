using System.Text.Json;
using Javbuddy.Services.Javinizer;

namespace Javbuddy.Tests.Services.Javinizer;

public class JavinizerDtosTests
{
    // javinizer-go reads a present false as "override the configuration with false", and null as not set.
    [Fact]
    public void ReviewApplyOverrides_SendOnlyWhatIsSet()
    {
        var json = JsonSerializer.SerializeToElement(new ReviewApplyOverridesDto { SkipNfo = false });

        Assert.Equal(["skip_nfo"], json.EnumerateObject().Where(p => p.Value.ValueKind != JsonValueKind.Null).Select(p => p.Name));
    }
}
