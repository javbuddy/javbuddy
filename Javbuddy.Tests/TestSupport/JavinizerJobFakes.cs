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
}
