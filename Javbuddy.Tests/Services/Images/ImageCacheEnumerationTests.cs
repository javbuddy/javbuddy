using Javbuddy.Services.Images;

namespace Javbuddy.Tests.Services.Images;

public class ImageCacheEnumerationTests
{
    [Fact]
    public void EnumerateFileInfos_ReturnsOnlyCacheFiles_FromShardFoldersInOnePass()
    {
        var root = Directory.CreateTempSubdirectory("javbuddy-enum-");
        try
        {
            var still = ILocalImageCache.ShardedPath(root.FullName, Guid.NewGuid());
            var preview = Path.ChangeExtension(ILocalImageCache.ShardedPath(root.FullName, Guid.NewGuid()), ".WEBM");
            var timeline = Path.ChangeExtension(ILocalImageCache.ShardedPath(root.FullName, Guid.NewGuid()), ".jpg");
            Write(still, 3);
            Write(preview, 5);
            Write(timeline, 7);
            Write(Path.Combine(Path.GetDirectoryName(still)!, "notes.txt"), 11);
            Write(still + ".tmp", 13);
            // A generator's temp file (an interrupted run leaves it behind) keeps the layout, so it's listed and swept.
            var leftoverTemp = ILocalImageCache.TempPath(ILocalImageCache.ShardedPath(root.FullName, Guid.NewGuid()));
            Write(leftoverTemp, 17);

            var files = ILocalImageCache.EnumerateFileInfos(root.FullName).ToList();

            Assert.Equal(new[] { still, preview, timeline, leftoverTemp }.Order(), files.Select(f => f.FullName).Order());
            Assert.Equal(32, files.Sum(f => f.Length));
            Assert.Equal(files.Select(f => f.FullName).Order(), ILocalImageCache.EnumerateFiles(root.FullName).Order());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task WriteFileAtomicallyAsync_ReplacesInOneStep_SoAnOpenReaderKeepsTheWholeOldFile()
    {
        var root = Directory.CreateTempSubdirectory("javbuddy-atomic-");
        try
        {
            var path = ILocalImageCache.ShardedPath(root.FullName, Guid.NewGuid());
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var oldBytes = Enumerable.Repeat((byte)1, 64 * 1024).ToArray();
            var newBytes = Enumerable.Repeat((byte)2, 32 * 1024).ToArray();
            await File.WriteAllBytesAsync(path, oldBytes);

            byte[] readByReader;
            await using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var head = new byte[1024];
                await reader.ReadExactlyAsync(head);

                // A reconversion of the same storage id while the image is being served.
                await ILocalImageCache.WriteFileAtomicallyAsync(path, newBytes, CancellationToken.None);

                using var rest = new MemoryStream();
                await reader.CopyToAsync(rest);
                readByReader = [.. head, .. rest.ToArray()];
            }

            if (!OperatingSystem.IsWindows())
            {
                // The open handle still sees the complete old file, never a truncated or mixed one.
                Assert.Equal(oldBytes, readByReader);
            }
            Assert.Equal(newBytes, await File.ReadAllBytesAsync(path));
            Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void EnumerateFileInfos_IgnoresEverythingOutsideTheCacheLayout()
    {
        // Regression for #265: only <two-hex shard>/<lowercase Guid "N" starting with that shard>.<webp|webm|jpg> is a
        // cache file. A durable file that happens to have a media extension is never listed, so never deleted.
        var root = Directory.CreateTempSubdirectory("javbuddy-enum-");
        try
        {
            var id = Guid.NewGuid().ToString("N");
            var otherShard = id[..2] == "00" ? "ff" : "00";
            string[] outside =
            [
                Path.Combine(root.FullName, id + ".webp"), // a Guid name, but not in a shard folder
                Path.Combine(root.FullName, "objects", "actor-images", id[..2], id + ".jpg"), // object store layout
                Path.Combine(root.FullName, "trickplay", "ABC-123", "main", "0.webp"), // trickplay sheet
                Path.Combine(root.FullName, "clip-exports", id + ".webm"), // clip-exports belongs to its own sweeper
                Path.Combine(root.FullName, id[..2], "cover.jpg"), // shard folder, non-Guid name
                Path.Combine(root.FullName, id[..2], id.ToUpperInvariant() + ".webp"), // not the lowercase form written
                Path.Combine(root.FullName, otherShard, id + ".webp"), // Guid in the wrong shard
                Path.Combine(root.FullName, id[..2], "nested", id + ".webp"), // deeper than the shard folder
                Path.Combine(root.FullName, id[..2], "cover.tmp.webp"), // a temp name, but not a Guid's
            ];
            foreach (var path in outside) Write(path, 1);

            Assert.Empty(ILocalImageCache.EnumerateFileInfos(root.FullName));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static void Write(string path, int length)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[length]);
    }
}
