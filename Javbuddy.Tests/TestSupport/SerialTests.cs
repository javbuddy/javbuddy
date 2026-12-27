namespace Javbuddy.Tests.TestSupport;

/// <summary>The trait of every test class in a named collection. Those run one after another, so CI runs them
/// (<c>--filter "Run=Serial"</c>) in a job of their own, next to the classes that run in parallel.</summary>
public static class SerialTests
{
    public const string Trait = "Run";
    public const string Value = "Serial";
}
