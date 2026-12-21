using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Jellyfin;
using Microsoft.Extensions.Configuration;

namespace Javbuddy.Tests.Services.Infrastructure;

public class EnvFieldSetTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    private static readonly EnvFieldSet<FlareSolverrSettings> Fields = ChallengeSolverEnvConfig.Fields;

    [Fact]
    public void EachSetVariable_LocksOnlyItsOwnField()
    {
        var config = Config(("ChallengeSolver:MaxTimeoutMs", "90000"));

        Assert.True(Fields.IsSet(config, nameof(FlareSolverrSettings.MaxTimeoutMs)));
        Assert.False(Fields.IsSet(config, nameof(FlareSolverrSettings.BaseUrl)));
        Assert.True(Fields.AnySet(config));
        Assert.False(Fields.AllSet(config));
        Assert.Equal(["ChallengeSolver__MaxTimeoutMs"], Fields.SetVariableNames(config));
    }

    [Fact]
    public void Merge_TakesEachUnsetFieldFromTheSavedRow_AndDoesNotChangeIt()
    {
        var stored = new FlareSolverrSettings { BaseUrl = "http://db:8191", MaxTimeoutMs = 30000 };

        var merged = Fields.Merge(Config(("ChallengeSolver:MaxTimeoutMs", "90000")), stored);

        Assert.Equal(("http://db:8191", 90000), (merged.BaseUrl, merged.MaxTimeoutMs));
        Assert.NotSame(stored, merged);
        Assert.Equal(30000, stored.MaxTimeoutMs);
    }

    [Fact]
    public void Merge_WithNoSavedRow_UsesTheDefaults()
    {
        var merged = Fields.Merge(Config(("ChallengeSolver:BaseUrl", "http://env:8191")), stored: null);

        Assert.Equal(("http://env:8191", FlareSolverrSettings.DefaultMaxTimeoutMs), (merged.BaseUrl, merged.MaxTimeoutMs));
    }

    [Fact]
    public void AMalformedNumber_DoesNotLockOrOverride()
    {
        var config = Config(("ChallengeSolver:MaxTimeoutMs", "fast"));

        Assert.False(Fields.IsSet(config, nameof(FlareSolverrSettings.MaxTimeoutMs)));
        Assert.Equal(30000, Fields.Merge(config, new FlareSolverrSettings { MaxTimeoutMs = 30000 }).MaxTimeoutMs);
    }

    [Fact]
    public void ForSave_KeepsTheSavedValueOfEachLockedField()
    {
        var config = Config(("ChallengeSolver:BaseUrl", "http://env:8191"));
        var stored = new FlareSolverrSettings { BaseUrl = "http://db:8191", MaxTimeoutMs = 30000 };
        var form = Fields.Merge(config, stored);
        form.MaxTimeoutMs = 45000;

        var toSave = Fields.ForSave(config, form, stored);

        Assert.Equal(("http://db:8191", 45000), (toSave.BaseUrl, toSave.MaxTimeoutMs));
    }

    [Fact]
    public void ForSave_WithNoSavedRow_WritesTheDefaultForALockedField()
    {
        var config = Config(("Jellyfin:ApiKey", "env-secret"), ("Jellyfin:Enabled", "false"));
        var form = JellyfinEnvConfig.Fields.Merge(config, null);
        form.BaseUrl = "http://jellyfin:8096";

        var toSave = JellyfinEnvConfig.Fields.ForSave(config, form, null);

        Assert.Equal(("http://jellyfin:8096", null, true), (toSave.BaseUrl, toSave.ApiKey, toSave.Enabled));
    }

    [Fact]
    public void TheDeprecatedName_IsReadWhenTheNewOneIsUnset_AndReported()
    {
        var old = Config(("FlareSolverr:BaseUrl", "http://old:8191"), ("FlareSolverr:MaxTimeoutMs", "70000"));

        var merged = Fields.Merge(old, null);

        Assert.Equal(("http://old:8191", 70000), (merged.BaseUrl, merged.MaxTimeoutMs));
        Assert.Equal(["FlareSolverr__BaseUrl", "FlareSolverr__MaxTimeoutMs"], Fields.SetVariableNames(old));
        Assert.Equal(
            [("FlareSolverr:BaseUrl", "ChallengeSolver:BaseUrl"), ("FlareSolverr:MaxTimeoutMs", "ChallengeSolver:MaxTimeoutMs")],
            Fields.DeprecatedKeysInUse(old));
    }

    [Fact]
    public void TheNewName_WinsOverTheDeprecatedOne()
    {
        var both = Config(("FlareSolverr:BaseUrl", "http://old:8191"), ("ChallengeSolver:BaseUrl", "http://new:8191"));

        Assert.Equal("http://new:8191", Fields.Merge(both, null).BaseUrl);
        Assert.Equal(["ChallengeSolver__BaseUrl"], Fields.SetVariableNames(both));
        Assert.Single(Fields.DeprecatedKeysInUse(both));
    }
}
