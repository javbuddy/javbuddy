using System.Net;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using NSubstitute;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Lookups of a substituted javinizer-go, as sorting a download reads them.</summary>
public static class JavinizerJobFakes
{
    /// <summary>A movie with everything the checks ask for.</summary>
    public static MovieViewDto CompleteMovie(string code) => new()
    {
        Id = code,
        Code = code,
        Title = "Paper Boats",
        Maker = "Sample Studio",
        ReleaseYear = 2024,
        Actresses = [new ActressViewDto { FirstName = "Sample" }],
    };

    public static BatchJobResponseDto Job(string jobId, string status, string destination, params MovieViewDto[] movies) => new()
    {
        Id = jobId,
        Status = status,
        Destination = destination,
        Results = movies.Select((movie, i) => new BatchFileResultDto { ResultId = $"r{i}", FilePath = $"/nowhere/downloads/{jobId}/{i}.mp4", Status = JavinizerJobStatus.Completed, Movie = movie }).ToDictionary(r => r.FilePath!),
    };

    /// <summary>The job <paramref name="jobId"/> has found <paramref name="movies"/>, which would all get a folder Javbuddy can
    /// read. No path in it exists.</summary>
    public static void HasLookup(this IJavinizerClient javinizer, string jobId, string status, params MovieViewDto[] movies)
    {
        javinizer.GetBatchJobAsync(jobId, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(true, Job(jobId, status, "/nowhere/library/jav", movies), null));
        javinizer.GetActressConflictsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new JavinizerActressConflictsResult(true, [], null));
        javinizer.PreviewOrganizeAsync(jobId, Arg.Any<string>(), Arg.Any<OrganizePreviewRequestDto>(), Arg.Any<CancellationToken>()).Returns(
            new JavinizerOrganizePreviewResult(true, new OrganizePreviewResponseDto { FolderName = movies.FirstOrDefault()?.Id }, null));
    }

    /// <summary>The folder <paramref name="path"/> has one video, of <paramref name="code"/>, and looking it up starts the job
    /// <paramref name="jobId"/>, which goes on running.</summary>
    public static void StartsLookup(this IJavinizerClient javinizer, string path, string jobId, string code)
    {
        javinizer.HasLookup(jobId, JavinizerJobStatus.Running);
        javinizer.ScanAsync(path, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new JavinizerScanResult(true,
            new ScanResponseDto { Files = [new() { Name = $"{code}.mp4", Path = $"{path}/{code}.mp4", Size = 2_900_000_000, Matched = true, MovieId = code }] }, null));
        javinizer.GetProfileAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new JavinizerProfileResult(false, null, null, HttpStatusCode.NotFound));
        javinizer.BatchScrapeAsync(Arg.Is<BatchScrapeRequestDto>(r => r != null && r.Files.Contains($"{path}/{code}.mp4")), Arg.Any<CancellationToken>()).Returns(
            new JavinizerBatchScrapeResult(true, new BatchScrapeResponseDto { JobId = jobId }, null));
    }

    /// <summary>javinizer-go asks who <paramref name="scraped"/> is in the movie <paramref name="code"/>, whom it knows as
    /// <paramref name="known"/>, until the conflict is settled.</summary>
    /// <returns>How it was settled; empty until then.</returns>
    public static IReadOnlyList<string> HasNameConflict(this IJavinizerClient javinizer, string code, long conflictId, string scraped, string known)
    {
        List<string> resolved = [];
        var conflict = new ActressConflictDto
        {
            Id = conflictId,
            Field = JavinizerConflictField.Name,
            ReportedValue = scraped,
            CanonicalValue = known,
            AllowedResolutions = [JavinizerConflictResolution.AddAlias, JavinizerConflictResolution.KeepKnown, JavinizerConflictResolution.UseScraped],
        };
        javinizer.GetActressConflictsAsync(code, Arg.Any<CancellationToken>()).Returns(_ => new JavinizerActressConflictsResult(true, resolved.Count == 0 ? [conflict] : [], null));
        javinizer.ResolveActressConflictAsync(conflictId, Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            resolved.Add(call.ArgAt<string>(1));
            return OperationResult.Ok();
        });
        return resolved;
    }
}
