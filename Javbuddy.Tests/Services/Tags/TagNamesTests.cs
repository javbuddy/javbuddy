using Javbuddy.Services.Tags;

namespace Javbuddy.Tests.Services.Tags;

public class TagNamesTests
{
    [Theory]
    [InlineData("Cosplay")]
    [InlineData("Night, rooftop")]
    [InlineData("Size #1")]
    [InlineData("長髪 > VR")]
    public void Refuse_AcceptsAnOrdinaryName(string name) => Assert.Null(TagNames.Refuse(name));

    // In one test, so that no control character ends up in a test's name.
    [Fact]
    public void Refuse_NamesTheCharacter_ButNeverRepeatsTheName()
    {
        (string Name, string Character)[] cases =
        [
            ("Play##Radio", "\"##\""),
            ("Play › Radio", "\"›\""),
            ("Play\nRadio", "a line break"),
            ("Play\r\nRadio", "a line break"),
            ("Play\u2028Radio", "a line break"),
            ("Play\tRadio", "a control character (U+0009)"),
            ("Play\u0007Radio", "a control character (U+0007)"),
            ("Play\u009bRadio", "a control character (U+009B)"),
            ("Play\u0007##Radio", "\"##\""),
        ];
        foreach (var (name, character) in cases)
        {
            var refusal = TagNames.Refuse(name);

            Assert.StartsWith($"A tag's name can't contain {character}", refusal);
            Assert.DoesNotContain(refusal!, char.IsControl);
            Assert.DoesNotContain("Radio", refusal);
        }
    }

    [Fact]
    public void Refuse_SaysWhatToDoForASubtag_OnlyForTheTwoSeparators()
    {
        Assert.EndsWith("To make a subtag, set its parent tag instead.", TagNames.Refuse("Play##Radio"));
        Assert.EndsWith("To make a subtag, send an id.", TagNames.Refuse("Play › Radio", "send an id"));
        Assert.DoesNotContain("subtag", TagNames.Refuse("Play\nRadio"));
    }

    [Theory]
    [InlineData("Radio", null)]
    [InlineData("Play##Radio", null)]
    [InlineData("Play##Radio##Silk", "A tag's name can't contain \"##\"")]
    [InlineData("Play##Radio › Silk", "A tag's name can't contain \"›\"")]
    [InlineData("##Radio", "A genre needs a name on both sides of \"##\"")]
    [InlineData("Play## ", "A genre needs a name on both sides of \"##\"")]
    public void RefuseGenre_TakesParentAndName(string genre, string? refusal)
    {
        if (refusal is null) Assert.Null(TagNames.RefuseGenre(genre));
        else Assert.StartsWith(refusal, TagNames.RefuseGenre(genre));
    }

    [Fact]
    public void Clean_TurnsLineBreaksAndControlCharactersIntoOneSpace_AndLeavesTheRest()
    {
        Assert.Equal("Big Hats", TagNames.Clean("Big\r\n      Hats"));
        Assert.Equal("Big Hats", TagNames.Clean("Big\u2028Hats\u0007"));
        Assert.Equal("Play ##Radio", TagNames.Clean("Play\n##Radio"));
        Assert.Equal("Play  ##  Radio › Silk", TagNames.Clean("Play  ##  Radio › Silk"));
        Assert.Equal("Two  spaces stay", TagNames.Clean("Two  spaces\tstay"));
        Assert.Equal("", TagNames.Clean("\u0001\n"));
    }
}
