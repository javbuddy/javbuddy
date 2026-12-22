using Javbuddy.E2ETests.Support;

[assembly: CollectionBehavior(DisableTestParallelization = true, MaxParallelThreads = 1)]

namespace Javbuddy.E2ETests.Fixtures;

[CollectionDefinition(Name)]
[TestTrace]
public sealed class E2ECollection : ICollectionFixture<E2EFixture>
{
    public const string Name = "E2E";
}
