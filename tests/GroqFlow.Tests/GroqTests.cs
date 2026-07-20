using GroqFlow.Core;
using GroqFlow.Core.Groq;
using Xunit;
using AppContext = GroqFlow.Core.AppContext;

namespace GroqFlow.Tests;

// Port of the macOS build's GroqTests.swift. These encode the behavior contract
// of the prompts, guardrail, snippet matcher, and JSON extraction — keep them
// in sync with docs/mac-reference.
public class GroqTests
{
    private static string System(AppContext? ctx = null,
                                 StylePreset preset = StylePreset.Formal,
                                 IReadOnlyList<DictionaryEntry>? dict = null,
                                 bool smart = true) =>
        FormattingPrompt.System(ctx ?? AppContext.Empty, preset, dict ?? Array.Empty<DictionaryEntry>(), smart);

    // MARK: Formatting system prompt

    [Fact]
    public void SystemPromptRequestsJsonObject() =>
        Assert.Contains("{\"text\"", System());

    [Fact]
    public void SystemPromptIncludesDictionaryWords()
    {
        var sys = System(dict: new[] { new DictionaryEntry("Groq"), new DictionaryEntry("Xcode") });
        Assert.Contains("Groq", sys);
        Assert.Contains("Xcode", sys);
    }

    [Fact]
    public void SystemPromptDictionaryStarredFirst()
    {
        var sys = System(dict: new[]
        {
            new DictionaryEntry("alpha", Starred: false),
            new DictionaryEntry("beta", Starred: true),
        });
        var beta = sys.IndexOf("beta", StringComparison.Ordinal);
        var alpha = sys.IndexOf("alpha", StringComparison.Ordinal);
        Assert.True(beta >= 0);
        Assert.True(alpha >= 0);
        Assert.True(beta < alpha);
    }

    [Fact]
    public void SystemPromptDictionaryMisspellingPair()
    {
        var sys = System(dict: new[] { new DictionaryEntry("Kubernetes", Misspelling: "kubernetis") });
        Assert.Contains("kubernetis -> Kubernetes", sys);
    }

    [Fact]
    public void SystemPromptCodeCategoryLines()
    {
        var ctx = new AppContext("devenv", "Visual Studio", null, StyleCategory.Code);
        var sys = System(ctx, StylePreset.Casual).ToLowerInvariant();
        Assert.Contains("coding context", sys);
        Assert.Contains("do not auto-capitalize", sys);
    }

    [Fact]
    public void SystemPromptNonCodeOmitsCodeLines() =>
        Assert.DoesNotContain("do not auto-capitalize", System(preset: StylePreset.Casual).ToLowerInvariant());

    [Fact]
    public void SystemPromptPresetLines()
    {
        Assert.Contains("lowercase throughout", System(preset: StylePreset.VeryCasual));
        Assert.Contains("exclamation", System(preset: StylePreset.Excited).ToLowerInvariant());
        Assert.Contains("trailing period", System(preset: StylePreset.Formal).ToLowerInvariant());
    }

    [Fact]
    public void PresetDescriptionDistinct()
    {
        Assert.NotEqual(FormattingPrompt.PresetDescription(StylePreset.Casual),
                        FormattingPrompt.PresetDescription(StylePreset.VeryCasual));
        Assert.Contains("Very Casual", FormattingPrompt.PresetDescription(StylePreset.VeryCasual));
    }

    [Fact]
    public void SystemPromptSmartFormattingOffIsMinimal()
    {
        var sys = System(smart: false);
        Assert.Contains("minimal", sys.ToLowerInvariant());
        Assert.DoesNotContain("scratch that", sys);
    }

    [Fact]
    public void SystemPromptSmartFormattingOnHasBacktrackTriggers()
    {
        var sys = System();
        Assert.Contains("scratch that", sys);
        Assert.Contains("I mean", sys);
    }

    [Fact]
    public void SystemPromptNeverEmDash() =>
        Assert.Contains("never insert em dashes", System().ToLowerInvariant());

    [Fact]
    public void SystemPromptPrecedingTextGuidance()
    {
        var ctx = new AppContext(null, null, "the quick brown fox", StyleCategory.Other);
        var sys = System(ctx);
        Assert.Contains("the quick brown fox", sys);
        Assert.Contains("lowercase", sys.ToLowerInvariant());
    }

    // MARK: Command prompt

    [Fact]
    public void CommandSystemPromptShape()
    {
        var sys = FormattingPrompt.CommandSystem();
        Assert.Contains("{\"text\"", sys);
        Assert.Contains("replacement", sys.ToLowerInvariant());
    }

    // MARK: STT prompt

    [Fact]
    public void SttPromptContainsWords()
    {
        var prompt = FormattingPrompt.SttPrompt(
            new[] { new DictionaryEntry("Kubernetes"), new DictionaryEntry("Groq") }, AppContext.Empty);
        Assert.Contains("Kubernetes", prompt);
        Assert.Contains("Groq", prompt);
    }

    [Fact]
    public void SttPromptStarredFirst()
    {
        var prompt = FormattingPrompt.SttPrompt(new[]
        {
            new DictionaryEntry("alpha", Starred: false),
            new DictionaryEntry("beta", Starred: true),
        }, AppContext.Empty);
        Assert.True(prompt.IndexOf("beta", StringComparison.Ordinal) <
                    prompt.IndexOf("alpha", StringComparison.Ordinal));
    }

    [Fact]
    public void SttPromptTruncatesTo900Chars()
    {
        var dict = Enumerable.Range(0, 500).Select(i => new DictionaryEntry($"vocabularyword{i}")).ToArray();
        var prompt = FormattingPrompt.SttPrompt(dict, AppContext.Empty);
        Assert.NotEmpty(prompt);
        Assert.True(prompt.Length <= 900);
    }

    [Fact]
    public void SttPromptWithPrecedingContextStaysUnderCap()
    {
        var dict = Enumerable.Range(0, 500).Select(i => new DictionaryEntry($"vocabularyword{i}")).ToArray();
        var ctx = new AppContext(null, null, string.Concat(Enumerable.Repeat("context ", 400)), StyleCategory.Other);
        Assert.True(FormattingPrompt.SttPrompt(dict, ctx).Length <= 900);
    }

    [Fact]
    public void SttPromptEmptyDictionary() =>
        Assert.Equal("", FormattingPrompt.SttPrompt(Array.Empty<DictionaryEntry>(), AppContext.Empty));

    // MARK: Snippet matching

    private static readonly Snippet[] AddressSnippet = { new("my address", "123 Main St") };

    [Fact]
    public void SnippetExactMatch() =>
        Assert.Equal("123 Main St", FormattingService.MatchSnippet("my address", AddressSnippet));

    [Fact]
    public void SnippetCaseInsensitive() =>
        Assert.Equal("123 Main St",
            FormattingService.MatchSnippet("my address", new Snippet[] { new("My Address", "123 Main St") }));

    [Fact]
    public void SnippetPunctuationInsensitive() =>
        Assert.Equal("123 Main St", FormattingService.MatchSnippet("MY, ADDRESS!", AddressSnippet));

    [Fact]
    public void SnippetNoMatch() =>
        Assert.Null(FormattingService.MatchSnippet("something else entirely", AddressSnippet));

    [Fact]
    public void SnippetNearMatchOnLongerTrigger() =>
        Assert.Equal("Best, Ammon",
            FormattingService.MatchSnippet("signatur", new Snippet[] { new("signature", "Best, Ammon") }));

    [Fact]
    public void SnippetExactWinsOverFuzzy()
    {
        var snips = new Snippet[] { new("hello", "FUZZY"), new("hallo", "EXACT") };
        Assert.Equal("EXACT", FormattingService.MatchSnippet("hallo", snips));
    }

    [Fact]
    public void SnippetEmptyUtterance() =>
        Assert.Null(FormattingService.MatchSnippet("   ", AddressSnippet));

    // MARK: JSON extraction

    [Fact]
    public void ExtractPlainJson() =>
        Assert.Equal("hello world", FormattingService.ExtractText("{\"text\": \"hello world\"}"));

    [Fact]
    public void ExtractFencedJson() =>
        Assert.Equal("fenced value", FormattingService.ExtractText("```json\n{\"text\": \"fenced value\"}\n```"));

    [Fact]
    public void ExtractFencedNoLanguageTag() =>
        Assert.Equal("plain fence", FormattingService.ExtractText("```\n{\"text\": \"plain fence\"}\n```"));

    [Fact]
    public void ExtractJsonEmbeddedInProse() =>
        Assert.Equal("embedded",
            FormattingService.ExtractText("Here is your result: {\"text\": \"embedded\"} hope that helps"));

    [Fact]
    public void ExtractMalformedReturnsNull()
    {
        Assert.Null(FormattingService.ExtractText("not json at all"));
        Assert.Null(FormattingService.ExtractText("{\"text\": "));
        Assert.Null(FormattingService.ExtractText(""));
    }

    [Fact]
    public void ExtractMissingTextKeyReturnsNull() =>
        Assert.Null(FormattingService.ExtractText("{\"result\": \"nope\"}"));

    [Fact]
    public void ExtractPreservesUnicodeAndNewlines() =>
        Assert.Equal("line one\nline two é",
            FormattingService.ExtractText("{\"text\": \"line one\\nline two \\u00e9\"}"));

    // MARK: Basic sentence case fallback

    [Fact]
    public void BasicSentenceCase()
    {
        Assert.Equal("Hello there", FormattingService.BasicSentenceCase("hello there"));
        Assert.Equal("Spaced", FormattingService.BasicSentenceCase("  spaced  "));
        Assert.Equal("", FormattingService.BasicSentenceCase(""));
    }

    // MARK: Model identifiers

    [Fact]
    public void ModelIdentifiers()
    {
        Assert.Equal("whisper-large-v3-turbo", GroqModels.Stt);
        Assert.Equal("llama-3.3-70b-versatile", GroqModels.Formatter);
    }

    // MARK: Prompt injection hardening

    [Fact]
    public void UserMessageWrapsTranscriptInTags()
    {
        var msg = FormattingPrompt.UserMessage("hello world");
        Assert.Contains("<transcript>", msg);
        Assert.Contains("</transcript>", msg);
        Assert.Contains("hello world", msg);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SystemPromptDeclaresTranscriptTagsAsData(bool smart) =>
        Assert.Contains("<transcript>", System(smart: smart));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SystemPromptEndsWithNeverAnswerReminder(bool smart)
    {
        var last = System(smart: smart).Split('\n')[^1];
        Assert.Contains("never answer", last.ToLowerInvariant());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SystemPromptIncludesVerbatimExamples(bool smart) =>
        Assert.Contains("Come up with a few ideas for me.", System(smart: smart));

    // MARK: Formatting guardrail

    [Fact]
    public void GuardrailAcceptsNormalCleanup() =>
        Assert.True(FormattingService.PlausibleFormatting(
            "um so I think we should uh ship it tomorrow period",
            "I think we should ship it tomorrow."));

    [Fact]
    public void GuardrailAcceptsShortUtterancePunctuation() =>
        Assert.True(FormattingService.PlausibleFormatting("test test", "Test, test."));

    [Fact]
    public void GuardrailAcceptsNumberedListConversion() =>
        Assert.True(FormattingService.PlausibleFormatting(
            "first buy milk second buy eggs third call mom",
            "1. Buy milk\n2. Buy eggs\n3. Call mom"));

    [Fact]
    public void GuardrailAcceptsEmailAndNumberRewrites() =>
        Assert.True(FormattingService.PlausibleFormatting(
            "send an email to john dot smith at gmail dot com about the five hundred dollar invoice",
            "Send an email to john.smith@gmail.com about the $500 invoice."));

    [Fact]
    public void GuardrailRejectsOverlongOutput() =>
        Assert.False(FormattingService.PlausibleFormatting(
            "tell me about swift concurrency",
            string.Concat(Enumerable.Repeat("Swift concurrency uses async await and actors. ", 8))));

    // Regression: short answer slipped past the word-count gate ("Come up with a few
    // ideas for me." came back as "Here are a few ideas.").
    [Fact]
    public void GuardrailRejectsShortAnswer()
    {
        Assert.False(FormattingService.PlausibleFormatting(
            "Come up with a few ideas for me.", "Here are a few ideas."));
        Assert.False(FormattingService.PlausibleFormatting(
            "Come up with a few ideas for me.", "Here are a few ideas:"));
    }

    [Fact]
    public void GuardrailAcceptsSelfCorrectionRewrite() =>
        Assert.True(FormattingService.PlausibleFormatting(
            "send it Monday actually scratch that send it Tuesday",
            "Send it Tuesday."));

    [Fact]
    public void GuardrailAcceptsSpokenNumberConversion() =>
        Assert.True(FormattingService.PlausibleFormatting(
            "first buy milk second call mom",
            "1. Buy milk\n2. Call mom"));

    // Regression: real incident where the formatter answered the dictation instead of formatting it.
    [Fact]
    public void GuardrailRejectsAnswerToDictation()
    {
        const string raw = "I do some research on obsidian. I already have it downloaded on my laptop. But I want to start using it to make you smarter and more efficient and make codec smarter and more efficient. And I want to link you two together with them. I also want to link my work account for Claude and my personal Claude account together using that so that it remembers everything I'm working on on on both projects and between different computers as well. Do some research. Let me know what you think we should do. Give suggestions, ask questions, do whatever you need to do.";
        const string answer = "obsidian is a note-taking and knowledge management tool that allows users to create a graph database of notes and links between them. to integrate obsidian with codec, we could use the obsidian api to create a custom plugin that allows codec to interact with obsidian's database. this would enable codec to access and update obsidian notes, as well as create new links between notes. to link your work and personal claudes, we could use the claudes api to create a single, unified account that syncs data across both projects and computers. this would require setting up a single login credential that grants access to both accounts, and configuring the claudes api to sync data between the two accounts. before we proceed, can you confirm that you have the necessary permissions to integrate obsidian and claudes with codec, and that you are comfortable with the potential security implications of linking your work and personal accounts?";
        Assert.False(FormattingService.PlausibleFormatting(raw, answer));
    }
}
