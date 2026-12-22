using System.Reflection;
using Xunit.Sdk;

namespace Javbuddy.E2ETests.Support;

/// <summary>
/// Names the Playwright trace of each page after the test that opened it. Tracing is on when
/// <c>E2E_TRACE_DIR</c> names a folder (CI sets it, and uploads the failed tests' traces; open one with
/// <c>playwright.ps1 show-trace</c>). On the E2E collection definition, so it runs around every test in it.
/// </summary>
public sealed class TestTrace : BeforeAfterTestAttribute
{
    private static string? _test;
    private static int _pages;

    public static string? Directory { get; } =
        Environment.GetEnvironmentVariable("E2E_TRACE_DIR") is { Length: > 0 } value ? value : null;

    public override void Before(MethodInfo methodUnderTest) =>
        _test = $"{methodUnderTest.ReflectedType!.FullName}.{methodUnderTest.Name}";

    /// <summary><c>{Namespace.Class.Method}-{n}.zip</c>, or null when tracing is off. The CI workflow relies on this
    /// shape to match a trace to its test's result.</summary>
    public static string? NextPath() =>
        Directory is null ? null : Path.Combine(Directory, $"{_test}-{Interlocked.Increment(ref _pages)}.zip");
}
