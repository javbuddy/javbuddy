using System.Reflection;

namespace Javbuddy.Tests.TestSupport;

public sealed class SerialTestsTests
{
    [Fact]
    public void ClassesInANamedCollection_AndOnlyThose_HaveTheSerialTrait()
    {
        var wrong = typeof(SerialTestsTests).Assembly.GetTypes()
            .Where(t => Has<CollectionAttribute>(t) != Has<TraitAttribute>(t, SerialTests.Trait, SerialTests.Value))
            .Select(t => t.FullName)
            .Order()
            .ToList();

        Assert.True(wrong.Count == 0,
            "A class with [Collection] needs [Trait(SerialTests.Trait, SerialTests.Value)], and no other class may have it:\n" + string.Join("\n", wrong));
    }

    private static bool Has<TAttribute>(Type type, params string[] arguments) =>
        type.GetCustomAttributesData().Any(a => a.AttributeType == typeof(TAttribute)
            && (arguments.Length == 0 || a.ConstructorArguments.Select(c => c.Value as string).SequenceEqual(arguments)));
}
