using GroqFlow.Core.Audio;
using Xunit;

namespace GroqFlow.Tests;

public class SilenceGateTests
{
    // MARK: energy gate

    [Fact]
    public void QuietRoomAmbientIsSilence() =>
        Assert.True(SilenceGate.IsSilence(0.003f));

    [Fact]
    public void NormalSpeechIsNotSilence() =>
        Assert.False(SilenceGate.IsSilence(0.05f));

    [Fact]
    public void QuietSpeechAboveThresholdPasses() =>
        Assert.False(SilenceGate.IsSilence(0.01f));

    // MARK: hallucination filter

    [Theory]
    [InlineData("Thank you.")]
    [InlineData("thank you")]
    [InlineData("Thanks for watching!")]
    [InlineData("THANK YOU FOR WATCHING")]
    [InlineData("you")]
    [InlineData("Bye.")]
    public void StockPhrasesOnQuietAudioAreHallucinations(string transcript) =>
        Assert.True(SilenceGate.IsLikelyHallucination(transcript, 0.01f));

    [Fact]
    public void StockPhraseOnLoudAudioIsKept()
    {
        // A genuine, clearly-spoken "thank you" must never be discarded.
        Assert.False(SilenceGate.IsLikelyHallucination("Thank you.", 0.06f));
    }

    [Fact]
    public void RealSentencesOnQuietAudioAreKept() =>
        Assert.False(SilenceGate.IsLikelyHallucination(
            "Can you send me the invoice for the Johnson job?", 0.01f));

    [Fact]
    public void ThresholdBoundary()
    {
        Assert.True(SilenceGate.IsLikelyHallucination("thank you", SilenceGate.HallucinationRms - 0.001f));
        Assert.False(SilenceGate.IsLikelyHallucination("thank you", SilenceGate.HallucinationRms));
    }
}
