using Transcriber.Audio;
using Xunit;

namespace Transcriber.Tests;

public sealed class VoiceActivityChunkerTests
{
    private const int Rate = 16000;

    private static float[] MakeTone(int milliseconds, float amplitude)
    {
        var count = Rate * milliseconds / 1000;
        var samples = new float[count];
        for (var i = 0; i < count; i++)
            samples[i] = amplitude * MathF.Sin(2f * MathF.PI * 440f * i / Rate);
        return samples;
    }

    private static float[] MakeSilence(int milliseconds) =>
        new float[Rate * milliseconds / 1000];

    [Fact]
    public void PureSilence_NeverEmitsChunks()
    {
        var chunker = new VoiceActivityChunker(vadThreshold: 0.02f, silenceMs: 500, minSpeechMs: 400);

        var emitted = chunker.PushSamples(MakeSilence(3000));
        var flushed = chunker.Flush();

        Assert.Empty(emitted);
        Assert.Null(flushed);
    }

    [Fact]
    public void SpeechFollowedBySilence_EmitsSingleChunkWithPreRoll()
    {
        var chunker = new VoiceActivityChunker(
            vadThreshold: 0.02f,
            silenceMs: 500,
            minSpeechMs: 400,
            maxChunkSeconds: 10,
            preRollMs: 200);

        Assert.Empty(chunker.PushSamples(MakeSilence(400)));
        Assert.Empty(chunker.PushSamples(MakeTone(1000, 0.25f)));
        Assert.True(chunker.IsSpeechActive);

        var emitted = chunker.PushSamples(MakeSilence(600));
        var chunk = Assert.Single(emitted);

        // Should include pre-roll + speech + trailing silence (~1.7s total)
        Assert.InRange(chunk.Duration.TotalSeconds, 1.5, 1.9);
        Assert.False(chunker.IsSpeechActive);
    }

    [Fact]
    public void ShortNoiseBlip_IsFilteredOut()
    {
        var chunker = new VoiceActivityChunker(vadThreshold: 0.02f, silenceMs: 400, minSpeechMs: 450);

        chunker.PushSamples(MakeTone(150, 0.3f));
        var emitted = chunker.PushSamples(MakeSilence(500));

        Assert.Empty(emitted);
    }

    [Fact]
    public void ContinuousSpeech_FlushesAtMaxChunkDuration()
    {
        var chunker = new VoiceActivityChunker(vadThreshold: 0.02f, silenceMs: 700, minSpeechMs: 400, maxChunkSeconds: 3);

        var emitted = chunker.PushSamples(MakeTone(3500, 0.3f));

        var chunk = Assert.Single(emitted);
        Assert.InRange(chunk.Duration.TotalSeconds, 2.9, 3.1);
    }

    [Fact]
    public void Flush_ReturnsPendingSpeechAtStop()
    {
        var chunker = new VoiceActivityChunker(vadThreshold: 0.02f, silenceMs: 700, minSpeechMs: 400);

        Assert.Empty(chunker.PushSamples(MakeTone(900, 0.2f)));
        var tail = chunker.Flush();

        Assert.NotNull(tail);
        Assert.InRange(tail.Duration.TotalSeconds, 0.85, 0.95);
    }

    [Fact]
    public void ResampleLinear_Downsamples48kTo16kExactThreeToOne()
    {
        var input = new float[4800];
        Array.Fill(input, 0.5f);

        var output = AudioDecoder.ResampleLinear(input, 48000, 16000);

        Assert.Equal(1600, output.Length);
        Assert.All(output, s => Assert.InRange(s, 0.499f, 0.501f));
    }
}
