using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Images;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Shared;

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

    [Fact]
    public void ActorPhotoUploadModal_RendersDefaultMaxSize_WhenNotConfigured()
    {
        var photoService = Substitute.For<IActorPhotoService>();
        Services.AddSingleton(photoService);

        var cut = Render<ActorPhotoUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        Assert.Contains("up to 20 MB per image", cut.Markup);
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
    public void ActorPhotoUploadModal_RendersDefaultMaxBatchFiles_WhenNotConfigured()
    {
        var photoService = Substitute.For<IActorPhotoService>();
        Services.AddSingleton(photoService);

        var cut = Render<ActorPhotoUploadModal>(p => p
            .Add(m => m.Show, true)
            .Add(m => m.ActorId, 1)
            .Add(m => m.ActorName, "Yua Mikami"));

        Assert.Contains("up to 500 photos per batch", cut.Markup);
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
}
