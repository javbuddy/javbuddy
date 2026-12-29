using System.Buffers.Binary;

namespace Javbuddy.Services.Backups;

/// <summary>Tells whether two SQLite snapshots (<see cref="BackupDatabase.SnapshotAsync"/>) hold the same data. They must be
/// identical byte for byte, except for what a failed upgrade changes without changing any data, because EF Core adds and
/// deletes its migration lock row around it: the counters in the file header, and what a deleted row leaves behind in a
/// table page that has no rows. Any other difference counts as different data, even if it isn't: a needless backup costs
/// disk space, a missing one can cost data.</summary>
public static class SnapshotComparer
{
    // https://www.sqlite.org/fileformat2.html
    private const int HeaderLength = 100;
    private const byte TableLeafPage = 0x0D;
    private const int LeafPageHeaderLength = 8;

    public static async Task<bool> HoldSameDataAsync(Stream first, Stream second, CancellationToken ct)
    {
        var firstPage = new byte[HeaderLength];
        var secondPage = new byte[HeaderLength];
        if (await first.ReadAtLeastAsync(firstPage, HeaderLength, throwOnEndOfStream: false, ct) < HeaderLength
            || await second.ReadAtLeastAsync(secondPage, HeaderLength, throwOnEndOfStream: false, ct) < HeaderLength
            || !firstPage.AsSpan().StartsWith("SQLite format 3\0"u8))
        {
            return false;
        }
        ClearCounters(firstPage);
        ClearCounters(secondPage);
        if (!firstPage.AsSpan().SequenceEqual(secondPage))
        {
            return false;
        }

        var stored = BinaryPrimitives.ReadUInt16BigEndian(firstPage.AsSpan(16));
        var pageSize = stored == 1 ? 65536 : stored;
        if (pageSize < 512)
        {
            return false;
        }
        firstPage = new byte[pageSize];
        secondPage = new byte[pageSize];

        // The rest of page 1, then whole pages.
        for (var length = pageSize - HeaderLength; ; length = pageSize)
        {
            var read = await first.ReadAtLeastAsync(firstPage.AsMemory(0, length), length, throwOnEndOfStream: false, ct);
            if (await second.ReadAtLeastAsync(secondPage.AsMemory(0, length), length, throwOnEndOfStream: false, ct) != read)
            {
                return false;
            }
            if (read < length)
            {
                // The end, unless one of the files stops partway through a page.
                return read == 0 && length == pageSize;
            }
            if (!firstPage.AsSpan(0, length).SequenceEqual(secondPage.AsSpan(0, length))
                && !(length == pageSize && AreEmptyTablePages(firstPage, secondPage)))
            {
                return false;
            }
        }
    }

    /// <summary>Whether two files are the same byte for byte, whatever they hold.</summary>
    public static async Task<bool> AreIdenticalAsync(Stream first, Stream second, CancellationToken ct)
    {
        var firstPart = new byte[81920];
        var secondPart = new byte[firstPart.Length];
        while (true)
        {
            var read = await first.ReadAtLeastAsync(firstPart, firstPart.Length, throwOnEndOfStream: false, ct);
            if (await second.ReadAtLeastAsync(secondPart, secondPart.Length, throwOnEndOfStream: false, ct) != read
                || !firstPart.AsSpan(0, read).SequenceEqual(secondPart.AsSpan(0, read)))
            {
                return false;
            }
            if (read < firstPart.Length)
            {
                return true;
            }
        }
    }

    /// <summary>The change counter, and the "version-valid-for" number and SQLite version that go with it.</summary>
    private static void ClearCounters(byte[] header)
    {
        header.AsSpan(24, 4).Clear();
        header.AsSpan(92, 8).Clear();
    }

    /// <summary>Both are a table's leaf page without a single row, so nothing in the rest of the page is data. A page that
    /// isn't part of a tree starts with a page number instead, which only a database of over 100 GB could make look like one.</summary>
    private static bool AreEmptyTablePages(byte[] first, byte[] second) =>
        first[0] == TableLeafPage
        && BinaryPrimitives.ReadUInt16BigEndian(first.AsSpan(3)) == 0
        && first.AsSpan(0, LeafPageHeaderLength).SequenceEqual(second.AsSpan(0, LeafPageHeaderLength));
}
