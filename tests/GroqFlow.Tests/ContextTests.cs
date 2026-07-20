using GroqFlow.Core;
using GroqFlow.Core.Context;
using Xunit;

namespace GroqFlow.Tests;

// Windows analog of the Mac ContextTests: process-name classification and
// preceding-text truncation.
public class ContextTests
{
    [Theory]
    [InlineData("WhatsApp", StyleCategory.PersonalMessaging)]
    [InlineData("Telegram", StyleCategory.PersonalMessaging)]
    [InlineData("Signal", StyleCategory.PersonalMessaging)]
    [InlineData("slack", StyleCategory.WorkMessaging)]
    [InlineData("ms-teams", StyleCategory.WorkMessaging)]
    [InlineData("Discord", StyleCategory.WorkMessaging)]
    [InlineData("OUTLOOK", StyleCategory.Email)]
    [InlineData("olk", StyleCategory.Email)]
    [InlineData("thunderbird", StyleCategory.Email)]
    [InlineData("Code", StyleCategory.Code)]
    [InlineData("Cursor", StyleCategory.Code)]
    [InlineData("devenv", StyleCategory.Code)]
    [InlineData("WindowsTerminal", StyleCategory.Code)]
    [InlineData("pwsh", StyleCategory.Code)]
    [InlineData("notepad", StyleCategory.Other)]
    [InlineData("chrome", StyleCategory.Other)]
    [InlineData("explorer", StyleCategory.Other)]
    public void ClassifiesProcessNames(string process, StyleCategory expected) =>
        Assert.Equal(expected, ContextClassifier.CategoryForProcess(process));

    [Fact]
    public void ExeSuffixIsIgnored() =>
        Assert.Equal(StyleCategory.WorkMessaging, ContextClassifier.CategoryForProcess("Slack.exe"));

    [Fact]
    public void NullAndEmptyAreOther()
    {
        Assert.Equal(StyleCategory.Other, ContextClassifier.CategoryForProcess(null));
        Assert.Equal(StyleCategory.Other, ContextClassifier.CategoryForProcess(""));
        Assert.Equal(StyleCategory.Other, ContextClassifier.CategoryForProcess("   "));
    }

    [Fact]
    public void PrefixMatchCoversVariants()
    {
        Assert.Equal(StyleCategory.Code, ContextClassifier.CategoryForProcess("Code - Insiders"));
        Assert.Equal(StyleCategory.Email, ContextClassifier.CategoryForProcess("outlook365"));
    }

    // MARK: truncation

    [Fact]
    public void TruncateKeepsShortTextVerbatim() =>
        Assert.Equal("hello", ContextClassifier.TruncatePreceding("hello"));

    [Fact]
    public void TruncateKeepsLast300()
    {
        var text = new string('a', 400) + "END";
        var result = ContextClassifier.TruncatePreceding(text);
        Assert.NotNull(result);
        Assert.Equal(300, result!.Length);
        Assert.EndsWith("END", result);
    }

    [Fact]
    public void TruncateEmptyIsNull()
    {
        Assert.Null(ContextClassifier.TruncatePreceding(null));
        Assert.Null(ContextClassifier.TruncatePreceding(""));
    }

    [Fact]
    public void Exactly300CharsIsUntouched()
    {
        var text = new string('x', 300);
        Assert.Equal(text, ContextClassifier.TruncatePreceding(text));
    }
}
