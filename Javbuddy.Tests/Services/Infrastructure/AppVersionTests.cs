using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Tests.Services.Infrastructure;

public class AppVersionTests
{
    [Theory]
    [InlineData("0.21.0+4bfab2f0c1d2e3f4a5b6c7d8e9f0a1b2c3d4e5f6", "0.21.0 (4bfab2f)")]
    [InlineData("1.0.0-rc.1+4bfab2f0c1d2", "1.0.0-rc.1 (4bfab2f)")]
    [InlineData("0.21.0+abc", "0.21.0 (abc)")]
    [InlineData("0.21.0+", "0.21.0")]
    [InlineData("0.21.0", "0.21.0")]
    public void Format_ShowsTheShortCommitWhenThereIsOne(string informationalVersion, string expected)
    {
        Assert.Equal(expected, AppVersion.Format(informationalVersion));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Format_FallsBackToTheAssemblyVersion(string? informationalVersion)
    {
        Assert.Equal(AppUserAgent.ProductVersion, AppVersion.Format(informationalVersion));
    }
}
