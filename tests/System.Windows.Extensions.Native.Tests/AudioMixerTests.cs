using System.Buffers.Binary;
using System.Media.Internals;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

public sealed class AudioMixerTests
{
    [Fact]
    public void MixNextChunk_SumsMultipleVoicesAndClamps()
    {
        var mixer = new AudioMixer();
        WavAudioData wavA = CreateConstantFloatWav(0.75f, frames: 64);
        WavAudioData wavB = CreateConstantFloatWav(0.60f, frames: 64);

        using var voiceA = new AudioMixerVoice(wavA, loop: false);
        using var voiceB = new AudioMixerVoice(wavB, loop: false);

        Assert.True(mixer.Enqueue(voiceA));
        Assert.False(mixer.Enqueue(voiceB));

        float[] buffer = new float[AudioMixer.ChunkSamples];
        Assert.True(mixer.MixNextChunk(buffer, AudioMixer.ChunkFrames, out bool stopped));
        Assert.False(stopped);

        // First 64 stereo frames should be clamped to 1.0f (0.75 + 0.60 = 1.35 -> 1.0)
        for (int i = 0; i < 64 * 2; i++)
        {
            Assert.Equal(1.0f, buffer[i]);
        }

        // Remaining frames in the chunk should be silence
        Assert.Equal(0.0f, buffer[64 * 2]);

        mixer.FinishChunk();
        Assert.False(mixer.MixNextChunk(buffer, AudioMixer.ChunkFrames, out stopped));
        Assert.False(stopped);

        mixer.CompleteDeferred();
        voiceA.Wait();
        voiceB.Wait();
    }

    [Fact]
    public void StopVoice_SignalsStoppedByCallerAndCompletes()
    {
        var mixer = new AudioMixer();
        WavAudioData wav = CreateConstantFloatWav(0.25f, frames: 2048);
        using var voice = new AudioMixerVoice(wav, loop: true);

        Assert.True(mixer.Enqueue(voice));
        voice.Stop();

        float[] buffer = new float[AudioMixer.ChunkSamples];
        Assert.False(mixer.MixNextChunk(buffer, AudioMixer.ChunkFrames, out bool stopped));
        Assert.True(stopped);
    }

    [Fact]
    public void FailAllVoices_CompletesPendingVoices()
    {
        var mixer = new AudioMixer();
        WavAudioData wav = CreateConstantFloatWav(0.25f, frames: 2048);
        using var voice = new AudioMixerVoice(wav, loop: true);

        Assert.True(mixer.Enqueue(voice));
        mixer.FailAllVoices();

        voice.Wait();
    }

    [Fact]
    public void ConvertFloatToInt16_ClampsAndScales()
    {
        float[] src = [-2.0f, -1.0f, 0.0f, 0.5f, 1.0f, 2.0f];
        short[] dst = new short[src.Length];

        AudioMixer.ConvertFloatToInt16(src, dst);

        Assert.Equal(-short.MaxValue, dst[0]);
        Assert.Equal(-short.MaxValue, dst[1]);
        Assert.Equal(0, dst[2]);
        Assert.InRange(dst[3], 16383, 16384);
        Assert.Equal(short.MaxValue, dst[4]);
        Assert.Equal(short.MaxValue, dst[5]);
    }

    private static WavAudioData CreateConstantFloatWav(float sampleValue, int frames)
    {
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(3, 1, AudioMixer.SampleRate, 32, frames);
        Span<byte> pcm = wav.RawWavBytes.AsSpan(wav.DataOffset, wav.DataLength);
        for (int i = 0; i < frames; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(pcm.Slice(i * 4, 4), sampleValue);
        }

        return wav;
    }
}
