using Microsoft.AspNetCore.Http.Metadata;

namespace Javbuddy.Startup;

/// <summary>Endpoint metadata the status code pages middleware (UseStatusCodePagesWithReExecute) checks to leave a
/// response alone.</summary>
internal sealed class SkipStatusCodePages : ISkipStatusCodePagesMetadata;
