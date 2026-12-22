namespace Javbuddy.Tests.TestSupport;

/// <summary>Test classes that hold the tag catalog lock (<c>TagNormalization.LockCatalogAsync</c>) for long, or need it
/// free. It is one lock for the whole process, whichever database a test uses, so a library-sized "Apply Rules" pass (up
/// to a minute on a busy CI runner) keeps every other test's tag writes waiting, and a test that expects such a write to
/// get as far as the database times out. Parallelization is off, so xUnit runs these classes one after another once every
/// parallel collection has finished.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TagCatalogIsolatedCollection
{
    public const string Name = "tag catalog lock (isolated)";
}
