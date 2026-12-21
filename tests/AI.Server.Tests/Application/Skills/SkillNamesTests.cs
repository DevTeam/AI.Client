namespace AI.Application.Tests.Skills;

using AI.Contracts.Skills;
using Shouldly;
using Xunit;

public class SkillNamesTests
{
    // The Agent Skills name rule: 1 to 64 lowercase letters, digits and hyphens, with no hyphen at
    // either end and no two in a row; a digit may come first.
    [Theory]
    [InlineData("a")]
    [InlineData("pdf-processing")]
    [InlineData("1c-code")]
    [InlineData("1c")]
    [InlineData("123")]
    public void ShouldAcceptANameInTheAgentSkillsForm(string name) => SkillNames.IsSlug(name).ShouldBeTrue();

    [Theory]
    [InlineData("")]
    [InlineData("-pdf")]
    [InlineData("pdf-")]
    [InlineData("pdf--processing")]
    [InlineData("PDF-processing")]
    [InlineData("pdf_tools")]
    [InlineData("pdf tools")]
    public void ShouldRejectANameOutsideTheAgentSkillsForm(string name) => SkillNames.IsSlug(name).ShouldBeFalse();

    [Fact]
    public void ShouldBoundTheNameLengthLikeTheAgentSkillsFormat()
    {
        SkillNames.IsSlug(new string('a', 64)).ShouldBeTrue();
        SkillNames.IsSlug(new string('a', 65)).ShouldBeFalse();
    }

    [Fact]
    public void ShouldKeepADigitFirstIdAndMakeAnIdFromATitle()
    {
        // The format has no id field: a name that is already an id stays as it is, and a title is
        // turned into one, with "1C" at the start kept as a digit.
        SkillNames.IdFromName("1c-code").ShouldBe("1c-code");
        SkillNames.IdFromName("1C code").ShouldBe("1c-code");
        SkillNames.IdFromName("PDF tools").ShouldBe("pdf-tools");
        SkillNames.IdFromName("Release notes (2)").ShouldBe("release-notes-2");
    }
}
