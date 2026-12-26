namespace Javbuddy.Services.Common;

public static class ByteSizeFormatter
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    public static string Format(long bytes)
    {
        var (unitBytes, unit) = UnitFor(bytes);
        return $"{bytes / unitBytes:0.#} {unit}";
    }

    /// <summary>The unit <see cref="Format"/> writes <paramref name="bytes"/> in, and how many bytes one of it is.</summary>
    public static (double Bytes, string Name) UnitFor(long bytes)
    {
        var unitBytes = 1.0;
        var i = 0;
        while (bytes / unitBytes >= 1024 && i < Units.Length - 1)
        {
            unitBytes *= 1024;
            i++;
        }
        return (unitBytes, Units[i]);
    }
}
