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
    public DbSet<MovieFile> MovieFiles => Set<MovieFile>();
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
    public DbSet<BackupSettings> BackupSettings => Set<BackupSettings>();
    public DbSet<ApexPlaybackSettings> ApexPlaybackSettings => Set<ApexPlaybackSettings>();
    public DbSet<DeoVrSettings> DeoVrSettings => Set<DeoVrSettings>();
    public DbSet<DeoVrGroup> DeoVrGroups => Set<DeoVrGroup>();
    public DbSet<PendingSceneRemoval> PendingSceneRemovals => Set<PendingSceneRemoval>();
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
            // (Status, DateAdded) also serves the status counts and Status filters; DateAdded alone the unfiltered sort.
            entity.HasIndex(nameof(Movie.Status), Movie.DateAddedColumn);
            entity.HasIndex(Movie.DateAddedColumn);
            entity.HasIndex(m => m.LocalRootPath);
            // A full index, not a partial one on <> 'None': the drift filter's IN (...) can't use the partial one.
            entity.HasIndex(m => m.NfoDriftKind);
            entity.HasIndex(m => m.ClipActorsStale).HasFilter("\"ClipActorsStale\"");
            entity.Property(m => m.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(m => m.NfoDriftKind).HasConversion<string>().HasMaxLength(20);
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
            var stringListComparer = new ValueComparer<List<string>>(
                (left, right) => left != null && right != null ? left.SequenceEqual(right) : left == right,
                urls => urls.Aggregate(0, (hash, url) => HashCode.Combine(hash, StringComparer.Ordinal.GetHashCode(url))),
                urls => urls.ToList());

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

        // Every column holding a movie code is NOCASE like Movie.Code, so a code written in one case is found and upserted
        // in another (the cache upsert's ON CONFLICT uses this unique index).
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

        modelBuilder.Entity<SceneActor>(entity =>
        {
            entity.HasKey(sceneActor => new { sceneActor.SceneId, sceneActor.ActorId });
            entity.HasIndex(sceneActor => new { sceneActor.MovieId, sceneActor.ActorId });
            entity.HasOne(sceneActor => sceneActor.Scene)
                .WithMany(scene => scene.SceneActors)
                .HasForeignKey(sceneActor => sceneActor.SceneId)
                .OnDelete(DeleteBehavior.Cascade);
            // Points at the movie's cast link, so leaving the cast leaves the scenes (DB cascade).
            entity.HasOne(sceneActor => sceneActor.MovieActor)
                .WithMany()
                .HasForeignKey(sceneActor => new { sceneActor.MovieId, sceneActor.ActorId })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SceneSuggestion>(entity =>
        {
            entity.HasIndex(suggestion => suggestion.MovieId);
            entity.Property(suggestion => suggestion.Source).HasConversion<string>().HasMaxLength(10);
            entity.HasOne(suggestion => suggestion.Movie)
                .WithMany()
                .HasForeignKey(suggestion => suggestion.MovieId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SceneTag>(entity =>
        {
            entity.HasKey(sceneTag => new { sceneTag.SceneId, sceneTag.TagId });
            entity.HasIndex(sceneTag => sceneTag.TagId);
            entity.HasOne(sceneTag => sceneTag.Scene)
                .WithMany(scene => scene.SceneTags)
                .HasForeignKey(sceneTag => sceneTag.SceneId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(sceneTag => sceneTag.Tag)
                .WithMany()
                .HasForeignKey(sceneTag => sceneTag.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ApexTag>(entity =>
        {
            entity.HasKey(apexTag => new { apexTag.ApexId, apexTag.TagId });
            entity.HasIndex(apexTag => apexTag.TagId);
            entity.HasOne(apexTag => apexTag.Apex)
                .WithMany(apex => apex.ApexTags)
                .HasForeignKey(apexTag => apexTag.ApexId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(apexTag => apexTag.Tag)
                .WithMany()
                .HasForeignKey(apexTag => apexTag.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ApexActor>(entity =>
        {
            entity.HasKey(apexActor => new { apexActor.ApexId, apexActor.ActorId });
            entity.HasIndex(apexActor => new { apexActor.MovieId, apexActor.ActorId });
            entity.HasOne(apexActor => apexActor.Apex)
                .WithMany(apex => apex.ApexActors)
                .HasForeignKey(apexActor => apexActor.ApexId)
                .OnDelete(DeleteBehavior.Cascade);
            // Points at the movie's cast link, so leaving the cast leaves the apexes (DB cascade).
            entity.HasOne(apexActor => apexActor.MovieActor)
                .WithMany()
                .HasForeignKey(apexActor => new { apexActor.MovieId, apexActor.ActorId })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<HighlightTag>(entity =>
        {
            entity.HasKey(highlightTag => new { highlightTag.HighlightId, highlightTag.TagId });
            entity.HasIndex(highlightTag => highlightTag.TagId);
            entity.HasOne(highlightTag => highlightTag.Highlight)
                .WithMany(highlight => highlight.HighlightTags)
                .HasForeignKey(highlightTag => highlightTag.HighlightId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(highlightTag => highlightTag.Tag)
                .WithMany()
                .HasForeignKey(highlightTag => highlightTag.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<HighlightActor>(entity =>
        {
            entity.HasKey(highlightActor => new { highlightActor.HighlightId, highlightActor.ActorId });
            entity.HasIndex(highlightActor => new { highlightActor.MovieId, highlightActor.ActorId });
            entity.HasOne(highlightActor => highlightActor.Highlight)
                .WithMany(highlight => highlight.HighlightActors)
                .HasForeignKey(highlightActor => highlightActor.HighlightId)
                .OnDelete(DeleteBehavior.Cascade);
            // Points at the movie's cast link, so leaving the cast leaves the highlights (DB cascade).
            entity.HasOne(highlightActor => highlightActor.MovieActor)
                .WithMany()
                .HasForeignKey(highlightActor => new { highlightActor.MovieId, highlightActor.ActorId })
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Stored effective actors, keyed like the own-actor links; the (ActorId, owner) index
        // serves the wall's Actor filter, EF's (MovieId, ActorId) FK index the actress-attribute options.
        modelBuilder.Entity<SceneEffectiveActor>(entity =>
        {
            entity.HasKey(row => new { row.SceneId, row.ActorId });
            entity.HasIndex(row => new { row.ActorId, row.SceneId });
            entity.HasOne(row => row.Scene)
                .WithMany()
                .HasForeignKey(row => row.SceneId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.MovieActor)
                .WithMany()
                .HasForeignKey(row => new { row.MovieId, row.ActorId })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<HighlightEffectiveActor>(entity =>
        {
            entity.HasKey(row => new { row.HighlightId, row.ActorId });
            entity.HasIndex(row => new { row.ActorId, row.HighlightId });
            entity.HasOne(row => row.Highlight)
                .WithMany()
                .HasForeignKey(row => row.HighlightId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.MovieActor)
                .WithMany()
                .HasForeignKey(row => new { row.MovieId, row.ActorId })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ApexEffectiveActor>(entity =>
        {
            entity.HasKey(row => new { row.ApexId, row.ActorId });
            entity.HasIndex(row => new { row.ActorId, row.ApexId });
            entity.HasOne(row => row.Apex)
                .WithMany()
                .HasForeignKey(row => row.ApexId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.MovieActor)
                .WithMany()
                .HasForeignKey(row => new { row.MovieId, row.ActorId })
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Tags passed down (ClipTagInheritance): a clip's opt-outs, and the stored inherited tags ClipActorSync keeps
        // for the wall's filters. MovieId indexes serve the per-movie refresh, (TagId, owner) the filters.
        modelBuilder.Entity<SceneTagExclusion>(entity =>
        {
            entity.HasKey(row => new { row.SceneId, row.TagId });
            entity.HasIndex(row => new { row.TagId, row.SceneId });
            entity.HasIndex(row => row.MovieId);
            entity.HasOne(row => row.Scene)
                .WithMany()
                .HasForeignKey(row => row.SceneId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.Tag)
                .WithMany()
                .HasForeignKey(row => row.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<HighlightTagExclusion>(entity =>
        {
            entity.HasKey(row => new { row.HighlightId, row.TagId });
            entity.HasIndex(row => new { row.TagId, row.HighlightId });
            entity.HasIndex(row => row.MovieId);
            entity.HasOne(row => row.Highlight)
                .WithMany()
                .HasForeignKey(row => row.HighlightId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.Tag)
                .WithMany()
                .HasForeignKey(row => row.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ApexTagExclusion>(entity =>
        {
            entity.HasKey(row => new { row.ApexId, row.TagId });
            entity.HasIndex(row => new { row.TagId, row.ApexId });
            entity.HasIndex(row => row.MovieId);
            entity.HasOne(row => row.Apex)
                .WithMany()
                .HasForeignKey(row => row.ApexId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.Tag)
                .WithMany()
                .HasForeignKey(row => row.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SceneInheritedTag>(entity =>
        {
            entity.HasKey(row => new { row.SceneId, row.TagId });
            entity.HasIndex(row => new { row.TagId, row.SceneId });
            entity.HasIndex(row => row.MovieId);
            entity.HasOne(row => row.Scene)
                .WithMany()
                .HasForeignKey(row => row.SceneId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.Tag)
                .WithMany()
                .HasForeignKey(row => row.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<HighlightInheritedTag>(entity =>
        {
            entity.HasKey(row => new { row.HighlightId, row.TagId });
            entity.HasIndex(row => new { row.TagId, row.HighlightId });
            entity.HasIndex(row => row.MovieId);
            entity.HasOne(row => row.Highlight)
                .WithMany()
                .HasForeignKey(row => row.HighlightId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.Tag)
                .WithMany()
                .HasForeignKey(row => row.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ApexInheritedTag>(entity =>
        {
            entity.HasKey(row => new { row.ApexId, row.TagId });
            entity.HasIndex(row => new { row.TagId, row.ApexId });
            entity.HasIndex(row => row.MovieId);
            entity.HasOne(row => row.Apex)
                .WithMany()
                .HasForeignKey(row => row.ApexId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.Tag)
                .WithMany()
                .HasForeignKey(row => row.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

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

        modelBuilder.Entity<SceneActorTag>(entity =>
        {
            entity.HasKey(row => new { row.SceneId, row.ActorId, row.TagId });
            entity.HasIndex(row => new { row.TagId, row.ActorId, row.SceneId });
            entity.HasOne(row => row.Scene)
                .WithMany()
                .HasForeignKey(row => row.SceneId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.MovieActor)
                .WithMany()
                .HasForeignKey(row => new { row.MovieId, row.ActorId })
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.Tag)
                .WithMany()
                .HasForeignKey(row => row.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<HighlightActorTag>(entity =>
        {
            entity.HasKey(row => new { row.HighlightId, row.ActorId, row.TagId });
            entity.HasIndex(row => new { row.TagId, row.ActorId, row.HighlightId });
            entity.HasOne(row => row.Highlight)
                .WithMany()
                .HasForeignKey(row => row.HighlightId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.MovieActor)
                .WithMany()
                .HasForeignKey(row => new { row.MovieId, row.ActorId })
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.Tag)
                .WithMany()
                .HasForeignKey(row => row.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ApexActorTag>(entity =>
        {
            entity.HasKey(row => new { row.ApexId, row.ActorId, row.TagId });
            entity.HasIndex(row => new { row.TagId, row.ActorId, row.ApexId });
            entity.HasOne(row => row.Apex)
                .WithMany()
                .HasForeignKey(row => row.ApexId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.MovieActor)
                .WithMany()
                .HasForeignKey(row => new { row.MovieId, row.ActorId })
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.Tag)
                .WithMany()
                .HasForeignKey(row => row.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SceneEffectiveActorTag>(entity =>
        {
            entity.HasKey(row => new { row.SceneId, row.ActorId, row.TagId });
            entity.HasIndex(row => new { row.TagId, row.ActorId, row.SceneId });
            entity.HasOne(row => row.Scene)
                .WithMany()
                .HasForeignKey(row => row.SceneId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.MovieActor)
                .WithMany()
                .HasForeignKey(row => new { row.MovieId, row.ActorId })
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.Tag)
                .WithMany()
                .HasForeignKey(row => row.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<HighlightEffectiveActorTag>(entity =>
        {
            entity.HasKey(row => new { row.HighlightId, row.ActorId, row.TagId });
            entity.HasIndex(row => new { row.TagId, row.ActorId, row.HighlightId });
            entity.HasOne(row => row.Highlight)
                .WithMany()
                .HasForeignKey(row => row.HighlightId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.MovieActor)
                .WithMany()
                .HasForeignKey(row => new { row.MovieId, row.ActorId })
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.Tag)
                .WithMany()
                .HasForeignKey(row => row.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ApexEffectiveActorTag>(entity =>
        {
            entity.HasKey(row => new { row.ApexId, row.ActorId, row.TagId });
            entity.HasIndex(row => new { row.TagId, row.ActorId, row.ApexId });
            entity.HasOne(row => row.Apex)
                .WithMany()
                .HasForeignKey(row => row.ApexId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.MovieActor)
                .WithMany()
                .HasForeignKey(row => new { row.MovieId, row.ActorId })
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.Tag)
                .WithMany()
                .HasForeignKey(row => row.TagId)
                .OnDelete(DeleteBehavior.Cascade);
        });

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
