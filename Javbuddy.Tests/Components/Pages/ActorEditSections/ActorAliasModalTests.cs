using Bunit;
using Javbuddy.Components.Pages.ActorEditSections;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages.ActorEditSections;

public class ActorAliasModalTests : BunitContext
{
    public ActorAliasModalTests() => JSInterop.AllowModalShell();

    [Fact]
    public void Modal_WhenShowFalse_RendersNothing()
    {
        var actorService = Substitute.For<IActorService>();
        Services.AddSingleton(actorService);

        var actor = new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" };
        var cut = Render<ActorAliasModal>(p => p
            .Add(x => x.Show, false)
            .Add(x => x.Actor, actor));

        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
    }

    [Fact]
    public void Modal_WhenShowTrue_RendersActorAliases_WithRemoveButtons()
    {
        var actorService = Substitute.For<IActorService>();
        Services.AddSingleton(actorService);

        var actor = new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" };
        actor.Aliases.Add(new ActorAlias { Id = 10, Name = "Alias One" });
        actor.Aliases.Add(new ActorAlias { Id = 20, Name = "Alias Two" });

        var cut = Render<ActorAliasModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.Actor, actor));

        Assert.Contains("Manage Aliases — Mikami Yua", cut.Find(".modal-shell-title").TextContent);
        Assert.Contains("Removing the alias later doesn't undo this.", cut.Find(".alias-notice").TextContent);

        var rows = cut.FindAll(".alias-row");
        Assert.Equal(2, rows.Count);

        foreach (var row in rows)
        {
            Assert.NotNull(row.QuerySelector(".alias-remove-btn"));
        }
    }

    [Fact]
    public async Task Modal_AddingNewAlias_CallsActorServiceAddAliasAsync_AndTriggersOnAliasesChanged()
    {
        var actorService = Substitute.For<IActorService>();
        var actor = new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" };

        actorService.AddAliasAsync(1, "New Alternate Name", Arg.Any<CancellationToken>())
            .Returns(ActorOperationResult.Ok(actor));
        Services.AddSingleton(actorService);

        var changedInvoked = false;
        var cut = Render<ActorAliasModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.Actor, actor)
            .Add(x => x.OnAliasesChanged, () => changedInvoked = true));

        var input = cut.Find("#new-alias-input");
        input.Change("New Alternate Name");

        var form = cut.Find("form");
        await cut.InvokeAsync(() => form.Submit());

        await actorService.Received(1).AddAliasAsync(1, "New Alternate Name", Arg.Any<CancellationToken>());
        Assert.True(changedInvoked);
        Assert.Contains("Added alias \"New Alternate Name\"", cut.Find(".alert-success").TextContent);
    }

    [Fact]
    public async Task Modal_AddingNewAlias_WhenFails_DisplaysErrorMessage()
    {
        var actorService = Substitute.For<IActorService>();
        var actor = new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" };

        actorService.AddAliasAsync(1, "Conflicting Name", Arg.Any<CancellationToken>())
            .Returns(ActorOperationResult.Fail("Alias \"Conflicting Name\" is already assigned to another actor."));
        Services.AddSingleton(actorService);

        var changedInvoked = false;
        var cut = Render<ActorAliasModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.Actor, actor)
            .Add(x => x.OnAliasesChanged, () => changedInvoked = true));

        var input = cut.Find("#new-alias-input");
        input.Change("Conflicting Name");

        var form = cut.Find("form");
        await cut.InvokeAsync(() => form.Submit());

        Assert.False(changedInvoked);
        Assert.Contains("already assigned to another actor", cut.Find(".alert-danger").TextContent);
    }

    [Fact]
    public async Task Modal_RemovingAlias_CallsActorServiceRemoveAliasAsync_AndTriggersOnAliasesChanged()
    {
        var actorService = Substitute.For<IActorService>();
        var actor = new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" };
        actor.Aliases.Add(new ActorAlias { Id = 42, Name = "Test Alias" });

        actorService.RemoveAliasAsync(1, 42, Arg.Any<CancellationToken>())
            .Returns(ActorOperationResult.Ok(actor));
        Services.AddSingleton(actorService);

        var changedInvoked = false;
        var cut = Render<ActorAliasModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.Actor, actor)
            .Add(x => x.OnAliasesChanged, () => changedInvoked = true));

        var removeBtn = cut.Find(".alias-remove-btn");
        await cut.InvokeAsync(() => removeBtn.Click());

        await actorService.Received(1).RemoveAliasAsync(1, 42, Arg.Any<CancellationToken>());
        Assert.True(changedInvoked);
        Assert.Contains("Alias removed.", cut.Find(".alert-success").TextContent);
    }

    [Fact]
    public async Task Modal_CloseActions_TriggerOnClose()
    {
        var actorService = Substitute.For<IActorService>();
        Services.AddSingleton(actorService);

        var actor = new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" };
        var closeCount = 0;
        var cut = Render<ActorAliasModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.Actor, actor)
            .Add(x => x.OnClose, () => closeCount++));

        // Header close button
        var closeBtn = cut.Find(".modal-shell-close-btn");
        await cut.InvokeAsync(() => closeBtn.Click());
        Assert.Equal(1, closeCount);

        // Escape key
        await cut.PressEscapeInModalAsync();
        Assert.Equal(2, closeCount);
    }

    private IRenderedComponent<ActorAliasModal> RenderWithAlias(IActorService actorService, Action? onAliasesChanged = null)
    {
        Services.AddSingleton(actorService);
        var actor = new Actor { Id = 1, FirstName = "Yua", LastName = "Mikami" };
        actor.Aliases.Add(new ActorAlias { Id = 42, Name = "Test Alias" });
        return Render<ActorAliasModal>(p => p
            .Add(x => x.Show, true)
            .Add(x => x.Actor, actor)
            .Add(x => x.OnAliasesChanged, () => onAliasesChanged?.Invoke()));
    }

    [Fact]
    public async Task AddingThatThrows_ShowsTheError_AndKeepsTheFormUsable()
    {
        var actorService = Substitute.For<IActorService>();
        actorService.AddAliasAsync(1, "New Name", Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        var cut = RenderWithAlias(actorService);
        cut.Find("#new-alias-input").Change("New Name");

        await cut.Find("form").SubmitAsync();

        Assert.Equal("Could not add the alias: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.Equal("New Name", cut.Find("#new-alias-input").GetAttribute("value"));
        Assert.False(cut.Find("button[type=submit]").HasAttribute("disabled"));
    }

    [Fact]
    public async Task RemovingThatThrows_ShowsTheError_AndKeepsTheListUsable()
    {
        var actorService = Substitute.For<IActorService>();
        actorService.RemoveAliasAsync(1, 42, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        var cut = RenderWithAlias(actorService);

        await cut.Find(".alias-remove-btn").ClickAsync();

        Assert.Equal("Could not remove the alias: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.False(cut.Find(".alias-remove-btn").HasAttribute("disabled"));
    }

    [Fact]
    public async Task HostThatFailsToReload_ShowsThatError_AndStillSaysTheAliasWasRemoved()
    {
        var actorService = Substitute.For<IActorService>();
        actorService.RemoveAliasAsync(1, 42, Arg.Any<CancellationToken>()).Returns(ActorOperationResult.Ok(new Actor { Id = 1 }));
        var cut = RenderWithAlias(actorService, () => throw new InvalidOperationException("database is locked"));

        await cut.Find(".alias-remove-btn").ClickAsync();

        Assert.Equal("Could not reload the aliases: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.Contains("Alias removed.", cut.Find(".alert-success").TextContent);
    }
}
