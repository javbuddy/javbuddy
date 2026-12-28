using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

public class ActorAddTests : BunitContext
{
    [Fact]
    public void ASaveRefusedDuringMaintenance_SaysSo_AndKeepsWhatWasTyped()
    {
        var actors = Substitute.For<IActorService>();
        actors.CreateAsync("Yua", "Mikami", Arg.Any<CancellationToken>()).Returns(Task.FromException<ActorOperationResult>(new DatabaseMaintenanceException()));
        Services.AddSingleton(actors);
        var cut = Render<ActorAdd>();

        cut.Find("input[aria-label='First name']").Change("Yua");
        cut.Find("input[aria-label='Last name']").Change("Mikami");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Could not add the actor: Database maintenance is running", cut.Find(".alert").TextContent));
        Assert.Equal("Yua", cut.FindAll("input")[0].GetAttribute("value"));
        Assert.Equal("Mikami", cut.FindAll("input")[1].GetAttribute("value"));
        Assert.False(cut.Find("button[type=submit]").HasAttribute("disabled"));
    }
}
