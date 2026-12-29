using System.Globalization;
using System.Numerics;

namespace Javbuddy.Services.Infrastructure;

/// <summary>The one place configuration values are parsed: typed reads of an environment/appsettings key
/// ("Section:Key", env form "Section__Key") that fall back to null/empty when it is unset or malformed, so the
/// setting's saved value or default applies instead. Numbers are always read with the invariant culture (<c>1.5</c>,
/// whatever the container's <c>LANG</c>). A malformed value isn't silent: ConfigurationDiagnostics logs a warning
/// for it at startup.</summary>
public static class EnvConfig
{
    /// <summary>What <see cref="GetBool"/> accepts, for warnings and docs.</summary>
    public const string AcceptedBools = "true/false, 1/0, yes/no or on/off";

    /// <summary>A switch: <see cref="AcceptedBools"/>, case-insensitive.</summary>
    public static bool? GetBool(IConfiguration configuration, string key) => ParseBool(configuration[key]);

    public static bool? ParseBool(string? raw) => raw?.Trim().ToUpperInvariant() switch
    {
        "TRUE" or "1" or "YES" or "ON" => true,
        "FALSE" or "0" or "NO" or "OFF" => false,
        _ => null,
    };

    /// <summary>A whole number, or null when unset, malformed or outside <paramref name="minimum"/> to
    /// <paramref name="maximum"/>.</summary>
    public static int? GetInt(IConfiguration configuration, string key, int minimum = int.MinValue, int maximum = int.MaxValue) =>
        int.TryParse(configuration[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= minimum && value <= maximum
            ? value
            : null;

    /// <summary>A whole number, lowered to <paramref name="maximum"/>, or null when unset, malformed or below
    /// <paramref name="minimum"/>. For a setting where a huge number means "as long as possible", so ignoring it would do
    /// the opposite.</summary>
    public static int? GetCappedInt(IConfiguration configuration, string key, int minimum, int maximum) =>
        BigInteger.TryParse(configuration[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= minimum
            ? (int)BigInteger.Min(value, maximum)
            : null;

    /// <summary>A finite number with a <c>.</c> decimal point, or null when unset or malformed (or not above zero
    /// when <paramref name="positive"/>).</summary>
    public static double? GetDouble(IConfiguration configuration, string key, bool positive = false) =>
        double.TryParse(configuration[key], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) && (!positive || value > 0)
            ? value
            : null;

    /// <summary>One of <typeparamref name="TEnum"/>'s members by name (case-insensitive) or number, or null.</summary>
    public static TEnum? GetEnum<TEnum>(IConfiguration configuration, string key) where TEnum : struct, Enum =>
        configuration[key]?.Trim() is { Length: > 0 } raw
            && Enum.TryParse<TEnum>(raw, ignoreCase: true, out var value) && Enum.IsDefined(value)
            ? value
            : null;

    /// <summary>Whether <paramref name="key"/> holds a non-blank value (well-formed or not).</summary>
    public static bool IsPresent(IConfiguration configuration, string key) => !string.IsNullOrWhiteSpace(configuration[key]);

    /// <summary>Whether every given value is set (non-blank): an integration configured entirely from the
    /// environment needs all of its required fields.</summary>
    public static bool AllSet(params string?[] values) => values.All(v => !string.IsNullOrWhiteSpace(v));

    /// <summary>A list setting in any form .NET configuration offers: array entries (<c>Key__0</c>, JSON array
    /// in appsettings) or one string, which <paramref name="parseScalar"/> splits (JSON, comma or newline).</summary>
    public static List<string> GetList(IConfiguration configuration, string key, Func<string, List<string>> parseScalar)
    {
        var children = configuration.GetSection(key).GetChildren()
            .Select(c => c.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!.Trim())
            .ToList();
        if (children.Count > 0)
        {
            return children;
        }

        var scalar = configuration[key];
        return string.IsNullOrWhiteSpace(scalar) ? [] : parseScalar(scalar);
    }

    /// <summary>The longest interval <see cref="GetInterval"/> returns (100 years). A much longer one doesn't fit in a date
    /// when it's added to now or subtracted from it, which would stop the scheduler.</summary>
    public static readonly TimeSpan MaxInterval = TimeSpan.FromDays(36500);

    /// <summary>A polling interval setting: a positive number in the unit <paramref name="fromValue"/> converts
    /// (e.g. <c>TimeSpan.FromSeconds</c>), raised to <paramref name="minimum"/> and lowered to
    /// <see cref="MaxInterval"/>. Null when unset, malformed or not positive.</summary>
    public static TimeSpan? GetInterval(IConfiguration configuration, string key, Func<double, TimeSpan> fromValue, TimeSpan minimum)
    {
        if (GetDouble(configuration, key, positive: true) is not { } value) return null;

        TimeSpan interval;
        try
        {
            interval = fromValue(value);
        }
        catch (OverflowException)
        {
            return MaxInterval;
        }
        return interval > MaxInterval ? MaxInterval : interval < minimum ? minimum : interval;
    }
}
