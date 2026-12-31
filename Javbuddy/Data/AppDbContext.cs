using System.Text.Json;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage;

namespace Javbuddy.Data;

/// <summary>The app's EF Core context. As configured for SQLite it carries the SQLite model and migrations
/// (<c>Migrations/Sqlite</c>); <see cref="PostgresAppDbContext"/> derives from it for Postgres. Services always ask for
/// <c>IDbContextFactory&lt;AppDbContext&gt;</c> and get whichever one <c>Database:Provider</c> selects.</summary>
public class AppDbContext(DbContextOptions options) : DbContext(options)
{
    public DbSet<Movie> Movies => Set<Movie>();
    public DbSet<DeletedMovie> DeletedMovies => Set<DeletedMovie>();
    public DbSet<MovieFileDeletion> MovieFileDeletions => Set<MovieFileDeletion>();
    public DbSet<MovieFile> MovieFiles => Set<MovieFile>();
    public DbSet<MoviePlayback> MoviePlaybacks => Set<MoviePlayback>();
    public DbSet<MoviePlaybackApex> MoviePlaybackApexes => Set<MoviePlaybackApex>();
    public DbSet<MoviePlaybackActor> MoviePlaybackActors => Set<MoviePlaybackActor>();
    public DbSet<MoviePlaybackTag> MoviePlaybackTags => Set<MoviePlaybackTag>();
    public DbSet<Actor> Actors => Set<Actor>();
    public DbSet<ActorAlias> ActorAliases => Set<ActorAlias>();
    public DbSet<ActorCupSizePeriod> ActorCupSizePeriods => Set<ActorCupSizePeriod>();
    public DbSet<MovieActor> MovieActors => Set<MovieActor>();
    public DbSet<CachedImage> CachedImages => Set<CachedImage>();
    public DbSet<ActorImage> ActorImages => Set<ActorImage>();
    public DbSet<ActorAlbum> ActorAlbums => Set<ActorAlbum>();
    public DbSet<ActorPhoto> ActorPhotos => Set<ActorPhoto>();
    public DbSet<JavinizerSettings> JavinizerSettings => Set<JavinizerSettings>();
    public DbSet<ProwlarrSettings> ProwlarrSettings => Set<ProwlarrSettings>();
    public DbSet<JellyfinSettings> JellyfinSettings => Set<JellyfinSettings>();
    public DbSet<LocalLibrarySettings> LocalLibrarySettings => Set<LocalLibrarySettings>();
    public DbSet<ScheduledTaskRun> ScheduledTaskRuns => Set<ScheduledTaskRun>();
    public DbSet<ScheduledTaskBaseline> ScheduledTaskBaselines => Set<ScheduledTaskBaseline>();
    public DbSet<QBittorrentSettings> QBittorrentSettings => Set<QBittorrentSettings>();
    public DbSet<TorrentDownload> TorrentDownloads => Set<TorrentDownload>();
    public DbSet<QueuedSort> QueuedSorts => Set<QueuedSort>();
    public DbSet<MovieReleaseCheck> MovieReleaseChecks => Set<MovieReleaseCheck>();
    public DbSet<TorrentDownloadMovie> TorrentDownloadMovies => Set<TorrentDownloadMovie>();
    public DbSet<TorrentMerge> TorrentMerges => Set<TorrentMerge>();
    public DbSet<TorrentMergePart> TorrentMergeParts => Set<TorrentMergePart>();
    public DbSet<R18DevSettings> R18DevSettings => Set<R18DevSettings>();
    public DbSet<PathMapping> PathMappings => Set<PathMapping>();
    public DbSet<MediaInfoSettings> MediaInfoSettings => Set<MediaInfoSettings>();
    public DbSet<MinnanoAvSettings> MinnanoAvSettings => Set<MinnanoAvSettings>();
    public DbSet<FlareSolverrSettings> FlareSolverrSettings => Set<FlareSolverrSettings>();
    public DbSet<Tag> Tags => Set<Tag>();
    public DbSet<MovieTag> MovieTags => Set<MovieTag>();
    public DbSet<Scene> Scenes => Set<Scene>();
    public DbSet<SceneActor> SceneActors => Set<SceneActor>();
    public DbSet<SceneTag> SceneTags => Set<SceneTag>();
    public DbSet<SceneSuggestion> SceneSuggestions => Set<SceneSuggestion>();
    public DbSet<MovieHighlight> MovieHighlights => Set<MovieHighlight>();
    public DbSet<HighlightTag> HighlightTags => Set<HighlightTag>();
    public DbSet<HighlightActor> HighlightActors => Set<HighlightActor>();
    public DbSet<MovieApex> MovieApexes => Set<MovieApex>();
    public DbSet<ApexTag> ApexTags => Set<ApexTag>();
    public DbSet<ApexActor> ApexActors => Set<ApexActor>();
    public DbSet<SceneEffectiveActor> SceneEffectiveActors => Set<SceneEffectiveActor>();
    public DbSet<HighlightEffectiveActor> HighlightEffectiveActors => Set<HighlightEffectiveActor>();
    public DbSet<ApexEffectiveActor> ApexEffectiveActors => Set<ApexEffectiveActor>();
    public DbSet<SceneTagExclusion> SceneTagExclusions => Set<SceneTagExclusion>();
    public DbSet<HighlightTagExclusion> HighlightTagExclusions => Set<HighlightTagExclusion>();
    public DbSet<ApexTagExclusion> ApexTagExclusions => Set<ApexTagExclusion>();
    public DbSet<SceneInheritedTag> SceneInheritedTags => Set<SceneInheritedTag>();
    public DbSet<HighlightInheritedTag> HighlightInheritedTags => Set<HighlightInheritedTag>();
    public DbSet<ApexInheritedTag> ApexInheritedTags => Set<ApexInheritedTag>();
    public DbSet<MovieActorTag> MovieActorTags => Set<MovieActorTag>();
    public DbSet<SceneActorTag> SceneActorTags => Set<SceneActorTag>();
    public DbSet<HighlightActorTag> HighlightActorTags => Set<HighlightActorTag>();
    public DbSet<ApexActorTag> ApexActorTags => Set<ApexActorTag>();
    public DbSet<SceneEffectiveActorTag> SceneEffectiveActorTags => Set<SceneEffectiveActorTag>();
    public DbSet<HighlightEffectiveActorTag> HighlightEffectiveActorTags => Set<HighlightEffectiveActorTag>();
    public DbSet<ApexEffectiveActorTag> ApexEffectiveActorTags => Set<ApexEffectiveActorTag>();
    public DbSet<TagReplacementRule> TagReplacementRules => Set<TagReplacementRule>();
    public DbSet<IgnoredTag> IgnoredTags => Set<IgnoredTag>();
    public DbSet<TagSettings> TagSettings => Set<TagSettings>();
    public DbSet<TrickplaySettings> TrickplaySettings => Set<TrickplaySettings>();
    public DbSet<NewMovieArtworkSettings> NewMovieArtworkSettings => Set<NewMovieArtworkSettings>();
    public DbSet<NfoSettings> NfoSettings => Set<NfoSettings>();
    public DbSet<AutomaticSortSettings> AutomaticSortSettings => Set<AutomaticSortSettings>();
    public DbSet<BackupSettings> BackupSettings => Set<BackupSettings>();
    public DbSet<ApexPlaybackSettings> ApexPlaybackSettings => Set<ApexPlaybackSettings>();
    public DbSet<WatchHistorySettings> WatchHistorySettings => Set<WatchHistorySettings>();
    public DbSet<DeoVrSettings> DeoVrSettings => Set<DeoVrSettings>();
    public DbSet<DeoVrGroup> DeoVrGroups => Set<DeoVrGroup>();
    public DbSet<PendingSceneRemoval> PendingSceneRemovals => Set<PendingSceneRemoval>();
    public DbSet<CompletedSceneRemoval> CompletedSceneRemovals => Set<CompletedSceneRemoval>();
    public DbSet<TrickplaySet> TrickplaySets => Set<TrickplaySet>();
    public DbSet<DiscoveredMovieCandidate> DiscoveredMovieCandidates => Set<DiscoveredMovieCandidate>();
    public DbSet<NfoGeneration> NfoGenerations => Set<NfoGeneration>();
    public DbSet<DiscoverySourceSetting> DiscoverySourceSettings => Set<DiscoverySourceSetting>();

    /// <summary>Saves with the movies' optimistic concurrency (see <see cref="MovieVersioning"/>).</summary>
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        for (var merges = 0; ; merges++)
        {
            MovieVersioning.Stamp(this);
            try
            {
                return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            }
            catch (DbUpdateException ex) when (MovieVersioning.MayBeLostRace(ex))
            {
                if (!await MovieVersioning.MergeAsync(this, ex, giveUp: merges >= MovieVersioning.MaxMerges, cancellationToken)) throw;
            }
        }
    }

    /// <inheritdoc cref="SaveChangesAsync(bool, CancellationToken)"/>
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        for (var merges = 0; ; merges++)
        {
            MovieVersioning.Stamp(this);
            try
            {
                return base.SaveChanges(acceptAllChangesOnSuccess);
            }
            catch (DbUpdateException ex) when (MovieVersioning.MayBeLostRace(ex))
            {
                if (!MovieVersioning.Merge(this, ex, giveUp: merges >= MovieVersioning.MaxMerges)) throw;
            }
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var stringListComparer = new ValueComparer<List<string>>(
            (left, right) => left != null && right != null ? left.SequenceEqual(right) : left == right,
            list => list.Aggregate(0, (hash, item) => HashCode.Combine(hash, StringComparer.Ordinal.GetHashCode(item))),
            list => list.ToList());

        modelBuilder.Entity<DeletedMovie>(entity =>
        {
            entity.HasIndex(m => m.NormalizedCode).IsUnique();
            entity.HasIndex(m => m.CanonicalKey);
            entity.HasIndex(m => m.DeletedAt);
            entity.Property(m => m.PreviousStatus).HasConversion<string>().HasMaxLength(20);
        });

        modelBuilder.Entity<Movie>(entity =>
        {
            entity.Property(m => m.Version).IsConcurrencyToken();
            FileTimestamp(entity.Property(m => m.MediaVideoFileLastWriteUtc));
            FileTimestamp(entity.Property(m => m.MediaNfoLastWriteUtc));
            FileTimestamp(entity.Property(m => m.NfoBaselineLastWriteUtc));
            FileTimestamp(entity.Property(m => m.NfoImportedLastWriteUtc));
            // NOCASE so a case-insensitive code lookup is a plain equality the unique index can seek.
            CaseInsensitive(entity.Property(m => m.Code));
            entity.HasIndex(m => m.Code).IsUnique();
            // Partial: favorites are a small minority, so the filter reads only those rows.
            entity.HasIndex(m => m.IsFavorite).HasFilter("\"IsFavorite\"");
            // Query-only: never written, and never read back after a save (which would add RETURNING to every Movies write).
            var dateAdded = entity.Property<DateTime>(Movie.DateAddedColumn)
                .HasComputedColumnSql("COALESCE(\"FileAddedAt\", \"CreatedAt\")", stored: StoresDateAdded)
                .ValueGeneratedNever();
            dateAdded.Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
            dateAdded.Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);
            // (Status, DateAdded) also serves the status counts and Status filters.
            entity.HasIndex(nameof(Movie.Status), Movie.DateAddedColumn);
            // The unfiltered date sorts of the Movies grid and the clip walls, read a page at a time: newest first, movies of
            // the same date by id. Without the id, SQLite sorts every clip for a page of a wall.
            entity.HasIndex(Movie.DateAddedColumn, nameof(Movie.Id)).IsDescending(true, false);
            entity.HasIndex(m => new { m.MetaReleaseDate, m.Id }).IsDescending(true, false);
            entity.HasIndex(m => m.LocalRootPath);
            // A full index, not a partial one on <> 'None': the drift filter's IN (...) can't use the partial one.
            entity.HasIndex(m => m.NfoDriftKind);
            entity.HasIndex(m => m.ClipActorsStale).HasFilter("\"ClipActorsStale\"");
            entity.Property(m => m.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(m => m.NfoDriftKind).HasConversion<string>().HasMaxLength(20);
        });

        modelBuilder.Entity<NfoSettings>().Property(s => s.AutoResolveDrift).HasConversion<string>().HasMaxLength(20);

        modelBuilder.Entity<MovieReleaseCheck>(entity =>
        {
            entity.HasKey(c => c.MovieId);
            entity.Property(c => c.MovieId).ValueGeneratedNever();
            entity.HasOne(c => c.Movie).WithOne().HasForeignKey<MovieReleaseCheck>(c => c.MovieId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ScheduledTaskRun>(entity =>
        {
            // Each task's latest-ended run (the scheduler and the Tasks page's last execution) and latest-queued run
            // (the Tasks page's run state, and both kept by the history prune).
            entity.HasIndex(r => new { r.TaskName, r.EndedAt });
            entity.HasIndex(r => new { r.TaskName, r.QueuedAt });
            entity.Property(r => r.Outcome).HasConversion<string>().HasMaxLength(20);
        });

        modelBuilder.Entity<ScheduledTaskBaseline>(entity => entity.HasIndex(b => b.TaskName).IsUnique());

        modelBuilder.Entity<DiscoverySourceSetting>(entity => entity.HasIndex(x => x.SourceName).IsUnique());

        modelBuilder.Entity<DeoVrGroup>().HasData(DeoVrGroup.AllMovies);

        modelBuilder.Entity<DiscoveredMovieCandidate>(entity =>
        {
            CaseInsensitive(entity.Property(c => c.Code));
            entity.HasIndex(c => c.Code).IsUnique();
            entity.Property(c => c.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(c => c.GalleryImageUrls)
                .HasConversion(
                    urls => JsonSerializer.Serialize(urls, (JsonSerializerOptions?)null),
                    json => JsonSerializer.Deserialize<List<string>>(json, (JsonSerializerOptions?)null) ?? new List<string>())
                .HasMaxLength(8000)
                .Metadata.SetValueComparer(stringListComparer);
            entity.Property(c => c.ActressNames)
                .HasConversion(
                    names => JsonSerializer.Serialize(names, (JsonSerializerOptions?)null),
                    json => JsonSerializer.Deserialize<List<string>>(json, (JsonSerializerOptions?)null) ?? new List<string>())
                .HasMaxLength(500)
                .Metadata.SetValueComparer(stringListComparer);
        });

        modelBuilder.Entity<ProwlarrSettings>().Property(s => s.SearchAgain).HasConversion<string>().HasMaxLength(20);
        modelBuilder.Entity<ProwlarrSettings>().Property(s => s.SearchIndexers)
            .HasConversion(
                names => JsonSerializer.Serialize(names, (JsonSerializerOptions?)null),
                json => JsonSerializer.Deserialize<List<string>>(json, (JsonSerializerOptions?)null) ?? new List<string>())
            .Metadata.SetValueComparer(stringListComparer);
        modelBuilder.Entity<AutomaticSortSettings>().Property(s => s.ExcludedIndexers)
            .HasConversion(
                names => JsonSerializer.Serialize(names, (JsonSerializerOptions?)null),
                json => JsonSerializer.Deserialize<List<string>>(json, (JsonSerializerOptions?)null) ?? new List<string>())
            .Metadata.SetValueComparer(stringListComparer);
        modelBuilder.Entity<AutomaticSortSettings>().Property(s => s.SeedRules)
            .HasConversion(
                rules => JsonSerializer.Serialize(rules, (JsonSerializerOptions?)null),
                json => JsonSerializer.Deserialize<List<SeedRule>>(json, (JsonSerializerOptions?)null) ?? new List<SeedRule>())
            .Metadata.SetValueComparer(new ValueComparer<List<SeedRule>>(
                (left, right) => left != null && right != null ? left.SequenceEqual(right) : left == right,
                rules => rules.Aggregate(0, (hash, rule) => HashCode.Combine(hash, rule)),
                rules => rules.Select(r => new SeedRule { Tracker = r.Tracker, Ratio = r.Ratio, Days = r.Days }).ToList()));

        modelBuilder.Entity<Actor>(entity =>
        {
            // NOCASE like the C# duplicate checks. SQLite treats NULLs as distinct in a unique index, so a
            // single-name actor (no LastName) gets its own partial unique index on FirstName.
            CaseInsensitive(entity.Property(a => a.FirstName));
            CaseInsensitive(entity.Property(a => a.LastName));
            entity.HasIndex(a => new { a.FirstName, a.LastName }).IsUnique();
            entity.HasIndex(a => a.FirstName, "IX_Actors_FirstName_SingleName").IsUnique().HasFilter("\"LastName\" IS NULL");
            entity.HasIndex(a => a.IsFavorite).HasFilter("\"IsFavorite\"");
            entity.HasIndex(a => a.CupSize);
            entity.HasIndex(a => a.HeightCm);
            entity.HasIndex(a => a.IsRetired).HasFilter("\"IsRetired\"");
            // An unidentified placeholder belongs to one movie and goes with it.
            entity.HasIndex(a => a.PlaceholderMovieId).HasFilter("\"PlaceholderMovieId\" IS NOT NULL");
            entity.HasOne<Movie>()
                .WithMany()
                .HasForeignKey(a => a.PlaceholderMovieId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ActorAlias>(entity =>
        {
            CaseInsensitive(entity.Property(a => a.Name));
            entity.HasIndex(a => new { a.ActorId, a.Name }).IsUnique();
            entity.HasOne(a => a.Actor)
                .WithMany(actor => actor.Aliases)
                .HasForeignKey(a => a.ActorId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ActorCupSizePeriod>(entity =>
        {
            entity.HasIndex(p => new { p.ActorId, p.EffectiveFrom }).IsUnique();
            entity.HasOne(p => p.Actor)
                .WithMany(actor => actor.CupSizePeriods)
                .HasForeignKey(p => p.ActorId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MovieActor>(entity =>
        {
            entity.HasKey(movieActor => new { movieActor.MovieId, movieActor.ActorId });
            entity.HasIndex(movieActor => movieActor.ActorId);
            entity.HasOne(movieActor => movieActor.Movie)
                .WithMany(movie => movie.MovieActors)
                .HasForeignKey(movieActor => movieActor.MovieId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(movieActor => movieActor.Actor)
                .WithMany(actor => actor.MovieActors)
                .HasForeignKey(movieActor => movieActor.ActorId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MovieFile>(entity =>
        {
            FileTimestamp(entity.Property(f => f.LastWriteUtc));
            entity.HasIndex(f => new { f.MovieId, f.FileName }).IsUnique();
            entity.HasOne(f => f.Movie)
                .WithMany(m => m.MovieFiles)
                .HasForeignKey(f => f.MovieId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // NOCASE like Movie.Code, so a code written in one case is found and upserted in another (the cache upsert's
        // ON CONFLICT uses this unique index). So is every other movie code a query compares. TorrentDownloadMovie.MovieCode,
        // MovieFileDeletion.Code and DeletedMovie.Code aren't: no query looks a row up by them (a deleted movie is found by
        // its NormalizedCode), so compare them in memory, ignoring case.
        modelBuilder.Entity<CachedImage>(entity =>
        {
            FileTimestamp(entity.Property(c => c.SourceLastWriteUtc));
            CaseInsensitive(entity.Property(c => c.Code));
            entity.HasIndex(c => new { c.Code, c.Role, c.Index, c.Variant }).IsUnique();
            // Scene, highlight and apex rows are looked up by Role + Index (+ Variant) with no Code, which the unique index above
            // can't seek because Code leads it.
            entity.HasIndex(c => new { c.Role, c.Index, c.Variant });
            // Eviction starts from the files on disk, which only know their storage id.
            entity.HasIndex(c => c.StorageId);
        });

        modelBuilder.Entity<ActorImage>(entity =>
        {
            FileTimestamp(entity.Property(a => a.SourceLastWriteUtc));
            CaseInsensitive(entity.Property(a => a.SourceMovieCode));
            entity.HasIndex(a => new { a.ActorId, a.Variant }).IsUnique();
        });

        modelBuilder.Entity<ActorAlbum>(entity =>
        {
            entity.HasIndex(a => new { a.ActorId, a.Name }).IsUnique();
            entity.HasOne(a => a.Actor)
                .WithMany()
                .HasForeignKey(a => a.ActorId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ActorPhoto>(entity =>
        {
            entity.HasIndex(a => new { a.ActorId, a.UploadedAt });
            entity.Property(a => a.MediaKind).HasConversion<string>().HasMaxLength(20);
            entity.HasOne(a => a.Actor)
                .WithMany()
                .HasForeignKey(a => a.ActorId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(a => a.Album)
                .WithMany(a => a.Photos)
                .HasForeignKey(a => a.AlbumId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<TorrentDownload>(entity =>
        {
            CaseInsensitive(entity.Property(t => t.MovieCode));
            entity.Property(t => t.Status).HasConversion<string>().HasMaxLength(20);
        });

        modelBuilder.Entity<QueuedSort>(entity =>
        {
            entity.HasIndex(s => s.TorrentDownloadId).IsUnique();
            entity.Property(s => s.Stage).HasConversion<string>().HasMaxLength(20);
            entity.HasOne(s => s.TorrentDownload).WithMany().HasForeignKey(s => s.TorrentDownloadId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TorrentDownloadMovie>(entity =>
        {
            entity.HasOne(m => m.TorrentDownload).WithMany().HasForeignKey(m => m.TorrentDownloadId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(m => m.Movie).WithMany().HasForeignKey(m => m.MovieId).OnDelete(DeleteBehavior.SetNull);
            entity.Property(m => m.Files)
                .HasConversion(
                    files => JsonSerializer.Serialize(files, (JsonSerializerOptions?)null),
                    json => JsonSerializer.Deserialize<List<string>>(json, (JsonSerializerOptions?)null) ?? new List<string>())
                .Metadata.SetValueComparer(stringListComparer);
        });

        modelBuilder.Entity<TorrentMerge>(entity =>
        {
            entity.HasOne(m => m.TorrentDownload).WithMany().HasForeignKey(m => m.TorrentDownloadId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(m => m.Parts).WithOne(p => p.TorrentMerge).HasForeignKey(p => p.TorrentMergeId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PathMapping>(entity => entity.HasIndex(p => p.QBittorrentPrefix).IsUnique());

        // Tag names and aliases are NOCASE too, so their unique indexes reject a case-only duplicate and an equality lookup can
        // seek them. Ignore-list values and rule sources stay case-sensitive: an Exact-mode entry is distinct per casing.
        modelBuilder.Entity<Tag>(entity =>
        {
            CaseInsensitive(entity.Property(t => t.Name));
            entity.HasIndex(t => t.Name).IsUnique();
            entity.HasIndex(t => t.ParentTagId);
            entity.HasOne(t => t.ParentTag)
                .WithMany(t => t.Subtags)
                .HasForeignKey(t => t.ParentTagId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<MovieTag>(entity =>
        {
            entity.HasKey(movieTag => new { movieTag.MovieId, movieTag.TagId });
            entity.HasIndex(movieTag => movieTag.TagId);
            entity.HasOne(movieTag => movieTag.Movie)
                .WithMany(movie => movie.MovieTags)
                .HasForeignKey(movieTag => movieTag.MovieId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(movieTag => movieTag.Tag)
                .WithMany(tag => tag.MovieTags)
                .HasForeignKey(movieTag => movieTag.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Scene>(entity =>
        {
            entity.HasIndex(scene => new { scene.MovieId, scene.StartSeconds });
            entity.HasIndex(scene => scene.IsFavorite).HasFilter("\"IsFavorite\"");
            entity.HasOne(scene => scene.Movie)
                .WithMany(movie => movie.Scenes)
                .HasForeignKey(scene => scene.MovieId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PendingSceneRemoval>(entity =>
        {
            entity.HasIndex(pending => pending.MovieId).IsUnique();
            entity.HasOne(pending => pending.Movie)
                .WithMany()
                .HasForeignKey(pending => pending.MovieId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CompletedSceneRemoval>(entity =>
            entity.HasOne(removal => removal.Movie)
                .WithMany()
                .HasForeignKey(removal => removal.MovieId)
                .OnDelete(DeleteBehavior.Cascade));

        modelBuilder.Entity<MoviePlayback>(entity =>
        {
            entity.Property(playback => playback.Source).HasConversion<string>().HasMaxLength(20);
            entity.HasOne(playback => playback.Movie)
                .WithMany(movie => movie.Playbacks)
                .HasForeignKey(playback => playback.MovieId)
                .OnDelete(DeleteBehavior.SetNull);
            CaseInsensitive(entity.Property(playback => playback.MovieCode));
            entity.Property(playback => playback.Kind).HasConversion<string>().HasMaxLength(20);
            // The Watched filters and sorts add up the playbacks of every movie or clip, so these hold all they read.
            entity.HasIndex(playback => new { playback.MovieId, playback.Kind, playback.SecondsPlayed, playback.MovieSeconds, playback.StartedAt });
            entity.HasIndex(playback => new { playback.SceneId, playback.Kind, playback.SecondsPlayed, playback.ClipSeconds, playback.StartedAt });
            entity.HasIndex(playback => new { playback.HighlightId, playback.Kind, playback.SecondsPlayed, playback.ClipSeconds, playback.StartedAt });
            // The statistics per month.
            entity.HasIndex(playback => new { playback.StartedAt, playback.Kind, playback.SecondsPlayed });
            // The most watched movies, and finding a deleted one again.
            entity.HasIndex(playback => new { playback.MovieCode, playback.Kind, playback.SecondsPlayed, playback.MovieSeconds, playback.MovieId });
            entity.HasOne(playback => playback.Scene)
                .WithMany()
                .HasForeignKey(playback => playback.SceneId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(playback => playback.Highlight)
                .WithMany()
                .HasForeignKey(playback => playback.HighlightId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<MoviePlaybackApex>(entity =>
        {
            entity.HasKey(link => new { link.PlaybackId, link.ApexId });
            entity.HasIndex(link => new { link.ApexId, link.PlaybackId });
            entity.HasOne(link => link.Playback)
                .WithMany(playback => playback.Apexes)
                .HasForeignKey(link => link.PlaybackId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(link => link.Apex)
                .WithMany()
                .HasForeignKey(link => link.ApexId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MoviePlaybackActor>(entity =>
        {
            entity.HasKey(link => new { link.PlaybackId, link.ActorId });
            entity.HasOne(link => link.Playback)
                .WithMany(playback => playback.Actors)
                .HasForeignKey(link => link.PlaybackId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(link => link.Actor)
                .WithMany()
                .HasForeignKey(link => link.ActorId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MoviePlaybackTag>(entity =>
        {
            entity.HasKey(link => new { link.PlaybackId, link.TagId });
            entity.HasOne(link => link.Playback)
                .WithMany(playback => playback.Tags)
                .HasForeignKey(link => link.PlaybackId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(link => link.Tag)
                .WithMany()
                .HasForeignKey(link => link.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MovieHighlight>(entity =>
        {
            entity.HasIndex(highlight => new { highlight.MovieId, highlight.StartSeconds });
            entity.HasOne(highlight => highlight.Movie)
                .WithMany(movie => movie.Highlights)
                .HasForeignKey(highlight => highlight.MovieId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MovieApex>(entity =>
        {
            entity.HasIndex(apex => new { apex.MovieId, apex.Seconds });
            entity.HasIndex(apex => apex.GroupLeaderId);
            entity.HasOne(apex => apex.Movie)
                .WithMany(movie => movie.Apexes)
                .HasForeignKey(apex => apex.MovieId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        HasClipActors<SceneActor, Scene>(modelBuilder, nameof(SceneActor.Scene), nameof(Scene.SceneActors));

        modelBuilder.Entity<SceneSuggestion>(entity =>
        {
            entity.HasIndex(suggestion => suggestion.MovieId);
            entity.Property(suggestion => suggestion.Source).HasConversion<string>().HasMaxLength(10);
            entity.HasOne(suggestion => suggestion.Movie)
                .WithMany()
                .HasForeignKey(suggestion => suggestion.MovieId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        HasClipTags<SceneTag, Scene>(modelBuilder, nameof(SceneTag.Scene), nameof(Scene.SceneTags));
        HasClipTags<ApexTag, MovieApex>(modelBuilder, nameof(ApexTag.Apex), nameof(MovieApex.ApexTags));
        HasClipActors<ApexActor, MovieApex>(modelBuilder, nameof(ApexActor.Apex), nameof(MovieApex.ApexActors));
        HasClipTags<HighlightTag, MovieHighlight>(modelBuilder, nameof(HighlightTag.Highlight), nameof(MovieHighlight.HighlightTags));
        HasClipActors<HighlightActor, MovieHighlight>(modelBuilder, nameof(HighlightActor.Highlight), nameof(MovieHighlight.HighlightActors));

        // Stored effective actors, keyed like the own-actor links; the (ActorId, owner) index
        // serves the wall's Actor filter, EF's (MovieId, ActorId) FK index the actress-attribute options.
        HasClipEffectiveActors<SceneEffectiveActor, Scene>(modelBuilder, nameof(SceneEffectiveActor.Scene));
        HasClipEffectiveActors<HighlightEffectiveActor, MovieHighlight>(modelBuilder, nameof(HighlightEffectiveActor.Highlight));
        HasClipEffectiveActors<ApexEffectiveActor, MovieApex>(modelBuilder, nameof(ApexEffectiveActor.Apex));

        // Tags passed down (ClipTagInheritance): a clip's opt-outs, and the stored inherited tags ClipActorSync keeps
        // for the wall's filters. MovieId indexes serve the per-movie refresh, (TagId, owner) the filters.
        HasClipTagsByMovie<SceneTagExclusion, Scene>(modelBuilder, nameof(SceneTagExclusion.Scene));
        HasClipTagsByMovie<HighlightTagExclusion, MovieHighlight>(modelBuilder, nameof(HighlightTagExclusion.Highlight));
        HasClipTagsByMovie<ApexTagExclusion, MovieApex>(modelBuilder, nameof(ApexTagExclusion.Apex));
        HasClipTagsByMovie<SceneInheritedTag, Scene>(modelBuilder, nameof(SceneInheritedTag.Scene));
        HasClipTagsByMovie<HighlightInheritedTag, MovieHighlight>(modelBuilder, nameof(HighlightInheritedTag.Highlight));
        HasClipTagsByMovie<ApexInheritedTag, MovieApex>(modelBuilder, nameof(ApexInheritedTag.Apex));

        // Actor-scoped tags: a tag on one actor within a movie, scene, highlight or apex (Tag.IsActorTag), and the
        // stored effective ones ClipActorSync keeps for the wall's filters. The (TagId, ...) index serves those filters.
        modelBuilder.Entity<MovieActorTag>(entity =>
        {
            entity.HasKey(row => new { row.MovieId, row.ActorId, row.TagId });
            entity.HasIndex(row => new { row.TagId, row.ActorId, row.MovieId });
            entity.HasOne(row => row.MovieActor)
                .WithMany()
                .HasForeignKey(row => new { row.MovieId, row.ActorId })
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.Tag)
                .WithMany()
                .HasForeignKey(row => row.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        HasClipActorTags<SceneActorTag, Scene>(modelBuilder, nameof(SceneActorTag.Scene));
        HasClipActorTags<HighlightActorTag, MovieHighlight>(modelBuilder, nameof(HighlightActorTag.Highlight));
        HasClipActorTags<ApexActorTag, MovieApex>(modelBuilder, nameof(ApexActorTag.Apex));
        HasClipActorTags<SceneEffectiveActorTag, Scene>(modelBuilder, nameof(SceneEffectiveActorTag.Scene));
        HasClipActorTags<HighlightEffectiveActorTag, MovieHighlight>(modelBuilder, nameof(HighlightEffectiveActorTag.Highlight));
        HasClipActorTags<ApexEffectiveActorTag, MovieApex>(modelBuilder, nameof(ApexEffectiveActorTag.Apex));

        modelBuilder.Entity<TagReplacementRule>(entity =>
        {
            entity.Property(r => r.MatchMode).HasConversion<string>().HasMaxLength(20);
            entity.HasIndex(r => new { r.SourceValue, r.MatchMode }).IsUnique();
            entity.HasOne(r => r.TargetTag)
                .WithMany()
                .HasForeignKey(r => r.TargetTagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<IgnoredTag>(entity =>
        {
            entity.Property(i => i.MatchMode).HasConversion<string>().HasMaxLength(20);
            entity.HasIndex(i => new { i.Value, i.MatchMode }).IsUnique();
        });

        modelBuilder.Entity<NfoGeneration>(entity =>
        {
            entity.Property(g => g.Trigger).HasConversion<string>().HasMaxLength(20);
            entity.HasIndex(g => new { g.MovieId, g.ReplacedAtUtc });
            entity.HasOne(g => g.Movie)
                .WithMany()
                .HasForeignKey(g => g.MovieId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TrickplaySet>(entity => entity.HasIndex(set => new { set.CodeFolder, set.Identity }).IsUnique());

        RegisterDbFunctions(modelBuilder);
        base.OnModelCreating(modelBuilder);
    }

    /// <summary>A clip's own actors (<typeparamref name="TLink"/>), listed by the clip's <paramref name="links"/>. This and the
    /// helpers below configure one kind of link table for a scene, highlight or apex: <paramref name="clip"/> names the link's
    /// navigation to its clip, whose foreign key is that name plus "Id"; the other columns are named the same in every table.</summary>
    private static void HasClipActors<TLink, TClip>(ModelBuilder modelBuilder, string clip, string links) where TLink : class where TClip : class =>
        modelBuilder.Entity<TLink>(entity =>
        {
            entity.HasKey(clip + "Id", nameof(SceneActor.ActorId));
            entity.HasIndex(nameof(SceneActor.MovieId), nameof(SceneActor.ActorId));
            BelongsToClip<TLink, TClip>(entity, clip, links);
            BelongsToCast(entity);
        });

    /// <summary>A clip's stored effective actors.</summary>
    private static void HasClipEffectiveActors<TLink, TClip>(ModelBuilder modelBuilder, string clip) where TLink : class where TClip : class =>
        modelBuilder.Entity<TLink>(entity =>
        {
            entity.HasKey(clip + "Id", nameof(SceneEffectiveActor.ActorId));
            entity.HasIndex(nameof(SceneEffectiveActor.ActorId), clip + "Id");
            BelongsToClip<TLink, TClip>(entity, clip);
            BelongsToCast(entity);
        });

    /// <summary>A clip's own tags, listed by the clip's <paramref name="links"/>.</summary>
    private static void HasClipTags<TLink, TClip>(ModelBuilder modelBuilder, string clip, string links) where TLink : class where TClip : class =>
        modelBuilder.Entity<TLink>(entity =>
        {
            entity.HasKey(clip + "Id", nameof(SceneTag.TagId));
            entity.HasIndex(nameof(SceneTag.TagId));
            BelongsToClip<TLink, TClip>(entity, clip, links);
            BelongsToTag(entity);
        });

    /// <summary>A clip's tags that also carry the movie's id: its opt-outs and its inherited tags.</summary>
    private static void HasClipTagsByMovie<TLink, TClip>(ModelBuilder modelBuilder, string clip) where TLink : class where TClip : class =>
        modelBuilder.Entity<TLink>(entity =>
        {
            entity.HasKey(clip + "Id", nameof(SceneInheritedTag.TagId));
            entity.HasIndex(nameof(SceneInheritedTag.TagId), clip + "Id");
            entity.HasIndex(nameof(SceneInheritedTag.MovieId));
            BelongsToClip<TLink, TClip>(entity, clip);
            BelongsToTag(entity);
        });

    /// <summary>The tags on one actor within a clip, own or effective.</summary>
    private static void HasClipActorTags<TLink, TClip>(ModelBuilder modelBuilder, string clip) where TLink : class where TClip : class =>
        modelBuilder.Entity<TLink>(entity =>
        {
            entity.HasKey(clip + "Id", nameof(SceneActorTag.ActorId), nameof(SceneActorTag.TagId));
            entity.HasIndex(nameof(SceneActorTag.TagId), nameof(SceneActorTag.ActorId), clip + "Id");
            BelongsToClip<TLink, TClip>(entity, clip);
            BelongsToCast(entity);
            BelongsToTag(entity);
        });

    private static void BelongsToClip<TLink, TClip>(EntityTypeBuilder<TLink> entity, string clip, string? links = null) where TLink : class where TClip : class =>
        entity.HasOne<TClip>(clip).WithMany(links).HasForeignKey(clip + "Id").OnDelete(DeleteBehavior.Cascade);

    /// <summary>Points at the movie's cast link, so leaving the cast leaves the movie's clips (DB cascade).</summary>
    private static void BelongsToCast<TLink>(EntityTypeBuilder<TLink> entity) where TLink : class =>
        entity.HasOne<MovieActor>(nameof(SceneActor.MovieActor))
            .WithMany()
            .HasForeignKey(nameof(SceneActor.MovieId), nameof(SceneActor.ActorId))
            .OnDelete(DeleteBehavior.Cascade);

    private static void BelongsToTag<TLink>(EntityTypeBuilder<TLink> entity) where TLink : class =>
        entity.HasOne<Tag>(nameof(SceneTag.Tag)).WithMany().HasForeignKey(nameof(SceneTag.TagId)).OnDelete(DeleteBehavior.Cascade);

    /// <summary>Makes a column compare case-insensitively, so its unique index rejects a case-only duplicate and an equality
    /// lookup can seek it. SQLite: the NOCASE collation (ASCII case only).</summary>
    protected virtual void CaseInsensitive(PropertyBuilder property) => property.UseCollation("NOCASE");

    /// <summary>Marks a column holding a file's timestamp, which change detection compares for equality (or ordering) with
    /// the file system's own value, to the tick. SQLite stores every <see cref="DateTime"/> with full precision already.
    /// Every such column's name contains <c>LastWrite</c>.</summary>
    protected virtual void FileTimestamp(PropertyBuilder property)
    {
    }

    /// <summary>Whether <see cref="Movie.DateAddedColumn"/> is stored. SQLite indexes a virtual column, so it isn't.</summary>
    protected virtual bool StoresDateAdded => false;

    /// <summary>Registers the provider's translations of <see cref="DbText"/>.</summary>
    protected virtual void RegisterDbFunctions(ModelBuilder modelBuilder) =>
        DbText.RegisterSqlite(modelBuilder, this.GetService<IRelationalTypeMappingSource>());
}
