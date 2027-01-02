using Bunit;
using Javbuddy.Components.Pages.ActorDetailSections;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages.ActorDetailSections;

public class ActorPhotoUploadModalTests : BunitContext
{
    public ActorPhotoUploadModalTests()
    {
        JSInterop.AllowModalShell();
        Services.AddSingleton(ImageUploadSettings.Default);
    }

    [Fact]
    public void ActorPhotoUploadModal_RendersHidden_WhenShowIsFalse()
    {
        var photoService = Substitute.For<IActorPhotoService>();
        Services.AddSingleton(photoService);

        var cut = Render<ActorPhotoUploadModal>(p => p
            .Add(m => m.Show, false)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
    }

    [Theory]
    [InlineData("up to 20 MB per image")]
    [InlineData("up to 500 photos per batch")]
    public void ActorPhotoUploadModal_RendersTheDefaultLimit_WhenNotConfigured(string limit)
    {
        var photoService = Substitute.For<IActorPhotoService>();
        Services.AddSingleton(photoService);

        var cut = Render<ActorPhotoUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        Assert.Contains(limit, cut.Markup);
    }

    [Fact]
    public void ActorPhotoUploadModal_RendersCustomMaxSize_WhenConfigured()
    {
        var photoService = Substitute.For<IActorPhotoService>();
        Services.AddSingleton(photoService);
        Services.AddSingleton(new ImageUploadSettings(35));

        var cut = Render<ActorPhotoUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        Assert.Contains("up to 35 MB per image", cut.Markup);
    }

    [Fact]
    public void ActorPhotoUploadModal_RendersCustomMaxBatchFiles_WhenConfigured()
    {
        var photoService = Substitute.For<IActorPhotoService>();
        Services.AddSingleton(photoService);
        Services.AddSingleton(new ImageUploadSettings(20, 150));

        var cut = Render<ActorPhotoUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        Assert.Contains("up to 150 photos per batch", cut.Markup);
    }

    [Fact]
    public void ActorPhotoUploadModal_ShowsError_WhenSelectedFilesExceedMaxBatchFiles()
    {
        var photoService = Substitute.For<IActorPhotoService>();
        Services.AddSingleton(photoService);
        Services.AddSingleton(new ImageUploadSettings(20, 1));

        var cut = Render<ActorPhotoUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        var inputFile = cut.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>();
        var file1 = InputFileContent.CreateFromText("abc", "photo1.jpg");
        var file2 = InputFileContent.CreateFromText("xyz", "photo2.jpg");

        inputFile.UploadFiles(file1, file2);

        Assert.Contains("You can select at most 1 photos at a time.", cut.Markup);
    }

    [Fact]
    public void ActorPhotoUploadModal_PassesEachFilesName_SoTheBatchCanBeOrdered()
    {
        var photoService = Substitute.For<IActorPhotoService>();
        photoService.UploadAsync(1, Arg.Any<IReadOnlyList<ActorPhotoUploadItem>>(), null, Arg.Any<IProgress<int>>())
            .Returns(ActorPhotoUploadResult.Ok([1, 2]));
        Services.AddSingleton(photoService);

        var cut = Render<ActorPhotoUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        cut.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>().UploadFiles(
            InputFileContent.CreateFromText("abc", "10.jpg"), InputFileContent.CreateFromText("xyz", "2.jpg"));
        cut.Find(".modal-shell-backdrop button.btn-primary").Click();

        photoService.Received(1).UploadAsync(1,
            Arg.Is<IReadOnlyList<ActorPhotoUploadItem>>(items => items.Select(i => i.FileName).SequenceEqual(new[] { "10.jpg", "2.jpg" })),
            null, Arg.Any<IProgress<int>>());
    }

    [Fact]
    public async Task UploadThatThrows_ShowsTheError_AndKeepsTheFilesForAnotherTry()
    {
        var photoService = Substitute.For<IActorPhotoService>();
        photoService.UploadAsync(1, Arg.Any<IReadOnlyList<ActorPhotoUploadItem>>(), Arg.Any<int?>(), Arg.Any<IProgress<int>?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("database is locked"));
        Services.AddSingleton(photoService);
        var cut = Render<ActorPhotoUploadModal>(p => p.Add(m => m.Show, true).Add(m => m.ActorId, 1));
        cut.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>().UploadFiles(InputFileContent.CreateFromText("abc", "photo1.jpg"));

        await cut.Find(".modal-shell-footer .btn-primary").ClickAsync();

        Assert.Equal("Could not upload the photos: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.False(cut.Find(".modal-shell-footer .btn-primary").HasAttribute("disabled"));
    }

    [Fact]
    public async Task HostThatFailsToReload_ShowsThatError_NotThatTheUploadFailed_AndClearsTheFiles()
    {
        var photoService = Substitute.For<IActorPhotoService>();
        photoService.UploadAsync(1, Arg.Any<IReadOnlyList<ActorPhotoUploadItem>>(), Arg.Any<int?>(), Arg.Any<IProgress<int>?>(), Arg.Any<CancellationToken>())
            .Returns(ActorPhotoUploadResult.Ok([1]));
        Services.AddSingleton(photoService);
        var cut = Render<ActorPhotoUploadModal>(p => p.Add(m => m.Show, true).Add(m => m.ActorId, 1)
            .Add(m => m.OnUploaded, () => throw new InvalidOperationException("database is locked")));
        cut.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>().UploadFiles(InputFileContent.CreateFromText("abc", "photo1.jpg"));

        await cut.Find(".modal-shell-footer .btn-primary").ClickAsync();

        Assert.Equal("The photos were saved, but the gallery could not be reloaded: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.Equal("Uploaded 1 photo.", cut.Find(".alert-success").TextContent);
        Assert.DoesNotContain("selected.", cut.Markup);
        Assert.True(cut.Find(".modal-shell-footer .btn-primary").HasAttribute("disabled"));
    }

    [Fact]
    public async Task AnAlbumNameThatIsRefused_IsSaid_AndNothingIsUploaded()
    {
        const string refusal = "An album's name can't contain a control character (U+0007).";
        var photoService = Substitute.For<IActorPhotoService>();
        photoService.CreateAlbumAsync(1, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((OperationResult.Fail(refusal), null));
        Services.AddSingleton(photoService);
        var cut = Render<ActorPhotoUploadModal>(p => p.Add(m => m.Show, true).Add(m => m.ActorId, 1));
        cut.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>().UploadFiles(InputFileContent.CreateFromText("abc", "photo1.jpg"));
        cut.Find("input[placeholder='Album name']").Change("Beach\u0007");

        await cut.Find(".modal-shell-footer .btn-primary").ClickAsync();

        Assert.Equal(refusal, cut.Find(".alert-danger").TextContent);
        await photoService.DidNotReceiveWithAnyArgs().UploadAsync(default, default!, default, default, default);
        Assert.False(cut.Find(".modal-shell-footer .btn-primary").HasAttribute("disabled"));
    }

    [Fact]
    public async Task UploadThatThrowsAfterCreatingAnAlbum_SelectsTheAlbum_SoAnotherTryUploadsIntoIt()
    {
        var photoService = Substitute.For<IActorPhotoService>();
        photoService.CreateAlbumAsync(1, "Beach", Arg.Any<CancellationToken>())
            .Returns((OperationResult.Ok(), new ActorPhotoAlbumSummary(9, "Beach", 0)), (OperationResult.Fail("An album with this name already exists."), null));
        photoService.UploadAsync(1, Arg.Any<IReadOnlyList<ActorPhotoUploadItem>>(), Arg.Any<int?>(), Arg.Any<IProgress<int>?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<ActorPhotoUploadResult>(new InvalidOperationException("database is locked")), Task.FromResult(ActorPhotoUploadResult.Ok([1])));
        Services.AddSingleton(photoService);
        var cut = Render<ActorPhotoUploadModal>(p => p.Add(m => m.Show, true).Add(m => m.ActorId, 1));
        cut.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>().UploadFiles(InputFileContent.CreateFromText("abc", "photo1.jpg"));
        cut.Find("input[placeholder='Album name']").Change("Beach");

        await cut.Find(".modal-shell-footer .btn-primary").ClickAsync();

        Assert.Equal("Could not upload the photos: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.Equal("", cut.Find("input[placeholder='Album name']").GetAttribute("value"));
        Assert.Equal("9", cut.Find("#actor-photo-album").GetAttribute("value"));
        Assert.Equal("Beach", cut.Find("#actor-photo-album option[value='9']").TextContent);

        await cut.Find(".modal-shell-footer .btn-primary").ClickAsync();

        Assert.Empty(cut.FindAll(".alert-danger"));
        Assert.Equal("Uploaded 1 photo.", cut.Find(".alert-success").TextContent);
        await photoService.Received(1).CreateAlbumAsync(1, "Beach", Arg.Any<CancellationToken>());
        await photoService.Received(2).UploadAsync(1, Arg.Any<IReadOnlyList<ActorPhotoUploadItem>>(), 9, Arg.Any<IProgress<int>?>(), Arg.Any<CancellationToken>());
    }
}
