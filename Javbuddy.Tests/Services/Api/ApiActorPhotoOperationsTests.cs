using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Services.Api;

// The actor picture operations REST and MCP share: what they check before reaching a service, and how they answer.
// The routes against the real services are in Startup/ActorPhotoApiEndpointsTests.
public class ApiActorPhotoOperationsTests
{
    private static readonly byte[] Image = [1, 2, 3];

    private static IActorService ActorsWith(int id)
    {
        var actors = Substitute.For<IActorService>();
        actors.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(new Actor { Id = id, FirstName = "Pic" });
        return actors;
    }

    private static ActorPhotoSummary Photo(int id, int? albumId = null) =>
        new(id, albumId, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), 1.5, HasOriginal: true, MediaKind: ActorPhotoMediaKind.AnimatedImage);

    [Theory]
    [InlineData("""{"albumId":4}""", 4)]
    [InlineData("""{"AlbumId":4}""", 4)]
    [InlineData("""{"albumId":null}""", null)]
    public void ReadMoveBody_TakesAnAlbumIdOrNull(string json, int? expected)
    {
        var outcome = ApiActorPhotoOperations.ReadMoveBody(JsonDocument.Parse(json).RootElement);

        Assert.Null(outcome.Error);
        Assert.Equal(expected, outcome.Value);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"albumId":"4"}""")]
    [InlineData("""{"albumId":1.5}""")]
    [InlineData("""{"albumId":4,"photoId":2}""")]
    [InlineData("null")]
    public void ReadMoveBody_RefusesAMissingAlbumId_AWrongType_OrAnotherField(string json) =>
        Assert.Equal(ApiErrorKind.Invalid, ApiActorPhotoOperations.ReadMoveBody(JsonDocument.Parse(json).RootElement).Error?.Kind);

    [Fact]
    public async Task AddPhotoFromUrlAsync_UploadsTheDownload_AndAnswersOnlyThePhotoItAdded()
    {
        var actors = ActorsWith(5);
        var photos = Substitute.For<IActorPhotoService>();
        photos.GetGalleryAsync(5, Arg.Any<CancellationToken>()).Returns(
            new ActorPhotoGalleryData([new ActorPhotoAlbumSummary(2, "Set", 1)], [Photo(1, 2)]),
            new ActorPhotoGalleryData([new ActorPhotoAlbumSummary(2, "Set", 2)], [Photo(9, 2), Photo(1, 2)]));
        photos.UploadAsync(5, Arg.Any<IReadOnlyList<ActorPhotoUploadItem>>(), 2, null, Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        var images = Substitute.For<IActorImageCacheService>();
        images.DownloadImageFromUrlAsync("https://example.com/p.png", Arg.Any<CancellationToken>()).Returns(new ActorImageDownloadResult(true, Image, "image/png"));

        var outcome = await ApiActorPhotoOperations.AddPhotoFromUrlAsync(5, "https://example.com/p.png", 2, actors, photos, images, "/jb", default);

        var added = Assert.Single(outcome.Value!.Photos);
        Assert.Equal(9, added.Id);
        Assert.Equal(ActorPhotoKind.Animated, added.Kind);
        Assert.Equal("/jb/actor-photo/9/thumb", added.ThumbUrl);
        Assert.Equal("/jb/actor-photo/9/original", added.OriginalUrl);
        await photos.Received(1).UploadAsync(5, Arg.Is<IReadOnlyList<ActorPhotoUploadItem>>(items => items.Count == 1 && items[0].Length == Image.Length), 2, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddPhotoFromUrlAsync_IntoAnotherActorsAlbum_IsNotFound_WithoutFetchingTheUrl()
    {
        var photos = Substitute.For<IActorPhotoService>();
        photos.GetGalleryAsync(5, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData([], []));
        var images = Substitute.For<IActorImageCacheService>();

        var outcome = await ApiActorPhotoOperations.AddPhotoFromUrlAsync(5, "https://example.com/p.png", 77, ActorsWith(5), photos, images, "", default);

        Assert.Equal(ApiErrorKind.NotFound, outcome.Error?.Kind);
        Assert.Empty(images.ReceivedCalls());
        await photos.DidNotReceiveWithAnyArgs().UploadAsync(default, default(IReadOnlyList<ActorPhotoUploadItem>)!, default, default, default);
    }

    [Fact]
    public async Task AddPhotoFromUrlAsync_ADownloadThatFails_IsUnprocessable_WithItsReason()
    {
        var photos = Substitute.For<IActorPhotoService>();
        photos.GetGalleryAsync(5, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData([], []));
        var images = Substitute.For<IActorImageCacheService>();
        images.DownloadImageFromUrlAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new ActorImageDownloadResult(false, ErrorMessage: "Image not found at the specified URL (HTTP 404)."));

        var outcome = await ApiActorPhotoOperations.AddPhotoFromUrlAsync(5, "https://example.com/p.png", null, ActorsWith(5), photos, images, "", default);

        Assert.Equal(ApiErrorKind.Unprocessable, outcome.Error?.Kind);
        Assert.Equal("Image not found at the specified URL (HTTP 404).", outcome.Error!.Message);
    }

    [Fact]
    public async Task AddPhotosAsync_NoFiles_IsInvalid_AndAnUnknownActorIsNotFound()
    {
        var photos = Substitute.For<IActorPhotoService>();

        var none = await ApiActorPhotoOperations.AddPhotosAsync(5, [], null, ActorsWith(5), photos, "", default);
        var unknown = await ApiActorPhotoOperations.AddPhotosAsync(6, [Image], null, ActorsWith(5), photos, "", default);

        Assert.Equal(ApiErrorKind.Invalid, none.Error?.Kind);
        Assert.Equal(ApiErrorKind.NotFound, unknown.Error?.Kind);
        Assert.Empty(photos.ReceivedCalls());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task CreateAlbumAsync_ABlankOrLongName_IsInvalid_BeforeReachingTheService(string? name)
    {
        var photos = Substitute.For<IActorPhotoService>();

        var blank = await ApiActorPhotoOperations.CreateAlbumAsync(5, name, ActorsWith(5), photos, default);
        var tooLong = await ApiActorPhotoOperations.CreateAlbumAsync(5, new string('x', 101), ActorsWith(5), photos, default);

        Assert.Equal(ApiErrorKind.Invalid, blank.Error?.Kind);
        Assert.Equal(ApiErrorKind.Invalid, tooLong.Error?.Kind);
        Assert.Empty(photos.ReceivedCalls());
    }

    [Fact]
    public async Task SetPortraitAsync_OverTheSizeLimit_IsUnprocessable_AndNeverSaved()
    {
        var images = Substitute.For<IActorImageCacheService>();
        var settings = new ImageUploadSettings(MaxSizeMb: 1);

        var outcome = await ApiActorPhotoOperations.SetPortraitAsync(5, new byte[settings.MaxSizeBytes + 1], ActorsWith(5), images, settings, "", default);

        Assert.Equal(ApiErrorKind.Unprocessable, outcome.Error?.Kind);
        Assert.Equal("Image size exceeds 1 MB limit.", outcome.Error!.Message);
        Assert.Empty(images.ReceivedCalls());
    }

    [Fact]
    public async Task SetPortraitAsync_AnImageTheConverterCantRead_IsUnprocessable()
    {
        var images = Substitute.For<IActorImageCacheService>();
        var photos = Substitute.For<IActorPhotoService>();
        photos.GetGalleryAsync(5, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData([], [Photo(3)]));
        photos.GetPhotoBytesAsync(5, 3, Arg.Any<CancellationToken>()).Returns(Image);
        images.SaveCustomImageAsync(5, Image, null, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("Could not decode image."));

        var outcome = await ApiActorPhotoOperations.SetPortraitAsync(5, null, 3, ActorsWith(5), photos, images, "", default);

        Assert.Equal(ApiErrorKind.Unprocessable, outcome.Error?.Kind);
    }

    [Fact]
    public async Task SetPortraitAsync_AServerFailureWhileSaving_IsntBlamedOnTheImage()
    {
        var images = Substitute.For<IActorImageCacheService>();
        var photos = Substitute.For<IActorPhotoService>();
        photos.GetGalleryAsync(5, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData([], [Photo(3)]));
        photos.GetPhotoBytesAsync(5, 3, Arg.Any<CancellationToken>()).Returns(Image);
        images.SaveCustomImageAsync(5, Image, null, Arg.Any<CancellationToken>()).ThrowsAsync(new IOException("No space left on device."));

        await Assert.ThrowsAsync<IOException>(() => ApiActorPhotoOperations.SetPortraitAsync(5, null, 3, ActorsWith(5), photos, images, "", default));
    }

    [Fact]
    public async Task SetPortraitAsync_AnotherActorsPhoto_IsNotFound_WithoutReadingIt()
    {
        var photos = Substitute.For<IActorPhotoService>();
        photos.GetGalleryAsync(5, Arg.Any<CancellationToken>()).Returns(new ActorPhotoGalleryData([], [Photo(3)]));
        var images = Substitute.For<IActorImageCacheService>();

        var outcome = await ApiActorPhotoOperations.SetPortraitAsync(5, null, 4, ActorsWith(5), photos, images, "", default);

        Assert.Equal(ApiErrorKind.NotFound, outcome.Error?.Kind);
        await photos.DidNotReceiveWithAnyArgs().GetPhotoBytesAsync(default, default, default);
        Assert.Empty(images.ReceivedCalls());
    }
}
