using System.Text;
using System.Xml;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Nfo;

public enum NfoWriteStatus
{
    Saved,
    FileChanged,
    ReadOnly,
    NotFound,
}

/// <summary>Outcome of an NfoFileWriter write. LastWriteUtc/Size are the written file's
/// fingerprint, PreviousContent is the text it replaced and Content the text written (for NfoHistoryService), all set only
/// when Status is Saved. A write of what the file already holds is Saved too, without touching it.</summary>
public sealed record NfoWriteResult(
    NfoWriteStatus Status,
    DateTime? LastWriteUtc = null,
    long? Size = null,
    string? PreviousContent = null,
    string? Content = null);

/// <summary>The single path for every movie .nfo write. Writes the new content to a
/// sibling "{nfo}.{guid}.tmp" file (unique per write, flushed to disk), then swaps it into place
/// with File.Replace. Writes to the same .nfo from this process are serialized (read, compare,
/// write and swap run under one per-path lock), so two writers can never swap in each other's
/// half-written temp file. On Unix File.Replace
/// rename()s the temp file over the .nfo, so the .nfo itself is never missing or half-written —
/// a media server scanning the folder mid-write sees either the old or the new file. If anything
/// fails, the temp file is removed and the original is left untouched. No backup file is left in
/// the media folder: the replaced content is returned instead, for the caller to keep as an
/// NfoGeneration. Unlike the in-place overwrite this replaced, it needs write access to the folder
/// (for the temp file), not just to the .nfo; the .nfo's Unix file mode is carried over where the
/// share allows chmod, its owner is not.
///
/// Only ever overwrites an existing, writable .nfo: a missing file (NotFound) or one with the
/// read-only attribute (ReadOnly) is refused without touching the folder.</summary>
public static class NfoFileWriter
{
    private const string TempSuffix = ".tmp";

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private static readonly Dictionary<string, PathLock> PathLocks = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <summary>Writes <paramref name="content"/> as UTF-8 (no BOM), with an XML declaration that names another
    /// encoding corrected to say so. When <paramref name="expectedContent"/> is given, the file is re-read first and nothing is written
    /// (FileChanged) unless it still matches exactly, so a save never clobbers an edit made after
    /// the editor or the conflict review was opened. It is compared again right before the swap, so
    /// an edit made while the new content was being written is kept too. That check and the swap
    /// aren't one atomic step: only an edit in the instant between them can still be replaced.</summary>
    public static async Task<NfoWriteResult> WriteTextAsync(
        string nfoPath, string content, string? expectedContent, CancellationToken ct)
    {
        return await WriteAsync(nfoPath, expectedContent, async (stream, token) =>
        {
            await using var writer = new StreamWriter(stream, Utf8NoBom, leaveOpen: true);
            await writer.WriteAsync(NfoText.DeclareUtf8(content).AsMemory(), token);
        }, ct);
    }

    /// <summary>Creates a new .nfo with <paramref name="content"/> (UTF-8, no BOM). Never overwrites: returns false when
    /// a file already exists at <paramref name="nfoPath"/>, so it can't clobber an .nfo that appeared after the caller
    /// checked. Written through a sibling temp file and moved into place, so a media server never sees it half-written.</summary>
    public static async Task<bool> CreateTextAsync(string nfoPath, string content, CancellationToken ct)
    {
        using var pathLock = await AcquireAsync(nfoPath, ct);
        if (File.Exists(nfoPath)) return false;

        var tempPath = NewTempPath(nfoPath);
        try
        {
            await using (var stream = OpenNewTemp(tempPath))
            {
                var bytes = Utf8NoBom.GetBytes(content);
                await stream.WriteAsync(bytes, ct);
                await stream.FlushAsync(ct);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, nfoPath, overwrite: false);
            return true;
        }
        catch (IOException) when (File.Exists(nfoPath))
        {
            return false;
        }
        finally
        {
            BestEffortFile.TryDeleteFile(tempPath);
        }
    }

    /// <summary>Serializes <paramref name="nfo"/> as-is — no re-indenting, so a document loaded
    /// with LoadOptions.PreserveWhitespace keeps the on-disk formatting it came with, line endings
    /// included, and the XML declaration is written only if the document has one. Nothing is written
    /// (FileChanged) when the file no longer holds the text the document was loaded from.</summary>
    public static async Task<NfoWriteResult> WriteXmlAsync(string nfoPath, NfoDocument nfo, CancellationToken ct)
    {
        var doc = nfo.Xml;
        return await WriteAsync(nfoPath, nfo.Text, async (stream, token) =>
        {
            var settings = new XmlWriterSettings
            {
                Async = true,
                Indent = false,
                OmitXmlDeclaration = doc.Declaration is null,
                Encoding = Utf8NoBom,
                // Parsing turns every line ending into \n.
                NewLineChars = FirstLineEnding(nfo.Text),
            };
            await using var writer = XmlWriter.Create(stream, settings);
            await doc.SaveAsync(writer, token);
        }, ct);
    }

    private static string FirstLineEnding(string text) =>
        text.IndexOf('\n') is var end and > 0 && text[end - 1] == '\r' ? "\r\n" : "\n";

    private static async Task<NfoWriteResult> WriteAsync(
        string nfoPath,
        string? expectedContent,
        Func<Stream, CancellationToken, Task> writeContent,
        CancellationToken ct)
    {
        using var pathLock = await AcquireAsync(nfoPath, ct);
        var info = new FileInfo(nfoPath);
        if (!info.Exists) return new NfoWriteResult(NfoWriteStatus.NotFound);
        if (info.IsReadOnly) return new NfoWriteResult(NfoWriteStatus.ReadOnly);

        if (expectedContent is not null && !await HoldsAsync(nfoPath, expectedContent, ct))
        {
            return new NfoWriteResult(NfoWriteStatus.FileChanged);
        }

        var tempPath = NewTempPath(nfoPath);
        string previousContent;
        string content;
        try
        {
            await using (var stream = OpenNewTemp(tempPath))
            {
                await writeContent(stream, ct);
                await stream.FlushAsync(ct);
                // On disk before the rename, so a crash or power cut right after the swap can't
                // leave an empty .nfo where the old one was.
                stream.Flush(flushToDisk: true);
            }

            // The swapped-in file is the temp file's inode, so it would otherwise carry the
            // process umask's default mode instead of the .nfo's own (e.g. a group-writable
            // 0664 shared library file silently turning 0644). Windows' ReplaceFile already
            // carries the original's attributes/ACLs over itself.
            LibraryFile.TryCopyUnixMode(nfoPath, tempPath);

            // Read as late as possible, so the returned history is what the swap really replaced.
            if (expectedContent is not null && !await HoldsAsync(nfoPath, expectedContent, ct))
            {
                BestEffortFile.TryDeleteFile(tempPath);
                return new NfoWriteResult(NfoWriteStatus.FileChanged);
            }
            previousContent = expectedContent ?? await NfoText.ReadAsync(nfoPath, ct);
            content = await NfoText.ReadAsync(tempPath, ct);
            if (content == previousContent
                && (await File.ReadAllBytesAsync(tempPath, ct)).AsSpan().SequenceEqual(await File.ReadAllBytesAsync(nfoPath, ct)))
            {
                BestEffortFile.TryDeleteFile(tempPath);
            }
            else
            {
                File.Replace(tempPath, nfoPath, destinationBackupFileName: null);
            }
        }
        catch
        {
            BestEffortFile.TryDeleteFile(tempPath);
            throw;
        }

        var written = new FileInfo(nfoPath);
        return new NfoWriteResult(NfoWriteStatus.Saved, written.LastWriteTimeUtc, written.Length, previousContent, content);
    }

    /// <summary>A temp name no other write uses: "{nfo}.{guid}.tmp".</summary>
    private static string NewTempPath(string nfoPath) => $"{nfoPath}.{Guid.NewGuid():N}{TempSuffix}";

    // CreateNew: the name is fresh, so finding a file there means something is wrong — never truncate it.
    private static FileStream OpenNewTemp(string tempPath) =>
        new(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 4096, useAsync: true);

    /// <summary>Takes the per-path lock for <paramref name="nfoPath"/>; dispose the result to release
    /// it. Entries are reference-counted and dropped when the last holder releases, so the table only
    /// ever holds the .nfo files being written right now.</summary>
    private static async Task<IDisposable> AcquireAsync(string nfoPath, CancellationToken ct)
    {
        var key = Path.GetFullPath(nfoPath);
        PathLock entry;
        lock (PathLocks)
        {
            if (!PathLocks.TryGetValue(key, out entry!))
            {
                entry = new PathLock();
                PathLocks[key] = entry;
            }
            entry.RefCount++;
        }

        try
        {
            await entry.Semaphore.WaitAsync(ct);
        }
        catch
        {
            Release(key, entry, held: false);
            throw;
        }

        return new PathLockHandle(key, entry);
    }

    private static void Release(string key, PathLock entry, bool held)
    {
        if (held) entry.Semaphore.Release();
        lock (PathLocks)
        {
            if (--entry.RefCount == 0)
            {
                PathLocks.Remove(key);
            }
        }
    }

    private sealed class PathLock
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        public int RefCount { get; set; }
    }

    private sealed class PathLockHandle(string key, PathLock entry) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                Release(key, entry, held: true);
            }
        }
    }

    private static async Task<bool> HoldsAsync(string path, string expectedContent, CancellationToken ct)
    {
        try
        {
            return NfoText.AreSame(await NfoText.ReadAsync(path, ct), expectedContent);
        }
        catch (NfoEncodingException)
        {
            // The expected text was readable, so this is something else's.
            return false;
        }
    }
}
