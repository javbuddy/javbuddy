using System.Xml.Linq;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Nfo;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.Nfo;

public class NfoSyncServiceTests
{
    private static TestLocalLibrary CreateClientFor(TestDbContextFactory factory, TempDirectory root) =>
        TestLocalLibrary.Over(factory, root.Path);

    /// <summary>Resolves the given genre names onto the real canonical Tags/MovieTags relation for
    /// an already-saved movie — NfoSyncService's genre conflict-detection/write now reads that
    /// relation (via Movie.MovieTags), not MetaGenres's comma-joined cache string.</summary>
    private static void AddGenreTags(AppDbContext db, Movie movie, params string[] genres)
    {
        foreach (var name in genres)
        {
            var tag = db.Tags.FirstOrDefault(t => t.Name == name);
            if (tag is null)
            {
                tag = new Tag { Name = name };
                db.Tags.Add(tag);
                db.SaveChanges();
            }
            db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = tag.Id });
        }
        db.SaveChanges();
    }

    [Fact]
    public async Task PreviewSyncActorAsync_ReturnsCorrectStatuses()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        // Movie 1: Needs update (contains alias "Yua Mikami")
        var folder1 = root.AddMovieFolder("IPX-001");
        var nfo1 = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>IPX-001 Title</title>
              <actor>
                <name>Yua Mikami</name>
                <role>Actress</role>
              </actor>
            </movie>
            """;
        await File.WriteAllTextAsync(Path.Combine(folder1, "IPX-001.nfo"), nfo1);

        // Movie 2: Already up to date (contains canonical "Mikami Yua")
        var folder2 = root.AddMovieFolder("IPX-002");
        var nfo2 = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>IPX-002 Title</title>
              <actor>
                <name>Mikami Yua</name>
              </actor>
            </movie>
            """;
        await File.WriteAllTextAsync(Path.Combine(folder2, "IPX-002.nfo"), nfo2);

        // Movie 3: No .nfo file
        root.AddMovieFolder("IPX-003");

        int actorId;
        using (var db = factory.CreateDbContext())
        {
            var actor = new Actor
            {
                FirstName = "Yua",
                LastName = "Mikami"
            };
            actor.Aliases.Add(new ActorAlias { Name = "Yua Mikami" });
            db.Actors.Add(actor);
            db.SaveChanges();
            actorId = actor.Id;

            var m1 = new Movie { Code = "IPX-001", Title = "Movie 1", MetaActresses = "Yua Mikami" };
            var m2 = new Movie { Code = "IPX-002", Title = "Movie 2", MetaActresses = "Mikami Yua" };
            var m3 = new Movie { Code = "IPX-003", Title = "Movie 3", MetaActresses = "Mikami Yua" };
            db.Movies.AddRange(m1, m2, m3);
            db.SaveChanges();

            db.MovieActors.AddRange(
                new MovieActor { MovieId = m1.Id, ActorId = actorId },
                new MovieActor { MovieId = m2.Id, ActorId = actorId },
                new MovieActor { MovieId = m3.Id, ActorId = actorId });
            db.SaveChanges();
        }

        var preview = await service.PreviewSyncActorAsync(actorId);

        Assert.Equal("Mikami Yua", preview.CanonicalName);
        Assert.Equal(3, preview.TotalMovies);
        Assert.Equal(1, preview.WillUpdateCount);
        Assert.Equal(1, preview.UpToDateCount);
        Assert.Equal(1, preview.NoNfoCount);

        var p1 = preview.Movies.Single(m => m.MovieCode == "IPX-001");
        Assert.Equal(ActorNfoMovieStatus.WillUpdate, p1.Status);
        Assert.Equal(["Yua Mikami"], p1.CurrentNames);

        var p2 = preview.Movies.Single(m => m.MovieCode == "IPX-002");
        Assert.Equal(ActorNfoMovieStatus.UpToDate, p2.Status);

        var p3 = preview.Movies.Single(m => m.MovieCode == "IPX-003");
        Assert.Equal(ActorNfoMovieStatus.NoNfoFound, p3.Status);
    }

    [Fact]
    public async Task PreviewSyncActorAsync_FirstNameOnlyActor_IsPreviewed_AndLastNameOnlyActorIsSkipped()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("IPX-001");
        await File.WriteAllTextAsync(Path.Combine(folder, "IPX-001.nfo"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<movie><title>T</title><actor><name>Madonna Ciccone</name></actor></movie>");

        int firstOnlyId, lastOnlyId;
        using (var db = factory.CreateDbContext())
        {
            var lastOnly = new Actor { FirstName = "Madonna", LastName = null };
            lastOnly.Aliases.Add(new ActorAlias { Name = "Madonna Ciccone" });
            var nameless = new Actor { FirstName = "", LastName = "Smith" };
            db.Actors.AddRange(lastOnly, nameless);
            db.Movies.Add(new Movie { Code = "IPX-001", Title = "Movie 1", MetaActresses = "Madonna Ciccone" });
            db.SaveChanges();
            firstOnlyId = lastOnly.Id;
            lastOnlyId = nameless.Id;
            db.MovieActors.Add(new MovieActor { MovieId = db.Movies.Single().Id, ActorId = firstOnlyId });
            db.SaveChanges();
        }

        var preview = await service.PreviewSyncActorAsync(firstOnlyId);
        Assert.Equal("Madonna", preview.CanonicalName);
        Assert.Equal(1, preview.WillUpdateCount);

        var lastOnlyPreview = await service.PreviewSyncActorAsync(lastOnlyId);
        Assert.Equal(string.Empty, lastOnlyPreview.CanonicalName);
        Assert.Empty(lastOnlyPreview.Movies);

        var lastOnlySync = await service.SyncActorAsync(lastOnlyId);
        Assert.Equal(string.Empty, lastOnlySync.CanonicalName);
    }

    [Fact]
    public async Task PreviewSyncActorAsync_ReadOnlyFile_ReturnsReadOnlyStatus()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("IPX-004");
        var nfoPath = Path.Combine(folder, "IPX-004.nfo");
        await File.WriteAllTextAsync(nfoPath, "<movie><actor><name>Mikami Yua</name></actor></movie>");
        File.SetAttributes(nfoPath, FileAttributes.ReadOnly);

        int actorId;
        try
        {
            using (var db = factory.CreateDbContext())
            {
                var actor = new Actor
                {
                    FirstName = "Yua",
                    LastName = "Mikami"
                };
                actor.Aliases.Add(new ActorAlias { Name = "Mikami Yua" });
                db.Actors.Add(actor);
                db.SaveChanges();
                actorId = actor.Id;

                var m = new Movie { Code = "IPX-004", MetaActresses = "Mikami Yua" };
                db.Movies.Add(m);
                db.SaveChanges();

                db.MovieActors.Add(new MovieActor { MovieId = m.Id, ActorId = actorId });
                db.SaveChanges();
            }

            var preview = await service.PreviewSyncActorAsync(actorId);
            var item = Assert.Single(preview.Movies);
            Assert.Equal(ActorNfoMovieStatus.ReadOnly, item.Status);
            Assert.Equal(1, preview.ProblemCount);
        }
        finally
        {
            File.SetAttributes(nfoPath, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task SyncActorAsync_PreservesWhitespaceAndDeclaration_UpdatesActorName()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("FGAN-188");
        var nfoPath = Path.Combine(folder, "FGAN-188.nfo");
        var originalXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>FGAN-188 Sample Movie</title>
              <director>Sample Director</director>
              <actor>
                <name>Momose Askura</name>
                <thumb>https://example.com/photo.jpg</thumb>
              </actor>
              <actor>
                <name>Emiri Takayama</name>
                <order>1</order>
              </actor>
            </movie>
            """;
        await File.WriteAllTextAsync(nfoPath, originalXml);

        int actorId;
        int movieId;
        using (var db = factory.CreateDbContext())
        {
            var actor = new Actor
            {
                FirstName = "Momose",
                LastName = "Asakura"
            };
            actor.Aliases.Add(new ActorAlias { Name = "Momose Askura" });
            db.Actors.Add(actor);
            db.SaveChanges();
            actorId = actor.Id;

            var movie = new Movie
            {
                Code = "FGAN-188",
                MetaTitle = "FGAN-188 Sample Movie",
                MetaActresses = "Momose Askura, Emiri Takayama"
            };
            db.Movies.Add(movie);
            db.SaveChanges();
            movieId = movie.Id;

            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actorId });
            db.SaveChanges();
        }

        var result = await service.SyncActorAsync(actorId);

        Assert.Equal(1, result.UpdatedCount);
        Assert.Equal(0, result.FailedCount);

        var updatedXml = await File.ReadAllTextAsync(nfoPath);

        // Verify declaration is intact
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>", updatedXml.TrimStart());

        // Verify actor name was changed
        Assert.Contains("<name>Asakura Momose</name>", updatedXml);
        Assert.DoesNotContain("<name>Momose Askura</name>", updatedXml);

        // Verify other actor and fields are intact with whitespace
        Assert.Contains("<name>Emiri Takayama</name>", updatedXml);
        Assert.Contains("<order>1</order>", updatedXml);
        Assert.Contains("<thumb>https://example.com/photo.jpg</thumb>", updatedXml);
        Assert.Contains("  <director>Sample Director</director>", updatedXml);

        // The pre-sync file is kept as a history generation, not a .bak in the folder
        Assert.Equal([(NfoWriteTrigger.ActorSync, originalXml)], NfoHistory(factory, "FGAN-188"));
        Assert.False(File.Exists(nfoPath + ".bak"));

        // Verify DB MetaActresses was updated
        using (var verifyDb = factory.CreateDbContext())
        {
            var dbMovie = verifyDb.Movies.Single(m => m.Id == movieId);
            Assert.Equal("Asakura Momose, Emiri Takayama", dbMovie.MetaActresses);
            Assert.NotNull(dbMovie.MediaNfoLastWriteUtc);
            Assert.Equal(File.GetLastWriteTimeUtc(nfoPath), dbMovie.MediaNfoLastWriteUtc.Value);
        }

        // Verify RefreshFolderStateAsync sees no external conflict
        var refreshResult = await client.RefreshFolderStateAsync(movieId);
        Assert.True(refreshResult.Success);
    }

    [Fact]
    public async Task SyncActorAsync_ConsolidatesDuplicateActorElements_MergingThumbAndRole()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("SIVR-505");
        var nfoPath = Path.Combine(folder, "SIVR-505.nfo");
        var originalXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>SIVR-505</title>
              <actor>
                <name>Mikami Yua</name>
                <role>Lead Actress</role>
              </actor>
              <actor>
                <name>Yua Mikami</name>
                <thumb>https://pics.example.com/yua.jpg</thumb>
              </actor>
            </movie>
            """;
        await File.WriteAllTextAsync(nfoPath, originalXml);

        int actorId;
        using (var db = factory.CreateDbContext())
        {
            var actor = new Actor
            {
                FirstName = "Yua",
                LastName = "Mikami"
            };
            actor.Aliases.Add(new ActorAlias { Name = "Mikami Yua" });
            db.Actors.Add(actor);
            db.SaveChanges();
            actorId = actor.Id;

            var movie = new Movie
            {
                Code = "SIVR-505",
                MetaActresses = "Mikami Yua, Yua Mikami"
            };
            db.Movies.Add(movie);
            db.SaveChanges();

            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actorId });
            db.SaveChanges();
        }

        var result = await service.SyncActorAsync(actorId);

        Assert.Equal(1, result.UpdatedCount);

        var updatedDoc = XDocument.Parse(await File.ReadAllTextAsync(nfoPath));
        var actors = updatedDoc.Root!.Elements("actor").ToList();

        // Should now have exactly ONE actor element for Mikami Yua
        var singleActor = Assert.Single(actors);
        Assert.Equal("Mikami Yua", singleActor.Element("name")?.Value);
        Assert.Equal("Lead Actress", singleActor.Element("role")?.Value);
        Assert.Equal("https://pics.example.com/yua.jpg", singleActor.Element("thumb")?.Value);
    }

    [Fact]
    public async Task CheckMovieNfoConflictAsync_DetectsNameDivergence()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("SNIS-123");
        var nfo = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>SNIS-123</title>
              <actor>
                <name>Yua Mikami</name>
              </actor>
            </movie>
            """;
        await File.WriteAllTextAsync(Path.Combine(folder, "SNIS-123.nfo"), nfo);

        int movieId;
        using (var db = factory.CreateDbContext())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            actor.Aliases.Add(new ActorAlias { Name = "Yua Mikami" });
            db.Actors.Add(actor);
            var movie = new Movie { Code = "SNIS-123", Status = MovieStatus.Got };
            db.Movies.Add(movie);
            db.SaveChanges();
            movieId = movie.Id;
            db.MovieActors.Add(new MovieActor { MovieId = movieId, ActorId = actor.Id });
            db.SaveChanges();
        }

        var result = await service.CheckMovieNfoConflictAsync(movieId);

        Assert.True(result.HasConflict);
        Assert.Contains("Mikami Yua", result.ConflictDetails);
        Assert.Contains("Yua Mikami", result.ConflictDetails);

        using (var db = factory.CreateDbContext())
        {
            var savedMovie = await db.Movies.FindAsync(movieId);
            Assert.NotNull(savedMovie);
            Assert.NotEqual(NfoDriftKind.None, savedMovie.NfoDriftKind);
            Assert.NotNull(savedMovie.NfoConflictDetails);
        }
    }

    // API-10 (#293): the API's GET compares without recording; its POST check records.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckMovieNfoDriftAsync_RecordsTheDriftOnlyWhenAsked(bool record)
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var service = new NfoSyncService(factory, CreateClientFor(factory, root), NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());
        var nfoPath = Path.Combine(root.AddMovieFolder("SNIS-125"), "SNIS-125.nfo");
        const string nfo = "<movie><title>SNIS-125</title><actor><name>Someone Else</name></actor></movie>";
        await File.WriteAllTextAsync(nfoPath, nfo);
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        var movie = new Movie { Code = "SNIS-125", Status = MovieStatus.Got };
        movie.MovieActors.Add(new MovieActor { Actor = actor });
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var drift = await service.CheckMovieNfoDriftAsync(movieId, record);

        Assert.True(drift!.HasConflict);
        Assert.NotEqual(NfoDriftKind.None, drift.Kind);
        using (var db = factory.CreateDbContext())
        {
            var saved = db.Movies.Single(m => m.Id == movieId);
            Assert.Equal(record ? drift.Kind : NfoDriftKind.None, saved.NfoDriftKind);
            Assert.Equal(record ? drift.Details : null, saved.NfoConflictDetails);
        }
        Assert.Equal(nfo, await File.ReadAllTextAsync(nfoPath));
        Assert.Null(await service.CheckMovieNfoDriftAsync(movieId + 1, record));
    }

    [Fact]
    public async Task CheckMovieNfoConflictAsync_ClearsConflictWhenUpToDate()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("SNIS-124");
        var nfo = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>SNIS-124</title>
              <actor>
                <name>Mikami Yua</name>
              </actor>
            </movie>
            """;
        await File.WriteAllTextAsync(Path.Combine(folder, "SNIS-124.nfo"), nfo);

        int movieId;
        using (var db = factory.CreateDbContext())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            db.Actors.Add(actor);
            var movie = new Movie { Code = "SNIS-124", Status = MovieStatus.Got, NfoDriftKind = NfoDriftKind.ExternalEdit, NfoConflictDetails = "Old conflict" };
            db.Movies.Add(movie);
            db.SaveChanges();
            movieId = movie.Id;
            db.MovieActors.Add(new MovieActor { MovieId = movieId, ActorId = actor.Id });
            db.SaveChanges();
        }

        var result = await service.CheckMovieNfoConflictAsync(movieId);

        Assert.False(result.HasConflict);
        Assert.Null(result.ConflictDetails);

        using (var db = factory.CreateDbContext())
        {
            var savedMovie = await db.Movies.FindAsync(movieId);
            Assert.NotNull(savedMovie);
            Assert.Equal(NfoDriftKind.None, savedMovie.NfoDriftKind);
            Assert.Null(savedMovie.NfoConflictDetails);
        }
    }

    [Fact]
    public async Task SyncActorAsync_UpdatesNfoAndClearsConflict()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("SNIS-125");
        var nfoPath = Path.Combine(folder, "SNIS-125.nfo");
        var nfo = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>SNIS-125</title>
              <actor>
                <name>Yua Mikami</name>
                <role>Actress</role>
              </actor>
            </movie>
            """;
        await File.WriteAllTextAsync(nfoPath, nfo);

        int movieId;
        int actorId;
        using (var db = factory.CreateDbContext())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            actor.Aliases.Add(new ActorAlias { Name = "Yua Mikami" });
            db.Actors.Add(actor);
            var movie = new Movie { Code = "SNIS-125", Status = MovieStatus.Got, NfoDriftKind = NfoDriftKind.ExternalEdit, NfoConflictDetails = "Conflict" };
            db.Movies.Add(movie);
            db.SaveChanges();
            movieId = movie.Id;
            actorId = actor.Id;
            db.MovieActors.Add(new MovieActor { MovieId = movieId, ActorId = actor.Id });
            db.SaveChanges();
        }

        var syncResult = await service.SyncActorAsync(actorId);

        Assert.Equal(1, syncResult.UpdatedCount);

        var updatedXml = await File.ReadAllTextAsync(nfoPath);
        Assert.Contains("<name>Mikami Yua</name>", updatedXml);
        Assert.Equal([(NfoWriteTrigger.ActorSync, nfo)], NfoHistory(factory, "SNIS-125"));

        using (var db = factory.CreateDbContext())
        {
            var savedMovie = await db.Movies.FindAsync(movieId);
            Assert.NotNull(savedMovie);
            Assert.Equal(NfoDriftKind.None, savedMovie.NfoDriftKind);
            Assert.Null(savedMovie.NfoConflictDetails);
        }
    }

    [Fact]
    public async Task GenerateProposedNfoAsync_ReturnsUpdatedXml_WithoutModifyingDiskOrClearingConflict()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("SNIS-126");
        var nfoPath = Path.Combine(folder, "SNIS-126.nfo");
        var nfo = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>SNIS-126</title>
              <actor>
                <name>Yua Mikami</name>
                <role>Actress</role>
              </actor>
            </movie>
            """;
        await File.WriteAllTextAsync(nfoPath, nfo);

        int movieId;
        using (var db = factory.CreateDbContext())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            actor.Aliases.Add(new ActorAlias { Name = "Yua Mikami" });
            db.Actors.Add(actor);
            var movie = new Movie { Code = "SNIS-126", Status = MovieStatus.Got, NfoDriftKind = NfoDriftKind.ExternalEdit, NfoConflictDetails = "Conflict" };
            db.Movies.Add(movie);
            db.SaveChanges();
            movieId = movie.Id;
            db.MovieActors.Add(new MovieActor { MovieId = movieId, ActorId = actor.Id });
            db.SaveChanges();
        }

        var proposed = await service.GenerateProposedNfoAsync(movieId);

        Assert.NotNull(proposed);
        Assert.Contains("<name>Mikami Yua</name>", proposed);

        // Verify on-disk file was NOT modified
        var diskXml = await File.ReadAllTextAsync(nfoPath);
        Assert.Contains("<name>Yua Mikami</name>", diskXml);
        Assert.DoesNotContain("<name>Mikami Yua</name>", diskXml);

        // Verify database conflict state was NOT cleared
        using (var db = factory.CreateDbContext())
        {
            var savedMovie = await db.Movies.FindAsync(movieId);
            Assert.NotNull(savedMovie);
            Assert.NotEqual(NfoDriftKind.None, savedMovie.NfoDriftKind);
            Assert.Equal("Conflict", savedMovie.NfoConflictDetails);
        }
    }

    [Fact]
    public async Task ResolveMovieNfoConflictAsync_WritesToDisk_AndClearsConflictInDb()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("SNIS-127");
        var nfoPath = Path.Combine(folder, "SNIS-127.nfo");
        var nfo = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>SNIS-127</title>
              <actor>
                <name>Yua Mikami</name>
                <role>Actress</role>
              </actor>
            </movie>
            """;
        await File.WriteAllTextAsync(nfoPath, nfo);

        int movieId;
        using (var db = factory.CreateDbContext())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            actor.Aliases.Add(new ActorAlias { Name = "Yua Mikami" });
            db.Actors.Add(actor);
            var movie = new Movie { Code = "SNIS-127", Status = MovieStatus.Got, NfoDriftKind = NfoDriftKind.ExternalEdit, NfoConflictDetails = "Conflict" };
            db.Movies.Add(movie);
            db.SaveChanges();
            movieId = movie.Id;
            db.MovieActors.Add(new MovieActor { MovieId = movieId, ActorId = actor.Id });
            db.SaveChanges();
        }

        var proposed = await service.GenerateProposedNfoAsync(movieId);
        Assert.NotNull(proposed);

        var newerNfo = nfo.Replace("Yua Mikami", "Scraper Changed", StringComparison.Ordinal);
        await File.WriteAllTextAsync(nfoPath, newerNfo);

        var staleResult = await service.ResolveMovieNfoConflictAsync(movieId, nfo, proposed);
        Assert.False(staleResult.Success);
        Assert.True(staleResult.FileChanged);
        Assert.Equal(newerNfo, await File.ReadAllTextAsync(nfoPath));
        Assert.Empty(NfoHistory(factory, "SNIS-127"));

        proposed = await service.GenerateProposedNfoAsync(movieId);
        Assert.NotNull(proposed);
        var result = await service.ResolveMovieNfoConflictAsync(movieId, newerNfo, proposed);
        Assert.True(result.Success);

        // Verify on-disk file WAS updated, with the version it replaced kept in the history
        var diskXml = await File.ReadAllTextAsync(nfoPath);
        Assert.Contains("<name>Mikami Yua</name>", diskXml);
        Assert.Equal([(NfoWriteTrigger.ConflictResolution, newerNfo)], NfoHistory(factory, "SNIS-127"));

        // Verify database conflict state WAS cleared
        using (var db = factory.CreateDbContext())
        {
            var savedMovie = await db.Movies.FindAsync(movieId);
            Assert.NotNull(savedMovie);
            Assert.Equal(NfoDriftKind.None, savedMovie.NfoDriftKind);
            Assert.Null(savedMovie.NfoConflictDetails);
            Assert.NotNull(savedMovie.MediaNfoLastWriteUtc);
        }
    }

    [Fact]
    public async Task ImportMovieNfoAsync_AdoptsOnDiskNfo_LeavesFileUntouched_AndClearsDrift()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("SNIS-128");
        var nfoPath = Path.Combine(folder, "SNIS-128.nfo");
        var nfo = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>Edited Externally</title>
              <plot>New plot</plot>
              <director>New Director</director>
              <genre>Drama</genre>
            </movie>
            """;
        await File.WriteAllTextAsync(nfoPath, nfo);

        var movie = new Movie
        {
            Code = "SNIS-128",
            Status = MovieStatus.Got,
            MetaTitle = "Old Title",
            MetaDirector = "Old Director",
            NfoDriftKind = NfoDriftKind.ExternalEdit,
            NfoConflictDetails = "Conflict",
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var stale = await service.ImportMovieNfoAsync(movieId, nfo + "<!-- stale -->");
        Assert.False(stale.Success);
        Assert.True(stale.FileChanged);

        var result = await service.ImportMovieNfoAsync(movieId, nfo);
        Assert.True(result.Success);
        Assert.Equal(nfo, await File.ReadAllTextAsync(nfoPath));

        using (var db = factory.CreateDbContext())
        {
            var saved = await db.Movies.Include(m => m.MovieTags).ThenInclude(mt => mt.Tag).SingleAsync(m => m.Id == movieId);
            Assert.Equal("Edited Externally", saved.MetaTitle);
            Assert.Equal("New plot", saved.MetaDescription);
            Assert.Equal("New Director", saved.MetaDirector);
            Assert.Equal("Drama", Assert.Single(saved.MovieTags).Tag.Name);
            Assert.Equal(NfoDriftKind.None, saved.NfoDriftKind);
            Assert.Null(saved.NfoConflictDetails);
            Assert.NotNull(saved.MediaNfoLastWriteUtc);
        }
    }

    [Fact]
    public async Task ImportMovieNfoAsync_KeepsRatingAndCover_AndMovesSourceToLocal()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("SNIS-129");
        var nfo = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><movie><title>Fixed Title</title></movie>";
        var nfoPath = Path.Combine(folder, "SNIS-129.nfo");
        await File.WriteAllTextAsync(nfoPath, nfo);

        var movie = new Movie
        {
            Code = "SNIS-129",
            Status = MovieStatus.Got,
            MetaTitle = "Scraped",
            MetaSourceName = "javinizer",
            MetaRatingScore = 7.5,
            MetaRatingVotes = 12,
            MetaCoverUrl = "https://example.test/cover.jpg",
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        Assert.True((await service.ImportMovieNfoAsync(movieId, nfo)).Success);

        using (var db = factory.CreateDbContext())
        {
            var saved = await db.Movies.SingleAsync(m => m.Id == movieId);
            Assert.Equal("Fixed Title", saved.MetaTitle);
            Assert.Equal("Local", saved.MetaSourceName);
            Assert.Equal(7.5, saved.MetaRatingScore);
            Assert.Equal(12, saved.MetaRatingVotes);
            Assert.Equal("https://example.test/cover.jpg", saved.MetaCoverUrl);
            Assert.Equal(new FileInfo(nfoPath).LastWriteTimeUtc, saved.MediaNfoLastWriteUtc);
        }
    }

    [Fact]
    public async Task ImportMovieNfoAsync_SyncsActorLinks_AndAliasNormalizationDoesNotLeaveAnExternalEdit()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("SNIS-130");
        var nfo = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>SNIS-130</title>
              <actor><name>Kyoko Alias</name></actor>
            </movie>
            """;
        await File.WriteAllTextAsync(Path.Combine(folder, "SNIS-130.nfo"), nfo);

        var actor = new Actor { FirstName = "Julia", LastName = "Main" };
        actor.Aliases.Add(new ActorAlias { Name = "Julia Main" });
        actor.Aliases.Add(new ActorAlias { Name = "Kyoko Alias" });
        var movie = new Movie { Code = "SNIS-130", Status = MovieStatus.Got, NfoDriftKind = NfoDriftKind.ExternalEdit, NfoConflictDetails = "Conflict" };
        await factory.AddRangeAsync(actor, movie);
        var movieId = movie.Id;
        var actorId = actor.Id;

        Assert.True((await service.ImportMovieNfoAsync(movieId, nfo)).Success);

        using (var db = factory.CreateDbContext())
        {
            var link = await db.MovieActors.SingleAsync(l => l.MovieId == movieId);
            Assert.Equal(actorId, link.ActorId);
            var saved = await db.Movies.SingleAsync(m => m.Id == movieId);
            // The file names the actor by an alias; Javbuddy's normalized form is Javbuddy's own change, not an outside edit.
            Assert.Equal("Main Julia", saved.MetaActresses);
            Assert.Equal(NfoDriftKind.JavbuddyChanged, saved.NfoDriftKind);
        }
    }

    [Fact]
    public async Task ImportMovieNfoAsync_IgnoredGenre_ReadsAsJavbuddyChange_NotAnExternalEdit()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("SNIS-132");
        var nfo = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>SNIS-132</title>
              <genre>Drama</genre>
              <genre>Banned Genre</genre>
            </movie>
            """;
        await File.WriteAllTextAsync(Path.Combine(folder, "SNIS-132.nfo"), nfo);

        var movie = new Movie { Code = "SNIS-132", Status = MovieStatus.Got, NfoDriftKind = NfoDriftKind.ExternalEdit, NfoConflictDetails = "Conflict" };
        await factory.AddRangeAsync(new IgnoredTag { Value = "Banned Genre" }, movie);
        var movieId = movie.Id;

        Assert.True((await service.ImportMovieNfoAsync(movieId, nfo)).Success);

        using (var db = factory.CreateDbContext())
        {
            var saved = await db.Movies.Include(m => m.MovieTags).ThenInclude(mt => mt.Tag).SingleAsync(m => m.Id == movieId);
            Assert.Equal("Drama", Assert.Single(saved.MovieTags).Tag.Name);
            Assert.Equal(NfoDriftKind.JavbuddyChanged, saved.NfoDriftKind);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("<runtime>0</runtime>")]
    [InlineData("<runtime>-1</runtime>")]
    public async Task ImportMovieNfoAsync_WithNoRuntimeInNfo_FillsItFromTheProbedDuration(string runtime)
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("SNIS-133");
        var nfo = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><movie><title>SNIS-133</title>" + runtime + "</movie>";
        await File.WriteAllTextAsync(Path.Combine(folder, "SNIS-133.nfo"), nfo);

        var movieId = (await factory.AddAsync(new Movie { Code = "SNIS-133", Status = MovieStatus.Got, MediaDurationSeconds = 5400 })).Id;

        Assert.True((await service.ImportMovieNfoAsync(movieId, nfo)).Success);

        using var check = factory.CreateDbContext();
        var movie = await check.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal(90, movie.MetaRuntimeMinutes);
        if (runtime != "") Assert.Null(movie.NfoConflictDetails);
    }

    [Fact]
    public async Task ImportMovieNfoAsync_WithMissingNfoInvalidXmlOrUnknownMovie_FailsWithoutChanges()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        Assert.False((await service.ImportMovieNfoAsync(9999, "<movie/>")).Success);

        var folder = root.AddMovieFolder("SNIS-131");
        var movieId = (await factory.AddAsync(new Movie { Code = "SNIS-131", Status = MovieStatus.Got, MetaTitle = "Keep" })).Id;

        Assert.False((await service.ImportMovieNfoAsync(movieId, "<movie/>")).Success);

        await File.WriteAllTextAsync(Path.Combine(folder, "SNIS-131.nfo"), "<<<invalid");
        var invalid = await service.ImportMovieNfoAsync(movieId, "<<<invalid");
        Assert.False(invalid.Success);
        Assert.False(invalid.FileChanged);

        using var check = factory.CreateDbContext();
        Assert.Equal("Keep", (await check.Movies.SingleAsync(m => m.Id == movieId)).MetaTitle);
    }

    [Fact]
    public async Task ResolveMovieNfoConflictAsync_WithInvalidXml_ReturnsFalseAndDoesNotModifyDiskOrDb()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("SNIS-128");
        var nfoPath = Path.Combine(folder, "SNIS-128.nfo");
        var nfo = "<movie><name>Yua Mikami</name>";
        await File.WriteAllTextAsync(nfoPath, nfo);

        var movie = new Movie { Code = "SNIS-128", Status = MovieStatus.Got, NfoDriftKind = NfoDriftKind.ExternalEdit, NfoConflictDetails = "Conflict" };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var result = await service.ResolveMovieNfoConflictAsync(movieId, nfo, "<<<invalid xml>>>");
        Assert.False(result.Success);

        var proposed = await service.GenerateProposedNfoAsync(movieId);
        Assert.Null(proposed);

        // Disk unchanged
        var diskXml = await File.ReadAllTextAsync(nfoPath);
        Assert.Equal(nfo, diskXml);

        // DB unchanged
        using (var db = factory.CreateDbContext())
        {
            var savedMovie = await db.Movies.FindAsync(movieId);
            Assert.NotNull(savedMovie);
            Assert.NotEqual(NfoDriftKind.None, savedMovie.NfoDriftKind);
        }
    }

    [Fact]
    public async Task DetectAllMovieConflictsAsync_FlagsConflictingGotMovies()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder1 = root.AddMovieFolder("CONF-001");
        await File.WriteAllTextAsync(Path.Combine(folder1, "CONF-001.nfo"), "<movie><actor><name>Old Name</name></actor></movie>");

        var folder2 = root.AddMovieFolder("CONF-002");
        await File.WriteAllTextAsync(Path.Combine(folder2, "CONF-002.nfo"), "<movie><actor><name>Canonical Name</name></actor></movie>");

        using (var db = factory.CreateDbContext())
        {
            var a1 = new Actor { FirstName = "Name", LastName = "Canonical" };
            a1.Aliases.Add(new ActorAlias { Name = "Old Name" });
            db.Actors.Add(a1);

            var m1 = new Movie { Code = "CONF-001", Status = MovieStatus.Got };
            var m2 = new Movie { Code = "CONF-002", Status = MovieStatus.Got };
            db.Movies.AddRange(m1, m2);
            db.SaveChanges();

            db.MovieActors.AddRange(
                new MovieActor { MovieId = m1.Id, ActorId = a1.Id },
                new MovieActor { MovieId = m2.Id, ActorId = a1.Id });
            db.SaveChanges();
        }

        var batchResult = await service.DetectAllMovieConflictsAsync();

        Assert.Equal(2, batchResult.TotalMoviesChecked);
        Assert.Equal(1, batchResult.ConflictsFoundCount);

        using (var db = factory.CreateDbContext())
        {
            var m1 = db.Movies.First(m => m.Code == "CONF-001");
            var m2 = db.Movies.First(m => m.Code == "CONF-002");
            Assert.NotEqual(NfoDriftKind.None, m1.NfoDriftKind);
            Assert.Equal(NfoDriftKind.None, m2.NfoDriftKind);
        }
    }

    [Fact]
    public async Task Rescan_WhenActorRenamedInJavbuddy_PreservesAuthoritativeJavbuddyCastAndFlagsConflict()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());
        var actorService = TestServices.ActorService(factory);

        var folder = root.AddMovieFolder("REN-001");
        var nfoPath = Path.Combine(folder, "REN-001.nfo");
        var originalXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>Authoritative Movie</title>
              <actor>
                <name>Hatano Yui</name>
              </actor>
            </movie>
            """;
        await File.WriteAllTextAsync(nfoPath, originalXml);
        var initialWriteUtc = File.GetLastWriteTimeUtc(nfoPath);

        int actorId;
        int movieId;
        using (var db = factory.CreateDbContext())
        {
            var actor = new Actor { FirstName = "Yui", LastName = "Hatano" };
            db.Actors.Add(actor);
            db.SaveChanges();
            actorId = actor.Id;

            var movie = new Movie
            {
                Code = "REN-001",
                MetaTitle = "Authoritative Movie",
                MetaActresses = "Hatano Yui",
                MetaSourceName = "Local",
                Status = MovieStatus.Got,
                MediaNfoLastWriteUtc = initialWriteUtc
            };
            db.Movies.Add(movie);
            db.SaveChanges();
            movieId = movie.Id;

            db.MovieActors.Add(new MovieActor { MovieId = movieId, ActorId = actorId });
            db.SaveChanges();
        }

        // 1. Rename actor in Javbuddy
        var updateResult = await actorService.UpdateAsync(new ActorUpdateModel
        {
            Id = actorId,
            FirstName = "Yui",
            LastName = "UpdatedHatano"
        });
        Assert.True(updateResult.Success);

        // Verify Javbuddy updated the movie cast and preserved the alias
        using (var db = factory.CreateDbContext())
        {
            var movie = db.Movies.Single(m => m.Id == movieId);
            Assert.Equal("UpdatedHatano Yui", movie.MetaActresses);

            var actor = db.Actors.Include(a => a.Aliases).Single(a => a.Id == actorId);
            Assert.Equal("UpdatedHatano Yui", actor.DisplayName);
            Assert.Contains(actor.Aliases, a => a.Name == "Hatano Yui");
        }

        // Simulate nfo file write time having moved or being checked during rescan
        File.SetLastWriteTimeUtc(nfoPath, DateTime.UtcNow);

        // 2. Rescan: RefreshFolderStateAsync must NOT overwrite Javbuddy's MetaActresses
        var refreshResult = await client.RefreshFolderStateAsync(movieId);
        Assert.True(refreshResult.Success);

        using (var db = factory.CreateDbContext())
        {
            var movie = db.Movies.Single(m => m.Id == movieId);
            Assert.Equal("UpdatedHatano Yui", movie.MetaActresses);
        }

        // 3. Rescan: Detect conflicts
        var conflictResult = await service.CheckMovieNfoConflictAsync(movieId);
        Assert.True(conflictResult.HasConflict);
        Assert.Contains("Hatano Yui", conflictResult.ConflictDetails);
        Assert.Contains("UpdatedHatano Yui", conflictResult.ConflictDetails);

        using (var db = factory.CreateDbContext())
        {
            var movie = db.Movies.Single(m => m.Id == movieId);
            Assert.NotEqual(NfoDriftKind.None, movie.NfoDriftKind);
            Assert.NotNull(movie.NfoConflictDetails);
        }

        // 4. Update .nfo pushes Javbuddy's authoritative data to disk and clears the conflict
        var syncResult = await service.SyncActorAsync(actorId);
        Assert.Equal(1, syncResult.UpdatedCount);

        var updatedXml = await File.ReadAllTextAsync(nfoPath);
        Assert.Contains("<name>UpdatedHatano Yui</name>", updatedXml);
        Assert.DoesNotContain("<name>Hatano Yui</name>", updatedXml);

        using (var db = factory.CreateDbContext())
        {
            var movie = db.Movies.Single(m => m.Id == movieId);
            Assert.Equal(NfoDriftKind.None, movie.NfoDriftKind);
            Assert.Null(movie.NfoConflictDetails);
        }
    }

    [Fact]
    public async Task GenerateProposedNfoAsync_ReplacesDisambiguatedActorName_RatherThanAppendingDuplicate()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("SSNI-999");
        var nfoPath = Path.Combine(folder, "SSNI-999.nfo");
        var nfo = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>SSNI-999</title>
              <actor>
                <name>Hashimoto Arina2</name>
                <thumb>https://pics.r18.com/mono/actjpgs/hasimoto_arina.jpg</thumb>
                <role>Actress</role>
              </actor>
            </movie>
            """;
        await File.WriteAllTextAsync(nfoPath, nfo);

        int movieId;
        using (var db = factory.CreateDbContext())
        {
            var actor = new Actor { FirstName = "Arina", LastName = "Hashimoto" };
            db.Actors.Add(actor);
            var movie = new Movie { Code = "SSNI-999", Status = MovieStatus.Got };
            db.Movies.Add(movie);
            db.SaveChanges();
            movieId = movie.Id;
            db.MovieActors.Add(new MovieActor { MovieId = movieId, ActorId = actor.Id });
            db.SaveChanges();
        }

        var conflictCheck = await service.CheckMovieNfoConflictAsync(movieId);
        Assert.True(conflictCheck.HasConflict);
        Assert.Contains("Hashimoto Arina2", conflictCheck.ConflictDetails);
        Assert.Contains("Hashimoto Arina", conflictCheck.ConflictDetails);

        var proposed = await service.GenerateProposedNfoAsync(movieId);
        Assert.NotNull(proposed);
        Assert.Contains("<name>Hashimoto Arina</name>", proposed);
        Assert.DoesNotContain("<name>Hashimoto Arina2</name>", proposed);
        Assert.Contains("<thumb>https://pics.r18.com/mono/actjpgs/hasimoto_arina.jpg</thumb>", proposed);
        Assert.Contains("<role>Actress</role>", proposed);

        // Verify only 1 actor element exists in the proposed XML
        var doc = System.Xml.Linq.XDocument.Parse(proposed);
        Assert.Single(doc.Root!.Elements("actor"));
    }

    [Theory]
    [InlineData("Hashimoto Arina2")]
    [InlineData("Hashimoto Arina 2")]
    [InlineData("Hashimoto Arina (2)")]
    [InlineData("Hashimoto Arina_2")]
    [InlineData("Hashimoto Arina #2")]
    [InlineData("Hashimoto Arina（2）")]
    public void Matches_RecognizesDisambiguationSuffixes(string nfoName)
    {
        var matcher = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Hashimoto Arina", "HashimotoArina" };
        Assert.True(NfoActorMatching.Matches(nfoName, matcher));
    }

    [Fact]
    public void FindMatchingActorElements_SingleActorFallback_UsesTheOnlyOnDiskActor()
    {
        var root = System.Xml.Linq.XElement.Parse("<movie><actor><name>Unmatched Name</name></actor></movie>");
        var matcher = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Canonical Name" };

        var matching = NfoActorMatching.FindMatchingActorElements(root, matcher, linkedActorCount: 1);

        Assert.Single(matching);
        Assert.Equal("Unmatched Name", matching[0].Element("name")?.Value);
    }

    [Fact]
    public async Task CheckMovieNfoConflictAsync_DetectsFieldLevelDrift_ForEveryNonActorField()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("FLD-001");
        var nfo = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>Old Title</title>
              <originaltitle>Old Original</originaltitle>
              <plot>Old plot.</plot>
              <director>Old Director</director>
              <maker>Old Studio</maker>
              <label>Old Label</label>
              <set><name>Old Series</name></set>
              <premiered>2020-01-01</premiered>
              <ratings><rating><value>4.00</value></rating></ratings>
              <votes>10</votes>
              <runtime>100</runtime>
              <genre>Drama</genre>
              <genre>Comedy</genre>
            </movie>
            """;
        await File.WriteAllTextAsync(Path.Combine(folder, "FLD-001.nfo"), nfo);

        int movieId;
        using (var db = factory.CreateDbContext())
        {
            var movie = new Movie
            {
                Code = "FLD-001",
                Status = MovieStatus.Got,
                MetaTitle = "New Title",
                MetaOriginalTitle = "New Original",
                MetaDescription = "New plot.",
                MetaDirector = "New Director",
                MetaStudio = "New Studio",
                MetaLabel = "New Label",
                MetaSeries = "New Series",
                MetaReleaseDate = new DateTime(2021, 6, 15),
                MetaRatingScore = 4.5,
                MetaRatingVotes = 20,
                MetaRuntimeMinutes = 110
            };
            db.Movies.Add(movie);
            db.SaveChanges();
            AddGenreTags(db, movie, "Drama", "Romance");
            movieId = movie.Id;
        }

        var result = await service.CheckMovieNfoConflictAsync(movieId);

        Assert.True(result.HasConflict);
        Assert.NotNull(result.ConflictDetails);
        Assert.Contains("Title: .nfo has 'Old Title', canonical is 'New Title'", result.ConflictDetails);
        Assert.Contains("Original title: .nfo has 'Old Original', canonical is 'New Original'", result.ConflictDetails);
        Assert.Contains("Plot: .nfo has 'Old plot.', canonical is 'New plot.'", result.ConflictDetails);
        Assert.Contains("Director: .nfo has 'Old Director', canonical is 'New Director'", result.ConflictDetails);
        Assert.Contains("Studio: .nfo has 'Old Studio', canonical is 'New Studio'", result.ConflictDetails);
        Assert.Contains("Label: .nfo has 'Old Label', canonical is 'New Label'", result.ConflictDetails);
        Assert.Contains("Series: .nfo has 'Old Series', canonical is 'New Series'", result.ConflictDetails);
        Assert.Contains("Release date: .nfo has '2020-01-01', canonical is '2021-06-15'", result.ConflictDetails);
        Assert.Contains("Rating: .nfo has '4', canonical is '4.5'", result.ConflictDetails);
        Assert.Contains("Rating votes: .nfo has '10', canonical is '20'", result.ConflictDetails);
        Assert.Contains("Runtime: .nfo has '100' minutes, canonical is '110' minutes", result.ConflictDetails);
        Assert.Contains("Genres:", result.ConflictDetails);
    }

    [Fact]
    public async Task CheckMovieNfoConflictAsync_MatchingFields_NoConflict()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("FLD-002");
        var nfo = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>Same Title</title>
              <genre>Drama</genre>
              <genre>Comedy</genre>
            </movie>
            """;
        await File.WriteAllTextAsync(Path.Combine(folder, "FLD-002.nfo"), nfo);

        int movieId;
        using (var db = factory.CreateDbContext())
        {
            var movie = new Movie
            {
                Code = "FLD-002",
                Status = MovieStatus.Got,
                MetaTitle = "Same Title"
            };
            db.Movies.Add(movie);
            db.SaveChanges();
            AddGenreTags(db, movie, "Comedy", "Drama");
            movieId = movie.Id;
        }

        var result = await service.CheckMovieNfoConflictAsync(movieId);

        Assert.False(result.HasConflict);
        Assert.Null(result.ConflictDetails);
    }

    [Fact]
    public async Task CheckMovieNfoConflictAsync_FieldEmptyOnOneSide_NoConflict()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        // The .nfo has a <plot>/<director>; Javbuddy has no value for either yet.
        var folder = root.AddMovieFolder("FLD-003");
        var nfo = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>Only Title</title>
              <plot>Only plot</plot>
              <director>Only director</director>
            </movie>
            """;
        await File.WriteAllTextAsync(Path.Combine(folder, "FLD-003.nfo"), nfo);

        var movie = new Movie
        {
            Code = "FLD-003",
            Status = MovieStatus.Got
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var result = await service.CheckMovieNfoConflictAsync(movieId);

        Assert.False(result.HasConflict);
        Assert.Null(result.ConflictDetails);
    }

    [Fact]
    public async Task GenerateProposedNfoAsync_ReconcilesScalarFieldAndGenres()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("FLD-004");
        var nfoPath = Path.Combine(folder, "FLD-004.nfo");
        var nfo = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>Old Title</title>
              <genre>Drama</genre>
              <genre>Comedy</genre>
            </movie>
            """;
        await File.WriteAllTextAsync(nfoPath, nfo);

        int movieId;
        using (var db = factory.CreateDbContext())
        {
            var movie = new Movie
            {
                Code = "FLD-004",
                Status = MovieStatus.Got,
                MetaTitle = "New Title",
                NfoDriftKind = NfoDriftKind.ExternalEdit,
                NfoConflictDetails = "Conflict"
            };
            db.Movies.Add(movie);
            db.SaveChanges();
            // Tags added out of alphabetical order deliberately — see the sort assertion below.
            AddGenreTags(db, movie, "Romance", "Action", "Comedy");
            movieId = movie.Id;
        }

        var proposed = await service.GenerateProposedNfoAsync(movieId);

        Assert.NotNull(proposed);
        var proposedDoc = System.Xml.Linq.XDocument.Parse(proposed);
        Assert.Equal("New Title", proposedDoc.Root!.Element("title")?.Value);
        // Tags were added in "Romance, Action, Comedy" order (not alphabetical) — the written
        // <genre> elements must still come out in deterministic sorted order regardless.
        Assert.Equal(
            new[] { "Action", "Comedy", "Romance" },
            proposedDoc.Root!.Elements("genre").Select(e => e.Value).ToArray());

        // On-disk file untouched.
        var diskXml = await File.ReadAllTextAsync(nfoPath);
        Assert.Contains("<title>Old Title</title>", diskXml);
    }

    [Fact]
    public async Task CheckMovieNfoConflictAsync_TagNameContainingComma_MatchesSingleNfoGenre_NoFalseConflict()
    {
        // A canonical Tag name that itself contains a comma (e.g. "Nasty, hardcore") must compare
        // as one genre against a single matching <genre> element, not get split into "Nasty" and
        // "hardcore" pieces the way re-parsing MetaGenres's own comma-joined text would.
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("FLD-005");
        var nfo = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>Same Title</title>
              <genre>Nasty, hardcore</genre>
            </movie>
            """;
        await File.WriteAllTextAsync(Path.Combine(folder, "FLD-005.nfo"), nfo);

        int movieId;
        using (var db = factory.CreateDbContext())
        {
            var movie = new Movie { Code = "FLD-005", Status = MovieStatus.Got, MetaTitle = "Same Title" };
            db.Movies.Add(movie);
            db.SaveChanges();
            AddGenreTags(db, movie, "Nasty, hardcore");
            movieId = movie.Id;
        }

        var result = await service.CheckMovieNfoConflictAsync(movieId);

        Assert.False(result.HasConflict);
        Assert.Null(result.ConflictDetails);
    }

    [Fact]
    public async Task GenerateProposedNfoAsync_TagNameContainingComma_WritesAsOneGenreElement()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("FLD-006");
        var nfoPath = Path.Combine(folder, "FLD-006.nfo");
        var nfo = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>Same Title</title>
              <genre>Stale</genre>
            </movie>
            """;
        await File.WriteAllTextAsync(nfoPath, nfo);

        int movieId;
        using (var db = factory.CreateDbContext())
        {
            var movie = new Movie { Code = "FLD-006", Status = MovieStatus.Got, MetaTitle = "Same Title" };
            db.Movies.Add(movie);
            db.SaveChanges();
            AddGenreTags(db, movie, "Nasty, hardcore", "VR");
            movieId = movie.Id;
        }

        var proposed = await service.GenerateProposedNfoAsync(movieId);

        Assert.NotNull(proposed);
        var proposedDoc = System.Xml.Linq.XDocument.Parse(proposed);
        Assert.Equal(
            new[] { "Nasty, hardcore", "VR" },
            proposedDoc.Root!.Elements("genre").Select(e => e.Value).ToArray());
    }

    [Fact]
    public async Task GenerateProposedNfoAsync_HierarchicalTag_OutputsDualGenreElements()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("FLD-007");
        var nfoPath = Path.Combine(folder, "FLD-007.nfo");
        var nfo = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <title>Same Title</title>
              <genre>Stale</genre>
            </movie>
            """;
        await File.WriteAllTextAsync(nfoPath, nfo);

        int movieId;
        using (var db = factory.CreateDbContext())
        {
            var parentTag = new Tag { Name = "Cosplay" };
            var childTag = new Tag { Name = "ram", ParentTag = parentTag };
            db.Tags.AddRange(parentTag, childTag);
            db.SaveChanges();

            var movie = new Movie { Code = "FLD-007", Status = MovieStatus.Got, MetaTitle = "Same Title" };
            db.Movies.Add(movie);
            db.SaveChanges();

            db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = childTag.Id });
            db.SaveChanges();
            movieId = movie.Id;
        }

        var proposed = await service.GenerateProposedNfoAsync(movieId);

        Assert.NotNull(proposed);
        var proposedDoc = System.Xml.Linq.XDocument.Parse(proposed);
        Assert.Equal(
            new[] { "Cosplay", "Cosplay##ram" },
            proposedDoc.Root!.Elements("genre").Select(e => e.Value).ToArray());
    }

    [Fact]
    public async Task GenerateProposedNfoAsync_ReconcilesReleaseDateAndRuntime()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("FLD-005");
        var nfoPath = Path.Combine(folder, "FLD-005.nfo");
        var nfo = """
            <?xml version="1.0" encoding="UTF-8"?>
            <movie>
              <releasedate>2020-01-01</releasedate>
              <runtime>90</runtime>
            </movie>
            """;
        await File.WriteAllTextAsync(nfoPath, nfo);

        var movie = new Movie
        {
            Code = "FLD-005",
            Status = MovieStatus.Got,
            MetaReleaseDate = new DateTime(2024, 6, 15),
            MetaRuntimeMinutes = 118,
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var proposed = await service.GenerateProposedNfoAsync(movieId);

        Assert.NotNull(proposed);
        var proposedDoc = XDocument.Parse(proposed);
        Assert.Equal("2024-06-15", proposedDoc.Root!.Element("releasedate")?.Value);
        Assert.Equal("118", proposedDoc.Root!.Element("runtime")?.Value);

        // On-disk file untouched — GenerateProposedNfoAsync only ever seeds a diff preview.
        var diskXml = await File.ReadAllTextAsync(nfoPath);
        Assert.Contains("<runtime>90</runtime>", diskXml);
    }

    [Fact]
    public async Task GenerateProposedNfoAsync_CreatesMissingReleaseDateAndRuntimeElements()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("FLD-006");
        var nfoPath = Path.Combine(folder, "FLD-006.nfo");
        await File.WriteAllTextAsync(nfoPath, "<movie><title>T</title></movie>");

        var movie = new Movie
        {
            Code = "FLD-006",
            Status = MovieStatus.Got,
            MetaReleaseDate = new DateTime(2024, 6, 15),
            MetaRuntimeMinutes = 118,
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var proposed = await service.GenerateProposedNfoAsync(movieId);

        Assert.NotNull(proposed);
        var proposedDoc = XDocument.Parse(proposed);
        Assert.Equal("2024-06-15", proposedDoc.Root!.Element("releasedate")?.Value);
        Assert.Equal("118", proposedDoc.Root!.Element("runtime")?.Value);
    }

    [Fact]
    public async Task CheckMovieNfoConflictAsync_ScalarFieldDiffers_FlagsConflict_WithoutWritingToDisk()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        // The metadata editor modal never writes to the .nfo directly — Save only updates
        // the DB, so even a field whose .nfo element already has *some* value must still be
        // flagged here (nothing will silently fix this by writing the new value in).
        var folder = root.AddMovieFolder("STR-001");
        var nfoPath = Path.Combine(folder, "STR-001.nfo");
        await File.WriteAllTextAsync(nfoPath, "<movie><studio>Old Studio</studio></movie>");
        var originalXml = await File.ReadAllTextAsync(nfoPath);

        var movieId = (await factory.AddAsync(new Movie { Code = "STR-001", Status = MovieStatus.Got, MetaStudio = "New Studio" })).Id;

        var result = await service.CheckMovieNfoConflictAsync(movieId);

        Assert.True(result.HasConflict);
        Assert.Contains("Studio: .nfo has 'Old Studio', canonical is 'New Studio'", result.ConflictDetails);
        Assert.Equal(originalXml, await File.ReadAllTextAsync(nfoPath));

        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.NotEqual(NfoDriftKind.None, reloaded.NfoDriftKind);
        Assert.Null(reloaded.MediaNfoLastWriteUtc);
    }

    [Fact]
    public async Task CheckMovieNfoConflictAsync_ElementPresentButBlank_FlagsConflict()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("STR-002");
        await File.WriteAllTextAsync(Path.Combine(folder, "STR-002.nfo"), "<movie><director></director></movie>");

        var movieId = (await factory.AddAsync(new Movie { Code = "STR-002", Status = MovieStatus.Got, MetaDirector = "New Director" })).Id;

        var result = await service.CheckMovieNfoConflictAsync(movieId);

        Assert.True(result.HasConflict);
        Assert.Contains("Director: .nfo has '(none)', canonical is 'New Director'", result.ConflictDetails);
    }

    [Fact]
    public async Task CheckMovieNfoConflictAsync_NoElementAtAll_FlagsConflict()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("STR-003");
        await File.WriteAllTextAsync(Path.Combine(folder, "STR-003.nfo"), "<movie><title>T</title></movie>");

        var movieId = (await factory.AddAsync(new Movie { Code = "STR-003", Status = MovieStatus.Got, MetaLabel = "New Label" })).Id;

        var result = await service.CheckMovieNfoConflictAsync(movieId);

        Assert.True(result.HasConflict);
        Assert.Contains("Label: .nfo has '(none)', canonical is 'New Label'", result.ConflictDetails);
    }

    [Fact]
    public async Task CheckMovieNfoConflictAsync_ReleaseDateAndRuntimeMissingFromNfo_FlagConflict()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("STR-004");
        await File.WriteAllTextAsync(Path.Combine(folder, "STR-004.nfo"), "<movie><title>T</title></movie>");

        var movie = new Movie
        {
            Code = "STR-004",
            Status = MovieStatus.Got,
            MetaReleaseDate = new DateTime(2024, 6, 1),
            MetaRuntimeMinutes = 105,
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var result = await service.CheckMovieNfoConflictAsync(movieId);

        Assert.True(result.HasConflict);
        Assert.Contains("Release date: .nfo has '(none)', canonical is '2024-06-01'", result.ConflictDetails);
        Assert.Contains("Runtime: .nfo has '(none)' minutes, canonical is '105' minutes", result.ConflictDetails);
    }

    [Fact]
    public async Task CheckMovieNfoConflictAsync_ValuesAlreadyMatch_NoConflict()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("STR-005");
        await File.WriteAllTextAsync(Path.Combine(folder, "STR-005.nfo"), "<movie><label>Matching</label></movie>");

        var movieId = (await factory.AddAsync(new Movie { Code = "STR-005", Status = MovieStatus.Got, MetaLabel = "Matching" })).Id;

        var result = await service.CheckMovieNfoConflictAsync(movieId);

        Assert.False(result.HasConflict);
        await using var verifyDb = await factory.CreateDbContextAsync();
        var reloaded = await verifyDb.Movies.SingleAsync(m => m.Id == movieId);
        Assert.Equal(NfoDriftKind.None, reloaded.NfoDriftKind);
    }

    [Fact]
    public async Task CheckMovieNfoConflictAsync_RatingDriftWithNoNfoElement_IsNotFlagged()
    {
        // Rating/rating votes aren't editable through the metadata editor modal and the sync never
        // writes them, so a missing <rating> must not be drift — otherwise every movie whose .nfo
        // simply doesn't carry one would show a conflict nothing can resolve.
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("STR-006");
        await File.WriteAllTextAsync(Path.Combine(folder, "STR-006.nfo"), "<movie><title>T</title></movie>");

        var movieId = (await factory.AddAsync(new Movie { Code = "STR-006", Status = MovieStatus.Got, MetaRatingScore = 4.5, MetaRatingVotes = 20 })).Id;

        var result = await service.CheckMovieNfoConflictAsync(movieId);

        Assert.False(result.HasConflict);
    }

    [Fact]
    public async Task CheckMovieNfoConflictAsync_MissingMovieStatus_NoOp()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("STR-007");
        await File.WriteAllTextAsync(Path.Combine(folder, "STR-007.nfo"), "<movie><label></label></movie>");

        var movieId = (await factory.AddAsync(new Movie { Code = "STR-007", Status = MovieStatus.Missing, MetaLabel = "New Label" })).Id;

        var result = await service.CheckMovieNfoConflictAsync(movieId);

        Assert.False(result.HasConflict);
    }

    [Fact]
    public async Task CheckMovieNfoConflictAsync_NoLocalNfo_NoOp()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var movieId = (await factory.AddAsync(new Movie { Code = "STR-008", Status = MovieStatus.Got, MetaLabel = "New Label" })).Id;

        var result = await service.CheckMovieNfoConflictAsync(movieId);

        Assert.False(result.HasConflict);
    }

    [Fact]
    public async Task SyncMovieMetadataToNfoAsync_UpdatesExistingElementFromMovie()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("SYN-001");
        var nfoPath = Path.Combine(folder, "SYN-001.nfo");
        await File.WriteAllTextAsync(nfoPath, "<movie><title>Old Title</title><director></director></movie>");

        var movieId = (await factory.AddAsync(new Movie { Code = "SYN-001", Status = MovieStatus.Got, MetaTitle = "New Title", MetaDirector = "New Director" })).Id;

        var wrote = await service.SyncMovieMetadataToNfoAsync(movieId);

        Assert.True(wrote);
        var nfoXml = await File.ReadAllTextAsync(nfoPath);
        Assert.Contains("<title>New Title</title>", nfoXml);
        // <director> exists but was blank on disk — it is filled in place.
        Assert.Contains("<director>New Director</director>", nfoXml);
        Assert.Equal([(NfoWriteTrigger.MetadataSync, "<movie><title>Old Title</title><director></director></movie>")], NfoHistory(factory, "SYN-001"));

        using var verifyDb = factory.CreateDbContext();
        var reloaded = verifyDb.Movies.Single(m => m.Id == movieId);
        Assert.Equal(File.GetLastWriteTimeUtc(nfoPath), reloaded.MediaNfoLastWriteUtc);
    }

    [Fact]
    public async Task SyncRuntimeToNfoAsync_WritesOnlyTheRuntime()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var service = new NfoSyncService(factory, CreateClientFor(factory, root), NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());
        var nfoPath = Path.Combine(root.AddMovieFolder("SYN-009"), "SYN-009.nfo");
        await File.WriteAllTextAsync(nfoPath, "<movie><title>Edited by hand</title><runtime>120</runtime></movie>");
        using var db = factory.CreateDbContext();
        var movie = new Movie { Code = "SYN-009", Status = MovieStatus.Got, MetaTitle = "Title", MetaRuntimeMinutes = 80 };
        db.Movies.Add(movie);
        db.SaveChanges();

        Assert.True(await service.SyncRuntimeToNfoAsync(movie.Id, 80));

        var nfoXml = await File.ReadAllTextAsync(nfoPath);
        Assert.Contains("<runtime>80</runtime>", nfoXml);
        Assert.Contains("<title>Edited by hand</title>", nfoXml);
        using var verifyDb = factory.CreateDbContext();
        var details = verifyDb.Movies.Single().NfoConflictDetails;
        Assert.Contains("Title", details);
        Assert.DoesNotContain("Runtime", details);
    }

    [Theory]
    [InlineData("<movie><runtime>120</runtime></movie>", "<runtime>80</runtime>")]
    [InlineData("<movie><title>T</title></movie>", null)]
    [InlineData("<movie><runtime>0</runtime></movie>", null)]
    public async Task SyncRuntimeToNfoAsync_MovieWithoutARuntime_ReplacesOnlyOneTheFileHas(string before, string? expected)
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var service = new NfoSyncService(factory, CreateClientFor(factory, root), NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());
        var nfoPath = Path.Combine(root.AddMovieFolder("SYN-010"), "SYN-010.nfo");
        await File.WriteAllTextAsync(nfoPath, before);
        using var db = factory.CreateDbContext();
        var movie = new Movie { Code = "SYN-010", Status = MovieStatus.Got };
        db.Movies.Add(movie);
        db.SaveChanges();

        Assert.Equal(expected is not null, await service.SyncRuntimeToNfoAsync(movie.Id, 80));

        var after = await File.ReadAllTextAsync(nfoPath);
        if (expected is null) Assert.Equal(before, after);
        else Assert.Contains(expected, after);
    }

    [Fact]
    public async Task SyncMovieMetadataToNfoAsync_TitleLessNfo_GetsTheTitleWritten()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("SYN-002");
        var nfoPath = Path.Combine(folder, "SYN-002.nfo");
        await File.WriteAllTextAsync(nfoPath, "<movie><id>SYN-002</id><plot>P</plot></movie>");

        var movieId = (await factory.AddAsync(new Movie { Code = "SYN-002", Status = MovieStatus.Got, MetaTitle = "Added Title" })).Id;

        Assert.True(await service.SyncMovieMetadataToNfoAsync(movieId));
        Assert.Contains("<title>Added Title</title>", await File.ReadAllTextAsync(nfoPath));

        // The title is now on disk, so a second sync has nothing left to write.
        Assert.False(await service.SyncMovieMetadataToNfoAsync(movieId));
    }

    [Fact]
    public async Task SyncMovieMetadataToNfoAsync_NoLocalNfo_ReturnsFalse()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var movieId = (await factory.AddAsync(new Movie { Code = "SYN-002", Status = MovieStatus.Missing, MetaTitle = "New Title" })).Id;

        var wrote = await service.SyncMovieMetadataToNfoAsync(movieId);

        Assert.False(wrote);
    }

    [Fact]
    public async Task SyncMovieMetadataToNfoAsync_NothingChanged_ReturnsFalseAndLeavesFileUntouched()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var folder = root.AddMovieFolder("SYN-003");
        var nfoPath = Path.Combine(folder, "SYN-003.nfo");
        await File.WriteAllTextAsync(nfoPath, "<movie><title>Same Title</title></movie>");
        var originalXml = await File.ReadAllTextAsync(nfoPath);

        var movieId = (await factory.AddAsync(new Movie { Code = "SYN-003", Status = MovieStatus.Got, MetaTitle = "Same Title" })).Id;

        var wrote = await service.SyncMovieMetadataToNfoAsync(movieId);

        Assert.False(wrote);
        Assert.Equal(originalXml, await File.ReadAllTextAsync(nfoPath));
        Assert.Empty(NfoHistory(factory, "SYN-003"));
    }

    [Fact]
    public async Task SyncMovieMetadataToNfoAsync_PreservesUnrelatedActorConflict()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        // ApplyFieldUpdates only ever touches the scalar descriptive fields — a pre-existing actor
        // mismatch is untouched by the title write below, but the recheck afterward must still
        // surface it rather than silently drop it.
        var folder = root.AddMovieFolder("SYN-004");
        var nfoPath = Path.Combine(folder, "SYN-004.nfo");
        await File.WriteAllTextAsync(nfoPath, "<movie><title>Old Title</title><actor><name>Someone Else</name></actor></movie>");

        int movieId;
        using (var db = factory.CreateDbContext())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var movie = new Movie { Code = "SYN-004", Status = MovieStatus.Got, MetaTitle = "New Title", MetaActresses = "Mikami Yua" };
            db.AddRange(actor, movie);
            db.SaveChanges();
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
            db.SaveChanges();
            movieId = movie.Id;
        }

        var wrote = await service.SyncMovieMetadataToNfoAsync(movieId);

        Assert.True(wrote);
        var nfoXml = await File.ReadAllTextAsync(nfoPath);
        Assert.Contains("<title>New Title</title>", nfoXml);

        using var verifyDb = factory.CreateDbContext();
        var reloaded = verifyDb.Movies.Single(m => m.Id == movieId);
        Assert.NotEqual(NfoDriftKind.None, reloaded.NfoDriftKind);
        Assert.Contains("Someone Else", reloaded.NfoConflictDetails);
    }

    // ---- Baseline, direction and fast skip, through the real service + filesystem ----

    private static async Task<(NfoSyncService Service, TestLocalLibrary Client, int MovieId, string NfoPath)> SeedDriftMovieAsync(
        TestDbContextFactory factory, TempDirectory root, string title = "Title A", string nfoTitle = "Title A")
    {
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());
        var folder = root.AddMovieFolder("DRF-001");
        var nfoPath = Path.Combine(folder, "DRF-001.nfo");
        await File.WriteAllTextAsync(nfoPath, $"<movie><title>{nfoTitle}</title><plot>Plot A</plot><actor><name>Mikami Yua</name></actor></movie>");

        using var db = factory.CreateDbContext();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        actor.Aliases.Add(new ActorAlias { Name = "Yua Mikami" });
        db.Actors.Add(actor);
        var movie = new Movie { Code = "DRF-001", Status = MovieStatus.Got, MetaTitle = title, MetaDescription = "Plot A" };
        db.Movies.Add(movie);
        db.SaveChanges();
        db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
        db.SaveChanges();
        return (service, client, movie.Id, nfoPath);
    }

    /// <summary>The movie's stored .nfo generations, newest first.</summary>
    private static List<(NfoWriteTrigger Trigger, string Content)> NfoHistory(TestDbContextFactory factory, string code)
    {
        using var db = factory.CreateDbContext();
        return db.NfoGenerations
            .Where(g => g.Movie.Code == code)
            .OrderByDescending(g => g.Id)
            .AsEnumerable()
            .Select(g => (g.Trigger, g.Content))
            .ToList();
    }

    private static Movie Reload(TestDbContextFactory factory, int movieId)
    {
        using var db = factory.CreateDbContext();
        return db.Movies.Single(m => m.Id == movieId);
    }

    private static void UpdateMovie(TestDbContextFactory factory, int movieId, Action<Movie> update)
    {
        using var db = factory.CreateDbContext();
        update(db.Movies.Single(m => m.Id == movieId));
        db.SaveChanges();
    }

    [Fact]
    public async Task DriftCheck_JavbuddyEditAfterAgreement_IsJavbuddyChanged_WithoutReReadingTheUnchangedNfo()
    {
        if (OperatingSystem.IsWindows()) return;
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var (service, _, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root);

        Assert.False((await service.CheckMovieNfoConflictAsync(movieId)).HasConflict);
        var baselined = Reload(factory, movieId);
        Assert.NotNull(baselined.NfoBaselineJson);
        Assert.Equal(File.GetLastWriteTimeUtc(nfoPath), baselined.NfoBaselineLastWriteUtc);
        Assert.Equal(new FileInfo(nfoPath).Length, baselined.NfoBaselineSize);

        // Unreadable from here on: any attempt to re-read the unchanged file would surface as
        // Unreadable, so a correct direction proves the cached disk values were used.
        File.SetUnixFileMode(nfoPath, UnixFileMode.None);
        try
        {
            UpdateMovie(factory, movieId, m => m.MetaTitle = "Title B");

            var result = await service.CheckMovieNfoConflictAsync(movieId);

            Assert.True(result.HasConflict);
            var reloaded = Reload(factory, movieId);
            Assert.Equal(NfoDriftKind.JavbuddyChanged, reloaded.NfoDriftKind);
            Assert.Equal("[Javbuddy changed] Title: .nfo has 'Title A', canonical is 'Title B'", reloaded.NfoConflictDetails);
        }
        finally
        {
            File.SetUnixFileMode(nfoPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    public async Task DriftCheck_NfoEditedAfterAgreement_IsReParsedAndExternalEdit()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var (service, client, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root);
        await service.CheckMovieNfoConflictAsync(movieId);

        // A hand edit through Edit .nfo is still an edit to the file, not to Javbuddy's data.
        Assert.Equal(ConditionalNfoSaveResult.Saved, await client.SaveRawNfoIfUnchangedAsync("DRF-001", await File.ReadAllTextAsync(nfoPath), "<movie><title>Title C</title><plot>Plot A</plot><actor><name>Mikami Yua</name></actor></movie>"));
        await service.CheckMovieNfoConflictAsync(movieId);

        var reloaded = Reload(factory, movieId);
        Assert.Equal(NfoDriftKind.ExternalEdit, reloaded.NfoDriftKind);
        Assert.Equal("[External edit] Title: .nfo has 'Title C', canonical is 'Title A'", reloaded.NfoConflictDetails);
        Assert.Equal(File.GetLastWriteTimeUtc(nfoPath), reloaded.NfoBaselineLastWriteUtc);
    }

    [Fact]
    public async Task DetectAllMovieConflictsAsync_FirstCheckOfAnAlreadyDifferingMovie_IsExternalEdit()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var (service, _, movieId, _) = await SeedDriftMovieAsync(factory, root, title: "Title B", nfoTitle: "Title A");

        var result = await service.DetectAllMovieConflictsAsync();

        Assert.Equal(1, result.ConflictsFoundCount);
        Assert.Equal(NfoDriftKind.ExternalEdit, Reload(factory, movieId).NfoDriftKind);
    }

    [Fact]
    public async Task DriftCheck_InvalidXml_IsUnreadable_AndKeepsTheBaseline()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var (service, _, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root);
        await service.CheckMovieNfoConflictAsync(movieId);
        var baselineJson = Reload(factory, movieId).NfoBaselineJson;

        await File.WriteAllTextAsync(nfoPath, "<movie><title>broken");
        await service.CheckMovieNfoConflictAsync(movieId);

        var reloaded = Reload(factory, movieId);
        Assert.Equal(NfoDriftKind.Unreadable, reloaded.NfoDriftKind);
        Assert.StartsWith("Error reading .nfo:", reloaded.NfoConflictDetails);
        Assert.Equal(baselineJson, reloaded.NfoBaselineJson);
    }

    [Fact]
    public async Task SyncActorAsync_ReportsDriftThePartialWriteLeftBehind_AsJavbuddyChanged()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var (service, _, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root);
        await service.CheckMovieNfoConflictAsync(movieId);

        int actorId;
        // Javbuddy renames the actor and edits the title; SyncActorAsync only syncs the actor's name.
        using (var db = factory.CreateDbContext())
        {
            var actor = db.Actors.Single();
            actorId = actor.Id;
            actor.LastName = "Mikami2";
            db.ActorAliases.Add(new ActorAlias { ActorId = actor.Id, Name = "Mikami Yua" });
            db.Movies.Single(m => m.Id == movieId).MetaTitle = "Title B";
            db.SaveChanges();
        }

        var sync = await service.SyncActorAsync(actorId);

        Assert.Equal(1, sync.UpdatedCount);
        Assert.Contains("<name>Mikami2 Yua</name>", await File.ReadAllTextAsync(nfoPath));
        var reloaded = Reload(factory, movieId);
        Assert.Equal(NfoDriftKind.JavbuddyChanged, reloaded.NfoDriftKind);
        Assert.Equal("[Javbuddy changed] Title: .nfo has 'Title A', canonical is 'Title B'", reloaded.NfoConflictDetails);
        Assert.Equal(File.GetLastWriteTimeUtc(nfoPath), reloaded.NfoBaselineLastWriteUtc);
    }

    // ---- An edit made while Javbuddy writes (LIB-5) ----

    private const string OutsideEdit = "<outside>kept</outside>";

    /// <summary>Runs <paramref name="write"/> and swaps <paramref name="edited"/> in while it writes its temp file, so after
    /// it read the .nfo. Returns what the .nfo holds then.</summary>
    private static async Task<string> EditWhileWritingAsync(string nfoPath, string edited, Func<Task> write)
    {
        var folder = Path.GetDirectoryName(nfoPath)!;
        var staged = Path.Combine(Path.GetDirectoryName(folder)!, "edited");
        await File.WriteAllTextAsync(staged, edited);
        var running = Task.Run(write);
        SpinWait.SpinUntil(() => running.IsCompleted || Directory.EnumerateFiles(folder, "*.tmp").Any());
        File.Move(staged, nfoPath, overwrite: true);
        await running;
        Assert.Empty(Directory.EnumerateFiles(folder, "*.tmp"));
        return await File.ReadAllTextAsync(nfoPath);
    }

    // The padding makes the write take long enough to be overtaken.
    private static string PaddedNfo(string title, string actor, string extra = "") =>
        $"<movie><title>{title}</title><plot>Plot A</plot><actor><name>{actor}</name></actor>{extra}<padding>{new string('x', 4 * 1024 * 1024)}</padding></movie>";

    [Theory]
    [InlineData("actor")]
    [InlineData("metadata")]
    [InlineData("push")]
    public async Task Writes_KeepAnEditMadeAfterTheFileWasRead(string kind)
    {
        // On a slow machine the edit can land after the swap, which proves nothing: try again.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            using var factory = new TestDbContextFactory();
            using var root = new TempDirectory();
            var (service, _, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root);
            await service.CheckMovieNfoConflictAsync(movieId);
            await File.WriteAllTextAsync(nfoPath, PaddedNfo("Title A", "Mikami Yua"));
            int actorId;
            using (var db = factory.CreateDbContext())
            {
                var actor = db.Actors.Single();
                actorId = actor.Id;
                if (kind == "actor")
                {
                    actor.LastName = "Mikami2";
                    db.ActorAliases.Add(new ActorAlias { ActorId = actor.Id, Name = "Mikami Yua" });
                }
                else db.Movies.Single().MetaTitle = "Title B";
                db.SaveChanges();
            }
            await service.CheckMovieNfoConflictAsync(movieId);

            var after = await EditWhileWritingAsync(nfoPath, PaddedNfo("Title A", "Mikami Yua", OutsideEdit), async () =>
            {
                if (kind == "actor") Assert.Equal(1, (await service.SyncActorAsync(actorId)).UpdatedCount);
                else if (kind == "metadata") Assert.True(await service.SyncMovieMetadataToNfoAsync(movieId));
                else Assert.Equal(1, (await service.PushNfoDriftAsync([movieId], includeExternal: false)).Written);
            });

            Assert.Contains(OutsideEdit, after);
            if (after.Contains(kind == "actor" ? "<name>Mikami2 Yua</name>" : "<title>Title B</title>"))
            {
                Assert.Contains(OutsideEdit, NfoHistory(factory, "DRF-001")[0].Content);
                return;
            }
        }

        Assert.Fail("The edit never landed during a write.");
    }

    [Fact]
    public async Task PushNfoDriftAsync_AFieldEditedAfterTheFileWasRead_IsSkippedAsAnExternalEdit()
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            using var factory = new TestDbContextFactory();
            using var root = new TempDirectory();
            var (service, _, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root);
            await service.CheckMovieNfoConflictAsync(movieId);
            await File.WriteAllTextAsync(nfoPath, PaddedNfo("Title A", "Mikami Yua"));
            UpdateMovie(factory, movieId, m => m.MetaTitle = "Title B");
            await service.CheckMovieNfoConflictAsync(movieId);
            NfoDriftPushResult? result = null;

            var after = await EditWhileWritingAsync(nfoPath, PaddedNfo("Title C", "Mikami Yua"),
                async () => result = await service.PushNfoDriftAsync([movieId], includeExternal: false));

            Assert.Contains("<title>Title C</title>", after);
            if (result!.Written == 1) continue;
            Assert.Equal(new NfoDriftPushResult(Written: 0, SkippedExternal: 1, Failed: 0, StillDrifting: 0), result);
            Assert.Empty(NfoHistory(factory, "DRF-001"));
            Assert.Equal(NfoDriftKind.BothChanged, Reload(factory, movieId).NfoDriftKind);
            return;
        }

        Assert.Fail("The edit never landed during a write.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PushNfoDriftAsync_AFailedCheckBeforeTheRetry_FailsThatMovieOnly_UnlessCancelled(bool cancelled)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            using var factory = new TestDbContextFactory();
            using var root = new TempDirectory();
            var (service, client, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root);
            await File.WriteAllTextAsync(nfoPath, PaddedNfo("Title A", "Mikami Yua"));
            var otherPath = Path.Combine(root.AddMovieFolder("DRF-002"), "DRF-002.nfo");
            await File.WriteAllTextAsync(otherPath, "<movie><title>Title A</title></movie>");
            var otherId = (await factory.AddAsync(new Movie { Code = "DRF-002", Status = MovieStatus.Got, MetaTitle = "Title A" })).Id;
            foreach (var id in new[] { movieId, otherId })
            {
                await service.CheckMovieNfoConflictAsync(id);
                UpdateMovie(factory, id, m => m.MetaTitle = "Title B");
                await service.CheckMovieNfoConflictAsync(id);
            }

            // The first movie's .nfo is looked up by the push, then by the check before its retry.
            using var cts = new CancellationTokenSource();
            var lookups = 0;
            var store = Substitute.For<ILocalNfoStore>();
            store.ResolveNfoFilePathAsync("DRF-002", Arg.Any<CancellationToken>()).Returns(otherPath);
            store.ResolveNfoFilePathAsync("DRF-001", Arg.Any<CancellationToken>()).Returns(_ =>
            {
                if (++lookups == 1) return Task.FromResult<string?>(nfoPath);
                if (cancelled) cts.Cancel();
                cts.Token.ThrowIfCancellationRequested();
                throw new InvalidOperationException("the check failed");
            });
            var pushing = new NfoSyncService(factory, store, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());
            NfoDriftPushResult? result = null;
            Exception? error = null;

            var after = await EditWhileWritingAsync(nfoPath, PaddedNfo("Title C", "Mikami Yua"),
                async () => error = await Record.ExceptionAsync(async () => result = await pushing.PushNfoDriftAsync([movieId, otherId], includeExternal: false, ct: cts.Token)));

            Assert.Contains("<title>Title C</title>", after);
            if (lookups == 1) continue;
            if (cancelled)
            {
                Assert.IsAssignableFrom<OperationCanceledException>(error);
                return;
            }
            Assert.Null(error);
            Assert.Equal(new NfoDriftPushResult(Written: 1, SkippedExternal: 0, Failed: 1, StillDrifting: 0), result);
            Assert.Contains("<title>Title B</title>", await File.ReadAllTextAsync(otherPath));
            return;
        }

        Assert.Fail("The edit never landed during a write.");
    }

    // ---- Bulk push of Javbuddy metadata to drifting .nfo files ----

    [Fact]
    public async Task PushNfoDriftAsync_WritesJavbuddyChangedMovies_KeepingFormattingAndHistory()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var (service, _, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root);
        await File.WriteAllTextAsync(nfoPath, "<movie>\n  <title>Title A</title>\n  <plot>Plot A</plot>\n  <actor><name>Mikami Yua</name></actor>\n</movie>");
        await service.CheckMovieNfoConflictAsync(movieId);
        UpdateMovie(factory, movieId, m => m.MetaTitle = "Title B");
        await service.CheckMovieNfoConflictAsync(movieId);
        Assert.Equal(NfoDriftKind.JavbuddyChanged, Reload(factory, movieId).NfoDriftKind);

        var result = await service.PushNfoDriftAsync([movieId], includeExternal: false);

        Assert.Equal(new NfoDriftPushResult(Written: 1, SkippedExternal: 0, Failed: 0, StillDrifting: 0), result);
        Assert.Equal("<movie>\n  <title>Title B</title>\n  <plot>Plot A</plot>\n  <actor><name>Mikami Yua</name></actor>\n</movie>", await File.ReadAllTextAsync(nfoPath));
        var generation = Assert.Single(NfoHistory(factory, "DRF-001"));
        Assert.Equal(NfoWriteTrigger.DriftPush, generation.Trigger);
        Assert.Contains("<title>Title A</title>", generation.Content);
        var reloaded = Reload(factory, movieId);
        Assert.Equal(NfoDriftKind.None, reloaded.NfoDriftKind);
        Assert.Equal(File.GetLastWriteTimeUtc(nfoPath), reloaded.NfoBaselineLastWriteUtc);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AChangedReleaseDate_ShowsItsYearInTheProposedAndTheWrittenNfo(bool push)
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var (service, _, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root);
        await File.WriteAllTextAsync(nfoPath, DatedNfo("2020", "2020-01-01"));
        UpdateMovie(factory, movieId, m => m.MetaReleaseDate = new DateTime(2020, 1, 1));
        Assert.False((await service.CheckMovieNfoConflictAsync(movieId)).HasConflict);
        UpdateMovie(factory, movieId, m => m.MetaReleaseDate = new DateTime(2024, 6, 15));
        await service.CheckMovieNfoConflictAsync(movieId);

        var proposed = XDocument.Parse((await service.GenerateProposedNfoAsync(movieId))!).Root!;
        Assert.Equal("2024", proposed.Element("year")!.Value);
        Assert.Equal("2024-06-15", proposed.Element("releasedate")!.Value);

        if (push) Assert.Equal(1, (await service.PushNfoDriftAsync([movieId], includeExternal: false)).Written);
        else Assert.True(await service.SyncMovieMetadataToNfoAsync(movieId));

        Assert.Equal(DatedNfo("2024", "2024-06-15"), await File.ReadAllTextAsync(nfoPath));
        Assert.Equal(NfoDriftKind.None, Reload(factory, movieId).NfoDriftKind);
    }

    [Fact]
    public async Task AWrongYearNextToTheRightReleaseDate_IsNoDrift_AndIsOnlyCorrectedWithAnotherChange()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var (service, _, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root);
        var before = DatedNfo("2020", "2024-06-15", "<rating>5</rating>");
        await File.WriteAllTextAsync(nfoPath, before);
        UpdateMovie(factory, movieId, m => (m.MetaReleaseDate, m.MetaRatingScore) = (new DateTime(2024, 6, 15), 5));

        Assert.False((await service.CheckMovieNfoConflictAsync(movieId)).HasConflict);
        Assert.False(await service.SyncMovieMetadataToNfoAsync(movieId));

        // A rating is never written, so a push of this drift has nothing to write either.
        UpdateMovie(factory, movieId, m => m.MetaRatingScore = 8);
        await service.CheckMovieNfoConflictAsync(movieId);
        Assert.Equal(new NfoDriftPushResult(0, 0, 0, StillDrifting: 1), await service.PushNfoDriftAsync([movieId], includeExternal: false));
        Assert.Equal(before, await File.ReadAllTextAsync(nfoPath));
        Assert.Empty(NfoHistory(factory, "DRF-001"));

        // Only the cast differs besides the rating.
        using (var db = factory.CreateDbContext())
        {
            db.MovieActors.Add(new MovieActor { MovieId = movieId, Actor = new Actor { FirstName = "Yui", LastName = "Hatano" } });
            db.SaveChanges();
        }
        await service.CheckMovieNfoConflictAsync(movieId);
        Assert.Equal(1, (await service.PushNfoDriftAsync([movieId], includeExternal: false)).Written);
        Assert.Equal("2024", XDocument.Load(nfoPath).Root!.Element("year")!.Value);
    }

    private static string DatedNfo(string year, string releaseDate, string extra = "") =>
        $"<movie><title>Title A</title><plot>Plot A</plot><year>{year}</year><releasedate>{releaseDate}</releasedate>{extra}<actor><name>Mikami Yua</name></actor></movie>";

    [Fact]
    public async Task PushNfoDriftAsync_ReconcilesEveryLinkedActor_InTheFileAndTheCastText()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var (service, _, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root);
        using (var db = factory.CreateDbContext())
        {
            var movie = db.Movies.Single();
            movie.MetaActresses = "Yua Mikami";
            // One the .nfo doesn't list, and an unidentified performer, whose made-up name never goes into the file.
            movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Yui", LastName = "Hatano" } });
            movie.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Redhead", PlaceholderMovieId = movieId } });
            db.SaveChanges();
        }
        // Listed twice under other spellings, next to someone Javbuddy doesn't link; the encoding isn't UTF-8.
        const string before = "<?xml version=\"1.0\" encoding=\"iso-8859-1\"?>\n<movie>\n  <title>Title A</title>\n  <plot>Plot é</plot>\n"
            + "  <actor><name>Yua Mikami</name></actor>\n  <actor><name>Mikami Yua2</name><role>Lead</role></actor>\n  <actor><name>Someone Else</name></actor>\n</movie>";
        await File.WriteAllTextAsync(nfoPath, before, System.Text.Encoding.Latin1);
        UpdateMovie(factory, movieId, m => m.MetaDescription = "Plot é");
        await service.CheckMovieNfoConflictAsync(movieId);

        var result = await service.PushNfoDriftAsync([movieId], includeExternal: true);

        Assert.Equal(1, result.Written);
        var written = XDocument.Load(nfoPath, LoadOptions.PreserveWhitespace).Root!;
        Assert.Equal("Plot é", written.Element("plot")!.Value);
        Assert.Equal(["Mikami Yua", "Someone Else", "Hatano Yui"], written.Elements("actor").Select(a => a.Element("name")!.Value));
        Assert.Equal("Lead", written.Elements("actor").First().Element("role")?.Value);
        Assert.StartsWith("\n  <title>Title A</title>\n  <plot>", string.Concat(written.Nodes()));
        Assert.Equal("Mikami Yua, Hatano Yui", Reload(factory, movieId).MetaActresses);
    }

    [Fact]
    public async Task TagsAddedToAMovieWhoseNfoHadNoGenres_AreDetectedAsDrift_AndPushedIntoTheFile()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var (service, _, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root);
        await File.WriteAllTextAsync(nfoPath, "<movie>\n  <title>Title A</title>\n  <plot>Plot A</plot>\n  <actor><name>Mikami Yua</name></actor>\n</movie>");
        await service.CheckMovieNfoConflictAsync(movieId);
        Assert.Equal(NfoDriftKind.None, Reload(factory, movieId).NfoDriftKind);

        using (var db = factory.CreateDbContext())
        {
            AddGenreTags(db, db.Movies.Single(m => m.Id == movieId), "Drama", "Cosplay");
        }

        var check = await service.CheckMovieNfoConflictAsync(movieId);

        Assert.True(check.HasConflict);
        Assert.Equal(NfoDriftKind.JavbuddyChanged, Reload(factory, movieId).NfoDriftKind);
        Assert.Equal("[Javbuddy changed] Genres: .nfo has '(none)', canonical is 'Cosplay, Drama'", Reload(factory, movieId).NfoConflictDetails);

        var result = await service.PushNfoDriftAsync([movieId], includeExternal: false);

        Assert.Equal(new NfoDriftPushResult(Written: 1, SkippedExternal: 0, Failed: 0, StillDrifting: 0), result);
        Assert.Equal(
            "<movie>\n  <title>Title A</title>\n  <plot>Plot A</plot>\n  <genre>Cosplay</genre>\n  <genre>Drama</genre>\n  <actor><name>Mikami Yua</name></actor>\n</movie>",
            await File.ReadAllTextAsync(nfoPath));
        Assert.Equal(NfoDriftKind.None, Reload(factory, movieId).NfoDriftKind);
    }

    [Fact]
    public async Task GenerateProposedNfoAsync_AddsGenresToAnNfoThatHasNone()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var (service, _, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root);
        await File.WriteAllTextAsync(nfoPath, "<movie>\n  <title>Title A</title>\n</movie>");
        using (var db = factory.CreateDbContext())
        {
            AddGenreTags(db, db.Movies.Single(m => m.Id == movieId), "Drama");
        }

        var proposed = await service.GenerateProposedNfoAsync(movieId);

        Assert.NotNull(proposed);
        Assert.Equal(["Drama"], System.Xml.Linq.XDocument.Parse(proposed).Root!.Elements("genre").Select(e => e.Value));
        Assert.DoesNotContain("<genre>", await File.ReadAllTextAsync(nfoPath));
    }

    [Fact]
    public async Task PushNfoDriftAsync_LeavesOutsideEditsAlone_UnlessIncluded()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var (service, client, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root);
        await service.CheckMovieNfoConflictAsync(movieId);
        const string edited = "<movie><title>Title C</title><plot>Plot A</plot><actor><name>Mikami Yua</name></actor></movie>";
        Assert.Equal(ConditionalNfoSaveResult.Saved, await client.SaveRawNfoIfUnchangedAsync("DRF-001", await File.ReadAllTextAsync(nfoPath), edited));
        await service.CheckMovieNfoConflictAsync(movieId);
        Assert.Equal(NfoDriftKind.ExternalEdit, Reload(factory, movieId).NfoDriftKind);

        var skipped = await service.PushNfoDriftAsync([movieId], includeExternal: false);

        Assert.Equal(new NfoDriftPushResult(0, SkippedExternal: 1, 0, 0), skipped);
        Assert.Equal(edited, await File.ReadAllTextAsync(nfoPath));
        Assert.Empty(NfoHistory(factory, "DRF-001"));

        var overwritten = await service.PushNfoDriftAsync([movieId], includeExternal: true);

        Assert.Equal(new NfoDriftPushResult(Written: 1, 0, 0, 0), overwritten);
        Assert.Contains("<title>Title A</title>", await File.ReadAllTextAsync(nfoPath));
        Assert.Equal([(NfoWriteTrigger.DriftPush, edited)], NfoHistory(factory, "DRF-001"));
        Assert.Equal(NfoDriftKind.None, Reload(factory, movieId).NfoDriftKind);
    }

    [Fact]
    public async Task PushNfoDriftAsync_DriftItCannotWrite_IsReportedAsStillDrifting_WithoutTouchingTheFile()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var (service, _, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root);
        // The rating is only drift-checked, never written to the .nfo, so there's nothing a push can write.
        await File.WriteAllTextAsync(nfoPath, "<movie><title>Title A</title><plot>Plot A</plot><rating>5</rating><actor><name>Mikami Yua</name></actor></movie>");
        UpdateMovie(factory, movieId, m => m.MetaRatingScore = 5);
        await service.CheckMovieNfoConflictAsync(movieId);
        UpdateMovie(factory, movieId, m => m.MetaRatingScore = 8);
        await service.CheckMovieNfoConflictAsync(movieId);
        Assert.Equal(NfoDriftKind.JavbuddyChanged, Reload(factory, movieId).NfoDriftKind);
        var before = await File.ReadAllTextAsync(nfoPath);

        var result = await service.PushNfoDriftAsync([movieId], includeExternal: false);

        Assert.Equal(new NfoDriftPushResult(0, 0, 0, StillDrifting: 1), result);
        Assert.Equal(before, await File.ReadAllTextAsync(nfoPath));
        Assert.Empty(NfoHistory(factory, "DRF-001"));
        Assert.Equal(NfoDriftKind.JavbuddyChanged, Reload(factory, movieId).NfoDriftKind);
    }

    [Fact]
    public async Task PushNfoDriftAsync_IgnoresMoviesWithoutWritableDrift_AndCountsReadOnlyAsFailed()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var (service, _, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root);
        await service.CheckMovieNfoConflictAsync(movieId);

        // No drift: nothing to do, not counted anywhere.
        Assert.Equal(new NfoDriftPushResult(0, 0, 0, 0), await service.PushNfoDriftAsync([movieId], includeExternal: true));

        UpdateMovie(factory, movieId, m => m.NfoDriftKind = NfoDriftKind.Unreadable);
        Assert.Equal(new NfoDriftPushResult(0, 0, 0, 0), await service.PushNfoDriftAsync([movieId], includeExternal: true));

        UpdateMovie(factory, movieId, m => { m.MetaTitle = "Title B"; m.NfoDriftKind = NfoDriftKind.JavbuddyChanged; });
        new FileInfo(nfoPath).IsReadOnly = true;
        try
        {
            Assert.Equal(new NfoDriftPushResult(0, 0, Failed: 1, 0), await service.PushNfoDriftAsync([movieId], includeExternal: false));
            Assert.Contains("<title>Title A</title>", await File.ReadAllTextAsync(nfoPath));
        }
        finally
        {
            new FileInfo(nfoPath).IsReadOnly = false;
        }
    }

    [Fact]
    public async Task SyncActorAsync_LeavesAnUnidentifiedPerformersNameOutOfTheNfo()
    {
        using var factory = new TestDbContextFactory();
        using var root = new TempDirectory();
        var client = CreateClientFor(factory, root);
        var service = new NfoSyncService(factory, client, NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());
        var folder = root.AddMovieFolder("MOV-009");
        // The name on disk is one the placeholder answers to: a real actor would be renamed to their canonical name.
        await File.WriteAllTextAsync(Path.Combine(folder, "MOV-009.nfo"), "<movie><actor><name>Alt</name></actor></movie>");
        int placeholderId;
        using (var db = factory.CreateDbContext())
        {
            var movie = new Movie { Code = "MOV-009", MetaActresses = "Alt" };
            db.Movies.Add(movie);
            db.SaveChanges();
            var placeholder = new Actor { FirstName = "Redhead", LastName = "MOV-009", PlaceholderMovieId = movie.Id };
            placeholder.Aliases.Add(new ActorAlias { Name = "Alt" });
            db.Actors.Add(placeholder);
            db.SaveChanges();
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = placeholder.Id });
            db.SaveChanges();
            placeholderId = placeholder.Id;
        }

        var result = await service.SyncActorAsync(placeholderId);

        Assert.Equal(0, result.UpdatedCount);
        Assert.DoesNotContain("Redhead", await File.ReadAllTextAsync(Path.Combine(folder, "MOV-009.nfo")));
    }

    [Fact]
    public async Task WritingNfoFiles_DuringDatabaseMaintenance_IsRefusedBeforeAnyIsRead()
    {
        using var factory = new TestDbContextFactory();
        var library = Substitute.For<ITestLocalLibrary>();
        var gate = new DatabaseMaintenanceGate();
        var service = new NfoSyncService(factory, library, NullLogger<NfoSyncService>.Instance, gate, TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());
        using var vacuum = await gate.EnterExclusiveAsync();

        await Assert.ThrowsAsync<DatabaseMaintenanceException>(() => service.SyncActorAsync(1));
        await Assert.ThrowsAsync<DatabaseMaintenanceException>(() => service.SyncMovieMetadataToNfoAsync(1));
        await Assert.ThrowsAsync<DatabaseMaintenanceException>(() => service.ResolveMovieNfoConflictAsync(1, "<movie/>", "<movie></movie>"));

        Assert.Empty(library.ReceivedCalls());
    }

    [Fact]
    public async Task DetectAllMovieConflictsAsync_FolderIsOffline_KeepsItsMoviesConflicts_LookingForOfflineFoldersOnce()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
        [
            .. new[] { ("ABC-001", "vr"), ("ABC-002", "vr/Studio"), ("ABC-003", "flat") }.Select(m => new Movie
            {
                Code = m.Item1, Status = MovieStatus.Got, LocalRootPath = "/media", LocalGroupFolder = m.Item2, NfoDriftKind = NfoDriftKind.ExternalEdit, NfoConflictDetails = "Title",
            }),
        ]);
        var folders = StandIns.NoLocalLibrary();
        folders.SetUnreachableFolders("/media/vr");
        var service = new NfoSyncService(factory, new LocalNfoStore(folders, NullLogger<LocalNfoStore>.Instance), NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var result = await service.DetectAllMovieConflictsAsync();

        Assert.Equal(["ABC-001", "ABC-002"], result.Conflicts.Select(c => c.MovieCode));
        await folders.Received(1).GetUnreachableFoldersAsync(Arg.Any<CancellationToken>());
        await folders.DidNotReceive().GetUnreachableFoldersAsync(Arg.Any<IReadOnlyCollection<MovieLocation>>(), Arg.Any<CancellationToken>());
        await using var db = await factory.CreateDbContextAsync();
        var movies = await db.Movies.OrderBy(m => m.Code).ToListAsync();
        Assert.Equal([NfoDriftKind.ExternalEdit, NfoDriftKind.ExternalEdit, NfoDriftKind.None], movies.Select(m => m.NfoDriftKind));

        // One movie at a time, the same.
        Assert.True((await service.CheckMovieNfoConflictAsync(movies[0].Id)).HasConflict);
        Assert.False((await service.CheckMovieNfoConflictAsync(movies[2].Id)).HasConflict);
    }

    /// <summary>Remembers the most movies a context tracked when it saved.</summary>
    private sealed class TrackedMoviesInterceptor : SaveChangesInterceptor
    {
        public int Most { get; private set; }

        public void Reset() => Most = 0;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Most = Math.Max(Most, eventData.Context!.ChangeTracker.Entries<Movie>().Count());
            return ValueTask.FromResult(result);
        }
    }

    private static string ActorNfo(string name) => $"<movie><actor><name>{name}</name></actor></movie>";

    /// <summary>An actor, once called "Old Name", in this many movies with an .nfo that still says so. Added in reverse order of code.</summary>
    private static async Task<int> AddActorWithMoviesAsync(TestDbContextFactory factory, TempDirectory root, int count)
    {
        var actor = new Actor { FirstName = "Noa", LastName = "Araki", Aliases = { new ActorAlias { Name = "Old Name" } } };
        await using var db = await factory.CreateDbContextAsync();
        foreach (var i in Enumerable.Range(0, count).Reverse())
        {
            var code = $"ABC-{i:000}";
            await File.WriteAllTextAsync(Path.Combine(root.AddMovieFolder(code), code + ".nfo"), ActorNfo("Old Name"));
            db.MovieActors.Add(new MovieActor { Actor = actor, Movie = new Movie { Code = code, MetaActresses = "Old Name", Status = MovieStatus.Got } });
        }
        await db.SaveChangesAsync();
        return actor.Id;
    }

    [Fact]
    public async Task SyncActorAsync_ManyMovies_AreLoadedInChunks_InTheOrderOfTheirCodes_AndOneFailureStopsNoOther()
    {
        var tracked = new TrackedMoviesInterceptor();
        using var factory = new TestDbContextFactory(tracked);
        using var root = new TempDirectory();
        const int count = NfoSyncService.ActorSyncChunkSize + 20;
        var actorId = await AddActorWithMoviesAsync(factory, root, count);
        var broken = Path.Combine(root.Path, "ABC-050", "ABC-050.nfo");
        await File.WriteAllTextAsync(broken, "<movie>");
        tracked.Reset();
        var service = new NfoSyncService(factory, CreateClientFor(factory, root), NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var result = await service.SyncActorAsync(actorId);

        Assert.Equal((count, count - 1, 1), (result.TotalMovies, result.UpdatedCount, result.FailedCount));
        Assert.Equal(Enumerable.Range(0, count).Select(i => $"ABC-{i:000}"), result.Details.Select(d => d.MovieCode));
        Assert.Equal(ActorNfoMovieStatus.Error, result.Details[50].Status);
        Assert.InRange(tracked.Most, 1, NfoSyncService.ActorSyncChunkSize);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(count - 1, await db.Movies.CountAsync(m => m.MetaActresses == "Araki Noa"));
    }

    [Fact]
    public async Task SyncActorAsync_MoviesChangedWhileEarlierOnesAreWritten_AreTakenAsTheyAreNow()
    {
        var beforeSave = new BeforeNextSave();
        using var factory = TestDbContextFactory.WithConnectionPerContext(beforeSave);
        using var root = new TempDirectory();
        const int count = NfoSyncService.ActorSyncChunkSize + 3;
        var actorId = await AddActorWithMoviesAsync(factory, root, count);
        string NfoOf(int i) => Path.Combine(root.Path, $"ABC-{i:000}", $"ABC-{i:000}.nfo");
        // During the first movie's save: one movie of the second chunk is unlinked, one deleted and one edited.
        beforeSave.Do(async () =>
        {
            await using var db = await factory.CreateDbContextAsync();
            await db.MovieActors.Where(link => link.Movie.Code == "ABC-100").ExecuteDeleteAsync();
            await db.Movies.Where(m => m.Code == "ABC-101").ExecuteDeleteAsync();
            var edited = await db.Movies.SingleAsync(m => m.Code == "ABC-102");
            edited.MetaActresses = "Old Name, Somebody New";
            await db.SaveChangesAsync();
        });
        var service = new NfoSyncService(factory, CreateClientFor(factory, root), NullLogger<NfoSyncService>.Instance, new DatabaseMaintenanceGate(), TimeProvider.System, Substitute.For<INfoAutoResolveQueue>());

        var result = await service.SyncActorAsync(actorId);

        Assert.True(beforeSave.Ran);
        Assert.Equal((count - 2, count - 2, 0), (result.TotalMovies, result.UpdatedCount, result.FailedCount));
        Assert.Equal(ActorNfo("Old Name"), await File.ReadAllTextAsync(NfoOf(100)));
        Assert.Equal(ActorNfo("Old Name"), await File.ReadAllTextAsync(NfoOf(101)));
        Assert.Contains("Araki Noa", await File.ReadAllTextAsync(NfoOf(102)));
        await using var verifyDb = await factory.CreateDbContextAsync();
        Assert.Equal("Araki Noa, Somebody New", (await verifyDb.Movies.SingleAsync(m => m.Code == "ABC-102")).MetaActresses);
        Assert.Equal("Old Name", (await verifyDb.Movies.SingleAsync(m => m.Code == "ABC-100")).MetaActresses);
    }

    // ---- The movie changing in the database while Javbuddy writes its .nfo ----

    /// <summary>The file is written by then, so what the write changed is recorded on the movie as the other save left it.</summary>
    [Theory]
    [InlineData("metadata")]
    [InlineData("push")]
    [InlineData("actor")]
    [InlineData("resolve")]
    public async Task Writes_MovieEditedBeforeTheWriteIsRecorded_KeepTheEditAndRecordTheWrite(string kind)
    {
        var before = new BeforeNextSave();
        using var factory = new TestDbContextFactory(before);
        using var root = new TempDirectory();
        var (service, _, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root);
        await service.CheckMovieNfoConflictAsync(movieId);
        int actorId;
        using (var db = factory.CreateDbContext())
        {
            var actor = db.Actors.Single();
            actorId = actor.Id;
            actor.LastName = "Mikami2";
            db.ActorAliases.Add(new ActorAlias { ActorId = actor.Id, Name = "Mikami Yua" });
            var movie = db.Movies.Single();
            movie.MetaTitle = "Title B";
            movie.MetaActresses = "Mikami Yua";
            db.SaveChanges();
        }
        await service.CheckMovieNfoConflictAsync(movieId);
        var original = await File.ReadAllTextAsync(nfoPath);
        before.Do(() =>
        {
            // After the file was written, and before that is recorded.
            Assert.NotEqual(original, File.ReadAllText(nfoPath));
            UpdateMovie(factory, movieId, m => m.MetaDescription = "Typed meanwhile");
            return Task.CompletedTask;
        });

        if (kind == "metadata") Assert.True(await service.SyncMovieMetadataToNfoAsync(movieId));
        else if (kind == "push") Assert.Equal(new NfoDriftPushResult(Written: 1, SkippedExternal: 0, Failed: 0, StillDrifting: 1), await service.PushNfoDriftAsync([movieId], includeExternal: false));
        else if (kind == "actor") Assert.Equal(1, (await service.SyncActorAsync(actorId)).UpdatedCount);
        else Assert.True((await service.ResolveMovieNfoConflictAsync(movieId, original, original.Replace("Title A", "Title B").Replace("Mikami Yua", "Mikami2 Yua"))).Success);

        Assert.True(before.Ran);
        var stored = Reload(factory, movieId);
        Assert.Equal(("Title B", "Typed meanwhile"), (stored.MetaTitle, stored.MetaDescription));
        Assert.Equal(kind == "metadata" ? "Mikami Yua" : "Mikami2 Yua", stored.MetaActresses);
        // The drift is that of the edited movie, and the file isn't taken for one edited outside.
        Assert.Equal(NfoDriftKind.JavbuddyChanged, stored.NfoDriftKind);
        Assert.Contains("Typed meanwhile", stored.NfoConflictDetails);
        Assert.Equal(kind == "actor", stored.NfoConflictDetails!.Contains("Title B", StringComparison.Ordinal));
        Assert.Equal(File.GetLastWriteTimeUtc(nfoPath), stored.MediaNfoLastWriteUtc);
        Assert.Equal((File.GetLastWriteTimeUtc(nfoPath), new FileInfo(nfoPath).Length), (stored.NfoBaselineLastWriteUtc, stored.NfoBaselineSize));
        Assert.Equal(original, Assert.Single(NfoHistory(factory, "DRF-001")).Content);
    }

    [Fact]
    public async Task SyncMovieMetadataToNfoAsync_MovieDeletedBeforeTheWriteIsRecorded_StillReportsTheWrite()
    {
        var before = new BeforeNextSave();
        using var factory = new TestDbContextFactory(before);
        using var root = new TempDirectory();
        var (service, _, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root, title: "Title B");
        before.Do(async () =>
        {
            await using var db = await factory.CreateDbContextAsync();
            db.Movies.Remove(await db.Movies.SingleAsync());
            await db.SaveChangesAsync();
        });

        Assert.True(await service.SyncMovieMetadataToNfoAsync(movieId));

        Assert.True(before.Ran);
        Assert.Contains("<title>Title B</title>", await File.ReadAllTextAsync(nfoPath));
        await using var check = await factory.CreateDbContextAsync();
        Assert.Empty(await check.Movies.ToListAsync());
        Assert.Empty(await check.NfoGenerations.ToListAsync());
    }

    [Fact]
    public async Task SyncMovieMetadataToNfoAsync_MovieEditedThenDeletedBeforeTheWriteIsRecorded_StillReportsTheWrite()
    {
        var before = new BeforeNextSave();
        using var factory = new TestDbContextFactory(before);
        using var root = new TempDirectory();
        var (service, _, movieId, nfoPath) = await SeedDriftMovieAsync(factory, root, title: "Title B");
        before.Do(() =>
        {
            UpdateMovie(factory, movieId, m => m.MetaDescription = "Typed meanwhile");
            // Before the second save, which the edit makes necessary.
            before.Do(async () =>
            {
                await using var db = await factory.CreateDbContextAsync();
                db.Movies.Remove(await db.Movies.SingleAsync());
                await db.SaveChangesAsync();
            });
            return Task.CompletedTask;
        });

        Assert.True(await service.SyncMovieMetadataToNfoAsync(movieId));

        Assert.True(before.Ran);
        Assert.Contains("<title>Title B</title>", await File.ReadAllTextAsync(nfoPath));
        await using var check = await factory.CreateDbContextAsync();
        Assert.Empty(await check.Movies.ToListAsync());
        Assert.Empty(await check.NfoGenerations.ToListAsync());
    }

    [Fact]
    public async Task DetectAllMovieConflictsAsync_MovieEditedMeanwhile_IsCheckedAgain_AndTheOthersAreKept()
    {
        var before = new BeforeNextSave();
        using var factory = new TestDbContextFactory(before);
        using var root = new TempDirectory();
        var (service, _, editedId, _) = await SeedDriftMovieAsync(factory, root, title: "Title B");
        await File.WriteAllTextAsync(Path.Combine(root.AddMovieFolder("DRF-002"), "DRF-002.nfo"), "<movie><title>Title A</title></movie>");
        var otherId = (await factory.AddAsync(new Movie { Code = "DRF-002", Status = MovieStatus.Got, MetaTitle = "Title B" })).Id;
        // The edit takes the file's title, which settles that movie's conflict.
        before.Do(() =>
        {
            UpdateMovie(factory, editedId, m => m.MetaTitle = "Title A");
            return Task.CompletedTask;
        });

        var result = await service.DetectAllMovieConflictsAsync();

        Assert.True(before.Ran);
        Assert.Equal([otherId], result.Conflicts.Select(c => c.MovieId));
        Assert.Equal(("Title A", NfoDriftKind.None), (Reload(factory, editedId).MetaTitle, Reload(factory, editedId).NfoDriftKind));
        Assert.Equal(NfoDriftKind.ExternalEdit, Reload(factory, otherId).NfoDriftKind);
    }

    [Fact]
    public async Task CheckMovieNfoDriftAsync_MovieKeepsChanging_ReportsTheDriftWithoutRecordingIt()
    {
        var before = new BeforeNextSave();
        using var factory = new TestDbContextFactory(before);
        using var root = new TempDirectory();
        var (service, _, movieId, _) = await SeedDriftMovieAsync(factory, root, title: "Title B");
        var edits = 0;
        void EditBeforeEverySave() => before.Do(() =>
        {
            UpdateMovie(factory, movieId, m => m.MetaLabel = $"Label {++edits}");
            EditBeforeEverySave();
            return Task.CompletedTask;
        });
        EditBeforeEverySave();

        var drift = await service.CheckMovieNfoDriftAsync(movieId, record: true);

        Assert.Equal(MovieConcurrency.MaxAttempts, edits);
        Assert.Equal((true, NfoDriftKind.ExternalEdit), (drift!.HasConflict, drift.Kind));
        var stored = Reload(factory, movieId);
        Assert.Equal((NfoDriftKind.None, $"Label {edits}"), (stored.NfoDriftKind, stored.MetaLabel));
    }
}
