using System.Buffers.Binary;
using System.Media.Internals;
using Xunit;

namespace System.Windows.Extensions.Native.Tests;

public sealed class AudioMixerVoiceTests
{
    [Theory]
    [InlineData(1, 8, true)]
    [InlineData(1, 16, true)]
    [InlineData(1, 24, true)]
    [InlineData(1, 32, true)]
    [InlineData(3, 32, true)]
    [InlineData(1, 12, false)]
    [InlineData(3, 16, false)]
    public void IsSupportedWav_ValidatesFormatAndBitDepth(ushort audioFormat, ushort bitsPerSample, bool expected)
    {
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(audioFormat, 1, 44100, bitsPerSample, frames: 64);
        Assert.Equal(expected, AudioMixerVoice.IsSupportedWav(wav));
    }

    [Fact]
    public void IsSupportedWav_RejectsEmptyData()
    {
        WavAudioData empty = AlsaAudioBackendTests.CreateTestWav(1, 1, 44100, 16, frames: 0);
        Assert.False(AudioMixerVoice.IsSupportedWav(empty));
    }

    [Fact]
    public void MixInto_MonoDuplicatesToBothStereoChannels()
    {
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(3, 1, AudioMixer.SampleRate, 32, frames: 16);
        Span<byte> pcm = wav.RawWavBytes.AsSpan(wav.DataOffset, wav.DataLength);
        for (int i = 0; i < 16; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(pcm.Slice(i * 4, 4), 0.5f);
        }

        using var voice = new AudioMixerVoice(wav, loop: false);
        float[] mixBuffer = new float[64];
        bool finished = voice.MixInto(mixBuffer, outputFrames: 32, AudioMixer.SampleRate);

        Assert.True(finished);
        for (int i = 0; i < 16; i++)
        {
            Assert.Equal(0.5f, mixBuffer[i * 2]);
            Assert.Equal(0.5f, mixBuffer[(i * 2) + 1]);
        }
    }

    [Fact]
    public void MixInto_LoopingContinuesAcrossChunksUntilStopped()
    {
        WavAudioData wav = AlsaAudioBackendTests.CreateTestWav(1, 2, AudioMixer.SampleRate, 16, frames: 16);
        using var voice = new AudioMixerVoice(wav, loop: true);
        float[] mixBuffer = new float[64];

        Assert.False(voice.MixInto(mixBuffer, outputFrames: 32, AudioMixer.SampleRate));
        Assert.False(voice.MixInto(mixBuffer, outputFrames: 32, AudioMixer.SampleRate));

        voice.Stop();
        voice.Dispose();
        voice.Dispose();
        Assert.True(voice.IsStopped);
        Assert.True(voice.MixInto(mixBuffer, outputFrames: 32, AudioMixer.SampleRate));
    }
}
