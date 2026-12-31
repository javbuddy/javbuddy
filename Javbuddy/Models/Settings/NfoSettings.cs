namespace Javbuddy.Models;

/// <summary>When Javbuddy writes its own metadata into an .nfo that differs from it, without being asked. Only drift that
/// comes from Javbuddy (<see cref="NfoDriftKind.JavbuddyChanged"/>) is ever written this way; an outside edit waits for
/// the user.</summary>
public enum NfoAutoResolveMode
{
    Never,

    /// <summary>Right after a movie's .nfo was imported, for what the import normalized (actor names, genres, a missing
    /// runtime).</summary>
    OnImport,

    /// <summary>As <see cref="OnImport"/>, and after every later change made in Javbuddy.</summary>
    Always,
}

/// <summary>Single-row settings for the .nfo files. Each field can be overridden by a <c>Nfo__&lt;Field&gt;</c> environment
/// variable (see NfoEnvConfig).</summary>
public sealed class NfoSettings
{
    public int Id { get; set; }

    public NfoAutoResolveMode AutoResolveDrift { get; set; } = NfoAutoResolveMode.Never;
}
