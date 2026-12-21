namespace Javbuddy.Services.Backups;

/// <summary>What a backup archive says about itself in <c>backup.json</c>: the app version and the database's
/// latest applied migration (to refuse a backup from a newer build), row counts for the list's badges, and the
/// archive's <see cref="FormatVersion"/>. Backups written before the field existed have no <c>FormatVersion</c> and
/// read as version 1, which is what they are.</summary>
public sealed record BackupManifest(
    string AppVersion,
    DateTime CreatedUtc,
    string MigrationId,
    int Movies,
    int Actors,
    int Tags,
    int Scenes,
    int FormatVersion = BackupManifest.CurrentFormatVersion)
{
    /// <summary>The newest archive format this build writes and can restore. Bump it only when the archive's layout
    /// changes in a way an older build would misread (see docs/compatibility.md); a build refuses to restore a backup
    /// whose format is newer than this.</summary>
    public const int CurrentFormatVersion = 1;
}

public enum BackupKind
{
    Auto,
    Manual,
    PreRestore,

    /// <summary>The database as it was just before this build applied its pending migrations at startup. Like
    /// pre-restore backups, never deleted by retention.</summary>
    PreUpgrade,
}

public sealed record BackupEntry(string FileName, BackupKind Kind, long SizeBytes, BackupManifest Manifest);
