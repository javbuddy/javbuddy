using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Shared;

public class JavinizerDestinationAccessWarningTests : BunitContext
{
    private static readonly DestinationAccessPath Vr = new(DestinationAccessPathKind.Destination, "vr", "/library2/vr");
    private static readonly DestinationAccessPath Downloads = new(DestinationAccessPathKind.DownloadFolder, "/qb/javbuddy", "/downloads/javbuddy");

    private IJavinizerDestinationAccessService Register(params DestinationAccessReport[] reports)
    {
        var service = Substitute.For<IJavinizerDestinationAccessService>();
        service.CheckAsync(Arg.Any<CancellationToken>()).Returns(reports[0], reports[1..]);
        Services.AddSingleton(service);
        return service;
    }

    [Fact]
    public void NoIssues_RendersNothing()
    {
        Register(DestinationAccessReport.None);

        var cut = Render<JavinizerDestinationAccessWarning>();

        Assert.Empty(cut.FindAll(".alert"));
    }

    [Fact]
    public void NotAllowed_NamesPath_AndAddButtonAllowsItThenRechecks()
    {
        var service = Register(new DestinationAccessReport([new DestinationAccessIssue(Vr, DestinationAccessProblem.NotAllowed)], null), DestinationAccessReport.None);
        service.AllowDirectoryAsync("/library2/vr", Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());

        var cut = Render<JavinizerDestinationAccessWarning>();
        Assert.Contains("/library2/vr", cut.Find(".alert-warning").TextContent);

        cut.Find(".alert-warning button").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".alert")));
        service.Received(1).AllowDirectoryAsync("/library2/vr", Arg.Any<CancellationToken>());
    }

    [Fact]
    public void AllowFails_ShowsError()
    {
        var service = Register(new DestinationAccessReport([new DestinationAccessIssue(Vr, DestinationAccessProblem.NotAllowed)], null));
        service.AllowDirectoryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("javinizer-go returned 403: forbidden"));

        var cut = Render<JavinizerDestinationAccessWarning>();
        cut.Find(".alert-warning button").Click();

        cut.WaitForAssertion(() => Assert.Contains("403: forbidden", cut.Find(".alert-danger").TextContent));
    }

    [Fact]
    public void DownloadFolder_NamesMappingAndScanConsequence()
    {
        Register(new DestinationAccessReport([new DestinationAccessIssue(Downloads, DestinationAccessProblem.NotAllowed)], null));

        var text = Render<JavinizerDestinationAccessWarning>().Find(".alert-warning").TextContent;

        Assert.Contains("Download folder /downloads/javbuddy", text);
        Assert.Contains("/qb/javbuddy", text);
        Assert.Contains("scanning downloads there", text);
    }

    [Fact]
    public void Denied_HasNoAddButton()
    {
        Register(new DestinationAccessReport([new DestinationAccessIssue(Vr, DestinationAccessProblem.Denied)], null));

        var cut = Render<JavinizerDestinationAccessWarning>();

        Assert.Contains("denied", cut.Find(".alert-warning").TextContent);
        Assert.Empty(cut.FindAll(".alert-warning button"));
    }

    [Fact]
    public void CheckError_ShownOnlyWhenRequested()
    {
        Register(new DestinationAccessReport([], "boom"), new DestinationAccessReport([], "boom"));

        Assert.Empty(Render<JavinizerDestinationAccessWarning>().FindAll(".alert"));
        Assert.Equal("Couldn't check javinizer-go's allowed directories: boom", Render<JavinizerDestinationAccessWarning>(p => p.Add(x => x.ShowCheckError, true)).Find(".alert").TextContent);
    }

    [Fact]
    public async Task AllowThatThrows_ShowsTheError_AndLeavesTheButtonUsable()
    {
        var service = Register(new DestinationAccessReport([new DestinationAccessIssue(Vr, DestinationAccessProblem.NotAllowed)], null));
        service.AllowDirectoryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("connection reset"));
        var cut = Render<JavinizerDestinationAccessWarning>();

        await cut.Find(".alert-warning button").ClickAsync();

        Assert.Equal("Couldn't update javinizer-go: connection reset", cut.Find(".alert-danger").TextContent);
        Assert.False(cut.Find(".alert-warning button").HasAttribute("disabled"));
    }

    [Fact]
    public void CheckThatThrows_ShowsTheError_OnlyWhereAFailedCheckIsShown()
    {
        var service = Substitute.For<IJavinizerDestinationAccessService>();
        service.CheckAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        Services.AddSingleton(service);

        Assert.Empty(Render<JavinizerDestinationAccessWarning>().FindAll(".alert"));
        Assert.Equal("Couldn't check javinizer-go's allowed directories: database is locked", Render<JavinizerDestinationAccessWarning>(p => p.Add(x => x.ShowCheckError, true)).Find(".alert").TextContent);
    }

    [Fact]
    public async Task CheckThatFailsAfterAllowing_ShowsThatError_NotThatTheUpdateFailed()
    {
        var service = Register(new DestinationAccessReport([new DestinationAccessIssue(Vr, DestinationAccessProblem.NotAllowed)], null));
        service.AllowDirectoryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        var cut = Render<JavinizerDestinationAccessWarning>();
        service.CheckAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("connection reset"));

        await cut.Find(".alert-warning button").ClickAsync();

        Assert.Equal("The folder was added, but javinizer-go's allowed directories could not be checked again: connection reset", cut.Find(".alert-danger").TextContent);
        Assert.False(cut.Find(".alert-warning button").HasAttribute("disabled"));
    }
}
